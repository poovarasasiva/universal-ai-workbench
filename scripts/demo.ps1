#requires -Version 5.1
<#
.SYNOPSIS
  Drives the Universal AI Workbench end to end so you can see it working.

.DESCRIPTION
  Gets a token, then runs whichever demo you name. Start with -Demo Health to confirm the stack
  is up, then Order for the shortest interesting path.

.EXAMPLE
  ./scripts/demo.ps1 -Demo Health
  ./scripts/demo.ps1 -Demo Order
  ./scripts/demo.ps1 -Demo Tenant
  ./scripts/demo.ps1 -Demo All
#>
[CmdletBinding()]
param(
    [ValidateSet('Health', 'Token', 'Order', 'Knowledge', 'Tenant', 'Rbac', 'Approval', 'All')]
    [string]$Demo = 'Health',

    [string]$Url = 'http://localhost:5080',
    [string]$TenantId = 'acme',
    [string]$UserId = 'alice',
    [string[]]$Roles = @('Admin')
)

$ErrorActionPreference = 'Stop'

function Write-Heading($text) {
    Write-Host ''
    Write-Host "=== $text" -ForegroundColor Cyan
}

function Write-Detail($text) {
    Write-Host "    $text" -ForegroundColor DarkGray
}

function Get-Token([string]$tenant, [string]$user, [string[]]$roles) {
    $body = @{ tenantId = $tenant; userId = $user; roles = $roles } | ConvertTo-Json
    $response = Invoke-RestMethod -Uri "$Url/api/dev/token" -Method Post `
        -ContentType 'application/json' -Body $body
    return $response
}

function Invoke-Api([string]$path, [string]$token, [string]$method = 'Get', $body = $null) {
    $headers = @{ Authorization = "Bearer $token" }
    $arguments = @{
        Uri     = "$Url$path"
        Method  = $method
        Headers = $headers
    }

    if ($null -ne $body) {
        $arguments.ContentType = 'application/json'
        $arguments.Body = ($body | ConvertTo-Json -Depth 6)
    }

    return Invoke-RestMethod @arguments
}

# --------------------------------------------------------------------------------------------
function Demo-Health {
    Write-Heading 'Health'

    $live = Invoke-RestMethod -Uri "$Url/health/live"
    Write-Host "  liveness : $live" -ForegroundColor Green

    $ready = Invoke-RestMethod -Uri "$Url/health/ready"
    Write-Host "  readiness: $ready" -ForegroundColor Green
    Write-Detail 'Readiness covers PostgreSQL, Qdrant and the model runtime.'
    Write-Detail 'A 503 here while Ollama starts is correct, not a bug.'
}

function Demo-Token {
    Write-Heading "Token for $UserId@$TenantId as $($Roles -join ', ')"

    $token = Get-Token $TenantId $UserId $Roles
    Write-Host "  permissions granted:" -ForegroundColor Green
    $token.permissions | ForEach-Object { Write-Host "    - $_" }
    Write-Detail 'A role name alone does not tell you what a token can do, so it reports the permissions.'

    return $token.accessToken
}

function Demo-Order([string]$token) {
    Write-Heading 'Ask about an order (tool calling over real data)'
    Write-Host '  > What is the status of order ORD-1001?'
    Write-Detail 'The model has to call get_order_status; it has no order data of its own.'

    $started = Get-Date
    $response = Invoke-Api '/api/chat' $token 'Post' @{ message = 'What is the status of order ORD-1001?' }
    $elapsed = [int]((Get-Date) - $started).TotalSeconds

    Write-Host ''
    Write-Host "  $($response.answer)" -ForegroundColor Green
    Write-Host ''
    Write-Detail "model=$($response.modelId)  tokens in/out=$($response.inputTokens)/$($response.outputTokens)  ${elapsed}s"
}

function Demo-Knowledge([string]$token) {
    Write-Heading 'Ask a question the knowledge base cannot answer'
    Write-Host '  > What is our refund policy for orbital lasers?'
    Write-Detail 'There are refund documents, so passages are retrieved. None of them mention this.'

    $response = Invoke-Api '/api/knowledge/ask' $token 'Post' `
        @{ question = 'What is our refund policy for orbital lasers?' }

    Write-Host ''
    Write-Host "  $($response.answer)" -ForegroundColor Green
    Write-Host "  grounding : $($response.grounding)" -ForegroundColor Yellow
    Write-Host "  grounded  : $($response.grounded)" -ForegroundColor Yellow
    Write-Host "  citations : $($response.citations.Count)  consulted: $($response.consulted.Count)"

    foreach ($warning in $response.warnings) {
        Write-Host "  ! $warning" -ForegroundColor Yellow
    }

    # Read from the response rather than asserted in advance. This caption used to claim the model
    # was never called, which was false - refund passages clear the threshold easily, and what
    # actually happens is Uncited: an answer, admitted to be unsupported, with the passages listed
    # so a reader can check. Saying "never called" while the model was called is the same class of
    # dishonesty the grounding states exist to prevent.
    switch ($response.grounding) {
        'NoEvidence' { Write-Detail 'Nothing cleared the relevance threshold, so the model was never called.' }
        'Uncited' { Write-Detail 'The model answered but marked nothing, so the platform says so and shows its sources.' }
        'Cited' { Write-Detail 'The answer carried citations into the retrieved passages.' }
    }

    Write-Detail 'In every case the claim travels with its evidence, or with the admission that it has none.'
}

