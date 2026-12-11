using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace RateMonitor
{
    /// <summary>
    /// 贴在任务栏通知区域左侧的透明文字条。不是 DeskBand：Win10/Win11 都能用，
    /// 优先按窗口句柄精确定位，找不到时退回“距右边缘固定偏移”。
    /// </summary>
    public class TaskbarTextForm : Form
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uCallbackMessage;
            public int uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        private const int ABM_GETTASKBARPOS = 0x00000005;
        private const int ABE_LEFT = 0;
        private const int ABE_TOP = 1;
        private const int ABE_RIGHT = 2;
        private const int ABE_BOTTOM = 3;

        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SHAppBarMessage(int dwMessage, ref APPBARDATA pData);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string windowName);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder className, int maxCount);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern uint GetPixel(IntPtr hdc, int x, int y);

        private readonly Timer _repositionTimer;
        private readonly ContextMenuStrip _menu;
        private string _text = "";
        private int _rightOffset = 260;
        private Color _textColor = Color.FromArgb(245, 245, 245);

        public Action OnHidden { get; set; }
        public Action OnOpenSettings { get; set; }

        public TaskbarTextForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            // WinForms 的 Form.BackColor 不接受带 alpha 的透明色（会抛 ArgumentException），
            // 必须用 TransparencyKey + 一个不透明的关键色实现透明背景。
            AllowTransparency = true;
            BackColor = Color.FromArgb(1, 2, 3);
            TransparencyKey = Color.FromArgb(1, 2, 3);
            Font = new Font("Segoe UI", 9F);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.DoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);

            _menu = new ContextMenuStrip();
            _menu.Items.Add("隐藏任务栏文字条", null, (sender, args) =>
            {
                Hide();
                if (OnHidden != null) OnHidden();
            });
            _menu.Items.Add("设置…", null, (sender, args) =>
            {
                if (OnOpenSettings != null) OnOpenSettings();
            });
            ContextMenuStrip = _menu;

            Size = new Size(160, 22);

            _repositionTimer = new Timer { Interval = 2000 };
            _repositionTimer.Tick += (sender, args) => Reposition();
            _repositionTimer.Start();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE：不进 Alt+Tab，也不抢焦点。
                cp.ExStyle |= 0x00000080 | 0x08000000;
                return cp;
            }
        }

        public void SetRightOffset(int value)
        {
            _rightOffset = Math.Max(60, Math.Min(1000, value));
            Reposition();
        }

        public void SetText(string text)
        {
            _text = string.IsNullOrEmpty(text) ? "" : text;
            int width = MeasureWidth(_text);
            if (Size.Width != width) Size = new Size(width, 22);
            Reposition();
            Invalidate();
        }

        private static int MeasureWidth(string text)
        {
            using (Bitmap bitmap = new Bitmap(1, 1))
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (Font font = new Font("Segoe UI", 9F))
            {
                return (int)Math.Ceiling(graphics.MeasureString(text, font).Width) + 18;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (string.IsNullOrEmpty(_text)) return;
            using (Brush brush = new SolidBrush(_textColor))
            using (StringFormat format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            })
            {
                e.Graphics.DrawString(_text, Font, brush, new RectangleF(0, 0, Width, Height), format);
            }
        }

        private void Reposition()
        {
            if (IsDisposed) return;

            APPBARDATA data = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)) };
            int taskbarLeft, taskbarTop, taskbarRight, taskbarHeight, edge;
            if (SHAppBarMessage(ABM_GETTASKBARPOS, ref data) != IntPtr.Zero)
            {
                taskbarLeft = data.rc.Left;
                taskbarTop = data.rc.Top;
                taskbarRight = data.rc.Right;
                taskbarHeight = data.rc.Bottom - data.rc.Top;
                edge = data.uEdge;
            }
            else
            {
                Screen screen = Screen.PrimaryScreen;
                taskbarLeft = screen.Bounds.Left;
                taskbarTop = screen.WorkingArea.Bottom;
                taskbarRight = screen.Bounds.Right;
                taskbarHeight = screen.Bounds.Bottom - screen.WorkingArea.Bottom;
                edge = ABE_BOTTOM;
            }
            if (taskbarHeight <= 0) taskbarHeight = 40;

            // 任务栏自动隐藏并收起时，跟着隐藏，避免文字漂在桌面上。
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero)
            {
                RECT trayRect;
                if (GetWindowRect(tray, out trayRect) && trayRect.Bottom - trayRect.Top <= 6)
                {
                    Hide();
                    return;
                }
            }
            if (!Visible) Show();

            int anchorX = int.MinValue;
            if (tray != IntPtr.Zero)
            {
                IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
                if (notify != IntPtr.Zero) anchorX = ValidLeft(notify, taskbarLeft, taskbarRight);

                if (anchorX == int.MinValue)
                {
                    IntPtr clock = FindChildByClass(tray, "TrayClockWClass");
                    if (clock != IntPtr.Zero) anchorX = ValidLeft(clock, taskbarLeft, taskbarRight);
                }
                if (anchorX == int.MinValue)
                {
                    IntPtr toolbar = FindChildByClass(tray, "ToolbarWindow32");
                    if (toolbar != IntPtr.Zero) anchorX = ValidLeft(toolbar, taskbarLeft, taskbarRight);
                }
            }
            if (anchorX == int.MinValue) anchorX = taskbarRight - _rightOffset;

            int x;
            int y;
            if (edge == ABE_LEFT || edge == ABE_RIGHT)
            {
                // 竖排任务栏：贴在任务栏底边，水平方向仍按时钟左侧逻辑计算。
                x = Math.Max(taskbarLeft, Math.Min(anchorX - Width - 6, taskbarRight - Width));
                y = taskbarTop + Math.Max(0, data.rc.Bottom - data.rc.Top - Height - 6);
            }
            else
            {
                x = Math.Max(taskbarLeft, anchorX - Width - 6);
                y = taskbarTop + (taskbarHeight - Height) / 2;
            }

            if (Location.X != x || Location.Y != y) Location = new Point(x, y);

            Color color = SampleTaskbarTextColor(Math.Max(0, anchorX - 3), y + Height / 2);
            if (color != _textColor)
            {
                _textColor = color;
                Invalidate();
            }
        }

        private static int ValidLeft(IntPtr handle, int taskbarLeft, int taskbarRight)
        {
            RECT rect;
            if (!GetWindowRect(handle, out rect)) return int.MinValue;
            if (rect.Left <= taskbarLeft || rect.Left >= taskbarRight) return int.MinValue;
            if (rect.Right - rect.Left <= 0) return int.MinValue;
            return rect.Left;
        }

        private static IntPtr FindChildByClass(IntPtr parent, string className)
        {
            IntPtr child = IntPtr.Zero;
            while ((child = FindWindowEx(parent, child, null, null)) != IntPtr.Zero)
            {
                StringBuilder buffer = new StringBuilder(128);
                GetClassName(child, buffer, buffer.Capacity);
                if (string.Equals(buffer.ToString(), className, StringComparison.OrdinalIgnoreCase)) return child;
                IntPtr nested = FindChildByClass(child, className);
                if (nested != IntPtr.Zero) return nested;
            }
            return IntPtr.Zero;
        }

        private static Color SampleTaskbarTextColor(int x, int y)
        {
            try
            {
                IntPtr dc = GetDC(IntPtr.Zero);
                if (dc == IntPtr.Zero) return Color.FromArgb(245, 245, 245);
                uint pixel = GetPixel(dc, x, y);
                ReleaseDC(IntPtr.Zero, dc);
                int r = (int)(pixel & 0xFF);
                int g = (int)((pixel >> 8) & 0xFF);
                int b = (int)((pixel >> 16) & 0xFF);
                double luminance = 0.299 * r + 0.587 * g + 0.114 * b;
                return luminance > 145
                    ? Color.FromArgb(25, 25, 25)
                    : Color.FromArgb(245, 245, 245);
            }
            catch
            {
                return Color.FromArgb(245, 245, 245);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _repositionTimer != null) _repositionTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
