using System;
using System.Drawing;
using System.Windows.Forms;

namespace RateMonitor
{
    public class SettingsForm : Form
    {
        private readonly AppSettings _draft;
        private readonly TextBox _serverUrl;
        private readonly TextBox _token;
        private readonly TextBox _pair;
        private readonly NumericUpDown _target;
        private readonly NumericUpDown _digits;
        private readonly NumericUpDown _poll;
        private readonly NumericUpDown _cooldown;
        private readonly CheckBox _checkUpdates;

        public SettingsForm(AppSettings source)
        {
            _draft = source.Clone();

            Text = "RateMonitor 设置";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(500, 380);
            Font = new Font("Segoe UI", 9F);

            ToolTip tips = new ToolTip();

            _serverUrl = new TextBox { Text = _draft.ServerUrl, Location = new Point(150, 24), Size = new Size(320, 23) };
            _token = new TextBox { Text = _draft.Token, Location = new Point(150, 56), Size = new Size(320, 23), UseSystemPasswordChar = true };
            _pair = new TextBox { Text = _draft.Pair, Location = new Point(150, 88), Size = new Size(320, 23) };

            _target = new NumericUpDown { Minimum = 0, Maximum = 9999, DecimalPlaces = 6, Increment = 0.0001M, Value = (decimal)_draft.TargetRate, Location = new Point(150, 120), Size = new Size(150, 23) };
            tips.SetToolTip(_target, "0 = 不提醒");

            _digits = new NumericUpDown { Minimum = 1, Maximum = 6, Value = _draft.DisplayDigits < 1 || _draft.DisplayDigits > 6 ? 3 : _draft.DisplayDigits, Location = new Point(150, 152), Size = new Size(150, 23) };
            tips.SetToolTip(_digits, "托盘与提醒中汇率保留的小数位数，1-6 位");

            _poll = new NumericUpDown { Minimum = 3, Maximum = 3600, Value = _draft.PollInterval, Location = new Point(150, 184), Size = new Size(150, 23) };
            _cooldown = new NumericUpDown { Minimum = 60, Maximum = 86400, Value = _draft.AlertCooldown, Location = new Point(150, 216), Size = new Size(150, 23) };
            _checkUpdates = new CheckBox { Text = "启动时检查更新", Checked = _draft.CheckUpdates, Location = new Point(150, 248), Size = new Size(300, 24) };

            Controls.Add(new Label { Text = "NAS 服务地址", Location = new Point(20, 27), AutoSize = true });
            Controls.Add(new Label { Text = "上传 Token", Location = new Point(20, 59), AutoSize = true });
            Controls.Add(new Label { Text = "币种对", Location = new Point(20, 91), AutoSize = true });
            Controls.Add(new Label { Text = "目标汇率", Location = new Point(20, 123), AutoSize = true });
            Controls.Add(new Label { Text = "显示小数位", Location = new Point(20, 155), AutoSize = true });
            Controls.Add(new Label { Text = "轮询间隔（秒）", Location = new Point(20, 187), AutoSize = true });
            Controls.Add(new Label { Text = "提醒冷却（秒）", Location = new Point(20, 219), AutoSize = true });
            Controls.Add(_serverUrl);
            Controls.Add(_token);
            Controls.Add(_pair);
            Controls.Add(_target);
            Controls.Add(_digits);
            Controls.Add(_poll);
            Controls.Add(_cooldown);
            Controls.Add(_checkUpdates);

            Button ok = new Button { Text = "保存", DialogResult = DialogResult.OK, Location = new Point(270, 310), Size = new Size(95, 30) };
            Button cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(380, 310), Size = new Size(95, 30) };
            ok.Click += Ok_Click;
            Controls.Add(ok);
            Controls.Add(cancel);
        }

        private void Ok_Click(object sender, EventArgs e)
        {
            _draft.ServerUrl = _serverUrl.Text.Trim().TrimEnd('/');
            _draft.Token = _token.Text.Trim();
            _draft.Pair = string.IsNullOrWhiteSpace(_pair.Text) ? "USD_CNY" : _pair.Text.Trim().ToUpperInvariant();
            _draft.TargetRate = (double)_target.Value;
            _draft.DisplayDigits = (int)_digits.Value;
            _draft.PollInterval = (int)_poll.Value;
            _draft.AlertCooldown = (int)_cooldown.Value;
            _draft.CheckUpdates = _checkUpdates.Checked;
        }

        public AppSettings GetSettings()
        {
            return _draft;
        }
    }
}
