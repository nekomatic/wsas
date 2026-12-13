[CmdletBinding()]
param(
    [ValidateRange(24, 192)]
    [int]$ByteLength = 32,

    [ValidateNotNullOrEmpty()]
    [string]$SecretsDir = (Join-Path $PSScriptRoot 'build\secrets'),

    [ValidateNotNullOrEmpty()]
    [string]$SecretFileName = 'Authentication__ApiKey'
)

$ErrorActionPreference = 'Stop'

try {
    if ([string]::IsNullOrWhiteSpace($SecretsDir)) {
        throw 'SecretsDir path cannot be empty.'
    }

    if ([string]::IsNullOrWhiteSpace($SecretFileName) -or
        $SecretFileName.Contains('/') -or
        $SecretFileName.Contains('\') -or
        $SecretFileName.Contains('..')) {
        throw "SecretFileName '$SecretFileName' must be a plain file name without path separators or '..'."
    }

    if (Test-Path -LiteralPath $SecretsDir -PathType Leaf) {
        throw "SecretsDir '$SecretsDir' points to a file, not a directory."
    }

    if (-not (Test-Path -LiteralPath $SecretsDir)) {
        New-Item -ItemType Directory -Path $SecretsDir -Force | Out-Null
    }

    $secretPath = Join-Path $SecretsDir $SecretFileName
    if (Test-Path -LiteralPath $secretPath -PathType Container) {
        throw "Secret target '$secretPath' is a directory, not a file."
    }
    $alreadyExists = Test-Path -LiteralPath $secretPath -PathType Leaf

    $bytes = New-Object byte[] $ByteLength
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $rng.GetBytes($bytes)
    }
    finally {
        $rng.Dispose()
    }

    $token = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')

    [System.IO.File]::WriteAllText($secretPath, $token, (New-Object System.Text.UTF8Encoding($false)))

    if ($alreadyExists) {
        Write-Warning "Overwrote existing API key at '$secretPath'. Restart any running service container and re-run .\05_Build-ClientAot.ps1 to keep client.config.json in sync."
    }

    Write-Output $token
    exit 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
