using System.IO;
using System.Threading;
using NyxWeave.App.Runtime;
using NyxWeave.App.Services;

namespace NyxWeave.App;

internal static class Program
{
    private const string MutexName = @"Local\NyxWeave.SingleInstance";

    [STAThread]
    private static void Main(string[] args)
    {
        // 无头自测：在隔离的临时数据目录里跑，先设 env 再触碰 AppPaths。
        if (args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            var home = Environment.GetEnvironmentVariable("NYXWEAVE_HOME");
            if (string.IsNullOrWhiteSpace(home))
            {
                home = Path.Combine(Path.GetTempPath(), "nyx_selftest_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Environment.SetEnvironmentVariable("NYXWEAVE_HOME", home);
            }
            Directory.CreateDirectory(home);
            AllocConsole();
            Console.WriteLine("[NyxWeave selftest] temp home = " + home);
            var resultFile = Environment.GetEnvironmentVariable("NYXWEAVE_SELFTEST_RESULT");
            if (string.IsNullOrEmpty(resultFile)) resultFile = Path.Combine(home, "selftest_result.json");
            Environment.SetEnvironmentVariable("NYXWEAVE_SELFTEST_RESULT", resultFile);
            int code = SelfTest.RunAsync().GetAwaiter().GetResult();
            Console.WriteLine("[NyxWeave selftest] exit=" + code);
            try { FreeConsole(); } catch { }
            Environment.ExitCode = code;
            return;
        }

        bool seedDemo = args.Any(a => a.Equals("--seed-demo", StringComparison.OrdinalIgnoreCase));
        bool autotest = args.Any(a => a.Equals("--autotest", StringComparison.OrdinalIgnoreCase));

        if (autotest && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NYXWEAVE_HOME")))
        {
            var h = Path.Combine(Path.GetTempPath(), "nyx_autotest_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(h);
            Environment.SetEnvironmentVariable("NYXWEAVE_HOME", h);
        }

        try { Directory.CreateDirectory(AppPaths.Root); } catch { }
        AppLog.Log = new Logger(AppPaths.Logs);

        string? autotestOut = null;
        if (autotest)
        {
            autotestOut = Environment.GetEnvironmentVariable("NYXWEAVE_AUTOTEST");
            if (string.IsNullOrEmpty(autotestOut)) autotestOut = Path.Combine(AppPaths.Root, "autotest");
            Directory.CreateDirectory(autotestOut);
        }

        // 演示种子：写入示例数据（用于展示完整界面；配合 NYXWEAVE_HOME 指向独立目录）
        if (seedDemo || autotest)
        {
            try { Demo.SeedAsync().GetAwaiter().GetResult(); } catch (Exception ex) { AppLog.Error("seed 失败", ex); }
        }

        using var mutex = new Mutex(true, MutexName, out bool isNew);
        if (!isNew)
        {
            // 已有实例：尝试唤起其窗口后退出（最佳努力）。
            try { BringExistingToFront(); } catch { }
            AppLog.Warn("检测到已有 NyxWeave 实例，本次启动退出。");
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

        bool minimized = !autotest && args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        var form = new MainForm(startMinimized: minimized, autotestOut: autotestOut);
        try { form.Run(); }
        catch (Exception ex) { AppLog.Error("主窗异常退出", ex); }
    }

    private static void BringExistingToFront()
    {
        // 简单实现：广播一个自定义窗口消息，激活已有实例的主窗。
        var hwnd = FindExistingWindow("NyxWeaveMainWindow");
        if (hwnd != IntPtr.Zero)
        {
            ShowWindow(hwnd, 9 /*SW_RESTORE*/);
            SetForegroundWindow(hwnd);
        }
    }

    private static IntPtr FindExistingWindow(string title) => IntPtr.Zero; // 交由托盘手动操作，简化处理
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool AllocConsole();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool FreeConsole();
}
