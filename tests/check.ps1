[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
function Assert-PulseStep([string]$Name) {
  if ($LASTEXITCODE) {throw "$Name failed ($LASTEXITCODE)"}
  Write-Host "$Name passed"
}
try {
  npm.cmd --prefix web run build
  Assert-PulseStep 'TypeScript and Vite'
  node --experimental-strip-types --test web/tests/model.test.ts
  Assert-PulseStep 'Console model'
  dotnet build Server -m:1
  Assert-PulseStep 'API build'
  node tests/smoke.mjs
  Assert-PulseStep 'API persistence and operations'
  dotnet run --project Bench -- --test
  Assert-PulseStep 'Ingestion'
  dotnet run --project Infra/checks/Probe.csproj
  Assert-PulseStep 'Cluster contracts'
  dotnet build Labs/Demo -c Release -m:1
  Assert-PulseStep 'Fault laboratory'
  node Labs/validate.mjs --integration --debug-server
  Assert-PulseStep 'Investigations'
} finally {Pop-Location}
