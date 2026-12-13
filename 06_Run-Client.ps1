[CmdletBinding(PositionalBinding = $false)]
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

    [switch]$Metrics,

    [switch]$DisableMeasurementsCountCheck,

    [ValidateRange(1, 10)]
    [int]$Instances = 1,

    [ValidateNotNullOrEmpty()]
    [string]$EnvFile = (Join-Path $PSScriptRoot 'build\runtime\service.env'),

    [ValidateNotNullOrEmpty()]
    [string]$SecretsDir = (Join-Path $PSScriptRoot 'build\secrets'),

    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$AdditionalArgs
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

function Remove-JsonCommentsAndTrailingCommas([string]$JsonText) {
    $sb = New-Object System.Text.StringBuilder($JsonText.Length)
    $inString = $false
    $escape = $false
    $len = $JsonText.Length

    for ($i = 0; $i -lt $len; $i++) {
        $ch = $JsonText[$i]
        if ($inString) {
            $null = $sb.Append($ch)
            if ($escape) {
                $escape = $false
            }
            elseif ($ch -eq '\') {
                $escape = $true
            }
            elseif ($ch -eq '"') {
                $inString = $false
            }
            continue
        }

        if ($ch -eq '"') {
            $inString = $true
            $null = $sb.Append($ch)
            continue
        }

        if ($ch -eq '/' -and ($i + 1) -lt $len) {
            $next = $JsonText[$i + 1]
            if ($next -eq '/') {
                $i += 2
                while ($i -lt $len -and $JsonText[$i] -ne "`n") {
                    $i++
                }
                if ($i -lt $len -and $JsonText[$i] -eq "`n") {
                    $null = $sb.Append("`n")
                }
                continue
            }
            if ($next -eq '*') {
                $i += 2
                while (($i + 1) -lt $len -and -not ($JsonText[$i] -eq '*' -and $JsonText[$i + 1] -eq '/')) {
                    $i++
                }
                $i++
                continue
            }
        }

        if ($ch -eq ',') {
            $j = $i + 1
            $skipComma = $false
            while ($j -lt $len) {
                $la = $JsonText[$j]
                if ([char]::IsWhiteSpace($la)) {
                    $j++
                    continue
                }
                if ($la -eq '/' -and ($j + 1) -lt $len) {
                    if ($JsonText[$j + 1] -eq '/') {
                        $j += 2
                        while ($j -lt $len -and $JsonText[$j] -ne "`n") { $j++ }
                        continue
                    }
                    if ($JsonText[$j + 1] -eq '*') {
                        $j += 2
                        while (($j + 1) -lt $len -and -not ($JsonText[$j] -eq '*' -and $JsonText[$j + 1] -eq '/')) { $j++ }
                        $j += 2
                        continue
                    }
                }
                if ($la -eq '}' -or $la -eq ']') {
                    $skipComma = $true
                }
                break
            }
            if ($skipComma) {
                continue
            }
        }

        $null = $sb.Append($ch)
    }

    return $sb.ToString()
}

function Read-ClientConfigOutputFile([string]$Path) {
    $raw = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
    $sanitized = Remove-JsonCommentsAndTrailingCommas -JsonText $raw
    try {
        $obj = $sanitized | ConvertFrom-Json
    }
    catch {
        throw "Failed to parse JSON config file '$Path': $($_.Exception.Message)"
    }

    if ($null -eq $obj) {
        return $null
    }

    $prop = $obj.PSObject.Properties['outputFile']
    if ($null -eq $prop -or $null -eq $prop.Value) {
        return $null
    }

    $val = [string]$prop.Value
    if ([string]::IsNullOrWhiteSpace($val)) {
        return $null
    }

    return $val
}

