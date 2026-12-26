using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using NyxWeave.Core;
using NyxWeave.App.Runtime;

namespace NyxWeave.App.Services;

/// <summary>
/// 剪贴板历史监听：挂到宿主窗口句柄上接收 WM_CLIPBOARDUPDATE，读取文本/图片，去重入库，超限裁剪。
/// 仅在设置开启时启用。程序化写回剪贴板时可短暂抑制以避免自触发。
/// </summary>
public sealed class ClipboardMonitor : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private sealed class Listener : NativeWindow
    {
        public Action? OnUpdate;
        public Listener(IntPtr h) => AssignHandle(h);
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_CLIPBOARDUPDATE) OnUpdate?.Invoke();
            base.WndProc(ref m);
        }
    }

    private readonly IStorageProvider _store;
    private readonly Func<AppSettings> _settings;
    private readonly Logger _log;
    private Listener? _listener;
    private IntPtr _hwnd = IntPtr.Zero;
    private bool _listening;
    private string? _lastHash;
    private volatile bool _suppress;

    public event Action<ClipboardEntry>? EntryAdded;

    public ClipboardMonitor(IStorageProvider store, Func<AppSettings> settings, Logger log)
    { _store = store; _settings = settings; _log = log; }

    /// <summary>绑定宿主窗口句柄；按当前设置决定是否开始监听。</summary>
    public void Attach(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _listener ??= new Listener(hwnd);
        _listener.OnUpdate = () => _ = CaptureAsync();
        SetEnabled(_settings().ClipboardMonitorEnabled);
    }

    /// <summary>运行时启停监听（用已绑定句柄）。</summary>
    public void SetEnabled(bool enabled)
    {
        if (_hwnd == IntPtr.Zero) return;
        if (enabled && !_listening) { AddClipboardFormatListener(_hwnd); _listening = true; _log.Info("剪贴板监听已启用"); }
        else if (!enabled && _listening) { try { RemoveClipboardFormatListener(_hwnd); } catch { } _listening = false; _log.Info("剪贴板监听已停用"); }
    }

    public void Detach()
    {
        if (_listening) { try { RemoveClipboardFormatListener(_hwnd); } catch { } _listening = false; }
        _listener = null;
    }

    /// <summary>由本程序写剪贴板时调用，抑制随之而来的更新事件。</summary>
    public void SuppressNext() => _suppress = true;

    private async Task CaptureAsync()
    {
        if (_suppress) { _suppress = false; return; }
        var s = _settings();
        if (!s.ClipboardMonitorEnabled) return;
        try
        {
            ClipboardEntry? entry = null;
            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText();
                if (!string.IsNullOrEmpty(text))
                {
                    var hash = IdGen.Hash(text);
                    if (hash == _lastHash) return; // 连续同内容跳过
                    _lastHash = hash;
                    entry = new ClipboardEntry { Kind = ClipboardKind.Text, Text = text, Hash = hash, Preview = Trim(text), LastSource = "clipboard" };
                }
            }
            else if (s.ClipboardKeepImages && Clipboard.ContainsImage())
            {
                var img = Clipboard.GetImage();
                if (img is not null)
                {
                    var path = Path.Combine(AppPaths.ClipboardImages, IdGen.New() + ".png");
                    img.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    var hash = IdGen.Hash(path + img.Width + "x" + img.Height);
                    if (hash == _lastHash) { img.Dispose(); return; }
                    _lastHash = hash;
                    entry = new ClipboardEntry { Kind = ClipboardKind.Image, ImagePath = path, Preview = $"{img.Width}x{img.Height}", Hash = hash, LastSource = "clipboard" };
                    img.Dispose();
                }
            }

            if (entry is not null)
            {
                await _store.AddClipboardAsync(entry);
                await TrimAsync(s.ClipboardMaxItems);
                EntryAdded?.Invoke(entry);
            }
        }
        catch (Exception ex)
        {
            _log.Warn("剪贴板捕获失败（忽略）：" + ex.Message);
        }
    }

    private async Task TrimAsync(int max)
    {
        try
        {
            var all = await _store.ListClipboardAsync(max + 50);
            if (all.Count > max)
                foreach (var extra in all.Skip(max))
                    await _store.DeleteClipboardAsync(extra.Id);
        }
        catch { }
    }

    private static string Trim(string s) => s.Length <= 120 ? s : s[..120] + "…";

    public void Dispose() => Detach();
}
