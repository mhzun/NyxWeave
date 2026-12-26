#requires -Version 5.1
# Launch NyxWeave (Debug by default).
param([string]$Configuration = 'Debug', [string[]]$Args)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root "src\NyxWeave.App\bin\$Configuration\net8.0-windows\NyxWeave.exe"
if (-not (Test-Path $exe)) { Write-Error "exe not found; run scripts\build.ps1 first"; exit 2 }
Write-Host "[run] $exe"
if ($Args) { Start-Process -FilePath $exe -ArgumentList $Args } else { Start-Process -FilePath $exe }
