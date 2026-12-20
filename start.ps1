[CmdletBinding()]
param([switch]$SkipBuild,[switch]$Empty)
$ErrorActionPreference = 'Stop'
$previousSeed = $env:PULSE_SEED
$previousData = $env:PULSE_DATA
Push-Location $PSScriptRoot
try {
  if (-not $SkipBuild) {
    Push-Location web
    try {
      if (-not (Test-Path -LiteralPath 'node_modules/.bin/vite.cmd')) {
        npm.cmd ci --prefer-offline --no-fund --no-audit
        if ($LASTEXITCODE) { throw 'Console dependencies failed' }
      }
      npm.cmd run build
      if ($LASTEXITCODE) { throw 'Console build failed' }
    } finally { Pop-Location }
    dotnet build Server -m:1
    if ($LASTEXITCODE) { throw 'Server build failed' }
  }
  if ($Empty) {
    $env:PULSE_SEED = '0'
    $env:PULSE_DATA = Join-Path $PSScriptRoot '.pulse/empty'
  }
  Push-Location Server
  try {
    if (-not (Test-Path -LiteralPath 'bin/Debug/net10.0/Server.dll') -or -not (Test-Path -LiteralPath 'wwwroot/index.html')) {
      throw 'The console or server build is missing. Run .\start.ps1 without -SkipBuild.'
    }
    Write-Host 'Pulse will listen at http://127.0.0.1:5080 unless ASPNETCORE_URLS is set'
    dotnet bin/Debug/net10.0/Server.dll
  } finally { Pop-Location }
} finally {
  $env:PULSE_SEED = $previousSeed
  $env:PULSE_DATA = $previousData
  Pop-Location
}
