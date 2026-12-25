using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Installers;

/// <summary>
/// Checks, installs, and updates Windows developer prerequisites and CLIs
/// (<c>Git</c>, <c>PowerShell 7</c>, <c>Windows Terminal</c>, <c>Visual Studio Code</c>,
/// <c>Node.js LTS</c>, <c>GitHub CLI (gh)</c>, <c>GitLab CLI (glab)</c>, and <c>Bright Data CLI (bdata)</c>)
/// using <see cref="WingetHelper"/>, <see cref="DirectDownloadFallback"/>, and <c>npm</c>.
/// </summary>
public sealed class SoftwareInstallerService
{
    public const string BrightDataDisplayName = "Bright Data CLI (bdata)";

    private static readonly TimeSpan NpmInstallTimeout = TimeSpan.FromMinutes(10);

    private sealed record PrerequisiteSpec(
        string DisplayName,
        string PackageId,
        string CommandName,
        string ToggleName,
        Func<InstallerConfig, bool> IsEnabled,
        string[] CandidatePaths);

    private static readonly PrerequisiteSpec[] PrerequisiteSpecs =
    [
        new PrerequisiteSpec(
            DisplayName: "Git for Windows",
            PackageId: DirectDownloadFallback.GitPackageId,
            CommandName: "git",
            ToggleName: nameof(InstallerConfig.InstallGit),
            IsEnabled: static cfg => cfg.InstallGit,
            CandidatePaths:
            [
                @"C:\Program Files\Git\cmd\git.exe",
                @"%LOCALAPPDATA%\Programs\Git\cmd\git.exe"
            ]),
        new PrerequisiteSpec(
            DisplayName: "PowerShell 7",
            PackageId: DirectDownloadFallback.PowerShellPackageId,
            CommandName: "pwsh",
            ToggleName: nameof(InstallerConfig.InstallPowerShell7),
            IsEnabled: static cfg => cfg.InstallPowerShell7,
            CandidatePaths:
            [
                @"C:\Program Files\PowerShell\7\pwsh.exe",
                @"%LOCALAPPDATA%\Microsoft\WindowsApps\pwsh.exe"
            ]),
        new PrerequisiteSpec(
            DisplayName: "Windows Terminal",
            PackageId: DirectDownloadFallback.WindowsTerminalPackageId,
            CommandName: "wt",
            ToggleName: nameof(InstallerConfig.InstallWindowsTerminal),
            IsEnabled: static cfg => cfg.InstallWindowsTerminal,
            CandidatePaths:
            [
                @"%LOCALAPPDATA%\Microsoft\WindowsApps\wt.exe"
            ]),
        new PrerequisiteSpec(
            DisplayName: "Visual Studio Code",
            PackageId: DirectDownloadFallback.VSCodePackageId,
            CommandName: "code",
            ToggleName: nameof(InstallerConfig.InstallVSCode),
            IsEnabled: static cfg => cfg.InstallVSCode,
            CandidatePaths:
            [
                @"%LOCALAPPDATA%\Programs\Microsoft VS Code\bin\code.cmd",
                @"C:\Program Files\Microsoft VS Code\bin\code.cmd"
            ]),
        new PrerequisiteSpec(
            DisplayName: "Node.js LTS",
            PackageId: DirectDownloadFallback.NodeJsPackageId,
            CommandName: "node",
            ToggleName: nameof(InstallerConfig.InstallNodeJs),
            IsEnabled: static cfg => cfg.InstallNodeJs,
            CandidatePaths:
            [
                @"C:\Program Files\nodejs\node.exe",
                @"%LOCALAPPDATA%\Programs\nodejs\node.exe"
            ]),
        new PrerequisiteSpec(
            DisplayName: "GitHub CLI (gh)",
            PackageId: DirectDownloadFallback.GitHubCliPackageId,
            CommandName: "gh",
            ToggleName: nameof(InstallerConfig.InstallGitHubCli),
            IsEnabled: static cfg => cfg.InstallGitHubCli,
            CandidatePaths:
            [
                @"C:\Program Files\GitHub CLI\gh.exe",
                @"%LOCALAPPDATA%\Programs\GitHub CLI\gh.exe"
            ]),
        new PrerequisiteSpec(
            DisplayName: "GitLab CLI (glab)",
            PackageId: DirectDownloadFallback.GitLabCliPackageId,
            CommandName: "glab",
            ToggleName: nameof(InstallerConfig.InstallGitLabCli),
            IsEnabled: static cfg => cfg.InstallGitLabCli,
            CandidatePaths:
            [
                @"%LOCALAPPDATA%\Programs\glab\glab.exe",
                @"C:\Program Files\glab\glab.exe",
                @"C:\Program Files (x86)\glab\glab.exe"
            ])
    ];

