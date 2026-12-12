[CmdletBinding()]
param(
    [ValidateRange(1, 65535)]
    [int]$Port,

    [string]$ApiKey,

    [switch]$Foreground,

    [ValidateSet('Trace', 'Debug', 'Information', 'Warning', 'Error')]
    [string]$LogLevel = 'Information',

    [ValidateSet('json', 'simple')]
    [string]$LogFormat = 'json',

    [string]$EnvFile = (Join-Path $PSScriptRoot 'build\runtime\service.env'),

    [string]$SecretsDir = (Join-Path $PSScriptRoot 'build\secrets')
)

$ErrorActionPreference = 'Stop'

function Read-EnvFile([string]$Path) {
    $map = @{}
    if (Test-Path -LiteralPath $Path) {
        foreach ($line in [System.IO.File]::ReadAllLines($Path)) {
            if ([string]::IsNullOrWhiteSpace($line) -or $line.TrimStart().StartsWith('#')) {
                continue
            }
            $eq = $line.IndexOf('=')
            if ($eq -gt 0) {
                $k = $line.Substring(0, $eq).Trim()
                $v = $line.Substring($eq + 1).Trim()
                $map[$k] = $v
            }
        }
    }
    return $map
}

function Assert-ValidApiKey([string]$Key) {
    if ([string]::IsNullOrWhiteSpace($Key)) {
        throw 'API key is required. Run .\New-ApiKey.ps1 first or pass -ApiKey.'
    }

    foreach ($ch in $Key.ToCharArray()) {
        $code = [int]$ch
        if ($code -lt 0x21 -or $code -gt 0x7E) {
            throw 'API key must contain only printable non-whitespace ASCII characters.'
        }
    }

    $utf8Bytes = [System.Text.Encoding]::UTF8.GetByteCount($Key)
    if ($utf8Bytes -gt 256) {
        throw "API key length ($utf8Bytes bytes) exceeds default service MaxHeaderBytes (256)."
    }

    if ($Key.Length -lt 32) {
        Write-Warning "API key length ($($Key.Length)) is shorter than the recommended minimum of 32 characters."
    }
}

$composeFile = Join-Path $PSScriptRoot 'docker\docker-compose.yml'
$envValues = Read-EnvFile -Path $EnvFile

$effectivePort = if ($PSBoundParameters.ContainsKey('Port')) {
    $Port
} elseif ($envValues.ContainsKey('WSAS_PORT') -and -not [string]::IsNullOrWhiteSpace($envValues['WSAS_PORT'])) {
    [int]$envValues['WSAS_PORT']
} else {
    throw 'Port is not configured. Run .\Find-FreePort.ps1 first or pass -Port.'
}

$secretFile = Join-Path $SecretsDir 'Authentication__ApiKey'
$effectiveKey = if ($PSBoundParameters.ContainsKey('ApiKey')) {
    $ApiKey
} elseif (Test-Path -LiteralPath $secretFile) {
    ([System.IO.File]::ReadAllText($secretFile)).Trim()
} else {
    ''
}

Assert-ValidApiKey -Key $effectiveKey

docker info *> $null
if ($LASTEXITCODE -ne 0) {
    throw 'Docker daemon is not reachable. Ensure Docker Desktop for Windows is running (Linux containers mode).'
}

$runningContainerId = (docker ps -q --filter 'name=^/wsas-service$' --filter 'status=running' | Out-String).Trim()
if ($LASTEXITCODE -ne 0) {
    throw "Failed to query running Docker containers (exit code $LASTEXITCODE)."
}
if (-not [string]::IsNullOrWhiteSpace($runningContainerId)) {
    throw "Service container 'wsas-service' is already running; cannot start another instance. Run .\Stop-ServiceContainer.ps1 first if you want to restart it."
}

if (-not (Test-Path -LiteralPath $SecretsDir)) {
    New-Item -ItemType Directory -Path $SecretsDir -Force | Out-Null
}
if ($PSBoundParameters.ContainsKey('ApiKey')) {
    [System.IO.File]::WriteAllText($secretFile, $effectiveKey, (New-Object System.Text.UTF8Encoding($false)))
}

$resolvedSecretsDir = (Resolve-Path -LiteralPath $SecretsDir).Path

$prevPort = $env:WSAS_PORT
$prevSecretsDir = $env:WSAS_SECRETS_DIR
$prevLogLevel = $env:WSAS_LOG_LEVEL
$prevLogFormat = $env:WSAS_LOG_FORMAT
try {
    $env:WSAS_PORT = $effectivePort.ToString()
    $env:WSAS_SECRETS_DIR = $resolvedSecretsDir
    $env:WSAS_LOG_LEVEL = $LogLevel
    $env:WSAS_LOG_FORMAT = $LogFormat

    $argsList = New-Object 'System.Collections.Generic.List[string]'
    $argsList.Add('compose')
    $argsList.Add('-f')
    $argsList.Add($composeFile)
    if (Test-Path -LiteralPath $EnvFile) {
        $argsList.Add('--env-file')
        $argsList.Add($EnvFile)
    }
    $argsList.Add('up')
    if (-not $Foreground) {
        $argsList.Add('-d')
    }
    $argsList.Add('--no-build')
    $argsList.Add('--force-recreate')
    $argsList.Add('wsas-service')

    & docker @argsList
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to start container 'wsas-service' (exit code $LASTEXITCODE)."
    }
}
finally {
    $env:WSAS_PORT = $prevPort
    $env:WSAS_SECRETS_DIR = $prevSecretsDir
    $env:WSAS_LOG_LEVEL = $prevLogLevel
    $env:WSAS_LOG_FORMAT = $prevLogFormat
}

if (-not $Foreground) {
    $healthUrl = "http://localhost:$effectivePort/health"
    $healthHeaders = @{ 'X-Api-Key' = $effectiveKey }
    $healthy = $false
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        try {
            $resp = Invoke-WebRequest -UseBasicParsing -Uri $healthUrl -Headers $healthHeaders -TimeoutSec 2
            if ($resp.StatusCode -eq 200) {
                $healthy = $true
                break
            }
        }
        catch {
            Start-Sleep -Milliseconds 500
        }
    }

    if (-not $healthy) {
        Write-Warning "Container 'wsas-service' started, but '$healthUrl' did not return HTTP 200 within 15s. Check: docker logs wsas-service"
    }
    else {
        Write-Host "Container 'wsas-service' is healthy at http://localhost:$effectivePort" -ForegroundColor Green
        Write-Host "Aggregate endpoint : http://localhost:$effectivePort/api/weather/aggregate"
        Write-Host "Logging            : stdout ($LogFormat, level=$LogLevel) -> docker logs -f wsas-service"
        Write-Host 'Stop container     : .\Stop-ServiceContainer.ps1  (or: docker compose -f docker/docker-compose.yml down)'
    }
}
