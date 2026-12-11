using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace RateMonitor
{
    public class TrayApplicationContext : ApplicationContext
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr handle);

        private AppSettings _settings;
        private readonly HttpClient _http;
        private readonly ContextMenuStrip _menu;
        private readonly NotifyIcon _tray;
        private readonly Timer _pollTimer;
        private readonly Timer _updateTimer;
        private readonly Timer _startupUpdateTimer;
        private readonly Timer _staleTimer;
        private const int MaxDataAgeSeconds = 60;
        private readonly ToolStripMenuItem _rateItem;
        private readonly ToolStripMenuItem _targetItem;
        private readonly ToolStripMenuItem _floatingItem;
        private readonly ToolStripMenuItem _taskbarItem;
        private readonly ToolStripMenuItem _topMostItem;
        private readonly ToolStripMenuItem _historyItem;
        private readonly List<RatePoint> _history = new List<RatePoint>();

        private FloatingForm _floating;
        private TaskbarTextForm _taskbarForm;
        private HistoryForm _historyForm;
        private SettingsForm _settingsForm;
        private string _currentBalance = "";
        private int _historyPollCount;
        private decimal? _currentRate;
        private int _lastAgeSeconds;
        private DateTime _lastRateReceived = DateTime.MinValue;
        private bool _polling;
        private bool _updateBusy;
        private bool _alerted;
        private DateTime _lastAlert = DateTime.MinValue;

        public TrayApplicationContext()
        {
            _settings = AppSettings.Load();
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

            _menu = new ContextMenuStrip();
            _rateItem = new ToolStripMenuItem("当前汇率：--") { Enabled = false };
            _targetItem = new ToolStripMenuItem("目标汇率：未设置") { Enabled = false };
            _floatingItem = new ToolStripMenuItem("显示悬浮窗");
            _taskbarItem = new ToolStripMenuItem("任务栏显示汇率余额");
            _topMostItem = new ToolStripMenuItem("悬浮窗置顶");
            _historyItem = new ToolStripMenuItem("历史汇率图表");
            _menu.Items.Add(_rateItem);
            _menu.Items.Add(_targetItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_floatingItem);
            _menu.Items.Add(_taskbarItem);
            _menu.Items.Add(_topMostItem);
            _menu.Items.Add(_historyItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("设置…", null, (sender, args) => OpenSettings());
            _menu.Items.Add("立即刷新", null, (sender, args) => { _ = PollOnceAsync(); });
            _menu.Items.Add("检查更新", null, (sender, args) => { _ = CheckUpdatesAsync(true); });
            _menu.Items.Add("打开日志目录", null, (sender, args) => OpenLogs());
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("退出", null, (sender, args) => ExitThread());
            _floatingItem.Click += (sender, args) => ToggleFloating();
            _taskbarItem.Click += (sender, args) => ToggleTaskbarText();
            _topMostItem.Click += (sender, args) => SetFloatingTopMost(!_settings.FloatingTopMost);
            _historyItem.Click += (sender, args) => OpenHistory();

            _tray = new NotifyIcon
            {
                Icon = MakeIcon("--"),
                Text = "RateMonitor",
                ContextMenuStrip = _menu,
                Visible = true
            };
            _tray.DoubleClick += (sender, args) => OpenSettings();

            _pollTimer = new Timer();
            _pollTimer.Tick += async (sender, args) => await PollOnceAsync();

            _updateTimer = new Timer { Interval = 24 * 60 * 60 * 1000 };
            _updateTimer.Tick += async (sender, args) => await CheckUpdatesAsync(false);

            _startupUpdateTimer = new Timer { Interval = 2500 };
            _startupUpdateTimer.Tick += (sender, args) =>
            {
                _startupUpdateTimer.Stop();
                _ = CheckUpdatesAsync(false);
            };

            // 每秒检查数据是否过期：服务端 age 或本地接收时间超过 60 秒，悬浮窗改显示 --。
            _staleTimer = new Timer { Interval = 1000 };
            _staleTimer.Tick += (sender, args) => RefreshFloating();
            _staleTimer.Start();

            ApplySettings();
            if (_settings.ShowFloating) ShowFloating();
            _ = PollOnceAsync();
            if (_settings.CheckUpdates) _startupUpdateTimer.Start();
        }

        private void ApplySettings()
        {
            _pollTimer.Interval = Math.Max(3, _settings.PollInterval) * 1000;
            _pollTimer.Start();
            _targetItem.Text = _settings.TargetRate > 0
                ? "目标汇率：" + FormatRate((decimal)_settings.TargetRate)
                : "目标汇率：未设置";
            _floatingItem.Checked = _settings.ShowFloating;
            _taskbarItem.Checked = _settings.ShowTaskbarText;
            _topMostItem.Checked = _settings.FloatingTopMost;
            if (_floating != null) _floating.SetTopMost(_settings.FloatingTopMost);
            ApplyTaskbarTextVisibility();
            if (_settings.CheckUpdates) _updateTimer.Start();
            else _updateTimer.Stop();
        }

        private string FormatRate(decimal rate)
        {
            int digits = _settings.DisplayDigits < 1 || _settings.DisplayDigits > 6 ? 3 : _settings.DisplayDigits;
            return rate.ToString("0." + new string('0', digits), CultureInfo.InvariantCulture);
        }

        private static Icon MakeIcon(string text)
        {
            using (Bitmap bitmap = new Bitmap(64, 64))
            {
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.Transparent);
                    using (SolidBrush brush = new SolidBrush(Color.FromArgb(15, 23, 42)))
                        graphics.FillRectangle(brush, new Rectangle(0, 0, 64, 64));

                    float fontSize = text.Length <= 3 ? 18F : (text.Length <= 5 ? 15F : 12F);
                    using (Font font = new Font("Segoe UI", fontSize, FontStyle.Bold))
                    using (StringFormat format = new StringFormat
                    {
                        Alignment = StringAlignment.Center,
                        LineAlignment = StringAlignment.Center
                    })
                    {
                        graphics.TextRenderingHint = TextRenderingHint.AntiAlias;
                        graphics.DrawString(text, font, Brushes.White, new RectangleF(0, 0, 64, 64), format);
                    }
                }

                IntPtr handle = bitmap.GetHicon();
                Icon icon = (Icon)Icon.FromHandle(handle).Clone();
                DestroyIcon(handle);
                return icon;
            }
        }

        private void SetTrayIcon(string text)
        {
            Icon previous = _tray.Icon;
            _tray.Icon = MakeIcon(text);
            if (previous != null) previous.Dispose();
        }

        private void OpenSettings()
        {
            // 托盘菜单可以重复点击，设置窗口只允许存在一个实例。
            if (_settingsForm != null && !_settingsForm.IsDisposed)
            {
                _settingsForm.BringToFront();
                return;
            }

            _settingsForm = new SettingsForm(_settings);
            try
            {
                if (_settingsForm.ShowDialog() != DialogResult.OK) return;
                _settings = _settingsForm.GetSettings();
                _settings.Save();
                AppSettings.ApplyRunAtStartup(_settings.RunAtStartup);
                ApplySettings();
                if (_settings.ShowFloating) ShowFloating(); else HideFloating();
                _ = PollOnceAsync();
            }
            finally
            {
                _settingsForm.Dispose();
                _settingsForm = null;
            }
        }

        private void OpenLogs()
        {
            try
            {
                Directory.CreateDirectory(AppSettings.SettingsDirectory);
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + AppSettings.SettingsDirectory + "\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AppSettings.Log("打开日志目录失败：" + ex.Message);
            }
        }

        private async Task PollOnceAsync()
        {
            if (_polling) return;
            if (string.IsNullOrWhiteSpace(_settings.ServerUrl) || string.IsNullOrWhiteSpace(_settings.Token))
            {
                _rateItem.Text = "当前汇率：未配置";
                _tray.Text = "RateMonitor：请先设置服务地址和 Token";
                return;
            }

            _polling = true;
            try
            {
                string url = _settings.ServerUrl.TrimEnd('/') + "/latest?pair=" + Uri.EscapeDataString(_settings.Pair);
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.Token);
                HttpResponseMessage response = await _http.SendAsync(request);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    throw new Exception("服务端还没有该币种对的数据");
                response.EnsureSuccessStatusCode();

                string json = await response.Content.ReadAsStringAsync();
                object parsed = new JavaScriptSerializer().DeserializeObject(json);
                Dictionary<string, object> data = parsed as Dictionary<string, object>;
                if (data == null || !data.ContainsKey("rate")) throw new Exception("服务端响应格式不正确");

                decimal rate = Convert.ToDecimal(data["rate"], CultureInfo.InvariantCulture);
                int age = data.ContainsKey("age_seconds") ? Convert.ToInt32(data["age_seconds"], CultureInfo.InvariantCulture) : 0;
                string balance = data.ContainsKey("balance") && data["balance"] != null
                    ? Convert.ToString(data["balance"], CultureInfo.InvariantCulture) ?? ""
                    : "";
                UpdateRate(rate, age, balance);
                _historyPollCount++;
                if (_historyPollCount == 1 || _historyPollCount % 6 == 0) _ = FetchHistoryAsync();
            }
            catch (Exception ex)
            {
                AppSettings.Log("读取汇率失败：" + ex.Message);
                SetTrayIcon("!");
                _rateItem.Text = "当前汇率：读取失败";
                _tray.Text = "RateMonitor：" + ex.Message;
            }
            finally
            {
                _polling = false;
            }
        }

        private void UpdateRate(decimal rate, int age, string balance)
        {
            _currentRate = rate;
            _currentBalance = balance ?? "";
            _lastAgeSeconds = age;
            _lastRateReceived = DateTime.Now;
            string pair = _settings.Pair;
            string displayRate = FormatRate(rate);
            SetTrayIcon(displayRate);

            _rateItem.Text = "当前汇率：" + pair + " " + displayRate;
            _targetItem.Text = _settings.TargetRate > 0
                ? "目标汇率：" + FormatRate((decimal)_settings.TargetRate)
                : "目标汇率：未设置";
            string balanceText = string.IsNullOrEmpty(_currentBalance) ? "" : " · 余额 " + _currentBalance;
            _tray.Text = _settings.TargetRate > 0
                ? pair + " " + displayRate + " · 目标 " + FormatRate((decimal)_settings.TargetRate) + balanceText + " · " + age + "s 前"
                : pair + " " + displayRate + balanceText + " · " + age + "s 前";

            UpdateFloating(rate, pair, _currentBalance);
            if (_taskbarForm != null && !_taskbarForm.IsDisposed && _taskbarForm.Visible)
                _taskbarForm.SetText(BuildTaskbarText(rate, _currentBalance));
            MaybeAlert(rate, pair);
        }

        private string BuildTaskbarText(decimal? rate, string balance)
        {
            string pair = (_settings.Pair ?? "USD_CNY").Replace('_', '/');
            string rateText = rate.HasValue ? FormatRate(rate.Value) : "--";
            string text = pair + " " + rateText;
            if (!string.IsNullOrEmpty(balance)) text += " · 余额 " + balance;
            return text;
        }

        private void ApplyTaskbarTextVisibility()
        {
            if (_settings.ShowTaskbarText)
            {
                if (_taskbarForm == null || _taskbarForm.IsDisposed)
                {
                    _taskbarForm = new TaskbarTextForm();
                    _taskbarForm.OnHidden = () =>
                    {
                        _settings.ShowTaskbarText = false;
                        _settings.Save();
                        _taskbarItem.Checked = false;
                    };
                    _taskbarForm.OnOpenSettings = () => OpenSettings();
                }
                _taskbarForm.SetRightOffset(_settings.TaskbarRightOffset);
                _taskbarForm.Show();
                _taskbarForm.SetText(BuildTaskbarText(_currentRate, _currentBalance));
                _taskbarItem.Checked = true;
            }
            else if (_taskbarForm != null && !_taskbarForm.IsDisposed && _taskbarForm.Visible)
            {
                _taskbarForm.Hide();
                _taskbarItem.Checked = false;
            }
        }

        private void ToggleTaskbarText()
        {
            _settings.ShowTaskbarText = !_settings.ShowTaskbarText;
            _settings.Save();
            ApplyTaskbarTextVisibility();
        }

        private void ShowFloating()
        {
            if (_floating == null || _floating.IsDisposed)
            {
                _floating = new FloatingForm();
                _floating.OnHidden = () =>
                {
                    _settings.ShowFloating = false;
                    _settings.Save();
                    _floatingItem.Checked = false;
                };
                _floating.OnOpenHistory = () => OpenHistory();
                _floating.OnOpenSettings = () => OpenSettings();
                _floating.OnTopMostChanged = (value) => SetFloatingTopMost(value);
            }
            _floating.SetTopMost(_settings.FloatingTopMost);
            _floating.Show();
            _floating.BringToFront();
            _floatingItem.Checked = true;
        }

        private void HideFloating()
        {
            if (_floating != null && !_floating.IsDisposed) _floating.Hide();
            _floatingItem.Checked = false;
        }

        private void ToggleFloating()
        {
            if (_settings.ShowFloating)
            {
                _settings.ShowFloating = false;
                HideFloating();
            }
            else
            {
                _settings.ShowFloating = true;
                ShowFloating();
            }
            _settings.Save();
        }

        private void SetFloatingTopMost(bool value)
        {
            _settings.FloatingTopMost = value;
            _settings.Save();
            if (_floating != null && !_floating.IsDisposed) _floating.SetTopMost(value);
            _topMostItem.Checked = value;
        }

        private bool IsRateReliable()
        {
            if (!_currentRate.HasValue || _lastRateReceived == DateTime.MinValue) return false;
            // 服务端采集时间超过 60 秒，或本地超过 60 秒没收到数据（网络中断），都视为不可靠。
            return _lastAgeSeconds <= MaxDataAgeSeconds
                && (DateTime.Now - _lastRateReceived).TotalSeconds <= MaxDataAgeSeconds;
        }

        private void UpdateFloating(decimal rate, string pair, string balance)
        {
            RefreshFloating();
        }

        private void RefreshFloating()
        {
            if (_floating != null && !_floating.IsDisposed && _floating.Visible)
                _floating.UpdateData(_currentRate ?? 0M, _settings.Pair, _currentBalance,
                    _settings.DisplayDigits, IsRateReliable());
        }

        private void OpenHistory()
        {
            if (_historyForm == null || _historyForm.IsDisposed) _historyForm = new HistoryForm();
            _historyForm.UpdateData(_currentRate ?? 0M, _settings.Pair, _history, _settings.DisplayDigits);
            _historyForm.Show();
            _historyForm.BringToFront();
            if (_history.Count < 2) _ = FetchHistoryAsync();
        }

        private async Task FetchHistoryAsync()
        {
            if (string.IsNullOrWhiteSpace(_settings.ServerUrl) || string.IsNullOrWhiteSpace(_settings.Token)) return;
            try
            {
                string url = _settings.ServerUrl.TrimEnd('/') + "/history?pair=" + Uri.EscapeDataString(_settings.Pair) + "&count=120";
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.Token);
                HttpResponseMessage response = await _http.SendAsync(request);
                response.EnsureSuccessStatusCode();
                string json = await response.Content.ReadAsStringAsync();
                object parsed = new JavaScriptSerializer().DeserializeObject(json);
                Dictionary<string, object> body = parsed as Dictionary<string, object>;
                if (body == null || !body.ContainsKey("points")) return;
                object[] rows = body["points"] as object[];
                if (rows == null) return;

                List<RatePoint> points = new List<RatePoint>();
                foreach (object item in rows)
                {
                    Dictionary<string, object> row = item as Dictionary<string, object>;
                    if (row == null || !row.ContainsKey("rate")) continue;
                    decimal value;
                    if (!decimal.TryParse(Convert.ToString(row["rate"]), NumberStyles.Any, CultureInfo.InvariantCulture, out value))
                        continue;
                    long ts = 0;
                    if (row.ContainsKey("ts"))
                        long.TryParse(Convert.ToString(row["ts"], CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out ts);
                    points.Add(new RatePoint(value, ts));
                }
                _history.Clear();
                _history.AddRange(points);

                if (_historyForm != null && !_historyForm.IsDisposed && _historyForm.Visible)
                    _historyForm.UpdateData(_currentRate ?? 0M, _settings.Pair, _history, _settings.DisplayDigits);
                RefreshFloating();
            }
            catch (Exception ex)
            {
                AppSettings.Log("读取历史汇率失败：" + ex.Message);
            }
        }

        private void MaybeAlert(decimal rate, string pair)
        {
            if (_settings.TargetRate <= 0)
            {
                _alerted = false;
                return;
            }

            decimal target = (decimal)_settings.TargetRate;
            if (rate < target)
            {
                _alerted = false;
                return;
            }

            if (_alerted && (DateTime.Now - _lastAlert).TotalSeconds < _settings.AlertCooldown) return;
            _alerted = true;
            _lastAlert = DateTime.Now;

            string message = pair + " 当前 " + FormatRate(rate)
                + "，已达到目标 " + FormatRate(target)
                + Environment.NewLine + "请打开 PingPong 查看并处理。";
            AppSettings.Log("触发到价提醒：" + message.Replace(Environment.NewLine, " "));
            _tray.ShowBalloonTip(10000, "汇率到价提醒", message, ToolTipIcon.Warning);

            AlertForm alert = new AlertForm(message);
            alert.Show();
        }

        private async Task CheckUpdatesAsync(bool manual)
        {
            if (_updateBusy) return;
            _updateBusy = true;
            try
            {
                HttpRequestMessage request = new HttpRequestMessage(
                    HttpMethod.Get,
                    "https://api.github.com/repos/javaoraspx/rate/releases/latest");
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                Version assemblyVersion = Assembly.GetExecutingAssembly().GetName().Version;
                Version current = assemblyVersion == null
                    ? new Version(1, 1, 0)
                    : new Version(assemblyVersion.Major, assemblyVersion.Minor, assemblyVersion.Build);
                request.Headers.UserAgent.ParseAdd("RateMonitor/" + current);

                HttpResponseMessage response = await _http.SendAsync(request);
                if ((int)response.StatusCode != 200)
                    throw new Exception("GitHub API HTTP " + (int)response.StatusCode);

                string json = await response.Content.ReadAsStringAsync();
                object parsed = new JavaScriptSerializer().DeserializeObject(json);
                Dictionary<string, object> release = parsed as Dictionary<string, object>;
                if (release == null || !release.ContainsKey("tag_name")) throw new Exception("Release 响应格式不正确");

                string tag = ((string)release["tag_name"]).TrimStart('v');
                Version latest;
                if (!Version.TryParse(tag, out latest)) throw new Exception("无法解析版本号：" + tag);
                if (latest.CompareTo(current) <= 0)
                {
                    if (manual) MessageBox.Show("已是最新版本 v" + current, "RateMonitor");
                    return;
                }
                if (tag == _settings.SkippedVersion) return;

                Dictionary<string, object> asset = null;
                object[] assets = release.ContainsKey("assets") ? release["assets"] as object[] : null;
                if (assets != null)
                {
                    foreach (object item in assets)
                    {
                        Dictionary<string, object> candidate = item as Dictionary<string, object>;
                        if (candidate == null || !candidate.ContainsKey("name")) continue;
                        string name = (string)candidate["name"];
                        if (name.StartsWith("RateMonitor-Setup-v") && name.EndsWith(".exe"))
                        {
                            asset = candidate;
                            break;
                        }
                    }
                }
                if (asset == null || !asset.ContainsKey("browser_download_url"))
                    throw new Exception("最新 Release 中没有找到安装包");

                DialogResult answer = MessageBox.Show(
                    "发现 RateMonitor v" + tag + "，是否下载并安装？",
                    "发现新版本",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;

                _tray.ShowBalloonTip(4000, "RateMonitor", "正在下载 v" + tag + "…", ToolTipIcon.Info);
                await DownloadAndInstallAsync((string)asset["browser_download_url"], tag);
            }
            catch (Exception ex)
            {
                AppSettings.Log("检查更新失败：" + ex.Message);
                if (manual) MessageBox.Show("检查更新失败：" + ex.Message, "RateMonitor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _updateBusy = false;
            }
        }

        private async Task DownloadAndInstallAsync(string url, string tag)
        {
            string path = Path.Combine(Path.GetTempPath(), "RateMonitor-Setup-v" + tag + ".exe");
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
            using (HttpResponseMessage response = await client.GetAsync(url))
            {
                response.EnsureSuccessStatusCode();
                using (FileStream stream = File.Create(path))
                {
                    await response.Content.CopyToAsync(stream);
                }
            }

            DialogResult answer = MessageBox.Show(
                "安装包已下载完成，立即安装？安装程序会自动关闭当前程序。",
                "下载完成",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;

            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                Arguments = "/SILENT /NORESTART",
                UseShellExecute = true
            });
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_tray != null)
                {
                    _tray.Visible = false;
                    _tray.Dispose();
                }
                if (_pollTimer != null) _pollTimer.Dispose();
                if (_updateTimer != null) _updateTimer.Dispose();
                if (_startupUpdateTimer != null) _startupUpdateTimer.Dispose();
                if (_settingsForm != null && !_settingsForm.IsDisposed) _settingsForm.Dispose();
                if (_taskbarForm != null && !_taskbarForm.IsDisposed) _taskbarForm.Dispose();
                if (_floating != null && !_floating.IsDisposed) _floating.Dispose();
                if (_historyForm != null && !_historyForm.IsDisposed) _historyForm.Dispose();
                if (_http != null) _http.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
