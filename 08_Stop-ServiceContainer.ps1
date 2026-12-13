[CmdletBinding()]
param(
    [switch]$SkipLogs,

    [ValidateNotNullOrEmpty()]
    [string]$LogsDir = (Join-Path $PSScriptRoot 'build\logs')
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

function Export-ContainerLogs([string]$ContainerName, [string]$TargetDirectory) {
    if (Test-Path -LiteralPath $TargetDirectory -PathType Leaf) {
        throw "LogsDir '$TargetDirectory' points to a file, not a directory."
    }
    if (-not (Test-Path -LiteralPath $TargetDirectory)) {
        New-Item -ItemType Directory -Path $TargetDirectory -Force | Out-Null
    }

    $ts = (Get-Date).ToString('yyyyMMdd_HHmmss', [System.Globalization.CultureInfo]::InvariantCulture)
    $logFile = Join-Path $TargetDirectory "wsas-service_${ts}.log"

    $lines = New-Object 'System.Collections.Generic.List[string]'
    $prevConsoleEnc = [Console]::OutputEncoding
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $rawItems = & docker logs $ContainerName 2>&1
        $dockerExit = $LASTEXITCODE
        foreach ($item in $rawItems) {
            $text = if ($item -is [System.Management.Automation.ErrorRecord]) {
                $item.Exception.Message
            }
            else {
                [string]$item
            }
            $lines.Add($text)
        }
    }
    finally {
        [Console]::OutputEncoding = $prevConsoleEnc
        $ErrorActionPreference = $prevEap
    }

    if ($dockerExit -ne 0) {
        throw "docker logs failed with exit code $dockerExit."
    }

    [System.IO.File]::WriteAllLines($logFile, $lines, (New-Object System.Text.UTF8Encoding($false)))
    return @{
        Path  = $logFile
        Count = $lines.Count
    }
}

try {
    if ([string]::IsNullOrWhiteSpace($LogsDir)) {
        throw 'LogsDir path cannot be empty.'
    }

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

    if (-not $SkipLogs) {
        try {
            $exported = Export-ContainerLogs -ContainerName 'wsas-service' -TargetDirectory $LogsDir
            Write-Host "Saved $($exported.Count) log line(s) to '$($exported.Path)'." -ForegroundColor Cyan
        }
        catch {
            Write-Warning "Failed to export container logs before stopping: $($_.Exception.Message)"
        }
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
