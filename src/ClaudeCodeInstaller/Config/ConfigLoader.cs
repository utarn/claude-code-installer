using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace ClaudeCodeInstaller.Config;

/// <summary>
/// Resolves and loads <c>&lt;executable&gt;.exe.config</c> via <see cref="XDocument"/>,
/// merges compiled fallback defaults from <see cref="DefaultValues"/>, and applies CLI overrides.
/// </summary>
public static class ConfigLoader
{
    /// <summary>
    /// Loads configuration from compiled defaults, the resolved <c>.exe.config</c> XML file,
    /// and command-line argument overrides. Never throws on missing or malformed config files.
    /// </summary>
    public static InstallerConfig Load(string[]? args = null, string? configPathOverride = null)
    {
        args ??= [];
        var config = new InstallerConfig();
        var warnings = new List<string>();

        // Step 1: Pre-scan CLI arguments for --config <path> override
        string? cliConfigPath = ExtractCliConfigPath(args, warnings);
        string resolvedPath = ResolveConfigPath(cliConfigPath ?? configPathOverride);

        config.ConfigFilePath = resolvedPath;
        AppContext.SetData("APP_CONFIG_FILE", resolvedPath);

        // Step 2: Parse XML <appSettings> if the file exists
        if (File.Exists(resolvedPath))
        {
            TryLoadXmlConfig(resolvedPath, config, warnings);
        }
        else
        {
            config.ConfigFileLoaded = false;
            warnings.Add($"Configuration file not found at '{resolvedPath}'. Using compiled defaults.");
        }

        // Step 3: Apply CLI overrides (highest precedence)
        ApplyCliOverrides(args, resolvedPath, config, warnings);

        if (warnings.Count > 0)
        {
            config.ConfigLoadWarning = string.Join(" ", warnings);
        }

        return config;
    }

    /// <summary>
    /// Resolves the default <c>.exe.config</c> path for .NET 10 single-file executables
    /// with development/test host fallback when launched via <c>dotnet.exe</c>.
    /// </summary>
    public static string ResolveDefaultConfigPath(string? processPath = null, string? baseDirectory = null)
    {
        string? effectiveProcessPath = processPath ?? Environment.ProcessPath;
        string effectiveBaseDir = baseDirectory ?? AppContext.BaseDirectory;

        if (!string.IsNullOrWhiteSpace(effectiveProcessPath))
        {
            string fileName = GetPortableFileName(effectiveProcessPath);
            if (!IsManagedHostExecutable(fileName))
            {
                return $"{effectiveProcessPath}.config";
            }
        }

        string exeConfigInBaseDir = Path.Combine(effectiveBaseDir, "ClaudeCodeInstaller.exe.config");
        if (File.Exists(exeConfigInBaseDir))
        {
            return exeConfigInBaseDir;
        }

        string appConfigInBaseDir = Path.Combine(effectiveBaseDir, "App.config");
        if (File.Exists(appConfigInBaseDir))
        {
            return appConfigInBaseDir;
        }

        return exeConfigInBaseDir;
    }

