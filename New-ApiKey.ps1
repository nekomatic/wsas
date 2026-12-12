[CmdletBinding()]
param(
    [ValidateRange(24, 192)]
    [int]$ByteLength = 32,

    [string]$SecretsDir = (Join-Path $PSScriptRoot 'build\secrets'),

    [string]$SecretFileName = 'Authentication__ApiKey'
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $SecretsDir)) {
    New-Item -ItemType Directory -Path $SecretsDir -Force | Out-Null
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

$secretPath = Join-Path $SecretsDir $SecretFileName
[System.IO.File]::WriteAllText($secretPath, $token, (New-Object System.Text.UTF8Encoding($false)))
Write-Output $token
