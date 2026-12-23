#requires -Version 5.1
<#
.SYNOPSIS
  Fills every screen of the local app with FICTIONAL demo data for tenant "acme". Safe to re-run.
.DESCRIPTION
  Uploads the documents in demo-data/documents through the API (so they are really indexed), and
  loads demo-data/seed.sql (runs, approvals, audit trail, token usage) with psql. No chat model is called.
#>
[CmdletBinding()]
param(
    [string]$Url = 'http://localhost:5080',
    [string]$Postgres = 'universal-ai-workbench-postgres-1'
)

$ErrorActionPreference = 'Stop'
$data = Join-Path $PSScriptRoot 'demo-data'

$token = (Invoke-RestMethod "$Url/api/dev/token" -Method Post -ContentType 'application/json' `
    -Body '{"tenantId":"acme","userId":"alice","roles":["Admin"]}').accessToken
$headers = @{ Authorization = "Bearer $token" }

Write-Host 'Uploading documents'
foreach ($file in Get-ChildItem (Join-Path $data 'documents') -Filter *.md) {
    $reply = curl.exe -s -w "`n%{http_code}" -H "Authorization: Bearer $token" -F "file=@$($file.FullName);type=text/markdown" "$Url/api/documents"
    Write-Host "  $($file.Name): $(@($reply)[-1])"
}

Write-Host 'Loading runs, approvals, audit trail and token usage'
docker cp (Join-Path $data 'seed.sql') "${Postgres}:/tmp/seed-demo.sql"
if ($LASTEXITCODE -ne 0) { throw 'Could not copy seed.sql into the Postgres container.' }
docker exec $Postgres psql -q -U workbench -d workbench -f /tmp/seed-demo.sql
if ($LASTEXITCODE -ne 0) { throw 'Seeding failed; the transaction was rolled back.' }

# Approving a demo cancellation really cancels the order, so put the two orders back.
foreach ($order in @(@('ORD-1002', 'Shipped'), @('ORD-1003', 'Processing'))) {
    Invoke-RestMethod "$Url/api/dev/seed/order-status?code=$($order[0])&status=$($order[1])" -Method Post -Headers $headers | Out-Null
}

Write-Host 'Done.'
