#requires -Version 5.1
# Launch the real NyxWeave app in --autotest mode: it seeds demo data, clicks through every feature,
# captures a screenshot per step, writes manifest.json, then exits with 0 (all pass) or 1.
param(
  [Parameter(Mandatory=$true)][string]$Exe,
  [Parameter(Mandatory=$true)][string]$Out
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$hdir = Join-Path $env:TEMP ('nyx_auto_' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $hdir | Out-Null
$env:NYXWEAVE_HOME = $hdir
$env:NYXWEAVE_AUTOTEST = $Out
if (-not (Test-Path $Exe)) { Write-Error "exe not found: $Exe"; exit 2 }
$p = Start-Process -FilePath $Exe -ArgumentList '--autotest' -PassThru
if (-not $p.WaitForExit(120000)) { try { Stop-Process -Id $p.Id -Force } catch {}; Write-Error 'autotest timed out'; exit 1 }
Write-Host "[ui-autotest] exit=$($p.ExitCode)"
$mf = Join-Path $Out 'manifest.json'
if (Test-Path $mf) { Write-Host "[ui-autotest] manifest OK: $mf"; Write-Host ("[ui-autotest] pngs=" + (Get-ChildItem $Out -Filter *.png).Count) }
exit $p.ExitCode
