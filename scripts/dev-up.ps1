#requires -Version 5.1
<#
.SYNOPSIS
  Brings up local dependencies and verifies the workbench can run in free/local mode.
#>
[CmdletBinding()]
param(
    [switch]$SkipModelPull,
    [switch]$WithObservability
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not (Test-Path '.env')) {
    Write-Host 'Creating .env from .env.example ...' -ForegroundColor Cyan
    Copy-Item '.env.example' '.env'
}

$profiles = @()
if ($WithObservability) { $profiles = @('--profile', 'observability') }

Write-Host 'Starting local dependencies ...' -ForegroundColor Cyan
docker compose @profiles up -d
if ($LASTEXITCODE -ne 0) { throw 'docker compose failed. Is Docker Desktop running?' }

if (-not $SkipModelPull) {
    Write-Host 'Pulling Ollama models (first run downloads a few GB) ...' -ForegroundColor Cyan
    docker compose up ollama-pull
}

Write-Host 'Restoring .NET dependencies ...' -ForegroundColor Cyan
dotnet restore
if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed.' }

Write-Host ''
Write-Host 'Ready. Next:' -ForegroundColor Green
Write-Host '  dotnet run --project src/UniversalAIWorkbench.Api'
Write-Host '  Health:  http://localhost:5080/health/ready'
Write-Host '  API doc: http://localhost:5080/scalar/v1'