    /// <summary>
    /// Emits a clean, documented <c>.exe.config</c> file populated from <see cref="DefaultValues"/>.
    /// </summary>
    public static void WriteDefaultConfigTemplate(string targetPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        string fullPath = Path.GetFullPath(targetPath);
        string? parentDir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        string BoolStr(bool value) => value ? "true" : "false";
        string EscAttr(string value) => SecurityElement.Escape(value) ?? string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("""<?xml version="1.0" encoding="utf-8" ?>""");
        sb.AppendLine("<!--");
        sb.AppendLine("  ============================================================================");
        sb.AppendLine("  Claude Code Auto-Installer Configuration (<executable>.exe.config)");
        sb.AppendLine("  NEW TECHNOLOGY INFORMATION CO., LTD.");
        sb.AppendLine("  ============================================================================");
        sb.AppendLine("  Place this file alongside ClaudeCodeInstaller.exe as:");
        sb.AppendLine("    ClaudeCodeInstaller.exe.config");
        sb.AppendLine();
        sb.AppendLine("  Every setting below is optional. If this file or any individual key is");
        sb.AppendLine("  removed, the installer falls back to its built-in compiled defaults.");
        sb.AppendLine("  Command-line arguments take highest precedence over values in this file.");
        sb.AppendLine("  ============================================================================");
        sb.AppendLine("-->");
        sb.AppendLine("<configuration>");
        sb.AppendLine("  <appSettings>");
        sb.AppendLine();
        sb.AppendLine("    <!-- 1. API Endpoint & Authentication -->");
        sb.AppendLine($"""    <add key="AnthropicBaseUrl" value="{EscAttr(DefaultValues.AnthropicBaseUrl)}" />""");
        sb.AppendLine($"""    <add key="AnthropicAuthToken" value="{EscAttr(DefaultValues.AnthropicAuthToken)}" />""");
        sb.AppendLine($"""    <add key="ApiTimeoutMs" value="{DefaultValues.ApiTimeoutMs.ToString(CultureInfo.InvariantCulture)}" />""");
        sb.AppendLine($"""    <add key="OpenRouterBaseUrl" value="{EscAttr(DefaultValues.OpenRouterBaseUrl)}" />""");
        sb.AppendLine($"""    <add key="OpenRouterApiKey" value="{EscAttr(DefaultValues.OpenRouterApiKey)}" />""");
        sb.AppendLine();
        sb.AppendLine("    <!-- 2. Model Routing & Context Window Settings -->");
        sb.AppendLine($"""    <add key="DefaultOpusModel" value="{EscAttr(DefaultValues.DefaultOpusModel)}" />""");
        sb.AppendLine($"""    <add key="DefaultSonnetModel" value="{EscAttr(DefaultValues.DefaultSonnetModel)}" />""");
        sb.AppendLine($"""    <add key="DefaultHaikuModel" value="{EscAttr(DefaultValues.DefaultHaikuModel)}" />""");
        sb.AppendLine($"""    <add key="SubagentModel" value="{EscAttr(DefaultValues.SubagentModel)}" />""");
        sb.AppendLine($"""    <add key="DisableUnknownModelWindowEnforcement" value="{BoolStr(DefaultValues.DisableUnknownModelWindowEnforcement)}" />""");
        sb.AppendLine();
        sb.AppendLine("    <!-- 3. Claude Code Preferences (~/.claude/settings.json & ~/.claude.json) -->");
        sb.AppendLine($"""    <add key="PrimaryModel" value="{EscAttr(DefaultValues.PrimaryModel)}" />""");
        sb.AppendLine($"""    <add key="EffortLevel" value="{EscAttr(DefaultValues.EffortLevel)}" />""");
        sb.AppendLine($"""    <add key="AlwaysThinkingEnabled" value="{BoolStr(DefaultValues.AlwaysThinkingEnabled)}" />""");
        sb.AppendLine($"""    <add key="DisableClaudeAiConnectors" value="{BoolStr(DefaultValues.DisableClaudeAiConnectors)}" />""");
        sb.AppendLine($"""    <add key="DisableBundledSkills" value="{BoolStr(DefaultValues.DisableBundledSkills)}" />""");
        sb.AppendLine($"""    <add key="DisableRemoteControl" value="{BoolStr(DefaultValues.DisableRemoteControl)}" />""");
        sb.AppendLine($"""    <add key="DisableWorkflows" value="{BoolStr(DefaultValues.DisableWorkflows)}" />""");
        sb.AppendLine($"""    <add key="DisableArtifact" value="{BoolStr(DefaultValues.DisableArtifact)}" />""");
        sb.AppendLine($"""    <add key="AutoUpdatesChannel" value="{EscAttr(DefaultValues.AutoUpdatesChannel)}" />""");
        sb.AppendLine($"""    <add key="TuiMode" value="{EscAttr(DefaultValues.TuiMode)}" />""");
        sb.AppendLine($"""    <add key="SkipDangerousModePermissionPrompt" value="{BoolStr(DefaultValues.SkipDangerousModePermissionPrompt)}" />""");
        sb.AppendLine($"""    <add key="Theme" value="{EscAttr(DefaultValues.Theme)}" />""");
        sb.AppendLine($"""    <add key="AutoCompactEnabled" value="{BoolStr(DefaultValues.AutoCompactEnabled)}" />""");
        sb.AppendLine($"""    <add key="DeniedPermissions" value="{EscAttr(DefaultValues.DeniedPermissions)}" />""");
        sb.AppendLine($"""    <add key="ModelSettingsJson" value='{DefaultValues.ModelSettingsJson.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("'", "&apos;")}' />""");
        sb.AppendLine();
        sb.AppendLine("    <!-- 4. Plugin Marketplaces & Plugins -->");
        sb.AppendLine($"""    <add key="Marketplaces" value="{EscAttr(DefaultValues.Marketplaces)}" />""");
        sb.AppendLine($"""    <add key="EnabledPlugins" value="{EscAttr(DefaultValues.EnabledPlugins)}" />""");
        sb.AppendLine($"""    <add key="DisabledPlugins" value="{EscAttr(DefaultValues.DisabledPlugins)}" />""");
        sb.AppendLine();
        sb.AppendLine("    <!-- 5. Installation & Configuration Step Toggles -->");
        sb.AppendLine($"""    <add key="InstallGit" value="{BoolStr(DefaultValues.InstallGit)}" />""");
        sb.AppendLine($"""    <add key="InstallPowerShell7" value="{BoolStr(DefaultValues.InstallPowerShell7)}" />""");
        sb.AppendLine($"""    <add key="InstallWindowsTerminal" value="{BoolStr(DefaultValues.InstallWindowsTerminal)}" />""");
        sb.AppendLine($"""    <add key="InstallVSCode" value="{BoolStr(DefaultValues.InstallVSCode)}" />""");
        sb.AppendLine($"""    <add key="InstallNodeJs" value="{BoolStr(DefaultValues.InstallNodeJs)}" />""");
        sb.AppendLine($"""    <add key="InstallGitHubCli" value="{BoolStr(DefaultValues.InstallGitHubCli)}" />""");
        sb.AppendLine($"""    <add key="InstallGitLabCli" value="{BoolStr(DefaultValues.InstallGitLabCli)}" />""");
        sb.AppendLine($"""    <add key="InstallBrightDataCli" value="{BoolStr(DefaultValues.InstallBrightDataCli)}" />""");
        sb.AppendLine($"""    <add key="BrightDataCliPackage" value="{EscAttr(DefaultValues.BrightDataCliPackage)}" />""");
        sb.AppendLine($"""    <add key="InstallWsl" value="{BoolStr(DefaultValues.InstallWsl)}" />""");
        sb.AppendLine($"""    <add key="InstallUbuntuWsl" value="{BoolStr(DefaultValues.InstallUbuntuWsl)}" />""");
        sb.AppendLine($"""    <add key="WslDistroName" value="{EscAttr(DefaultValues.WslDistroName)}" />""");
        sb.AppendLine($"""    <add key="InstallClaudeCode" value="{BoolStr(DefaultValues.InstallClaudeCode)}" />""");
        sb.AppendLine($"""    <add key="InstallExtendedToolchain" value="{BoolStr(DefaultValues.InstallExtendedToolchain)}" />""");
        sb.AppendLine($"""    <add key="InstallDeepSeekHarness" value="{BoolStr(DefaultValues.InstallDeepSeekHarness)}" />""");
        sb.AppendLine($"""    <add key="DeepSeekHarnessPackage" value="{EscAttr(DefaultValues.DeepSeekHarnessPackage)}" />""");
        sb.AppendLine($"""    <add key="DeepSeekHarnessProfile" value="{EscAttr(DefaultValues.DeepSeekHarnessProfile)}" />""");
        sb.AppendLine($"""    <add key="InstallAntigravityCli" value="{BoolStr(DefaultValues.InstallAntigravityCli)}" />""");
        sb.AppendLine($"""    <add key="InstallShellCustomization" value="{BoolStr(DefaultValues.InstallShellCustomization)}" />""");
        sb.AppendLine($"""    <add key="InstallAndUpdatePlugins" value="{BoolStr(DefaultValues.InstallAndUpdatePlugins)}" />""");
        sb.AppendLine($"""    <add key="InstallUserRules" value="{BoolStr(DefaultValues.InstallUserRules)}" />""");
        sb.AppendLine($"""    <add key="ConfigureTerminalAndPwshProfile" value="{BoolStr(DefaultValues.ConfigureTerminalAndPwshProfile)}" />""");
        sb.AppendLine();
        sb.AppendLine("    <!-- 6. Installer Download URLs -->");
        sb.AppendLine($"""    <add key="ClaudeInstallScriptUrl" value="{EscAttr(DefaultValues.ClaudeInstallScriptUrl)}" />""");
        sb.AppendLine($"""    <add key="VSCodeDownloadUrl" value="{EscAttr(DefaultValues.VSCodeDownloadUrl)}" />""");
        sb.AppendLine();
        sb.AppendLine("  </appSettings>");
        sb.AppendLine("</configuration>");

        File.WriteAllText(fullPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// Returns formatted CLI usage and help text.
    /// </summary>
    public static string GetHelpText() =>
        $"""
        Claude Code Auto-Installer v{Utilities.ConsoleUi.GetAppVersion()}
        NEW TECHNOLOGY INFORMATION CO., LTD.

        Usage:
          ClaudeCodeInstaller.exe [options]

        Options:
          --config <path>            Path to a custom .exe.config XML file
          --api-key <key>            Override AnthropicAuthToken
          --base-url <url>           Override AnthropicBaseUrl
          --openrouter-api-key <key> Override OpenRouterApiKey (used by DeepSeek Harness)
          --openrouter-base-url <u>  Override OpenRouterBaseUrl (used by DeepSeek Harness)
          --opus-model <model>       Override DefaultOpusModel
          --sonnet-model <model>     Override DefaultSonnetModel
          --haiku-model <model>      Override DefaultHaikuModel
          --subagent-model <model>   Override SubagentModel
          --skip-prereqs             Skip developer tools & CLI checks (Git, PS7, WT, VS Code, Node, gh, glab, bdata)
          --skip-extended-tools      Skip language toolchains, npm/Python packages, LSP runtimes, PostgreSQL, pgAdmin
          --skip-deepseek-harness    Skip installing/configuring DeepSeek Harness (dsh) and OpenRouter
          --only-deepseek-harness    Install/configure DeepSeek Harness (dsh) only, then exit
          --skip-antigravity         Skip installing Antigravity CLI (agy) and syncing Claude skills/plugins
          --skip-shell-customization Skip Cascadia Code Nerd Font, Oh My Posh M365Princess theme, and profile setup
          --install-wsl              Enable WSL 2 and Ubuntu WSL installation/check
          --wsl-distro <name>        Override WSL distribution name (default: Ubuntu; implies --install-wsl)
          --skip-wsl                 Disable WSL and Ubuntu WSL installation even if enabled in .exe.config
          --update-only              Update installed tools, Claude Code, plugins, and user configuration only
          --unattended               Run non-interactively without prompts or exit pause
          --dry-run                  Preview all actions without modifying disk or registry
          --uninstall                Uninstall only components recorded as installed by this installer
          --only-extended <match>    Install (or preview) a single matching winget-backed extended tool and exit
          --only-antigravity         Install/sync Antigravity CLI (agy) skills and plugins only, then exit
          --only-shell-customization Install Cascadia Code Nerd Font, Oh My Posh M365Princess theme, and profiles only, then exit
          --generate-config [path]   Write a clean default .exe.config template and exit
          --help, -h                 Show this help message and exit
        """;

    /// <summary>
    /// Parses a comma-separated list of values, trimming whitespace and omitting blank items.
    /// </summary>
    public static List<string> ParseCsvList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return raw
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Parses semicolon-separated <c>name=owner/repo</c> marketplace definitions.
    /// </summary>
    public static List<MarketplaceDefinition> ParseMarketplaces(string? raw, List<string>? warnings = null)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var result = new List<MarketplaceDefinition>();
        string[] entries = raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (string entry in entries)
        {
            int equalsIndex = entry.IndexOf('=');
            if (equalsIndex <= 0 || equalsIndex >= entry.Length - 1)
            {
                warnings?.Add($"Ignored invalid Marketplaces entry '{entry}' (expected 'name=owner/repo').");
                continue;
            }

            string name = entry[..equalsIndex].Trim();
            string repo = entry[(equalsIndex + 1)..].Trim();

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(repo))
            {
                warnings?.Add($"Ignored invalid Marketplaces entry '{entry}' (empty name or repo).");
                continue;
            }

            result.Add(new MarketplaceDefinition(name, repo));
        }

        return result;
    }

