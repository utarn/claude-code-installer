#Requires -Version 5.1
<#
.SYNOPSIS
    Static (LLM-free) Windows developer toolchain installer for HolyClauder-mode setups.

.DESCRIPTION
    Installs the tool sets described by the four Windows native provisioning blocks
    (foundation/language toolchains, developer tools/LSP runtimes, Claude Code/settings/rules,
    PostgreSQL/pgAdmin) without invoking an AI agent.

    Rule for every component: if any version is already present, skip it (no upgrade);
    if it is missing, install the latest stable version from the official source.

    Use -DryRun to preview decisions without changing disk, registry, services, or settings.
    Use -SkipSettings to avoid touching Claude settings/config files.

.PARAMETER Root
    Shared layout root (default C:\holyclauder).

.PARAMETER DryRun
    Preview every install decision without changing anything.

.PARAMETER SkipSettings
    Skip ~/.claude settings, plugin catalog, managed CLAUDE.md, hc-checkpoint and profiles.

.PARAMETER ResetKey
    Allow replacing an existing settings.json token when settings are written.
#>
[CmdletBinding()]
param(
    [string]$Root = 'C:\holyclauder',
    [string]$RepoUrl = 'https://github.com/utarn/holyclauder.git',
    [switch]$DryRun,
    [switch]$SkipSettings,
    [switch]$ResetKey,
    [string]$AnthropicBaseUrl = 'https://openrouter.ai/api',
    [string]$PrimaryModel = 'sonnet',
    [string]$OpusModel = 'deepseek/deepseek-v4.1-flash-1214',
    [string]$SonnetModel = 'deepseek/deepseek-v4.1-flash-1214',
    [string]$HaikuModel = 'deepseek/deepseek-v4.1-flash-1214',
    [string]$SubagentModel = 'deepseek/deepseek-v4.1-flash-1214',
    [string]$PostgresVersion = '19.0',
    [string]$PgAdminVersion = '9.20'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
} catch {
    # Best-effort TLS default for Windows PowerShell 5.1.
}

$script:Warnings = New-Object System.Collections.Generic.List[string]
$script:Results = New-Object System.Collections.Generic.List[object]
$script:IsAdmin = $false

function Write-Section([string]$Title) {
    Write-Host ''
    Write-Host ('=' * 78)
    Write-Host ("  " + $Title)
    Write-Host ('=' * 78)
}

function Write-Info([string]$Message) { Write-Host ("[info] " + $Message) }
function Write-Skip([string]$Message) { Write-Host ("[skip] " + $Message) }
function Write-Dry([string]$Message) { Write-Host ("[dry-run] " + $Message) }
function Write-Done([string]$Message) { Write-Host ("[ok] " + $Message) }
function Write-Warn([string]$Message) {
    Write-Host ("[warn] " + $Message) -ForegroundColor Yellow
    $script:Warnings.Add($Message)
}

function Add-Result([string]$Name, [string]$Status, [string]$Detail) {
    $script:Results.Add([pscustomobject]@{ Name = $Name; Status = $Status; Detail = $Detail })
}

function Resolve-CommandOrPath {
    param(
        [string]$Command = '',
        [string[]]$Paths = @()
    )
    if (-not [string]::IsNullOrWhiteSpace($Command)) {
        $cmd = Get-Command $Command -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($null -ne $cmd) { return $cmd.Source }
    }
    foreach ($candidate in $Paths) {
        $expanded = [Environment]::ExpandEnvironmentVariables($candidate)
        if (Test-Path -LiteralPath $expanded) { return $expanded }
    }
    return $null
}

function Test-CommandOrPath {
    param([string]$Command = '', [string[]]$Paths = @(), [string]$Path = '')
    if (-not [string]::IsNullOrWhiteSpace($Path)) {
        $expandedPath = [Environment]::ExpandEnvironmentVariables($Path)
        if (Test-Path -LiteralPath $expandedPath) { return $expandedPath }
    }
    return Resolve-CommandOrPath -Command $Command -Paths $Paths
}

function Update-HCPathFromRegistry {
    try {
        $machine = [Environment]::GetEnvironmentVariable('Path', 'Machine')
        $user = [Environment]::GetEnvironmentVariable('Path', 'User')
        $merged = @($machine, $user) | Where-Object { $_ }
        $env:Path = ($merged -join ';')
    } catch {
        # Non-Windows test hosts or restricted environments.
    }
}

