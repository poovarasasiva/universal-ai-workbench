#requires -Version 5.1
<#
.SYNOPSIS
  The small local server that lets the runbook page start and stop services.

.DESCRIPTION
  A web page cannot run a command on your machine, and it should not be able to. This gives it
  exactly one narrow way to do so, built on the same principle as the rest of the platform: the
  caller names a capability, this decides whether it is allowed, and deterministic code decides
  how it happens.

  Three deliberate constraints:

  * It binds to 127.0.0.1 only, so nothing outside this machine can reach it.
  * It accepts an action NAME from a fixed list. It never accepts a command, an argument, a path
    or a flag from the request. The command for each action is written here and nowhere else, so
    there is no input that could turn into one.
  * It refuses any request whose Origin is not the local dev server, which stops another page in
    your browser from driving it.

  Actions are fired and not waited on. The page already establishes truth by polling the services
  themselves, so tracking job state here would be a second source of truth that could disagree
  with the first.

.EXAMPLE
  ./scripts/runbook-server.ps1
#>
[CmdletBinding()]
param(
    [int]$Port = 5099,
    [string]$AllowedOrigin = 'http://localhost:4200'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

# The allowlist. A request selects one of these keys; it can never supply the value.
$actions = [ordered]@{
    'start-all'        = "& '$root\scripts\start.ps1' -SkipModelPull"
    'stop-all'         = "& '$root\scripts\stop.ps1'"
    'start-containers' = "Set-Location '$root'; docker compose up -d --remove-orphans"
    'stop-containers'  = "Set-Location '$root'; docker compose stop"
    'start-api'        = "& '$root\scripts\restart-api.ps1'"
    'stop-api'         = "Get-Process -Name 'UniversalAIWorkbench.Api' -ErrorAction SilentlyContinue | Stop-Process -Force"
    'start-frontend'   = "Set-Location '$root\frontend'; npm start"
    'stop-frontend'    = "Get-NetTCPConnection -LocalPort 4200 -State Listen -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id `$_.OwningProcess -Force -ErrorAction SilentlyContinue }"
    'start-docs'       = "Set-Location '$root'; npm run docs"
    'stop-docs'        = "Get-NetTCPConnection -LocalPort 3000 -State Listen -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id `$_.OwningProcess -Force -ErrorAction SilentlyContinue }"
    'verify'           = "& '$root\scripts\verify.ps1' -Quick"
    'demo'             = "& '$root\scripts\demo.ps1' -Demo All"
}

# Actions that are worth watching run. The rest are silent housekeeping.
$showWindow = @('verify', 'demo')

$listener = New-Object System.Net.HttpListener
$listener.Prefixes.Add("http://127.0.0.1:$Port/")
$listener.Prefixes.Add("http://localhost:$Port/")

try {
    $listener.Start()
} catch {
    Write-Host "Could not listen on port $Port. Is the control server already running?" -ForegroundColor Red
    exit 1
}

Write-Host ''
Write-Host "Runbook control server listening on http://localhost:$Port" -ForegroundColor Green
Write-Host "Open the runbook:  http://localhost:4200/runbook.html" -ForegroundColor Cyan
Write-Host 'Leave this window open. Ctrl+C stops it.' -ForegroundColor DarkGray
Write-Host ''
Write-Host ("Allowed actions: " + ($actions.Keys -join ', ')) -ForegroundColor DarkGray
Write-Host ''

function Send-Json($context, [int]$status, $body) {
    $response = $context.Response
    $response.StatusCode = $status
    $response.ContentType = 'application/json'
    $response.Headers.Add('Access-Control-Allow-Origin', $AllowedOrigin)
    $response.Headers.Add('Access-Control-Allow-Headers', 'Content-Type')
    $response.Headers.Add('Access-Control-Allow-Methods', 'GET, POST, OPTIONS')

    $bytes = [Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Compress))
    $response.ContentLength64 = $bytes.Length
    $response.OutputStream.Write($bytes, 0, $bytes.Length)
    $response.OutputStream.Close()
}

try {
    while ($listener.IsListening) {
        $context = $listener.GetContext()
        $request = $context.Request
        $path = $request.Url.AbsolutePath.Trim('/')

        if ($request.HttpMethod -eq 'OPTIONS') {
            Send-Json $context 204 @{}
            continue
        }

        # A browser sends Origin on cross-origin requests. Absent means a direct call (curl, or
        # the page opened from disk), which is fine; a DIFFERENT origin is another site trying to
        # drive this, which is not.
        $origin = $request.Headers['Origin']
        if ($origin -and $origin -ne $AllowedOrigin) {
            Write-Host "refused: origin $origin" -ForegroundColor Yellow
            Send-Json $context 403 @{ error = 'origin not allowed' }
            continue
        }

        if ($path -eq 'actions') {
            Send-Json $context 200 @{ actions = @($actions.Keys) }
            continue
        }

        if ($path -like 'run/*') {
            $name = $path.Substring(4)

            if (-not $actions.Contains($name)) {
                Write-Host "refused: unknown action" -ForegroundColor Yellow
                Send-Json $context 404 @{ error = 'unknown action' }
                continue
            }

            $style = if ($showWindow -contains $name) { 'Normal' } else { 'Hidden' }
            Write-Host "running $name" -ForegroundColor Cyan

            Start-Process -FilePath 'powershell' `
                -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', $actions[$name]) `
                -WindowStyle $style

            Send-Json $context 202 @{ started = $name }
            continue
        }

        Send-Json $context 404 @{ error = 'not found' }
    }
} finally {
    $listener.Stop()
    $listener.Close()
}
