using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Installers;

/// <summary>
/// Executes silent package installations and upgrades via Windows Package Manager (<c>winget.exe</c>).
/// </summary>
public sealed class WingetHelper
{
    /// <summary>
    /// <c>APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE</c> (<c>0x8A15002B</c> / <c>-1978335189</c>):
    /// returned by <c>winget</c> when the package is already installed at the latest applicable version.
    /// </summary>
    public const int NoApplicableUpgradeExitCode = unchecked((int)0x8A15002B);

    /// <summary>
    /// <c>APPINSTALLER_CLI_ERROR_PACKAGE_ALREADY_INSTALLED</c> (<c>0x8A150061</c> / <c>-1978335135</c>):
    /// returned by <c>winget</c> when an existing installation satisfies the request.
    /// </summary>
    public const int PackageAlreadyInstalledExitCode = unchecked((int)0x8A150061);

    private static readonly string[] WingetCandidatePaths =
    [
        @"%LOCALAPPDATA%\Microsoft\WindowsApps\winget.exe",
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft",
            "WindowsApps",
            "winget.exe")
    ];

    private static readonly TimeSpan DefaultWingetTimeout = TimeSpan.FromMinutes(10);

    private readonly IProcessRunner _processRunner;

    public WingetHelper(IProcessRunner processRunner)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _processRunner = processRunner;
    }

    /// <summary>
    /// Resolves the path to <c>winget.exe</c> using <see cref="IProcessRunner"/> and known App Execution Alias paths.
    /// </summary>
    public string? FindWingetPath() =>
        _processRunner.FindExecutable("winget.exe", WingetCandidatePaths)
        ?? _processRunner.FindExecutable("winget", WingetCandidatePaths);

    /// <summary>
    /// Installs or upgrades a package silently via <c>winget</c>.
    /// </summary>
    public async Task<InstallStepResult> InstallOrUpgradeAsync(
        string packageId,
        string displayName,
        bool upgradeIfPresent,
        bool dryRun,
        CancellationToken ct = default,
        IReadOnlyList<string>? extraArguments = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        string subcommand = upgradeIfPresent ? "upgrade" : "install";
        string[] args =
        [
            subcommand,
            "--id",
            packageId,
            "-e",
            "--accept-source-agreements",
            "--accept-package-agreements",
            "--disable-interactivity"
        ];

        if (extraArguments is not null && extraArguments.Count > 0)
        {
            args = [.. args, .. extraArguments];
        }

        if (dryRun)
        {
            string actionVerb = upgradeIfPresent ? "upgrade" : "install";
            string dryRunMessage = $"[DryRun] Would {actionVerb} {displayName} via 'winget {string.Join(' ', args)}'.";
            ConsoleUi.WriteInfo(dryRunMessage);
            return new InstallStepResult(displayName, InstallStatus.DryRun, dryRunMessage);
        }

        string? wingetPath = FindWingetPath();
        if (string.IsNullOrWhiteSpace(wingetPath))
        {
            return new InstallStepResult(
                displayName,
                InstallStatus.Failed,
                $"winget.exe was not found on PATH or at '%LOCALAPPDATA%\\Microsoft\\WindowsApps\\winget.exe'.");
        }

        ConsoleUi.WriteInfo($"{(upgradeIfPresent ? "Upgrading" : "Installing")} {displayName} via winget ({packageId})...");

        ProcessResult result = await _processRunner
            .RunAsync(wingetPath, args, timeout: DefaultWingetTimeout, cancellationToken: ct)
            .ConfigureAwait(false);

        if (IsAlreadyUpToDateExitCode(result.ExitCode) ||
            (result.IsSuccess && upgradeIfPresent && OutputIndicatesNoUpgradeAvailable(result.StdOut)))
        {
            string message = $"{displayName} is already installed and up to date.";
            ConsoleUi.WriteSuccess(message);
            return new InstallStepResult(displayName, InstallStatus.AlreadyInstalled, message);
        }

        if (result.IsSuccess)
        {
            InstallStatus status = upgradeIfPresent ? InstallStatus.Updated : InstallStatus.Installed;
            string verb = upgradeIfPresent ? "Updated" : "Installed";
            string message = $"{verb} {displayName} via winget ({packageId}).";
            ConsoleUi.WriteSuccess(message);
            return new InstallStepResult(displayName, status, message);
        }

        string detail = ExtractConciseFailureDetail(result);
        return new InstallStepResult(
            displayName,
            InstallStatus.Failed,
            $"winget {subcommand} for '{packageId}' exited with code {result.ExitCode}{detail}");
    }

    /// <summary>
    /// Uninstalls a package silently via <c>winget</c>.
    /// </summary>
    public async Task<InstallStepResult> UninstallAsync(
        string packageId,
        string displayName,
        bool dryRun,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        string[] args =
        [
            "uninstall",
            "--id",
            packageId,
            "--exact",
            "--silent",
            "--accept-source-agreements",
            "--disable-interactivity"
        ];

        if (dryRun)
        {
            string dryRunMessage = $"[DryRun] Would uninstall {displayName} via 'winget {string.Join(' ', args)}'.";
            ConsoleUi.WriteInfo(dryRunMessage);
            return new InstallStepResult(displayName, InstallStatus.DryRun, dryRunMessage);
        }

        string? wingetPath = FindWingetPath();
        if (string.IsNullOrWhiteSpace(wingetPath))
        {
            return new InstallStepResult(
                displayName,
                InstallStatus.Failed,
                "winget.exe was not found on PATH or at '%LOCALAPPDATA%\\Microsoft\\WindowsApps\\winget.exe'.");
        }

        ConsoleUi.WriteInfo($"Uninstalling {displayName} via winget ({packageId})...");
        ProcessResult result = await _processRunner
            .RunAsync(wingetPath, args, timeout: DefaultWingetTimeout, cancellationToken: ct)
            .ConfigureAwait(false);

        if (result.IsSuccess)
        {
            string message = $"Uninstalled {displayName} via winget ({packageId}).";
            ConsoleUi.WriteSuccess(message);
            return new InstallStepResult(displayName, InstallStatus.Installed, message);
        }

        string detail = ExtractConciseFailureDetail(result);
        return new InstallStepResult(
            displayName,
            InstallStatus.Failed,
            $"winget uninstall for '{packageId}' exited with code {result.ExitCode}{detail}");
    }

    /// <summary>
    /// Determines whether the exit code indicates the package is already installed with no applicable upgrade.
    /// </summary>
    public static bool IsAlreadyUpToDateExitCode(int exitCode) =>
        exitCode is NoApplicableUpgradeExitCode or PackageAlreadyInstalledExitCode;

    private static bool OutputIndicatesNoUpgradeAvailable(string stdOut)
    {
        if (string.IsNullOrWhiteSpace(stdOut))
        {
            return false;
        }

        return stdOut.Contains("No available upgrade found", StringComparison.OrdinalIgnoreCase) ||
               stdOut.Contains("No applicable update found", StringComparison.OrdinalIgnoreCase) ||
               stdOut.Contains("No newer package versions are available", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractConciseFailureDetail(ProcessResult result)
    {
        string combined = !string.IsNullOrWhiteSpace(result.StdErr) ? result.StdErr : result.StdOut;
        if (string.IsNullOrWhiteSpace(combined))
        {
            return ".";
        }

        string? lastLine = combined
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(static line => line.Length > 1 && !line.All(static c => c is '-' or '\\' or '|' or '/'));

        return string.IsNullOrWhiteSpace(lastLine) ? "." : $": {lastLine}";
    }
}
