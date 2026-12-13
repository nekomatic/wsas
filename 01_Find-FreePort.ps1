[CmdletBinding()]
param(
    [ValidateRange(1024, 65535)]
    [int]$StartPort = 8080,

    [ValidateRange(1024, 65535)]
    [int]$EndPort = 8999,

    [ValidateNotNullOrEmpty()]
    [string]$EnvFile = (Join-Path $PSScriptRoot 'build\runtime\service.env')
)

$ErrorActionPreference = 'Stop'

function Test-PortFree([int]$Port) {
    $anyListener = $null
    $loopbackListener = $null
    $v6LoopbackListener = $null
    try {
        $anyListener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Any, $Port)
        $anyListener.Server.ExclusiveAddressUse = $true
        $anyListener.Start()
        $anyListener.Stop()

        $loopbackListener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, $Port)
        $loopbackListener.Server.ExclusiveAddressUse = $true
        $loopbackListener.Start()
        $loopbackListener.Stop()

        if ([System.Net.Sockets.Socket]::OSSupportsIPv6) {
            try {
                $v6LoopbackListener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::IPv6Loopback, $Port)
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

function Read-ExistingPort([string]$Path) {
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        foreach ($line in [System.IO.File]::ReadAllLines($Path)) {
            if ([string]::IsNullOrWhiteSpace($line) -or $line.TrimStart().StartsWith('#')) {
                continue
            }
            if ($line -match '^WSAS_PORT=(.*)$') {
                return $Matches[1].Trim()
            }
        }
    }
    return $null
}

function Set-EnvFileValue([string]$Path, [string]$Key, [string]$Value) {
    if (Test-Path -LiteralPath $Path -PathType Container) {
        throw "EnvFile path '$Path' points to a directory, not a file."
    }

    $parent = Split-Path -Parent $Path
    if (-not [string]::IsNullOrEmpty($parent) -and -not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }

    $entries = New-Object 'System.Collections.Generic.List[string]'
    $updated = $false
    if (Test-Path -LiteralPath $Path) {
        foreach ($line in [System.IO.File]::ReadAllLines($Path)) {
            if ($line -match "^$([regex]::Escape($Key))=") {
                $entries.Add("$Key=$Value")
                $updated = $true
            }
            elseif (-not [string]::IsNullOrWhiteSpace($line)) {
                $entries.Add($line)
            }
        }
    }

    if (-not $updated) {
        $entries.Add("$Key=$Value")
    }

    $content = ($entries -join "`n") + "`n"
    [System.IO.File]::WriteAllText($Path, $content, (New-Object System.Text.UTF8Encoding($false)))
}

try {
    if ([string]::IsNullOrWhiteSpace($EnvFile)) {
        throw 'EnvFile path cannot be empty.'
    }

    if ($EndPort -lt $StartPort) {
        throw "EndPort ($EndPort) must be greater than or equal to StartPort ($StartPort)."
    }

    $selectedPort = $null
    for ($port = $StartPort; $port -le $EndPort; $port++) {
        if (Test-PortFree -Port $port) {
            $selectedPort = $port
            break
        }
    }

    if ($null -eq $selectedPort) {
        throw "No free TCP port found in range $StartPort..$EndPort."
    }

    $previousPort = Read-ExistingPort -Path $EnvFile
    Set-EnvFileValue -Path $EnvFile -Key 'WSAS_PORT' -Value $selectedPort.ToString()

    if (-not [string]::IsNullOrWhiteSpace($previousPort) -and $previousPort -ne $selectedPort.ToString()) {
        Write-Warning "Updated WSAS_PORT from $previousPort to $selectedPort in '$EnvFile'. Restart any running service container and re-run .\05_Build-ClientAot.ps1 to keep client.config.json in sync."
    }

    Write-Output $selectedPort
    exit 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
