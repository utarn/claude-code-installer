<#
.SYNOPSIS
    Builds, tests, publishes, and Authenticode-signs ClaudeCodeInstaller.exe using a USB hardware token.

.DESCRIPTION
    Production build and code-signing pipeline for Claude Code Auto-Installer:
      1. Runs the xUnit test suite (`dotnet test`), unless -SkipTests is specified.
      2. Cleans stale artifacts in -OutputDir and publishes a self-contained single-file win-x64 executable.
      3. Verifies both ClaudeCodeInstaller.exe and ClaudeCodeInstaller.exe.config exist in -OutputDir.
      4. Locates signtool.exe via PATH, C:\signtool\signtool.exe, or Windows 10/11 SDK x64 installations.
      5. Discovers and validates a Code Signing certificate (EKU 1.3.6.1.5.5.7.3.3, private key present,
         currently within validity period) via .NET X509Store across CurrentUser\My and LocalMachine\My
         (compatible with both pwsh.exe and powershell.exe without relying on the Cert:\ PSDrive).
      6. Signs ClaudeCodeInstaller.exe with SHA-256 file digest and RFC3161 SHA-256 timestamping:
         - When ETOKEN_PIN (or DPAPI store at %APPDATA%\rus-pdf\etoken-pin.dpapi, or -TokenPin / USB_TOKEN_PIN)
           is available, signs non-interactively via Jsign PKCS#11 (`--storetype ETOKEN --storepass env:ETOKEN_PIN`),
           keeping the PIN out of process command lines.
         - Otherwise falls back to signtool.exe with interactive SafeNet Authentication Client PIN prompt.
         - Never retries signing after a primary signing failure to prevent SafeNet eToken PIN lockout.
      7. Verifies the Authenticode signature and countersignature via `signtool.exe verify /pa /v` and
         prints the SHA-256 hash and certificate summary.

.NOTES
    Security: Never hardcode API tokens or USB token PINs in this script or repository files.
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$Version = "",
    [string]$OutputDir = (Join-Path $PSScriptRoot "dist"),
    [string]$CertThumbprint = "",
    [string]$CertSubjectMatch = "",
    [string]$CertAlias = $env:CSC_ALIAS,
    [string]$TokenPin = $(if (-not [string]::IsNullOrWhiteSpace($env:ETOKEN_PIN)) { $env:ETOKEN_PIN } else { $env:USB_TOKEN_PIN }),
    [string]$PinDpapiPath = (Join-Path $env:APPDATA "rus-pdf\etoken-pin.dpapi"),
    [string]$JsignJar = $env:JSIGN_JAR,
    [string[]]$TimestampServers = @(
        "http://timestamp.digicert.com",
        "http://timestamp.sectigo.com",
        "http://timestamp.globalsign.com/tsa/r6advanced1"
    ),
    [switch]$SkipTests,
    [switch]$SkipSign
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$CodeSigningOid = "1.3.6.1.5.5.7.3.3"
$ProductDescription = "Claude Code Auto-Installer"
$JsignVersion = "7.6"
$JsignExpectedSha256 = "6cf58aa080e7ff82656f320cff8d4a3bff30408df8766806dcba3740dd839fa5"

function Write-StepHeader {
    param(
        [int]$Step,
        [int]$Total,
        [string]$Title
    )
    Write-Host ""
    Write-Host ("[{0}/{1}] {2}" -f $Step, $Total, $Title) -ForegroundColor Cyan
    Write-Host ("-" * 72) -ForegroundColor DarkGray
}

function Write-Detail {
    param(
        [string]$Label,
        [string]$Value
    )
    Write-Host ("  {0,-22}: {1}" -f $Label, $Value)
}

function Invoke-NativeTool {
    param(
        [Parameter(Mandatory = $true)]
        [string]$FilePath,
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments
    )

    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        & $FilePath @Arguments | Out-Host
        return [int]$LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousEap
    }
}

