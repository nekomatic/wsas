[CmdletBinding()]
param(
    [switch]$Force,

    [ValidateNotNullOrEmpty()]
    [string]$BuildDir = (Join-Path $PSScriptRoot 'build')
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

function Invoke-DockerStreaming([string[]]$DockerArgs) {
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & docker @DockerArgs | Out-Host
        return $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $prevEap
    }
}

function Format-ByteSize([long]$Bytes) {
    if ($Bytes -ge 1MB) {
        return ('{0:N2} MB' -f ($Bytes / 1MB))
    }
    if ($Bytes -ge 1KB) {
        return ('{0:N1} KB' -f ($Bytes / 1KB))
    }
    return "$Bytes B"
}

function Get-RelativeDisplayPath([string]$RootPath, [string]$FullPath) {
    $normalizedRoot = $RootPath.TrimEnd('\', '/')
    if ($FullPath.StartsWith($normalizedRoot + '\', [System.StringComparison]::OrdinalIgnoreCase) -or
        $FullPath.StartsWith($normalizedRoot + '/', [System.StringComparison]::OrdinalIgnoreCase)) {
        return $FullPath.Substring($normalizedRoot.Length + 1)
    }
    return $FullPath
}

try {
    if ([string]::IsNullOrWhiteSpace($BuildDir)) {
        throw 'BuildDir path cannot be empty.'
    }

    if (Test-Path -LiteralPath $BuildDir -PathType Leaf) {
        throw "BuildDir '$BuildDir' points to a file, not a directory."
    }

    $composeFile = Join-Path $PSScriptRoot 'docker\docker-compose.yml'
    $hasComposeFile = Test-Path -LiteralPath $composeFile -PathType Leaf

    $dockerAvailable = $false
    $composeAvailable = $false
    if ($null -ne (Get-Command docker -ErrorAction SilentlyContinue)) {
        $infoResult = Invoke-DockerQuiet -DockerArgs @('info', '--format', '{{.OSType}}')
        if ($infoResult.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($infoResult.Output)) {
            $dockerAvailable = $true
            $composeCheck = Invoke-DockerQuiet -DockerArgs @('compose', 'version')
            if ($composeCheck.ExitCode -eq 0) {
                $composeAvailable = $true
            }
        }
    }

    if (-not $dockerAvailable) {
        Write-Warning 'Docker CLI or daemon is not reachable; skipping Docker container, network, and image inspection and removal.'
    }

    $containers = New-Object 'System.Collections.Generic.List[object]'
    $composeIds = @()
    $networks = New-Object 'System.Collections.Generic.List[object]'
    $images = New-Object 'System.Collections.Generic.List[object]'

    if ($dockerAvailable) {
        $psResult = Invoke-DockerQuiet -DockerArgs @('ps', '-a', '--filter', 'name=^/wsas-service$', '--format', '{{.ID}}|{{.Names}}|{{.Status}}|{{.Image}}')
        if ($psResult.ExitCode -ne 0) {
            throw "Failed to query Docker containers (exit code $($psResult.ExitCode))."
        }
        if (-not [string]::IsNullOrWhiteSpace($psResult.Output)) {
            foreach ($line in ($psResult.Output -split "`r?`n")) {
                if ([string]::IsNullOrWhiteSpace($line)) { continue }
                $parts = $line -split '\|', 4
                $containers.Add([PSCustomObject]@{
                    Id     = $parts[0]
                    Name   = if ($parts.Count -gt 1) { $parts[1] } else { 'wsas-service' }
                    Status = if ($parts.Count -gt 2) { $parts[2] } else { 'unknown' }
                    Image  = if ($parts.Count -gt 3) { $parts[3] } else { '' }
                })
            }
        }

        if ($hasComposeFile -and $composeAvailable) {
            $composePsResult = Invoke-DockerQuiet -DockerArgs @('compose', '-f', $composeFile, 'ps', '-a', '-q')
            if ($composePsResult.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($composePsResult.Output)) {
                $composeIds = @($composePsResult.Output -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            }
        }

        $netResult = Invoke-DockerQuiet -DockerArgs @('network', 'ls', '--filter', 'name=^wsas_default$', '--format', '{{.ID}}|{{.Name}}|{{.Driver}}')
        if ($netResult.ExitCode -ne 0) {
            throw "Failed to query Docker networks (exit code $($netResult.ExitCode))."
        }
        if (-not [string]::IsNullOrWhiteSpace($netResult.Output)) {
            foreach ($line in ($netResult.Output -split "`r?`n")) {
                if ([string]::IsNullOrWhiteSpace($line)) { continue }
                $parts = $line -split '\|', 3
                $networks.Add([PSCustomObject]@{
                    Id     = $parts[0]
                    Name   = if ($parts.Count -gt 1) { $parts[1] } else { 'wsas_default' }
                    Driver = if ($parts.Count -gt 2) { $parts[2] } else { '' }
                })
            }
        }

        $imgResult = Invoke-DockerQuiet -DockerArgs @('images', '--filter', 'reference=wsas-service:local', '--format', '{{.ID}}|{{.Repository}}:{{.Tag}}|{{.Size}}')
        if ($imgResult.ExitCode -ne 0) {
            throw "Failed to query Docker images (exit code $($imgResult.ExitCode))."
        }
        if (-not [string]::IsNullOrWhiteSpace($imgResult.Output)) {
            foreach ($line in ($imgResult.Output -split "`r?`n")) {
                if ([string]::IsNullOrWhiteSpace($line)) { continue }
                $parts = $line -split '\|', 3
                $images.Add([PSCustomObject]@{
                    Id   = $parts[0]
                    Repo = if ($parts.Count -gt 1) { $parts[1] } else { 'wsas-service:local' }
                    Size = if ($parts.Count -gt 2) { $parts[2] } else { '' }
                })
            }
        }
    }

    $preservedGitkeeps = New-Object 'System.Collections.Generic.List[string]'
    $protectedDirs = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $filesToRemove = New-Object 'System.Collections.Generic.List[object]'
    $dirsToRemove = New-Object 'System.Collections.Generic.List[object]'

    if (Test-Path -LiteralPath $BuildDir -PathType Container) {
        $resolvedBuildDir = (Resolve-Path -LiteralPath $BuildDir).Path
        $null = $protectedDirs.Add($resolvedBuildDir)

        $allItems = @(Get-ChildItem -LiteralPath $resolvedBuildDir -Force -Recurse)
        foreach ($item in $allItems) {
            if (-not $item.PSIsContainer -and $item.Name -eq '.gitkeep') {
                $preservedGitkeeps.Add($item.FullName)
                $parentDir = $item.DirectoryName
                while (-not [string]::IsNullOrEmpty($parentDir) -and $parentDir.Length -ge $resolvedBuildDir.Length) {
                    $null = $protectedDirs.Add($parentDir)
                    if ($parentDir -eq $resolvedBuildDir) { break }
                    $parentDir = Split-Path -Parent $parentDir
                }
            }
        }

        foreach ($item in $allItems) {
            if ($item.PSIsContainer) {
                if (-not $protectedDirs.Contains($item.FullName)) {
                    $dirsToRemove.Add($item)
                }
            }
            elseif ($item.Name -ne '.gitkeep') {
                $filesToRemove.Add($item)
            }
        }
    }

    $sortedFiles = @($filesToRemove | Sort-Object -Property FullName)
    $sortedDirs = @($dirsToRemove | Sort-Object -Property @{ Expression = { $_.FullName.Length }; Descending = $true }, @{ Expression = { $_.FullName }; Descending = $true })

    $hasAnything = ($containers.Count -gt 0) -or
                   ($composeIds.Count -gt 0) -or
                   ($networks.Count -gt 0) -or
                   ($images.Count -gt 0) -or
                   ($sortedFiles.Count -gt 0) -or
                   ($sortedDirs.Count -gt 0)

    if (-not $hasAnything) {
        Write-Host 'Nothing to tear down: no service container, network, image, or build artifacts (excluding .gitkeep) were found.' -ForegroundColor Yellow
        exit 0
    }

    Write-Host 'The following items will be removed:' -ForegroundColor Cyan

    if ($containers.Count -gt 0) {
        Write-Host '  Docker container(s):' -ForegroundColor White
        foreach ($c in $containers) {
            Write-Host "    - $($c.Name) ($($c.Id), status: $($c.Status))"
        }
    }

    if ($networks.Count -gt 0) {
        Write-Host '  Docker network(s):' -ForegroundColor White
        foreach ($n in $networks) {
            Write-Host "    - $($n.Name) ($($n.Id), driver: $($n.Driver))"
        }
    }

    if ($images.Count -gt 0) {
        Write-Host '  Docker image(s):' -ForegroundColor White
        foreach ($img in $images) {
            Write-Host "    - $($img.Repo) ($($img.Id), size: $($img.Size))"
        }
    }

    if ($sortedFiles.Count -gt 0 -or $sortedDirs.Count -gt 0) {
        Write-Host '  Build artifacts:' -ForegroundColor White
        foreach ($f in $sortedFiles) {
            $rel = Get-RelativeDisplayPath -RootPath $PSScriptRoot -FullPath $f.FullName
            $sz = Format-ByteSize -Bytes $f.Length
            Write-Host "    - $rel ($sz)"
        }
        foreach ($d in $sortedDirs) {
            $rel = Get-RelativeDisplayPath -RootPath $PSScriptRoot -FullPath $d.FullName
            Write-Host "    - $rel\ (directory)"
        }
    }

    foreach ($gk in $preservedGitkeeps) {
        $relGk = Get-RelativeDisplayPath -RootPath $PSScriptRoot -FullPath $gk
        Write-Host "  Preserved: $relGk" -ForegroundColor Green
    }

    if (-not $Force) {
        $reply = Read-Host 'Proceed with removing all listed items? [y/N]'
        $trimmedReply = if ($null -eq $reply) { '' } else { $reply.Trim() }
        if ($trimmedReply -notin @('y', 'Y', 'yes', 'YES', 'Yes')) {
            Write-Host 'Teardown cancelled. No changes were made.' -ForegroundColor Yellow
            exit 0
        }
    }

    if ($dockerAvailable) {
        if (($composeIds.Count -gt 0 -or $networks.Count -gt 0) -and $hasComposeFile -and $composeAvailable) {
            $downExit = Invoke-DockerStreaming -DockerArgs @('compose', '-f', $composeFile, 'down', '--rmi', 'local', '--remove-orphans')
            if ($downExit -ne 0) {
                throw "Docker Compose teardown failed (exit code $downExit)."
            }
        }

        $remainingContainer = Invoke-DockerQuiet -DockerArgs @('ps', '-aq', '--filter', 'name=^/wsas-service$')
        if ($remainingContainer.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($remainingContainer.Output)) {
            $rmExit = Invoke-DockerStreaming -DockerArgs @('rm', '-f', 'wsas-service')
            if ($rmExit -ne 0) {
                throw "Failed to remove container 'wsas-service' (exit code $rmExit)."
            }
        }

        $remainingNet = Invoke-DockerQuiet -DockerArgs @('network', 'ls', '-q', '--filter', 'name=^wsas_default$')
        if ($remainingNet.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($remainingNet.Output)) {
            $netRmExit = Invoke-DockerStreaming -DockerArgs @('network', 'rm', 'wsas_default')
            if ($netRmExit -ne 0) {
                throw "Failed to remove network 'wsas_default' (exit code $netRmExit)."
            }
        }

        $remainingImg = Invoke-DockerQuiet -DockerArgs @('images', '-q', 'wsas-service:local')
        if ($remainingImg.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($remainingImg.Output)) {
            $rmiExit = Invoke-DockerStreaming -DockerArgs @('rmi', 'wsas-service:local')
            if ($rmiExit -ne 0) {
                throw "Failed to remove image 'wsas-service:local' (exit code $rmiExit)."
            }
        }
    }

    foreach ($f in $sortedFiles) {
        if (Test-Path -LiteralPath $f.FullName -PathType Leaf) {
            try {
                if (($f.Attributes -band [System.IO.FileAttributes]::ReadOnly) -ne 0) {
                    [System.IO.File]::SetAttributes($f.FullName, ($f.Attributes -band (-bnot [System.IO.FileAttributes]::ReadOnly)))
                }
                Remove-Item -LiteralPath $f.FullName -Force
            }
            catch {
                throw "Failed to remove file '$($f.FullName)': $($_.Exception.Message). Close any running WSASClient.exe or open files in 'build\' and re-run .\09_Teardown-Environment.ps1."
            }
        }
    }

    foreach ($d in $sortedDirs) {
        if (Test-Path -LiteralPath $d.FullName -PathType Container) {
            try {
                if (($d.Attributes -band [System.IO.FileAttributes]::ReadOnly) -ne 0) {
                    $d.Attributes = ($d.Attributes -band (-bnot [System.IO.FileAttributes]::ReadOnly))
                }
                Remove-Item -LiteralPath $d.FullName -Recurse -Force
            }
            catch {
                throw "Failed to remove directory '$($d.FullName)': $($_.Exception.Message). Close any running WSASClient.exe or open files in 'build\' and re-run .\09_Teardown-Environment.ps1."
            }
        }
    }

    foreach ($gk in $preservedGitkeeps) {
        if (-not (Test-Path -LiteralPath $gk -PathType Leaf)) {
            throw "Preserved file '$gk' is missing after teardown."
        }
    }

    Write-Host 'Teardown completed.' -ForegroundColor Green
    exit 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
