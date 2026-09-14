#requires -Version 5.1
<#
.SYNOPSIS
  Starts everything: containers, the API, and the frontend. One command, one terminal.

.DESCRIPTION
  Does what dev-up, restart-api and 'npm start' do, in the order they depend on each other, and
  waits for each to actually answer before moving on. Nothing is reported as started until it
  responds, because a process that has launched and a service that is usable are different things.

  Safe to run repeatedly. The API and the dev server are stopped and restarted; containers are
  left alone if they are already healthy.

.EXAMPLE
  ./scripts/start.ps1                 # first run: pulls models, may take a while
  ./scripts/start.ps1 -SkipModelPull  # every run after that
  ./scripts/start.ps1 -ApiOnly        # no frontend, for API work
#>
[CmdletBinding()]
param(
    [switch]$SkipModelPull,
    [switch]$ApiOnly,
    [string]$Url = 'http://localhost:5080',
    [string]$FrontendUrl = 'http://localhost:4200'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$logDir = Join-Path $env:TEMP 'workbench'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null

# Runs a native command without PowerShell treating its stderr as a failure.
#
# Docker writes ordinary progress ("Container ... Created") to stderr. With
# $ErrorActionPreference = 'Stop', PowerShell wraps each of those lines in an ErrorRecord and
# terminates the script - so a perfectly successful "docker compose up" aborted the run, but only
# when there was enough progress output to trip it. The exit code is the thing that actually says
# whether it worked, and that is what we check.
function Invoke-Native {
    param([scriptblock]$Command)

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'

    try {
        & $Command 2>&1 | ForEach-Object { Write-Host $_ }
    } finally {
        $ErrorActionPreference = $previous
    }
}

function Write-Step($text) {
    Write-Host ''
    Write-Host "=== $text" -ForegroundColor Cyan
}

function Wait-Until([string]$what, [string]$url, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $response = Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 3
            if ($response.StatusCode -eq 200) {
                Write-Host "  $what is up" -ForegroundColor Green
                return $true
            }
        } catch {
            Start-Sleep -Milliseconds 700
        }
    }
    Write-Host "  $what did not answer within ${seconds}s" -ForegroundColor Yellow
    return $false
}

# 1. Containers ------------------------------------------------------------------------------
Write-Step 'Dependencies (PostgreSQL, Qdrant, Redis, Ollama)'

if (-not (Test-Path '.env')) {
    Write-Host '  creating .env from .env.example' -ForegroundColor DarkGray
    Copy-Item '.env.example' '.env'
}

# --remove-orphans clears containers left by services that no longer exist in the compose file,
# such as the MongoDB that was removed once it turned out nothing used it.
Invoke-Native { docker compose up -d --remove-orphans }
if ($LASTEXITCODE -ne 0) { throw 'docker compose failed. Is Docker Desktop running?' }

if (-not $SkipModelPull) {
    Write-Host '  pulling Ollama models (first run downloads a few GB)' -ForegroundColor DarkGray
    Invoke-Native { docker compose up ollama-pull }
}

# 2. API -------------------------------------------------------------------------------------
Write-Step 'API'

# A running API holds a lock on its own assemblies on Windows, so stop before building.
Get-Process -Name 'UniversalAIWorkbench.Api' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

Write-Host '  building' -ForegroundColor DarkGray
$build = dotnet build --nologo -v q 2>&1
if ($LASTEXITCODE -ne 0) {
    $build | Select-String -Pattern 'error' | Select-Object -First 10
    throw 'Build failed. Nothing was started.'
}

$apiLog = Join-Path $logDir 'api.log'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
Start-Process -FilePath 'dotnet' `
    -ArgumentList @('run', '--project', 'src/UniversalAIWorkbench.Api', '--no-build', '--urls', $Url) `
    -RedirectStandardOutput $apiLog `
    -RedirectStandardError "$apiLog.err" `
    -WindowStyle Hidden

if (-not (Wait-Until 'API' "$Url/health/live" 90)) { throw "See $apiLog" }

# Readiness is separate from liveness on purpose: the API answers before Ollama has loaded a
# model, and a 503 here during startup is correct rather than a fault.
Write-Host '  waiting for dependencies to answer' -ForegroundColor DarkGray
Wait-Until 'API (ready)' "$Url/health/ready" 120 | Out-Null

# 3. Frontend --------------------------------------------------------------------------------
if (-not $ApiOnly) {
    Write-Step 'Frontend'

    if (-not (Test-Path 'frontend/node_modules')) {
        Write-Host '  installing packages (first run only)' -ForegroundColor DarkGray
        npm --prefix frontend ci
        if ($LASTEXITCODE -ne 0) { throw 'npm ci failed.' }
    }

    # The dev server is a node process among many; match on the port it holds instead of a name.
    $held = Get-NetTCPConnection -LocalPort 4200 -State Listen -ErrorAction SilentlyContinue
    foreach ($connection in $held) {
        Stop-Process -Id $connection.OwningProcess -Force -ErrorAction SilentlyContinue
    }

    # npm on Windows is a .cmd shim, which Start-Process cannot launch directly when output is
    # redirected. cmd.exe is the real executable, and -WorkingDirectory matters because the
    # Angular CLI resolves its configuration from the current directory, not from --prefix.
    $uiLog = Join-Path $logDir 'frontend.log'
    Start-Process -FilePath "$env:ComSpec" `
        -ArgumentList @('/c', 'npm', 'start') `
        -WorkingDirectory (Join-Path $root 'frontend') `
        -RedirectStandardOutput $uiLog `
        -RedirectStandardError "$uiLog.err" `
        -WindowStyle Hidden

    if (-not (Wait-Until 'Frontend' $FrontendUrl 120)) { throw "See $uiLog" }
}

# ---------------------------------------------------------------------------------------------
Write-Host ''
Write-Host 'Everything is running.' -ForegroundColor Green
Write-Host ''
if (-not $ApiOnly) { Write-Host "  Application   $FrontendUrl" }
Write-Host "  API reference $Url/scalar/v1"
Write-Host "  Readiness     $Url/health/ready"
Write-Host "  Logs          $logDir"
Write-Host ''
Write-Host '  Walk through it:  ./scripts/demo.ps1 -Demo All' -ForegroundColor DarkGray
Write-Host '  Stop everything:  ./scripts/stop.ps1' -ForegroundColor DarkGray
Write-Host ''
