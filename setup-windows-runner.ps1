<#
.SYNOPSIS
    Moves the claude-code-installer private GitHub Actions runner onto this Windows host.

.DESCRIPTION
    Run on the Windows machine that has the SafeNet eToken attached (win_dell).
    Provisions everything the tag-triggered release workflow needs:

      1. Checks code-signing prerequisites (eToken, code-signing certificate, Java,
         signtool, and an ETOKEN_PIN or DPAPI PIN store for the current user).
      2. Installs the .NET 10 SDK when it is missing (required by the workflow).
      3. Downloads, SHA-256 verifies, and extracts the pinned Actions runner.
      4. Registers the repository runner with the claude-installer label.
      5. Registers an at-logon scheduled task that runs the runner as the current
         user, so Jsign can decrypt the user-scoped DPAPI eToken PIN at build time.
      6. Starts the runner and waits until GitHub reports it online.

    The short-lived registration token is obtained through the authenticated
    GitHub CLI unless -RegistrationToken / RUNNER_REGISTRATION_TOKEN is supplied.
    Do not pass a long-lived personal access token.

.PARAMETER RemoveRunnerName
    Optional name of an old runner registration to delete from the repository
    (for example the previous utarn-win11 registration) after the new runner is online.
#>
[CmdletBinding()]
param(
    [string]$RepoSlug = "utarn/claude-code-installer",
    [string]$RunnerName = "utarn-win_dell",
    [string]$RunnerVersion = "2.338.2",
    [string]$RunnerSha256 = "a1f17aa987fc8158bc7521d284912267a0d01b7c2c4684b33c86783b5e8221cc",
    [string]$InstallDir = "C:\actions-runner\claude-code-installer",
    [string]$Labels = "claude-installer",
    [string]$WorkFolder = "_work",
    [string]$RegistrationToken = $env:RUNNER_REGISTRATION_TOKEN,
    [string]$RemoveRunnerName = "",
    [switch]$SkipDotnetSdk,
    [switch]$NoStart
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$TaskName = "GitHub Actions Runner - claude-code-installer"
$CodeSigningOid = "1.3.6.1.5.5.7.3.3"

function Write-Step {
    param([int]$Number, [string]$Title)
    Write-Host ""
    Write-Host ("[{0}] {1}" -f $Number, $Title) -ForegroundColor Cyan
    Write-Host ("-" * 72) -ForegroundColor DarkGray
}

function Write-Detail {
    param([string]$Label, [string]$Value)
    Write-Host ("  {0,-24}: {1}" -f $Label, $Value)
}

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-CodeSigningCertificate {
    foreach ($cert in @(Get-ChildItem "Cert:\CurrentUser\My" -ErrorAction SilentlyContinue)) {
        if (-not $cert.HasPrivateKey) {
            continue
        }
        $hasEku = $false
        foreach ($ext in $cert.Extensions) {
            if ($ext -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]) {
                foreach ($oid in $ext.EnhancedKeyUsages) {
                    if ($oid.Value -eq $CodeSigningOid) {
                        $hasEku = $true
                    }
                }
            }
        }
        if ($hasEku) {
            return $cert
        }
    }
    return $null
}

