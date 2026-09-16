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

# Recorded as 'skipped', never as passed. A stage that did not run has verified nothing, and a
# summary that showed it green would be the script lying about its own coverage.
function Skip-Stage([string]$name, [string]$why) {
    Write-Host ''
    Write-Host "=== $name" -ForegroundColor Cyan
    Write-Host "  skipped: $why" -ForegroundColor Yellow
    $results[$name] = 'skipped'
}

Invoke-Stage 'Build' { dotnet build --nologo -v q }

# Unit and evaluation tests. The integration project is excluded here and run as its own stage
# below, because it needs Docker and Docker needs memory the frontend workers also need - on an
# 8 GB machine they do not fit at once. Keeping them separate is what lets this script finish on
# the hardware the platform is supposed to run on.
Invoke-Stage 'Backend tests' {
    # One project per invocation: dotnet test takes a single project, and passing two made it
    # fail before running anything.
    dotnet test --nologo -v q --no-build tests/UniversalAIWorkbench.UnitTests
    if ($LASTEXITCODE -ne 0) { return }

    dotnet test --nologo -v q --no-build tests/UniversalAIWorkbench.AIEvaluationTests
}

# Against a real PostgreSQL that Testcontainers starts - the Docker daemon, not the compose stack.
#
# Skipped rather than failed when Docker is down, because "you have not started Docker" and "the
# approval rules are broken" are different messages and only one of them is about the code. CI
# always has a daemon, so this never silently stops running there.
docker info 2>&1 | Out-Null

if ($LASTEXITCODE -eq 0) {
    Invoke-Stage 'Integration tests' {
        dotnet test --nologo -v q --no-build tests/UniversalAIWorkbench.IntegrationTests
    }
} else {
    Skip-Stage 'Integration tests' 'Docker is not running. Start Docker Desktop and run again.'
}

# The .NET build servers keep several hundred MB alive after a build, and that is precisely the
# memory the frontend workers need to fork. Shutting them down costs a slower next build and
# nothing else.
dotnet build-server shutdown 2>&1 | Out-Null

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
    if ('skipped'.Equals($entry.Value)) {
        Write-Host ("  {0,-26} skipped" -f $entry.Key) -ForegroundColor Yellow
    } elseif ($entry.Value -eq $true) {
        Write-Host ("  {0,-26} passed" -f $entry.Key) -ForegroundColor Green
    } else {
        Write-Host ("  {0,-26} FAILED" -f $entry.Key) -ForegroundColor Red
    }
}
Write-Host ''

if ($results.Values | Where-Object { 'skipped'.Equals($_) }) {
    Write-Host '  Some stages did not run. Green above is not a full verification.' -ForegroundColor Yellow
    Write-Host ''
}

if ($results.Values -contains $false) { exit 1 }