    private static readonly string[] NpmCandidatePaths =
    [
        @"C:\Program Files\nodejs\npm.cmd",
        @"%LOCALAPPDATA%\Programs\nodejs\npm.cmd"
    ];

    private static readonly string[] BrightDataCandidatePaths =
    [
        @"%APPDATA%\npm\bdata.cmd",
        @"%APPDATA%\npm\bdata.ps1",
        @"%APPDATA%\npm\bdata"
    ];

    private readonly IProcessRunner _processRunner;
    private readonly WingetHelper _wingetHelper;
    private readonly DirectDownloadFallback _directDownloadFallback;
    private readonly bool _isIsolatedRun;

    public SoftwareInstallerService(
        IProcessRunner processRunner,
        HttpClient? httpClient = null,
        string? downloadDirectory = null,
        string? localAppDataDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _processRunner = processRunner;
        _wingetHelper = new WingetHelper(processRunner);
        _directDownloadFallback = new DirectDownloadFallback(processRunner, httpClient, downloadDirectory, localAppDataDirectory);
        _isIsolatedRun = !string.IsNullOrWhiteSpace(localAppDataDirectory);
    }

    /// <summary>
    /// Checks and installs (or updates when <see cref="InstallerConfig.UpdateOnly"/> is enabled)
    /// all configured prerequisite applications and CLIs in order.
    /// </summary>
    public async Task<IReadOnlyList<InstallStepResult>> InstallPrerequisitesAsync(
        InstallerConfig config,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        var results = new List<InstallStepResult>(PrerequisiteSpecs.Length + 1);

        if (config.SkipPrereqs)
        {
            ConsoleUi.WriteInfo("Skipping prerequisite checks (--skip-prereqs).");
            foreach (PrerequisiteSpec spec in PrerequisiteSpecs)
            {
                results.Add(new InstallStepResult(
                    spec.DisplayName,
                    InstallStatus.Skipped,
                    "Skipped (--skip-prereqs)."));
            }

            results.Add(new InstallStepResult(
                BrightDataDisplayName,
                InstallStatus.Skipped,
                "Skipped (--skip-prereqs)."));

            return results;
        }

        foreach (PrerequisiteSpec spec in PrerequisiteSpecs)
        {
            ct.ThrowIfCancellationRequested();
            InstallStepResult stepResult = await ProcessPrerequisiteAsync(spec, config, ct).ConfigureAwait(false);
            results.Add(stepResult);
        }

        ct.ThrowIfCancellationRequested();
        InstallStepResult bdataResult = await ProcessBrightDataCliAsync(config, ct).ConfigureAwait(false);
        results.Add(bdataResult);

        return results;
    }