function Write-SigningPrerequisiteReport {
    Write-Step -Number 1 -Title "Code-Signing Prerequisites"

    $tokens = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object {
        $_.Status -eq "OK" -and $_.FriendlyName -match "SafeNet Token|eToken|Gemalto|Thales"
    })
    if ($tokens.Count -gt 0) {
        Write-Detail "USB token" (($tokens | ForEach-Object { $_.FriendlyName }) -join ", ")
    }
    else {
        Write-Warning "No SafeNet/eToken device detected. Plug the USB token in before signing."
    }

    $cert = Get-CodeSigningCertificate
    if ($null -ne $cert) {
        Write-Detail "Certificate" $cert.Subject
        Write-Detail "Thumbprint" $cert.Thumbprint
        Write-Detail "Expires" $cert.NotAfter.ToString("yyyy-MM-dd HH:mm:ss")
    }
    else {
        Write-Warning "No code-signing certificate with a private key was found in CurrentUser\My."
    }

    $java = Get-Command "java.exe" -ErrorAction SilentlyContinue
    if ($null -ne $java) {
        Write-Detail "Java" $java.Source
    }
    else {
        Write-Warning "java.exe was not found. Jsign requires Java 17+."
    }

    $signtool = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if ($null -eq $signtool -and (Test-Path -LiteralPath "C:\signtool\signtool.exe" -PathType Leaf)) {
        $signtool = Get-Item -LiteralPath "C:\signtool\signtool.exe"
    }
    if ($null -ne $signtool) {
        Write-Detail "signtool.exe" $(if ($signtool.PSObject.Properties["Source"] -and $signtool.Source) { $signtool.Source } else { $signtool.FullName })
    }
    else {
        Write-Warning "signtool.exe was not found on PATH or at C:\signtool\signtool.exe."
    }

    $envPinSet = -not [string]::IsNullOrWhiteSpace($env:ETOKEN_PIN)
    $pinFile = Join-Path $env:APPDATA "rus-pdf\etoken-pin.dpapi"
    $dpapiOk = $false
    if (Test-Path -LiteralPath $pinFile -PathType Leaf) {
        try {
            $securePin = ConvertTo-SecureString (Get-Content -LiteralPath $pinFile -Raw)
            $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePin)
            try {
                $decrypted = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
                $dpapiOk = -not [string]::IsNullOrWhiteSpace($decrypted)
            }
            finally {
                [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
            }
        }
        catch {
            Write-Warning "Could not decrypt the DPAPI PIN store '$pinFile': $($_.Exception.Message)"
        }
    }
    Write-Detail "ETOKEN_PIN env" $(if ($envPinSet) { "set (process)" } else { "not set" })
    Write-Detail "DPAPI PIN store" $(if ($dpapiOk) { "$pinFile (decrypts OK)" } elseif (Test-Path -LiteralPath $pinFile -PathType Leaf) { "$pinFile (present, not decryptable)" } else { "missing" })
    if (-not $envPinSet -and -not $dpapiOk) {
        Write-Warning "No usable eToken PIN found. Run RUS-PDF's scripts/set-etoken-pin.ps1 as $env:USERNAME, or set ETOKEN_PIN before building."
    }
}

function Install-Dotnet10Sdk {
    Write-Step -Number 2 -Title ".NET 10 SDK"

    $dotnet = Get-Command "dotnet.exe" -ErrorAction SilentlyContinue
    if ($null -eq $dotnet) {
        throw "dotnet.exe was not found. Install the .NET 10 SDK first."
    }
    $sdks = @(& $dotnet.Source --list-sdks 2>$null | Where-Object { $_ -match '^10\.' })
    if ($sdks.Count -gt 0) {
        Write-Detail "Installed SDK" ($sdks -join "; ")
        return
    }
    if ($SkipDotnetSdk) {
        Write-Warning ".NET 10 SDK is missing and -SkipDotnetSdk was specified; the release workflow will fail."
        return
    }

    $dotnetRoot = (Get-Item -LiteralPath $dotnet.Source).Directory.FullName
    $installer = Join-Path $env:TEMP "dotnet-install.ps1"
    Write-Host "  .NET 10 SDK is missing; downloading Microsoft's dotnet-install.ps1..."
    Invoke-WebRequest -UseBasicParsing -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $installer -TimeoutSec 120
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installer -Channel "10.0" -Architecture "x64" -InstallDir $dotnetRoot -NoPath
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet-install.ps1 failed with exit code $LASTEXITCODE."
    }
    $sdks = @(& $dotnet.Source --list-sdks 2>$null | Where-Object { $_ -match '^10\.' })
    if ($sdks.Count -eq 0) {
        throw ".NET 10 SDK installation did not produce a 10.x SDK."
    }
    Write-Detail "Installed SDK" ($sdks -join "; ")
}

function Install-RunnerFiles {
    Write-Step -Number 3 -Title "GitHub Actions Runner Files"

    $configCmd = Join-Path $InstallDir "config.cmd"
    if (Test-Path -LiteralPath $configCmd -PathType Leaf) {
        Write-Detail "Install dir" "$InstallDir (already populated)"
        return
    }

    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    $zipPath = Join-Path ([System.IO.Path]::GetTempPath()) "actions-runner-win-x64-$RunnerVersion.zip"
    $url = "https://github.com/actions/runner/releases/download/v$RunnerVersion/actions-runner-win-x64-$RunnerVersion.zip"
    Write-Host "  Downloading runner v$RunnerVersion..."
    $curl = Get-Command "curl.exe" -ErrorAction SilentlyContinue
    if ($null -ne $curl) {
        & $curl.Source -fL --retry 3 --connect-timeout 20 -o $zipPath $url
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to download the runner package (curl exit $LASTEXITCODE)."
        }
    }
    else {
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $zipPath -TimeoutSec 300
    }

    $actualHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $RunnerSha256.ToLowerInvariant()) {
        Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
        throw "Runner archive SHA-256 mismatch (expected $RunnerSha256, got $actualHash)."
    }

    Write-Host "  Extracting to '$InstallDir'..."
    $tar = Get-Command "tar.exe" -ErrorAction SilentlyContinue
    if ($null -ne $tar) {
        & $tar.Source -xf $zipPath -C $InstallDir
        if ($LASTEXITCODE -ne 0) {
            throw "tar.exe failed to extract the runner archive (exit $LASTEXITCODE)."
        }
    }
    else {
        Expand-Archive -LiteralPath $zipPath -DestinationPath $InstallDir -Force
    }
    Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
    if (-not (Test-Path -LiteralPath $configCmd -PathType Leaf)) {
        throw "Runner archive did not contain config.cmd."
    }
    Write-Detail "Install dir" $InstallDir
}