function Add-HCPathEntry {
    param(
        [Parameter(Mandatory = $true)][string]$PathValue,
        [ValidateSet('Machine', 'User')][string]$Scope = 'Machine'
    )
    $expanded = [Environment]::ExpandEnvironmentVariables($PathValue)
    if (-not (Test-Path -LiteralPath $expanded)) {
        Write-Info ("PATH entry skipped (does not exist): " + $expanded)
        return
    }
    if ($DryRun) {
        Write-Dry ("Would add to " + $Scope + " PATH: " + $expanded)
        return
    }
    $current = [Environment]::GetEnvironmentVariable('Path', $Scope)
    $parts = @($current -split ';' | Where-Object { $_ })
    $already = $false
    foreach ($p in $parts) {
        $pp = [Environment]::ExpandEnvironmentVariables($p).TrimEnd('\')
        if ($pp.Equals($expanded.TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) { $already = $true; break }
    }
    if (-not $already) {
        [Environment]::SetEnvironmentVariable('Path', (($parts + $expanded) -join ';'), $Scope)
    }
    Update-HCPathFromRegistry
}

function Ensure-Directory([string]$PathValue) {
    if ($DryRun) { return }
    if (-not (Test-Path -LiteralPath $PathValue)) {
        New-Item -ItemType Directory -Force -Path $PathValue | Out-Null
    }
}

function Invoke-DownloadFile {
    param([string]$Uri, [string]$OutFile)
    Write-Info ("Downloading " + $Uri)
    $dir = Split-Path -Parent $OutFile
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    Invoke-WebRequest -UseBasicParsing -Uri $Uri -OutFile $OutFile
}

function Get-HttpString {
    param([string]$Uri)
    $resp = Invoke-WebRequest -UseBasicParsing -Uri $Uri
    return $resp.Content
}

function Ensure-WingetPackage {
    param(
        [string]$Name,
        [string]$Id,
        [string]$Command = '',
        [string[]]$Paths = @(),
        [string]$CheckPath = '',
        [string[]]$OverrideArgs = @(),
        [string]$Scope = ''
    )
    $existing = Test-CommandOrPath -Command $Command -Paths $Paths -Path $CheckPath
    if ($null -ne $existing) {
        Write-Skip ("$Name already present ($existing)")
        Add-Result $Name 'skip' $existing
        return
    }
    if ($DryRun) {
        $scopeNote = if ($Scope) { " --scope $Scope" } else { '' }
        Write-Dry ("Would install latest $Name via winget --id $Id$scopeNote")
        Add-Result $Name 'dry-run' "winget:$Id"
        return
    }
    $winget = Resolve-CommandOrPath -Command 'winget.exe' -Paths @('%LOCALAPPDATA%\Microsoft\WindowsApps\winget.exe')
    if ($null -eq $winget) {
        $winget = Resolve-CommandOrPath -Command 'winget'
    }
    if ($null -eq $winget) {
        Write-Warn ("winget not found; cannot install $Name ($Id)")
        Add-Result $Name 'failed' 'winget missing'
        return
    }
    $args = @('install', '--id', $Id, '--exact', '--silent', '--accept-package-agreements', '--accept-source-agreements', '--disable-interactivity')
    if ($Scope) { $args += @('--scope', $Scope) }
    if ($OverrideArgs.Count -gt 0) { $args += @('--override', ($OverrideArgs -join ' ')) }
    Write-Info ("Installing $Name via winget ($Id)...")
    & $winget @args
    $code = $LASTEXITCODE
    if ($code -eq 0 -or $code -eq -1978335135 -or $code -eq -1978335189) {
        Write-Done ("Installed $Name")
        Add-Result $Name 'installed' "winget:$Id"
    } else {
        Write-Warn ("winget failed for $Name ($Id), exit $code")
        Add-Result $Name 'failed' "winget exit $code"
    }
    Update-HCPathFromRegistry
}

function Get-NpmPath {
    return Resolve-CommandOrPath -Command 'npm.cmd' -Paths @('C:\Program Files\nodejs\npm.cmd', '%LOCALAPPDATA%\Programs\nodejs\npm.cmd')
}

function Ensure-NpmPackages {
    param(
        [string]$GroupName,
        [object[]]$Packages,
        [switch]$LegacyPeerDeps
    )
    $npm = Get-NpmPath
    $missing = New-Object System.Collections.Generic.List[string]
    foreach ($pkg in $Packages) {
        $cmd = [string]$pkg.Command
        $dir = [string]$pkg.Dir
        $found = $null
        if ($cmd) { $found = Resolve-CommandOrPath -Command $cmd }
        if (-not $found -and $dir) {
            if ($null -ne $npm) {
                try {
                    $npmRoot = (& $npm root -g 2>$null | Select-Object -First 1)
                    if ($npmRoot) {
                        $candidate = Join-Path (Join-Path $npmRoot 'node_modules') $dir
                        if (Test-Path -LiteralPath $candidate) { $found = $candidate }
                    }
                } catch { }
            }
        }
        if ($null -eq $found) { $missing.Add([string]$pkg.Package) }
    }
    if ($missing.Count -eq 0) {
        Write-Skip ("$GroupName already present")
        Add-Result $GroupName 'skip' 'all packages present'
        return
    }
    if ($DryRun) {
        Write-Dry ("Would install latest npm global package(s): " + ($missing -join ', '))
        Add-Result $GroupName 'dry-run' ($missing -join ',')
        return
    }
    if ($null -eq $npm) {
        Write-Warn ("npm not found; cannot install $GroupName")
        Add-Result $GroupName 'failed' 'npm missing'
        return
    }
    $specs = @($missing | ForEach-Object { "$_@latest" })
    $oldSkip = $env:PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD
    $env:PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD = '1'
    try {
        $normal = @($specs | Where-Object { -not $LegacyPeerDeps })
        if ($normal.Count -gt 0) {
            Write-Info ("Installing npm globals: " + ($missing -join ', '))
            $npmArgs = @('install', '-g', '--no-audit', '--no-fund') + $normal
            & $npm @npmArgs
            if ($LASTEXITCODE -ne 0) { Write-Warn ("npm install failed for $GroupName (exit $LASTEXITCODE)") }
        }
        if ($LegacyPeerDeps) {
            $legacy = @($specs)
            if ($legacy.Count -gt 0) {
                Write-Info ("Installing npm globals (legacy peer deps): " + ($missing -join ', '))
                $npmArgs2 = @('install', '-g', '--no-audit', '--no-fund', '--legacy-peer-deps') + $legacy
                & $npm @npmArgs2
                if ($LASTEXITCODE -ne 0) { Write-Warn ("npm install failed for $GroupName (exit $LASTEXITCODE)") }
            }
        }
    } finally {
        if ($null -eq $oldSkip) { Remove-Item Env:PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD -ErrorAction SilentlyContinue }
        else { $env:PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD = $oldSkip }
    }
    Update-HCPathFromRegistry
    Add-Result $GroupName 'installed' ($missing -join ',')
}

function Get-PythonExe {
    return Resolve-CommandOrPath -Command 'python.exe' -Paths @(
        'C:\Program Files\Python314\python.exe',
        'C:\Program Files\Python313\python.exe',
        'C:\Program Files\Python312\python.exe',
        '%LOCALAPPDATA%\Programs\Python\Python314\python.exe'
    )
}

function Test-PythonModule {
    param([string]$PythonExe, [string]$Module)
    try {
        & $PythonExe -c "import importlib.util,sys; sys.exit(0 if importlib.util.find_spec('$Module') is not None else 1)" 2>$null | Out-Null
        return ($LASTEXITCODE -eq 0)
    } catch {
        return $false
    }
}

function Ensure-PipPackages {
    param([string]$GroupName, [object[]]$Packages)
    $python = Get-PythonExe
    $missing = New-Object System.Collections.Generic.List[string]
    foreach ($pkg in $Packages) {
        $module = [string]$pkg.Module
        $pipName = [string]$pkg.Package
        $present = $false
        if ($null -ne $python) { $present = Test-PythonModule -PythonExe $python -Module $module }
        if (-not $present) { $missing.Add($pipName) }
    }
    if ($missing.Count -eq 0) {
        Write-Skip ("$GroupName already present")
        Add-Result $GroupName 'skip' 'all packages present'
        return
    }
    if ($DryRun) {
        Write-Dry ("Would install/upgrade Python package(s): " + ($missing -join ' '))
        Add-Result $GroupName 'dry-run' ($missing -join ' ')
        return
    }
    if ($null -eq $python) {
        Write-Warn ("Python not found; cannot install $GroupName")
        Add-Result $GroupName 'failed' 'python missing'
        return
    }
    Write-Info ("Installing Python packages: " + ($missing -join ' '))
    $pipArgs = @('-m', 'pip', 'install', '--upgrade', '--no-warn-script-location') + @($missing)
    & $python @pipArgs
    if ($LASTEXITCODE -ne 0) { Write-Warn ("pip install failed for $GroupName (exit $LASTEXITCODE)") }
    Add-Result $GroupName 'installed' ($missing -join ' ')
}

function Install-LatestGo {
    $existing = Resolve-CommandOrPath -Command 'go.exe' -Paths @((Join-Path $Root 'tools\go\bin\go.exe'), 'C:\Program Files\Go\bin\go.exe')
    if ($null -ne $existing) {
        Write-Skip ("Go already present ($existing)")
        Add-Result 'Go' 'skip' $existing
        return
    }
    if ($DryRun) {
        Write-Dry "Would resolve latest Go from https://go.dev/dl/?mode=json, verify SHA-256, extract to $Root\tools\go"
        Add-Result 'Go' 'dry-run' 'go.dev/dl'
        return
    }
    try {
        $json = Get-HttpString -Uri 'https://go.dev/dl/?mode=json'
        $releases = $json | ConvertFrom-Json
        $file = $null
        $version = $null
        foreach ($rel in $releases) {
            if ($rel.stable -ne $true) { continue }
            foreach ($f in $rel.files) {
                if ($f.os -eq 'windows' -and $f.arch -eq 'amd64' -and $f.kind -eq 'archive') {
                    $file = $f
                    $version = $rel.version
                    break
                }
            }
            if ($null -ne $file) { break }
        }
        if ($null -eq $file) { throw 'No stable Go windows/amd64 archive found.' }
        $zipPath = Join-Path $env:TEMP ([string]$file.filename)
        Invoke-DownloadFile -Uri ("https://go.dev/dl/" + $file.filename) -OutFile $zipPath
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zipPath).Hash.ToLowerInvariant()
        if ($file.sha256 -and $hash -ne ([string]$file.sha256).ToLowerInvariant()) {
            throw "Go archive SHA-256 mismatch ($hash)."
        }
        Ensure-Directory (Join-Path $Root 'tools')
        Expand-Archive -Force -LiteralPath $zipPath -DestinationPath (Join-Path $Root 'tools')
        Remove-Item -Force -LiteralPath $zipPath -ErrorAction SilentlyContinue
        Write-Done ("Installed Go $version")
        Add-Result 'Go' 'installed' $version
    } catch {
        Write-Warn ("Go install failed: " + $_.Exception.Message)
        Add-Result 'Go' 'failed' $_.Exception.Message
    }
}

function Install-LatestPython {
    $existing = Get-PythonExe
    if ($null -ne $existing) {
        Write-Skip ("Python already present ($existing)")
        Add-Result 'Python' 'skip' $existing
        return
    }
    if ($DryRun) {
        Write-Dry "Would resolve latest stable Python from python.org, install all-users with pip and dev headers"
        Add-Result 'Python' 'dry-run' 'python.org/ftp/python'
        return
    }
    try {
        $html = Get-HttpString -Uri 'https://www.python.org/ftp/python/'
        $matches = [regex]::Matches($html, 'href="(\d+)\.(\d+)\.(\d+)/"')
        $candidates = @()
        foreach ($m in $matches) {
            $ver = "$($m.Groups[1].Value).$($m.Groups[2].Value).$($m.Groups[3].Value)"
            if ($candidates -notcontains $ver) { $candidates += $ver }
        }
        if ($candidates.Count -eq 0) { throw 'Could not parse python.org release listing.' }
        $latest = $candidates | Sort-Object { [version]$_ } | Select-Object -Last 1
        $installer = Join-Path $env:TEMP ("python-" + $latest + "-amd64.exe")
        Invoke-DownloadFile -Uri ("https://www.python.org/ftp/python/$latest/python-$latest-amd64.exe") -OutFile $installer
        Write-Info ("Running Python $latest installer...")
        $p = Start-Process -FilePath $installer -ArgumentList '/quiet','InstallAllUsers=1','PrependPath=1','Include_launcher=1','Include_pip=1','Include_test=0','SimpleInstall=0' -Wait -PassThru
        if ($p.ExitCode -ne 0) { throw "Python installer exit $($p.ExitCode)" }
        Remove-Item -Force -LiteralPath $installer -ErrorAction SilentlyContinue
        Write-Done ("Installed Python $latest")
        Add-Result 'Python' 'installed' $latest
    } catch {
        Write-Warn ("Python direct install failed, trying winget Python.Python.3.14: " + $_.Exception.Message)
        Ensure-WingetPackage -Name 'Python' -Id 'Python.Python.3.14' -Command 'python.exe'
    }
    Update-HCPathFromRegistry
}

function Install-RustToolchain {
    $rustc = Resolve-CommandOrPath -Command 'rustc.exe' -Paths @('%USERPROFILE%\.cargo\bin\rustc.exe', (Join-Path $Root 'tools\cargo\bin\rustc.exe'))
    if ($null -ne $rustc) {
        Write-Skip ("Rust already present ($rustc)")
        Add-Result 'Rust' 'skip' $rustc
    } else {
        Ensure-WingetPackage -Name 'Rustup' -Id 'Rustlang.Rustup' -Command 'rustup.exe' -Paths @('%USERPROFILE%\.cargo\bin\rustup.exe')
        if (-not $DryRun) {
            $cargoEnv = [Environment]::GetEnvironmentVariable('CARGO_HOME', 'User')
            $rustupEnv = [Environment]::GetEnvironmentVariable('RUSTUP_HOME', 'User')
            if (-not $cargoEnv) { [Environment]::SetEnvironmentVariable('CARGO_HOME', (Join-Path $Root 'tools\cargo'), 'User') }
            if (-not $rustupEnv) { [Environment]::SetEnvironmentVariable('RUSTUP_HOME', (Join-Path $Root 'tools\rustup'), 'User') }
            $cargoBin = Resolve-CommandOrPath -Command 'cargo.exe' -Paths @('%USERPROFILE%\.cargo\bin\cargo.exe')
            if ($cargoBin -and -not (Test-Path -LiteralPath (Join-Path $Root 'tools\cargo\bin\cargo.exe'))) {
                Ensure-Directory (Join-Path $Root 'tools')
                Copy-Item -Recurse -Force (Split-Path -Parent $cargoBin) (Join-Path $Root 'tools\cargo') -ErrorAction SilentlyContinue
            }
            Update-HCPathFromRegistry
            $rustup = Resolve-CommandOrPath -Command 'rustup.exe' -Paths @((Join-Path $Root 'tools\cargo\bin\rustup.exe'), '%USERPROFILE%\.cargo\bin\rustup.exe')
            if ($rustup) {
                & $rustup default stable-x86_64-pc-windows-msvc
                & $rustup component add rust-analyzer --toolchain stable-x86_64-pc-windows-msvc
            }
        }
    }
    $ra = Resolve-CommandOrPath -Command 'rust-analyzer.exe' -Paths @('%USERPROFILE%\.cargo\bin\rust-analyzer.exe', (Join-Path $Root 'tools\cargo\bin\rust-analyzer.exe'))
    if ($null -eq $ra) {
        if ($DryRun) {
            Write-Dry "Would add rust-analyzer component via rustup"
            Add-Result 'rust-analyzer' 'dry-run' 'rustup component add rust-analyzer'
            return
        }
        $rustup = Resolve-CommandOrPath -Command 'rustup.exe' -Paths @('%USERPROFILE%\.cargo\bin\rustup.exe', (Join-Path $Root 'tools\cargo\bin\rustup.exe'))
        if ($rustup) {
            & $rustup component add rust-analyzer --toolchain stable-x86_64-pc-windows-msvc
            Add-Result 'rust-analyzer' 'installed' 'rustup component'
        } else {
            Write-Warn 'rustup not available to add rust-analyzer'
            Add-Result 'rust-analyzer' 'failed' 'rustup missing'
        }
    } else {
        Write-Skip ("rust-analyzer already present ($ra)")
        Add-Result 'rust-analyzer' 'skip' $ra
    }
}

function Ensure-Msys2GnuTools {
    $pacman = Resolve-CommandOrPath -Command 'pacman.exe' -Paths @('C:\msys64\usr\bin\pacman.exe')
    if ($null -eq $pacman) {
        Ensure-WingetPackage -Name 'MSYS2' -Id 'MSYS2.MSYS2' -Command 'pacman.exe' -Paths @('C:\msys64\usr\bin\pacman.exe')
        $pacman = Resolve-CommandOrPath -Command 'pacman.exe' -Paths @('C:\msys64\usr\bin\pacman.exe')
    } else {
        Write-Skip ("MSYS2 already present ($pacman)")
        Add-Result 'MSYS2' 'skip' $pacman
    }
    $needed = New-Object System.Collections.Generic.List[string]
    if ($null -eq (Resolve-CommandOrPath -Command 'gcc.exe' -Paths @('C:\msys64\ucrt64\bin\gcc.exe'))) { $needed.Add('mingw-w64-ucrt-x86_64-gcc') }
    if ($null -eq (Resolve-CommandOrPath -Command 'gdb.exe' -Paths @('C:\msys64\ucrt64\bin\gdb.exe'))) { $needed.Add('mingw-w64-ucrt-x86_64-gdb') }
    if ($null -eq (Resolve-CommandOrPath -Command 'make.exe' -Paths @((Join-Path $Root 'bin\make.cmd'), 'C:\msys64\ucrt64\bin\mingw32-make.exe'))) { $needed.Add('mingw-w64-ucrt-x86_64-make') }
    if ($null -eq (Resolve-CommandOrPath -Command 'pkg-config.exe' -Paths @('C:\msys64\ucrt64\bin\pkg-config.exe', 'C:\msys64\usr\bin\pkg-config.exe'))) { $needed.Add('mingw-w64-ucrt-x86_64-pkgconf') }
    if ($null -eq (Resolve-CommandOrPath -Command 'autoconf' -Paths @('C:\msys64\usr\bin\autoconf'))) { $needed.Add('autoconf'); $needed.Add('automake'); $needed.Add('libtool') }
    if ($needed.Count -eq 0) {
        Write-Skip 'MSYS2 GNU toolchain already present'
        Add-Result 'MSYS2 GNU toolchain' 'skip' 'all present'
        return
    }
    if ($DryRun) {
        Write-Dry ("Would run pacman -S --noconfirm --needed " + ($needed -join ' '))
        Add-Result 'MSYS2 GNU toolchain' 'dry-run' ($needed -join ' ')
        return
    }
    if ($null -eq $pacman) {
        Write-Warn 'pacman not available; cannot install MSYS2 GNU toolchain'
        Add-Result 'MSYS2 GNU toolchain' 'failed' 'pacman missing'
        return
    }
    $unique = @($needed | Select-Object -Unique)
    & $pacman -S --noconfirm --needed @unique
    if ($LASTEXITCODE -ne 0) { Write-Warn ("pacman install failed (exit $LASTEXITCODE)") }
    Add-Result 'MSYS2 GNU toolchain' 'installed' ($unique -join ' ')
    Update-HCPathFromRegistry
}

function Ensure-Shim([string]$PathValue, [string]$Content) {
    if (Test-Path -LiteralPath $PathValue) {
        Write-Skip ("Shim exists: " + $PathValue)
        return
    }
    if ($DryRun) {
        Write-Dry ("Would create shim: " + $PathValue)
        return
    }
    Ensure-Directory (Split-Path -Parent $PathValue)
    Set-Content -LiteralPath $PathValue -Value $Content -Encoding ASCII
    Write-Done ("Created shim: " + $PathValue)
}

function Write-HcInstallLockHelper {
    $helperPath = Join-Path $Root 'bin\hc-install-lock.ps1'
    if (Test-Path -LiteralPath $helperPath) {
        Write-Skip ("Lock/PATH helper exists: " + $helperPath)
        return
    }
    if ($DryRun) {
        Write-Dry ("Would create lock/PATH helper: " + $helperPath)
        return
    }
    Ensure-Directory (Split-Path -Parent $helperPath)
    $helper = @'
$script:HCInstallMutexName = 'Global\HolyClauderInstallLock'

function Use-HCInstallLock {
    param([Parameter(Mandatory)][scriptblock]$Action, [int]$TimeoutMilliseconds = 1800000)
    $mutex = New-Object System.Threading.Mutex($false, $script:HCInstallMutexName)
    $acquired = $false
    try {
        try { $acquired = $mutex.WaitOne($TimeoutMilliseconds) }
        catch [System.Threading.AbandonedMutexException] { $acquired = $true }
        if (-not $acquired) { throw 'Timed out waiting for the HolyClauder install lock' }
        & $Action
    } finally {
        if ($acquired) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}

function Update-HCPathFromRegistry {
    $machine = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $user = [Environment]::GetEnvironmentVariable('Path', 'User')
    $env:Path = (@($machine, $user) | Where-Object { $_ }) -join ';'
}

function Add-HCPathEntry {
    param([Parameter(Mandatory)][string]$Path, [ValidateSet('Machine', 'User')][string]$Scope = 'Machine')
    $current = [Environment]::GetEnvironmentVariable('Path', $Scope)
    $parts = @($current -split ';' | Where-Object { $_ -and ($_ -ne $Path) })
    [Environment]::SetEnvironmentVariable('Path', (($parts + $Path) -join ';'), $Scope)
    Update-HCPathFromRegistry
}
'@
    Set-Content -LiteralPath $helperPath -Value $helper -Encoding UTF8
    Write-Done ("Created lock/PATH helper: " + $helperPath)
}

# =============================================================================
# Block 1 - Foundation and language toolchains
# =============================================================================
function Invoke-Block1 {
    Write-Section 'Block 1 - Foundation and language toolchains'

    $isAdminPrincipal = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    $script:IsAdmin = $isAdminPrincipal
    if (-not $isAdminPrincipal) {
        Write-Warn 'Not running elevated; machine-wide installers and PATH edits may fail.'
    }

    foreach ($d in @('', 'workspace', 'data\claude', 'tools', 'bin', 'plugins', 'share', 'src', 'reports')) {
        $path = if ($d) { Join-Path $Root $d } else { $Root }
        if ($DryRun) { Write-Dry ("Would ensure directory: " + $path) } else { Ensure-Directory $path }
    }
    if ($DryRun) { Write-Dry ("Would create: " + (Join-Path $Root 'bin\hc-install-lock.ps1')) } else { Write-HcInstallLockHelper }

    Ensure-WingetPackage -Name 'Visual C++ Redistributable x64' -Id 'Microsoft.VCRedist.2015+.x64' -CheckPath 'C:\Windows\System32\vcruntime140_1.dll'
    Ensure-WingetPackage -Name 'PowerShell 7' -Id 'Microsoft.PowerShell' -Command 'pwsh.exe' -Paths @('C:\Program Files\PowerShell\7\pwsh.exe')
    Ensure-WingetPackage -Name 'Windows Terminal' -Id 'Microsoft.WindowsTerminal' -Command 'wt.exe' -Paths @('%LOCALAPPDATA%\Microsoft\WindowsApps\wt.exe')
    Ensure-WingetPackage -Name 'Git for Windows' -Id 'Git.Git' -Command 'git.exe' -Paths @('C:\Program Files\Git\cmd\git.exe')
    Ensure-WingetPackage -Name 'Visual Studio Code' -Id 'Microsoft.VisualStudioCode' -Command 'code.cmd' -Paths @('C:\Program Files\Microsoft Visual Studio Code\bin\code.cmd', 'C:\Program Files\Microsoft VS Code\bin\code.cmd')
    Ensure-WingetPackage -Name 'OpenSSH Client' -Id 'Microsoft.OpenSSH' -Command 'ssh.exe' -Paths @('C:\Windows\System32\OpenSSH\ssh.exe')

    # Clone shared templates repository only when missing.
    $srcDir = Join-Path $Root 'src'
    $srcGit = Join-Path $srcDir '.git'
    if (Test-Path -LiteralPath $srcGit) {
        Write-Skip ("HolyClauder source already present: " + $srcDir)
        Add-Result 'Source repo' 'skip' $srcDir
    } elseif ($DryRun) {
        Write-Dry ("Would clone " + $RepoUrl + " (depth 1) to " + $srcDir)
        Add-Result 'Source repo' 'dry-run' $RepoUrl
    } else {
        $git = Resolve-CommandOrPath -Command 'git.exe' -Paths @('C:\Program Files\Git\cmd\git.exe')
        if ($git) {
            Ensure-Directory (Split-Path -Parent $srcDir)
            & $git clone --depth 1 $RepoUrl $srcDir
            if ($LASTEXITCODE -eq 0) { Write-Done 'Cloned source repository'; Add-Result 'Source repo' 'installed' $srcDir }
            else { Write-Warn ("git clone failed (exit $LASTEXITCODE)"); Add-Result 'Source repo' 'failed' 'git clone failed' }
        } else {
            Write-Warn 'git not available; cannot clone source repository'
            Add-Result 'Source repo' 'failed' 'git missing'
        }
    }

    Ensure-WingetPackage -Name 'Node.js LTS' -Id 'OpenJS.NodeJS.LTS' -Command 'node.exe' -Paths @('C:\Program Files\nodejs\node.exe')
    $npm = Get-NpmPath
    if ($null -eq (Resolve-CommandOrPath -Command 'tsc.cmd' -Paths @('%APPDATA%\npm\tsc.cmd')) -or $null -eq (Resolve-CommandOrPath -Command 'tsx.cmd' -Paths @('%APPDATA%\npm\tsx.cmd'))) {
        Ensure-NpmPackages -GroupName 'TypeScript/tsx' -Packages @(
            @{ Package = 'typescript'; Command = 'tsc.cmd' },
            @{ Package = 'tsx'; Command = 'tsx.cmd' }
        )
    } else {
        Write-Skip 'TypeScript/tsx already present'
        Add-Result 'TypeScript/tsx' 'skip' 'present'
    }

    Install-LatestPython
    $python = Get-PythonExe
    if ($null -ne $python) {
        $pyMajorMinor = & $python -c "import sys; print(f'{sys.version_info.major}.{sys.version_info.minor}')" 2>$null
        if ($pyMajorMinor) {
            $pyDir = Split-Path -Parent $python
            Ensure-Shim (Join-Path $Root 'bin\python3.cmd') ("@ `"" + (Join-Path $pyDir 'python.exe') + "`" %*")
        }
    }
    if ($null -eq (Resolve-CommandOrPath -Command 'uv.exe' -Paths @('%APPDATA%\Python\Scripts\uv.exe'))) {
        if ($DryRun) {
            Write-Dry 'Would install latest uv via python -m pip install --upgrade uv'
            Add-Result 'uv' 'dry-run' 'pip:uv'
        } elseif ($python) {
            & $python -m pip install --no-warn-script-location --upgrade uv
            if ($LASTEXITCODE -eq 0) { Write-Done 'Installed uv'; Add-Result 'uv' 'installed' 'pip:uv' }
            else { Write-Warn ("uv install failed (exit $LASTEXITCODE)"); Add-Result 'uv' 'failed' 'pip failed' }
        }
    } else {
        Write-Skip 'uv already present'
        Add-Result 'uv' 'skip' 'present'
    }

    Install-LatestGo
    Install-RustToolchain

    Ensure-WingetPackage -Name 'Visual Studio 2022 Build Tools (VCTools)' -Id 'Microsoft.VisualStudio.2022.BuildTools' -CheckPath 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe' -OverrideArgs @('--wait','--quiet','--add','Microsoft.VisualStudio.Workload.VCTools','--includeRecommended')
    Ensure-WingetPackage -Name 'LLVM (clang/clangd/lld)' -Id 'LLVM.LLVM' -Command 'clang.exe' -Paths @('C:\Program Files\LLVM\bin\clang.exe')
    Ensure-WingetPackage -Name 'CMake' -Id 'Kitware.CMake' -Command 'cmake.exe' -Paths @('C:\Program Files\CMake\bin\cmake.exe')
    Ensure-WingetPackage -Name 'Ninja' -Id 'Ninja-build.Ninja' -Command 'ninja.exe' -Paths @('C:\Program Files\Ninja\ninja.exe')
    Ensure-Msys2GnuTools
    Ensure-Shim (Join-Path $Root 'bin\make.cmd') '@ "C:\msys64\ucrt64\bin\mingw32-make.exe" %*'

    # Block 1 PATH + user environment variables
    $pathEntries = @(
        (Join-Path $Root 'bin'),
        (Join-Path $Root 'tools\go\bin'),
        (Join-Path $Root 'tools\cargo\bin'),
        'C:\Program Files\nodejs',
        'C:\Program Files\Python314',
        'C:\Program Files\Python314\Scripts',
        'C:\Program Files\LLVM\bin',
        'C:\msys64\ucrt64\bin',
        'C:\msys64\usr\bin',
        '%APPDATA%\npm',
        '%USERPROFILE%\.local\bin'
    )
    foreach ($entry in $pathEntries) { Add-HCPathEntry -PathValue $entry -Scope 'Machine' }

    $userEnv = @{
        NODE_OPTIONS = '--max-old-space-size=4096'
        CARGO_HOME = (Join-Path $Root 'tools\cargo')
        RUSTUP_HOME = (Join-Path $Root 'tools\rustup')
        GOBIN = (Join-Path $Root 'bin')
        HOLYCLAUDER_WORKSPACE_ROOT = (Join-Path $Root 'workspace')
        HOLYCLAUDER_PUBLISHED_PORTS = '3000,5173,5174,5175,4321,4322,4323,4173,4174,4175,8000,8001,8002'
        PKG_CONFIG_PATH = (Join-Path $Root 'tools\pkgconfig')
    }
    foreach ($key in $userEnv.Keys) {
        $current = [Environment]::GetEnvironmentVariable($key, 'User')
        if (-not $current) {
            if ($DryRun) { Write-Dry ("Would set User env $key=" + $userEnv[$key]) }
            else { [Environment]::SetEnvironmentVariable($key, $userEnv[$key], 'User') }
        }
    }
    Ensure-Directory (Join-Path $Root 'tools\pkgconfig')
}

# =============================================================================
# Block 2 - Developer tools, browser, LSP runtimes
# =============================================================================
function Invoke-Block2 {
    Write-Section 'Block 2 - Developer tools, browser, and LSP runtimes'

    Ensure-NpmPackages -GroupName 'npm core globals' -Packages @(
        @{ Package = 'playwright'; Command = 'playwright.cmd' },
        @{ Package = 'pnpm'; Command = 'pnpm.cmd' },
        @{ Package = 'vite'; Command = 'vite.cmd' },
        @{ Package = 'esbuild'; Command = 'esbuild.cmd' },
        @{ Package = 'eslint'; Command = 'eslint.cmd' },
        @{ Package = 'prettier'; Command = 'prettier.cmd' },
        @{ Package = 'serve'; Command = 'serve.cmd' },
        @{ Package = 'nodemon'; Command = 'nodemon.cmd' },
        @{ Package = 'concurrently'; Command = 'concurrently.cmd' },
        @{ Package = 'dotenv-cli'; Command = 'dotenv.cmd' }
    )
    Ensure-NpmPackages -GroupName 'npm deployment/utility globals' -Packages @(
        @{ Package = 'wrangler'; Command = 'wrangler.cmd' },
        @{ Package = 'vercel'; Command = 'vercel.cmd' },
        @{ Package = 'netlify-cli'; Command = 'netlify.cmd' },
        @{ Package = 'pm2'; Command = 'pm2.cmd' },
        @{ Package = 'prisma'; Command = 'prisma.cmd' },
        @{ Package = 'drizzle-kit'; Command = 'drizzle-kit.cmd' },
        @{ Package = 'eas-cli'; Command = 'eas.cmd' },
        @{ Package = 'lighthouse'; Command = 'lighthouse.cmd' },
        @{ Package = '@lhci/cli'; Command = 'lhci.cmd' },
        @{ Package = 'sharp-cli'; Command = 'sharp.cmd' },
        @{ Package = 'json-server'; Command = 'json-server.cmd' },
        @{ Package = 'http-server'; Command = 'http-server.cmd' }
    )
    Ensure-NpmPackages -GroupName 'next-on-pages' -Packages @(
        @{ Package = '@cloudflare/next-on-pages'; Command = ''; Dir = 'next-on-pages' }
    ) -LegacyPeerDeps
    Ensure-NpmPackages -GroupName 'Bright Data CLI' -Packages @(
        @{ Package = '@brightdata/cli'; Command = 'bdata.cmd' }
    )
    Ensure-NpmPackages -GroupName 'npm LSP servers' -Packages @(
        @{ Package = 'intelephense'; Command = 'intelephense.cmd' },
        @{ Package = 'pyright'; Command = 'pyright-langserver.cmd' },
        @{ Package = 'typescript-language-server'; Command = 'typescript-language-server.cmd' },
        @{ Package = '@shopify/cli'; Command = 'shopify.cmd' }
    )

    # Nested tsserver-compatible TypeScript for typescript-language-server
    $npm = Get-NpmPath
    if ($null -ne $npm) {
        if ($DryRun) {
            Write-Dry 'Would ensure nested TypeScript with lib/tsserver.js for typescript-language-server when missing'
        } else {
            try {
                $npmRoot = (& $npm root -g 2>$null | Select-Object -First 1)
                if ($npmRoot) {
                    $tslsDir = Join-Path $npmRoot 'node_modules\typescript-language-server'
                    $tslsNested = Join-Path $tslsDir 'node_modules\typescript'
                    if ((Test-Path -LiteralPath $tslsDir) -and -not (Test-Path -LiteralPath (Join-Path $tslsNested 'lib\tsserver.js'))) {
                        $versionsJson = & $npm view typescript versions --json 2>$null
                        $versions = @($versionsJson | ConvertFrom-Json)
                        $pick = $null
                        foreach ($v in $versions) {
                            if ($v -match '^\d+\.\d+\.\d+$' -and [version]$v -lt [version]'7.0.0') {
                                if ($null -eq $pick -or [version]$v -gt [version]$pick) { $pick = $v }
                            }
                        }
                        if ($pick) {
                            $tmpPrefix = Join-Path $env:TEMP 'tsls-typescript'
                            & $npm install --prefix $tmpPrefix --no-save --no-audit --no-fund ("typescript@" + $pick)
                            $srcTs = Join-Path $tmpPrefix 'node_modules\typescript'
                            Ensure-Directory (Split-Path -Parent $tslsNested)
                            if (Test-Path -LiteralPath $tslsNested) { Remove-Item -Recurse -Force -LiteralPath $tslsNested }
                            Copy-Item -Recurse -Force -LiteralPath $srcTs -Destination $tslsNested
                            Add-Result 'nested TypeScript' 'installed' $pick
                        }
                    } else {
                        Write-Skip 'Nested TypeScript already present (or typescript-language-server not installed yet)'
                        Add-Result 'nested TypeScript' 'skip' 'present'
                    }
                }
            } catch { Write-Warn ("Nested TypeScript setup skipped: " + $_.Exception.Message) }
        }
    }

    Ensure-PipPackages -GroupName 'Python core packages' -Packages @(
        @{ Package = 'requests'; Module = 'requests' }, @{ Package = 'httpx'; Module = 'httpx' },
        @{ Package = 'beautifulsoup4'; Module = 'bs4' }, @{ Package = 'lxml'; Module = 'lxml' },
        @{ Package = 'Pillow'; Module = 'PIL' }, @{ Package = 'pandas'; Module = 'pandas' },
        @{ Package = 'numpy'; Module = 'numpy' }, @{ Package = 'jinja2'; Module = 'jinja2' },
        @{ Package = 'pyyaml'; Module = 'yaml' }, @{ Package = 'python-dotenv'; Module = 'dotenv' },
        @{ Package = 'markdown'; Module = 'markdown' }, @{ Package = 'rich'; Module = 'rich' },
        @{ Package = 'click'; Module = 'click' }, @{ Package = 'tqdm'; Module = 'tqdm' },
        @{ Package = 'bandit'; Module = 'bandit' }, @{ Package = 'defusedxml'; Module = 'defusedxml' },
        @{ Package = 'tree-sitter'; Module = 'tree_sitter' }, @{ Package = 'tree-sitter-language-pack'; Module = 'tree_sitter_language_pack' },
        @{ Package = 'stevedore'; Module = 'stevedore' }, @{ Package = 'playwright'; Module = 'playwright' },
        @{ Package = 'apprise'; Module = 'apprise' }, @{ Package = 'pytest'; Module = 'pytest' },
        @{ Package = 'pytest-asyncio'; Module = 'pytest_asyncio' }, @{ Package = 'flake8'; Module = 'flake8' },
        @{ Package = 'aiomqtt'; Module = 'aiomqtt' }, @{ Package = 'aiohttp'; Module = 'aiohttp' },
        @{ Package = 'fastapi'; Module = 'fastapi' }, @{ Package = 'uvicorn'; Module = 'uvicorn' }
    )
    Ensure-PipPackages -GroupName 'Python document packages' -Packages @(
        @{ Package = 'pypdf'; Module = 'pypdf' }, @{ Package = 'PyPDF2'; Module = 'PyPDF2' },
        @{ Package = 'pdfminer.six'; Module = 'pdfminer' }, @{ Package = 'openpyxl'; Module = 'openpyxl' },
        @{ Package = 'python-docx'; Module = 'docx' }, @{ Package = 'xlrd'; Module = 'xlrd' },
        @{ Package = 'olefile'; Module = 'olefile' }, @{ Package = 'XlsxWriter'; Module = 'xlsxwriter' },
        @{ Package = 'odfpy'; Module = 'odf' }, @{ Package = 'msoffcrypto-tool'; Module = 'msoffcrypto' },
        @{ Package = 'xlsx2csv'; Module = 'xlsx2csv' }, @{ Package = 'docx2txt'; Module = 'docx2txt' }
    )

    Ensure-WingetPackage -Name 'ripgrep' -Id 'BurntSushi.ripgrep.MSVC' -Command 'rg.exe'
    Ensure-WingetPackage -Name 'fd' -Id 'sharkdp.fd' -Command 'fd.exe'
    Ensure-WingetPackage -Name 'bat' -Id 'sharkdp.bat' -Command 'bat.exe'
    Ensure-WingetPackage -Name 'fzf' -Id 'junegunn.fzf' -Command 'fzf.exe'
    Ensure-WingetPackage -Name 'jq' -Id 'jqlang.jq' -Command 'jq.exe'
    Ensure-WingetPackage -Name 'tree' -Id 'GnuWin32.Tree' -Command 'tree.exe'
    Ensure-WingetPackage -Name 'shellcheck' -Id 'koalaman.shellcheck' -Command 'shellcheck.exe'
    Ensure-WingetPackage -Name '7-Zip' -Id '7zip.7zip' -Command '7z.exe' -Paths @('C:\Program Files\7-Zip\7z.exe')
    Ensure-WingetPackage -Name 'GitHub CLI (gh)' -Id 'GitHub.cli' -Command 'gh.exe'
    Ensure-WingetPackage -Name 'GitLab CLI (glab)' -Id 'GLab.GLab' -Command 'glab.exe' -Paths @('%LOCALAPPDATA%\Programs\glab\glab.exe')
    Ensure-WingetPackage -Name 'SQLite CLI' -Id 'SQLite.SQLite' -Command 'sqlite3.exe'
    Ensure-WingetPackage -Name 'Poppler' -Id 'oschwartz10612.Poppler' -Command 'pdftotext.exe'
    Ensure-WingetPackage -Name 'QPDF' -Id 'QPDF.QPDF' -Command 'qpdf.exe'
    Ensure-WingetPackage -Name 'mutool' -Id 'ArtifexSoftware.mutool' -Command 'mutool.exe'
    Ensure-WingetPackage -Name 'GnuPG' -Id 'GnuPG.Gpg4win' -Command 'gpg.exe'
    Ensure-WingetPackage -Name 'Sysinternals Suite' -Id 'Microsoft.Sysinternals.Suite' -CheckPath 'C:\Program Files\SysinternalsSuite'
    Ensure-Shim (Join-Path $Root 'bin\openssl.cmd') '@ "C:\Program Files\Git\usr\bin\openssl.exe" %*'

    Ensure-WingetPackage -Name 'Google Chrome' -Id 'Google.Chrome' -Command 'chrome.exe' -Paths @('C:\Program Files\Google\Chrome\Application\chrome.exe')
    $playwright = Resolve-CommandOrPath -Command 'playwright.cmd'
    if ($null -ne $playwright) {
        $browserDir = Join-Path $env:LOCALAPPDATA 'ms-playwright'
        if (Test-Path -LiteralPath $browserDir) {
            Write-Skip ("Playwright browsers already present ($browserDir)")
            Add-Result 'Playwright browsers' 'skip' $browserDir
        } elseif ($DryRun) {
            Write-Dry 'Would run: playwright install chromium'
            Add-Result 'Playwright browsers' 'dry-run' 'chromium'
        } else {
            Write-Info 'Installing Playwright Chromium browser...'
            $oldSkip = $env:PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD
            Remove-Item Env:PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD -ErrorAction SilentlyContinue
            try { & $playwright install chromium } finally {
                if ($null -ne $oldSkip) { $env:PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD = $oldSkip }
            }
            Add-Result 'Playwright browsers' 'installed' 'chromium'
        }
    } elseif ($DryRun) {
        Write-Dry 'Would install Playwright Chromium browser after playwright npm package'
        Add-Result 'Playwright browsers' 'dry-run' 'chromium'
    }

    # LSP runtimes
    Ensure-WingetPackage -Name 'LLVM clangd' -Id 'LLVM.LLVM' -Command 'clangd.exe' -Paths @('C:\Program Files\LLVM\bin\clangd.exe')
    $go = Resolve-CommandOrPath -Command 'go.exe' -Paths @((Join-Path $Root 'tools\go\bin\go.exe'))
    $gopls = Resolve-CommandOrPath -Command 'gopls.exe' -Paths @((Join-Path $Root 'bin\gopls.exe'))
    if ($null -ne $gopls) {
        Write-Skip ("gopls already present ($gopls)")
        Add-Result 'gopls' 'skip' $gopls
    } elseif ($DryRun) {
        Write-Dry "Would run: go install golang.org/x/tools/gopls@latest (GOBIN=$Root\bin)"
        Add-Result 'gopls' 'dry-run' 'go install'
    } elseif ($go) {
        $oldGobin = $env:GOBIN
        $env:GOBIN = Join-Path $Root 'bin'
        Ensure-Directory $env:GOBIN
        try { & $go install 'golang.org/x/tools/gopls@latest' } finally {
            if ($null -eq $oldGobin) { Remove-Item Env:GOBIN -ErrorAction SilentlyContinue } else { $env:GOBIN = $oldGobin }
        }
        Add-Result 'gopls' 'installed' 'go install'
    } else {
        Write-Warn 'go.exe missing; cannot install gopls'
        Add-Result 'gopls' 'failed' 'go missing'
    }

    Ensure-WingetPackage -Name 'Lua Language Server' -Id 'LuaLS.lua-language-server' -Command 'lua-language-server.exe'
    Ensure-WingetPackage -Name 'PHP' -Id 'PHP.PHP.8.6' -Command 'php.exe'
    Ensure-WingetPackage -Name 'Ruby' -Id 'RubyInstallerTeam.RubyWithDevKit.4.0' -Command 'ruby.exe'

    if ($null -eq (Resolve-CommandOrPath -Command 'jdtls.cmd' -Paths @((Join-Path $Root 'bin\jdtls.cmd')))) {
        if ($DryRun) {
            Write-Dry "Would install latest Temurin JDK to $Root\tools\java and latest JDT.LS to $Root\tools\jdtls"
            Add-Result 'jdtls' 'dry-run' 'Adoptium API + Eclipse downloads'
        } else {
            try {
                $adoptium = Get-HttpString -Uri 'https://api.adoptium.net/v3/assets/latest/25/hotspot?architecture=x64&image_type=jdk&os=windows&vendor=eclipse' | ConvertFrom-Json
                $jdkUrl = $null
                foreach ($asset in $adoptium) {
                    if ($asset.binary.package.link) { $jdkUrl = $asset.binary.package.link; break }
                }
                if ($jdkUrl) {
                    $jdkZip = Join-Path $env:TEMP 'temurin-jdk.zip'
                    Invoke-DownloadFile -Uri $jdkUrl -OutFile $jdkZip
                    Ensure-Directory (Join-Path $Root 'tools\java')
                    Expand-Archive -Force -LiteralPath $jdkZip -DestinationPath (Join-Path $Root 'tools\java-tmp')
                    $jdkDir = Get-ChildItem -Directory (Join-Path $Root 'tools\java-tmp') | Select-Object -First 1
                    if ($jdkDir) { Move-Item -Force $jdkDir.FullName (Join-Path $Root 'tools\java') }
                    Remove-Item -Recurse -Force (Join-Path $Root 'tools\java-tmp') -ErrorAction SilentlyContinue
                    Ensure-WingetPackage -Name 'JDT.LS host runtime placeholder' -Id 'none' -CheckPath (Join-Path $Root 'tools\java\bin\java.exe')
                }
            } catch { Write-Warn ("JDK install skipped: " + $_.Exception.Message) }
            try {
                $jdtPage = Get-HttpString -Uri 'https://download.eclipse.org/jdtls/milestones/'
                $m = [regex]::Matches($jdtPage, 'href="(\d+\.\d+\.\d+)/"') | Select-Object -Last 1
                if ($m) {
                    $jdtVer = $m.Groups[1].Value
                    $dirPage = Get-HttpString -Uri ("https://download.eclipse.org/jdtls/milestones/$jdtVer/")
                    $arc = [regex]::Match($dirPage, 'href="(jdt-language-server-[^"]+\.tar\.gz)"')
                    if ($arc.Success) {
                        $tarPath = Join-Path $env:TEMP $arc.Groups[1].Value
                        Invoke-DownloadFile -Uri ("https://download.eclipse.org/jdtls/milestones/$jdtVer/" + $arc.Groups[1].Value) -OutFile $tarPath
                        Ensure-Directory (Join-Path $Root 'tools\jdtls')
                        tar.exe -xzf $tarPath -C (Join-Path $Root 'tools\jdtls')
                        Add-Result 'jdtls' 'installed' $jdtVer
                    }
                }
            } catch { Write-Warn ("JDT.LS install skipped: " + $_.Exception.Message) }
        }
    } else {
        Write-Skip 'jdtls already present'
        Add-Result 'jdtls' 'skip' 'present'
    }

    if ($null -eq (Resolve-CommandOrPath -Command 'kotlin-lsp.cmd' -Paths @((Join-Path $Root 'bin\kotlin-lsp.cmd')))) {
        if ($DryRun) {
            Write-Dry "Would install latest Kotlin LSP from JetBrains to $Root\tools\kotlin-lsp"
            Add-Result 'kotlin-lsp' 'dry-run' 'JetBrains language-server'
        } else {
            Write-Warn 'Kotlin LSP is best-effort; download its JetBrains release manually if the URL below changes.'
            try {
                $kUrl = 'https://download.jetbrains.com/language-server/kotlin-server/kotlin-server-271.3588.0.tar.gz'
                $kTar = Join-Path $env:TEMP 'kotlin-server.tar.gz'
                Invoke-DownloadFile -Uri $kUrl -OutFile $kTar
                Ensure-Directory (Join-Path $Root 'tools\kotlin-lsp')
                tar.exe -xzf $kTar -C (Join-Path $Root 'tools\kotlin-lsp')
                Add-Result 'kotlin-lsp' 'installed' '271.3588.0'
            } catch { Write-Warn ("Kotlin LSP install skipped: " + $_.Exception.Message); Add-Result 'kotlin-lsp' 'skipped' 'download failed' }
        }
    } else {
        Write-Skip 'kotlin-lsp already present'
        Add-Result 'kotlin-lsp' 'skip' 'present'
    }

    $ruby = Resolve-CommandOrPath -Command 'ruby.exe'
    $gem = Resolve-CommandOrPath -Command 'gem.cmd'
    if ($ruby -and $gem) {
        $rubyLsp = Resolve-CommandOrPath -Command 'ruby-lsp.cmd'
        if ($null -eq $rubyLsp) {
            if ($DryRun) {
                Write-Dry 'Would install ruby-lsp and bundler gems'
                Add-Result 'ruby-lsp' 'dry-run' 'gem install'
            } else {
                & $gem install ruby-lsp --no-document
                & $gem install bundler --no-document
                Add-Result 'ruby-lsp' 'installed' 'gem'
            }
        } else {
            Write-Skip ("ruby-lsp already present ($rubyLsp)")
            Add-Result 'ruby-lsp' 'skip' $rubyLsp
        }
    }

    if ($null -eq (Resolve-CommandOrPath -Command 'sourcekit-lsp.exe')) {
        if ($DryRun) {
            Write-Dry 'Would install Swift toolchain (best effort) for sourcekit-lsp'
            Add-Result 'sourcekit-lsp' 'dry-run' 'Swift.Toolchain'
        } else {
            Ensure-WingetPackage -Name 'Swift toolchain (sourcekit-lsp, best effort)' -Id 'Swift.Toolchain' -Command 'sourcekit-lsp.exe'
        }
    } else {
        Write-Skip 'sourcekit-lsp already present'
        Add-Result 'sourcekit-lsp' 'skip' 'present'
    }

    # Block 2 environment + PATH
    foreach ($entry in @(
        (Join-Path $Root 'tools\java\bin'),
        (Join-Path $Root 'tools\jdtls\bin'),
        (Join-Path $Root 'tools\lua-language-server\bin'),
        (Join-Path $Root 'tools\poppler\bin'),
        (Join-Path $Root 'bin')
    )) { Add-HCPathEntry -PathValue $entry -Scope 'Machine' }

    $block2Env = @{
        JAVA_HOME = (Join-Path $Root 'tools\java')
        CHROME_PATH = 'C:\Program Files\Google\Chrome\Application\chrome.exe'
        PUPPETEER_EXECUTABLE_PATH = 'C:\Program Files\Google\Chrome\Application\chrome.exe'
    }
    foreach ($key in $block2Env.Keys) {
        $current = [Environment]::GetEnvironmentVariable($key, 'User')
        if (-not $current) {
            if ($DryRun) { Write-Dry ("Would set User env $key=" + $block2Env[$key]) }
            else { [Environment]::SetEnvironmentVariable($key, $block2Env[$key], 'User') }
        }
    }

    # lsp-servers.json (12 servers)
    $lspPath = Join-Path $Root 'share\lsp-servers.json'
    $lspJson = @{
        schema_version = 1
        server_count = 12
        servers = @(
            @{ plugin = 'clangd-lsp@claude-plugins-official'; command = 'clangd'; args = @(); runtime = 'LLVM' },
            @{ plugin = 'gopls-lsp@claude-plugins-official'; command = 'gopls'; args = @(); runtime = 'Go' },
            @{ plugin = 'jdtls-lsp@claude-plugins-official'; command = 'jdtls'; args = @(); runtime = 'JDK 25' },
            @{ plugin = 'kotlin-lsp@claude-plugins-official'; command = 'kotlin-lsp'; args = @(); runtime = 'JetBrains Kotlin Server' },
            @{ plugin = 'lua-lsp@claude-plugins-official'; command = 'lua-language-server'; args = @(); runtime = 'LuaLS' },
            @{ plugin = 'php-lsp@claude-plugins-official'; command = 'intelephense'; args = @('--stdio'); runtime = 'PHP + npm' },
            @{ plugin = 'pyright-lsp@claude-plugins-official'; command = 'pyright-langserver'; args = @('--stdio'); runtime = 'npm' },
            @{ plugin = 'ruby-lsp@claude-plugins-official'; command = 'ruby-lsp'; args = @(); runtime = 'Ruby' },
            @{ plugin = 'rust-analyzer-lsp@claude-plugins-official'; command = 'rust-analyzer'; args = @(); runtime = 'Rust' },
            @{ plugin = 'swift-lsp@claude-plugins-official'; command = 'sourcekit-lsp'; args = @(); runtime = 'Swift (best effort)' },
            @{ plugin = 'typescript-lsp@claude-plugins-official'; command = 'typescript-language-server'; args = @('--stdio'); runtime = 'npm + nested TypeScript' },
            @{ plugin = 'shopify@claude-plugins-official'; command = 'shopify'; args = @(); runtime = 'Shopify CLI' }
        )
    }
    if (Test-Path -LiteralPath $lspPath) {
        Write-Skip ("LSP catalog already present: " + $lspPath)
        Add-Result 'lsp-servers.json' 'skip' $lspPath
    } elseif ($DryRun) {
        Write-Dry ("Would write LSP catalog with 12 servers to " + $lspPath)
        Add-Result 'lsp-servers.json' 'dry-run' $lspPath
    } else {
        Ensure-Directory (Split-Path -Parent $lspPath)
        $lspJson | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $lspPath -Encoding UTF8
        Write-Done ("Wrote " + $lspPath)
        Add-Result 'lsp-servers.json' 'installed' $lspPath
    }
}

# =============================================================================
# Block 3 - Claude Code, settings, plugins, rules
# =============================================================================
function Ensure-ClaudePluginCatalog {
    $claude = Resolve-CommandOrPath -Command 'claude.exe' -Paths @('%USERPROFILE%\.local\bin\claude.exe', (Join-Path $Root 'bin\claude.exe'))
    if ($null -eq $claude) {
        if ($DryRun) {
            Write-Dry 'Would register 3 marketplaces and install the 28-plugin catalog (12 enabled / 16 disabled)'
            Add-Result 'Claude plugin catalog' 'dry-run' '28 plugins'
        } else {
            Write-Warn 'claude CLI not available; cannot install plugin catalog'
            Add-Result 'Claude plugin catalog' 'failed' 'claude missing'
        }
        return
    }

    $catalog = @(
        'clangd-lsp@claude-plugins-official','gopls-lsp@claude-plugins-official',
        'jdtls-lsp@claude-plugins-official','kotlin-lsp@claude-plugins-official','liquid-lsp@claude-plugins-official',
        'lua-lsp@claude-plugins-official','php-lsp@claude-plugins-official','pyright-lsp@claude-plugins-official',
        'ruby-lsp@claude-plugins-official','rust-analyzer-lsp@claude-plugins-official','swift-lsp@claude-plugins-official',
        'typescript-lsp@claude-plugins-official','claude-md-management@claude-plugins-official','code-review@claude-plugins-official',
        'code-simplifier@claude-plugins-official','feature-dev@claude-plugins-official','frontend-design@claude-plugins-official',
        'github@claude-plugins-official','playwright@claude-plugins-official','security-guidance@claude-plugins-official',
        'skill-creator@claude-plugins-official','superpowers@claude-plugins-official','context7@claude-plugins-official',
        'brightdata-plugin@claude-plugins-official','stripe@claude-plugins-official','figma@claude-plugins-official',
        'firebase@firebase','utarn-skills@utarn'
    )
    $disabled = @(
        'gopls-lsp@claude-plugins-official','jdtls-lsp@claude-plugins-official','kotlin-lsp@claude-plugins-official',
        'liquid-lsp@claude-plugins-official','lua-lsp@claude-plugins-official','ruby-lsp@claude-plugins-official',
        'swift-lsp@claude-plugins-official','claude-md-management@claude-plugins-official','code-simplifier@claude-plugins-official',
        'feature-dev@claude-plugins-official','security-guidance@claude-plugins-official','skill-creator@claude-plugins-official',
        'context7@claude-plugins-official','brightdata-plugin@claude-plugins-official','stripe@claude-plugins-official',
        'figma@claude-plugins-official'
    )

    $marketplaces = @(
        @{ Name = 'claude-plugins-official'; Repo = 'anthropics/claude-plugins-official'; Commit = '4f1a475e47fb7cc0cf237586d973cc3d14b2a9c2'; Sha = '3e4f0c908f5c12ffa80750921db503e18eafd48d996f7055d25ed1da8ef26713'; Official = $true },
        @{ Name = 'utarn'; Repo = 'utarn/engineer-skills'; Commit = '5d4b54a5ad4dcf481b3981bcbb0123cfc99a21f3'; Sha = '06bf10b76d8aaaf93139968e8323adfa0c3dca972662e977b384ddb70a9cc710'; Official = $false },
        @{ Name = 'firebase'; Repo = 'firebase/skills'; Commit = 'c95b90106b8264b009bc7011eb5a407bd99c8d77'; Sha = 'ca0025a37e861b8a1135a6b011468b0f9fc38072feb97fafe307f275414d306e'; Official = $false }
    )

    $alreadyComplete = $false
    try {
        $rawList = ($null | & $claude plugin list --json 2>$null) -join "`n"
        if ($rawList) {
            $allPresent = $true
            foreach ($id in $catalog) { if ($rawList -notmatch [regex]::Escape($id)) { $allPresent = $false; break } }
            if ($allPresent) { $alreadyComplete = $true }
        }
    } catch { }
    if ($alreadyComplete) {
        Write-Skip 'Claude plugin catalog already present (28 entries)'
        Add-Result 'Claude plugin catalog' 'skip' '28 plugins'
        return
    }

    if ($DryRun) {
        Write-Dry 'Would download 3 pinned marketplace archives, register them, install 28 plugins, then disable 16'
        Add-Result 'Claude plugin catalog' 'dry-run' '28 plugins (12 enabled / 16 disabled)'
        return
    }

    $claudeEnv = @{
        CLAUDE_CONFIG_DIR = (Join-Path $Root 'data\claude')
        CLAUDE_CODE_PLUGIN_CACHE_DIR = (Join-Path $Root 'plugins')
        CLAUDE_CODE_PLUGIN_PREFER_HTTPS = '1'
    }
    $marketRoot = Join-Path $Root 'plugins\marketplaces'
    Ensure-Directory $marketRoot

    foreach ($mp in $marketplaces) {
        if ($mp.Official) { continue }
        $dest = Join-Path $marketRoot $mp.Name
        if (Test-Path -LiteralPath $dest) {
            Write-Skip ("Marketplace archive already extracted: " + $dest)
            continue
        }
        try {
            $archive = Join-Path $env:TEMP ("marketplace-" + $mp.Name + ".tar.gz")
            Invoke-DownloadFile -Uri ("https://github.com/$($mp.Repo)/archive/$($mp.Commit).tar.gz") -OutFile $archive
            $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash.ToLowerInvariant()
            if ($hash -ne $mp.Sha) { throw "SHA-256 mismatch for $($mp.Name) marketplace archive." }
            $tmp = Join-Path $env:TEMP ("marketplace-" + $mp.Name + "-extract")
            if (Test-Path -LiteralPath $tmp) { Remove-Item -Recurse -Force -LiteralPath $tmp }
            Ensure-Directory $tmp
            & tar.exe -xzf $archive -C $tmp
            if ($LASTEXITCODE -ne 0) { throw "tar extraction failed for $($mp.Name)" }
            $top = Get-ChildItem -Directory -LiteralPath $tmp | Select-Object -First 1
            if ($null -eq $top) { throw "Archive for $($mp.Name) did not contain a top-level directory." }
            Move-Item -Force -LiteralPath $top.FullName -Destination $dest
            Remove-Item -Recurse -Force -LiteralPath $tmp -ErrorAction SilentlyContinue
            Remove-Item -Force -LiteralPath $archive -ErrorAction SilentlyContinue
            Write-Done ("Extracted marketplace " + $mp.Name)
        } catch {
            Write-Warn ("Marketplace $($mp.Name) download failed: " + $_.Exception.Message)
            Add-Result ("marketplace:" + $mp.Name) 'failed' $_.Exception.Message
            return
        }
    }

    # Register marketplaces in user scope.
    try {
        $oldConfig = $env:CLAUDE_CONFIG_DIR
        $oldCache = $env:CLAUDE_CODE_PLUGIN_CACHE_DIR
        $oldHttps = $env:CLAUDE_CODE_PLUGIN_PREFER_HTTPS
        $env:CLAUDE_CONFIG_DIR = $claudeEnv.CLAUDE_CONFIG_DIR
        $env:CLAUDE_CODE_PLUGIN_CACHE_DIR = $claudeEnv.CLAUDE_CODE_PLUGIN_CACHE_DIR
        $env:CLAUDE_CODE_PLUGIN_PREFER_HTTPS = '1'
        try {
            $null | & $claude plugin marketplace add 'anthropics/claude-plugins-official' --scope user 2>$null | Out-Null
            foreach ($name in @('utarn', 'firebase')) {
                $null | & $claude plugin marketplace add (Join-Path $marketRoot $name) --scope user 2>$null | Out-Null
            }
            foreach ($id in $catalog) {
                $result = ($null | & $claude plugin install $id --scope user -y --json 2>$null) -join "`n"
                if ($LASTEXITCODE -ne 0 -or $result -notmatch '"outcome"\s*:\s*"ok"') {
                    Write-Warn ("Plugin install failed: " + $id)
                }
            }
            foreach ($id in $disabled) {
                $null | & $claude plugin disable $id --scope user 2>$null | Out-Null
            }
        } finally {
            if ($null -eq $oldConfig) { Remove-Item Env:CLAUDE_CONFIG_DIR -ErrorAction SilentlyContinue } else { $env:CLAUDE_CONFIG_DIR = $oldConfig }
            if ($null -eq $oldCache) { Remove-Item Env:CLAUDE_CODE_PLUGIN_CACHE_DIR -ErrorAction SilentlyContinue } else { $env:CLAUDE_CODE_PLUGIN_CACHE_DIR = $oldCache }
            if ($null -eq $oldHttps) { Remove-Item Env:CLAUDE_CODE_PLUGIN_PREFER_HTTPS -ErrorAction SilentlyContinue } else { $env:CLAUDE_CODE_PLUGIN_PREFER_HTTPS = $oldHttps }
        }
        Write-Done 'Claude plugin catalog installed and trimmed to 12 enabled / 16 disabled'
        Add-Result 'Claude plugin catalog' 'installed' '28 plugins'
    } catch {
        Write-Warn ("Plugin catalog install failed: " + $_.Exception.Message)
        Add-Result 'Claude plugin catalog' 'failed' $_.Exception.Message
    }
}

function Invoke-Block3 {
    Write-Section 'Block 3 - Claude Code, settings, plugins, and rules'

    $claude = Resolve-CommandOrPath -Command 'claude.exe' -Paths @('%USERPROFILE%\.local\bin\claude.exe', (Join-Path $Root 'bin\claude.exe'))
    if ($null -ne $claude) {
        Write-Skip ("Claude Code CLI already present ($claude)")
        Add-Result 'Claude Code CLI' 'skip' $claude
    } elseif ($DryRun) {
        Write-Dry 'Would install latest Claude Code CLI via https://claude.ai/install.ps1'
        Add-Result 'Claude Code CLI' 'dry-run' 'claude.ai/install.ps1'
    } else {
        Write-Info 'Installing Claude Code CLI via https://claude.ai/install.ps1 ...'
        Invoke-Expression ((Invoke-WebRequest -UseBasicParsing -Uri 'https://claude.ai/install.ps1').Content)
        Add-Result 'Claude Code CLI' 'installed' 'claude.ai/install.ps1'
        Update-HCPathFromRegistry
    }

    $claudeEnv = @{
        CLAUDE_CONFIG_DIR = (Join-Path $Root 'data\claude')
        CLAUDE_CODE_GIT_BASH_PATH = 'C:\Program Files\Git\bin\bash.exe'
        DISABLE_AUTOUPDATER = '1'
        DISABLE_UPDATES = '1'
        CLAUDE_CODE_PLUGIN_PREFER_HTTPS = '1'
        CLAUDE_CODE_PLUGIN_CACHE_DIR = (Join-Path $Root 'plugins')
    }
    foreach ($key in $claudeEnv.Keys) {
        $current = [Environment]::GetEnvironmentVariable($key, 'User')
        if (-not $current) {
            if ($DryRun) { Write-Dry ("Would set User env $key=" + $claudeEnv[$key]) }
            else { [Environment]::SetEnvironmentVariable($key, $claudeEnv[$key], 'User') }
        }
    }
    Ensure-Directory (Join-Path $Root 'data\claude')
    Ensure-Directory (Join-Path $Root 'plugins')

    # Antigravity CLI (agy) + mirror Claude Code skills/plugins/rules
    $agy = Resolve-CommandOrPath -Command 'agy.exe' -Paths @('%LOCALAPPDATA%\agy\bin\agy.exe')
    if ($null -eq $agy) {
        if ($DryRun) {
            Write-Dry "Would install Antigravity CLI via 'https://antigravity.google/cli/install.ps1' and sync Claude skills/plugins."
            Add-Result 'Antigravity CLI' 'dry-run' 'antigravity.google/cli/install.ps1'
        } else {
            try {
                $ps = Resolve-CommandOrPath -Command 'pwsh.exe' -Paths @('C:\Program Files\PowerShell\7\pwsh.exe')
                if (-not $ps) { $ps = Resolve-CommandOrPath -Command 'powershell.exe' }
                if ($ps) {
                    & $ps -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "irm 'https://antigravity.google/cli/install.ps1' | iex"
                    if ($LASTEXITCODE -eq 0) { Write-Done 'Installed Antigravity CLI'; Add-Result 'Antigravity CLI' 'installed' 'agy' }
                    else { Write-Warn ("Antigravity CLI installer exit " + $LASTEXITCODE); Add-Result 'Antigravity CLI' 'failed' 'install failed' }
                }
            } catch { Write-Warn ("Antigravity CLI install failed: " + $_.Exception.Message); Add-Result 'Antigravity CLI' 'failed' $_.Exception.Message }
            Update-HCPathFromRegistry
            $agy = Resolve-CommandOrPath -Command 'agy.exe' -Paths @('%LOCALAPPDATA%\agy\bin\agy.exe')
        }
    } else {
        Write-Skip ("Antigravity CLI already present ($agy)")
        Add-Result 'Antigravity CLI' 'skip' $agy
    }
    if (-not $DryRun) {
        $claudeSkills = Join-Path $env:USERPROFILE '.claude\skills'
        $agySkills = Join-Path $env:USERPROFILE '.gemini\config\skills'
        if (Test-Path -LiteralPath $claudeSkills) {
            Ensure-Directory $agySkills
            foreach ($skillDir in Get-ChildItem -Directory -LiteralPath $claudeSkills) {
                $destSkill = Join-Path $agySkills $skillDir.Name
                if (-not (Test-Path -LiteralPath $destSkill)) {
                    Copy-Item -Recurse -Force -LiteralPath $skillDir.FullName -Destination $destSkill
                    Write-Done ("Synced Claude skill to Antigravity: " + $skillDir.Name)
                }
            }
        }
        $claudeRules = Join-Path $env:USERPROFILE '.claude\rules'
        $agyRules = Join-Path $env:USERPROFILE '.gemini\config\rules'
        if (Test-Path -LiteralPath $claudeRules) {
            Ensure-Directory $agyRules
            foreach ($ruleFile in Get-ChildItem -File -LiteralPath $claudeRules -Filter '*.md') {
                $destRule = Join-Path $agyRules $ruleFile.Name
                if (-not (Test-Path -LiteralPath $destRule)) {
                    $content = Get-Content -LiteralPath $ruleFile.FullName -Raw
                    if (-not $content.TrimStart().StartsWith('---')) {
                        $content = "---`r`ntrigger: always_on`r`ndescription: `"Imported from Claude Code rule $($ruleFile.Name)`"`r`n---`r`n`r`n" + $content
                    }
                    Set-Content -LiteralPath $destRule -Value $content -Encoding UTF8
                    Write-Done ("Synced Claude rule to Antigravity: " + $ruleFile.Name)
                }
            }
        }
        if ($agy -and (Test-Path -LiteralPath (Join-Path $env:USERPROFILE '.claude\plugins'))) {
            & $agy plugin import claude --force
            if ($LASTEXITCODE -eq 0) { Write-Done 'Imported Claude Code plugins into Antigravity' }
            else { Write-Warn ("agy plugin import failed (exit $LASTEXITCODE)") }
        }
    }

    if ($SkipSettings) {
        Write-Info 'Block 3 settings/plugins/rules skipped (-SkipSettings).'
        Add-Result 'Claude settings/plugins/rules' 'skip' '-SkipSettings'
        return
    }

    # Settings template: OpenRouter endpoint, DeepSeek 1214 model, token supplied via env/prompt only.
    $settingsPath = Join-Path $Root 'data\claude\settings.json'
    $existingHasToken = $false
    if (Test-Path -LiteralPath $settingsPath) {
        try {
            $existingSettings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
            $existingToken = [string]$existingSettings.env.ANTHROPIC_AUTH_TOKEN
            if ($existingToken -and $existingToken -ne '[PLACEHOLDER]' -and $existingToken.Length -ge 8 -and -not $ResetKey) {
                $existingHasToken = $true
            }
        } catch { }
    }
    if ($existingHasToken) {
        Write-Skip ("Preserving existing Claude settings: " + $settingsPath)
        Add-Result 'Claude settings.json' 'skip' $settingsPath
    } elseif ($DryRun) {
        Write-Dry ("Would write Claude settings at " + $settingsPath + " with base URL " + $AnthropicBaseUrl)
        Add-Result 'Claude settings.json' 'dry-run' $settingsPath
    } else {
        $token = [Environment]::GetEnvironmentVariable('HOLYCLAUDER_ANTHROPIC_AUTH_TOKEN', 'Process')
        if (-not $token) { $token = $env:HOLYCLAUDER_ANTHROPIC_AUTH_TOKEN }
        if (-not $token) {
            try {
                $secure = Read-Host -AsSecureString 'Enter Anthropic-compatible API token (hidden; leave blank to skip writing settings)'
                if ($secure -and $secure.Length -gt 0) {
                    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
                    try { $token = [Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
                }
            } catch { }
        }
        if (-not $token -or $token.Length -lt 8 -or $token -eq '[PLACEHOLDER]') {
            Write-Warn 'No usable API token provided; skipping settings.json (no secret written).'
            Add-Result 'Claude settings.json' 'skip' 'no token'
        } else {
            $settings = @{
                env = @{
                    ANTHROPIC_AUTH_TOKEN = $token
                    ANTHROPIC_BASE_URL = $AnthropicBaseUrl
                    ANTHROPIC_DEFAULT_HAIKU_MODEL = $HaikuModel
                    ANTHROPIC_DEFAULT_SONNET_MODEL = $SonnetModel
                    ANTHROPIC_DEFAULT_OPUS_MODEL = $OpusModel
                    CLAUDE_CODE_SUBAGENT_MODEL = $SubagentModel
                    CLAUDE_CODE_DISABLE_UNKNOWN_MODEL_WINDOW_ENFORCEMENT = '1'
                }
                permissions = @{ deny = @('EnterPlanMode','ExitPlanMode','DesignSync','NotebookEdit','SendMessage','PushNotification','RemoteTrigger','ReportFindings','ScheduleWakeup','AskUserQuestion','CronCreate','CronDelete','CronList') }
                model = $PrimaryModel
                disableClaudeAiConnectors = $true
                disableBundledSkills = $true
                disableRemoteControl = $true
                disableWorkflows = $true
                disableArtifact = $true
                alwaysThinkingEnabled = $true
                effortLevel = 'high'
                tui = 'default'
                skipDangerousModePermissionPrompt = $true
                theme = 'dark-daltonized'
                autoCompactEnabled = $true
                enabledPlugins = @{
                    'clangd-lsp@claude-plugins-official' = $true
                    'claude-md-management@claude-plugins-official' = $false
                    'code-review@claude-plugins-official' = $true
                    'code-simplifier@claude-plugins-official' = $false
                    'feature-dev@claude-plugins-official' = $false
                    'frontend-design@claude-plugins-official' = $true
                    'github@claude-plugins-official' = $true
                    'gopls-lsp@claude-plugins-official' = $false
                    'jdtls-lsp@claude-plugins-official' = $false
                    'kotlin-lsp@claude-plugins-official' = $false
                    'liquid-lsp@claude-plugins-official' = $false
                    'lua-lsp@claude-plugins-official' = $false
                    'php-lsp@claude-plugins-official' = $true
                    'playwright@claude-plugins-official' = $true
                    'pyright-lsp@claude-plugins-official' = $true
                    'ruby-lsp@claude-plugins-official' = $false
                    'rust-analyzer-lsp@claude-plugins-official' = $true
                    'security-guidance@claude-plugins-official' = $false
                    'skill-creator@claude-plugins-official' = $false
                    'superpowers@claude-plugins-official' = $true
                    'swift-lsp@claude-plugins-official' = $false
                    'typescript-lsp@claude-plugins-official' = $true
                    'utarn-skills@utarn' = $true
                    'firebase@firebase' = $true
                    'context7@claude-plugins-official' = $false
                    'brightdata-plugin@claude-plugins-official' = $false
                    'stripe@claude-plugins-official' = $false
                    'figma@claude-plugins-official' = $false
                }
                extraKnownMarketplaces = @{
                    'claude-plugins-official' = @{ source = @{ source = 'github'; repo = 'anthropics/claude-plugins-official' }; autoUpdate = $false }
                    'utarn' = @{ source = @{ source = 'directory'; path = (Join-Path $Root 'plugins\marketplaces\utarn') }; autoUpdate = $false }
                    'firebase' = @{ source = @{ source = 'directory'; path = (Join-Path $Root 'plugins\marketplaces\firebase') }; autoUpdate = $false }
                }
                modelSettings = @{ 'deepseek/deepseek-v4.1-flash-1214' = @{ effortLevel = 'high' } }
            }
            Ensure-Directory (Split-Path -Parent $settingsPath)
            $tmp = $settingsPath + '.tmp'
            $settings | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $tmp -Encoding UTF8
            Move-Item -Force $tmp $settingsPath
            try {
                $acl = @("$env:USERNAME:(OI)(CI)F", 'SYSTEM:(OI)(CI)F', 'Administrators:(OI)(CI)F')
                icacls $settingsPath /inheritance:r /grant:r $acl | Out-Null
            } catch { Write-Warn 'Could not restrict settings.json ACL.' }
            Write-Done ("Wrote " + $settingsPath)
            Add-Result 'Claude settings.json' 'installed' $settingsPath
        }
    }

    Ensure-ClaudePluginCatalog

    # Managed operating rules
    $managedPath = 'C:\Program Files\ClaudeCode\CLAUDE.md'
    if (Test-Path -LiteralPath $managedPath) {
        Write-Skip ("Managed CLAUDE.md already present: " + $managedPath)
        Add-Result 'Managed CLAUDE.md' 'skip' $managedPath
    } elseif ($DryRun) {
        Write-Dry ("Would write managed CLAUDE.md to " + $managedPath)
        Add-Result 'Managed CLAUDE.md' 'dry-run' $managedPath
    } else {
        Ensure-Directory (Split-Path -Parent $managedPath)
        $managed = @'
<!-- managed-by: holyclauder -->
# HolyClauder operating rules

These organization-wide rules apply to every project in
`C:\holyclauder\workspace`. A project's own `CLAUDE.md` takes precedence when it
is more specific. Do not edit this file; it is managed by the HolyClauder setup.

## Companion PostgreSQL

Prefer the native PostgreSQL 19 service on `localhost:5432` for application data.
Use the `DATABASE_URL` and `PG*` environment variables provided by the
installation. Do not start a second database unless the task explicitly requires
a different engine or an isolated instance.

## Local dev-server ports

Run local dev servers on the ports listed in `HOLYCLAUDER_PUBLISHED_PORTS` unless
that variable is explicitly empty. Bind dev servers to `127.0.0.1` / `localhost`,
never `0.0.0.0`, and do not open firewall ports casually. Open apps at
`http://127.0.0.1:<port>/`. Do not require Docker port publishing.

## Deployment

Every app created in `C:\holyclauder\workspace` ships with a native PowerShell
launcher (`run.ps1`) supporting start, stop, restart, and list, uses the
companion PostgreSQL on `localhost:5432` for persistence, and runs on a port from
`HOLYCLAUDER_PUBLISHED_PORTS`. Keep the README and run instructions current, and
do not leave a deployment dependent on an undocumented manual step.

## Checkpoints

Initialize a project with `hc-checkpoint init` and save named checkpoints with
`hc-checkpoint save` (alias `checkpoint`) before risky edits. Use the
non-destructive `hc-checkpoint undo` (alias `undo`) and `hc-checkpoint redo` to
recover. Never commit `.env`, `.env*.local`, `*.pem`, or `*.key`; the checkpoint
secret guardrail must keep them out of Git.
'@
        Set-Content -LiteralPath $managedPath -Value $managed -Encoding UTF8
        Write-Done ("Wrote " + $managedPath)
        Add-Result 'Managed CLAUDE.md' 'installed' $managedPath
    }

    # hc-checkpoint standalone
    $hcDir = Join-Path $Root 'tools\hc-checkpoint'
    if (Test-Path -LiteralPath (Join-Path $hcDir 'hc-checkpoint.py')) {
        Write-Skip ("hc-checkpoint already present: " + $hcDir)
        Add-Result 'hc-checkpoint' 'skip' $hcDir
    } elseif ($DryRun) {
        Write-Dry ("Would copy hc-checkpoint from cloned repo to " + $hcDir)
        Add-Result 'hc-checkpoint' 'dry-run' $hcDir
    } else {
        $srcHc = Join-Path $Root 'src\scripts\hc-checkpoint'
        $srcCheckpoints = Join-Path $Root 'src\scripts\holyclauder_router\checkpoints.py'
        if ((Test-Path -LiteralPath $srcHc) -and (Test-Path -LiteralPath $srcCheckpoints)) {
            Ensure-Directory $hcDir
            Copy-Item -Force -LiteralPath $srcHc -Destination (Join-Path $hcDir 'hc-checkpoint.py')
            Copy-Item -Force -LiteralPath $srcCheckpoints -Destination (Join-Path $hcDir 'checkpoints.py')
            $hcPy = Join-Path $hcDir 'hc-checkpoint.py'
            (Get-Content -LiteralPath $hcPy -Raw).Replace('from holyclauder_router.checkpoints import (', 'from checkpoints import (') | Set-Content -LiteralPath $hcPy -Encoding UTF8
            $py = Get-PythonExe
            if ($py) {
                Ensure-Shim (Join-Path $Root 'bin\hc-checkpoint.cmd') ("@ `"" + $py + "`" `"" + $hcPy + "`" %*")
            }
            Write-Done 'Installed hc-checkpoint'
            Add-Result 'hc-checkpoint' 'installed' $hcDir
        } else {
            Write-Warn 'Cloned repo lacks hc-checkpoint sources; skipped.'
            Add-Result 'hc-checkpoint' 'skipped' 'sources missing'
        }
    }

    # PowerShell profile functions (both PowerShell 7 and Windows PowerShell 5.1)
    foreach ($docs in @((Join-Path $env:USERPROFILE 'Documents\PowerShell\profile.ps1'), (Join-Path $env:USERPROFILE 'Documents\WindowsPowerShell\profile.ps1'))) {
        if (Test-Path -LiteralPath $docs) {
            $raw = Get-Content -LiteralPath $docs -Raw
            if ($raw -match 'function global:checkpoint') {
                Write-Skip ("Profile already has helper functions: " + $docs)
                continue
            }
        }
        if ($DryRun) {
            Write-Dry ("Would add claudey/ccc/checkpoint/undo functions to " + $docs)
            continue
        }
        Ensure-Directory (Split-Path -Parent $docs)
        $block = @'

function global:claudey { claude --dangerously-skip-permissions @args }
function global:ccc { claude --dangerously-skip-permissions @args }
function global:checkpoint { hc-checkpoint save @args }
function global:undo { hc-checkpoint undo @args }
'@
        Add-Content -LiteralPath $docs -Value $block -Encoding UTF8
        Write-Done ("Added helper functions to " + $docs)
    }
    Add-Result 'PowerShell profile functions' 'installed' 'profile.ps1'
}


function Invoke-ShellCustomization {
    Write-Section 'Shell customization - Cascadia Code Nerd Font & Oh My Posh M365Princess'

    $fontDir = Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Fonts'
    $fontRegular = Join-Path $fontDir 'CaskaydiaCoveNerdFont-Regular.ttf'
    if (Test-Path -LiteralPath $fontRegular) {
        Write-Skip ("Cascadia Code Nerd Font already installed: " + $fontRegular)
        Add-Result 'Cascadia Code Nerd Font' 'skip' $fontRegular
    } elseif ($DryRun) {
        Write-Dry 'Would download latest CascadiaCode.zip from Nerd Fonts and install CaskaydiaCove NF per-user.'
        Add-Result 'Cascadia Code Nerd Font' 'dry-run' 'Nerd Fonts CascadiaCode.zip'
    } else {
        try {
            $release = Get-HttpString -Uri 'https://api.github.com/repos/ryanoasis/nerd-fonts/releases/latest' | ConvertFrom-Json
            $asset = $null
            foreach ($a in $release.assets) { if ($a.name -eq 'CascadiaCode.zip') { $asset = $a; break } }
            if (-not $asset) { throw 'CascadiaCode.zip asset not found in latest Nerd Fonts release.' }
            $zip = Join-Path $env:TEMP 'CascadiaCode.zip'
            Invoke-DownloadFile -Uri $asset.browser_download_url -OutFile $zip
            $extract = Join-Path $env:TEMP ('nerd-font-' + [guid]::NewGuid().ToString('N'))
            Ensure-Directory $extract
            Expand-Archive -Force -LiteralPath $zip -DestinationPath $extract
            Ensure-Directory $fontDir
            $regPath = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Fonts'
            if (-not (Test-Path $regPath)) { New-Item -Path $regPath -Force | Out-Null }
            $count = 0
            foreach ($ttf in Get-ChildItem -Recurse -Filter '*.ttf' -LiteralPath $extract) {
                $dest = Join-Path $fontDir $ttf.Name
                Copy-Item -Force -LiteralPath $ttf.FullName -Destination $dest
                $stem = [IO.Path]::GetFileNameWithoutExtension($ttf.Name)
                $variant = 'CaskaydiaCove NF'
                if ($stem -like 'CaskaydiaCoveNerdFontMono-*') { $variant = 'CaskaydiaCove NFM' }
                elseif ($stem -like 'CaskaydiaCoveNerdFontPropo-*') { $variant = 'CaskaydiaCove NFP' }
                $style = $stem.Substring($stem.IndexOf('-') + 1).Replace('Italic', ' Italic').Trim()
                $label = ($variant + ' ' + $style + ' (TrueType)')
                New-ItemProperty -Path $regPath -Name $label -Value $dest -PropertyType String -Force | Out-Null
                $count++
            }
            Remove-Item -Recurse -Force -LiteralPath $extract -ErrorAction SilentlyContinue
            Remove-Item -Force -LiteralPath $zip -ErrorAction SilentlyContinue
            Write-Done ("Installed Cascadia Code Nerd Font (" + $count + " files)")
            Add-Result 'Cascadia Code Nerd Font' 'installed' ("$count files")
        } catch {
            Write-Warn ("Nerd Font install failed: " + $_.Exception.Message)
            Add-Result 'Cascadia Code Nerd Font' 'failed' $_.Exception.Message
        }
    }

    $omp = Resolve-CommandOrPath -Command 'oh-my-posh.exe' -Paths @('%LOCALAPPDATA%\Programs\oh-my-posh\bin\oh-my-posh.exe', '%LOCALAPPDATA%\Microsoft\WindowsApps\oh-my-posh.exe')
    if ($null -eq $omp) {
        if ($DryRun) {
            Write-Dry 'Would install Oh My Posh via winget JanDeDobbeleer.OhMyPosh.'
            Add-Result 'Oh My Posh' 'dry-run' 'winget:JanDeDobbeleer.OhMyPosh'
        } else {
            Ensure-WingetPackage -Name 'Oh My Posh' -Id 'JanDeDobbeleer.OhMyPosh' -Command 'oh-my-posh.exe' -Paths @('%LOCALAPPDATA%\Programs\oh-my-posh\bin\oh-my-posh.exe', '%LOCALAPPDATA%\Microsoft\WindowsApps\oh-my-posh.exe')
            Update-HCPathFromRegistry
        }
    } else {
        Write-Skip ("Oh My Posh already present ($omp)")
        Add-Result 'Oh My Posh' 'skip' $omp
    }

    $themePath = Join-Path $env:USERPROFILE '.config\oh-my-posh\M365Princess.omp.json'
    $themeValid = $false
    if (Test-Path -LiteralPath $themePath) {
        try { Get-Content -LiteralPath $themePath -Raw | ConvertFrom-Json | Out-Null; $themeValid = $true } catch { $themeValid = $false }
    }
    if ($themeValid) {
        Write-Skip ("Oh My Posh theme already present: " + $themePath)
        Add-Result 'Oh My Posh theme' 'skip' $themePath
    } elseif ($DryRun) {
        Write-Dry ("Would download M365Princess theme to " + $themePath)
        Add-Result 'Oh My Posh theme' 'dry-run' $themePath
    } else {
        try {
            $themeJson = Get-HttpString -Uri 'https://raw.githubusercontent.com/JanDeDobbeleer/oh-my-posh/main/themes/M365Princess.omp.json'
            $themeJson | ConvertFrom-Json | Out-Null
            Ensure-Directory (Split-Path -Parent $themePath)
            Set-Content -LiteralPath $themePath -Value $themeJson -Encoding UTF8
            Write-Done ("Downloaded M365Princess theme: " + $themePath)
            Add-Result 'Oh My Posh theme' 'installed' $themePath
        } catch {
            Write-Warn ("Theme download failed: " + $_.Exception.Message)
            Add-Result 'Oh My Posh theme' 'failed' $_.Exception.Message
        }
    }

    $initLine = 'oh-my-posh init pwsh --config "$HOME\.config\oh-my-posh\M365Princess.omp.json" | Invoke-Expression'
    foreach ($profilePath in @((Join-Path $env:USERPROFILE 'Documents\PowerShell\Microsoft.PowerShell_profile.ps1'), (Join-Path $env:USERPROFILE 'Documents\WindowsPowerShell\Microsoft.PowerShell_profile.ps1'))) {
        $content = if (Test-Path -LiteralPath $profilePath) { [IO.File]::ReadAllText($profilePath) } else { '' }
        if ($content -match 'oh-my-posh\s+init' -and $content -match 'M365Princess') {
            continue
        }
        if ($DryRun) {
            Write-Dry ("Would configure Oh My Posh M365Princess in " + $profilePath)
            continue
        }
        if ($content -match '(?m)^\s*oh-my-posh\s+init\s+(?:pwsh|powershell)\b.*$') {
            $content = [regex]::Replace($content, '(?m)^\s*oh-my-posh\s+init\s+(?:pwsh|powershell)\b.*$', $initLine)
        } else {
            if ($content -and -not $content.EndsWith("`n")) { $content += "`r`n" }
            if ($content) { $content += "`r`n" }
            $content += "# Oh My Posh`r`n$initLine`r`n"
        }
        Ensure-Directory (Split-Path -Parent $profilePath)
        [IO.File]::WriteAllText($profilePath, $content, (New-Object System.Text.UTF8Encoding($false)))
        Write-Done ("Configured M365Princess in " + $profilePath)
    }

    $face = 'CaskaydiaCove NF'
    $wtPaths = @(
        (Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json'),
        (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows Terminal\settings.json')
    )
    foreach ($wtPath in $wtPaths) {
        if (-not (Test-Path -LiteralPath $wtPath)) { continue }
        try {
            $wt = Get-Content -LiteralPath $wtPath -Raw | ConvertFrom-Json
            $changed = $false
            if ($wt.profiles -and $wt.profiles.defaults) {
                if (-not $wt.profiles.defaults.font) { $wt.profiles.defaults | Add-Member -NotePropertyName font -NotePropertyValue ([pscustomobject]@{}) -Force }
                if ($wt.profiles.defaults.font.face -ne $face) { $wt.profiles.defaults.font | Add-Member -NotePropertyName face -NotePropertyValue $face -Force; $changed = $true }
            }
            if ($wt.profiles -and $wt.profiles.list) {
                foreach ($pr in $wt.profiles.list) {
                    $isPs = ($pr.guid -in @('{61c54bbd-c2c6-5271-96e7-009a87ff44bf}','{574e775e-4f2a-5b96-ac1e-a2962a402336}')) -or ($pr.source -eq 'Windows.Terminal.PowershellCore') -or ($pr.commandline -match 'powershell\.exe|pwsh')
                    if ($isPs) {
                        if (-not $pr.font) { $pr | Add-Member -NotePropertyName font -NotePropertyValue ([pscustomobject]@{}) -Force }
                        if ($pr.font.face -ne $face) { $pr.font | Add-Member -NotePropertyName face -NotePropertyValue $face -Force; $changed = $true }
                    }
                }
            }
            if ($changed) {
                if ($DryRun) { Write-Dry ("Would set Windows Terminal font face to $face in " + $wtPath) }
                else { $wt | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $wtPath -Encoding UTF8; Write-Done ("Set Windows Terminal font face to $face in " + $wtPath) }
            }
        } catch { Write-Warn ("Windows Terminal settings update failed: " + $_.Exception.Message) }
    }
}

# =============================================================================
# Block 4 - PostgreSQL and pgAdmin
# =============================================================================
function Invoke-Block4 {
    Write-Section 'Block 4 - PostgreSQL and pgAdmin'

    $psql = Resolve-CommandOrPath -Command 'psql.exe' -Paths @((Join-Path $Root 'tools\postgresql\bin\psql.exe'), 'C:\Program Files\PostgreSQL\19\bin\psql.exe')
    if ($null -ne $psql) {
        Write-Skip ("PostgreSQL already present ($psql)")
        Add-Result 'PostgreSQL' 'skip' $psql
    } elseif ($DryRun) {
        Write-Dry ("Would install PostgreSQL " + $PostgresVersion + " to C:\PostgreSQL\$($PostgresVersion.Split('.')[0]), configure service, role/database holyclauder, .env and env vars")
        Add-Result 'PostgreSQL' 'dry-run' $PostgresVersion
    } else {
        Write-Warn 'PostgreSQL installer is interactive/version-specific; verify the silent flags on your machine.'
        try {
            $pgUrl = "https://get.enterprisedb.com/postgresql/postgresql-$PostgresVersion-4-windows-x64.exe"
            $pgInstaller = Join-Path $env:TEMP "postgresql-$PostgresVersion-windows-x64.exe"
            Invoke-DownloadFile -Uri $pgUrl -OutFile $pgInstaller
            try {
                $shaText = Get-HttpString -Uri ($pgUrl + '.sha256')
                $expected = ($shaText.Trim() -split '\s+')[0].ToLowerInvariant()
                $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $pgInstaller).Hash.ToLowerInvariant()
                if ($expected -and $expected -ne $actual) { throw "PostgreSQL installer SHA-256 mismatch ($actual)." }
            } catch { Write-Warn ("PostgreSQL checksum verification skipped/failed: " + $_.Exception.Message) }
            $bytes = New-Object byte[] 24
            [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
            $pgPassword = (($bytes | ForEach-Object { $_.ToString('x2') }) -join '')
            $major = $PostgresVersion.Split('.')[0]
            $prefix = "C:\PostgreSQL\$major"
            $pgArgs = @(
                '--mode', 'unattended', '--unattendedmodeui', 'none',
                '--superpassword', $pgPassword, '--servicename', "postgresql-x64-$major",
                '--serviceaccount', 'postgres', '--servicepassword', $pgPassword,
                '--serverport', '5432', '--prefix', $prefix, '--datadir', (Join-Path $prefix 'data'),
                '--enable-components', 'server,commandlinetools', '--disable-components', 'stackbuilder,pgAdmin'
            )
            $p = Start-Process -FilePath $pgInstaller -ArgumentList $pgArgs -Wait -PassThru
            Remove-Item -Force -LiteralPath $pgInstaller -ErrorAction SilentlyContinue
            if ($p.ExitCode -ne 0) { throw "PostgreSQL installer exit $($p.ExitCode)" }
            Add-HCPathEntry -PathValue (Join-Path $prefix 'bin') -Scope 'Machine'
            Add-Result 'PostgreSQL' 'installed' $PostgresVersion

            # Companion role, database, .env, env vars, libpq.pc
            $psqlExe = Join-Path $prefix 'bin\psql.exe'
            if (Test-Path -LiteralPath $psqlExe) {
                $env:PGPASSWORD = $pgPassword
                try {
                    $sql = "DO `$`$ BEGIN IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'holyclauder') THEN CREATE ROLE holyclauder LOGIN SUPERUSER PASSWORD '$pgPassword'; ELSE ALTER ROLE holyclauder PASSWORD '$pgPassword'; END IF; END `$`$;"
                    & $psqlExe -U postgres -h localhost -p 5432 -v ON_ERROR_STOP=1 -c $sql | Out-Null
                    & $psqlExe -U postgres -h localhost -p 5432 -tc "SELECT 1 FROM pg_database WHERE datname = 'holyclauder'" | Out-Null
                    if ($LASTEXITCODE -eq 0) {
                        $exists = (& $psqlExe -U postgres -h localhost -p 5432 -tAc "SELECT 1 FROM pg_database WHERE datname = 'holyclauder'").Trim()
                        if ($exists -ne '1') { & $psqlExe -U postgres -h localhost -p 5432 -c "CREATE DATABASE holyclauder OWNER holyclauder;" | Out-Null }
                    }
                } finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }
            }
            $envPath = Join-Path $Root '.env'
            $envContent = @(
                'POSTGRES_USER=holyclauder',
                "POSTGRES_PASSWORD=$pgPassword",
                'POSTGRES_DB=holyclauder',
                "HOLYCLAUDER_WORKSPACE=$(Join-Path $Root 'workspace')",
                'HOLYCLAUDER_PUBLISHED_PORTS=3000,5173,5174,5175,4321,4322,4323,4173,4174,4175,8000,8001,8002'
            ) -join "`r`n"
            Set-Content -LiteralPath $envPath -Value ($envContent + "`r`n") -Encoding ASCII
            try { icacls $envPath /inheritance:r /grant:r "$env:USERNAME:F", 'SYSTEM:F', 'Administrators:F' | Out-Null } catch { }
            $pgEnv = @{
                PGHOST = 'localhost'; PGPORT = '5432'; PGUSER = 'holyclauder'
                PGPASSWORD = $pgPassword; PGDATABASE = 'holyclauder'
                DATABASE_URL = "postgresql://holyclauder:$pgPassword@localhost:5432/holyclauder"
            }
            foreach ($k in $pgEnv.Keys) { [Environment]::SetEnvironmentVariable($k, $pgEnv[$k], 'User') }
            $pcPath = Join-Path $Root 'tools\pkgconfig\libpq.pc'
            Ensure-Directory (Split-Path -Parent $pcPath)
            $pc = @"
prefix=C:/PostgreSQL/$major
includedir=`${prefix}/include
libdir=`${prefix}/lib

Name: libpq
Description: PostgreSQL libpq library
Version: $PostgresVersion
Libs: -L`${libdir} -lpq
Cflags: -I`${includedir}
"@
            Set-Content -LiteralPath $pcPath -Value $pc -Encoding ASCII
            Add-Result 'PostgreSQL configuration' 'installed' $envPath
        } catch {
            Write-Warn ("PostgreSQL install failed: " + $_.Exception.Message)
            Add-Result 'PostgreSQL' 'failed' $_.Exception.Message
        }
    }

    $pgAdmin = Resolve-CommandOrPath -Command 'pgAdmin4.exe' -Paths @('C:\Program Files\pgAdmin 4\v9\runtime\pgAdmin4.exe')
    if ($null -ne $pgAdmin) {
        Write-Skip ("pgAdmin 4 already present ($pgAdmin)")
        Add-Result 'pgAdmin 4' 'skip' $pgAdmin
    } elseif ($DryRun) {
        Write-Dry ("Would install pgAdmin 4 latest via winget PostgreSQL.pgAdmin (or official $PgAdminVersion installer) and preconfigure servers.json/pgpass.conf")
        Add-Result 'pgAdmin 4' 'dry-run' "pgAdmin $PgAdminVersion"
    } else {
        Ensure-WingetPackage -Name 'pgAdmin 4' -Id 'PostgreSQL.pgAdmin' -Command 'pgAdmin4.exe' -Paths @('C:\Program Files\pgAdmin 4\v9\runtime\pgAdmin4.exe')
        $pgAdminDir = Join-Path $env:APPDATA 'pgAdmin'
        Ensure-Directory $pgAdminDir
        $serversJson = @{
            Servers = @{ '1' = @{ Name = 'HolyClauder'; Group = 'Servers'; Host = 'localhost'; Port = 5432; MaintenanceDB = 'holyclauder'; Username = 'holyclauder'; ConnectionParameters = @{ sslmode = 'prefer'; connect_timeout = 10; passfile = '.pgpass' } } }
        }
        $serversJson | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $pgAdminDir 'servers.json') -Encoding UTF8
        $pgPassDir = Join-Path $env:APPDATA 'postgresql'
        Ensure-Directory $pgPassDir
        $existingPgPass = Join-Path $pgPassDir 'pgpass.conf'
        if (-not (Test-Path -LiteralPath $existingPgPass)) {
            $envPw = [Environment]::GetEnvironmentVariable('PGPASSWORD', 'User')
            if ($envPw) {
                Set-Content -LiteralPath $existingPgPass -Value "localhost:5432:holyclauder:holyclauder:$envPw" -Encoding ASCII
                try { icacls $existingPgPass /inheritance:r /grant:r "$env:USERNAME:F", 'SYSTEM:F', 'Administrators:F' | Out-Null } catch { }
            }
        }
        Add-Result 'pgAdmin 4 configuration' 'installed' $pgAdminDir
    }
}

# =============================================================================
# Main
# =============================================================================
Write-Section 'Static Windows Toolchain Installer'
Write-Info ("Root: " + $Root)
Write-Info ("Mode: " + $(if ($DryRun) { 'DRY-RUN (no changes will be made)' } else { 'LIVE' }))
if ($SkipSettings) { Write-Info 'Settings/config steps are skipped (-SkipSettings).' }

try {
    Update-HCPathFromRegistry
    Invoke-Block1
    Invoke-Block2
    Invoke-ShellCustomization
    Invoke-Block3
    Invoke-Block4
} catch {
    Write-Warn ("Fatal installer error: " + $_.Exception.Message)
}

Write-Section 'Summary'
foreach ($r in $script:Results) {
    Write-Host ("{0,-42} {1,-10} {2}" -f $r.Name, $r.Status, $r.Detail)
}
if ($script:Warnings.Count -gt 0) {
    Write-Host ''
    Write-Host ("[warn] Completed with " + $script:Warnings.Count + " warning(s):") -ForegroundColor Yellow
    foreach ($w in $script:Warnings) { Write-Host ("  - " + $w) }
}
if ($DryRun) {
    Write-Host ''
    Write-Done 'Dry-run complete; no changes were made.'
} else {
    Write-Host ''
    Write-Done 'Toolchain installation pass complete.'
}
