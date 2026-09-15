#requires -Version 5.1
<#
.SYNOPSIS
  Runs every check CI runs, in one command.

.DESCRIPTION
  Build, backend tests, frontend tests, and the mutation check that proves the frontend tests
  would actually catch a regression.

  Every stage runs even if an earlier one fails, and the summary at the end lists all of them.
  Stopping at the first failure hides how much else is broken, which turns one fix into several
  round trips.

.EXAMPLE
  ./scripts/verify.ps1
  ./scripts/verify.ps1 -Quick    # skip the mutation check (the slow one)
#>
[CmdletBinding()]
param([switch]$Quick)

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$results = [ordered]@{}

function Invoke-Stage([string]$name, [scriptblock]$action) {
    Write-Host ''
    Write-Host "=== $name" -ForegroundColor Cyan
    & $action
    $ok = $LASTEXITCODE -eq 0
    $results[$name] = $ok
    if (-not $ok) { Write-Host "  $name FAILED" -ForegroundColor Red }
}

Invoke-Stage 'Build' { dotnet build --nologo -v q }
# Every test project in the solution, including the integration tests. Those start their own
# PostgreSQL through Testcontainers, so they need the Docker daemon running - not the compose
# stack, just Docker itself. Without it they fail with a connection error rather than a test
# failure, which reads as broken code.
Invoke-Stage 'Backend tests' { dotnet test --nologo -v q --no-build }

if (-not (Test-Path 'frontend/node_modules')) {
    Write-Host 'Installing frontend packages ...' -ForegroundColor DarkGray
    npm --prefix frontend ci
}

# Checked before the frontend tests, not after, because the failure this produces is actively
# misleading: vitest reports "Failed to start forks worker" and "15 errors" with no test having
# run, which reads as broken code rather than a full machine. It has cost real debugging time in
# this project more than once.
$freeGb = [math]::Round((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1MB, 2)
if ($freeGb -lt 1.5) {
    Write-Host ''
    Write-Host "  Only ${freeGb} GB of memory is free." -ForegroundColor Yellow
    Write-Host '  The frontend test workers need room to fork. If they fail to start, that is this,' -ForegroundColor Yellow
    Write-Host '  not your code. Run ./scripts/stop.ps1 first and try again.' -ForegroundColor Yellow
}

Invoke-Stage 'Frontend tests' { npm --prefix frontend test }

if ($results['Frontend tests'] -eq $false -and $freeGb -lt 1.5) {
    Write-Host ''
    Write-Host '  Frontend tests failed with less than 1.5 GB free. Check for "Failed to start forks' -ForegroundColor Yellow
    Write-Host '  worker" above - that is memory exhaustion, and the tests never ran at all.' -ForegroundColor Yellow
}

if (-not $Quick) {
    # Tests that pass tell you they ran. This tells you they would have failed if the code were
    # wrong, which is the property actually worth having.
    Invoke-Stage 'Frontend mutation check' { python scripts/ci/verify-frontend-tests.py }
}

Write-Host ''
Write-Host '=== Summary' -ForegroundColor Cyan
foreach ($entry in $results.GetEnumerator()) {
    if ($entry.Value) {
        Write-Host ("  {0,-26} passed" -f $entry.Key) -ForegroundColor Green
    } else {
        Write-Host ("  {0,-26} FAILED" -f $entry.Key) -ForegroundColor Red
    }
}
Write-Host ''

if ($results.Values -contains $false) { exit 1 }
