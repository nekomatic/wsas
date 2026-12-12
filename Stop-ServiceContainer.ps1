[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$composeFile = Join-Path $PSScriptRoot 'docker\docker-compose.yml'

if (-not (Test-Path -LiteralPath $composeFile)) {
    throw "docker-compose.yml not found at '$composeFile'."
}

docker info *> $null
if ($LASTEXITCODE -ne 0) {
    throw 'Docker daemon is not reachable. Ensure Docker Desktop for Windows is running (Linux containers mode).'
}

$runningCompose = (docker compose -f $composeFile ps --status running -q | Out-String).Trim()
if ($LASTEXITCODE -ne 0) {
    throw "Failed to query Compose service status (exit code $LASTEXITCODE)."
}

$runningByName = (docker ps -q --filter 'name=^/wsas-service$' --filter 'status=running' | Out-String).Trim()
if ($LASTEXITCODE -ne 0) {
    throw "Failed to query running Docker containers (exit code $LASTEXITCODE)."
}

if ([string]::IsNullOrWhiteSpace($runningCompose) -and [string]::IsNullOrWhiteSpace($runningByName)) {
    Write-Host "No running service container ('wsas-service') detected." -ForegroundColor Yellow
    return
}

if (-not [string]::IsNullOrWhiteSpace($runningCompose)) {
    docker compose -f $composeFile down --remove-orphans
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to stop container 'wsas-service' (exit code $LASTEXITCODE)."
    }
    Write-Host "Container 'wsas-service' stopped and removed." -ForegroundColor Green
    return
}

docker stop wsas-service | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "Failed to stop container 'wsas-service' (exit code $LASTEXITCODE)."
}

Write-Host "Container 'wsas-service' stopped." -ForegroundColor Green
