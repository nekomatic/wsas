[CmdletBinding()]
param(
    [switch]$NoCache
)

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
    $dockerfile = Join-Path $PSScriptRoot 'docker\Dockerfile'

    if (-not (Test-Path -LiteralPath $composeFile -PathType Leaf)) {
        throw "docker-compose.yml not found at '$composeFile'."
    }
    if (-not (Test-Path -LiteralPath $dockerfile -PathType Leaf)) {
        throw "Dockerfile not found at '$dockerfile'."
    }

    if ($null -eq (Get-Command docker -ErrorAction SilentlyContinue)) {
        throw "Docker CLI ('docker') was not found on PATH. Install Docker Desktop for Windows and ensure it is on PATH."
    }

    $infoResult = Invoke-DockerQuiet -DockerArgs @('info', '--format', '{{.OSType}}')
    if ($infoResult.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($infoResult.Output)) {
        throw 'Docker daemon is not reachable. Ensure Docker Desktop for Windows is running (Linux containers mode).'
    }
    if ($infoResult.Output -ne 'linux') {
        throw "Docker Desktop is running in '$($infoResult.Output)' containers mode; switch to Linux containers mode."
    }

    $composeResult = Invoke-DockerQuiet -DockerArgs @('compose', 'version')
    if ($composeResult.ExitCode -ne 0) {
        throw "Docker Compose v2 ('docker compose') is not available. Update Docker Desktop for Windows."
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
    exit 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
