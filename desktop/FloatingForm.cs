using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RateMonitor
{
    public class RateChartPanel : Panel
    {
        private readonly List<decimal> _points = new List<decimal>();
        private bool _rising = true;

        public RateChartPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.DoubleBuffer, true);
            BackColor = Color.FromArgb(17, 24, 39);
        }

        public void SetPoints(IEnumerable<decimal> points)
        {
            _points.Clear();
            if (points != null) _points.AddRange(points);
            if (_points.Count >= 2) _rising = _points[_points.Count - 1] >= _points[0];
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;

            if (_points.Count == 0)
            {
                using (Brush brush = new SolidBrush(Color.FromArgb(107, 114, 128)))
                using (Font font = new Font("Segoe UI", 10F))
                {
                    g.DrawString("暂无历史数据", font, brush, new RectangleF(0, 0, Width, Height),
                        new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
                }
                return;
            }

            int pad = 8;
            decimal min = _points.Min();
            decimal max = _points.Max();
            decimal span = max - min;
            if (span == 0) span = max == 0 ? 1 : Math.Abs(max) / 1000M;

            float chartWidth = Width - pad * 2;
            float chartHeight = Height - pad * 2;
            PointF[] coords = _points.Select((value, index) =>
            {
                float x = _points.Count == 1 ? pad + chartWidth / 2 : pad + chartWidth * index / (_points.Count - 1);
                float y = pad + chartHeight - (float)((value - min) / span) * chartHeight;
                return new PointF(x, y);
            }).ToArray();

            using (Pen grid = new Pen(Color.FromArgb(45, 55, 72)))
            {
                for (int i = 1; i < 4; i++)
                {
                    float y = pad + chartHeight * i / 4;
                    g.DrawLine(grid, pad, y, Width - pad, y);
                }
            }

            Color accent = _rising ? Color.FromArgb(248, 113, 113) : Color.FromArgb(52, 211, 153);

            if (coords.Length >= 2)
            {
                PointF[] fillPoints = new PointF[coords.Length + 2];
                fillPoints[0] = new PointF(coords[0].X, Height - pad);
                Array.Copy(coords, 0, fillPoints, 1, coords.Length);
                fillPoints[fillPoints.Length - 1] = new PointF(coords[coords.Length - 1].X, Height - pad);
                using (LinearGradientBrush fill = new LinearGradientBrush(
                    new PointF(0, pad), new PointF(0, Height),
                    Color.FromArgb(accent.A / 3, accent.R, accent.G, accent.B),
                    Color.FromArgb(0, accent.R, accent.G, accent.B)))
                {
                    g.FillPolygon(fill, fillPoints);
                }

                using (Pen line = new Pen(accent, 2F))
                {
                    g.DrawCurve(line, coords);
                }
            }

            PointF last = coords[coords.Length - 1];
            using (SolidBrush dot = new SolidBrush(accent))
            {
                g.FillEllipse(dot, last.X - 3.5F, last.Y - 3.5F, 7F, 7F);
            }
        }
    }

    public class FloatingForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        private readonly Label _rateLabel;
        private readonly Label _balanceLabel;
        private readonly Label _closeButton;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _topMostItem;
        private readonly Timer _keepAliveTimer;
        private bool _dragging;
        private Point _dragOffset;

        public Action OnHidden { get; set; }
        public Action OnOpenHistory { get; set; }
        public Action OnOpenSettings { get; set; }
        public Action<bool> OnTopMostChanged { get; set; }

        public FloatingForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(17, 24, 39);
            ForeColor = Color.FromArgb(229, 231, 235);
            Size = new Size(180, 64);
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 24, area.Bottom - Height - 48);
            Font = new Font("Segoe UI", 9F);

            MakeRounded();

            _rateLabel = new Label
            {
                Text = "--",
                Location = new Point(12, 8),
                Size = new Size(150, 30),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 20F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft
            };
            _balanceLabel = new Label
            {
                Text = "余额 --",
                Location = new Point(12, 40),
                Size = new Size(150, 16),
                ForeColor = Color.FromArgb(156, 163, 175),
                Font = new Font("Segoe UI", 9F),
                TextAlign = ContentAlignment.MiddleLeft
            };
            _closeButton = new Label
            {
                Text = "×",
                Location = new Point(Width - 26, 4),
                Size = new Size(20, 20),
                ForeColor = Color.FromArgb(156, 163, 175),
                Font = new Font("Segoe UI", 13F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand
            };
            _closeButton.Click += (sender, args) => HidePanel();

            _menu = new ContextMenuStrip();
            _menu.Items.Add("历史图表", null, (sender, args) =>
            {
                if (OnOpenHistory != null) OnOpenHistory();
            });
            _topMostItem = new ToolStripMenuItem("置顶到所有窗口");
            _topMostItem.Click += (sender, args) =>
            {
                _topMostItem.Checked = !_topMostItem.Checked;
                TopMost = _topMostItem.Checked;
                if (OnTopMostChanged != null) OnTopMostChanged(_topMostItem.Checked);
            };
            _menu.Items.Add(_topMostItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("设置…", null, (sender, args) =>
            {
                if (OnOpenSettings != null) OnOpenSettings();
            });
            _menu.Items.Add("隐藏悬浮窗", null, (sender, args) => HidePanel());
            ContextMenuStrip = _menu;

            Controls.Add(_rateLabel);
            Controls.Add(_balanceLabel);
            Controls.Add(_closeButton);

            AttachDrag(this);
            foreach (Control control in Controls)
            {
                control.ContextMenuStrip = _menu;
                AttachDrag(control);
            }

            // 每 3 秒重新置顶一次，防止被其它置顶窗口压到下面看起来像“消失”。
            _keepAliveTimer = new Timer { Interval = 3000 };
            _keepAliveTimer.Tick += (sender, args) =>
            {
                if (IsDisposed || !Visible || !TopMost) return;
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            };
            _keepAliveTimer.Start();
        }

        private void HidePanel()
        {
            Hide();
            if (OnHidden != null) OnHidden();
        }

        private void MakeRounded()
        {
            using (GraphicsPath path = new GraphicsPath())
            {
                int r = 12;
                path.AddArc(0, 0, r, r, 180, 90);
                path.AddArc(Width - r, 0, r, r, 270, 90);
                path.AddArc(Width - r, Height - r, r, r, 0, 90);
                path.AddArc(0, Height - r, r, r, 90, 90);
                path.CloseFigure();
                Region = new Region(path);
            }
        }

        private void AttachDrag(Control control)
        {
            control.MouseDown += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left || control == _closeButton) return;
                _dragging = true;
                _dragOffset = new Point(args.X, args.Y);
            };
            control.MouseMove += (sender, args) =>
            {
                if (!_dragging) return;
                Point screen = control.PointToScreen(new Point(args.X, args.Y));
                Location = new Point(screen.X - _dragOffset.X, screen.Y - _dragOffset.Y);
            };
            control.MouseUp += (sender, args) => _dragging = false;
        }

        public void SetTopMost(bool value)
        {
            TopMost = value;
            _topMostItem.Checked = value;
            if (value && Visible && !IsDisposed)
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        public void UpdateData(decimal rate, string pair, string balance, int digits)
        {
            string format = "0." + new string('0', digits < 1 || digits > 6 ? 3 : digits);
            _rateLabel.Text = rate.ToString(format, CultureInfo.InvariantCulture);
            _balanceLabel.Text = string.IsNullOrEmpty(balance) ? "余额 --" : "余额 " + balance;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _keepAliveTimer != null) _keepAliveTimer.Dispose();
            base.Dispose(disposing);
        }
    }

    public class HistoryForm : Form
    {
        private readonly Label _title;
        private readonly RateChartPanel _chart;

        public HistoryForm()
        {
            Text = "汇率历史";
            Size = new Size(760, 440);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(17, 24, 39);
            ForeColor = Color.FromArgb(229, 231, 235);
            Font = new Font("Segoe UI", 10F);

            _title = new Label { Dock = DockStyle.Top, Height = 42, Padding = new Padding(16, 10, 16, 0), ForeColor = Color.FromArgb(229, 231, 235), Font = new Font("Segoe UI", 12F, FontStyle.Bold) };
            _chart = new RateChartPanel { Dock = DockStyle.Fill, Margin = new Padding(16) };
            Controls.Add(_title);
            Controls.Add(_chart);
        }

        public void UpdateData(decimal rate, string pair, List<decimal> history, int digits)
        {
            string format = "0." + new string('0', digits < 1 || digits > 6 ? 3 : digits);
            _title.Text = pair + " · 当前 " + rate.ToString(format, CultureInfo.InvariantCulture) + " · 最近 " + (history == null ? 0 : history.Count) + " 个采样点";
            _chart.SetPoints(history);
        }
    }
}
