[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()]
    [string]$OutputDir = (Join-Path $PSScriptRoot 'build\client'),

    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [string]$Runtime = '',

    [ValidateNotNullOrEmpty()]
    [string]$EnvFile = (Join-Path $PSScriptRoot 'build\runtime\service.env'),

    [ValidateNotNullOrEmpty()]
    [string]$SecretsDir = (Join-Path $PSScriptRoot 'build\secrets')
)

$ErrorActionPreference = 'Stop'

function Read-EnvFile([string]$Path) {
    $map = @{}
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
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

try {
    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        throw 'OutputDir path cannot be empty.'
    }
    if ([string]::IsNullOrWhiteSpace($EnvFile)) {
        throw 'EnvFile path cannot be empty.'
    }
    if ([string]::IsNullOrWhiteSpace($SecretsDir)) {
        throw 'SecretsDir path cannot be empty.'
    }

    if ($null -eq (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw "The .NET CLI ('dotnet') was not found on PATH. Install the .NET 10 SDK and ensure it is on PATH."
    }

    $clientProj = Join-Path $PSScriptRoot 'src\WSAS.Client\WSAS.Client.csproj'
    if (-not (Test-Path -LiteralPath $clientProj -PathType Leaf)) {
        throw "WSAS.Client project file not found at '$clientProj'."
    }

    if (Test-Path -LiteralPath $OutputDir -PathType Leaf) {
        throw "OutputDir '$OutputDir' points to a file, not a directory."
    }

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
        throw "Native AOT publish of WSAS.Client failed with exit code $LASTEXITCODE. Ensure .NET 10 SDK and Visual Studio C++ Desktop Build Tools are installed (or run via 'dotnet run --project src/WSAS.Client/WSAS.Client.csproj')."
    }

    $exePath = Join-Path $resolvedOutputDir 'WSASClient.exe'
    if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
        $exePath = Join-Path $resolvedOutputDir 'WSASClient'
    }

    $envValues = Read-EnvFile -Path $EnvFile
    $port = '8080'
    if ($envValues.ContainsKey('WSAS_PORT') -and -not [string]::IsNullOrWhiteSpace($envValues['WSAS_PORT'])) {
        $parsedPort = 0
        if ([int]::TryParse($envValues['WSAS_PORT'], [ref]$parsedPort) -and $parsedPort -ge 1 -and $parsedPort -le 65535) {
            $port = $parsedPort.ToString()
        }
        else {
            Write-Warning "Invalid WSAS_PORT '$($envValues['WSAS_PORT'])' in '$EnvFile'; defaulting client.config.json url port to 8080."
        }
    }
    else {
        Write-Warning "WSAS_PORT was not found in '$EnvFile'; defaulting client.config.json url port to 8080. Run .\01_Find-FreePort.ps1 and re-run .\05_Build-ClientAot.ps1 if using another port."
    }

    $secretFile = Join-Path $SecretsDir 'Authentication__ApiKey'
    $apiKey = if (Test-Path -LiteralPath $secretFile -PathType Leaf) {
        ([System.IO.File]::ReadAllText($secretFile)).Trim()
    }
    else {
        ''
    }

    if ([string]::IsNullOrWhiteSpace($apiKey)) {
        Write-Warning "API key file was not found at '$secretFile'; wrote empty apiKey to client.config.json. Run .\02_New-ApiKey.ps1 and re-run .\05_Build-ClientAot.ps1 (or pass --token)."
    }

    $defaultResultsFile = './build/output/results.jsonl'

    $configObj = [ordered]@{
        url            = "http://localhost:$port"
        apiKey         = $apiKey
        apiKeyHeader   = 'X-Api-Key'
        measurements   = '100k'
        outputFile     = $defaultResultsFile
        chunkBytes     = 65536
        timeoutSeconds = 0
        metrics        = $false
        disableMeasurementsCountCheck = $false
    }

    $configPath = Join-Path $resolvedOutputDir 'client.config.json'
    $jsonText = ($configObj | ConvertTo-Json -Depth 2) + "`n"
    [System.IO.File]::WriteAllText($configPath, $jsonText, (New-Object System.Text.UTF8Encoding($false)))

    Write-Host "Native AOT client built : $exePath" -ForegroundColor Green
    Write-Host "Client JSON config      : $configPath"
    exit 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
