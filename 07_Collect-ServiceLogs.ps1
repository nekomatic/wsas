[CmdletBinding()]
param(
    [string]$OutputFile,

    [ValidateNotNullOrEmpty()]
    [string]$OutputDir = (Join-Path $PSScriptRoot 'build\logs'),

    [ValidateNotNullOrEmpty()]
    [string]$ContainerName = 'wsas-service',

    [switch]$Timestamps,

    [string]$Since,

    [ValidateRange(1, 1000000)]
    [int]$Tail,

    [switch]$Follow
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
    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        throw 'OutputDir path cannot be empty.'
    }
    if ([string]::IsNullOrWhiteSpace($ContainerName)) {
        throw 'ContainerName cannot be empty.'
    }
    if ($PSBoundParameters.ContainsKey('OutputFile') -and [string]::IsNullOrWhiteSpace($OutputFile)) {
        throw 'OutputFile path cannot be empty when specified.'
    }

    if ($null -eq (Get-Command docker -ErrorAction SilentlyContinue)) {
        throw "Docker CLI ('docker') was not found on PATH. Install Docker Desktop for Windows and ensure it is on PATH."
    }

    $infoResult = Invoke-DockerQuiet -DockerArgs @('info', '--format', '{{.OSType}}')
    if ($infoResult.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($infoResult.Output)) {
        throw 'Docker daemon is not reachable. Ensure Docker Desktop for Windows is running (Linux containers mode).'
    }

    $containerQuery = Invoke-DockerQuiet -DockerArgs @('ps', '-a', '-q', '--filter', "name=^/$ContainerName$")
    if ($containerQuery.ExitCode -ne 0) {
        throw "Failed to query Docker containers (exit code $($containerQuery.ExitCode))."
    }
    if ([string]::IsNullOrWhiteSpace($containerQuery.Output)) {
        Write-Host "No container named '$ContainerName' was found to collect logs from." -ForegroundColor Yellow
        exit 0
    }

    $targetPath = if ($PSBoundParameters.ContainsKey('OutputFile')) {
        $OutputFile
    }
    else {
        $ts = (Get-Date).ToString('yyyyMMdd_HHmmss', [System.Globalization.CultureInfo]::InvariantCulture)
        Join-Path $OutputDir "wsas-service_${ts}.log"
    }

    if (Test-Path -LiteralPath $targetPath -PathType Container) {
        throw "OutputFile '$targetPath' points to a directory, not a file."
    }

    $parentDir = Split-Path -Parent $targetPath
    if (-not [string]::IsNullOrEmpty($parentDir)) {
        if (Test-Path -LiteralPath $parentDir -PathType Leaf) {
            throw "Target directory '$parentDir' points to a file, not a directory."
        }
        if (-not (Test-Path -LiteralPath $parentDir)) {
            New-Item -ItemType Directory -Path $parentDir -Force | Out-Null
        }
    }

    $logArgs = New-Object 'System.Collections.Generic.List[string]'
    $logArgs.Add('logs')
    if ($Timestamps) {
        $logArgs.Add('--timestamps')
    }
    if ($PSBoundParameters.ContainsKey('Since') -and -not [string]::IsNullOrWhiteSpace($Since)) {
        $logArgs.Add('--since')
        $logArgs.Add($Since)
    }
    if ($PSBoundParameters.ContainsKey('Tail')) {
        $logArgs.Add('--tail')
        $logArgs.Add($Tail.ToString())
    }
    if ($Follow) {
        $logArgs.Add('--follow')
    }
    $logArgs.Add($ContainerName)

    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    $prevConsoleEnc = [Console]::OutputEncoding
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'

    if ($Follow) {
        $lineCount = 0
        $writer = New-Object System.IO.StreamWriter($targetPath, $false, $utf8NoBom)
        $writer.AutoFlush = $true
        try {
            [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
            & docker @logArgs 2>&1 | ForEach-Object {
                $text = if ($_ -is [System.Management.Automation.ErrorRecord]) {
                    $_.Exception.Message
                }
                else {
                    [string]$_
                }
                $writer.WriteLine($text)
                Write-Output $text
                $lineCount++
            }
            $dockerExit = $LASTEXITCODE
        }
        finally {
            [Console]::OutputEncoding = $prevConsoleEnc
            $ErrorActionPreference = $prevEap
            $writer.Dispose()
        }

        if ($dockerExit -ne 0) {
            throw "Failed to stream logs from '$ContainerName' (exit code $dockerExit)."
        }

        Write-Host "Saved $lineCount streamed log line(s) from '$ContainerName' to '$targetPath'." -ForegroundColor Green
        exit 0
    }

    $lines = New-Object 'System.Collections.Generic.List[string]'
    try {
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $rawItems = & docker @logArgs 2>&1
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
        throw "Failed to collect logs from '$ContainerName' (exit code $dockerExit)."
    }

    [System.IO.File]::WriteAllLines($targetPath, $lines, $utf8NoBom)
    Write-Host "Saved $($lines.Count) log line(s) from '$ContainerName' to '$targetPath'." -ForegroundColor Green
    exit 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