function Resolve-GhCli {
    $cmd = Get-Command "gh.exe" -ErrorAction SilentlyContinue
    if ($null -ne $cmd) {
        return $cmd.Source
    }
    $fallback = Join-Path $env:USERPROFILE ".local\bin\gh.exe"
    if (Test-Path -LiteralPath $fallback -PathType Leaf) {
        return $fallback
    }
    throw "GitHub CLI (gh.exe) was not found. Install gh or pass -RegistrationToken."
}

function Get-RunnerList {
    param([string]$GhPath)
    $raw = & $GhPath api "repos/$RepoSlug/actions/runners" 2>$null
    $jsonText = ($raw | Out-String)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($jsonText)) {
        throw "gh api failed to list runners for $RepoSlug."
    }
    return @(($jsonText | ConvertFrom-Json).runners)
}

function Register-RunnerConfiguration {
    param([string]$GhPath, [string]$Token)

    Write-Step -Number 4 -Title "Runner Registration"

    $runnerFile = Join-Path $InstallDir ".runner"
    $expectedUrl = "https://github.com/$RepoSlug"
    if (Test-Path -LiteralPath $runnerFile -PathType Leaf) {
        $config = Get-Content -LiteralPath $runnerFile -Raw | ConvertFrom-Json
        if ($config.agentName -eq $RunnerName -and $config.gitHubUrl -eq $expectedUrl) {
            Write-Detail "Runner" "$($config.agentName) (already configured for $expectedUrl)"
            return
        }
        throw "Runner in '$InstallDir' is already configured as '$($config.agentName)' for '$($config.gitHubUrl)'. Use a different -InstallDir or remove .runner manually."
    }

    if ([string]::IsNullOrWhiteSpace($Token)) {
        if ([string]::IsNullOrWhiteSpace($GhPath)) {
            $GhPath = Resolve-GhCli
        }
        $Token = (& $GhPath api -X POST "repos/$RepoSlug/actions/runners/registration-token" --jq ".token" | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($Token)) {
            throw "Could not obtain a runner registration token through gh. Run 'gh auth login' on this host, or pass -RegistrationToken / set RUNNER_REGISTRATION_TOKEN."
        }
    }

    Write-Host "  Registering '$RunnerName' for $RepoSlug..."
    & (Join-Path $InstallDir "config.cmd") --unattended --url $expectedUrl --token $Token --name $RunnerName --labels $Labels --work $WorkFolder --replace
    if ($LASTEXITCODE -ne 0) {
        throw "config.cmd failed with exit code $LASTEXITCODE."
    }
    if (-not (Test-Path -LiteralPath $runnerFile -PathType Leaf)) {
        throw "Runner configuration did not create .runner."
    }
    Write-Detail "Runner" "$RunnerName (registered for $expectedUrl)"
}

