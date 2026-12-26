#requires -Version 5.1
# Headless Edge screenshot. Isolated user-data-dir; never touches the user's browser.
param(
  [Parameter(Mandatory=$true)][string]$Url,
  [Parameter(Mandatory=$true)][string]$Out,
  [int]$Width = 1000,
  [int]$Height = 680,
  [int]$Scale = 1,
  [int]$Budget = 4000,
  [string]$EdgePath = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe',
  [string]$UDDir = (Join-Path $env:TEMP ('nyx_udd_' + [Guid]::NewGuid().ToString('N')))
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Out) | Out-Null
if (-not (Test-Path $EdgePath)) {
  $alt = 'C:\Program Files\Microsoft\Edge\Application\msedge.exe'
  if (Test-Path $alt) { $EdgePath = $alt } else { Write-Error "Edge not found"; exit 2 }
}
$args = @(
  '--headless=new','--disable-gpu','--hide-scrollbars','--no-first-run',
  ('--force-device-scale-factor='+$Scale),
  ('--virtual-time-budget='+$Budget),
  ('--user-data-dir='+$UDDir),
  ('--window-size='+$Width+','+$Height),
  ('--screenshot='+$Out),
  $Url
)
$p = Start-Process -FilePath $EdgePath -ArgumentList $args -PassThru -Wait
if (-not (Test-Path $Out)) { Write-Host "[shot] FAILED (no file)"; exit 1 }
Write-Host ("[shot] ok " + $Out + " bytes=" + (Get-Item $Out).Length)
