using Microsoft.Win32;
using NyxWeave.App.Runtime;

namespace NyxWeave.App.Services;

/// <summary>开机自启：写/删当前用户 Run 注册表项。失败仅记录，不崩溃。</summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NyxWeave";

    public static bool IsEnabled()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return k?.GetValue(ValueName) is not null;
        }
        catch { return false; }
    }

    public static bool Set(bool on, string exePath)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                          ?? Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (k is null) return false;
            if (on)
            {
                var quoted = "\"" + exePath + "\" --minimized";
                k.SetValue(ValueName, quoted);
                Logger0("已开启开机自启 -> " + quoted);
            }
            else
            {
                if (k.GetValue(ValueName) is not null) k.DeleteValue(ValueName, false);
                Logger0("已关闭开机自启");
            }
            return true;
        }
        catch (Exception ex) { Logger0("设置自启失败：" + ex.Message); return false; }
    }

    private static void Logger0(string m) => AppLog.Log?.Info(m);
}
