[CmdletBinding()]
param(
    [ValidateRange(24, 192)]
    [int]$ByteLength = 32,

    [string]$EnvFile = (Join-Path $PSScriptRoot 'build\runtime\service.env')
)

$ErrorActionPreference = 'Stop'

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

$bytes = New-Object byte[] $ByteLength
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $rng.GetBytes($bytes)
}
finally {
    $rng.Dispose()
}

$token = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')

Set-EnvFileValue -Path $EnvFile -Key 'WSAS_API_KEY' -Value $token
Write-Output $token
