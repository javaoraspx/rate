using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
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
        private readonly Label _pairLabel;
        private readonly Label _rateLabel;
        private readonly Label _changeLabel;
        private readonly Label _closeLabel;
        private readonly RateChartPanel _chart;
        private bool _dragging;
        private Point _dragOffset;

        public Action OnHidden { get; set; }

        public FloatingForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(17, 24, 39);
            ForeColor = Color.FromArgb(229, 231, 235);
            Size = new Size(320, 230);
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 24, area.Bottom - Height - 80);

            MakeRounded();

            _pairLabel = new Label
            {
                Text = "USD/CNY · 实时汇率",
                Location = new Point(16, 12),
                Size = new Size(240, 20),
                ForeColor = Color.FromArgb(156, 163, 175),
                Font = new Font("Segoe UI", 10F)
            };
            _rateLabel = new Label
            {
                Text = "--",
                Location = new Point(16, 32),
                Size = new Size(280, 42),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 26F, FontStyle.Bold)
            };
            _changeLabel = new Label
            {
                Text = "等待数据…",
                Location = new Point(16, 76),
                Size = new Size(280, 20),
                ForeColor = Color.FromArgb(156, 163, 175),
                Font = new Font("Segoe UI", 10F)
            };
            _chart = new RateChartPanel { Location = new Point(12, 104), Size = new Size(Width - 24, Height - 116) };
            _closeLabel = new Label
            {
                Text = "×",
                Location = new Point(Width - 30, 8),
                Size = new Size(22, 22),
                ForeColor = Color.FromArgb(156, 163, 175),
                Font = new Font("Segoe UI", 14F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand
            };
            _closeLabel.Click += (sender, args) =>
            {
                Hide();
                if (OnHidden != null) OnHidden();
            };

            Controls.Add(_pairLabel);
            Controls.Add(_rateLabel);
            Controls.Add(_changeLabel);
            Controls.Add(_chart);
            Controls.Add(_closeLabel);

            AttachDrag(this);
            foreach (Control control in Controls) AttachDrag(control);
        }

        private void MakeRounded()
        {
            using (GraphicsPath path = new GraphicsPath())
            {
                int r = 16;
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
                if (args.Button != MouseButtons.Left || control == _closeLabel) return;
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
        }

        public void UpdateData(decimal rate, string pair, List<decimal> history, int digits)
        {
            string format = "0." + new string('0', digits < 1 || digits > 6 ? 3 : digits);
            _pairLabel.Text = pair + " · 实时汇率";
            _rateLabel.Text = rate.ToString(format, CultureInfo.InvariantCulture);
            _chart.SetPoints(history);

            if (history == null || history.Count < 2)
            {
                _changeLabel.Text = "历史数据不足";
                _changeLabel.ForeColor = Color.FromArgb(156, 163, 175);
                return;
            }

            decimal first = history[0];
            decimal diff = rate - first;
            decimal percent = first == 0 ? 0 : diff / first * 100M;
            bool rising = diff >= 0;
            _changeLabel.ForeColor = rising ? Color.FromArgb(248, 113, 113) : Color.FromArgb(52, 211, 153);
            _changeLabel.Text = string.Format(CultureInfo.InvariantCulture,
                "{0}{1} ({0}{2:0.00}%) · 近 {3} 个点",
                rising ? "↑ " : "↓ ",
                diff.ToString(format, CultureInfo.InvariantCulture),
                percent,
                history.Count);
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
