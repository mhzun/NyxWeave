#requires -Version 5.1
# NyxWeave GUI smoke: launch window, wait for WebView2 render, capture screenshot, close.
# Uses an isolated temp NYXWEAVE_HOME so real data/autostart are untouched.
param(
  [string]$Exe = (Join-Path $PSScriptRoot '..\src\NyxWeave.App\bin\Debug\net8.0-windows\NyxWeave.exe'),
  [int]$WaitMs = 8000,
  [string]$OutDir = (Join-Path $env:TEMP ('nyx_smoke_' + (Get-Date -Format yyyyMMdd_HHmmss)))
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$env:NYXWEAVE_HOME = $OutDir
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

if (-not (Test-Path $Exe)) { Write-Error "exe not found: $Exe"; exit 2 }
Write-Host "[smoke] exe=$Exe"
Write-Host "[smoke] home=$OutDir"

Add-Type -AssemblyName System.Drawing
$src = @'
using System;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Drawing.Imaging;
public static class NyxWin {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int left, top, right, bottom; }
  public static bool Capture(IntPtr hwnd, string path) {
    if (hwnd == IntPtr.Zero) return false;
    RECT r; if (!GetWindowRect(hwnd, out r)) return false;
    int w = r.right - r.left, h = r.bottom - r.top;
    if (w <= 0 || h <= 0) return false;
    using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb)) {
      using (var g = Graphics.FromImage(bmp)) {
        IntPtr hdc = g.GetHdc();
        bool ok = PrintWindow(hwnd, hdc, 2);
        g.ReleaseHdc(hdc);
        if (!ok) return false;
      }
      bmp.Save(path, ImageFormat.Png);
    }
    return true;
  }
}
'@
Add-Type -TypeDefinition $src -ReferencedAssemblies System.Drawing

$p = Start-Process -FilePath $Exe -PassThru
Write-Host "[smoke] started PID=$($p.Id)"
Start-Sleep -Milliseconds $WaitMs

$p.Refresh()
$hwnd = $p.MainWindowHandle
$png = Join-Path $OutDir 'window.png'
$captured = $false
if ($hwnd -ne [IntPtr]::Zero) {
  $captured = [NyxWin]::Capture($hwnd, $png)
  Write-Host "[smoke] PrintWindow hwnd=$hwnd captured=$captured"
} else {
  Write-Host '[smoke] MainWindowHandle is 0 (window not shown / hidden to background)'
}

$log = Get-ChildItem -Path (Join-Path $OutDir 'logs') -Filter *.log -ErrorAction SilentlyContinue | Select-Object -Last 1
if ($log) { Write-Host '[smoke] ---- last log ----'; Get-Content -LiteralPath $log.FullName -Tail 15 }

try {
  if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; Write-Host "[smoke] stopped PID=$($p.Id)" }
} catch { Write-Host "[smoke] stop error: $($_.Exception.Message)" }

if ($captured -and (Test-Path $png)) {
  $sz = (Get-Item $png).Length
  Write-Host "[smoke] screenshot bytes=$sz OUT=$png"
  exit 0
} else {
  Write-Host '[smoke] no screenshot captured, exit 1'
  exit 1
}
