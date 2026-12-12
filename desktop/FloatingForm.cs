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
    public class RatePoint
    {
        public decimal Rate { get; set; }
        public long Ts { get; set; }

        public RatePoint(decimal rate, long ts)
        {
            Rate = rate;
            Ts = ts;
        }
    }

    public class RateChartPanel : Panel
    {
        private readonly List<RatePoint> _points = new List<RatePoint>();
        private bool _rising = true;
        private int _digits = 3;
        private int _hoverIndex = -1;
        private readonly ToolTip _tooltip = new ToolTip();

        public RateChartPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.DoubleBuffer, true);
            BackColor = Color.FromArgb(17, 24, 39);
            _tooltip.ShowAlways = true;
            MouseMove += Chart_MouseMove;
            MouseLeave += Chart_MouseLeave;
        }

        public void SetPoints(IEnumerable<RatePoint> points, int digits)
        {
            _points.Clear();
            if (points != null) _points.AddRange(points);
            _digits = digits < 1 || digits > 6 ? 3 : digits;
            _hoverIndex = -1;
            _tooltip.Hide(this);
            if (_points.Count >= 2) _rising = _points[_points.Count - 1].Rate >= _points[0].Rate;
            Invalidate();
        }

        private string FormatValue(decimal value)
        {
            return value.ToString("0." + new string('0', _digits), CultureInfo.InvariantCulture);
        }

        private void Chart_MouseMove(object sender, MouseEventArgs e)
        {
            if (_points.Count == 0) return;
            int pad = 8;
            float axisWidth = 64;
            float chartWidth = Width - axisWidth - pad;
            if (chartWidth <= 0) return;

            int index = _points.Count == 1 ? 0
                : (int)Math.Round((e.X - axisWidth) / chartWidth * (_points.Count - 1));
            if (index < 0) index = 0;
            if (index >= _points.Count) index = _points.Count - 1;
            if (index != _hoverIndex)
            {
                _hoverIndex = index;
                Invalidate();
            }

            RatePoint point = _points[index];
            string time = point.Ts > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(point.Ts).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                : "时间未知";
            _tooltip.Show("时间 " + time + Environment.NewLine + "汇率 " + FormatValue(point.Rate),
                this, e.X + 14, e.Y + 14);
        }

        private void Chart_MouseLeave(object sender, EventArgs e)
        {
            _hoverIndex = -1;
            _tooltip.Hide(this);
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

            int pad = 10;
            float axisWidth = 64;
            decimal min = _points.Min(p => p.Rate);
            decimal max = _points.Max(p => p.Rate);
            decimal span = max - min;
            if (span == 0) span = max == 0 ? 1 : Math.Abs(max) / 1000M;
            // 上下各留 12% 余量：最高/最低点不会贴边，曲线平滑时也不会被标题区裁掉。
            decimal low = min - span * 0.12M;
            decimal high = max + span * 0.12M;
            decimal range = high - low;

            float chartLeft = axisWidth;
            float chartWidth = Width - axisWidth - pad;
            float chartHeight = Height - pad * 2;
            if (chartWidth < 10 || chartHeight < 10) return;

            PointF[] coords = _points.Select((point, index) =>
            {
                float x = _points.Count == 1 ? chartLeft + chartWidth / 2 : chartLeft + chartWidth * index / (_points.Count - 1);
                float y = pad + chartHeight - (float)((point.Rate - low) / range) * chartHeight;
                return new PointF(x, y);
            }).ToArray();

            using (Pen grid = new Pen(Color.FromArgb(45, 55, 72)))
            using (Font axisFont = new Font("Segoe UI", 9F))
            using (SolidBrush axisBrush = new SolidBrush(Color.FromArgb(156, 163, 175)))
            using (StringFormat axisFormat = new StringFormat
            {
                Alignment = StringAlignment.Far,
                LineAlignment = StringAlignment.Center
            })
            {
                for (int i = 0; i <= 4; i++)
                {
                    float y = pad + chartHeight * i / 4;
                    g.DrawLine(grid, chartLeft, y, Width - pad, y);
                    decimal value = high - range * i / 4;
                    g.DrawString(FormatValue(value), axisFont, axisBrush,
                        new RectangleF(2, y - 9, axisWidth - 8, 18), axisFormat);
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

            // 悬停点画竖线与高亮圆点，配合 ToolTip 显示该点的汇率和时间。
            if (_hoverIndex >= 0 && _hoverIndex < coords.Length)
            {
                PointF hover = coords[_hoverIndex];
                using (Pen guide = new Pen(Color.FromArgb(120, 156, 163, 175), 1F))
                {
                    guide.DashStyle = DashStyle.Dash;
                    g.DrawLine(guide, hover.X, pad, hover.X, Height - pad);
                }
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(220, 229, 231, 235)))
                {
                    g.FillEllipse(halo, hover.X - 5F, hover.Y - 5F, 10F, 10F);
                }
            }

            // 在最后一个采样点旁标出当前汇率，曲线上任何位置都能读出量级。
            string lastText = FormatValue(_points[_points.Count - 1].Rate);
            using (Font valueFont = new Font("Segoe UI", 9F, FontStyle.Bold))
            {
                SizeF textSize = g.MeasureString(lastText, valueFont);
                float labelX = Math.Min(last.X + 8, Width - pad - textSize.Width - 8);
                float labelY = Math.Max(pad, Math.Min(last.Y - 26, Height - pad - 20));
                if (labelX < chartLeft) labelX = chartLeft;
                using (SolidBrush pill = new SolidBrush(Color.FromArgb(235, 15, 23, 42)))
                using (SolidBrush valueBrush = new SolidBrush(accent))
                {
                    g.FillRectangle(pill, labelX - 3, labelY - 1, textSize.Width + 6, textSize.Height + 2);
                    g.DrawString(lastText, valueFont, valueBrush, labelX, labelY);
                }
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
            Size = new Size(228, 36);
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 24, area.Bottom - Height - 48);
            Font = new Font("Segoe UI", 9F);

            MakeRounded();

            // 汇率靠左、余额靠右，各占一半；去掉关闭按钮，用右键菜单隐藏。
            // 留 12px 左右边距，中间无分隔；高度保持 36。
            int sideWidth = (Width - 24) / 2;
            _rateLabel = new Label
            {
                Text = "--",
                AutoSize = false,
                Location = new Point(12, 3),
                Size = new Size(sideWidth, 30),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 16F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft
            };
            _balanceLabel = new Label
            {
                Text = "余额 --",
                AutoSize = false,
                Location = new Point(Width - 12 - sideWidth, 3),
                Size = new Size(sideWidth, 30),
                ForeColor = Color.FromArgb(156, 163, 175),
                Font = new Font("Segoe UI", 11F),
                TextAlign = ContentAlignment.MiddleRight
            };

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
                if (args.Button != MouseButtons.Left) return;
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

        // 让单行文字在给定宽度内完整显示：从基准字号往下缩，直到测得宽度不超过可用宽度。
        // 这样 5、6 位小数或较长余额都不会被裁掉末尾。
        private void FitLabel(Label label, string text, float baseSize, FontStyle style, Color color)
        {
            label.Text = text;
            // Label 默认用 GDI（TextRenderer）渲染，测量也必须用 TextRenderer，
            // 否则 Graphics.MeasureString(GDI+) 的宽度偏大，会误判为放不下而过度缩小。
            float available = Math.Max(10F, label.ClientSize.Width - 2F);
            float size = baseSize;
            Font previous = label.Font;
            Font chosen = null;
            while (size > 7F)
            {
                Font candidate = new Font("Segoe UI", size, style);
                Size measured = TextRenderer.MeasureText(text, candidate, Size.Empty, TextFormatFlags.NoPadding);
                if (measured.Width <= available)
                {
                    chosen = candidate;
                    break;
                }
                candidate.Dispose();
                size -= 0.5F;
            }
            if (chosen == null) chosen = new Font("Segoe UI", 7F, style);
            label.Font = chosen;
            label.ForeColor = color;
            if (previous != null) previous.Dispose();
        }

        public void UpdateData(decimal rate, string pair, string balance, int digits, bool reliable)
        {
            string format = "0." + new string('0', digits < 1 || digits > 6 ? 3 : digits);
            // 数据超过 60 秒视为不可靠，汇率与余额都显示 --，避免误导。
            string rateText = reliable ? rate.ToString(format, CultureInfo.InvariantCulture) : "--";
            string balanceText = !reliable || string.IsNullOrEmpty(balance) ? "余额 --" : "余额 " + balance;
            FitLabel(_rateLabel, rateText, 16F, FontStyle.Bold, Color.White);
            FitLabel(_balanceLabel, balanceText, 11F, FontStyle.Regular, Color.FromArgb(156, 163, 175));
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

        public void UpdateData(decimal rate, string pair, List<RatePoint> history, int digits)
        {
            int safeDigits = digits < 1 || digits > 6 ? 3 : digits;
            string format = "0." + new string('0', safeDigits);
            _title.Text = pair + " · 当前 " + rate.ToString(format, CultureInfo.InvariantCulture) + " · 最近 " + (history == null ? 0 : history.Count) + " 个采样点（悬停查看时间与汇率）";
            _chart.SetPoints(history, safeDigits);
        }
    }
}