    private async Task<InstallStepResult> ProcessBrightDataCliAsync(
        InstallerConfig config,
        CancellationToken ct)
    {
        if (!config.InstallBrightDataCli)
        {
            const string skipMsg = "Skipped by configuration (InstallBrightDataCli=false).";
            ConsoleUi.WriteInfo($"Skipping {BrightDataDisplayName} (InstallBrightDataCli=false).");
            return new InstallStepResult(BrightDataDisplayName, InstallStatus.Skipped, skipMsg);
        }

        string packageName = string.IsNullOrWhiteSpace(config.BrightDataCliPackage)
            ? DefaultValues.BrightDataCliPackage
            : config.BrightDataCliPackage.Trim();

        string? existingBdata = _processRunner.FindExecutable("bdata", BrightDataCandidatePaths);

        if (existingBdata is not null && !config.UpdateOnly)
        {
            const string alreadyMsg = "Bright Data CLI (bdata) is already installed.";
            ConsoleUi.WriteSuccess($"{alreadyMsg} ({existingBdata})");
            return new InstallStepResult(BrightDataDisplayName, InstallStatus.AlreadyInstalled, alreadyMsg, existingBdata);
        }

        if (existingBdata is null && config.UpdateOnly)
        {
            const string skipUpdateMsg = "Bright Data CLI (bdata) is not installed; skipped in --update-only mode.";
            ConsoleUi.WriteInfo(skipUpdateMsg);
            return new InstallStepResult(BrightDataDisplayName, InstallStatus.Skipped, skipUpdateMsg);
        }

        bool isUpgrade = existingBdata is not null && config.UpdateOnly;
        string packageSpec = isUpgrade && !packageName.Contains("@latest", StringComparison.OrdinalIgnoreCase)
            ? $"{packageName}@latest"
            : packageName;

        if (config.DryRun)
        {
            string action = isUpgrade ? "update" : "install";
            string dryMsg = $"[DryRun] Would {action} {BrightDataDisplayName} via 'npm install -g {packageSpec}'.";
            ConsoleUi.WriteInfo(dryMsg);
            return new InstallStepResult(BrightDataDisplayName, InstallStatus.DryRun, dryMsg, existingBdata);
        }

        string? npmPath = _processRunner.FindExecutable("npm", NpmCandidatePaths);
        if (string.IsNullOrWhiteSpace(npmPath))
        {
            const string noNpmMsg = "npm was not found on PATH; install Node.js LTS first, then re-run to install Bright Data CLI (bdata).";
            ConsoleUi.WriteWarning(noNpmMsg);
            return new InstallStepResult(BrightDataDisplayName, InstallStatus.Failed, noNpmMsg);
        }

        ConsoleUi.WriteInfo($"{(isUpgrade ? "Updating" : "Installing")} {BrightDataDisplayName} via npm ('npm install -g {packageSpec}')...");
        ProcessResult npmResult = await _processRunner
            .RunAsync(npmPath, ["install", "-g", packageSpec], timeout: NpmInstallTimeout, cancellationToken: ct)
            .ConfigureAwait(false);

        if (!npmResult.IsSuccess)
        {
            string detail = !string.IsNullOrWhiteSpace(npmResult.StdErr)
                ? npmResult.StdErr.Trim()
                : npmResult.StdOut.Trim();
            string suffix = string.IsNullOrWhiteSpace(detail) ? "." : $": {detail.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0]}";
            string failMsg = $"Failed to {(isUpgrade ? "update" : "install")} {BrightDataDisplayName} via npm (exit {npmResult.ExitCode}){suffix}";
            ConsoleUi.WriteWarning(failMsg);
            return new InstallStepResult(BrightDataDisplayName, InstallStatus.Failed, failMsg);
        }

        if (!_isIsolatedRun)
        {
            string npmGlobalBin = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "npm");
            if (Directory.Exists(npmGlobalBin))
            {
                PathRefresher.EnsureUserPathContains(npmGlobalBin, dryRun: false);
            }

            PathRefresher.RefreshProcessPath();
        }

