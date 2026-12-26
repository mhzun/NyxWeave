using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using NyxWeave.Core;

namespace NyxWeave.App.Services;

/// <summary>
/// 应用内 UI 自动化：在真实 WebView2 里逐步执行 JS（模拟用户点击/切换），每步 PrintWindow 截图，
/// 产出一份带断言结果的清单。用于"把全部功能真机跑一遍"的可视化回归。
/// </summary>
public static class UiAuto
{
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr c, uint f);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int l, t, rt, b; }

    private static bool Shot(IntPtr hwnd, string path)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (!GetWindowRect(hwnd, out var r)) return false;
        int w = r.rt - r.l, h = r.b - r.t;
        if (w <= 0 || h <= 0) return false;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            var dc = g.GetHdc();
            bool ok = PrintWindow(hwnd, dc, 2);
            g.ReleaseHdc(dc);
            if (!ok) return false;
        }
        bmp.Save(path, ImageFormat.Png);
        return true;
    }

    public sealed record Step(string Name, string Js, int WaitMs, bool Screenshot, string? AssertContains = null);

    public sealed class Result { public string Name = ""; public string? Value; public bool Shot; public string? Png; public bool Pass = true; public string? Note; }

    public static async Task<int> RunAsync(CoreWebView2 core, IntPtr hwnd, string outDir, CancellationToken ct)
    {
        Directory.CreateDirectory(outDir);
        var steps = new List<Step>
        {
            // 浅色模式整页
            new("00-light-theme", "Folio.theme.set('light'); document.documentElement.setAttribute('data-folio-theme','light'); 'LIGHT'", 300, false, "LIGHT"),
            new("01-light-todos", "setView('todos'); document.querySelectorAll('#todosList .card').length", 500, true, null),
            new("02-light-tasks", "setView('tasks'); document.querySelectorAll('#tasksList .card').length", 500, true, null),
            new("03-light-notes", "setView('notes'); document.querySelectorAll('#notesList .card').length", 500, true, null),
            new("04-light-clipboard", "setView('clipboard'); document.querySelectorAll('#clipList .card').length", 500, true, null),
            new("05-light-settings", "setView('settings'); document.querySelectorAll('#settingsBody .f-section').length", 600, true, null),

            // 功能性断言：滚动 / 弹窗 / 标签切换（真失效就会失败）
            new("06-scroll-check", "setView('settings'); var m=document.querySelector('.f-main'); m.scrollTop=0; m.scrollTop=3000; 'SCROLLABLE='+(m.scrollTop>0)+' at='+m.scrollTop", 400, true, "SCROLLABLE=true"),
            new("07-add-todo-modal", "document.getElementById('btnAddTodo').click(); 'MODAL='+(document.querySelector('.f-modal')?'yes':'no')", 500, true, "MODAL=yes"),
            new("08-close-modal", "document.querySelector('.f-modal-mask')?.remove(); 'CLOSED='+(document.querySelector('.f-modal')?'still':'gone')", 300, false, "gone"),
            new("09-tab-switch", "setView('notes'); 'VIEW='+(document.getElementById('view-notes').hidden?'hidden':'shown')", 400, false, "shown"),

            // 深色模式
            new("10-dark-todos", "Folio.theme.set('dark'); document.documentElement.setAttribute('data-folio-theme','dark'); setView('todos'); 'DARK'", 500, true, null),
            new("11-dark-settings", "setView('settings'); 'settings-dark'", 500, true, null),
            new("12-dark-sync", "setView('settings'); var e=document.getElementById('btnSyncNow'); if(e) e.scrollIntoView({block:'center'}); 'syncview'", 500, true, null),
            new("13-light-dropdown", "Folio.theme.set('light'); setView('todos'); var b=document.querySelector('.f-dd__btn'); if(b) b.click(); 'OPEN='+(document.querySelector('.f-dd.is-open')?'yes':'no')", 400, true, "OPEN=yes"),
            new("14-dd-modal", "document.querySelector('.f-dd__btn')?.click(); openTodoEditor(null); 'DDMODAL='+(document.querySelectorAll('.f-modal .f-dd').length)", 500, true, "DDMODAL=2"),
            new("15-close-modal", "document.querySelector('.f-modal-mask')?.remove(); 'closed'", 250, false, null),
            new("16-dd-flip", "openTodoEditor(null); var b=document.querySelector('.f-modal .f-dd__btn'); if(b)b.click(); var m=document.querySelector('.f-modal .f-dd.is-open .f-dd__menu'); var r=m?m.getBoundingClientRect():null; 'DDPOS='+(r?Math.round(r.left)+','+Math.round(r.top)+' w'+Math.round(r.width):'none')+' inView='+(r? (r.bottom<=innerHeight+1 && r.top>=-1):false)", 400, true, "inView=true"),
        };

        var results = new List<Result>();
        foreach (var s in steps)
        {
            ct.ThrowIfCancellationRequested();
            var res = new Result { Name = s.Name };
            try
            {
                string raw = await core.ExecuteScriptAsync(s.Js);
                res.Value = raw;
                // 简单断言：若声明 AssertContains 则检查
                if (s.AssertContains is not null) res.Pass = (raw ?? "").Contains(s.AssertContains);
            }
            catch (Exception ex) { res.Pass = false; res.Note = ex.Message; }

            if (s.Screenshot)
            {
                var png = Path.Combine(outDir, s.Name + ".png");
                await Task.Delay(s.WaitMs, ct);
                res.Shot = Shot(hwnd, png);
                if (res.Shot) res.Png = png;
            }
            else await Task.Delay(s.WaitMs, ct);

            results.Add(res);
        }

        // 写清单
        var manifest = new { ok = results.All(r => r.Pass), steps = results.Select(r => new { name = r.Name, pass = r.Pass, value = r.Value, screenshot = r.Png, note = r.Note }) };
        await File.WriteAllTextAsync(Path.Combine(outDir, "manifest.json"),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), ct);

        Console.WriteLine("[ui-auto] steps=" + results.Count + " pass=" + results.Count(r => r.Pass) + " shots=" + results.Count(r => r.Shot));
        return results.All(r => r.Pass) ? 0 : 1;
    }
}
