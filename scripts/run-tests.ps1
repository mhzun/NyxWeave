#requires -Version 5.1
# One-click full test gate:
#   1) build (Debug)
#   2) unit + integration tests (xunit)  -> includes fake-worker + socket + parity; real-D1 tests auto-skip unless NYX_LIVE=1
#   3) headless end-to-end selftest on the real binary (RPC -> controller -> SQLite -> engine -> agent)
#   4) optional GUI smoke (switch -Gui)
# Exits non-zero if anything fails. Writes reports/test-report.md.
param(
  [string]$Configuration = 'Debug',
  [switch]$Gui,
  [switch]$Cloud,
  [switch]$Live
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch {}
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$reportDir = Join-Path $root 'reports'
New-Item -ItemType Directory -Force -Path $reportDir | Out-Null
$report = Join-Path $reportDir 'test-report.md'

$fails = @()
$log = New-Object System.Collections.Generic.List[string]
$log.Add("# NyxWeave Test Report")
$log.Add("")
$log.Add("- Date: " + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
$log.Add("- Configuration: $Configuration")
$log.Add("")

# 1) build
$log.Add("## 1. Build")
dotnet build (Join-Path $root 'NyxWeave.slnx') -c $Configuration --nologo -v q 2>&1 | Tee-Object -Variable buildOut | Out-Null
$buildExit = $LASTEXITCODE
$log.Add("- build exit code: $buildExit")
if ($buildExit -ne 0) { $fails += "build" }
$log.Add("")

# 2) dotnet test
$log.Add("## 2. Unit + Integration Tests (xunit)")
$testProj = Join-Path $root 'tests\NyxWeave.Tests\NyxWeave.Tests.csproj'
dotnet test $testProj -c $Configuration --nologo -v q 2>&1 | Tee-Object -Variable testOut | Out-Null
$testExit = $LASTEXITCODE
$summary = ($testOut | Select-String -Pattern "Passed!|Failed!|通过|失败|Passed:|Failed:" | Select-Object -Last 1)
$log.Add("- dotnet test exit code: $testExit")
$log.Add("- summary: " + ($summary -join ' '))
if ($testExit -ne 0) { $fails += "dotnet-test" }
$log.Add("")

# 3) headless selftest on real binary
$log.Add("## 3. Headless End-to-End Selftest (real binary)")
$exe = Join-Path $root "src\NyxWeave.App\bin\$Configuration\net8.0-windows\NyxWeave.exe"
if (-not (Test-Path $exe)) { $fails += "selftest-exe-missing" }
else {
  $home2 = Join-Path $env:TEMP ('nyx_selftest_ci_' + (Get-Date -Format yyyyMMdd_HHmmss))
  New-Item -ItemType Directory -Force -Path $home2 | Out-Null
  $env:NYXWEAVE_HOME = $home2
  $resFile = Join-Path $home2 'selftest_result.json'
  $env:NYXWEAVE_SELFTEST_RESULT = $resFile
  & $exe --selftest 2>&1 | Tee-Object -Variable stOut | Out-Null
  $stExit = $LASTEXITCODE
  $log.Add("- selftest exit code: $stExit")
  if (Test-Path $resFile) {
    $r = Get-Content -LiteralPath $resFile -Raw -Encoding UTF8 | ConvertFrom-Json
    $log.Add("- passed " + $r.pass + "/" + $r.total + $( if ($r.ok) { " (all green)" } else { " (FAILURES)" } ))
    $log.Add("")
    $log.Add("| # | case | result |")
    $log.Add("|---|------|--------|")
    $i = 0
    foreach ($it in $r.results) { $i++; $log.Add("| $i | " + $it.name + " | " + $( if ($it.pass) { "PASS" } else { "FAIL: " + $it.detail } ) + " |") }
    if (-not $r.ok) { $fails += "selftest" }
  }
  $env:NYXWEAVE_HOME = ''
}
$log.Add("")

# 4) optional GUI smoke
if ($Gui) {
  $log.Add("## 4. GUI Smoke (screenshot)")
  $smoke = Join-Path $PSScriptRoot 'smoke.ps1'
  $outDir = Join-Path $root 'reports\gui'
  & powershell -NoProfile -ExecutionPolicy Bypass -File $smoke -OutDir $outDir 2>&1 | Tee-Object -Variable smokeOut | Out-Null
  $smokeExit = $LASTEXITCODE
  $log.Add("- smoke exit code: $smokeExit")
  $png = Join-Path $outDir 'window.png'
  if (Test-Path $png) { $log.Add("- screenshot: " + $png + " (" + (Get-Item $png).Length + " bytes)") }
  if ($smokeExit -ne 0) { $fails += "gui-smoke" }
  $log.Add("")
}

# 5) real-app UI automation: click through all features, screenshots + assertions
if ($Gui) {
  $log.Add("## 5. UI Automation (real app feature walkthrough)")
  $auto = Join-Path $PSScriptRoot ('ui-autotest.ps1')
  $outDir = Join-Path $root 'reports\gui-auto'
  & powershell -NoProfile -ExecutionPolicy Bypass -File $auto -Exe (Join-Path $root "src\NyxWeave.App\bin\$Configuration\net8.0-windows\NyxWeave.exe") -Out $outDir 2>&1 | Tee-Object -Variable autoOut | Out-Null
  $autoExit = $LASTEXITCODE
  $log.Add("- ui-autotest exit: $autoExit")
  $mf = Join-Path $outDir 'manifest.json'
  if (Test-Path $mf) {
    $a = Get-Content -LiteralPath $mf -Raw -Encoding UTF8 | ConvertFrom-Json
    $shots = ($a.steps | Where-Object { $_.screenshot } | Measure-Object).Count
    $log.Add("- steps passed: " + (($a.steps | Where-Object { $_.pass } | Measure-Object).Count) + "/" + $a.steps.Count + ", screenshots: " + $shots)
    if (-not $a.ok) { $fails += "ui-autotest" }
  } else { $fails += "ui-autotest-manifest-missing" }
  $log.Add("")
}

# 6) real Cloudflare D1 worker e2e (only when -Cloud and creds present)
if ($Cloud) {
  $log.Add("## 6. Real Cloudflare D1 Worker E2E")
  if ($env:CF_TOKEN -and $env:CF_ACCOUNT -and $env:CF_DB) {
    $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $wout = (node (Join-Path $PSScriptRoot 'worker-e2e.mjs') 2>$null)
    $wexit = $LASTEXITCODE
    $ErrorActionPreference = $prev
    $log.Add("- worker-e2e exit: $wexit")
    $sline = ($wout | Select-String "SUMMARY" | Select-Object -Last 1)
    if ($sline) { $log.Add("- " + ($sline -join ' ')) }
    if ($wexit -ne 0) { $fails += "worker-e2e" }
  } else {
    $log.Add("- skipped: CF_TOKEN/CF_ACCOUNT/CF_DB not set")
  }
  $log.Add("")
}

# 7) live deployed worker e2e (only when -Live and NYX_URL+NYX_SECRET present)
if ($Live) {
  $log.Add("## 7. Live Deployed Worker E2E (custom domain)");
  if ($env:NYX_URL -and $env:NYX_SECRET) {
    $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $lout = (node (Join-Path $PSScriptRoot 'worker-live-e2e.mjs') 2>$null)
    $lexit = $LASTEXITCODE
    $ErrorActionPreference = $prev
    $log.Add("- live url: $env:NYX_URL")
    $log.Add("- worker-live-e2e exit: $lexit")
    $sline = ($lout | Select-String "SUMMARY" | Select-Object -Last 1)
    if ($sline) { $log.Add("- " + ($sline -join ' ')) }
    if ($lexit -ne 0) { $fails += "worker-live-e2e" }
  } else {
    $log.Add("- skipped: NYX_URL/NYX_SECRET not set")
  }
  $log.Add("")
}

# verdict
$log.Add("## Verdict")
if ($fails.Count -eq 0) {
  $log.Add("**ALL GREEN - 0 errors, 0 failures.**")
} else {
  $log.Add("**FAILURES: " + ($fails -join ', ') + "**")
}
Set-Content -LiteralPath $report -Value ($log -join "`r`n") -Encoding UTF8
Write-Host ""
Write-Host ("==== TEST GATE RESULT: " + $( if ($fails.Count -eq 0) { "ALL GREEN" } else { "FAILURES: " + ($fails -join ', ') } ) + " ====")
Write-Host ("report -> $report")
if ($fails.Count -ne 0) { exit 1 } else { exit 0 }
