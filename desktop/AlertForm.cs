using System;
using System.Drawing;
using System.Windows.Forms;

namespace RateMonitor
{
    public class AlertForm : Form
    {
        public AlertForm(string message)
        {
            Text = "汇率到价提醒";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(17, 24, 39);
            Width = 380;
            Height = 150;

            Label label = new Label
            {
                Dock = DockStyle.Fill,
                Text = message,
                ForeColor = Color.FromArgb(229, 231, 235),
                Font = new Font("Segoe UI", 12F),
                Padding = new Padding(18)
            };
            Controls.Add(label);

            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 24, area.Bottom - Height - 80);

            Timer timer = new Timer { Interval = 15000 };
            timer.Tick += (sender, args) =>
            {
                timer.Stop();
                timer.Dispose();
                Close();
            };
            timer.Start();
        }
    }
}
