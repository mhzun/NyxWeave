#requires -Version 5.1
# NyxWeave Worker one-shot deploy via Cloudflare API Token (non-interactive).
# Token needs: Workers Scripts (Edit) + D1 (Edit).
# Usage:
#   $env:CF_TOKEN='<worker token>'; $env:CF_SECRET='<shared secret>'; scripts\deploy-cloud-token.ps1
# Optional: -DbName nyxweave-test -WorkerName nyxweave-d1-test
# NOTE: messages are ASCII-only so Windows PowerShell 5.1 default codepage can't break parsing.
param(
  [string]$DbName     = 'nyxweave-test',
  [string]$WorkerName = 'nyxweave-d1-test'
)
$ErrorActionPreference = 'Stop'
$env:NODE_NO_WARNINGS='1'; $env:CI='1'; $env:WRANGLER_SEND_METRICS='false'
if (-not $env:CF_TOKEN) { Write-Error "Set CF_TOKEN first (needs Workers Scripts + D1 Edit scope)"; exit 2 }
$env:CLOUDFLARE_API_TOKEN = $env:CF_TOKEN
$root = Split-Path -Parent $PSScriptRoot
$workerDir = Join-Path $root 'cloud\worker'
$schema = Join-Path $root 'cloud\d1\schema.sql'

$npx = Get-Command npx.cmd -ErrorAction SilentlyContinue
function NPX([string[]]$a){ if($npx){ & $npx.Source --yes wrangler @a } else { npx --yes wrangler @a } }

Write-Host "[deploy] whoami / resolve account"
$who = NPX @('whoami')
if (-not $env:CLOUDFLARE_ACCOUNT_ID) {
  $m = ($who | Select-String -Pattern '([0-9a-f]{32})' | Select-Object -First 1)
  if ($m) { $env:CLOUDFLARE_ACCOUNT_ID = $m.Matches[0].Value; Write-Host "[deploy] account=$($env:CLOUDFLARE_ACCOUNT_ID)" }
}
Set-Location $workerDir

Write-Host "[deploy] ensure D1 '$DbName' (create if missing)"
try { NPX @('d1','create',$DbName) | Out-Host } catch { Write-Host "d1 create skipped: $($_.Exception.Message)" }
$info = (NPX @('d1','info',$DbName,'--json')) -join "`n"
$uuid = $null
try { $j = $info | ConvertFrom-Json; $uuid = $j.uuid; if (-not $uuid) { $uuid = $j.result.uuid } } catch {}
if ($uuid) {
  (Get-Content 'wrangler.toml' -Raw) -replace 'database_id\s*=\s*"[^"]*"', ('database_id = "' + $uuid + '"') | Set-Content 'wrangler.toml'
  Write-Host "[deploy] database_id=$uuid"
}
Write-Host "[deploy] apply schema (idempotent IF NOT EXISTS)"
NPX @('d1','execute',$DbName,'--file',$schema,'--yes') | Out-Host

Write-Host "[deploy] deploy Worker '$WorkerName' (with admin assets)"
NPX @('deploy','--name',$WorkerName) | Out-Host

if ($env:CF_SECRET) {
  Write-Host "[deploy] set WORKER_SECRET"
  ($env:CF_SECRET | NPX @('secret','put','WORKER_SECRET','--name',$WorkerName)) | Out-Host
} else {
  Write-Host "[!] CF_SECRET not set; to enable auth/admin bootstrap run: npx wrangler secret put WORKER_SECRET --name=$WorkerName"
}
Write-Host ""
Write-Host "[done] Next steps:"
Write-Host "  1) Open the workers.dev URL from the deploy output (may be blocked in CN; use a custom domain or Cloudflare Tunnel for browser use)."
Write-Host "  2) First login: username/password + setupKey (=WORKER_SECRET) creates the first admin."
Write-Host "  3) Desktop Settings > Sync: enable Worker sync, set Worker URL + shared secret (=WORKER_SECRET)."
Write-Host "  4) In CN, prefer channel 4 (direct D1 via api.cloudflare.com) or channel 5 (self-host) which are reachable."