function Demo-Tenant {
    Write-Heading 'Tenant isolation'

    $acme = (Get-Token 'acme' 'alice' @('Admin')).accessToken
    $contoso = (Get-Token 'contoso' 'carl' @('Admin')).accessToken

    $question = @{ question = 'What is the enterprise discount?' }

    $acmeResult = Invoke-Api '/api/knowledge/search' $acme 'Post' $question
    $contosoResult = Invoke-Api '/api/knowledge/search' $contoso 'Post' $question

    Write-Host "  same question, two tenants:" -ForegroundColor Yellow
    Write-Host "    acme    -> $($acmeResult.citations.Count) source(s): $(($acmeResult.citations.documentName) -join ', ')" -ForegroundColor Green
    Write-Host "    contoso -> $($contosoResult.citations.Count) source(s)" -ForegroundColor Green
    Write-Detail 'Same endpoint, same words, different token. The tenant comes from the token claim,'
    Write-Detail 'so a forged header changes nothing.'
}

function Demo-Rbac {
    Write-Heading 'RBAC and separation of duties'

    $analyst = (Get-Token $TenantId 'ana' @('Analyst')).accessToken
    $admin = (Get-Token $TenantId 'ada' @('Admin')).accessToken

    foreach ($pair in @(@{ Name = 'Analyst'; Token = $analyst }, @{ Name = 'Admin'; Token = $admin })) {
        try {
            Invoke-Api '/api/approvals' $pair.Token | Out-Null
            Write-Host "  $($pair.Name.PadRight(8)) -> 200 may approve high-risk actions" -ForegroundColor Green
        } catch {
            $code = $_.Exception.Response.StatusCode.value__
            Write-Host "  $($pair.Name.PadRight(8)) -> $code may NOT approve high-risk actions" -ForegroundColor Yellow
        }
    }

    Write-Detail 'An Analyst holds order.write, so they can request a cancellation.'
    Write-Detail 'Approving one needs highrisk.execute, which only Admin holds.'
}

function Demo-Approval([string]$token) {
    Write-Heading 'Human approval on a destructive action'
    Write-Host '  > Please cancel order ORD-1005, the customer changed their mind.'

    $run = Invoke-Api '/api/workflows' $token 'Post' @{
        input    = 'Please cancel order ORD-1005, the customer changed their mind.'
        workflow = 'order-action'
    }

    Write-Host "  run $($run.workflowId) started" -ForegroundColor Green
    Write-Detail 'This one takes a couple of minutes: it extracts the intent, then stops at the gate.'

    $deadline = (Get-Date).AddMinutes(10)
    do {
        Start-Sleep -Seconds 10
        $status = Invoke-Api "/api/workflows/$($run.workflowId)" $token
        Write-Host "    $($status.status) - $($status.currentStep)"
    } while ($status.status -notin @('WaitingForApproval', 'Completed', 'Failed', 'Cancelled') -and (Get-Date) -lt $deadline)

    if ($status.status -ne 'WaitingForApproval') {
        Write-Host "  ended as $($status.status)" -ForegroundColor Yellow
        return
    }

    $pending = (Invoke-Api '/api/approvals' $token).approvals | Select-Object -First 1

    Write-Host ''
    Write-Host '  Awaiting approval. NOTHING has been changed yet.' -ForegroundColor Yellow
    Write-Host "    action   : $($pending.capabilityName)  [$($pending.risk)]"
    Write-Host "    arguments: $($pending.arguments)"
    Write-Detail 'The exact arguments that will execute, not a summary of them. The approval is'
    Write-Detail 'bound to their hash, so approving this cannot authorise a different order.'
    Write-Host ''
    Write-Host "  To approve:  ./scripts/demo.ps1 -Demo Approve   (or)" -ForegroundColor Cyan
    Write-Host "  Invoke-RestMethod -Uri '$Url/api/workflows/$($run.workflowId)/approve' -Method Post ``" -ForegroundColor Cyan
    Write-Host "    -Headers @{Authorization='Bearer <token>'} -ContentType 'application/json' -Body '{}'" -ForegroundColor Cyan
}

# --------------------------------------------------------------------------------------------
try {
    Invoke-RestMethod -Uri "$Url/health/live" -TimeoutSec 5 | Out-Null
} catch {
    Write-Host "The API is not responding at $Url." -ForegroundColor Red
    Write-Host 'Start it with:  ./scripts/restart-api.ps1' -ForegroundColor Yellow
    exit 1
}

switch ($Demo) {
    'Health' { Demo-Health }
    'Token' { Demo-Token | Out-Null }
    'Order' { Demo-Order (Demo-Token) }
    'Knowledge' { Demo-Knowledge (Demo-Token) }
    'Tenant' { Demo-Tenant }
    'Rbac' { Demo-Rbac }
    'Approval' { Demo-Approval (Demo-Token) }
    'All' {
        Demo-Health
        $token = Demo-Token
        Demo-Order $token
        Demo-Knowledge $token
        Demo-Tenant
        Demo-Rbac
    }
}

Write-Host ''
