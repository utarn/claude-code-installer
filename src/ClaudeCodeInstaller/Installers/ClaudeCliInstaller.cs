using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Installers;

/// <summary>
/// Installs or updates the native Claude Code CLI (<c>claude.exe</c>) and ensures
/// <c>%USERPROFILE%\.local\bin</c> is present on the user and current process <c>PATH</c>.
/// </summary>
public sealed class ClaudeCliInstaller
{
    public const string ComponentDisplayName = "Claude Code CLI";
    public const string FallbackCmdInstallUrl = "https://claude.ai/install.cmd";
    public const string ClaudeWingetPackageId = "Anthropic.ClaudeCode";

    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan UpdateTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(30);

    private readonly IProcessRunner _processRunner;
    private readonly string _userProfileDir;
    private readonly bool _hasCustomUserProfile;
    private readonly WingetHelper _wingetHelper;

    public ClaudeCliInstaller(IProcessRunner processRunner, string? userProfileDir = null)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _processRunner = processRunner;

        string systemUserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfileDir))
        {
            _userProfileDir = userProfileDir;
            _hasCustomUserProfile = !PathRefresher
                .NormalizeDirectoryPath(userProfileDir)
                .Equals(PathRefresher.NormalizeDirectoryPath(systemUserProfile), StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            _userProfileDir = systemUserProfile;
            _hasCustomUserProfile = false;
        }

        _wingetHelper = new WingetHelper(processRunner);
    }

    /// <summary>
    /// Gets the expected <c>%USERPROFILE%\.local\bin</c> directory for native Claude Code installations.
    /// </summary>
    public string LocalBinDirectory => Path.Combine(_userProfileDir, ".local", "bin");

    /// <summary>
    /// Resolves the path to the <c>claude</c> executable via <c>PATH</c> or <c>%USERPROFILE%\.local\bin\claude.exe</c>.
    /// </summary>
    public string? ResolveClaudeExecutablePath()
    {
        string localBinExe = Path.Combine(LocalBinDirectory, "claude.exe");
        string localBinCmd = Path.Combine(LocalBinDirectory, "claude.cmd");

        string? found = _processRunner.FindExecutable("claude", [localBinExe, localBinCmd]);
        if (!string.IsNullOrWhiteSpace(found))
        {
            return found;
        }

        if (_hasCustomUserProfile && File.Exists(localBinExe))
        {
            return Path.GetFullPath(localBinExe);
        }

        return null;
    }

    /// <summary>
    /// Installs Claude Code CLI (if missing) or updates an existing installation (<c>claude update</c>),
    /// ensuring <c>%USERPROFILE%\.local\bin</c> is registered on <c>PATH</c>.
    /// </summary>
    public async Task<InstallStepResult> InstallOrUpdateClaudeAsync(
        InstallerConfig config,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!config.InstallClaudeCode)
        {
            const string skipMsg = "Skipped by configuration (InstallClaudeCode=false).";
            ConsoleUi.WriteInfo("Skipping Claude Code CLI installation (InstallClaudeCode=false).");
            return new InstallStepResult(ComponentDisplayName, InstallStatus.Skipped, skipMsg);
        }

        string? existingClaude = ResolveClaudeExecutablePath();
        string scriptUrl = string.IsNullOrWhiteSpace(config.ClaudeInstallScriptUrl)
            ? DefaultValues.ClaudeInstallScriptUrl
            : config.ClaudeInstallScriptUrl.Trim();

        if (config.DryRun)
        {
            string dryMessage = existingClaude is not null
                ? $"[DryRun] Would run 'claude update' using '{existingClaude}', ensure '{LocalBinDirectory}' is on User PATH, and query 'claude --version'."
                : $"[DryRun] Would install Claude Code CLI via 'irm ''{scriptUrl}'' | iex' and ensure '{LocalBinDirectory}' is on User PATH.";

            ConsoleUi.WriteInfo(dryMessage);
            return new InstallStepResult(ComponentDisplayName, InstallStatus.DryRun, dryMessage, existingClaude);
        }

        if (existingClaude is not null)
        {
            return await UpdateExistingClaudeAsync(existingClaude, ct).ConfigureAwait(false);
        }

        return await InstallFreshClaudeAsync(scriptUrl, ct).ConfigureAwait(false);
    }

    private async Task<InstallStepResult> UpdateExistingClaudeAsync(string existingClaudePath, CancellationToken ct)
    {
        EnsureLocalBinOnPath(dryRun: false);

        ConsoleUi.WriteInfo($"Claude Code CLI found at '{existingClaudePath}'. Checking for updates ('claude update')...");

        ProcessResult updateResult = await _processRunner
            .RunAsync(existingClaudePath, ["update"], timeout: UpdateTimeout, cancellationToken: ct)
            .ConfigureAwait(false);

        string combinedUpdateOutput = $"{updateResult.StdOut}\n{updateResult.StdErr}";
        bool alreadyUpToDate = OutputIndicatesAlreadyUpToDate(combinedUpdateOutput);

        if (!updateResult.IsSuccess && !alreadyUpToDate)
        {
            ConsoleUi.WriteWarning(
                $"'claude update' exited with code {updateResult.ExitCode} (continuing with existing installation).");
        }

        string effectiveClaudePath = ResolveClaudeExecutablePath() ?? existingClaudePath;
        string? version = await TryQueryClaudeVersionAsync(effectiveClaudePath, ct).ConfigureAwait(false);
        string versionOrPath = !string.IsNullOrWhiteSpace(version) ? version : effectiveClaudePath;

        if (updateResult.IsSuccess && !alreadyUpToDate)
        {
            string updatedMsg = !string.IsNullOrWhiteSpace(version)
                ? $"Updated Claude Code CLI ({version})."
                : $"Updated Claude Code CLI ({effectiveClaudePath}).";
            ConsoleUi.WriteSuccess(updatedMsg);
            return new InstallStepResult(ComponentDisplayName, InstallStatus.Updated, updatedMsg, versionOrPath);
        }

        string currentMsg = !string.IsNullOrWhiteSpace(version)
            ? $"Claude Code CLI is installed and up to date ({version})."
            : $"Claude Code CLI is installed ({effectiveClaudePath}).";
        ConsoleUi.WriteSuccess(currentMsg);
        return new InstallStepResult(ComponentDisplayName, InstallStatus.AlreadyInstalled, currentMsg, versionOrPath);
    }

    private async Task<InstallStepResult> InstallFreshClaudeAsync(string scriptUrl, CancellationToken ct)
    {
        var failureReasons = new List<string>(3);

        // Method 1: Official native PowerShell installer (`irm '<url>' | iex`)
        ConsoleUi.WriteInfo($"Installing Claude Code CLI via PowerShell ('{scriptUrl}')...");
        ProcessResult psResult = await RunPowerShellInstallScriptAsync(scriptUrl, ct).ConfigureAwait(false);

        bool installed = psResult.IsSuccess;
        string installMethodLabel = "native PowerShell installer";

        if (!installed)
        {
            string psError = SummarizeFailure(psResult);
            failureReasons.Add($"PowerShell script ({psResult.ExitCode}{psError})");
            ConsoleUi.WriteWarning(
                $"PowerShell installer failed (exit {psResult.ExitCode}). Falling back to '{FallbackCmdInstallUrl}'...");

            // Method 2: Official CMD installer (`https://claude.ai/install.cmd`)
            ProcessResult cmdResult = await RunCmdInstallerFallbackAsync(ct).ConfigureAwait(false);
            if (cmdResult.IsSuccess)
            {
                installed = true;
                installMethodLabel = "install.cmd fallback";
            }
            else
            {
                string cmdError = SummarizeFailure(cmdResult);
                failureReasons.Add($"install.cmd ({cmdResult.ExitCode}{cmdError})");
                ConsoleUi.WriteWarning(
                    $"CMD installer failed (exit {cmdResult.ExitCode}). Falling back to winget ({ClaudeWingetPackageId})...");

                // Method 3: Winget (`Anthropic.ClaudeCode`)
                InstallStepResult wingetResult = await _wingetHelper.InstallOrUpgradeAsync(
                    ClaudeWingetPackageId,
                    ComponentDisplayName,
                    upgradeIfPresent: false,
                    dryRun: false,
                    ct: ct).ConfigureAwait(false);

                if (wingetResult.IsSuccess)
                {
                    installed = true;
                    installMethodLabel = $"winget ({ClaudeWingetPackageId})";
                }
                else
                {
                    failureReasons.Add($"winget ({wingetResult.Message})");
                }
            }
        }

        if (!installed)
        {
            string failMessage =
                $"Failed to install Claude Code CLI after all methods: {string.Join("; ", failureReasons)}.";
            ConsoleUi.WriteError(failMessage);
            return new InstallStepResult(ComponentDisplayName, InstallStatus.Failed, failMessage);
        }

        EnsureLocalBinOnPath(dryRun: false);

        string? resolvedClaudePath = ResolveClaudeExecutablePath();
        string queryTarget = resolvedClaudePath ?? Path.Combine(LocalBinDirectory, "claude.exe");
        string? version = resolvedClaudePath is not null
            ? await TryQueryClaudeVersionAsync(queryTarget, ct).ConfigureAwait(false)
            : null;

        string? versionOrPath = !string.IsNullOrWhiteSpace(version) ? version : resolvedClaudePath;
        string suffix = !string.IsNullOrWhiteSpace(version) ? $" ({version})" : string.Empty;
        string successMessage = $"Installed Claude Code CLI via {installMethodLabel}{suffix}.";
        ConsoleUi.WriteSuccess(successMessage);

        return new InstallStepResult(ComponentDisplayName, InstallStatus.Installed, successMessage, versionOrPath);
    }

    private Task<ProcessResult> RunPowerShellInstallScriptAsync(string scriptUrl, CancellationToken ct)
    {
        string[] pwshCandidates =
        [
            @"C:\Program Files\PowerShell\7\pwsh.exe",
            @"%LOCALAPPDATA%\Microsoft\WindowsApps\pwsh.exe"
        ];

        string systemWinPs = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            @"WindowsPowerShell\v1.0\powershell.exe");

        string shellExe = _processRunner.FindExecutable("pwsh", pwshCandidates)
            ?? _processRunner.FindExecutable("powershell", [systemWinPs])
            ?? "powershell";

        string escapedUrl = scriptUrl.Replace("'", "''");
        string[] args =
        [
            "-NoProfile",
            "-NonInteractive",
            "-ExecutionPolicy",
            "Bypass",
            "-Command",
            $"irm '{escapedUrl}' | iex"
        ];

        return _processRunner.RunAsync(shellExe, args, timeout: InstallTimeout, cancellationToken: ct);
    }

    private async Task<ProcessResult> RunCmdInstallerFallbackAsync(CancellationToken ct)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ClaudeCodeInstaller");
        try
        {
            Directory.CreateDirectory(tempDir);
        }
        catch
        {
            // Ignore if temp directory cannot be pre-created; curl or mock runner handles execution.
        }

        string tempCmdPath = Path.Combine(tempDir, $"claude-install-{Guid.NewGuid():N}.cmd");
        string cmdLine = $"curl.exe -fsSL \"{FallbackCmdInstallUrl}\" -o \"{tempCmdPath}\" && call \"{tempCmdPath}\"";

        try
        {
            return await _processRunner
                .RunAsync("cmd.exe", ["/d", "/s", "/c", cmdLine], timeout: InstallTimeout, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (File.Exists(tempCmdPath))
                {
                    File.Delete(tempCmdPath);
                }
            }
            catch
            {
                // Best-effort cleanup of temporary batch installer.
            }
        }
    }

    private async Task<string?> TryQueryClaudeVersionAsync(string claudeExecutable, CancellationToken ct)
    {
        try
        {
            ProcessResult result = await _processRunner
                .RunAsync(claudeExecutable, ["--version"], timeout: VersionTimeout, cancellationToken: ct)
                .ConfigureAwait(false);

            if (!result.IsSuccess || string.IsNullOrWhiteSpace(result.StdOut))
            {
                return null;
            }

            return result.StdOut
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private void EnsureLocalBinOnPath(bool dryRun)
    {
        string localBin = LocalBinDirectory;

        if (!_hasCustomUserProfile)
        {
            bool added = PathRefresher.EnsureUserPathContains(localBin, dryRun);
            if (added && !dryRun)
            {
                ConsoleUi.WriteInfo($"Added '{localBin}' to User PATH.");
            }

            if (!dryRun)
            {
                PathRefresher.RefreshProcessPath();
            }
        }
        else if (!dryRun)
        {
            // In isolated custom userProfileDir runs (e.g. unit tests), refresh process PATH
            // and append the test localBin without mutating the host machine's HKCU\Environment\Path.
            string refreshed = PathRefresher.RefreshProcessPath();
            if (!PathRefresher.ContainsDirectory(refreshed, localBin))
            {
                string updated = string.IsNullOrWhiteSpace(refreshed)
                    ? localBin
                    : $"{refreshed.TrimEnd(';')};{localBin}";
                Environment.SetEnvironmentVariable("PATH", updated, EnvironmentVariableTarget.Process);
            }
        }
    }

    private static bool OutputIndicatesAlreadyUpToDate(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return false;
        }

        return output.Contains("already up to date", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("already up-to-date", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("already on the latest", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("up to date", StringComparison.OrdinalIgnoreCase);
    }

    private static string SummarizeFailure(ProcessResult result)
    {
        string raw = !string.IsNullOrWhiteSpace(result.StdErr) ? result.StdErr : result.StdOut;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string? firstLine = raw
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();

        return string.IsNullOrWhiteSpace(firstLine) ? string.Empty : $": {firstLine}";
    }
}
