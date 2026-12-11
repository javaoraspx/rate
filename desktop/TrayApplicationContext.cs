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

        private readonly AppSettings _settings;
        private readonly HttpClient _http;
        private readonly ContextMenuStrip _menu;
        private readonly NotifyIcon _tray;
        private readonly Timer _pollTimer;
        private readonly Timer _updateTimer;
        private readonly Timer _startupUpdateTimer;
        private readonly ToolStripMenuItem _rateItem;
        private readonly ToolStripMenuItem _targetItem;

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
            _menu.Items.Add(_rateItem);
            _menu.Items.Add(_targetItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("设置…", null, (sender, args) => OpenSettings());
            _menu.Items.Add("立即刷新", null, (sender, args) => { _ = PollOnceAsync(); });
            _menu.Items.Add("检查更新", null, (sender, args) => { _ = CheckUpdatesAsync(true); });
            _menu.Items.Add("打开日志目录", null, (sender, args) => OpenLogs());
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("退出", null, (sender, args) => ExitThread());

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

            ApplySettings();
            _ = PollOnceAsync();
            if (_settings.CheckUpdates) _startupUpdateTimer.Start();
        }

        private void ApplySettings()
        {
            _pollTimer.Interval = Math.Max(3, _settings.PollInterval) * 1000;
            _pollTimer.Start();
            _targetItem.Text = _settings.TargetRate > 0
                ? "目标汇率：" + _settings.TargetRate.ToString("0.0000", CultureInfo.InvariantCulture)
                : "目标汇率：未设置";
            if (_settings.CheckUpdates) _updateTimer.Start();
            else _updateTimer.Stop();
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

                    string display = text.Length > 4 ? text.Substring(0, 4) : text;
                    using (Font font = new Font("Segoe UI", 18F, FontStyle.Bold))
                    using (StringFormat format = new StringFormat
                    {
                        Alignment = StringAlignment.Center,
                        LineAlignment = StringAlignment.Center
                    })
                    {
                        graphics.TextRenderingHint = TextRenderingHint.AntiAlias;
                        graphics.DrawString(display, font, Brushes.White, new RectangleF(0, 0, 64, 64), format);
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
            using (SettingsForm dialog = new SettingsForm(_settings))
            {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                _settings = dialog.GetSettings();
                _settings.Save();
                ApplySettings();
                _ = PollOnceAsync();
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
                UpdateRate(rate, age);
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

        private void UpdateRate(decimal rate, int age)
        {
            string pair = _settings.Pair;
            string shortText = rate >= 100
                ? Math.Round(rate, 0).ToString(CultureInfo.InvariantCulture)
                : rate.ToString("0.00", CultureInfo.InvariantCulture);
            SetTrayIcon(shortText);

            _rateItem.Text = "当前汇率：" + pair + " " + rate.ToString(CultureInfo.InvariantCulture);
            _targetItem.Text = _settings.TargetRate > 0
                ? "目标汇率：" + _settings.TargetRate.ToString("0.0000", CultureInfo.InvariantCulture)
                : "目标汇率：未设置";
            _tray.Text = _settings.TargetRate > 0
                ? pair + " " + rate + " · 目标 " + _settings.TargetRate.ToString("0.0000", CultureInfo.InvariantCulture) + " · " + age + "s 前"
                : pair + " " + rate + " · " + age + "s 前";

            MaybeAlert(rate, pair);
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

            string message = pair + " 当前 " + rate.ToString(CultureInfo.InvariantCulture)
                + "，已达到目标 " + target.ToString(CultureInfo.InvariantCulture)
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
                if (_http != null) _http.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
