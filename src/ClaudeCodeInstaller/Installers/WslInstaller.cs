using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Installers;

/// <summary>
/// Checks, installs, and updates Windows Subsystem for Linux (WSL 2) and an Ubuntu WSL distribution
/// when enabled via <see cref="InstallerConfig.InstallWsl"/> / <c>--install-wsl</c>.
/// </summary>
public sealed class WslInstaller
{
    public const string WslComponentName = "WSL 2";
    public const string UbuntuComponentPrefix = "WSL Distro";

    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(15);

    private static readonly IReadOnlyDictionary<string, string?> WslUtf8Env =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["WSL_UTF8"] = "1"
        };

    private static readonly string[] WslCandidatePaths =
    [
        @"%WINDIR%\System32\wsl.exe",
        @"C:\Windows\System32\wsl.exe"
    ];

    private readonly IProcessRunner _processRunner;

    public WslInstaller(IProcessRunner processRunner)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _processRunner = processRunner;
    }

    /// <summary>
    /// Checks and installs/updates WSL 2 and the configured Ubuntu WSL distribution when enabled.
    /// </summary>
    public async Task<IReadOnlyList<InstallStepResult>> InstallOrConfigureWslAsync(
        InstallerConfig config,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ct.ThrowIfCancellationRequested();

        if (!config.InstallWsl)
        {
            const string skipMsg = "Skipped (set InstallWsl=true or pass --install-wsl to enable).";
            return [new InstallStepResult("WSL & Ubuntu WSL", InstallStatus.Skipped, skipMsg)];
        }

        string distroName = string.IsNullOrWhiteSpace(config.WslDistroName)
            ? DefaultValues.WslDistroName
            : config.WslDistroName.Trim();

        string distroComponentName = $"{UbuntuComponentPrefix} ({distroName})";

        string? wslExe = _processRunner.FindExecutable("wsl.exe", WslCandidatePaths);
        if (string.IsNullOrWhiteSpace(wslExe))
        {
            const string missingMsg = "wsl.exe was not found on this Windows installation; WSL 2 requires Windows 10 2004+ or Windows 11.";
            if (config.DryRun)
            {
                ConsoleUi.WriteInfo($"[DryRun] {missingMsg}");
                return [new InstallStepResult(WslComponentName, InstallStatus.DryRun, $"[DryRun] {missingMsg}")];
            }

            ConsoleUi.WriteWarning(missingMsg);
            return [new InstallStepResult(WslComponentName, InstallStatus.Failed, missingMsg)];
        }

        var results = new List<InstallStepResult>(2);

        // 1. Check / Install / Update WSL 2 platform
        InstallStepResult wslResult = await ProcessWslPlatformAsync(wslExe, config, ct).ConfigureAwait(false);
        results.Add(wslResult);

        // 2. Check / Install Ubuntu WSL distribution
        if (!config.InstallUbuntuWsl)
        {
            const string skipDistroMsg = "Skipped by configuration (InstallUbuntuWsl=false).";
            ConsoleUi.WriteInfo($"Skipping {distroComponentName} (InstallUbuntuWsl=false).");
            results.Add(new InstallStepResult(distroComponentName, InstallStatus.Skipped, skipDistroMsg));
            return results;
        }

        if (!config.DryRun && wslResult.Status == InstallStatus.Failed)
        {
            string depSkipMsg = $"Skipped because {WslComponentName} installation did not complete.";
            results.Add(new InstallStepResult(distroComponentName, InstallStatus.Skipped, depSkipMsg));
            return results;
        }

        InstallStepResult distroResult = await ProcessWslDistroAsync(
            wslExe,
            distroName,
            distroComponentName,
            config,
            ct).ConfigureAwait(false);
        results.Add(distroResult);

        return results;
    }

    /// <summary>
    /// Parses <c>wsl --list --quiet</c> output (defensively stripping UTF-16LE NUL bytes and BOMs).
    /// </summary>
    public static List<string> ParseInstalledDistributions(string? rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return [];
        }

        string cleaned = CleanWslOutput(rawOutput);
        var distros = new List<string>();

        foreach (string line in cleaned.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string trimmed = line.Trim().Trim('\uFEFF', '*');
            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                distros.Add(trimmed);
            }
        }

        return distros;
    }

    /// <summary>
    /// Determines whether the target distribution (e.g. <c>Ubuntu</c>) is already installed.
    /// When <paramref name="targetDistro"/> is <c>Ubuntu</c>, also matches versioned Ubuntu distros (e.g. <c>Ubuntu-24.04</c>).
    /// </summary>
    public static string? FindMatchingInstalledDistro(IReadOnlyList<string> installedDistros, string targetDistro)
    {
        if (installedDistros.Count == 0 || string.IsNullOrWhiteSpace(targetDistro))
        {
            return null;
        }

        string target = targetDistro.Trim();
        string? exact = installedDistros.FirstOrDefault(
            d => d.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        if (target.Equals("Ubuntu", StringComparison.OrdinalIgnoreCase))
        {
            return installedDistros.FirstOrDefault(
                static d => d.StartsWith("Ubuntu-", StringComparison.OrdinalIgnoreCase));
        }

        return null;
    }

    private async Task<InstallStepResult> ProcessWslPlatformAsync(
        string wslExe,
        InstallerConfig config,
        CancellationToken ct)
    {
        if (config.DryRun)
        {
            string dryAction = config.UpdateOnly
                ? "run 'wsl --update' to update WSL 2"
                : "verify WSL 2 ('wsl --version') and run 'wsl --install --no-distribution' if missing";
            string dryMsg = $"[DryRun] Would {dryAction}.";
            ConsoleUi.WriteInfo(dryMsg);
            return new InstallStepResult(WslComponentName, InstallStatus.DryRun, dryMsg, wslExe);
        }

        (bool isInstalled, string? versionSummary) = await ProbeWslInstalledAsync(wslExe, ct).ConfigureAwait(false);

        if (isInstalled && !config.UpdateOnly)
        {
            string msg = !string.IsNullOrWhiteSpace(versionSummary)
                ? $"WSL 2 is already installed ({versionSummary})."
                : "WSL 2 is already installed.";
            ConsoleUi.WriteSuccess(msg);
            return new InstallStepResult(WslComponentName, InstallStatus.AlreadyInstalled, msg, versionSummary ?? wslExe);
        }

        if (!isInstalled && config.UpdateOnly)
        {
            const string skipUpdateMsg = "WSL 2 is not installed; skipped in --update-only mode.";
            ConsoleUi.WriteInfo(skipUpdateMsg);
            return new InstallStepResult(WslComponentName, InstallStatus.Skipped, skipUpdateMsg);
        }

        if (isInstalled && config.UpdateOnly)
        {
            ConsoleUi.WriteInfo("Updating WSL 2 ('wsl --update')...");
            ProcessResult updateResult = await _processRunner
                .RunAsync(wslExe, ["--update"], environmentVariables: WslUtf8Env, timeout: InstallTimeout, cancellationToken: ct)
                .ConfigureAwait(false);

            string updateOutput = CleanWslOutput($"{updateResult.StdOut}\n{updateResult.StdErr}");
            if (updateResult.IsSuccess)
            {
                bool alreadyLatest = updateOutput.Contains("most recent version", StringComparison.OrdinalIgnoreCase) ||
                                     updateOutput.Contains("already installed", StringComparison.OrdinalIgnoreCase);
                if (alreadyLatest)
                {
                    string currentMsg = $"WSL 2 is already up to date ({versionSummary ?? "latest"}).";
                    ConsoleUi.WriteSuccess(currentMsg);
                    return new InstallStepResult(WslComponentName, InstallStatus.AlreadyInstalled, currentMsg, versionSummary ?? wslExe);
                }

                const string updatedMsg = "Updated WSL 2.";
                ConsoleUi.WriteSuccess(updatedMsg);
                return new InstallStepResult(WslComponentName, InstallStatus.Updated, updatedMsg, versionSummary ?? wslExe);
            }

            string warnDetail = SummarizeFirstLine(updateOutput, updateResult.ExitCode);
            string failMsg = $"Failed to update WSL 2 ({warnDetail}). Administrator privileges may be required.";
            ConsoleUi.WriteWarning(failMsg);
            return new InstallStepResult(WslComponentName, InstallStatus.Failed, failMsg);
        }

        ConsoleUi.WriteInfo("Installing WSL 2 platform ('wsl --install --no-distribution')...");
        ProcessResult installResult = await _processRunner
            .RunAsync(
                wslExe,
                ["--install", "--no-distribution"],
                environmentVariables: WslUtf8Env,
                timeout: InstallTimeout,
                cancellationToken: ct)
            .ConfigureAwait(false);

        string installOutput = CleanWslOutput($"{installResult.StdOut}\n{installResult.StdErr}");
        bool rebootMentioned = installOutput.Contains("reboot", StringComparison.OrdinalIgnoreCase) ||
                               installOutput.Contains("restart", StringComparison.OrdinalIgnoreCase);

        if (installResult.IsSuccess || rebootMentioned)
        {
            // Best-effort set default version to WSL 2
            await _processRunner
                .RunAsync(wslExe, ["--set-default-version", "2"], environmentVariables: WslUtf8Env, timeout: QueryTimeout, cancellationToken: ct)
                .ConfigureAwait(false);

            string msg = rebootMentioned
                ? "Installed WSL 2 (a Windows reboot is required to complete WSL activation)."
                : "Installed WSL 2.";
            ConsoleUi.WriteSuccess(msg);
            return new InstallStepResult(WslComponentName, InstallStatus.Installed, msg, wslExe);
        }

        string detail = SummarizeFirstLine(installOutput, installResult.ExitCode);
        string errorMsg = $"Failed to install WSL 2 ({detail}). Re-run from an elevated Administrator terminal if virtualization features must be enabled.";
        ConsoleUi.WriteWarning(errorMsg);
        return new InstallStepResult(WslComponentName, InstallStatus.Failed, errorMsg);
    }

    private async Task<InstallStepResult> ProcessWslDistroAsync(
        string wslExe,
        string distroName,
        string componentName,
        InstallerConfig config,
        CancellationToken ct)
    {
        if (config.DryRun)
        {
            string dryMsg = $"[DryRun] Would check 'wsl --list --quiet' and install '{distroName}' via 'wsl --install -d {distroName} --no-launch' if missing.";
            ConsoleUi.WriteInfo(dryMsg);
            return new InstallStepResult(componentName, InstallStatus.DryRun, dryMsg);
        }

        ProcessResult listResult = await _processRunner
            .RunAsync(wslExe, ["--list", "--quiet"], environmentVariables: WslUtf8Env, timeout: QueryTimeout, cancellationToken: ct)
            .ConfigureAwait(false);

        if (listResult.IsSuccess)
        {
            List<string> installedDistros = ParseInstalledDistributions(listResult.StdOut);
            string? existingMatch = FindMatchingInstalledDistro(installedDistros, distroName);
            if (existingMatch is not null)
            {
                string alreadyMsg = $"{componentName} is already installed ('{existingMatch}').";
                ConsoleUi.WriteSuccess(alreadyMsg);
                return new InstallStepResult(componentName, InstallStatus.AlreadyInstalled, alreadyMsg, existingMatch);
            }
        }

        if (config.UpdateOnly)
        {
            string skipMsg = $"{componentName} is not installed; skipped in --update-only mode.";
            ConsoleUi.WriteInfo(skipMsg);
            return new InstallStepResult(componentName, InstallStatus.Skipped, skipMsg);
        }

        ConsoleUi.WriteInfo($"Installing {componentName} ('wsl --install -d {distroName} --no-launch')...");
        ProcessResult installResult = await _processRunner
            .RunAsync(
                wslExe,
                ["--install", "-d", distroName, "--no-launch"],
                environmentVariables: WslUtf8Env,
                timeout: InstallTimeout,
                cancellationToken: ct)
            .ConfigureAwait(false);

        string combined = CleanWslOutput($"{installResult.StdOut}\n{installResult.StdErr}");
        bool alreadyExists = combined.Contains("already installed", StringComparison.OrdinalIgnoreCase);
        bool rebootMentioned = combined.Contains("reboot", StringComparison.OrdinalIgnoreCase) ||
                               combined.Contains("restart", StringComparison.OrdinalIgnoreCase);

        if (alreadyExists)
        {
            string msg = $"{componentName} is already installed.";
            ConsoleUi.WriteSuccess(msg);
            return new InstallStepResult(componentName, InstallStatus.AlreadyInstalled, msg, distroName);
        }

        if (installResult.IsSuccess || rebootMentioned)
        {
            string msg = rebootMentioned
                ? $"Scheduled {componentName} installation (reboot Windows, then run 'wsl -d {distroName}' to create your Linux user)."
                : $"Installed {componentName} (run 'wsl -d {distroName}' to complete first-time Linux user setup).";
            ConsoleUi.WriteSuccess(msg);
            return new InstallStepResult(componentName, InstallStatus.Installed, msg, distroName);
        }

        string detail = SummarizeFirstLine(combined, installResult.ExitCode);
        string failMsg = $"Failed to install {componentName} ({detail}).";
        ConsoleUi.WriteWarning(failMsg);
        return new InstallStepResult(componentName, InstallStatus.Failed, failMsg);
    }

    private async Task<(bool IsInstalled, string? VersionSummary)> ProbeWslInstalledAsync(
        string wslExe,
        CancellationToken ct)
    {
        ProcessResult versionResult = await _processRunner
            .RunAsync(wslExe, ["--version"], environmentVariables: WslUtf8Env, timeout: QueryTimeout, cancellationToken: ct)
            .ConfigureAwait(false);

        if (versionResult.IsSuccess)
        {
            string cleaned = CleanWslOutput(versionResult.StdOut);
            string? firstLine = cleaned
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
            return (true, firstLine);
        }

        ProcessResult statusResult = await _processRunner
            .RunAsync(wslExe, ["--status"], environmentVariables: WslUtf8Env, timeout: QueryTimeout, cancellationToken: ct)
            .ConfigureAwait(false);

        if (statusResult.IsSuccess)
        {
            string cleaned = CleanWslOutput(statusResult.StdOut);
            if (!cleaned.Contains("not installed", StringComparison.OrdinalIgnoreCase))
            {
                string? firstLine = cleaned
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault();
                return (true, firstLine);
            }
        }

        return (false, null);
    }

    private static string CleanWslOutput(string text) =>
        string.IsNullOrEmpty(text)
            ? string.Empty
            : text.Replace("\0", string.Empty, StringComparison.Ordinal).Trim('\uFEFF');

    private static string SummarizeFirstLine(string cleanedOutput, int exitCode)
    {
        string? firstLine = cleanedOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();

        return string.IsNullOrWhiteSpace(firstLine)
            ? $"exit code {exitCode}"
            : $"exit code {exitCode}: {firstLine}";
    }
}
