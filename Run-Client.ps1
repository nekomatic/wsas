[CmdletBinding()]
param(
    [string]$Measurements = '100k',

    [string]$OutputFile = (Join-Path $PSScriptRoot 'build\output\results.jsonl'),

    [ValidateRange(1, 65535)]
    [int]$Port,

    [string]$ApiKey,

    [int]$Seed,

    [int]$ChunkBytes,

    [int]$TimeoutSeconds,

    [string]$ConfigFile,

    [switch]$NoOutputFile,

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
                $map[$line.Substring(0, $eq).Trim()] = $line.Substring($eq + 1).Trim()
            }
        }
    }
    return $map
}

$clientExe = Join-Path $PSScriptRoot 'build\client\WSASClient.exe'
if (-not (Test-Path -LiteralPath $clientExe)) {
    throw "WSASClient executable not found at '$clientExe'. Run .\Build-ClientAot.ps1 first."
}

$cliArgs = New-Object 'System.Collections.Generic.List[string]'

if ($PSBoundParameters.ContainsKey('ConfigFile')) {
    $cliArgs.Add('--config')
    $cliArgs.Add($ConfigFile)

    if ($PSBoundParameters.ContainsKey('Port')) {
        $cliArgs.Add('--url')
        $cliArgs.Add("http://localhost:$Port")
    }
    if ($PSBoundParameters.ContainsKey('ApiKey')) {
        $cliArgs.Add('--api-key')
        $cliArgs.Add($ApiKey)
    }
    if ($PSBoundParameters.ContainsKey('Measurements')) {
        $cliArgs.Add('--measurements')
        $cliArgs.Add($Measurements)
    }
    if ($PSBoundParameters.ContainsKey('OutputFile') -and -not $NoOutputFile) {
        $cliArgs.Add('--output')
        $cliArgs.Add($OutputFile)
    }
}
else {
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

    if ([string]::IsNullOrWhiteSpace($effectiveKey)) {
        throw 'API key is required. Run .\New-ApiKey.ps1 first or pass -ApiKey.'
    }

    $cliArgs.Add('--url')
    $cliArgs.Add("http://localhost:$effectivePort")
    $cliArgs.Add('--api-key')
    $cliArgs.Add($effectiveKey)
    $cliArgs.Add('--measurements')
    $cliArgs.Add($Measurements)

    if (-not $NoOutputFile) {
        $cliArgs.Add('--output')
        $cliArgs.Add($OutputFile)
    }
}

if ($PSBoundParameters.ContainsKey('Seed')) {
    $cliArgs.Add('--seed')
    $cliArgs.Add($Seed.ToString())
}
if ($PSBoundParameters.ContainsKey('ChunkBytes')) {
    $cliArgs.Add('--chunk-bytes')
    $cliArgs.Add($ChunkBytes.ToString())
}
if ($PSBoundParameters.ContainsKey('TimeoutSeconds')) {
    $cliArgs.Add('--timeout-seconds')
    $cliArgs.Add($TimeoutSeconds.ToString())
}

& $clientExe @cliArgs
exit $LASTEXITCODE