    private static string GetPortableFileName(string path)
    {
        int separatorIndex = path.LastIndexOfAny(['\\', '/']);
        return separatorIndex >= 0 ? path[(separatorIndex + 1)..] : path;
    }

    private static bool IsManagedHostExecutable(string fileName) =>
        fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("testhost.exe", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("testhost.x86.exe", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("vstest.console.exe", StringComparison.OrdinalIgnoreCase);

    private static string ResolveConfigPath(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            try
            {
                return Path.GetFullPath(Environment.ExpandEnvironmentVariables(overridePath.Trim()));
            }
            catch
            {
                return overridePath.Trim();
            }
        }

        return ResolveDefaultConfigPath();
    }

    private static string? ExtractCliConfigPath(string[] args, List<string> warnings)
    {
        string? configPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];

            if (arg.Equals("--config", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    configPath = args[++i];
                }
                else
                {
                    warnings.Add("Missing file path after '--config'; using default config path.");
                }
            }
            else if (arg.StartsWith("--config=", StringComparison.OrdinalIgnoreCase))
            {
                string value = arg["--config=".Length..];
                if (!string.IsNullOrWhiteSpace(value))
                {
                    configPath = value;
                }
                else
                {
                    warnings.Add("Empty file path in '--config='; using default config path.");
                }
            }
        }

