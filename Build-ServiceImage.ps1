[CmdletBinding()]
param(
    [switch]$NoCache
)

$ErrorActionPreference = 'Stop'

$composeFile = Join-Path $PSScriptRoot 'docker\docker-compose.yml'

if (-not (Test-Path -LiteralPath $composeFile)) {
    throw "docker-compose.yml not found at '$composeFile'."
}

docker info *> $null
if ($LASTEXITCODE -ne 0) {
    throw 'Docker daemon is not reachable. Ensure Docker Desktop for Windows is running (Linux containers mode).'
}

$argsList = New-Object 'System.Collections.Generic.List[string]'
$argsList.Add('compose')
$argsList.Add('-f')
$argsList.Add($composeFile)
$argsList.Add('build')
if ($NoCache) {
    $argsList.Add('--no-cache')
}
$argsList.Add('wsas-service')

& docker @argsList
if ($LASTEXITCODE -ne 0) {
    throw "Docker image build failed with exit code $LASTEXITCODE."
}

Write-Host 'Docker image ready: wsas-service:local' -ForegroundColor Green
