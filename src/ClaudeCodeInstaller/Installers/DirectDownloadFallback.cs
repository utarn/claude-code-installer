using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Installers;

/// <summary>
/// Direct HTTPS silent installer fallback used when <c>winget</c> is unavailable or returns a failure code.
/// </summary>
public sealed class DirectDownloadFallback
{
    public const string UserAgentValue = "ClaudeCodeInstaller/1.0";

    public const string GitPackageId = "Git.Git";
    public const string PowerShellPackageId = "Microsoft.PowerShell";
    public const string WindowsTerminalPackageId = "Microsoft.WindowsTerminal";
    public const string VSCodePackageId = "Microsoft.VisualStudioCode";

    public const string GitLatestReleaseApiUrl = "https://api.github.com/repos/git-for-windows/git/releases/latest";
    public const string PowerShellLatestReleaseApiUrl = "https://api.github.com/repos/PowerShell/PowerShell/releases/latest";
    public const string WindowsTerminalLatestReleaseApiUrl = "https://api.github.com/repos/microsoft/terminal/releases/latest";

    private static readonly TimeSpan InstallerExecutionTimeout = TimeSpan.FromMinutes(15);
    private static readonly HttpClient SharedDefaultHttpClient = CreateDefaultHttpClient();

    private readonly IProcessRunner _processRunner;
    private readonly HttpClient _httpClient;
    private readonly string _downloadDirectory;

    public DirectDownloadFallback(
        IProcessRunner processRunner,
        HttpClient? httpClient = null,
        string? downloadDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _processRunner = processRunner;
        _httpClient = httpClient ?? SharedDefaultHttpClient;
        _downloadDirectory = !string.IsNullOrWhiteSpace(downloadDirectory)
            ? downloadDirectory
            : Path.Combine(Path.GetTempPath(), "ClaudeCodeInstaller");
    }

    /// <summary>
    /// Gets the temporary directory where fallback installers are downloaded.
    /// </summary>
    public string DownloadDirectory => _downloadDirectory;

    /// <summary>
    /// Dispatches direct HTTPS download and silent installation by <c>winget</c> package identifier.
    /// </summary>
    public Task<InstallStepResult> InstallByPackageIdAsync(
        string packageId,
        string displayName,
        InstallerConfig config,
        bool dryRun = false,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(config);

        return packageId switch
        {
            GitPackageId => InstallGitAsync(displayName, dryRun, ct),
            PowerShellPackageId => InstallPowerShell7Async(displayName, dryRun, ct),
            WindowsTerminalPackageId => InstallWindowsTerminalAsync(displayName, dryRun, ct),
            VSCodePackageId => InstallVSCodeAsync(config.VSCodeDownloadUrl, displayName, dryRun, ct),
            _ => Task.FromResult(new InstallStepResult(
                displayName,
                InstallStatus.Failed,
                $"No direct HTTPS fallback configured for package '{packageId}'."))
        };
    }

