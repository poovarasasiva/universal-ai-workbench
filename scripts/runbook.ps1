#requires -Version 5.1
<#
.SYNOPSIS
  Opens the runbook, with its controls working.

.DESCRIPTION
  Starts the control server that the page's start and stop buttons talk to, makes sure something
  is serving the page, and opens it in your browser.

  The page works without the control server - it just shows status and commands to copy. The
  server is what makes the buttons live.

.EXAMPLE
  ./scripts/runbook.ps1            # open it
  ./scripts/runbook.ps1 -NoBrowser # start the control server only
#>
[CmdletBinding()]
param(
    [int]$Port = 5099,
    [switch]$NoBrowser
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$url = 'http://localhost:4200/runbook.html'

function Test-Port([int]$port) {
    return [bool](Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue)
}

# 1. The control server, in its own window so its log is visible and Ctrl+C stops it.
if (Test-Port $Port) {
    Write-Host "Control server already running on port $Port." -ForegroundColor DarkGray
} else {
    Write-Host 'Starting the control server ...' -ForegroundColor Cyan
    # The path is quoted explicitly. Start-Process joins ArgumentList with spaces and does not
    # quote the parts, so a directory containing a space - "AI project" - silently becomes two
    # arguments and powershell.exe never finds the script. It fails without an error, which is
    # why the only symptom was "the control server did not start".
    Start-Process -FilePath 'powershell' `
        -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass',
                        '-File', "`"$root\scripts\runbook-server.ps1`"",
                        '-Port', $Port) `
        -WorkingDirectory $root

    $deadline = (Get-Date).AddSeconds(20)
    while (-not (Test-Port $Port) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 400 }

    if (Test-Port $Port) {
        Write-Host "Control server is up on port $Port." -ForegroundColor Green
    } else {
        Write-Host 'Control server did not start; the page will open with its buttons disabled.' -ForegroundColor Yellow
    }
}

# 2. Something has to serve the page. The dev server does, so if it is down the runbook is the
#    one thing that cannot tell you the dev server is down - start it.
if (-not (Test-Port 4200)) {
    Write-Host 'The dev server is not running; starting it so the page can be served ...' -ForegroundColor Cyan

    $logDir = Join-Path $env:TEMP 'workbench'
    New-Item -ItemType Directory -Force -Path $logDir | Out-Null

    Start-Process -FilePath "$env:ComSpec" `
        -ArgumentList @('/c', 'npm', 'start') `
        -WorkingDirectory (Join-Path $root 'frontend') `
        -RedirectStandardOutput (Join-Path $logDir 'frontend.log') `
        -RedirectStandardError (Join-Path $logDir 'frontend.log.err') `
        -WindowStyle Hidden

    $deadline = (Get-Date).AddSeconds(120)
    while (-not (Test-Port 4200) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
}

if (-not (Test-Port 4200)) {
    Write-Host 'The dev server did not come up. See $env:TEMP\workbench\frontend.log' -ForegroundColor Red
    exit 1
}

Write-Host ''
Write-Host "Runbook: $url" -ForegroundColor Green
Write-Host ''

if (-not $NoBrowser) { Start-Process $url }
