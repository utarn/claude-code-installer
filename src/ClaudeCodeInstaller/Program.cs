using System.Globalization;
using ClaudeCodeInstaller.Claude;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.DeepSeek;
using ClaudeCodeInstaller.Installers;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller;

internal static class Program
{
    private const int ExitSuccess = 0;
    private const int ExitError = 1;
    private const int ExitCancelled = 130;

    public static async Task<int> Main(string[] args)
    {
        ConsoleUi.Initialize();

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cts.Cancel();
        };

        Console.CancelKeyPress += cancelHandler;
        try
        {
            return await RunAsync(args, externalCancellationToken: cts.Token).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    /// <summary>
    /// Executes the full installer pipeline. Optional dependency overrides support isolated integration testing
    /// without touching the host machine's real user profile or processes.
    /// </summary>
    internal static async Task<int> RunAsync(
        string[] args,
        IProcessRunner? processRunner = null,
        string? userProfilePath = null,
        string? localAppDataPath = null,
        string? documentsPath = null,
        HttpClient? httpClient = null,
        CancellationToken externalCancellationToken = default)
    {
        ConsoleUi.Initialize();

        InstallerConfig? config = null;
        bool isIsolatedTestRun =
            !string.IsNullOrWhiteSpace(userProfilePath) ||
            !string.IsNullOrWhiteSpace(localAppDataPath) ||
            !string.IsNullOrWhiteSpace(documentsPath) ||
            processRunner is not null;

        try
        {
            externalCancellationToken.ThrowIfCancellationRequested();

            config = ConfigLoader.Load(args);

            if (config.ShowHelp)
            {
                Console.WriteLine(ConfigLoader.GetHelpText());
                return ExitSuccess;
            }

            if (!string.IsNullOrWhiteSpace(config.GenerateConfigPath))
            {
                string fullConfigPath = Path.GetFullPath(config.GenerateConfigPath);
                ConfigLoader.WriteDefaultConfigTemplate(fullConfigPath);
                ConsoleUi.WriteSuccess($"Wrote default configuration template to '{fullConfigPath}'.");
                return ExitSuccess;
            }

            WriteStartupOverview(config);

            IProcessRunner runner = processRunner ?? new ProcessRunner();

            if (config.Uninstall)
            {
                var uninstallToolchain = new ToolchainInstaller(runner, httpClient, allowSystemWrites: !isIsolatedTestRun);
                var uninstallResults = new List<InstallStepResult>();
                uninstallResults.AddRange(await uninstallToolchain
                    .UninstallAllAsync(config, externalCancellationToken)
                    .ConfigureAwait(false));

                var uninstallAntigravity = new AntigravityCliService(runner, userProfilePath, localAppDataPath, allowSystemWrites: !isIsolatedTestRun);
                uninstallResults.Add(await uninstallAntigravity
                    .UninstallAsync(config, externalCancellationToken)
                    .ConfigureAwait(false));

                var uninstallDeepSeek = new DeepSeekHarnessService(runner, userProfilePath, allowSystemWrites: !isIsolatedTestRun);
                uninstallResults.Add(await uninstallDeepSeek
                    .UninstallAsync(config, externalCancellationToken)
                    .ConfigureAwait(false));

                WriteToolchainCommandSummary("Uninstall", config.DryRun, uninstallResults);
                PauseOnExitIfAppropriate(config, isIsolatedTestRun);
                return uninstallResults.Any(static r => r.Status == InstallStatus.Failed) ? ExitError : ExitSuccess;
            }

            if (!string.IsNullOrWhiteSpace(config.OnlyExtendedTool))
            {
                var singleToolchain = new ToolchainInstaller(runner, httpClient, allowSystemWrites: !isIsolatedTestRun);
                IReadOnlyList<InstallStepResult> singleResults = await singleToolchain
                    .InstallOnlyAsync(config.OnlyExtendedTool, config, externalCancellationToken)
                    .ConfigureAwait(false);
                WriteToolchainCommandSummary("Single component", config.DryRun, singleResults);
                PauseOnExitIfAppropriate(config, isIsolatedTestRun);
                return singleResults.Any(static r => r.Status == InstallStatus.Failed) ? ExitError : ExitSuccess;
            }

            if (config.OnlyDeepSeekHarness)
            {
                var deepSeekOnly = new DeepSeekHarnessService(runner, userProfilePath, allowSystemWrites: !isIsolatedTestRun);
                InstallStepResult deepSeekOnlyResult = await deepSeekOnly
                    .InstallAndConfigureAsync(config, fallbackApiKey: null, externalCancellationToken)
                    .ConfigureAwait(false);
                WriteToolchainCommandSummary("DeepSeek Harness", config.DryRun, [deepSeekOnlyResult]);
                PauseOnExitIfAppropriate(config, isIsolatedTestRun);
                return deepSeekOnlyResult.Status == InstallStatus.Failed ? ExitError : ExitSuccess;
            }

            if (config.OnlyAntigravity)
            {
                var antigravityOnly = new AntigravityCliService(runner, userProfilePath, localAppDataPath, allowSystemWrites: !isIsolatedTestRun);
                InstallStepResult antigravityOnlyResult = await antigravityOnly
                    .InstallAndSyncAsync(config, externalCancellationToken)
                    .ConfigureAwait(false);
                WriteToolchainCommandSummary("Antigravity CLI", config.DryRun, [antigravityOnlyResult]);
                PauseOnExitIfAppropriate(config, isIsolatedTestRun);
                return antigravityOnlyResult.Status == InstallStatus.Failed ? ExitError : ExitSuccess;
            }

            if (config.OnlyShellCustomization)
            {
                var shellOnly = new ShellCustomizationService(
                    runner,
                    httpClient,
                    userProfilePath,
                    localAppDataPath,
                    documentsPath,
                    allowSystemWrites: !isIsolatedTestRun);
                InstallStepResult shellOnlyResult = await shellOnly
                    .InstallAndConfigureAsync(config, externalCancellationToken)
                    .ConfigureAwait(false);
                WriteToolchainCommandSummary("Shell customization", config.DryRun, [shellOnlyResult]);
                PauseOnExitIfAppropriate(config, isIsolatedTestRun);
                return shellOnlyResult.Status == InstallStatus.Failed ? ExitError : ExitSuccess;
            }
            var runWarnings = new List<string>();
            var summarySteps = new List<InstallStepResult>(8);

            // Step 1/6 — API Key & Credentials
            externalCancellationToken.ThrowIfCancellationRequested();
            ConsoleUi.WriteStep(1, 6, "API Key & Credentials");
            var settingsManager = new ClaudeSettingsManager(userProfilePath);
            string apiKey = settingsManager.ResolveApiKey(config);
            summarySteps.Add(BuildApiKeyStepResult(config, apiKey, runWarnings));

            // Step 2/6 — Windows Developer Tools, CLIs & Optional WSL
            externalCancellationToken.ThrowIfCancellationRequested();
            ConsoleUi.WriteStep(2, 6, "Windows Developer Tools, CLIs & Optional WSL");
            var softwareInstaller = new SoftwareInstallerService(runner, httpClient, localAppDataDirectory: localAppDataPath);
            IReadOnlyList<InstallStepResult> prereqResults = await softwareInstaller
                .InstallPrerequisitesAsync(config, externalCancellationToken)
                .ConfigureAwait(false);

            foreach (InstallStepResult prereqResult in prereqResults)
            {
                summarySteps.Add(prereqResult);
                if (prereqResult.Status == InstallStatus.Failed)
                {
                    runWarnings.Add($"{prereqResult.ComponentName}: {prereqResult.Message}");
                }
            }

            if (!isIsolatedTestRun && config.InstallExtendedToolchain && !config.SkipPrereqs)
            {
                var toolchainInstaller = new ToolchainInstaller(runner, httpClient);
                IReadOnlyList<InstallStepResult> toolchainResults = await toolchainInstaller
                    .InstallAllAsync(config, externalCancellationToken)
                    .ConfigureAwait(false);

                foreach (InstallStepResult toolchainResult in toolchainResults)
                {
                    summarySteps.Add(toolchainResult);
                    if (toolchainResult.Status == InstallStatus.Failed)
                    {
                        runWarnings.Add($"{toolchainResult.ComponentName}: {toolchainResult.Message}");
                    }
                }
            }

            var wslInstaller = new WslInstaller(runner);
            IReadOnlyList<InstallStepResult> wslResults = await wslInstaller
                .InstallOrConfigureWslAsync(config, externalCancellationToken)
                .ConfigureAwait(false);

            foreach (InstallStepResult wslResult in wslResults)
            {
                summarySteps.Add(wslResult);
                if (wslResult.Status == InstallStatus.Failed)
                {
                    runWarnings.Add($"{wslResult.ComponentName}: {wslResult.Message}");
                }
            }

            var terminalConfigurator = new TerminalProfileConfigurator(localAppDataPath, documentsPath);
            InstallStepResult terminalResult = await terminalConfigurator
                .ConfigureAsync(config, externalCancellationToken)
                .ConfigureAwait(false);

            summarySteps.Add(terminalResult);
            if (terminalResult.Status == InstallStatus.Failed)
            {
                runWarnings.Add($"{terminalResult.ComponentName}: {terminalResult.Message}");
            }

            if (!isIsolatedTestRun && config.InstallShellCustomization)
            {
                var shellCustomization = new ShellCustomizationService(
                    runner,
                    httpClient,
                    userProfilePath,
                    localAppDataPath,
                    documentsPath);
                InstallStepResult shellResult = await shellCustomization
                    .InstallAndConfigureAsync(config, externalCancellationToken)
                    .ConfigureAwait(false);
                summarySteps.Add(shellResult);
                if (shellResult.Status == InstallStatus.Failed)
                {
                    runWarnings.Add($"{shellResult.ComponentName}: {shellResult.Message}");
                }
            }

            // Step 3/6 — Claude Code CLI (claude)
            externalCancellationToken.ThrowIfCancellationRequested();
            ConsoleUi.WriteStep(3, 6, "Claude Code CLI (claude)");
            var claudeInstaller = new ClaudeCliInstaller(runner, userProfilePath);
            InstallStepResult claudeCliResult = await claudeInstaller
                .InstallOrUpdateClaudeAsync(config, externalCancellationToken)
                .ConfigureAwait(false);

            summarySteps.Add(claudeCliResult);

            // Step 4/6 — Claude settings.json, Onboarding & Rules
            externalCancellationToken.ThrowIfCancellationRequested();
            ConsoleUi.WriteStep(4, 6, "Claude settings.json, Onboarding & Rules");
            ClaudeSettingsApplyResult settingsResult = settingsManager.ApplySettingsAndRules(config, apiKey);
            runWarnings.AddRange(settingsResult.Warnings);
            summarySteps.Add(BuildSettingsStepResult(config, settingsResult));

            // Step 5/6 — utarn Skills & Claude Code Plugins
            externalCancellationToken.ThrowIfCancellationRequested();
            ConsoleUi.WriteStep(5, 6, "utarn Skills & Claude Code Plugins");
            var pluginManager = new PluginAndSkillsManager(runner, userProfilePath);
            string? claudeExecutablePath = claudeInstaller.ResolveClaudeExecutablePath();
            PluginSyncSummary pluginSummary = await pluginManager
                .SyncMarketplacesAndPluginsAsync(config, claudeExecutablePath, externalCancellationToken)
                .ConfigureAwait(false);

            runWarnings.AddRange(pluginSummary.Warnings);
            summarySteps.Add(BuildPluginStepResult(config, pluginSummary, claudeExecutablePath));

            // Step 6/6 — DeepSeek Harness (dsh), OpenRouter & mirrored skills/LSP
            externalCancellationToken.ThrowIfCancellationRequested();
            ConsoleUi.WriteStep(6, 6, "DeepSeek Harness (dsh) & OpenRouter");
            var deepSeekService = new DeepSeekHarnessService(runner, userProfilePath, allowSystemWrites: !isIsolatedTestRun);
            InstallStepResult deepSeekResult = await deepSeekService
                .InstallAndConfigureAsync(config, apiKey, externalCancellationToken)
                .ConfigureAwait(false);
            summarySteps.Add(deepSeekResult);
            if (deepSeekResult.Status == InstallStatus.Failed)
            {
                runWarnings.Add($"{deepSeekResult.ComponentName}: {deepSeekResult.Message}");
            }

            if (!isIsolatedTestRun && config.InstallAntigravityCli)
            {
                externalCancellationToken.ThrowIfCancellationRequested();
                var antigravityService = new AntigravityCliService(runner, userProfilePath, localAppDataPath);
                InstallStepResult antigravityResult = await antigravityService
                    .InstallAndSyncAsync(config, externalCancellationToken)
                    .ConfigureAwait(false);
                summarySteps.Add(antigravityResult);
                if (antigravityResult.Status == InstallStatus.Failed)
                {
                    runWarnings.Add($"{antigravityResult.ComponentName}: {antigravityResult.Message}");
                }
            }

            bool criticalFailure = !config.DryRun && claudeCliResult.Status == InstallStatus.Failed;

            WriteFinalSummary(config, summarySteps, settingsResult, pluginSummary, runWarnings, criticalFailure);

            PauseOnExitIfAppropriate(config, isIsolatedTestRun);

            return criticalFailure ? ExitError : ExitSuccess;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine();
            ConsoleUi.WriteWarning("Installation cancelled by user (Ctrl+C).");
            return ExitCancelled;
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            ConsoleUi.WriteError($"Fatal installer error: {ex.Message}");
            if (config is not null)
            {
                PauseOnExitIfAppropriate(config, isIsolatedTestRun);
            }

            return ExitError;
        }
    }

    private static void WriteStartupOverview(InstallerConfig config)
    {
        string? subtitle = config.DryRun
            ? "DRY-RUN MODE — Previewing actions without modifying disk or registry"
            : config.UpdateOnly
                ? "UPDATE-ONLY MODE — Refreshing Claude Code, plugins, and settings"
                : null;

        ConsoleUi.WriteBanner(subtitle);

        string configStatus = config.ConfigFileLoaded
            ? "Loaded"
            : "Fallback defaults";

        ConsoleUi.WriteKeyValue("Config File", config.ConfigFilePath);
        ConsoleUi.WriteKeyValue("Config Status", configStatus);

        if (!string.IsNullOrWhiteSpace(config.ConfigLoadWarning))
        {
            ConsoleUi.WriteWarning(config.ConfigLoadWarning);
        }

        ConsoleUi.WriteKeyValue("Base URL", config.AnthropicBaseUrl);
        ConsoleUi.WriteKeyValue("OpenRouter URL", config.OpenRouterBaseUrl);
        ConsoleUi.WriteKeyValue("Primary Model", config.PrimaryModel);
        ConsoleUi.WriteKeyValue("Opus Model", config.DefaultOpusModel);
        ConsoleUi.WriteKeyValue("Sonnet Model", config.DefaultSonnetModel);
        ConsoleUi.WriteKeyValue("Haiku Model", config.DefaultHaikuModel);
        ConsoleUi.WriteKeyValue("Subagent Model", config.SubagentModel);
        ConsoleUi.WriteKeyValue(
            "API Timeout",
            string.Create(
                CultureInfo.InvariantCulture,
                $"{config.ApiTimeoutMs:N0} ms ({config.ApiTimeoutMs / 60_000.0:0.#} min)"));
        ConsoleUi.WriteKeyValue("Execution Flags", FormatExecutionFlags(config));
    }

    private static string FormatExecutionFlags(InstallerConfig config)
    {
        var activeFlags = new List<string>(4);
        if (config.DryRun)
        {
            activeFlags.Add("DRY RUN");
        }

        if (config.UpdateOnly)
        {
            activeFlags.Add("UPDATE ONLY");
        }

        if (config.Uninstall)
        {
            activeFlags.Add("UNINSTALL");
        }

        if (!string.IsNullOrWhiteSpace(config.OnlyExtendedTool))
        {
            activeFlags.Add($"ONLY EXTENDED: {config.OnlyExtendedTool}");
        }

        if (config.OnlyAntigravity)
        {
            activeFlags.Add("ONLY ANTIGRAVITY");
        }

        if (config.OnlyDeepSeekHarness)
        {
            activeFlags.Add("ONLY DEEPSEEK HARNESS");
        }

        if (!config.InstallDeepSeekHarness)
        {
            activeFlags.Add("SKIP DEEPSEEK HARNESS");
        }

        if (config.OnlyShellCustomization)
        {
            activeFlags.Add("ONLY SHELL CUSTOMIZATION");
        }

        if (config.SkipPrereqs)
        {
            activeFlags.Add("SKIP PREREQS");
        }

        if (config.InstallWsl)
        {
            activeFlags.Add($"WSL ({config.WslDistroName})");
        }

        if (config.Unattended)
        {
            activeFlags.Add("UNATTENDED");
        }

        return activeFlags.Count > 0
            ? string.Join(", ", activeFlags)
            : "NONE (Standard Interactive)";
    }

    private static InstallStepResult BuildApiKeyStepResult(
        InstallerConfig config,
        string apiKey,
        List<string> runWarnings)
    {
        if (config.DryRun)
        {
            string displayToken = string.Equals(apiKey, ClaudeSettingsManager.DryRunPlaceholderToken, StringComparison.Ordinal)
                ? ClaudeSettingsManager.DryRunPlaceholderToken
                : string.IsNullOrWhiteSpace(apiKey)
                    ? "(empty)"
                    : ConsoleUi.MaskSecret(apiKey);

            return new InstallStepResult(
                "API Key & Credentials",
                InstallStatus.DryRun,
                $"[DryRun] Token resolved ({displayToken}).");
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            const string msg = "No Anthropic Auth Token provided; configure AnthropicAuthToken in .exe.config or pass --api-key.";
            runWarnings.Add(msg);
            return new InstallStepResult("API Key & Credentials", InstallStatus.Skipped, "Token left empty (unattended).");
        }

        return new InstallStepResult(
            "API Key & Credentials",
            InstallStatus.Installed,
            $"Configured ({ConsoleUi.MaskSecret(apiKey)}).");
    }

    private static InstallStepResult BuildSettingsStepResult(
        InstallerConfig config,
        ClaudeSettingsApplyResult settingsResult)
    {
        int rulesCount = settingsResult.SeededRuleAndSkillPaths.Count;

        if (config.DryRun)
        {
            return new InstallStepResult(
                "Claude Settings & Rules",
                InstallStatus.DryRun,
                $"[DryRun] Would merge settings.json, .claude.json, and {rulesCount} rule/skill template(s).",
                settingsResult.SettingsPath);
        }

        return new InstallStepResult(
            "Claude Settings & Rules",
            InstallStatus.Installed,
            $"Merged settings.json, .claude.json, and {rulesCount} rule/skill template(s).",
            settingsResult.SettingsPath);
    }

    private static InstallStepResult BuildPluginStepResult(
        InstallerConfig config,
        PluginSyncSummary summary,
        string? claudeExecutablePath)
    {
        if (!config.InstallAndUpdatePlugins)
        {
            return new InstallStepResult(
                "Skills & Plugins",
                InstallStatus.Skipped,
                "Skipped by configuration (InstallAndUpdatePlugins=false).");
        }

        if (config.DryRun)
        {
            return new InstallStepResult(
                "Skills & Plugins",
                InstallStatus.DryRun,
                $"[DryRun] Would sync {config.Marketplaces.Count} marketplace(s), {config.EnabledPlugins.Count} enabled plugin(s), {config.DisabledPlugins.Count} disabled plugin(s).");
        }

        if (string.IsNullOrWhiteSpace(claudeExecutablePath))
        {
            return new InstallStepResult(
                "Skills & Plugins",
                InstallStatus.Skipped,
                "Skipped (claude executable was not available).");
        }

        string detail =
            $"Marketplaces: {summary.MarketplacesAddedOrChecked}, Installed: {summary.InstalledPlugins.Count}, Updated: {summary.UpdatedPlugins.Count}, Disabled: {summary.DisabledPlugins.Count}.";

        return new InstallStepResult("Skills & Plugins", InstallStatus.Installed, detail);
    }

    private static void WriteToolchainCommandSummary(
        string title,
        bool dryRun,
        IReadOnlyList<InstallStepResult> results)
    {
        Console.WriteLine();
        Console.WriteLine("================================================================");
        Console.WriteLine($"  {title} Summary");
        Console.WriteLine("================================================================");
        foreach (InstallStepResult result in results)
        {
            ConsoleUi.WriteKeyValue(result.ComponentName, $"{result.Status}: {result.Message}");
        }
        Console.WriteLine();
        if (dryRun)
        {
            ConsoleUi.WriteSuccess("Dry-run completed. Re-run without --dry-run to apply changes.");
        }
        else
        {
            ConsoleUi.WriteSuccess($"{title} completed.");
        }
    }

    private static void WriteFinalSummary(
        InstallerConfig config,
        IReadOnlyList<InstallStepResult> steps,
        ClaudeSettingsApplyResult settingsResult,
        PluginSyncSummary pluginSummary,
        IReadOnlyList<string> runWarnings,
        bool criticalFailure)
    {
        Console.WriteLine();
        Console.WriteLine("================================================================");
        Console.WriteLine(config.DryRun
            ? "  Dry-Run Summary (no changes were written)"
            : "  Installation & Configuration Summary");
        Console.WriteLine("================================================================");

        const int nameWidth = 30;
        const int statusWidth = 12;

        Console.WriteLine($"  {"Component".PadRight(nameWidth)} {"Outcome".PadRight(statusWidth)} Details");
        Console.WriteLine($"  {new string('-', nameWidth)} {new string('-', statusWidth)} {new string('-', 32)}");

        foreach (InstallStepResult step in steps)
        {
            string statusLabel = FormatStatusLabel(step.Status);
            string detail = !string.IsNullOrWhiteSpace(step.VersionOrPath) && step.Status is InstallStatus.AlreadyInstalled or InstallStatus.Installed or InstallStatus.Updated
                ? $"{step.Message} [{step.VersionOrPath}]"
                : step.Message;

            Console.WriteLine($"  {step.ComponentName.PadRight(nameWidth)} {statusLabel.PadRight(statusWidth)} {detail}");
        }

        Console.WriteLine();
        if (config.DryRun)
        {
            ConsoleUi.WriteKeyValue(
                "Planned Plugin Sync",
                $"{config.Marketplaces.Count} marketplaces, {config.EnabledPlugins.Count} enabled, {config.DisabledPlugins.Count} disabled");
        }
        else if (config.InstallAndUpdatePlugins)
        {
            ConsoleUi.WriteKeyValue(
                "Plugin Sync Totals",
                $"{pluginSummary.InstalledPlugins.Count} installed, {pluginSummary.UpdatedPlugins.Count} updated, {pluginSummary.DisabledPlugins.Count} disabled");
        }

        if (!string.IsNullOrWhiteSpace(settingsResult.BackupPath))
        {
            ConsoleUi.WriteKeyValue(
                config.DryRun ? "Planned Settings Backup" : "Settings Backup",
                settingsResult.BackupPath);
        }

        var allWarnings = new List<string>();
        if (!string.IsNullOrWhiteSpace(config.ConfigLoadWarning))
        {
            allWarnings.Add(config.ConfigLoadWarning);
        }

        foreach (string warning in runWarnings)
        {
            if (!string.IsNullOrWhiteSpace(warning) &&
                !allWarnings.Contains(warning, StringComparer.Ordinal))
            {
                allWarnings.Add(warning);
            }
        }

        if (allWarnings.Count > 0)
        {
            Console.WriteLine();
            ConsoleUi.WriteInfo($"Warnings ({allWarnings.Count}):");
            foreach (string warning in allWarnings)
            {
                ConsoleUi.WriteWarning(warning);
            }
        }

        Console.WriteLine();
        if (criticalFailure)
        {
            ConsoleUi.WriteError("Claude Code CLI failed to install. Resolve the error above and re-run the installer.");
        }
        else if (config.DryRun)
        {
            ConsoleUi.WriteSuccess("Dry-run completed successfully. Re-run without --dry-run to apply changes.");
        }
        else
        {
            ConsoleUi.WriteSuccess("Claude Code Auto-Installer completed successfully!");
        }

        Console.WriteLine();
        ConsoleUi.WriteInfo("Next-step usage tips (open a new Windows Terminal / PowerShell 7 window):");
        ConsoleUi.WriteKeyValue("claude", "Start an interactive Claude Code session", keyWidth: 12);
        ConsoleUi.WriteKeyValue("ccc", "Run 'claude --dangerously-skip-permissions'", keyWidth: 12);
        ConsoleUi.WriteKeyValue("cccc", "Continue last session ('claude --dangerously-skip-permissions --continue')", keyWidth: 12);
        InstallStepResult? dshStep = steps.FirstOrDefault(static s => s.ComponentName == DeepSeekHarnessService.ComponentName);
        if (dshStep is not null && dshStep.Status is InstallStatus.Installed or InstallStatus.Updated or InstallStatus.AlreadyInstalled)
        {
            ConsoleUi.WriteKeyValue("dsh web", "Start the DeepSeek Harness Web UI", keyWidth: 12);
            if (!string.IsNullOrWhiteSpace(dshStep.VersionOrPath))
            {
                ConsoleUi.WriteKeyValue("dsh config", $"Edit OpenRouter settings in {dshStep.VersionOrPath}", keyWidth: 12);
            }
        }

        ConsoleUi.WriteKeyValue("gh / glab", "Authenticate GitHub ('gh auth login') or GitLab ('glab auth login')", keyWidth: 12);
        ConsoleUi.WriteKeyValue("bdata", "Authenticate Bright Data CLI ('bdata login')", keyWidth: 12);
        if (config.InstallWsl && config.InstallUbuntuWsl)
        {
            ConsoleUi.WriteKeyValue("wsl", $"Launch Ubuntu WSL ('wsl -d {config.WslDistroName}')", keyWidth: 12);
        }
    }

    private static string FormatStatusLabel(InstallStatus status) =>
        status switch
        {
            InstallStatus.AlreadyInstalled => "CURRENT",
            InstallStatus.Installed => "INSTALLED",
            InstallStatus.Updated => "UPDATED",
            InstallStatus.Skipped => "SKIPPED",
            InstallStatus.Failed => "FAILED",
            InstallStatus.DryRun => "DRY-RUN",
            _ => status.ToString().ToUpperInvariant()
        };

    private static void PauseOnExitIfAppropriate(InstallerConfig config, bool isIsolatedTestRun)
    {
        bool skipPause =
            config.Unattended ||
            config.DryRun ||
            isIsolatedTestRun ||
            !Environment.UserInteractive;

        ConsoleUi.PauseIfInteractive(unattended: skipPause);
    }
}
