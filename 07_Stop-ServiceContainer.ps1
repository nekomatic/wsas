[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

function Invoke-DockerQuiet([string[]]$DockerArgs) {
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = (& docker @DockerArgs 2>$null | Out-String).Trim()
        return @{
            ExitCode = $LASTEXITCODE
            Output   = $output
        }
    }
    finally {
        $ErrorActionPreference = $prevEap
    }
}

try {
    $composeFile = Join-Path $PSScriptRoot 'docker\docker-compose.yml'
    if (-not (Test-Path -LiteralPath $composeFile -PathType Leaf)) {
        throw "docker-compose.yml not found at '$composeFile'."
    }

    if ($null -eq (Get-Command docker -ErrorAction SilentlyContinue)) {
        throw "Docker CLI ('docker') was not found on PATH. Install Docker Desktop for Windows and ensure it is on PATH."
    }

    $infoResult = Invoke-DockerQuiet -DockerArgs @('info', '--format', '{{.OSType}}')
    if ($infoResult.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($infoResult.Output)) {
        throw 'Docker daemon is not reachable. Ensure Docker Desktop for Windows is running (Linux containers mode).'
    }

    $composeVersion = Invoke-DockerQuiet -DockerArgs @('compose', 'version')
    if ($composeVersion.ExitCode -ne 0) {
        throw "Docker Compose v2 ('docker compose') is not available. Update Docker Desktop for Windows."
    }

    $runningCompose = Invoke-DockerQuiet -DockerArgs @('compose', '-f', $composeFile, 'ps', '--status', 'running', '-q')
    if ($runningCompose.ExitCode -ne 0) {
        throw "Failed to query Compose service status (exit code $($runningCompose.ExitCode))."
    }

    $runningByName = Invoke-DockerQuiet -DockerArgs @('ps', '-q', '--filter', 'name=^/wsas-service$', '--filter', 'status=running')
    if ($runningByName.ExitCode -ne 0) {
        throw "Failed to query running Docker containers (exit code $($runningByName.ExitCode))."
    }

    if ([string]::IsNullOrWhiteSpace($runningCompose.Output) -and [string]::IsNullOrWhiteSpace($runningByName.Output)) {
        Write-Host "No running service container ('wsas-service') detected." -ForegroundColor Yellow
        exit 0
    }

    if (-not [string]::IsNullOrWhiteSpace($runningCompose.Output)) {
        docker compose -f $composeFile down --remove-orphans
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to stop container 'wsas-service' (exit code $LASTEXITCODE)."
        }
        Write-Host "Container 'wsas-service' stopped and removed." -ForegroundColor Green
        exit 0
    }

    docker stop wsas-service | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to stop container 'wsas-service' (exit code $LASTEXITCODE)."
    }

    Write-Host "Container 'wsas-service' stopped." -ForegroundColor Green
    exit 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