    /// <summary>
    /// Downloads and silently installs the latest 64-bit Git for Windows installer from GitHub Releases.
    /// </summary>
    public async Task<InstallStepResult> InstallGitAsync(
        string displayName = "Git for Windows",
        bool dryRun = false,
        CancellationToken ct = default)
    {
        if (dryRun)
        {
            string msg = $"[DryRun] Would download latest Git-*-64-bit.exe from '{GitLatestReleaseApiUrl}' and run silent installer.";
            ConsoleUi.WriteInfo(msg);
            return new InstallStepResult(displayName, InstallStatus.DryRun, msg);
        }

        try
        {
            (string assetName, string downloadUrl) = await ResolveGitHubReleaseAssetAsync(
                GitLatestReleaseApiUrl,
                IsGit64BitInstallerAsset,
                "Git-*-64-bit.exe",
                ct).ConfigureAwait(false);

            string installerPath = await DownloadFileAsync(downloadUrl, assetName, ct).ConfigureAwait(false);

            ConsoleUi.WriteInfo($"Running silent installer for {displayName} ({assetName})...");
            string[] args = ["/VERYSILENT", "/NORESTART", "/NOCANCEL", "/SP-"];

            ProcessResult result = await _processRunner
                .RunAsync(installerPath, args, timeout: InstallerExecutionTimeout, cancellationToken: ct)
                .ConfigureAwait(false);

            return BuildInstallerProcessResult(displayName, assetName, result, allowMsiRebootCodes: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new InstallStepResult(
                displayName,
                InstallStatus.Failed,
                $"Direct download fallback for {displayName} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Downloads and silently installs the latest 64-bit PowerShell 7 MSI package from GitHub Releases.
    /// </summary>
    public async Task<InstallStepResult> InstallPowerShell7Async(
        string displayName = "PowerShell 7",
        bool dryRun = false,
        CancellationToken ct = default)
    {
        if (dryRun)
        {
            string msg = $"[DryRun] Would download latest PowerShell-*-win-x64.msi from '{PowerShellLatestReleaseApiUrl}' and install via msiexec.exe.";
            ConsoleUi.WriteInfo(msg);
            return new InstallStepResult(displayName, InstallStatus.DryRun, msg);
        }

        try
        {
            (string assetName, string downloadUrl) = await ResolveGitHubReleaseAssetAsync(
                PowerShellLatestReleaseApiUrl,
                IsPowerShellWinX64MsiAsset,
                "PowerShell-*-win-x64.msi",
                ct).ConfigureAwait(false);

            string msiPath = await DownloadFileAsync(downloadUrl, assetName, ct).ConfigureAwait(false);

            ConsoleUi.WriteInfo($"Installing {displayName} silently via msiexec.exe ({assetName})...");
            string[] args =
            [
                "/i",
                msiPath,
                "/qn",
                "/norestart",
                "ADD_EXPLORER_CONTEXT_MENU_OPENPOWERSHELL=1",
                "ADD_FILE_CONTEXT_MENU_RUNPOWERSHELL=1",
                "REGISTER_MANIFEST=1",
                "USE_MU=1",
                "ENABLE_MU=1",
                "ADD_PATH=1"
            ];

            ProcessResult result = await _processRunner
                .RunAsync("msiexec.exe", args, timeout: InstallerExecutionTimeout, cancellationToken: ct)
                .ConfigureAwait(false);

            return BuildInstallerProcessResult(displayName, assetName, result, allowMsiRebootCodes: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new InstallStepResult(
                displayName,
                InstallStatus.Failed,
                $"Direct download fallback for {displayName} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Downloads and installs the latest Windows Terminal MSIX bundle from GitHub Releases via <c>Add-AppxPackage</c>.
    /// </summary>
    public async Task<InstallStepResult> InstallWindowsTerminalAsync(
        string displayName = "Windows Terminal",
        bool dryRun = false,
        CancellationToken ct = default)
    {
        if (dryRun)
        {
            string msg = $"[DryRun] Would download latest Microsoft.WindowsTerminal_*_8wekyb3d8bbwe.msixbundle from '{WindowsTerminalLatestReleaseApiUrl}' and install via Add-AppxPackage.";
            ConsoleUi.WriteInfo(msg);
            return new InstallStepResult(displayName, InstallStatus.DryRun, msg);
        }

        try
        {
            (string assetName, string downloadUrl) = await ResolveGitHubReleaseAssetAsync(
                WindowsTerminalLatestReleaseApiUrl,
                IsWindowsTerminalMsixBundleAsset,
                "Microsoft.WindowsTerminal_*_8wekyb3d8bbwe.msixbundle",
                ct).ConfigureAwait(false);

            string msixBundlePath = await DownloadFileAsync(downloadUrl, assetName, ct).ConfigureAwait(false);

            ConsoleUi.WriteInfo($"Installing {displayName} via Add-AppxPackage ({assetName})...");

            string systemPsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\powershell.exe");

            string shellExe = _processRunner.FindExecutable("powershell.exe", [systemPsPath])
                ?? _processRunner.FindExecutable("pwsh.exe")
                ?? "powershell.exe";

            string escapedBundlePath = msixBundlePath.Replace("'", "''");
            string[] args =
            [
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy",
                "Bypass",
                "-Command",
                $"Add-AppxPackage -Path '{escapedBundlePath}'"
            ];

            ProcessResult result = await _processRunner
                .RunAsync(shellExe, args, timeout: InstallerExecutionTimeout, cancellationToken: ct)
                .ConfigureAwait(false);

            return BuildInstallerProcessResult(displayName, assetName, result, allowMsiRebootCodes: false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new InstallStepResult(
                displayName,
                InstallStatus.Failed,
                $"Direct download fallback for {displayName} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Downloads and silently installs the Visual Studio Code x64 User Installer.
    /// </summary>
    public async Task<InstallStepResult> InstallVSCodeAsync(
        string? downloadUrl = null,
        string displayName = "Visual Studio Code",
        bool dryRun = false,
        CancellationToken ct = default)
    {
        string effectiveUrl = string.IsNullOrWhiteSpace(downloadUrl)
            ? DefaultValues.VSCodeDownloadUrl
            : downloadUrl.Trim();

        const string targetFileName = "VSCodeUserSetup-x64.exe";

        if (dryRun)
        {
            string msg = $"[DryRun] Would download '{effectiveUrl}' to '{targetFileName}' and run silent VS Code installer.";
            ConsoleUi.WriteInfo(msg);
            return new InstallStepResult(displayName, InstallStatus.DryRun, msg);
        }

        try
        {
            string installerPath = await DownloadFileAsync(effectiveUrl, targetFileName, ct).ConfigureAwait(false);

            ConsoleUi.WriteInfo($"Running silent installer for {displayName} ({targetFileName})...");
            string[] args =
            [
                "/VERYSILENT",
                "/NORESTART",
                "/MERGETASKS=!runcode,addcontextmenufiles,addcontextmenufolders,associatewithfiles,addtopath"
            ];

            ProcessResult result = await _processRunner
                .RunAsync(installerPath, args, timeout: InstallerExecutionTimeout, cancellationToken: ct)
                .ConfigureAwait(false);

            return BuildInstallerProcessResult(displayName, targetFileName, result, allowMsiRebootCodes: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new InstallStepResult(
                displayName,
                InstallStatus.Failed,
                $"Direct download fallback for {displayName} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Predicate matching standard 64-bit Git for Windows installers (<c>Git-*-64-bit.exe</c>),
    /// excluding <c>PortableGit</c> and <c>MinGit</c>.
    /// </summary>
    public static bool IsGit64BitInstallerAsset(string assetName) =>
        !string.IsNullOrWhiteSpace(assetName) &&
        assetName.StartsWith("Git-", StringComparison.OrdinalIgnoreCase) &&
        assetName.EndsWith("-64-bit.exe", StringComparison.OrdinalIgnoreCase) &&
        !assetName.Contains("PortableGit", StringComparison.OrdinalIgnoreCase) &&
        !assetName.Contains("MinGit", StringComparison.OrdinalIgnoreCase) &&
        !assetName.EndsWith(".7z.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Predicate matching 64-bit PowerShell 7 MSI installers (<c>PowerShell-*-win-x64.msi</c>).
    /// </summary>
    public static bool IsPowerShellWinX64MsiAsset(string assetName) =>
        !string.IsNullOrWhiteSpace(assetName) &&
        assetName.StartsWith("PowerShell-", StringComparison.OrdinalIgnoreCase) &&
        assetName.EndsWith("-win-x64.msi", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Predicate matching Windows Terminal MSIX bundles (<c>Microsoft.WindowsTerminal_*_8wekyb3d8bbwe.msixbundle</c>).
    /// </summary>
    public static bool IsWindowsTerminalMsixBundleAsset(string assetName) =>
        !string.IsNullOrWhiteSpace(assetName) &&
        assetName.StartsWith("Microsoft.WindowsTerminal_", StringComparison.OrdinalIgnoreCase) &&
        assetName.EndsWith("_8wekyb3d8bbwe.msixbundle", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Parses a GitHub Releases API JSON payload and selects the first asset matching <paramref name="predicate"/>.
    /// </summary>
    public static bool TrySelectGitHubReleaseAsset(
        string releaseJson,
        Func<string, bool> predicate,
        out string assetName,
        out string downloadUrl)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        assetName = string.Empty;
        downloadUrl = string.Empty;

        if (string.IsNullOrWhiteSpace(releaseJson))
        {
            return false;
        }

        using JsonDocument doc = JsonDocument.Parse(releaseJson);
        if (!doc.RootElement.TryGetProperty("assets", out JsonElement assetsElement) ||
            assetsElement.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (JsonElement asset in assetsElement.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string? name = asset.TryGetProperty("name", out JsonElement nameProp) &&
                           nameProp.ValueKind == JsonValueKind.String
                ? nameProp.GetString()
                : null;

            string? url = asset.TryGetProperty("browser_download_url", out JsonElement urlProp) &&
                          urlProp.ValueKind == JsonValueKind.String
                ? urlProp.GetString()
                : null;

            if (!string.IsNullOrWhiteSpace(name) &&
                !string.IsNullOrWhiteSpace(url) &&
                predicate(name))
            {
                assetName = name;
                downloadUrl = url;
                return true;
            }
        }

        return false;
    }

    private async Task<(string AssetName, string DownloadUrl)> ResolveGitHubReleaseAssetAsync(
        string latestReleaseApiUrl,
        Func<string, bool> assetPredicate,
        string patternDescription,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, latestReleaseApiUrl);
        request.Headers.UserAgent.ParseAdd(UserAgentValue);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!TrySelectGitHubReleaseAsset(json, assetPredicate, out string assetName, out string downloadUrl))
        {
            throw new InvalidOperationException(
                $"Could not find a release asset matching '{patternDescription}' from '{latestReleaseApiUrl}'.");
        }

        return (assetName, downloadUrl);
    }

    private async Task<string> DownloadFileAsync(string url, string fileName, CancellationToken ct)
    {
        Directory.CreateDirectory(_downloadDirectory);

        string safeFileName = Path.GetFileName(fileName);
        string destinationPath = Path.Combine(_downloadDirectory, safeFileName);
        string partialPath = $"{destinationPath}.{Guid.NewGuid():N}.part";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgentValue);

        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
        bool interactiveProgress = !Console.IsOutputRedirected;

        if (!interactiveProgress)
        {
            ConsoleUi.WriteInfo($"Downloading {safeFileName}...");
        }

        try
        {
            await using (Stream contentStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fileStream = new FileStream(
                partialPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long downloadedBytes = 0;
                long lastReportTick = 0;
                int lastRenderedWidth = 0;

                while (true)
                {
                    int bytesRead = await contentStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (bytesRead == 0)
                    {
                        break;
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                    downloadedBytes += bytesRead;

                    if (interactiveProgress)
                    {
                        long nowTick = Stopwatch.GetTimestamp();
                        if (Stopwatch.GetElapsedTime(lastReportTick, nowTick).TotalMilliseconds >= 120)
                        {
                            lastReportTick = nowTick;
                            lastRenderedWidth = WriteInlineDownloadProgress(
                                safeFileName,
                                downloadedBytes,
                                totalBytes,
                                lastRenderedWidth);
                        }
                    }
                }

                await fileStream.FlushAsync(ct).ConfigureAwait(false);

                if (interactiveProgress)
                {
                    _ = WriteInlineDownloadProgress(safeFileName, downloadedBytes, totalBytes ?? downloadedBytes, lastRenderedWidth);
                    Console.WriteLine();
                }
                else
                {
                    double mb = downloadedBytes / (1024.0 * 1024.0);
                    ConsoleUi.WriteInfo($"Downloaded {safeFileName} ({mb:F1} MB).");
                }
            }

            File.Move(partialPath, destinationPath, overwrite: true);
            return destinationPath;
        }
        catch
        {
            if (interactiveProgress)
            {
                Console.WriteLine();
            }

            TryDeleteFile(partialPath);
            throw;
        }
    }

    private static int WriteInlineDownloadProgress(
        string fileName,
        long downloadedBytes,
        long? totalBytes,
        int previousWidth)
    {
        double downloadedMb = downloadedBytes / (1024.0 * 1024.0);
        string line;

        if (totalBytes is > 0)
        {
            double totalMb = totalBytes.Value / (1024.0 * 1024.0);
            int percent = (int)Math.Clamp(downloadedBytes * 100L / totalBytes.Value, 0L, 100L);
            line = $"  Downloading {fileName}... {percent,3}% ({downloadedMb:F1} / {totalMb:F1} MB)";
        }
        else
        {
            line = $"  Downloading {fileName}... {downloadedMb:F1} MB";
        }

        string padded = line.Length < previousWidth
            ? line.PadRight(previousWidth)
            : line;

        try
        {
            Console.Write($"\r{padded}");
        }
        catch (IOException)
        {
            // Ignore console output failures in headless environments.
        }

        return line.Length;
    }

    private static InstallStepResult BuildInstallerProcessResult(
        string displayName,
        string installerLabel,
        ProcessResult result,
        bool allowMsiRebootCodes)
    {
        bool rebootRequired = allowMsiRebootCodes && result.ExitCode is 3010 or 1641;
        if (result.IsSuccess || rebootRequired)
        {
            string rebootSuffix = rebootRequired ? " (a system restart may be required to finalize)" : string.Empty;
            string message = $"Installed {displayName} via direct HTTPS installer ({installerLabel}){rebootSuffix}.";
            ConsoleUi.WriteSuccess(message);
            return new InstallStepResult(displayName, InstallStatus.Installed, message);
        }

        string errSummary = !string.IsNullOrWhiteSpace(result.StdErr)
            ? result.StdErr.Trim()
            : result.StdOut.Trim();

        string detail = string.IsNullOrWhiteSpace(errSummary) ? "." : $": {errSummary}";
        string failureMessage = $"Silent installer '{installerLabel}' for {displayName} exited with code {result.ExitCode}{detail}";
        ConsoleUi.WriteError(failureMessage);
        return new InstallStepResult(displayName, InstallStatus.Failed, failureMessage);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(15)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgentValue);
        return client;
    }
}
