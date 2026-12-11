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

            // 任何未捕获异常都写进日志，避免像 v1.4.0 那样静默崩溃、排查无门。
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (sender, args) =>
                AppSettings.Log("界面未捕获异常：" + args.Exception);
            AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
            {
                Exception error = args.ExceptionObject as Exception;
                AppSettings.Log("进程未捕获异常：" + (error == null ? args.ExceptionObject.ToString() : error.ToString()));
            };

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayApplicationContext());
        }
    }
}