function Initialize-CertNativeMethods {
    if ('ClaudeCodeInstaller.Signing.CertNativeMethods' -as [type]) {
        return
    }

    $csharpSource = @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ClaudeCodeInstaller.Signing
{
    public sealed class KeyProviderMetadata
    {
        public string ProviderName { get; set; }
        public string ContainerName { get; set; }
        public uint ProviderType { get; set; }
        public uint KeySpec { get; set; }
    }

    public static class CertNativeMethods
    {
        private const uint CERT_KEY_PROV_INFO_PROP_ID = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CRYPT_KEY_PROV_INFO
        {
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pwszContainerName;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string pwszProvName;

            public uint dwProvType;
            public uint dwFlags;
            public uint cProvParam;
            public IntPtr rgProvParam;
            public uint dwKeySpec;
        }

        [DllImport("crypt32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CertGetCertificateContextProperty(
            IntPtr pCertContext,
            uint dwPropId,
            IntPtr pvData,
            ref uint pcbData);

        public static KeyProviderMetadata GetKeyProviderInfo(IntPtr certContext)
        {
            if (certContext == IntPtr.Zero)
            {
                throw new ArgumentException("Certificate context handle cannot be zero.", "certContext");
            }

            uint cbData = 0;
            if (!CertGetCertificateContextProperty(certContext, CERT_KEY_PROV_INFO_PROP_ID, IntPtr.Zero, ref cbData) || cbData == 0)
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, "CertGetCertificateContextProperty failed to query CERT_KEY_PROV_INFO size.");
            }

            IntPtr buffer = Marshal.AllocHGlobal((int)cbData);
            try
            {
                if (!CertGetCertificateContextProperty(certContext, CERT_KEY_PROV_INFO_PROP_ID, buffer, ref cbData))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new Win32Exception(err, "CertGetCertificateContextProperty failed to read CERT_KEY_PROV_INFO.");
                }

                CRYPT_KEY_PROV_INFO info = (CRYPT_KEY_PROV_INFO)Marshal.PtrToStructure(buffer, typeof(CRYPT_KEY_PROV_INFO));
                return new KeyProviderMetadata
                {
                    ProviderName = info.pwszProvName ?? string.Empty,
                    ContainerName = info.pwszContainerName ?? string.Empty,
                    ProviderType = info.dwProvType,
                    KeySpec = info.dwKeySpec
                };
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }
}
'@

    Add-Type -TypeDefinition $csharpSource -Language CSharp
}