        string? resolvedBdata = _processRunner.FindExecutable("bdata", BrightDataCandidatePaths) ?? existingBdata;
        InstallStatus status = isUpgrade ? InstallStatus.Updated : InstallStatus.Installed;
        string successMsg = isUpgrade
            ? $"Updated {BrightDataDisplayName} via npm ({packageSpec})."
            : $"Installed {BrightDataDisplayName} via npm ({packageSpec}).";
        ConsoleUi.WriteSuccess(successMsg);
        return new InstallStepResult(BrightDataDisplayName, status, successMsg, resolvedBdata);
    }

    private async Task<InstallStepResult> ProcessPrerequisiteAsync(
        PrerequisiteSpec spec,
        InstallerConfig config,
        CancellationToken ct)
    {
        if (!spec.IsEnabled(config))
        {
            string skipMsg = $"Skipped by configuration ({spec.ToggleName}=false).";
            ConsoleUi.WriteInfo($"Skipping {spec.DisplayName} ({spec.ToggleName}=false).");
            return new InstallStepResult(spec.DisplayName, InstallStatus.Skipped, skipMsg);
        }

        string? existingPath = LocatePrerequisite(spec);

        // Already present and not in --update-only mode
        if (existingPath is not null && !config.UpdateOnly)
        {
            string message = $"{spec.DisplayName} is already installed.";
            ConsoleUi.WriteSuccess($"{message} ({existingPath})");
            return new InstallStepResult(spec.DisplayName, InstallStatus.AlreadyInstalled, message, existingPath);
        }

        // In --update-only mode when prerequisite is not currently installed
        if (existingPath is null && config.UpdateOnly)
        {
            string skipUpdateMsg = $"{spec.DisplayName} is not installed; skipped in --update-only mode.";
            ConsoleUi.WriteInfo(skipUpdateMsg);
            return new InstallStepResult(spec.DisplayName, InstallStatus.Skipped, skipUpdateMsg);
        }

        bool isUpgrade = existingPath is not null && config.UpdateOnly;

        if (config.DryRun)
        {
            string action = isUpgrade ? "upgrade" : "install";
            string dryRunMessage = $"[DryRun] Would {action} {spec.DisplayName} ({spec.PackageId}) via winget or direct HTTPS fallback.";
            ConsoleUi.WriteInfo(dryRunMessage);
            return new InstallStepResult(spec.DisplayName, InstallStatus.DryRun, dryRunMessage, existingPath);
        }

        // 1. Primary path: winget
        InstallStepResult wingetResult = await _wingetHelper.InstallOrUpgradeAsync(
            spec.PackageId,
            spec.DisplayName,
            upgradeIfPresent: isUpgrade,
            dryRun: false,
            ct: ct).ConfigureAwait(false);

        if (wingetResult.IsSuccess)
        {
            PathRefresher.RefreshProcessPath();
            string? resolvedPath = LocatePrerequisite(spec) ?? existingPath;
            return wingetResult with { VersionOrPath = resolvedPath };
        }

        // 2. Fallback path: direct HTTPS silent installer
        ConsoleUi.WriteWarning(
            $"winget could not {(isUpgrade ? "upgrade" : "install")} {spec.DisplayName} ({wingetResult.Message}). Falling back to direct HTTPS download...");

        InstallStepResult fallbackResult = await _directDownloadFallback.InstallByPackageIdAsync(
            spec.PackageId,
            spec.DisplayName,
            config,
            dryRun: false,
            ct: ct).ConfigureAwait(false);

        if (fallbackResult.IsSuccess)
        {
            PathRefresher.RefreshProcessPath();
            string? resolvedPath = LocatePrerequisite(spec) ?? existingPath;
            InstallStatus finalStatus = isUpgrade && fallbackResult.Status == InstallStatus.Installed
                ? InstallStatus.Updated
                : fallbackResult.Status;

            return fallbackResult with
            {
                Status = finalStatus,
                VersionOrPath = resolvedPath
            };
        }

        return fallbackResult;
    }

    private string? LocatePrerequisite(PrerequisiteSpec spec) =>
        _processRunner.FindExecutable(spec.CommandName, spec.CandidatePaths);
}
