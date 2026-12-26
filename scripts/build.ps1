#requires -Version 5.1
# Build NyxWeave in Release by default.
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
Write-Host "[build] dotnet build -c $Configuration"
dotnet build (Join-Path $root 'NyxWeave.slnx') -c $Configuration --nologo -v m
if ($LASTEXITCODE -ne 0) { Write-Error "build failed"; exit 1 }
Write-Host "[build] OK -> src\NyxWeave.App\bin\$Configuration\net8.0-windows\NyxWeave.exe"
