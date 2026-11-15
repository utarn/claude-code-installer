using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Installers;

/// <summary>
/// Checks, installs, and updates Windows developer prerequisites
/// (<c>Git</c>, <c>PowerShell 7</c>, <c>Windows Terminal</c>, and <c>Visual Studio Code</c>)
/// using <see cref="WingetHelper"/> with automatic fallback to <see cref="DirectDownloadFallback"/>.
/// </summary>
public sealed class SoftwareInstallerService
{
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
            ])
    ];

    private readonly IProcessRunner _processRunner;
    private readonly WingetHelper _wingetHelper;
    private readonly DirectDownloadFallback _directDownloadFallback;

    public SoftwareInstallerService(
        IProcessRunner processRunner,
        HttpClient? httpClient = null,
        string? downloadDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _processRunner = processRunner;
        _wingetHelper = new WingetHelper(processRunner);
        _directDownloadFallback = new DirectDownloadFallback(processRunner, httpClient, downloadDirectory);
    }

    /// <summary>
    /// Checks and installs (or updates when <see cref="InstallerConfig.UpdateOnly"/> is enabled)
    /// all configured prerequisite applications in order.
    /// </summary>
    public async Task<IReadOnlyList<InstallStepResult>> InstallPrerequisitesAsync(
        InstallerConfig config,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        var results = new List<InstallStepResult>(PrerequisiteSpecs.Length);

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

            return results;
        }

        foreach (PrerequisiteSpec spec in PrerequisiteSpecs)
        {
            ct.ThrowIfCancellationRequested();
            InstallStepResult stepResult = await ProcessPrerequisiteAsync(spec, config, ct).ConfigureAwait(false);
            results.Add(stepResult);
        }

        return results;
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
