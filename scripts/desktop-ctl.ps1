#requires -Version 5.1
<#
desktop-ctl.ps1 —— Windows 桌面自动化 harness（供 agent 操控电脑做端到端 UI 测试）。
能力：枚举窗口、按标题/hwnd 定位、激活、移动/缩放、真鼠标点击、键盘输入、窗口截图 / 全屏截图、等待窗口。
纯 ASCII，PS 5.1 兼容。每个命令用 -Cmd 选择。

示例：
  powershell -File desktop-ctl.ps1 -Cmd windows
  powershell -File desktop-ctl.ps1 -Cmd shot -Target "title:NyxWeave" -Out shot.png
  powershell -File desktop-ctl.ps1 -Cmd shot -Target fullscreen -Out screen.png
  powershell -File desktop-ctl.ps1 -Cmd move -Hwnd 12345 -X 100 -Y 80 -W 1280 -H 800
  powershell -File desktop-ctl.ps1 -Cmd activate -Hwnd 12345
  powershell -File desktop-ctl.ps1 -Cmd click -Hwnd 12345 -X 640 -Y 60     # 客户区坐标
  powershell -File desktop-ctl.ps1 -Cmd type -Text "hello"                 # 需目标已聚焦
  powershell -File desktop-ctl.ps1 -Cmd wait -Title "NyxWeave" -TimeoutSec 20
#>
param(
  [Parameter(Mandatory=$true)][string]$Cmd,
  [string]$Target,
  [long]$Hwnd = 0,
  [string]$Title,
  [string]$Out = "shot.png",
  [int]$X = 0, [int]$Y = 0, [int]$W = 0, [int]$H = 0,
  [string]$Text = "",
  [int]$TimeoutSec = 15,
  [int]$Double = 0,
  [int]$Button = 0   # 0=left 2=right
)
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
$src = @'
using System;using System.Text;using System.Runtime.InteropServices;
public class DC {
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
  [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool rep);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int l,t,r,b; }
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x,y; }
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);
  public const uint MD=0x0002, MU=0x0004, RD=0x0008, RU=0x0010, LBDOWN=0x0002, LBUP=0x0004, RBDOWN=0x0008, RBUP=0x0010;
  [DllImport("user32.dll",SetLastError=true)] public static extern short VkKeyScan(char c);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint f, IntPtr e);
  public static System.Collections.Generic.List<string[]> List() {
    var res = new System.Collections.Generic.List<string[]>();
    EnumWindows((h,l)=>{
      if(!IsWindowVisible(h)) return true;
      int len=GetWindowTextLength(h); if(len==0) return true;
      var sb=new StringBuilder(len+1); GetWindowText(h,sb,sb.Capacity);
      RECT r; GetWindowRect(h,out r); uint pid; GetWindowThreadProcessId(h,out pid);
      res.Add(new string[]{ ((long)h).ToString(), pid.ToString(), sb.ToString(), (r.r-r.l)+"x"+(r.b-r.t), r.l+","+r.t });
      return true;
    }, IntPtr.Zero);
    return res;
  }
  public static IntPtr Find(string sub) {
    IntPtr found=IntPtr.Zero;
    EnumWindows((h,l)=>{ if(!IsWindowVisible(h))return true;
      int len=GetWindowTextLength(h); var sb=new StringBuilder(len+1); GetWindowText(h,sb,sb.Capacity);
      if(sb.ToString().IndexOf(sub,StringComparison.OrdinalIgnoreCase)>=0){ found=h; return false; } return true; }, IntPtr.Zero);
    return found;
  }
}
'@
Add-Type -TypeDefinition $src -ReferencedAssemblies System.Drawing,System.Core

function Resolve-Hwnd {
  if ($Hwnd -ne 0) { return [IntPtr]$Hwnd }
  $t = $Target
  if (-not $t -and $Title) { $t = "title:$Title" }
  if ($t -like "hwnd:*") { return [IntPtr][long]($t.Substring(5)) }
  if ($t -like "title:*") { return [DC]::Find($t.Substring(6)) }
  return [IntPtr]::Zero
}

