<#
.SYNOPSIS
  Rebuilds the documentation site and publishes it to GitHub Pages.

.DESCRIPTION
  The site is served from a SECOND, PUBLIC repository - poovarasasiva/ai-workbench-docs - holding
  only the built output, because GitHub Pages does not build from a private repository on the free
  plan and this one is private.

  When this repository becomes public, delete this script and add a deploy job to
  .github/workflows/docs.yml instead: the workflow already builds the site, and Pages can then be
  served from it directly. The baseUrl would change to /universal-ai-workbench/, which is why it is
  read from the environment rather than hard-coded - a hard-coded '/' breaks a site served from a
  subpath in the least obvious way possible, as a page that loads with no CSS.

.EXAMPLE
  ./scripts/publish-docs.ps1
#>
[CmdletBinding()]
param(
    [string]$Repository = 'https://github.com/poovarasasiva/ai-workbench-docs.git',
    [string]$BaseUrl = '/ai-workbench-docs/'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$website = Join-Path $root 'website'
$build = Join-Path $website 'build'

Write-Host '=== Building' -ForegroundColor Cyan

# The build reads both from the environment. Set them here rather than in the config so the same
# source serves Netlify at a domain root and Pages at a subpath.
$env:DOCS_URL = 'https://poovarasasiva.github.io'
$env:DOCS_BASE_URL = $BaseUrl

Push-Location $website
try {
    npm run build
    if ($LASTEXITCODE -ne 0) { throw 'The documentation build failed.' }
}
finally {
    Pop-Location
}

Write-Host '=== Publishing' -ForegroundColor Cyan

$staging = Join-Path ([System.IO.Path]::GetTempPath()) "ai-workbench-docs-$(Get-Random)"
New-Item -ItemType Directory -Path $staging | Out-Null

try {
    Copy-Item -Path (Join-Path $build '*') -Destination $staging -Recurse

    # Without this, Pages runs the output through Jekyll, which ignores every directory whose name
    # starts with an underscore - and a Docusaurus build has them.
    New-Item -ItemType File -Path (Join-Path $staging '.nojekyll') | Out-Null

    Push-Location $staging
    try {
        git init -q -b main
        git add -A
        git commit -q -m "docs: rebuild from $(git -C $root rev-parse --short HEAD)"
        git remote add origin $Repository

        # Force, deliberately: the published site is output, not history. Its commits say nothing
        # the source repository does not say better, and keeping them would grow a repository of
        # generated files for no reader's benefit.
        git push -q --force origin main
    }
    finally {
        Pop-Location
    }
}
finally {
    Remove-Item -Recurse -Force $staging -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host '  https://poovarasasiva.github.io/ai-workbench-docs/' -ForegroundColor Green
Write-Host '  Pages takes about a minute to serve the new build.' -ForegroundColor DarkGray
