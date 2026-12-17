#!/usr/bin/env pwsh
# Checks that a published single-file subcore.exe can finish `subcore update` after replacing its own file.
# Usage: check-self-update.ps1 <path to published subcore.exe>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$Published
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Published -PathType Leaf)) {
    throw "Published binary not found: $Published"
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) ("subcore-self-update-" + [System.Guid]::NewGuid().ToString("N"))
$savedEnv = @{}
$envVars = @('HOME', 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA', 'XDG_CONFIG_HOME', 'XDG_DATA_HOME')

try {
    $homeDir = Join-Path $work "home"
    $installDir = Join-Path $work "install"
    $releaseDir = Join-Path $work "release"
    $stubDir = Join-Path $work "stub"
    New-Item -ItemType Directory -Path $homeDir, $installDir, $releaseDir, $stubDir -Force | Out-Null

    $installedExe = Join-Path $installDir "subcore.exe"
    Copy-Item -LiteralPath $Published -Destination $installedExe

    # Build a tiny replacement executable that differs from the running single-file binary and
    # returns the JSON expected by `subcore update`'s post-replace host refresh step.
    $cscCandidates = @(
        (Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"),
        (Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe")
    )
    $csc = $cscCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $csc) {
        throw "Could not find .NET Framework csc.exe to build replacement stub executable."
    }

    $stubSource = Join-Path $stubDir "Stub.cs"
    @'
using System;
class Program
{
    static void Main()
    {
        Console.WriteLine("{\"ok\":true,\"hosts\":[{\"id\":\"test\",\"status\":\"installed\"}]}");
    }
}
'@ | Set-Content -LiteralPath $stubSource -Encoding UTF8

    $replacementExe = Join-Path $releaseDir "subcore.exe"
    & $csc /nologo /target:exe "/out:$replacementExe" $stubSource
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $replacementExe -PathType Leaf)) {
        throw "Failed to compile replacement subcore.exe stub (exit code $LASTEXITCODE)."
    }

    Set-Content -LiteralPath (Join-Path $releaseDir "subcore-mcp.exe") -Value "new" -Encoding ASCII

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipPath = Join-Path $work "release.zip"
    [System.IO.Compression.ZipFile]::CreateFromDirectory($releaseDir, $zipPath)

    foreach ($name in $envVars) {
        $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $homeDir, 'Process')
    }

    $outputLines = & $installedExe update --from-tarball $zipPath --install-dir $installDir
    $exitCode = $LASTEXITCODE
    $output = ($outputLines | Out-String).TrimEnd()
    Write-Output $output

    if ($exitCode -ne 0) {
        throw "subcore.exe update failed with exit code $exitCode."
    }
    if ($output -notmatch 'Updated Subcore') {
        throw "Expected output to contain 'Updated Subcore'."
    }
    if ($output -notmatch 'refreshed') {
        throw "Expected output to contain 'refreshed'."
    }
}
finally {
    foreach ($name in $savedEnv.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnv[$name], 'Process')
    }
    if (Test-Path -LiteralPath $work) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}