function Split-AdditionalArgs([string[]]$Tokens) {
    $filtered = New-Object 'System.Collections.Generic.List[string]'
    $configValue = $null
    $outputValue = $null
    $hasUrl = $false
    $hasApiKey = $false
    $hasMeasurements = $false
    $hasSeed = $false
    $hasChunkBytes = $false
    $hasTimeout = $false
    $hasMetrics = $false
    $hasDisableCheck = $false

    if ($null -eq $Tokens -or $Tokens.Count -eq 0) {
        return @{
            FilteredArgs    = $filtered
            ConfigValue     = $null
            OutputValue     = $null
            HasUrl          = $false
            HasApiKey       = $false
            HasMeasurements = $false
            HasSeed         = $false
            HasChunkBytes   = $false
            HasTimeout      = $false
            HasMetrics      = $false
            HasDisableCheck = $false
        }
    }

    for ($i = 0; $i -lt $Tokens.Count; $i++) {
        $tok = $Tokens[$i]
        $eqIdx = $tok.IndexOf('=')
        $optName = if ($eqIdx -gt 0) { $tok.Substring(0, $eqIdx) } else { $tok }
        $inlineVal = if ($eqIdx -gt 0) { $tok.Substring($eqIdx + 1) } else { $null }

        if ($optName -eq '-o' -or $optName -eq '--output') {
            if ($null -ne $outputValue) {
                throw "Duplicate option '$optName' in pass-through arguments."
            }
            if ($null -ne $inlineVal) {
                $outputValue = $inlineVal
            }
            elseif (($i + 1) -lt $Tokens.Count) {
                $i++
                $outputValue = $Tokens[$i]
            }
            else {
                throw "Missing value for option '$optName'."
            }
            continue
        }

        if ($optName -eq '-c' -or $optName -eq '--config') {
            if ($null -ne $configValue) {
                throw "Duplicate option '$optName' in pass-through arguments."
            }
            if ($null -ne $inlineVal) {
                $configValue = $inlineVal
            }
            elseif (($i + 1) -lt $Tokens.Count) {
                $i++
                $configValue = $Tokens[$i]
            }
            else {
                throw "Missing value for option '$optName'."
            }
        }
        elseif ($optName -eq '-u' -or $optName -eq '--url') {
            $hasUrl = $true
        }
        elseif ($optName -eq '-k' -or $optName -eq '--api-key' -or $optName -eq '--token') {
            $hasApiKey = $true
        }
        elseif ($optName -eq '-n' -or $optName -eq '--measurements' -or $optName -eq '--count') {
            $hasMeasurements = $true
        }
        elseif ($optName -eq '--seed') {
            $hasSeed = $true
        }
        elseif ($optName -eq '-b' -or $optName -eq '--chunk-bytes') {
            $hasChunkBytes = $true
        }
        elseif ($optName -eq '--timeout-seconds') {
            $hasTimeout = $true
        }
        elseif ($optName -eq '--metrics') {
            $hasMetrics = $true
        }
        elseif ($optName -eq '--disable-measurements-count-check') {
            $hasDisableCheck = $true
        }

        $filtered.Add($tok)
    }

    return @{
        FilteredArgs    = $filtered
        ConfigValue     = $configValue
        OutputValue     = $outputValue
        HasUrl          = $hasUrl
        HasApiKey       = $hasApiKey
        HasMeasurements = $hasMeasurements
        HasSeed         = $hasSeed
        HasChunkBytes   = $hasChunkBytes
        HasTimeout      = $hasTimeout
        HasMetrics      = $hasMetrics
        HasDisableCheck = $hasDisableCheck
    }
}

function Get-InstanceOutputPath([string]$BaseOutputFile, [string]$Timestamp, [int]$Index) {
    $dir = [System.IO.Path]::GetDirectoryName($BaseOutputFile)
    $stem = [System.IO.Path]::GetFileNameWithoutExtension($BaseOutputFile)
    $ext = [System.IO.Path]::GetExtension($BaseOutputFile)
    if ([string]::IsNullOrWhiteSpace($stem)) {
        throw "Output file path '$BaseOutputFile' must include a valid file name."
    }

    $generatedName = "${stem}_${Timestamp}_${Index}${ext}"
    if ([string]::IsNullOrEmpty($dir)) {
        return $generatedName
    }
    return (Join-Path $dir $generatedName)
}

