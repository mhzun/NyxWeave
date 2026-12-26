#requires -Version 5.1
# Assemble an Android SDK from China-reachable mirrors (Tencent) into G:\android-sdk.
# JDK 17 must be installed. ASCII-only output so PS 5.1 default codepage parses it.
$ErrorActionPreference = 'Stop'
$SDK = 'G:\android-sdk'
$M   = 'https://mirrors.cloud.tencent.com/AndroidSDK'
$work = 'G:\android-sdk-dl'
New-Item -ItemType Directory -Force -Path $SDK, "$SDK\cmdline-tools", "$SDK\platforms", "$SDK\build-tools", "$SDK\platform-tools", $work | Out-Null

function Grab($file) {
  $out = Join-Path $work $file
  if (-not (Test-Path $out) -or (Get-Item $out).Length -lt 1000) {
    Write-Host "[dl] $file"
    Invoke-WebRequest -Uri "$M/$file" -OutFile $out -TimeoutSec 1800
  } else { Write-Host "[cache] $file" }
  return $out
}

# 1) cmdline-tools -> SDK\cmdline-tools\latest
$z = Grab 'commandlinetools-win-11076708_latest.zip'
$tmp = "$work\cmdline"; if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
Expand-Archive $z -DestinationPath $tmp -Force
$inner = Get-ChildItem $tmp -Directory | Select-Object -First 1   # has 'bin'
$destLatest = "$SDK\cmdline-tools\latest"
if (Test-Path $destLatest) { Remove-Item $destLatest -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Split-Path $destLatest) | Out-Null
Move-Item $inner.FullName $destLatest
Write-Host "[ok] cmdline-tools -> $destLatest"

# 2) platform android-35
$z = Grab 'platform-35_r02.zip'
$tmp = "$work\plat"; if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
Expand-Archive $z -DestinationPath $tmp -Force
$pdir = Get-ChildItem $tmp -Directory | Select-Object -First 1
$target = "$SDK\platforms\android-35"
if (Test-Path $target) { Remove-Item $target -Recurse -Force }
Move-Item $pdir.FullName $target
Write-Host "[ok] platform android-35 -> $target (android.jar: $(Test-Path "$target\android.jar"))"

# 3) build-tools 34.0.0
$z = Grab 'build-tools_r34-windows.zip'
$tmp = "$work\bt"; if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
Expand-Archive $z -DestinationPath $tmp -Force
$bdir = Get-ChildItem $tmp -Directory | Select-Object -First 1
$btarget = "$SDK\build-tools\34.0.0"
if (Test-Path $btarget) { Remove-Item $btarget -Recurse -Force }
Move-Item $bdir.FullName $btarget
Write-Host "[ok] build-tools 34.0.0 -> $btarget (aapt2: $(Test-Path "$btarget\aapt2.exe"))"

# 4) platform-tools (adb)
$z = Grab 'platform-tools_r34.0.5-windows.zip'
$tmp = "$work\pt"; if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
Expand-Archive $z -DestinationPath $tmp -Force
$ptdir = Get-ChildItem $tmp -Directory | Select-Object -First 1
$pttarget = "$SDK\platform-tools"
if (Test-Path "$pttarget\adb.exe") { Remove-Item "$pttarget\*" -Recurse -Force -EA SilentlyContinue } else { New-Item -ItemType Directory -Force -Path $pttarget | Out-Null }
Copy-Item "$($ptdir.FullName)\*" $pttarget -Recurse -Force
Write-Host "[ok] platform-tools -> adb: $(Test-Path "$pttarget\adb.exe")"

[Environment]::SetEnvironmentVariable('ANDROID_HOME', $SDK, 'User')
$env:ANDROID_HOME = $SDK
Write-Host "`n[done] ANDROID_HOME=$SDK"
Write-Host "layout:"; Get-ChildItem $SDK | Select-Object Name | ForEach-Object { "  " + $_.Name }
