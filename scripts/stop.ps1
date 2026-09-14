#requires -Version 5.1
<#
.SYNOPSIS
  Stops everything start.ps1 started.

.DESCRIPTION
  Containers are stopped, not removed, so the database and vector store keep their data. Use
  -Clean to remove the volumes as well, which discards seeded orders, documents and workflow
  history - that is a deliberate reset, not a tidy-up.
#>
[CmdletBinding()]
param([switch]$Clean)

# Continue, not Stop: docker writes ordinary progress to stderr, and Stop would turn a successful
# "docker compose stop" into a terminating error the moment it printed a line.
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

Write-Host 'Stopping the API ...' -ForegroundColor Cyan
Get-Process -Name 'UniversalAIWorkbench.Api' -ErrorAction SilentlyContinue | Stop-Process -Force

Write-Host 'Stopping the frontend ...' -ForegroundColor Cyan
$held = Get-NetTCPConnection -LocalPort 4200 -State Listen -ErrorAction SilentlyContinue
foreach ($connection in $held) {
    Stop-Process -Id $connection.OwningProcess -Force -ErrorAction SilentlyContinue
}

if ($Clean) {
    Write-Host 'Stopping containers and removing their data ...' -ForegroundColor Yellow
    docker compose down -v
} else {
    Write-Host 'Stopping containers (data kept) ...' -ForegroundColor Cyan
    docker compose stop
}

Write-Host 'Stopped.' -ForegroundColor Green