function Format-ProcessArgument([string]$Value) {
    if ($null -eq $Value) {
        return '""'
    }
    if ($Value.Length -eq 0) {
        return '""'
    }
    if ($Value -notmatch '[\s"]') {
        return $Value
    }

    $sb = New-Object System.Text.StringBuilder
    $null = $sb.Append('"')
    $backslashes = 0
    foreach ($ch in $Value.ToCharArray()) {
        if ($ch -eq '\') {
            $backslashes++
        }
        elseif ($ch -eq '"') {
            $null = $sb.Append('\', $backslashes * 2 + 1)
            $null = $sb.Append('"')
            $backslashes = 0
        }
        else {
            if ($backslashes -gt 0) {
                $null = $sb.Append('\', $backslashes)
                $backslashes = 0
            }
            $null = $sb.Append($ch)
        }
    }
    if ($backslashes -gt 0) {
        $null = $sb.Append('\', $backslashes * 2)
    }
    $null = $sb.Append('"')
    return $sb.ToString()
}

try {
    if ([string]::IsNullOrWhiteSpace($EnvFile)) {
        throw 'EnvFile path cannot be empty.'
    }
    if ([string]::IsNullOrWhiteSpace($SecretsDir)) {
        throw 'SecretsDir path cannot be empty.'
    }

    $clientExe = Join-Path $PSScriptRoot 'build\client\WSASClient.exe'
    if (-not (Test-Path -LiteralPath $clientExe -PathType Leaf)) {
        $unixExe = Join-Path $PSScriptRoot 'build\client\WSASClient'
        if (Test-Path -LiteralPath $unixExe -PathType Leaf) {
            $clientExe = $unixExe
        }
        else {
            throw "WSASClient executable not found at '$clientExe'. Run .\05_Build-ClientAot.ps1 first."
        }
    }

    $extra = Split-AdditionalArgs -Tokens $AdditionalArgs

    $hasConfigParam = $PSBoundParameters.ContainsKey('ConfigFile')
    $hasOutputParam = $PSBoundParameters.ContainsKey('OutputFile')
    if ($hasConfigParam -and $null -ne $extra.ConfigValue) {
        throw 'Do not specify both -ConfigFile and -c/--config.'
    }
    if ($hasOutputParam -and $null -ne $extra.OutputValue) {
        throw 'Do not specify both -OutputFile and -o/--output.'
    }
    if ($NoOutputFile -and ($hasOutputParam -or $null -ne $extra.OutputValue)) {
        throw 'Do not specify -NoOutputFile together with -OutputFile / -o / --output.'
    }

    $effectiveConfigFile = if ($hasConfigParam) { $ConfigFile } else { $extra.ConfigValue }
    $explicitCliOutput = if ($hasOutputParam) { $OutputFile } else { $extra.OutputValue }

    $baseCliArgs = New-Object 'System.Collections.Generic.List[string]'
    $baseOutputFile = $null

    if ($null -ne $effectiveConfigFile) {
        if ([string]::IsNullOrWhiteSpace($effectiveConfigFile) -or -not (Test-Path -LiteralPath $effectiveConfigFile -PathType Leaf)) {
            throw "ConfigFile not found at '$effectiveConfigFile'."
        }

        if ($hasConfigParam) {
            $baseCliArgs.Add('--config')
            $baseCliArgs.Add($effectiveConfigFile)
        }

        if ($PSBoundParameters.ContainsKey('Port') -and -not $extra.HasUrl) {
            $baseCliArgs.Add('--url')
            $baseCliArgs.Add("http://localhost:$Port")
        }
        if ($PSBoundParameters.ContainsKey('ApiKey') -and -not $extra.HasApiKey) {
            $baseCliArgs.Add('--api-key')
            $baseCliArgs.Add($ApiKey)
        }
        if ($PSBoundParameters.ContainsKey('Measurements') -and -not $extra.HasMeasurements) {
            $baseCliArgs.Add('--measurements')
            $baseCliArgs.Add($Measurements)
        }

        if ($null -ne $explicitCliOutput) {
            $baseOutputFile = $explicitCliOutput
        }
        else {
            $configOutputFile = Read-ClientConfigOutputFile -Path $effectiveConfigFile
            if ($NoOutputFile) {
                if ($null -ne $configOutputFile) {
                    if ($Instances -gt 1) {
                        throw "Cannot run $Instances concurrent instances with -NoOutputFile when '$effectiveConfigFile' specifies outputFile '$configOutputFile' (WSASClient has no CLI flag to unset config outputFile). Omit -NoOutputFile to generate unique per-instance output files, or set `"outputFile`": null in the config file."
                    }
                    Write-Warning "Config file '$effectiveConfigFile' defines outputFile '$configOutputFile'; -NoOutputFile cannot suppress config file output when -ConfigFile is used."
                }
                $baseOutputFile = $null
            }
            else {
                $baseOutputFile = $configOutputFile
            }
        }
    }
    else {
        $envValues = Read-EnvFile -Path $EnvFile

        if (-not $extra.HasUrl) {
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

            $baseCliArgs.Add('--url')
            $baseCliArgs.Add("http://localhost:$effectivePort")
        }

        if (-not $extra.HasApiKey) {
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

            if ([string]::IsNullOrWhiteSpace($effectiveKey)) {
                throw 'API key is required. Run .\02_New-ApiKey.ps1 first or pass -ApiKey.'
            }

            $baseCliArgs.Add('--api-key')
            $baseCliArgs.Add($effectiveKey)
        }

        if (-not $extra.HasMeasurements) {
            $baseCliArgs.Add('--measurements')
            $baseCliArgs.Add($Measurements)
        }

        if (-not $NoOutputFile) {
            $baseOutputFile = if ($null -ne $explicitCliOutput) { $explicitCliOutput } else { $OutputFile }
        }
    }

    if ($PSBoundParameters.ContainsKey('Seed') -and -not $extra.HasSeed) {
        $baseCliArgs.Add('--seed')
        $baseCliArgs.Add($Seed.ToString())
    }
    if ($PSBoundParameters.ContainsKey('ChunkBytes') -and -not $extra.HasChunkBytes) {
        $baseCliArgs.Add('--chunk-bytes')
        $baseCliArgs.Add($ChunkBytes.ToString())
    }
    if ($PSBoundParameters.ContainsKey('TimeoutSeconds') -and -not $extra.HasTimeout) {
        $baseCliArgs.Add('--timeout-seconds')
        $baseCliArgs.Add($TimeoutSeconds.ToString())
    }
    if ($PSBoundParameters.ContainsKey('Metrics') -and -not $extra.HasMetrics) {
        $baseCliArgs.Add("--metrics=$($Metrics.ToString().ToLowerInvariant())")
    }
    if ($PSBoundParameters.ContainsKey('DisableMeasurementsCountCheck') -and -not $extra.HasDisableCheck) {
        $baseCliArgs.Add("--disable-measurements-count-check=$($DisableMeasurementsCountCheck.ToString().ToLowerInvariant())")
    }

    foreach ($extraTok in $extra.FilteredArgs) {
        $baseCliArgs.Add($extraTok)
    }

    if ($Instances -eq 1) {
        if ($null -ne $baseOutputFile -and ($null -eq $effectiveConfigFile -or $null -ne $explicitCliOutput)) {
            $baseCliArgs.Add('--output')
            $baseCliArgs.Add($baseOutputFile)
        }

        & $clientExe @baseCliArgs
        exit $LASTEXITCODE
    }

    $runTimestamp = (Get-Date).ToString('yyyyMMdd_HHmmss', [System.Globalization.CultureInfo]::InvariantCulture)
    $workingDir = (Get-Location).ProviderPath
    $entries = New-Object 'System.Collections.Generic.List[object]'
    try {
        for ($index = 0; $index -lt $Instances; $index++) {
            $instanceArgs = New-Object 'System.Collections.Generic.List[string]'
            foreach ($a in $baseCliArgs) {
                $instanceArgs.Add($a)
            }

            $instanceOutputPath = $null
            if ($null -ne $baseOutputFile) {
                $instanceOutputPath = Get-InstanceOutputPath -BaseOutputFile $baseOutputFile -Timestamp $runTimestamp -Index $index
                $instanceArgs.Add('--output')
                $instanceArgs.Add($instanceOutputPath)
            }

            $argString = ($instanceArgs | ForEach-Object { Format-ProcessArgument $_ }) -join ' '
            $psi = New-Object System.Diagnostics.ProcessStartInfo
            $psi.FileName = $clientExe
            $psi.Arguments = $argString
            $psi.WorkingDirectory = $workingDir
            $psi.UseShellExecute = $false
            $psi.CreateNoWindow = $true
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
            $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8

            $proc = [System.Diagnostics.Process]::Start($psi)
            $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
            $stderrTask = $proc.StandardError.ReadToEndAsync()

            $entries.Add([PSCustomObject]@{
                Index          = $index
                Process        = $proc
                StdoutTask     = $stdoutTask
                StderrTask     = $stderrTask
                OutputFilePath = $instanceOutputPath
            })
        }

        while ($true) {
            $allExited = $true
            foreach ($entry in $entries) {
                if (-not $entry.Process.HasExited -or -not $entry.StdoutTask.IsCompleted -or -not $entry.StderrTask.IsCompleted) {
                    $allExited = $false
                    break
                }
            }
            if ($allExited) {
                break
            }
            Start-Sleep -Milliseconds 100
        }

        foreach ($entry in $entries) {
            $entry.Process.WaitForExit()
        }

        $firstFailureExitCode = 0
        foreach ($entry in $entries) {
            $code = $entry.Process.ExitCode
            if ($code -ne 0 -and $firstFailureExitCode -eq 0) {
                $firstFailureExitCode = $code
            }

            $outSuffix = if ($null -ne $entry.OutputFilePath) { ", output: $($entry.OutputFilePath)" } else { '' }
            Write-Host "=== Instance $($entry.Index) (exit code: $code$outSuffix) ===" -ForegroundColor Cyan

            $stdoutText = $entry.StdoutTask.GetAwaiter().GetResult()
            if (-not [string]::IsNullOrEmpty($stdoutText)) {
                $stdoutLines = $stdoutText.TrimEnd("`r", "`n") -split "`r?`n"
                foreach ($line in $stdoutLines) {
                    Write-Output $line
                }
            }

            $stderrText = $entry.StderrTask.GetAwaiter().GetResult()
            if (-not [string]::IsNullOrEmpty($stderrText)) {
                Write-Host '[stderr]' -ForegroundColor Yellow
                $stderrLines = $stderrText.TrimEnd("`r", "`n") -split "`r?`n"
                foreach ($errLine in $stderrLines) {
                    Write-Host $errLine
                }
            }
        }

        exit $firstFailureExitCode
    }
    finally {
        foreach ($entry in $entries) {
            if ($null -ne $entry.Process) {
                try {
                    if (-not $entry.Process.HasExited) {
                        $entry.Process.Kill()
                    }
                }
                catch {}
                try {
                    $entry.Process.Dispose()
                }
                catch {}
            }
        }
    }
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