function Test-CodeSigningEku {
    param(
        [Parameter(Mandatory = $true)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate
    )

    foreach ($extension in $Certificate.Extensions) {
        $ekuExtension = $extension -as [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]
        if ($null -ne $ekuExtension) {
            foreach ($oid in $ekuExtension.EnhancedKeyUsages) {
                if ($oid.Value -eq $CodeSigningOid) {
                    return $true
                }
            }
        }
    }

    return $false
}

function Find-SignTool {
    $cmd = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if ($null -ne $cmd) {
        $cmdPath = if ($cmd.PSObject.Properties['Source'] -and $cmd.Source) { $cmd.Source } else { $cmd.Definition }
        if (-not [string]::IsNullOrWhiteSpace($cmdPath) -and (Test-Path -LiteralPath $cmdPath -PathType Leaf)) {
            return $cmdPath
        }
    }

    $standalonePath = "C:\signtool\signtool.exe"
    if (Test-Path -LiteralPath $standalonePath -PathType Leaf) {
        return $standalonePath
    }

    $kitsBinRoot = "C:\Program Files (x86)\Windows Kits\10\bin"
    if (Test-Path -LiteralPath $kitsBinRoot -PathType Container) {
        $sdkCandidates = @(
            Get-ChildItem -Path (Join-Path $kitsBinRoot "*\x64\signtool.exe") -File -ErrorAction SilentlyContinue |
                Sort-Object -Property @{
                    Expression = {
                        $parsedVersion = $null
                        $sdkFolder = $_.Directory.Parent.Name
                        if ([version]::TryParse($sdkFolder, [ref]$parsedVersion)) {
                            return $parsedVersion
                        }
                        return [version]"0.0.0.0"
                    }
                    Descending = $true
                }, @{
                    Expression = { $_.FullName }
                    Descending = $true
                }
        )

        if ($sdkCandidates.Count -gt 0) {
            return $sdkCandidates[0].FullName
        }
    }

    throw "Could not locate signtool.exe on PATH, at '$standalonePath', or under '$kitsBinRoot\*\x64\signtool.exe'. Install Windows SDK Signing Tools and retry."
}

function Find-CodeSigningCertificate {
    param(
        [string]$RequestedThumbprint,
        [string]$SubjectFilter,
        [bool]$RequireKeyProviderInfo
    )

    $normalizedThumbprint = ""
    if (-not [string]::IsNullOrWhiteSpace($RequestedThumbprint)) {
        $normalizedThumbprint = ($RequestedThumbprint -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
        if ([string]::IsNullOrWhiteSpace($normalizedThumbprint)) {
            throw "Provided -CertThumbprint '$RequestedThumbprint' does not contain valid hexadecimal characters."
        }
    }

    $now = Get-Date
    $storeLocations = @(
        [System.Security.Cryptography.X509Certificates.StoreLocation]::CurrentUser,
        [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine
    )

    foreach ($location in $storeLocations) {
        $store = New-Object System.Security.Cryptography.X509Certificates.X509Store(
            [System.Security.Cryptography.X509Certificates.StoreName]::My,
            $location
        )

        try {
            $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
        }
        catch {
            Write-Verbose "Unable to open certificate store '$location\My': $($_.Exception.Message)"
            continue
        }

        try {
            $candidates = New-Object System.Collections.Generic.List[System.Security.Cryptography.X509Certificates.X509Certificate2]

            foreach ($cert in $store.Certificates) {
                if (-not [string]::IsNullOrWhiteSpace($normalizedThumbprint)) {
                    if (-not $cert.Thumbprint.Equals($normalizedThumbprint, [System.StringComparison]::OrdinalIgnoreCase)) {
                        continue
                    }

                    if (-not $cert.HasPrivateKey) {
                        throw "Certificate $($cert.Thumbprint) in '$location\My' does not have an associated private key."
                    }
                    if ($now -lt $cert.NotBefore -or $now -gt $cert.NotAfter) {
                        throw "Certificate $($cert.Thumbprint) in '$location\My' is outside its validity window ($($cert.NotBefore.ToString('u')) .. $($cert.NotAfter.ToString('u')))."
                    }
                    if (-not (Test-CodeSigningEku -Certificate $cert)) {
                        throw "Certificate $($cert.Thumbprint) in '$location\My' does not contain Code Signing EKU ($CodeSigningOid)."
                    }
                    if (-not [string]::IsNullOrWhiteSpace($SubjectFilter) -and
                        $cert.Subject.IndexOf($SubjectFilter, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) {
                        throw "Certificate $($cert.Thumbprint) subject '$($cert.Subject)' does not match -CertSubjectMatch '$SubjectFilter'."
                    }

                    $candidates.Add($cert)
                    break
                }

                if (-not $cert.HasPrivateKey) {
                    continue
                }
                if ($now -lt $cert.NotBefore -or $now -gt $cert.NotAfter) {
                    continue
                }
                if (-not (Test-CodeSigningEku -Certificate $cert)) {
                    continue
                }
                if (-not [string]::IsNullOrWhiteSpace($SubjectFilter)) {
                    if ($cert.Subject.IndexOf($SubjectFilter, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) {
                        continue
                    }
                }
                elseif ($cert.Subject.Equals($cert.Issuer, [System.StringComparison]::OrdinalIgnoreCase)) {
                    # Skip self-signed development certificates during auto-discovery so we never
                    # accidentally sign a release binary with a local dev cert when the USB token is absent.
                    continue
                }

                $candidates.Add($cert)
            }

            if ($candidates.Count -gt 0) {
                $selected = @($candidates | Sort-Object -Property NotAfter -Descending)[0]
                $keyProv = $null
                if ($RequireKeyProviderInfo) {
                    Initialize-CertNativeMethods
                    $keyProv = [ClaudeCodeInstaller.Signing.CertNativeMethods]::GetKeyProviderInfo($selected.Handle)
                    if ([string]::IsNullOrWhiteSpace($keyProv.ProviderName) -or [string]::IsNullOrWhiteSpace($keyProv.ContainerName)) {
                        throw "Certificate $($selected.Thumbprint) returned incomplete CSP metadata (Provider='$($keyProv.ProviderName)', Container='$($keyProv.ContainerName)')."
                    }
                }

                $simpleName = $selected.GetNameInfo(
                    [System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName,
                    $false
                )

                return [PSCustomObject]@{
                    StoreLocation = $location
                    StoreDisplay  = "$location\My"
                    Subject       = $selected.Subject
                    SimpleName    = $simpleName
                    Issuer        = $selected.Issuer
                    Thumbprint    = $selected.Thumbprint
                    NotBefore     = $selected.NotBefore
                    NotAfter      = $selected.NotAfter
                    ProviderName  = if ($null -ne $keyProv) { $keyProv.ProviderName } else { "" }
                    ContainerName = if ($null -ne $keyProv) { $keyProv.ContainerName } else { "" }
                }
            }
        }
        finally {
            $store.Close()
        }
    }

    $criteriaDesc = if (-not [string]::IsNullOrWhiteSpace($normalizedThumbprint)) {
        "Thumbprint=$normalizedThumbprint"
    }
    elseif (-not [string]::IsNullOrWhiteSpace($SubjectFilter)) {
        "SubjectMatch='$SubjectFilter', EKU=$CodeSigningOid"
    }
    else {
        "EKU=$CodeSigningOid, HasPrivateKey=True, ValidNow=True"
    }

    throw "No valid Code Signing certificate ($criteriaDesc) found in CurrentUser\My or LocalMachine\My. Ensure the SafeNet USB token is connected and SafeNet Authentication Client is running."
}

function Resolve-EtokenPin {
    param(
        [string]$ExplicitPin,
        [string]$DpapiFilePath
    )

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPin)) {
        $sourceLabel = if (-not [string]::IsNullOrWhiteSpace($env:ETOKEN_PIN)) {
            "Environment variable (ETOKEN_PIN)"
        }
        elseif (-not [string]::IsNullOrWhiteSpace($env:USB_TOKEN_PIN)) {
            "Environment variable (USB_TOKEN_PIN)"
        }
        else {
            "Explicit -TokenPin parameter"
        }
        return [PSCustomObject]@{
            Pin    = $ExplicitPin
            Source = $sourceLabel
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($DpapiFilePath) -and (Test-Path -LiteralPath $DpapiFilePath -PathType Leaf)) {
        try {
            $securePin = ConvertTo-SecureString (Get-Content -LiteralPath $DpapiFilePath -Raw)
            $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePin)
            try {
                $decrypted = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
            }
            finally {
                [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
            }

            if (-not [string]::IsNullOrWhiteSpace($decrypted)) {
                return [PSCustomObject]@{
                    Pin    = $decrypted
                    Source = "DPAPI store ($DpapiFilePath)"
                }
            }
        }
        catch {
            Write-Warning "Could not decrypt stored eToken PIN from '$DpapiFilePath': $($_.Exception.Message)"
        }
    }

    return [PSCustomObject]@{
        Pin    = ""
        Source = ""
    }
}

function Resolve-JavaExecutable {
    if (-not [string]::IsNullOrWhiteSpace($env:JAVA_HOME)) {
        $fromHome = Join-Path $env:JAVA_HOME "bin\java.exe"
        if (Test-Path -LiteralPath $fromHome -PathType Leaf) {
            return $fromHome
        }
    }

    $cmd = Get-Command "java.exe" -ErrorAction SilentlyContinue
    if ($null -ne $cmd) {
        $cmdPath = if ($cmd.PSObject.Properties['Source'] -and $cmd.Source) { $cmd.Source } else { $cmd.Definition }
        if (-not [string]::IsNullOrWhiteSpace($cmdPath) -and (Test-Path -LiteralPath $cmdPath -PathType Leaf)) {
            return $cmdPath
        }
    }

    throw "Could not locate java.exe (set JAVA_HOME or install Java 17+ to sign with Jsign)."
}

function Resolve-JsignJar {
    param(
        [string]$ExplicitJarPath,
        [string]$RepoRootPath
    )

    $candidates = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($ExplicitJarPath)) {
        if (-not (Test-Path -LiteralPath $ExplicitJarPath -PathType Leaf)) {
            throw "Provided -JsignJar / JSIGN_JAR does not exist: '$ExplicitJarPath'."
        }
        $candidates.Add($ExplicitJarPath)
    }

    $localCacheJar = Join-Path $RepoRootPath ".cache\jsign\jsign-$JsignVersion.jar"
    $candidates.Add($localCacheJar)

    $parentDir = Split-Path -Parent $RepoRootPath
    if (-not [string]::IsNullOrWhiteSpace($parentDir)) {
        $candidates.Add((Join-Path $parentDir "rus-pdf-editor\.cache\jsign\jsign-$JsignVersion.jar"))
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $actualHash = (Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($actualHash -eq $JsignExpectedSha256) {
                return (Resolve-Path -LiteralPath $candidate).Path
            }
            if ($candidate -eq $ExplicitJarPath) {
                throw "Jsign jar at '$candidate' failed SHA-256 verification (expected $JsignExpectedSha256, got $actualHash)."
            }
        }
    }

    $cacheDir = Split-Path -Parent $localCacheJar
    New-Item -ItemType Directory -Path $cacheDir -Force | Out-Null
    $downloadUrl = "https://github.com/ebourg/jsign/releases/download/$JsignVersion/jsign-$JsignVersion.jar"
    Write-Host "  Downloading Jsign $JsignVersion from $downloadUrl..." -ForegroundColor Gray

    $curl = Get-Command "curl.exe" -ErrorAction SilentlyContinue
    if ($null -ne $curl) {
        $curlExit = Invoke-NativeTool -FilePath $curl.Source -Arguments @(
            "-L", "--fail", "--retry", "3", "--connect-timeout", "20",
            "-o", $localCacheJar, $downloadUrl
        )
        if ($curlExit -ne 0) {
            throw "Failed to download Jsign $JsignVersion (curl exit code $curlExit)."
        }
    }
    else {
        Invoke-WebRequest -UseBasicParsing -TimeoutSec 180 -Uri $downloadUrl -OutFile $localCacheJar
    }

    $downloadedHash = (Get-FileHash -LiteralPath $localCacheJar -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($downloadedHash -ne $JsignExpectedSha256) {
        Remove-Item -LiteralPath $localCacheJar -Force -ErrorAction SilentlyContinue
        throw "Downloaded Jsign jar SHA-256 mismatch (expected $JsignExpectedSha256, got $downloadedHash)."
    }

    return (Resolve-Path -LiteralPath $localCacheJar).Path
}

# ============================================================================
# Pipeline Execution
# ============================================================================

$repoRoot = [System.IO.Path]::GetFullPath($PSScriptRoot)
$solutionPath = Join-Path $repoRoot "ClaudeCodeInstaller.sln"
$projectPath = Join-Path $repoRoot "src\ClaudeCodeInstaller\ClaudeCodeInstaller.csproj"
$resolvedOutputDir = [System.IO.Path]::GetFullPath($OutputDir)

$resolvedVersion = ""
$resolvedNumericVersion = ""
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $resolvedVersion = $Version.Trim().TrimStart('v', 'V')
    if ($resolvedVersion -notmatch '^(\d+\.\d+\.\d+)(?:[-+.][0-9A-Za-z.-]+)?$') {
        throw "Invalid -Version '$Version'. Expected semantic version like '1.2.0' or 'v1.2.0-beta.1'."
    }
    $resolvedNumericVersion = "$($matches[1]).0"
}

$totalSteps = if ($SkipSign) { 3 } else { 7 }

Write-Host "========================================================================" -ForegroundColor Cyan
Write-Host "  Claude Code Auto-Installer - Build & Authenticode Signing Pipeline" -ForegroundColor Cyan
Write-Host "========================================================================" -ForegroundColor Cyan
Write-Detail "Repository Root" $repoRoot
Write-Detail "Configuration" $Configuration
Write-Detail "Target Runtime" $Runtime
if (-not [string]::IsNullOrWhiteSpace($resolvedVersion)) {
    Write-Detail "Release Version" $resolvedVersion
}
Write-Detail "Output Directory" $resolvedOutputDir
Write-Detail "Run Tests" ((-not $SkipTests).ToString())
Write-Detail "Sign Executable" ((-not $SkipSign).ToString())

# Step 1: Unit & Security Tests
Write-StepHeader -Step 1 -Total $totalSteps -Title "Unit & Security Test Suite"
if ($SkipTests) {
    Write-Host "  Skipping dotnet test (-SkipTests specified)." -ForegroundColor Yellow
}
else {
    if (-not (Test-Path -LiteralPath $solutionPath -PathType Leaf)) {
        throw "Solution file not found at '$solutionPath'."
    }

    $testExit = Invoke-NativeTool -FilePath "dotnet" -Arguments @(
        "test",
        $solutionPath,
        "-c", $Configuration,
        "--nologo"
    )
    if ($testExit -ne 0) {
        throw "dotnet test failed with exit code $testExit."
    }
    Write-Host "  All unit and security tests passed." -ForegroundColor Green
}

# Step 2: Clean Output Directory & Publish Single-File Executable
Write-StepHeader -Step 2 -Total $totalSteps -Title "Single-File Self-Contained Publish"
if (-not (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
    throw "Project file not found at '$projectPath'."
}

if (Test-Path -LiteralPath $resolvedOutputDir -PathType Container) {
    $normalizedRepo = $repoRoot.TrimEnd('\', '/')
    $normalizedOut = $resolvedOutputDir.TrimEnd('\', '/')

    if ($normalizedOut.Equals($normalizedRepo, [System.StringComparison]::OrdinalIgnoreCase) -or
        $normalizedRepo.StartsWith("$normalizedOut\", [System.StringComparison]::OrdinalIgnoreCase)) {
        Write-Host "  Cleaning ClaudeCodeInstaller.* artifacts in '$resolvedOutputDir'..."
        Get-ChildItem -LiteralPath $resolvedOutputDir -Filter "ClaudeCodeInstaller*" -File -Force -ErrorAction SilentlyContinue |
            Remove-Item -Force
    }
    else {
        Write-Host "  Cleaning stale artifacts in '$resolvedOutputDir'..."
        Get-ChildItem -LiteralPath $resolvedOutputDir -Force -ErrorAction SilentlyContinue |
            Remove-Item -Recurse -Force
    }
}
else {
    New-Item -ItemType Directory -Path $resolvedOutputDir -Force | Out-Null
}

$publishArgs = New-Object System.Collections.Generic.List[string]
$publishArgs.Add("publish")
$publishArgs.Add($projectPath)
$publishArgs.Add("-c")
$publishArgs.Add($Configuration)
$publishArgs.Add("-r")
$publishArgs.Add($Runtime)
$publishArgs.Add("--self-contained")
$publishArgs.Add("true")
$publishArgs.Add("-p:PublishSingleFile=true")
if (-not [string]::IsNullOrWhiteSpace($resolvedVersion)) {
    $publishArgs.Add("-p:Version=$resolvedVersion")
    $publishArgs.Add("-p:InformationalVersion=$resolvedVersion")
    $publishArgs.Add("-p:AssemblyVersion=$resolvedNumericVersion")
    $publishArgs.Add("-p:FileVersion=$resolvedNumericVersion")
}
$publishArgs.Add("-o")
$publishArgs.Add($resolvedOutputDir)

$publishExit = Invoke-NativeTool -FilePath "dotnet" -Arguments $publishArgs.ToArray()
if ($publishExit -ne 0) {
    throw "dotnet publish failed with exit code $publishExit."
}

# Step 3: Verify Published Artifacts
Write-StepHeader -Step 3 -Total $totalSteps -Title "Verify Published Artifacts"
$exePath = Join-Path $resolvedOutputDir "ClaudeCodeInstaller.exe"
$configPath = Join-Path $resolvedOutputDir "ClaudeCodeInstaller.exe.config"

if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "Expected published executable was not found at '$exePath'."
}
if (-not (Test-Path -LiteralPath $configPath -PathType Leaf)) {
    throw "Expected companion configuration file was not found at '$configPath'."
}

$exeItem = Get-Item -LiteralPath $exePath
$configItem = Get-Item -LiteralPath $configPath
$sizeMb = [Math]::Round($exeItem.Length / 1MB, 2)

Write-Detail "Executable" "$exePath ($sizeMb MB / $($exeItem.Length) bytes)"
Write-Detail "Companion Config" "$configPath ($($configItem.Length) bytes)"

if ($SkipSign) {
    $unsignedHash = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash
    Write-Host ""
    Write-Host "  Authenticode signing skipped (-SkipSign)." -ForegroundColor Yellow
    Write-Detail "Unsigned SHA-256" $unsignedHash
    exit 0
}

# Step 4: Locate signtool.exe
Write-StepHeader -Step 4 -Total $totalSteps -Title "Locate Windows SDK SignTool"
$signtoolPath = Find-SignTool
Write-Detail "SignTool Path" $signtoolPath

# Step 5: Discover & Validate USB Token Code Signing Certificate
Write-StepHeader -Step 5 -Total $totalSteps -Title "Discover & Validate Code Signing Certificate"
$pinResolution = Resolve-EtokenPin -ExplicitPin $TokenPin -DpapiFilePath $PinDpapiPath
$resolvedPin = $pinResolution.Pin
$usePinMode = -not [string]::IsNullOrWhiteSpace($resolvedPin)

$certInfo = $null
try {
    $certInfo = Find-CodeSigningCertificate `
        -RequestedThumbprint $CertThumbprint `
        -SubjectFilter $CertSubjectMatch `
        -RequireKeyProviderInfo $false
}
catch {
    if (-not $usePinMode) {
        throw
    }

    # In headless/service/SSH runner sessions, the connected SafeNet eToken may not
    # enumerate in CurrentUser\My even though Jsign can access it directly via PKCS#11.
    $pnpTokenPresent = [bool](Get-PnpDevice -Class SmartCardReader -ErrorAction SilentlyContinue |
        Where-Object { $_.Status -eq 'OK' } |
        Select-Object -First 1)

    if (-not $pnpTokenPresent) {
        throw
    }

    Write-Warning "Certificate store did not enumerate the eToken cert in this session, but an active smart card reader was detected; proceeding via Jsign PKCS#11."
}

$effectiveAlias = $CertAlias
if ([string]::IsNullOrWhiteSpace($effectiveAlias) -and
    $null -ne $certInfo -and
    $certInfo.SimpleName -eq "NEW TECHNOLOGY INFORMATION CO., LTD.") {
    $effectiveAlias = "NEW TECHNOLOGY INFORMATION CO., LTD."
}

if ($null -ne $certInfo) {
    Write-Detail "Certificate Store" $certInfo.StoreDisplay
    Write-Detail "Subject" $certInfo.Subject
    Write-Detail "Issuer" $certInfo.Issuer
    Write-Detail "Thumbprint (SHA-1)" $certInfo.Thumbprint
    Write-Detail "Valid From" ($certInfo.NotBefore.ToString("yyyy-MM-dd HH:mm:ss K"))
    Write-Detail "Valid Until (Expiry)" ($certInfo.NotAfter.ToString("yyyy-MM-dd HH:mm:ss K"))
}
else {
    Write-Detail "Certificate Discovery" "Direct PKCS#11 via Jsign (headless token session)"
}

if ($usePinMode) {
    $javaPath = Resolve-JavaExecutable
    $jsignJarPath = Resolve-JsignJar -ExplicitJarPath $JsignJar -RepoRootPath $repoRoot
    Write-Detail "PIN Source" $pinResolution.Source
    Write-Detail "PIN Mode" "Headless Jsign PKCS#11 (env:ETOKEN_PIN)"
    Write-Detail "Jsign Jar" $jsignJarPath
    if (-not [string]::IsNullOrWhiteSpace($effectiveAlias)) {
        Write-Detail "Certificate Alias" $effectiveAlias
    }
}
else {
    Write-Detail "PIN Mode" "Interactive SafeNet Authentication Client prompt (signtool.exe)"
}

# Step 6: Authenticode Sign & RFC3161 Timestamp (No Retry on Primary Sign Failure)
Write-StepHeader -Step 6 -Total $totalSteps -Title "Authenticode Sign & Timestamp Executable"
if ($null -eq $TimestampServers -or $TimestampServers.Count -eq 0) {
    throw "At least one RFC3161 timestamp server URL must be provided in -TimestampServers."
}

$signedSuccessfully = $false
$usedTimestampServer = ""
$attemptIndex = 0

foreach ($tsServer in $TimestampServers) {
    if ([string]::IsNullOrWhiteSpace($tsServer)) {
        continue
    }

    $attemptIndex++
    $trimmedTsServer = $tsServer.Trim()

    # Never invoke signing more than once against the hardware token:
    # repeated failed sign attempts with a PIN can lock a SafeNet eToken.
    # On subsequent iterations, only attempt timestamp-only failover if the
    # primary signature was already embedded.
    if ($attemptIndex -gt 1) {
        $partialSig = Get-AuthenticodeSignature -LiteralPath $exePath
        $hasPrimarySig = $null -ne $partialSig.SignerCertificate -and (
            $null -eq $certInfo -or
            $partialSig.SignerCertificate.Thumbprint.Equals($certInfo.Thumbprint, [System.StringComparison]::OrdinalIgnoreCase)
        )
        if (-not $hasPrimarySig) {
            throw "Primary Authenticode signing failed on the first attempt; aborting without retrying to prevent hardware token lockout."
        }

        Write-Host "  Attempting RFC3161 timestamp via fallback server '$trimmedTsServer'..." -ForegroundColor Yellow
        $tsOnlyExit = Invoke-NativeTool -FilePath $signtoolPath -Arguments @(
            "timestamp",
            "/tr", $trimmedTsServer,
            "/td", "sha256",
            $exePath
        )
        if ($tsOnlyExit -eq 0) {
            $signedSuccessfully = $true
            $usedTimestampServer = $trimmedTsServer
            break
        }

        Write-Warning "signtool.exe timestamp exited with code $tsOnlyExit using '$trimmedTsServer'."
        continue
    }

    if ($usePinMode) {
        $jsignArgs = New-Object System.Collections.Generic.List[string]
        $jsignArgs.Add("-jar")
        $jsignArgs.Add($jsignJarPath)
        $jsignArgs.Add("--storetype")
        $jsignArgs.Add("ETOKEN")
        $jsignArgs.Add("--storepass")
        $jsignArgs.Add("env:ETOKEN_PIN")
        if (-not [string]::IsNullOrWhiteSpace($effectiveAlias)) {
            $jsignArgs.Add("--alias")
            $jsignArgs.Add($effectiveAlias)
        }
        $jsignArgs.Add("--alg")
        $jsignArgs.Add("SHA-256")
        $jsignArgs.Add("--tsaurl")
        $jsignArgs.Add($trimmedTsServer)
        $jsignArgs.Add("--tsmode")
        $jsignArgs.Add("RFC3161")
        $jsignArgs.Add("--name")
        $jsignArgs.Add($ProductDescription)
        $jsignArgs.Add("--replace")
        $jsignArgs.Add($exePath)

        Write-Host "  Signing '$exePath' via Jsign/ETOKEN using timestamp server '$trimmedTsServer'..."

        $hadOriginalEtokenPin = Test-Path Env:\ETOKEN_PIN
        $originalEtokenPin = if ($hadOriginalEtokenPin) { $env:ETOKEN_PIN } else { $null }
        try {
            $env:ETOKEN_PIN = $resolvedPin
            $signExit = Invoke-NativeTool -FilePath $javaPath -Arguments $jsignArgs.ToArray()
        }
        finally {
            if ($hadOriginalEtokenPin) {
                $env:ETOKEN_PIN = $originalEtokenPin
            }
            else {
                Remove-Item Env:\ETOKEN_PIN -ErrorAction SilentlyContinue
            }
        }
    }
    else {
        $signArgs = New-Object System.Collections.Generic.List[string]
        $signArgs.Add("sign")
        $signArgs.Add("/sha1")
        $signArgs.Add($certInfo.Thumbprint)

        if ($certInfo.StoreLocation -eq [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine) {
            $signArgs.Add("/sm")
        }

        $signArgs.Add("/d")
        $signArgs.Add($ProductDescription)
        $signArgs.Add("/fd")
        $signArgs.Add("sha256")
        $signArgs.Add("/tr")
        $signArgs.Add($trimmedTsServer)
        $signArgs.Add("/td")
        $signArgs.Add("sha256")
        $signArgs.Add($exePath)

        Write-Host "  Signing '$exePath' using timestamp server '$trimmedTsServer'..."
        Write-Host "  (If prompted by SafeNet Authentication Client, enter your USB token password on desktop...)" -ForegroundColor Yellow

        $signExit = Invoke-NativeTool -FilePath $signtoolPath -Arguments $signArgs.ToArray()
    }

    if ($signExit -eq 0) {
        $signedSuccessfully = $true
        $usedTimestampServer = $trimmedTsServer
        break
    }

    Write-Warning "Signing tool exited with code $signExit using timestamp server '$trimmedTsServer'."

    $postFailSig = Get-AuthenticodeSignature -LiteralPath $exePath
    $hasPostFailPrimarySig = $null -ne $postFailSig.SignerCertificate -and (
        $null -eq $certInfo -or
        $postFailSig.SignerCertificate.Thumbprint.Equals($certInfo.Thumbprint, [System.StringComparison]::OrdinalIgnoreCase)
    )
    if (-not $hasPostFailPrimarySig) {
        throw "Code signing failed (exit code $signExit) without embedding a signature; aborting immediately without retrying to prevent hardware token lockout."
    }
}

if (-not $signedSuccessfully) {
    throw "Failed to sign and timestamp '$exePath' across all configured timestamp servers."
}

Write-Host "  Successfully signed and timestamped via '$usedTimestampServer'." -ForegroundColor Green

# Step 7: Verify Authenticode Signature, RFC3161 Countersignature & Print SHA-256
Write-StepHeader -Step 7 -Total $totalSteps -Title "Verify Signature, Timestamp & File Hash"
$verifyExit = Invoke-NativeTool -FilePath $signtoolPath -Arguments @(
    "verify",
    "/pa",
    "/v",
    $exePath
)
if ($verifyExit -ne 0) {
    throw "signtool.exe verify failed with exit code $verifyExit."
}

$authenticode = Get-AuthenticodeSignature -LiteralPath $exePath
if ($authenticode.Status -ne [System.Management.Automation.SignatureStatus]::Valid) {
    throw "Get-AuthenticodeSignature reported status '$($authenticode.Status)' ($($authenticode.StatusMessage))."
}
if ($null -eq $authenticode.TimeStamperCertificate) {
    throw "Signed executable is missing an RFC3161 countersignature (TimeStamperCertificate is null)."
}

$signedExeItem = Get-Item -LiteralPath $exePath
$signedHash = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash

Write-Host ""
Write-Host "========================================================================" -ForegroundColor Green
Write-Host "  Build & Authenticode Signing Summary" -ForegroundColor Green
Write-Host "========================================================================" -ForegroundColor Green
Write-Detail "Signed Executable" $exePath
Write-Detail "Companion Config" $configPath
Write-Detail "File Size" ("{0:N2} MB ({1:N0} bytes)" -f ($signedExeItem.Length / 1MB), $signedExeItem.Length)
Write-Detail "SHA-256 Hash" $signedHash
Write-Detail "Signature Status" "$($authenticode.Status) ($($authenticode.StatusMessage))"
Write-Detail "Signer Subject" $authenticode.SignerCertificate.Subject
Write-Detail "Signer Thumbprint" $authenticode.SignerCertificate.Thumbprint
Write-Detail "Signer Expiry" ($authenticode.SignerCertificate.NotAfter.ToString("yyyy-MM-dd HH:mm:ss K"))
Write-Detail "Timestamp Authority" $authenticode.TimeStamperCertificate.Subject
Write-Detail "Timestamp Server" $usedTimestampServer
Write-Host "========================================================================" -ForegroundColor Green
