[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$composeFile = Join-Path $PSScriptRoot 'docker\docker-compose.yml'

if (-not (Test-Path -LiteralPath $composeFile)) {
    throw "docker-compose.yml not found at '$composeFile'."
}

docker compose -f $composeFile down --remove-orphans
if ($LASTEXITCODE -ne 0) {
    throw "Failed to stop container 'wsas-service' (exit code $LASTEXITCODE)."
}

Write-Host "Container 'wsas-service' stopped and removed." -ForegroundColor Green
