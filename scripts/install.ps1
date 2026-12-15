[CmdletBinding()]
param(
    [string]$Version = $(if ($env:SUBCORE_VERSION) { $env:SUBCORE_VERSION } else { "latest" }),
    [string]$InstallDir = $(if ($env:SUBCORE_INSTALL_DIR) { $env:SUBCORE_INSTALL_DIR } else { Join-Path $env:LOCALAPPDATA "subcore\bin" }),
    [string]$Repo = $(if ($env:SUBCORE_REPO) { $env:SUBCORE_REPO } else { "nmajestic/subcore" }),
    [string]$FromZip = "",
    [string]$Checksum = "",
    [switch]$SkipHostInstall
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$AssetName = "subcore-win-x64.zip"
$ChecksumsName = "SHA256SUMS.txt"

if (-not [Environment]::Is64BitOperatingSystem) {
    throw "Unsupported architecture: Subcore requires 64-bit Windows (x64)."
}

$arch = $env:PROCESSOR_ARCHITECTURE
if ($arch -and $arch -notin @("AMD64", "x64", "X64")) {
    throw "Unsupported architecture '$arch'. Subcore currently supports Windows x64 (AMD64) only."
}

$downloadDir = ""
$stagingDir = ""

function Replace-BinaryWithOldBackup {
    param(
        [Parameter(Mandatory = $true)][string]$StagedPath,
        [Parameter(Mandatory = $true)][string]$TargetPath
    )

    $oldPath = "$TargetPath.old"
    if (Test-Path -LiteralPath $oldPath) {
        try {
            Remove-Item -LiteralPath $oldPath -Force -ErrorAction Stop
        }
        catch {
            $oldPath = "$TargetPath.old.$([Guid]::NewGuid().ToString('N'))"
        }
    }

    if (Test-Path -LiteralPath $TargetPath) {
        Move-Item -LiteralPath $TargetPath -Destination $oldPath -Force
    }

    Move-Item -LiteralPath $StagedPath -Destination $TargetPath -Force
}

try {
    $zipPath = ""
    $expectedChecksum = $Checksum

    if (-not [string]::IsNullOrWhiteSpace($FromZip)) {
        if (-not (Test-Path -LiteralPath $FromZip -PathType Leaf)) {
            throw "Archive not found at '$FromZip'."
        }
        if ([string]::IsNullOrWhiteSpace($expectedChecksum)) {
            throw "-Checksum <sha256> is required when using -FromZip."
        }
        $zipPath = (Resolve-Path -LiteralPath $FromZip).Path
    }
    else {
        $downloadDir = Join-Path ([IO.Path]::GetTempPath()) ("subcore-download-" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Path $downloadDir -Force | Out-Null

        if ($Version -eq "latest") {
            $baseUrl = "https://github.com/$Repo/releases/latest/download"
        }
        else {
            $baseUrl = "https://github.com/$Repo/releases/download/$Version"
        }

        $zipPath = Join-Path $downloadDir $AssetName
        $checksumsPath = Join-Path $downloadDir $ChecksumsName

        Write-Host "Downloading Subcore ($Version) from $baseUrl..."
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri "$baseUrl/$AssetName" -OutFile $zipPath -UseBasicParsing
        Invoke-WebRequest -Uri "$baseUrl/$ChecksumsName" -OutFile $checksumsPath -UseBasicParsing

        $checksumLines = Get-Content -LiteralPath $checksumsPath
        $expectedChecksum = ""
        foreach ($line in $checksumLines) {
            if ($line -match '^\s*([0-9a-fA-F]{64})\s+[\*\./]*subcore-win-x64\.zip\s*$') {
                $expectedChecksum = $Matches[1]
                break
            }
        }

        if ([string]::IsNullOrWhiteSpace($expectedChecksum)) {
            throw "Could not find $AssetName entry in $ChecksumsName."
        }
    }

    $actualChecksum = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $expectedLower = $expectedChecksum.Trim().ToLowerInvariant()
    if ($actualChecksum -ne $expectedLower) {
        throw "SHA-256 checksum mismatch for $AssetName.`n  Expected: $expectedLower`n  Actual:   $actualChecksum"
    }

    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    $InstallDir = (Resolve-Path -LiteralPath $InstallDir).Path

    $stagingDir = Join-Path $InstallDir (".staging-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null

    Expand-Archive -LiteralPath $zipPath -DestinationPath $stagingDir -Force

    $stagedSubcore = Join-Path $stagingDir "subcore.exe"
    $stagedMcp = Join-Path $stagingDir "subcore-mcp.exe"
    if (-not (Test-Path -LiteralPath $stagedSubcore -PathType Leaf) -or
        -not (Test-Path -LiteralPath $stagedMcp -PathType Leaf)) {
        throw "Archive is missing expected 'subcore.exe' or 'subcore-mcp.exe' binary."
    }

    Replace-BinaryWithOldBackup -StagedPath $stagedSubcore -TargetPath (Join-Path $InstallDir "subcore.exe")
    Replace-BinaryWithOldBackup -StagedPath $stagedMcp -TargetPath (Join-Path $InstallDir "subcore-mcp.exe")

    $stagedLink = Join-Path $stagingDir "link"
    if (Test-Path -LiteralPath $stagedLink -PathType Container) {
        $targetLink = Join-Path $InstallDir "link"
        if (Test-Path -LiteralPath $targetLink) {
            Move-Item -LiteralPath $targetLink -Destination (Join-Path $stagingDir "link.old") -Force
        }
        Move-Item -LiteralPath $stagedLink -Destination $targetLink -Force
    }

    Write-Host "Installed Subcore to $InstallDir"

    $normalizedInstall = $InstallDir.TrimEnd('\', '/')
    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    $existingEntries = @()
    if (-not [string]::IsNullOrWhiteSpace($userPath)) {
        $existingEntries = $userPath -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    }

    $alreadyInUserPath = $false
    foreach ($entry in $existingEntries) {
        if ($entry.TrimEnd('\', '/') -ieq $normalizedInstall) {
            $alreadyInUserPath = $true
            break
        }
    }

    if (-not $alreadyInUserPath) {
        $newUserPath = if ($existingEntries.Count -gt 0) {
            ($existingEntries + $normalizedInstall) -join ';'
        }
        else {
            $normalizedInstall
        }
        [Environment]::SetEnvironmentVariable("Path", $newUserPath, "User")
        Write-Host "Added $normalizedInstall to your User PATH (restart terminals to pick it up)."
    }

    $sessionEntries = @($env:Path -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $inSessionPath = $false
    foreach ($entry in $sessionEntries) {
        if ($entry.TrimEnd('\', '/') -ieq $normalizedInstall) {
            $inSessionPath = $true
            break
        }
    }
    if (-not $inSessionPath) {
        $env:Path = "$normalizedInstall;$env:Path"
    }

    if (-not $SkipHostInstall) {
        & (Join-Path $InstallDir "subcore.exe") install
        if ($LASTEXITCODE -ne 0) {
            throw "subcore.exe install failed with exit code $LASTEXITCODE"
        }
    }
}
finally {
    if ($downloadDir -and (Test-Path -LiteralPath $downloadDir)) {
        Remove-Item -LiteralPath $downloadDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($stagingDir -and (Test-Path -LiteralPath $stagingDir)) {
        Remove-Item -LiteralPath $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
