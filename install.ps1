#Requires -Version 5.1
<#
.SYNOPSIS
    Downloads the latest Claude Code Auto-Installer release and runs it.

.DESCRIPTION
    One-liner (copy and paste into PowerShell):

        irm https://raw.githubusercontent.com/utarn/claude-code-installer/main/install.ps1 | iex

    To pass options to ClaudeCodeInstaller.exe from a one-liner:

        & ([scriptblock]::Create((irm https://raw.githubusercontent.com/utarn/claude-code-installer/main/install.ps1))) --dry-run --unattended

    Or download this script first and run it with arguments:

        .\install.ps1 --dry-run --unattended
#>

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
}
catch {
    # TLS 1.2 is the default on PowerShell 7; this only matters for Windows PowerShell 5.1.
}

$repo = 'utarn/claude-code-installer'
$releaseBaseUrl = "https://github.com/$repo/releases/latest/download"
$exeName = 'ClaudeCodeInstaller.exe'
$configName = 'ClaudeCodeInstaller.exe.config'
$sumsName = 'SHA256SUMS.txt'
$isScriptFile = -not [string]::IsNullOrEmpty($MyInvocation.MyCommand.Path)

$installerArgs = @()
foreach ($item in $args) {
    if ($null -ne $item) {
        $installerArgs += [string]$item
    }
}

function Get-RemoteFile {
    param(
        [Parameter(Mandatory = $true)][string]$Uri,
        [Parameter(Mandatory = $true)][string]$OutFile
    )

    Invoke-WebRequest `
        -Uri $Uri `
        -OutFile $OutFile `
        -UseBasicParsing `
        -Headers @{ 'User-Agent' = 'utarn-claude-code-installer' } `
        -TimeoutSec 300
}

function Get-ExpectedSha256 {
    param(
        [Parameter(Mandatory = $true)][string]$SumsPath,
        [Parameter(Mandatory = $true)][string]$FileName
    )

    foreach ($line in (Get-Content -LiteralPath $SumsPath)) {
        if ($line -match '^([0-9a-fA-F]{64})\s+\*?(.+?)\s*$') {
            $name = $Matches[2]
            if ([string]::Equals($name, $FileName, [StringComparison]::OrdinalIgnoreCase)) {
                return $Matches[1].ToLowerInvariant()
            }
        }
    }

    throw "Could not find a SHA-256 entry for '$FileName' in $sumsName."
}

function Assert-FileSha256 {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [Parameter(Mandatory = $true)][string]$SumsPath
    )

    $fileName = [IO.Path]::GetFileName($FilePath)
    $expected = Get-ExpectedSha256 -SumsPath $SumsPath -FileName $fileName
    $actual = (Get-FileHash -LiteralPath $FilePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $expected) {
        throw "SHA-256 verification failed for '$fileName' (expected $expected, got $actual)."
    }
}

$workDir = Join-Path ([IO.Path]::GetTempPath()) ('ClaudeCodeInstaller-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$exitCode = 0

try {
    Write-Host 'Downloading the latest Claude Code Auto-Installer...' -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null

    $sumsPath = Join-Path $workDir $sumsName
    $exePath = Join-Path $workDir $exeName
    $configPath = Join-Path $workDir $configName

    Get-RemoteFile -Uri "$releaseBaseUrl/$sumsName" -OutFile $sumsPath
    Get-RemoteFile -Uri "$releaseBaseUrl/$exeName" -OutFile $exePath
    Get-RemoteFile -Uri "$releaseBaseUrl/$configName" -OutFile $configPath

    Assert-FileSha256 -FilePath $exePath -SumsPath $sumsPath
    Assert-FileSha256 -FilePath $configPath -SumsPath $sumsPath

    Write-Host 'SHA-256 verification passed. Starting the installer...' -ForegroundColor Green
    Write-Host ''

    & $exePath @installerArgs
    if ($null -ne $LASTEXITCODE) {
        $exitCode = [int]$LASTEXITCODE
    }

    Write-Host ''
    if ($exitCode -eq 0) {
        Write-Host 'Claude Code Auto-Installer finished.' -ForegroundColor Green
    }
    else {
        Write-Host "Claude Code Auto-Installer exited with code $exitCode." -ForegroundColor Yellow
    }
}
catch {
    Write-Host "Installation failed: $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
}
finally {
    try {
        if (Test-Path -LiteralPath $workDir) {
            Remove-Item -LiteralPath $workDir -Recurse -Force
        }
    }
    catch {
        # Best-effort cleanup of the temporary download directory.
    }
}

if ($isScriptFile) {
    exit $exitCode
}

if ($exitCode -ne 0) {
    Write-Host 'Run the command again after resolving the issue above.' -ForegroundColor Yellow
}
