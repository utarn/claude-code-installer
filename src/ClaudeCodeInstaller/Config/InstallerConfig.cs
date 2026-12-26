namespace ClaudeCodeInstaller.Config;

/// <summary>
/// Represents a Claude Code plugin marketplace registration (<c>name=owner/repo</c>).
/// </summary>
public sealed record MarketplaceDefinition(string Name, string Repo);

/// <summary>
/// Strongly-typed installer configuration combining compiled defaults,
/// <c>&lt;executable&gt;.exe.config</c> overrides, and command-line flags.
/// </summary>
public sealed class InstallerConfig
{
    // 1. API Endpoint & Authentication
    public string AnthropicBaseUrl { get; set; } = DefaultValues.AnthropicBaseUrl;
    public string AnthropicAuthToken { get; set; } = DefaultValues.AnthropicAuthToken;
    public int ApiTimeoutMs { get; set; } = DefaultValues.ApiTimeoutMs;
    public string OpenRouterBaseUrl { get; set; } = DefaultValues.OpenRouterBaseUrl;
    public string OpenRouterApiKey { get; set; } = DefaultValues.OpenRouterApiKey;

    // 2. Model Routing & Context Window Settings
    public string DefaultOpusModel { get; set; } = DefaultValues.DefaultOpusModel;
    public string DefaultSonnetModel { get; set; } = DefaultValues.DefaultSonnetModel;
    public string DefaultHaikuModel { get; set; } = DefaultValues.DefaultHaikuModel;
    public string SubagentModel { get; set; } = DefaultValues.SubagentModel;
    public bool DisableUnknownModelWindowEnforcement { get; set; } = DefaultValues.DisableUnknownModelWindowEnforcement;

    // 3. Claude Code Preferences
    public string PrimaryModel { get; set; } = DefaultValues.PrimaryModel;
    public string EffortLevel { get; set; } = DefaultValues.EffortLevel;
    public bool AlwaysThinkingEnabled { get; set; } = DefaultValues.AlwaysThinkingEnabled;
    public bool DisableClaudeAiConnectors { get; set; } = DefaultValues.DisableClaudeAiConnectors;
    public bool DisableBundledSkills { get; set; } = DefaultValues.DisableBundledSkills;
    public bool DisableRemoteControl { get; set; } = DefaultValues.DisableRemoteControl;
    public bool DisableWorkflows { get; set; } = DefaultValues.DisableWorkflows;
    public bool DisableArtifact { get; set; } = DefaultValues.DisableArtifact;
    public string AutoUpdatesChannel { get; set; } = DefaultValues.AutoUpdatesChannel;
    public string TuiMode { get; set; } = DefaultValues.TuiMode;
    public bool SkipDangerousModePermissionPrompt { get; set; } = DefaultValues.SkipDangerousModePermissionPrompt;
    public string Theme { get; set; } = DefaultValues.Theme;
    public bool AutoCompactEnabled { get; set; } = DefaultValues.AutoCompactEnabled;
    public List<string> DeniedPermissions { get; set; } = ConfigLoader.ParseCsvList(DefaultValues.DeniedPermissions);
    public string ModelSettingsJson { get; set; } = DefaultValues.ModelSettingsJson;

    // 4. Plugin Marketplaces & Plugins
    public List<MarketplaceDefinition> Marketplaces { get; set; } = ConfigLoader.ParseMarketplaces(DefaultValues.Marketplaces);
    public List<string> EnabledPlugins { get; set; } = ConfigLoader.ParseCsvList(DefaultValues.EnabledPlugins);
    public List<string> DisabledPlugins { get; set; } = ConfigLoader.ParseCsvList(DefaultValues.DisabledPlugins);

    // 5. Installation & Configuration Step Toggles
    public bool InstallGit { get; set; } = DefaultValues.InstallGit;
    public bool InstallPowerShell7 { get; set; } = DefaultValues.InstallPowerShell7;
    public bool InstallWindowsTerminal { get; set; } = DefaultValues.InstallWindowsTerminal;
    public bool InstallVSCode { get; set; } = DefaultValues.InstallVSCode;
    public bool InstallNodeJs { get; set; } = DefaultValues.InstallNodeJs;
    public bool InstallGitHubCli { get; set; } = DefaultValues.InstallGitHubCli;
    public bool InstallGitLabCli { get; set; } = DefaultValues.InstallGitLabCli;
    public bool InstallBrightDataCli { get; set; } = DefaultValues.InstallBrightDataCli;
    public bool InstallWsl { get; set; } = DefaultValues.InstallWsl;
    public bool InstallUbuntuWsl { get; set; } = DefaultValues.InstallUbuntuWsl;
    public string WslDistroName { get; set; } = DefaultValues.WslDistroName;
    public string BrightDataCliPackage { get; set; } = DefaultValues.BrightDataCliPackage;
    public bool InstallClaudeCode { get; set; } = DefaultValues.InstallClaudeCode;
    public bool InstallExtendedToolchain { get; set; } = DefaultValues.InstallExtendedToolchain;
    public bool InstallDeepSeekHarness { get; set; } = DefaultValues.InstallDeepSeekHarness;
    public string DeepSeekHarnessPackage { get; set; } = DefaultValues.DeepSeekHarnessPackage;
    public string DeepSeekHarnessProfile { get; set; } = DefaultValues.DeepSeekHarnessProfile;
    public bool InstallAntigravityCli { get; set; } = DefaultValues.InstallAntigravityCli;
    public bool InstallShellCustomization { get; set; } = DefaultValues.InstallShellCustomization;
    public bool InstallAndUpdatePlugins { get; set; } = DefaultValues.InstallAndUpdatePlugins;
    public bool InstallUserRules { get; set; } = DefaultValues.InstallUserRules;
    public bool ConfigureTerminalAndPwshProfile { get; set; } = DefaultValues.ConfigureTerminalAndPwshProfile;

    // 6. Installer Download URLs
    public string ClaudeInstallScriptUrl { get; set; } = DefaultValues.ClaudeInstallScriptUrl;
    public string VSCodeDownloadUrl { get; set; } = DefaultValues.VSCodeDownloadUrl;

    // 7. CLI Runtime Flags & Load Diagnostics
    public bool DryRun { get; set; }
    public bool Unattended { get; set; }
    public bool Uninstall { get; set; }
    public string? OnlyExtendedTool { get; set; }
    public bool OnlyAntigravity { get; set; }
    public bool OnlyDeepSeekHarness { get; set; }
    public bool OnlyShellCustomization { get; set; }
    public bool UpdateOnly { get; set; }
    public bool SkipPrereqs { get; set; }
    public string? GenerateConfigPath { get; set; }
    public bool ShowHelp { get; set; }
    public string ConfigFilePath { get; set; } = string.Empty;
    public bool ConfigFileLoaded { get; set; }
    public string? ConfigLoadWarning { get; set; }
}
