[CmdletBinding()]
param(
    [string]$OutputDir = (Join-Path $PSScriptRoot 'build\client'),

    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [string]$Runtime = '',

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

$clientProj = Join-Path $PSScriptRoot 'src\WSAS.Client\WSAS.Client.csproj'
$outputResultsDir = Join-Path $PSScriptRoot 'build\output'

if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}
if (-not (Test-Path -LiteralPath $outputResultsDir)) {
    New-Item -ItemType Directory -Path $outputResultsDir -Force | Out-Null
}

$resolvedOutputDir = (Resolve-Path -LiteralPath $OutputDir).Path
$publishArgs = New-Object 'System.Collections.Generic.List[string]'
$publishArgs.Add('publish')
$publishArgs.Add($clientProj)
$publishArgs.Add('-c')
$publishArgs.Add($Configuration)
$publishArgs.Add('-o')
$publishArgs.Add($resolvedOutputDir)
$publishArgs.Add('--nologo')
if (-not [string]::IsNullOrWhiteSpace($Runtime)) {
    $publishArgs.Add('-r')
    $publishArgs.Add($Runtime)
}

& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "Native AOT publish of WSAS.Client failed with exit code $LASTEXITCODE."
}

$exePath = Join-Path $resolvedOutputDir 'WSASClient.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    $exePath = Join-Path $resolvedOutputDir 'WSASClient'
}

$envValues = Read-EnvFile -Path $EnvFile
$port = if ($envValues.ContainsKey('WSAS_PORT') -and -not [string]::IsNullOrWhiteSpace($envValues['WSAS_PORT'])) { $envValues['WSAS_PORT'] } else { '8080' }
$secretFile = Join-Path $SecretsDir 'Authentication__ApiKey'
$apiKey = if (Test-Path -LiteralPath $secretFile) { ([System.IO.File]::ReadAllText($secretFile)).Trim() } else { '' }
$defaultResultsFile = './build/output/results.jsonl'

$configObj = [ordered]@{
    url            = "http://localhost:$port"
    apiKey         = $apiKey
    apiKeyHeader   = 'X-Api-Key'
    measurements   = '100k'
    outputFile     = $defaultResultsFile
    chunkBytes     = 65536
    timeoutSeconds = 0
}

$configPath = Join-Path $resolvedOutputDir 'client.config.json'
$jsonText = ($configObj | ConvertTo-Json -Depth 2) + "`n"
[System.IO.File]::WriteAllText($configPath, $jsonText, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Native AOT client built : $exePath" -ForegroundColor Green
Write-Host "Client JSON config      : $configPath"
