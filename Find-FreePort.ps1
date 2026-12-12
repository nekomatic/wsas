[CmdletBinding()]
param(
    [ValidateRange(1024, 65535)]
    [int]$StartPort = 8080,

    [ValidateRange(1024, 65535)]
    [int]$EndPort = 8999,

    [string]$EnvFile = (Join-Path $PSScriptRoot 'build\runtime\service.env')
)

$ErrorActionPreference = 'Stop'

if ($EndPort -lt $StartPort) {
    throw "EndPort ($EndPort) must be greater than or equal to StartPort ($StartPort)."
}

function Test-PortFree([int]$Port) {
    $anyListener = $null
    $loopbackListener = $null
    try {
        $anyListener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Any, $Port)
        $anyListener.Server.ExclusiveAddressUse = $true
        $anyListener.Start()
        $anyListener.Stop()

        $loopbackListener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, $Port)
        $loopbackListener.Server.ExclusiveAddressUse = $true
        $loopbackListener.Start()
        $loopbackListener.Stop()

        return $true
    }
    catch {
        return $false
    }
    finally {
        if ($null -ne $anyListener) { try { $anyListener.Stop() } catch {} }
        if ($null -ne $loopbackListener) { try { $loopbackListener.Stop() } catch {} }
    }
}

function Set-EnvFileValue([string]$Path, [string]$Key, [string]$Value) {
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

Set-EnvFileValue -Path $EnvFile -Key 'WSAS_PORT' -Value $selectedPort.ToString()
Write-Output $selectedPort