switch ($Cmd) {
  'windows' {
    $rows = [DC]::List()
    Write-Output "hwnd`tpid`tsize`tpos`ttitle"
    foreach ($r in $rows) { Write-Output ($r[0] + "`t" + $r[1] + "`t" + $r[3] + "`t" + $r[4] + "`t" + $r[2]) }
  }
  'find' {
    $sub = if ($Title) { $Title } elseif ($Target) { ($Target -replace '^title:','') } else { '' }
    $h = [DC]::Find($sub)
    Write-Output ("hwnd=" + [long]$h)
    if ($h -eq [IntPtr]::Zero) { exit 4 }
  }
  'shot' {
    $dir = Split-Path -Parent ([System.IO.Path]::GetFullPath($Out))
    if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    if ($Target -eq 'fullscreen') {
      $b = [System.Windows.Forms.SystemInformation]::VirtualScreen
      $bmp = New-Object System.Drawing.Bitmap($b.Width, $b.Height)
      $g = [System.Drawing.Graphics]::FromImage($bmp)
      $g.CopyFromScreen($b.X, $b.Y, 0, 0, $b.Size)
      $bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
      $g.Dispose(); $bmp.Dispose()
    } else {
      $h = Resolve-Hwnd
      if ($h -eq [IntPtr]::Zero) { Write-Output "ERR: window not found"; exit 3 }
      $r = New-Object DC+RECT
      [void][DC]::GetWindowRect($h, [ref]$r)
      $w = $r.r - $r.l; $ht = $r.b - $r.t
      $bmp = New-Object System.Drawing.Bitmap($w, $ht, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
      $g = [System.Drawing.Graphics]::FromImage($bmp)
      $dc = $g.GetHdc(); [void][DC]::PrintWindow($h, $dc, 2); $g.ReleaseHdc($dc)
      $g.Dispose(); $bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    }
    Write-Output ("saved " + $Out + " bytes=" + (Get-Item $Out).Length)
  }
  'activate' {
    $h = Resolve-Hwnd
    if ($h -eq [IntPtr]::Zero) { Write-Output "ERR: not found"; exit 3 }
    [void][DC]::ShowWindow($h, 9)   # SW_RESTORE
    [void][DC]::SetForegroundWindow($h)
    Start-Sleep -Milliseconds 300
    Write-Output ("active=" + [long][DC]::GetForegroundWindow())
  }
  'move' {
    $h = Resolve-Hwnd
    if ($h -eq [IntPtr]::Zero) { Write-Output "ERR: not found"; exit 3 }
    [void][DC]::MoveWindow($h, $X, $Y, $W, $H, $true)
    Start-Sleep -Milliseconds 250
    $r = New-Object DC+RECT; [void][DC]::GetWindowRect($h, [ref]$r)
    Write-Output ("moved rect=" + ($r.r-$r.l) + "x" + ($r.b-$r.t) + " @ " + $r.l + "," + $r.t)
  }
  'click' {
    $h = Resolve-Hwnd
    if ($h -eq [IntPtr]::Zero) { Write-Output "ERR: not found"; exit 3 }
    [void][DC]::SetForegroundWindow($h)
    Start-Sleep -Milliseconds 120
    $p = New-Object DC+POINT; $p.x = $X; $p.y = $Y
    [void][DC]::ClientToScreen($h, [ref]$p)
    $old = New-Object DC+POINT; [void][DC]::GetCursorPos([ref]$old)
    [void][DC]::SetCursorPos($p.x, $p.y); Start-Sleep -Milliseconds 60
    if ($Button -eq 2) { [DC]::mouse_event([DC]::RBDOWN,0,0,0,[IntPtr]::Zero); [DC]::mouse_event([DC]::RBUP,0,0,0,[IntPtr]::Zero) }
    else {
      [DC]::mouse_event([DC]::LBDOWN,0,0,0,[IntPtr]::Zero); [DC]::mouse_event([DC]::LBUP,0,0,0,[IntPtr]::Zero)
      if ($Double -eq 1) { Start-Sleep -Milliseconds 60; [DC]::mouse_event([DC]::LBDOWN,0,0,0,[IntPtr]::Zero); [DC]::mouse_event([DC]::LBUP,0,0,0,[IntPtr]::Zero) }
    }
    [void][DC]::SetCursorPos($old.x, $old.y)
    Write-Output ("clicked screen " + $p.x + "," + $p.y)
  }
  'type' {
    foreach ($ch in $Text.ToCharArray()) {
      $vk = [DC]::VkKeyScan($ch)
      if ($vk -ne -1) { [DC]::keybd_event([byte]($vk -band 0xFF),0,0,[IntPtr]::Zero); [DC]::keybd_event([byte]($vk -band 0xFF),0,2,[IntPtr]::Zero) }
      Start-Sleep -Milliseconds 12
    }
    Write-Output ("typed " + $Text.Length + " chars")
  }
  'wait' {
    $sub = if ($Title) { $Title } else { ($Target -replace '^title:','') }
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    $found = [IntPtr]::Zero
    while ((Get-Date) -lt $deadline) { $found = [DC]::Find($sub); if ($found -ne [IntPtr]::Zero) { break }; Start-Sleep -Milliseconds 300 }
    Write-Output ("hwnd=" + [long]$found)
    if ($found -eq [IntPtr]::Zero) { exit 4 }
  }
  default { Write-Output "unknown cmd $Cmd"; exit 2 }
}
