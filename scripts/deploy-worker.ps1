#requires -Version 5.1
# NyxWeave Cloudflare D1 + Worker provisioning (TEST environment by default).
# Prereqs: node + wrangler available (npx wrangler works or global), and a valid
# wrangler session. If wrangler login expired, run `npx wrangler login` once interactively.
#
# Usage:
#   scripts\deploy-worker.ps1                     # test env
#   scripts\deploy-worker.ps1 -EnvName prod -DbName nyxweave-prod -WorkerName nyxweave-d1
param(
  [string]$EnvName  = 'test',
  [string]$DbName   = 'nyxweave-test',
  [string]$WorkerName = 'nyxweave-d1-test',
  [string]$Secret   = $env:NYX_WORKER_SECRET
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$workerDir = Join-Path $root 'cloud\worker'
$schema = Join-Path $root 'cloud\d1\schema.sql'
$toml = Join-Path $workerDir 'wrangler.toml'

Write-Host "[deploy] env=$EnvName db=$DbName worker=$WorkerName"

function Wrangler([string[]]$a) {
  # prefer global wrangler if present, else npx
  $g = Get-Command wrangler -ErrorAction SilentlyContinue
  if ($g) { & wrangler @a } else { & npx --yes wrangler @a }
}

Write-Host "`n[1/4] Checking wrangler auth..."
Wrangler @('whoami')

Write-Host "`n[2/4] Creating D1 database '$DbName' (skip if exists)..."
try { Wrangler @('d1','create',$DbName) } catch { Write-Host "create skipped: $($_.Exception.Message)" }
Write-Host ">>> Fill database_id in wrangler.toml from the output above (or run: Wrangler d1 info $DbName)."

Write-Host "`n[3/4] Applying schema to D1 '$DbName'..."
Wrangler @('d1','execute',$DbName,'--file',$schema,'--yes')

Write-Host "`n[4/4] Deploying worker '$WorkerName' + setting secret..."
Push-Location $workerDir
try {
  Wrangler @('deploy', ('--name='+$WorkerName))
  if ($Secret) {
    $Secret | Wrangler @('secret','put','WORKER_SECRET','--name='+$WorkerName)
  } else {
    Write-Host "[!] NYX_WORKER_SECRET not set. Run interactively: npx wrangler secret put WORKER_SECRET --name=$WorkerName"
  }
} finally { Pop-Location }

Write-Host "`n[done] Worker deployed. Capture the workers.dev URL from the deploy output,"
Write-Host "       then in NyxWeave Settings > Cloudflare set Worker URL + shared secret + database id."
Write-Host "       To run live D1 tests: `$env:NYX_LIVE=1; `$env:NYX_WORKER_URL=<url>; `$env:NYX_WORKER_SECRET=<secret>; then run tests\run-tests.ps1"
