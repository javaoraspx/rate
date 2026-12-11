using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RateMonitor
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main()
        {
            // 任务栏文字条按屏幕像素定位，必须关闭 DPI 虚拟化，否则高分屏会错位。
            try { SetProcessDPIAware(); } catch { /* 老系统忽略 */ }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayApplicationContext());
        }
    }
}