        return configPath;
    }

    private static void TryLoadXmlConfig(string path, InstallerConfig config, List<string> warnings)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Load(path);
        }
        catch (Exception ex)
        {
            config.ConfigFileLoaded = false;
            warnings.Add($"Failed to parse '{path}' ({ex.Message}). Falling back to compiled defaults.");
            return;
        }

        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        XElement? appSettings = doc.Root?.Element("appSettings")
            ?? doc.Descendants("appSettings").FirstOrDefault();

        if (appSettings is not null)
        {
            foreach (XElement element in appSettings.Elements())
            {
                string localName = element.Name.LocalName;
                if (localName.Equals("clear", StringComparison.OrdinalIgnoreCase))
                {
                    settings.Clear();
                }
                else if (localName.Equals("remove", StringComparison.OrdinalIgnoreCase))
                {
                    string? key = element.Attribute("key")?.Value;
                    if (!string.IsNullOrWhiteSpace(key))
                    {
                        settings.Remove(key);
                    }
                }
                else if (localName.Equals("add", StringComparison.OrdinalIgnoreCase))
                {
                    string? key = element.Attribute("key")?.Value;
                    string? value = element.Attribute("value")?.Value;
                    if (!string.IsNullOrWhiteSpace(key) && value is not null)
                    {
                        settings[key.Trim()] = value;
                    }
                }
            }
        }

        config.ConfigFileLoaded = true;
        ApplyAppSettings(settings, config, warnings);
    }

    private static void ApplyAppSettings(
        Dictionary<string, string> settings,
        InstallerConfig config,
        List<string> warnings)
    {
        // Strings (non-empty fallback to default, except AnthropicAuthToken where "" is valid)
        config.AnthropicBaseUrl = GetNonEmptyString(settings, nameof(config.AnthropicBaseUrl), DefaultValues.AnthropicBaseUrl);
        if (settings.TryGetValue(nameof(config.AnthropicAuthToken), out string? rawToken))
        {
            config.AnthropicAuthToken = rawToken.Trim();
        }

        config.ApiTimeoutMs = GetPositiveInt(settings, nameof(config.ApiTimeoutMs), DefaultValues.ApiTimeoutMs, warnings);
        config.OpenRouterBaseUrl = GetNonEmptyString(settings, nameof(config.OpenRouterBaseUrl), DefaultValues.OpenRouterBaseUrl);
        if (settings.TryGetValue(nameof(config.OpenRouterApiKey), out string? rawOpenRouterKey))
        {
            config.OpenRouterApiKey = rawOpenRouterKey.Trim();
        }

        config.DefaultOpusModel = GetNonEmptyString(settings, nameof(config.DefaultOpusModel), DefaultValues.DefaultOpusModel);
        config.DefaultSonnetModel = GetNonEmptyString(settings, nameof(config.DefaultSonnetModel), DefaultValues.DefaultSonnetModel);
        config.DefaultHaikuModel = GetNonEmptyString(settings, nameof(config.DefaultHaikuModel), DefaultValues.DefaultHaikuModel);
        config.SubagentModel = GetNonEmptyString(settings, nameof(config.SubagentModel), DefaultValues.SubagentModel);
        config.DisableUnknownModelWindowEnforcement = GetBool(
            settings,
            nameof(config.DisableUnknownModelWindowEnforcement),
            DefaultValues.DisableUnknownModelWindowEnforcement,
            warnings);

        config.PrimaryModel = GetNonEmptyString(settings, nameof(config.PrimaryModel), DefaultValues.PrimaryModel);
        config.EffortLevel = GetNonEmptyString(settings, nameof(config.EffortLevel), DefaultValues.EffortLevel);
        config.AlwaysThinkingEnabled = GetBool(settings, nameof(config.AlwaysThinkingEnabled), DefaultValues.AlwaysThinkingEnabled, warnings);
        config.DisableClaudeAiConnectors = GetBool(settings, nameof(config.DisableClaudeAiConnectors), DefaultValues.DisableClaudeAiConnectors, warnings);
        config.DisableBundledSkills = GetBool(settings, nameof(config.DisableBundledSkills), DefaultValues.DisableBundledSkills, warnings);
        config.DisableRemoteControl = GetBool(settings, nameof(config.DisableRemoteControl), DefaultValues.DisableRemoteControl, warnings);
        config.DisableWorkflows = GetBool(settings, nameof(config.DisableWorkflows), DefaultValues.DisableWorkflows, warnings);
        config.DisableArtifact = GetBool(settings, nameof(config.DisableArtifact), DefaultValues.DisableArtifact, warnings);
        config.AutoUpdatesChannel = GetNonEmptyString(settings, nameof(config.AutoUpdatesChannel), DefaultValues.AutoUpdatesChannel);
        config.TuiMode = GetNonEmptyString(settings, nameof(config.TuiMode), DefaultValues.TuiMode);
        config.SkipDangerousModePermissionPrompt = GetBool(
            settings,
            nameof(config.SkipDangerousModePermissionPrompt),
            DefaultValues.SkipDangerousModePermissionPrompt,
            warnings);
        config.Theme = GetNonEmptyString(settings, nameof(config.Theme), DefaultValues.Theme);
        config.AutoCompactEnabled = GetBool(settings, nameof(config.AutoCompactEnabled), DefaultValues.AutoCompactEnabled, warnings);

        if (settings.TryGetValue(nameof(config.DeniedPermissions), out string? deniedRaw))
        {
            config.DeniedPermissions = ParseCsvList(deniedRaw);
        }

        if (settings.TryGetValue(nameof(config.ModelSettingsJson), out string? modelJsonRaw) &&
            !string.IsNullOrWhiteSpace(modelJsonRaw))
        {
            if (IsValidJsonObject(modelJsonRaw))
            {
                config.ModelSettingsJson = modelJsonRaw.Trim();
            }
            else
            {
                warnings.Add("Invalid JSON in 'ModelSettingsJson'; falling back to compiled default.");
                config.ModelSettingsJson = DefaultValues.ModelSettingsJson;
            }
        }

        if (settings.TryGetValue(nameof(config.Marketplaces), out string? marketplacesRaw))
        {
            config.Marketplaces = ParseMarketplaces(marketplacesRaw, warnings);
        }

        if (settings.TryGetValue(nameof(config.EnabledPlugins), out string? enabledPluginsRaw))
        {
            config.EnabledPlugins = ParseCsvList(enabledPluginsRaw);
        }

        if (settings.TryGetValue(nameof(config.DisabledPlugins), out string? disabledPluginsRaw))
        {
            config.DisabledPlugins = ParseCsvList(disabledPluginsRaw);
        }

        config.InstallGit = GetBool(settings, nameof(config.InstallGit), DefaultValues.InstallGit, warnings);
        config.InstallPowerShell7 = GetBool(settings, nameof(config.InstallPowerShell7), DefaultValues.InstallPowerShell7, warnings);
        config.InstallWindowsTerminal = GetBool(settings, nameof(config.InstallWindowsTerminal), DefaultValues.InstallWindowsTerminal, warnings);
        config.InstallVSCode = GetBool(settings, nameof(config.InstallVSCode), DefaultValues.InstallVSCode, warnings);
        config.InstallNodeJs = GetBool(settings, nameof(config.InstallNodeJs), DefaultValues.InstallNodeJs, warnings);
        config.InstallGitHubCli = GetBool(settings, nameof(config.InstallGitHubCli), DefaultValues.InstallGitHubCli, warnings);
        config.InstallGitLabCli = GetBool(settings, nameof(config.InstallGitLabCli), DefaultValues.InstallGitLabCli, warnings);
        config.InstallBrightDataCli = GetBool(settings, nameof(config.InstallBrightDataCli), DefaultValues.InstallBrightDataCli, warnings);
        config.BrightDataCliPackage = GetNonEmptyString(settings, nameof(config.BrightDataCliPackage), DefaultValues.BrightDataCliPackage);
        config.InstallWsl = GetBool(settings, nameof(config.InstallWsl), DefaultValues.InstallWsl, warnings);
        config.InstallUbuntuWsl = GetBool(settings, nameof(config.InstallUbuntuWsl), DefaultValues.InstallUbuntuWsl, warnings);
        config.WslDistroName = GetNonEmptyString(settings, nameof(config.WslDistroName), DefaultValues.WslDistroName);
        config.InstallClaudeCode = GetBool(settings, nameof(config.InstallClaudeCode), DefaultValues.InstallClaudeCode, warnings);
        config.InstallExtendedToolchain = GetBool(settings, nameof(config.InstallExtendedToolchain), DefaultValues.InstallExtendedToolchain, warnings);
        config.InstallDeepSeekHarness = GetBool(settings, nameof(config.InstallDeepSeekHarness), DefaultValues.InstallDeepSeekHarness, warnings);
        config.DeepSeekHarnessPackage = GetNonEmptyString(settings, nameof(config.DeepSeekHarnessPackage), DefaultValues.DeepSeekHarnessPackage);
        config.DeepSeekHarnessProfile = GetNonEmptyString(settings, nameof(config.DeepSeekHarnessProfile), DefaultValues.DeepSeekHarnessProfile);
        config.InstallAntigravityCli = GetBool(settings, nameof(config.InstallAntigravityCli), DefaultValues.InstallAntigravityCli, warnings);
        config.InstallShellCustomization = GetBool(settings, nameof(config.InstallShellCustomization), DefaultValues.InstallShellCustomization, warnings);
        config.InstallAndUpdatePlugins = GetBool(settings, nameof(config.InstallAndUpdatePlugins), DefaultValues.InstallAndUpdatePlugins, warnings);
        config.InstallUserRules = GetBool(settings, nameof(config.InstallUserRules), DefaultValues.InstallUserRules, warnings);
        config.ConfigureTerminalAndPwshProfile = GetBool(
            settings,
            nameof(config.ConfigureTerminalAndPwshProfile),
            DefaultValues.ConfigureTerminalAndPwshProfile,
            warnings);

        config.ClaudeInstallScriptUrl = GetNonEmptyString(settings, nameof(config.ClaudeInstallScriptUrl), DefaultValues.ClaudeInstallScriptUrl);
        config.VSCodeDownloadUrl = GetNonEmptyString(settings, nameof(config.VSCodeDownloadUrl), DefaultValues.VSCodeDownloadUrl);
    }

    private static string GetNonEmptyString(Dictionary<string, string> settings, string key, string fallback)
    {
        if (settings.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value))
        {
            return value.Trim();
        }

        return fallback;
    }

    private static int GetPositiveInt(
        Dictionary<string, string> settings,
        string key,
        int fallback,
        List<string> warnings)
    {
        if (!settings.TryGetValue(key, out string? raw) || string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
        {
            return parsed;
        }

        warnings.Add($"Invalid positive integer '{raw}' for '{key}'; using default {fallback}.");
        return fallback;
    }

    private static bool GetBool(
        Dictionary<string, string> settings,
        string key,
        bool fallback,
        List<string> warnings)
    {
        if (!settings.TryGetValue(key, out string? raw) || string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        string trimmed = raw.Trim();
        if (bool.TryParse(trimmed, out bool parsed))
        {
            return parsed;
        }

        if (trimmed is "1" or "yes" or "YES" or "Yes")
        {
            return true;
        }

        if (trimmed is "0" or "no" or "NO" or "No")
        {
            return false;
        }

        warnings.Add($"Invalid boolean '{raw}' for '{key}'; using default {fallback.ToString().ToLowerInvariant()}.");
        return fallback;
    }

    private static bool IsValidJsonObject(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyCliOverrides(
        string[] args,
        string defaultConfigPath,
        InstallerConfig config,
        List<string> warnings)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            (string option, string? inlineValue) = SplitInlineOption(arg);

            switch (option.ToLowerInvariant())
            {
                case "--config":
                    // Already handled in pre-scan; advance index if separate value token was provided.
                    if (inlineValue is null && i + 1 < args.Length)
                    {
                        i++;
                    }
                    break;

                case "--api-key":
                    if (TryReadOptionValue(option, inlineValue, args, ref i, warnings, out string apiKey))
                    {
                        config.AnthropicAuthToken = apiKey.Trim();
                    }
                    break;

                case "--base-url":
                    if (TryReadOptionValue(option, inlineValue, args, ref i, warnings, out string baseUrl) &&
                        !string.IsNullOrWhiteSpace(baseUrl))
                    {
                        config.AnthropicBaseUrl = baseUrl.Trim();
                    }
                    break;

                case "--openrouter-api-key":
                    if (TryReadOptionValue(option, inlineValue, args, ref i, warnings, out string openRouterKey))
                    {
                        config.OpenRouterApiKey = openRouterKey.Trim();
                    }
                    break;

                case "--openrouter-base-url":
                    if (TryReadOptionValue(option, inlineValue, args, ref i, warnings, out string openRouterBaseUrl) &&
                        !string.IsNullOrWhiteSpace(openRouterBaseUrl))
                    {
                        config.OpenRouterBaseUrl = openRouterBaseUrl.Trim();
                    }
                    break;

                case "--opus-model":
                    if (TryReadOptionValue(option, inlineValue, args, ref i, warnings, out string opusModel) &&
                        !string.IsNullOrWhiteSpace(opusModel))
                    {
                        config.DefaultOpusModel = opusModel.Trim();
                    }
                    break;

                case "--sonnet-model":
                    if (TryReadOptionValue(option, inlineValue, args, ref i, warnings, out string sonnetModel) &&
                        !string.IsNullOrWhiteSpace(sonnetModel))
                    {
                        config.DefaultSonnetModel = sonnetModel.Trim();
                    }
                    break;

                case "--haiku-model":
                    if (TryReadOptionValue(option, inlineValue, args, ref i, warnings, out string haikuModel) &&
                        !string.IsNullOrWhiteSpace(haikuModel))
                    {
                        config.DefaultHaikuModel = haikuModel.Trim();
                    }
                    break;

                case "--subagent-model":
                    if (TryReadOptionValue(option, inlineValue, args, ref i, warnings, out string subagentModel) &&
                        !string.IsNullOrWhiteSpace(subagentModel))
                    {
                        config.SubagentModel = subagentModel.Trim();
                    }
                    break;

                case "--skip-prereqs":
                    config.SkipPrereqs = true;
                    break;

                case "--skip-extended-tools":
                    config.InstallExtendedToolchain = false;
                    break;

                case "--skip-deepseek-harness":
                    config.InstallDeepSeekHarness = false;
                    break;

                case "--only-deepseek-harness":
                    config.OnlyDeepSeekHarness = true;
                    break;

                case "--skip-antigravity":
                    config.InstallAntigravityCli = false;
                    break;

                case "--skip-shell-customization":
                    config.InstallShellCustomization = false;
                    break;

                case "--install-wsl":
                case "--install-ubuntu-wsl":
                    config.InstallWsl = true;
                    config.InstallUbuntuWsl = true;
                    break;

                case "--wsl-distro":
                    if (TryReadOptionValue(option, inlineValue, args, ref i, warnings, out string wslDistro) &&
                        !string.IsNullOrWhiteSpace(wslDistro))
                    {
                        config.InstallWsl = true;
                        config.InstallUbuntuWsl = true;
                        config.WslDistroName = wslDistro.Trim();
                    }
                    break;

                case "--skip-wsl":
                    config.InstallWsl = false;
                    config.InstallUbuntuWsl = false;
                    break;

                case "--update-only":
                    config.UpdateOnly = true;
                    break;

                case "--unattended":
                    config.Unattended = true;
                    break;

                case "--dry-run":
                    config.DryRun = true;
                    break;

                case "--uninstall":
                    config.Uninstall = true;
                    break;

                case "--only-extended":
                    if (TryReadOptionValue(option, inlineValue, args, ref i, warnings, out string onlyExtended) &&
                        !string.IsNullOrWhiteSpace(onlyExtended))
                    {
                        config.OnlyExtendedTool = onlyExtended.Trim();
                    }
                    break;

                case "--only-antigravity":
                    config.OnlyAntigravity = true;
                    break;

                case "--only-shell-customization":
                    config.OnlyShellCustomization = true;
                    break;

                case "--generate-config":
                    if (!string.IsNullOrWhiteSpace(inlineValue))
                    {
                        config.GenerateConfigPath = inlineValue.Trim();
                    }
                    else if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                    {
                        config.GenerateConfigPath = args[++i].Trim();
                    }
                    else
                    {
                        config.GenerateConfigPath = defaultConfigPath;
                    }
                    break;

                case "--help":
                case "-h":
                case "/?":
                    config.ShowHelp = true;
                    break;

                default:
                    warnings.Add($"Unrecognized command-line option '{arg}'.");
                    break;
            }
        }
    }

    private static (string Option, string? InlineValue) SplitInlineOption(string arg)
    {
        if (arg.StartsWith("--", StringComparison.Ordinal))
        {
            int eqIdx = arg.IndexOf('=');
            if (eqIdx > 2)
            {
                return (arg[..eqIdx], arg[(eqIdx + 1)..]);
            }
        }

        return (arg, null);
    }

    private static bool TryReadOptionValue(
        string optionName,
        string? inlineValue,
        string[] args,
        ref int index,
        List<string> warnings,
        out string value)
    {
        if (inlineValue is not null)
        {
            value = inlineValue;
            return true;
        }

        if (index + 1 < args.Length)
        {
            value = args[++index];
            return true;
        }

        warnings.Add($"Missing value for CLI option '{optionName}'.");
        value = string.Empty;
        return false;
    }
}
