#requires -Version 5.1
<#
.SYNOPSIS
  Stops any running API, rebuilds, and starts it again in the background.
.DESCRIPTION
  A running API holds a lock on its own output assemblies on Windows, which makes an
  incremental build fail with MSB3021. Stopping first is the reliable cycle during development.
#>
[CmdletBinding()]
param(
    [string]$Url = 'http://localhost:5080',
    [string]$LogPath = "$env:TEMP\workbench-api.log",
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

Get-Process -Name 'UniversalAIWorkbench.Api' -ErrorAction SilentlyContinue |
    Stop-Process -Force
Start-Sleep -Milliseconds 800

Write-Host 'Building ...' -ForegroundColor Cyan
$build = dotnet build --nologo -v q 2>&1
if ($LASTEXITCODE -ne 0) {
    $build | Select-String -Pattern 'error' | Select-Object -First 10
    throw 'Build failed.'
}
Write-Host 'Build succeeded.' -ForegroundColor Green

if ($NoStart) { return }

$env:ASPNETCORE_ENVIRONMENT = 'Development'
Start-Process -FilePath 'dotnet' `
    -ArgumentList @('run', '--project', 'src/UniversalAIWorkbench.Api', '--no-build', '--urls', $Url) `
    -RedirectStandardOutput $LogPath `
    -RedirectStandardError "$LogPath.err" `
    -WindowStyle Hidden

# Readiness, not liveness: the API is only useful once its dependencies answer.
$deadline = (Get-Date).AddSeconds(90)
while ((Get-Date) -lt $deadline) {
    try {
        $response = Invoke-WebRequest -Uri "$Url/health/live" -UseBasicParsing -TimeoutSec 3
        if ($response.StatusCode -eq 200) {
            Write-Host "API is up at $Url (log: $LogPath)" -ForegroundColor Green
            return
        }
    } catch {
        Start-Sleep -Milliseconds 700
    }
}

throw "API did not become available within 90s. See $LogPath"