function Ensure-RunnerTask {
    Write-Step -Number 5 -Title "Runner Auto-Start Task"

    $vbsPath = Join-Path $InstallDir "run-hidden.vbs"
    if (-not (Test-Path -LiteralPath $vbsPath -PathType Leaf)) {
        $content = @(
            'Set sh = CreateObject("WScript.Shell")',
            ('sh.CurrentDirectory = "' + $InstallDir + '"'),
            ('sh.Run """' + $InstallDir + '\run.cmd""", 0, True')
        ) -join "`r`n"
        Set-Content -LiteralPath $vbsPath -Value $content -Encoding ASCII
    }

    $userId = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
    $existing = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    $wasRunning = ($null -ne $existing -and $existing.State -eq "Running")

    if (-not $wasRunning) {
        $action = New-ScheduledTaskAction -Execute "wscript.exe" -Argument ('"' + $vbsPath + '"') -WorkingDirectory $InstallDir
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $userId
        $principal = New-ScheduledTaskPrincipal -UserId $userId -LogonType Interactive -RunLevel Limited
        $settings = New-ScheduledTaskSettingsSet `
            -AllowStartIfOnBatteries `
            -DontStopIfGoingOnBatteries `
            -StartWhenAvailable `
            -ExecutionTimeLimit ([TimeSpan]::Zero) `
            -RestartCount 3 `
            -RestartInterval (New-TimeSpan -Minutes 1) `
            -MultipleInstances IgnoreNew
        Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
    }
    Enable-ScheduledTask -TaskName $TaskName | Out-Null

    if ($NoStart) {
        Write-Detail "Task" "$TaskName (enabled, not started)"
        return
    }
    if (-not $wasRunning) {
        Start-ScheduledTask -TaskName $TaskName
    }
    Write-Detail "Task" "$TaskName (running as $userId at logon)"
}

function Wait-RunnerOnline {
    param([string]$GhPath, [int]$TimeoutSeconds = 120)
    if ([string]::IsNullOrWhiteSpace($GhPath)) {
        $GhPath = Resolve-GhCli
    }

    Write-Step -Number 6 -Title "Wait for Runner Online"
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $runner = @((Get-RunnerList -GhPath $GhPath) | Where-Object { $_.name -eq $RunnerName }) | Select-Object -First 1
            if ($null -ne $runner) {
                Write-Host ("  Runner '{0}' (id {1}) status: {2}" -f $runner.name, $runner.id, $runner.status) -ForegroundColor Gray
                if ($runner.status -eq "online") {
                    return $runner
                }
            }
            else {
                Write-Host "  Runner '$RunnerName' not visible in GitHub yet..." -ForegroundColor DarkGray
            }
        }
        catch {
            Write-Warning $_.Exception.Message
        }
        Start-Sleep -Seconds 3
    }
    throw "Runner '$RunnerName' did not come online within $TimeoutSeconds seconds. Check task '$TaskName' and '$InstallDir\_diag'."
}

function Remove-ExistingRunnerRegistration {
    param([string]$GhPath)
    if ([string]::IsNullOrWhiteSpace($RemoveRunnerName)) {
        return
    }
    if ([string]::IsNullOrWhiteSpace($GhPath)) {
        $GhPath = Resolve-GhCli
    }
    $existing = @((Get-RunnerList -GhPath $GhPath) | Where-Object { $_.name -eq $RemoveRunnerName }) | Select-Object -First 1
    if ($null -eq $existing) {
        Write-Host "  Old runner '$RemoveRunnerName' is not registered; nothing to remove." -ForegroundColor Gray
        return
    }
    & $GhPath api -X DELETE "repos/$RepoSlug/actions/runners/$($existing.id)" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to remove old runner '$RemoveRunnerName' (id $($existing.id))."
    }
    Write-Host "  Removed old runner registration '$RemoveRunnerName' (id $($existing.id))." -ForegroundColor Gray
}

Write-Host "========================================================================" -ForegroundColor Cyan
Write-Host "  GitHub Actions Private Runner Setup" -ForegroundColor Cyan
Write-Host "========================================================================" -ForegroundColor Cyan
Write-Detail "Host" ("{0} ({1})" -f $env:COMPUTERNAME, $env:USERNAME)
Write-Detail "Repository" $RepoSlug
Write-Detail "Runner name" $RunnerName
Write-Detail "Install dir" $InstallDir

if (-not (Test-IsAdministrator)) {
    throw "Run this script from an elevated (Administrator) session so the runner and .NET SDK can be installed."
}

Write-SigningPrerequisiteReport
Install-Dotnet10Sdk
Install-RunnerFiles
$ghPath = ""
if ($RemoveRunnerName -or -not (Test-Path -LiteralPath (Join-Path $InstallDir ".runner") -PathType Leaf)) {
    $ghPath = Resolve-GhCli
}
Register-RunnerConfiguration -GhPath $ghPath -Token $RegistrationToken
Ensure-RunnerTask
if (-not $NoStart) {
    $onlineRunner = Wait-RunnerOnline -GhPath $ghPath
    Remove-ExistingRunnerRegistration -GhPath $ghPath
}

Write-Host ""
Write-Host "========================================================================" -ForegroundColor Green
Write-Host "  Runner Setup Complete" -ForegroundColor Green
Write-Host "========================================================================" -ForegroundColor Green
Write-Detail "Runner" $RunnerName
Write-Detail "Labels" ("self-hosted, Windows, X64, " + $Labels)
Write-Detail "Install dir" $InstallDir
Write-Detail "Work folder" (Join-Path $InstallDir $WorkFolder)
Write-Detail "Start task" $TaskName
Write-Detail "Signing" "Jsign 7.6 + eToken PKCS#11 via ETOKEN_PIN / DPAPI store"
