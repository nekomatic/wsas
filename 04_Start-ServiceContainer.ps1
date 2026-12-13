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

    [ValidateNotNullOrEmpty()]
    [string]$EnvFile = (Join-Path $PSScriptRoot 'build\runtime\service.env'),

    [ValidateNotNullOrEmpty()]
    [string]$SecretsDir = (Join-Path $PSScriptRoot 'build\secrets')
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

function Read-EnvFile([string]$Path) {
    $map = @{}
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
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
        throw 'API key is required. Run .\02_New-ApiKey.ps1 first or pass -ApiKey.'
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

function Test-PortFree([int]$TargetPort) {
    $anyListener = $null
    $loopbackListener = $null
    $v6LoopbackListener = $null
    try {
        $anyListener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Any, $TargetPort)
        $anyListener.Server.ExclusiveAddressUse = $true
        $anyListener.Start()
        $anyListener.Stop()

        $loopbackListener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, $TargetPort)
        $loopbackListener.Server.ExclusiveAddressUse = $true
        $loopbackListener.Start()
        $loopbackListener.Stop()

        if ([System.Net.Sockets.Socket]::OSSupportsIPv6) {
            try {
                $v6LoopbackListener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::IPv6Loopback, $TargetPort)
                $v6LoopbackListener.Server.ExclusiveAddressUse = $true
                $v6LoopbackListener.Start()
                $v6LoopbackListener.Stop()
            }
            catch [System.Net.Sockets.SocketException] {
                $code = $_.Exception.SocketErrorCode
                if ($code -ne [System.Net.Sockets.SocketError]::AddressFamilyNotSupported -and
                    $code -ne [System.Net.Sockets.SocketError]::AddressNotAvailable) {
                    return $false
                }
            }
        }

        return $true
    }
    catch {
        return $false
    }
    finally {
        if ($null -ne $anyListener) { try { $anyListener.Stop() } catch {} }
        if ($null -ne $loopbackListener) { try { $loopbackListener.Stop() } catch {} }
        if ($null -ne $v6LoopbackListener) { try { $v6LoopbackListener.Stop() } catch {} }
    }
}

try {
    if ([string]::IsNullOrWhiteSpace($EnvFile)) {
        throw 'EnvFile path cannot be empty.'
    }
    if ([string]::IsNullOrWhiteSpace($SecretsDir)) {
        throw 'SecretsDir path cannot be empty.'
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
    if ($infoResult.Output -ne 'linux') {
        throw "Docker Desktop is running in '$($infoResult.Output)' containers mode; switch to Linux containers mode."
    }

    $composeResult = Invoke-DockerQuiet -DockerArgs @('compose', 'version')
    if ($composeResult.ExitCode -ne 0) {
        throw "Docker Compose v2 ('docker compose') is not available. Update Docker Desktop for Windows."
    }

    $runningResult = Invoke-DockerQuiet -DockerArgs @('ps', '-q', '--filter', 'name=^/wsas-service$', '--filter', 'status=running')
    if ($runningResult.ExitCode -ne 0) {
        throw "Failed to query running Docker containers (exit code $($runningResult.ExitCode))."
    }
    if (-not [string]::IsNullOrWhiteSpace($runningResult.Output)) {
        Write-Host "Service container 'wsas-service' is already running. Run .\08_Stop-ServiceContainer.ps1 first if you want to restart it." -ForegroundColor Yellow
        $overrideFlags = @('Port', 'ApiKey', 'Foreground', 'LogLevel', 'LogFormat') | Where-Object { $PSBoundParameters.ContainsKey($_) }
        if (@($overrideFlags).Count -gt 0) {
            $flagList = ($overrideFlags | ForEach-Object { "-$_" }) -join ', '
            Write-Warning "Ignoring startup option(s) ($flagList) because container 'wsas-service' is already running."
        }
        exit 0
    }

    $existingStopped = Invoke-DockerQuiet -DockerArgs @('ps', '-a', '--filter', 'name=^/wsas-service$', '--format', '{{.Label "com.docker.compose.project"}}')
    if ($existingStopped.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($existingStopped.Output)) {
        if ($existingStopped.Output -ne 'wsas') {
            throw "A non-Compose container named 'wsas-service' already exists. Remove it with 'docker rm wsas-service' or '.\09_Teardown-Environment.ps1' first."
        }
    }

    $envValues = Read-EnvFile -Path $EnvFile
    $effectivePort = 0
    if ($PSBoundParameters.ContainsKey('Port')) {
        $effectivePort = $Port
    }
    elseif ($envValues.ContainsKey('WSAS_PORT') -and -not [string]::IsNullOrWhiteSpace($envValues['WSAS_PORT'])) {
        $parsedPort = 0
        if (-not [int]::TryParse($envValues['WSAS_PORT'], [ref]$parsedPort) -or $parsedPort -lt 1 -or $parsedPort -gt 65535) {
            throw "Invalid WSAS_PORT '$($envValues['WSAS_PORT'])' in '$EnvFile'. Run .\01_Find-FreePort.ps1 or pass -Port."
        }
        $effectivePort = $parsedPort
    }
    else {
        throw 'Port is not configured. Run .\01_Find-FreePort.ps1 first or pass -Port.'
    }

    $secretFile = Join-Path $SecretsDir 'Authentication__ApiKey'
    $effectiveKey = if ($PSBoundParameters.ContainsKey('ApiKey')) {
        $ApiKey
    }
    elseif (Test-Path -LiteralPath $secretFile -PathType Leaf) {
        ([System.IO.File]::ReadAllText($secretFile)).Trim()
    }
    else {
        ''
    }

    Assert-ValidApiKey -Key $effectiveKey

    $imageCheck = Invoke-DockerQuiet -DockerArgs @('image', 'inspect', 'wsas-service:local')
    if ($imageCheck.ExitCode -ne 0) {
        throw "Docker image 'wsas-service:local' was not found. Run .\03_Build-ServiceImage.ps1 first."
    }

    if (-not (Test-PortFree -TargetPort $effectivePort)) {
        throw "Port $effectivePort is already in use on the host. Run .\01_Find-FreePort.ps1 or pass a free -Port."
    }

    if (Test-Path -LiteralPath $SecretsDir -PathType Leaf) {
        throw "SecretsDir '$SecretsDir' points to a file, not a directory."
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
        if (Test-Path -LiteralPath $EnvFile -PathType Leaf) {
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
            $stillRunning = Invoke-DockerQuiet -DockerArgs @('ps', '-q', '--filter', 'name=^/wsas-service$', '--filter', 'status=running')
            if ($stillRunning.ExitCode -eq 0 -and [string]::IsNullOrWhiteSpace($stillRunning.Output)) {
                throw "Container 'wsas-service' exited unexpectedly during startup. Check: docker logs wsas-service"
            }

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
            Write-Host "Logging            : stdout ($LogFormat, level=$LogLevel) -> .\07_Collect-ServiceLogs.ps1 -Follow"
            Write-Host 'Stop container     : .\08_Stop-ServiceContainer.ps1  (or: docker compose -f docker/docker-compose.yml down)'
        }
    }

    exit 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
