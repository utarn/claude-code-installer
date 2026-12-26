namespace ClaudeCodeInstaller.Config;

/// <summary>
/// Compiled fallback default values matching <c>App.config</c> so the installer
/// operates standalone even if <c>&lt;executable&gt;.exe.config</c> is missing or incomplete.
/// </summary>
public static class DefaultValues
{
    // 1. API Endpoint & Authentication
    public const string AnthropicBaseUrl = "https://openrouter.ai/api";
    public const string AnthropicAuthToken = "";
    public const int ApiTimeoutMs = 3_000_000;
    public const string OpenRouterBaseUrl = "https://openrouter.ai/api/v1";
    public const string OpenRouterApiKey = "";

    // 2. Model Routing & Context Window Settings
    public const string DefaultOpusModel = "thinkingmachines/inkling-2-small:floor";
    public const string DefaultSonnetModel = "deepseek/deepseek-v4.1-flash-1214:floor";
    public const string DefaultHaikuModel = "deepseek/deepseek-v4.1-flash-1214:floor";
    public const string SubagentModel = "deepseek/deepseek-v4.1-flash-1214:floor";
    public const bool DisableUnknownModelWindowEnforcement = true;

    // 3. Claude Code Preferences
    public const string PrimaryModel = "opus";
    public const string EffortLevel = "xhigh";
    public const bool AlwaysThinkingEnabled = true;
    public const bool DisableClaudeAiConnectors = true;
    public const bool DisableBundledSkills = true;
    public const bool DisableRemoteControl = true;
    public const bool DisableWorkflows = true;
    public const bool DisableArtifact = true;
    public const string AutoUpdatesChannel = "latest";
    public const string TuiMode = "default";
    public const bool SkipDangerousModePermissionPrompt = true;
    public const string Theme = "dark";
    public const bool AutoCompactEnabled = true;

    public const string DeniedPermissions =
        "EnterPlanMode,ExitPlanMode,DesignSync,NotebookEdit,SendMessage,PushNotification,RemoteTrigger,ReportFindings,ScheduleWakeup,AskUserQuestion,CronCreate,CronDelete,CronList";

    public const string ModelSettingsJson =
        """{"deepseek/deepseek-v4.1-flash-1214:floor":{"effortLevel":"medium"},"glm-latest":{"effortLevel":"high"},"gemini-3.7-flash":{"effortLevel":"high"}}""";

    // 4. Plugin Marketplaces & Plugins
    public const string Marketplaces =
        "utarn=utarn/engineer-skills;done=handgemacht-ai/done";

    public const string EnabledPlugins =
        "utarn-skills@utarn,done@done,pyright-lsp@claude-plugins-official,clangd-lsp@claude-plugins-official,rust-analyzer-lsp@claude-plugins-official,frontend-design@claude-plugins-official,superpowers@claude-plugins-official,playwright@claude-plugins-official,typescript-lsp@claude-plugins-official,code-review@claude-plugins-official,github@claude-plugins-official,csharp-lsp@claude-plugins-official,brightdata-plugin@claude-plugins-official";

    public const string DisabledPlugins =
        "gopls-lsp@claude-plugins-official,lua-lsp@claude-plugins-official,liquid-lsp@claude-plugins-official,skill-creator@claude-plugins-official,claude-md-management@claude-plugins-official,code-simplifier@claude-plugins-official,feature-dev@claude-plugins-official,security-guidance@claude-plugins-official";

    // 5. Installation & Configuration Step Toggles
    public const bool InstallGit = true;
    public const bool InstallPowerShell7 = true;
    public const bool InstallWindowsTerminal = true;
    public const bool InstallVSCode = true;
    public const bool InstallNodeJs = true;
    public const bool InstallGitHubCli = true;
    public const bool InstallGitLabCli = true;
    public const bool InstallBrightDataCli = true;
    public const bool InstallWsl = false;
    public const bool InstallUbuntuWsl = true;
    public const string WslDistroName = "Ubuntu";
    public const string BrightDataCliPackage = "@brightdata/cli";
    public const bool InstallClaudeCode = true;
    public const bool InstallExtendedToolchain = true;
    public const bool InstallDeepSeekHarness = true;
    public const string DeepSeekHarnessPackage = "@deepseek-ai/dsh";
    public const string DeepSeekHarnessProfile = "web";
    public const bool InstallAntigravityCli = true;
    public const bool InstallShellCustomization = true;
    public const bool InstallAndUpdatePlugins = true;
    public const bool InstallUserRules = true;
    public const bool ConfigureTerminalAndPwshProfile = true;

    // 6. Installer Download URLs
    public const string ClaudeInstallScriptUrl = "https://claude.ai/install.ps1";
    public const string VSCodeDownloadUrl = "https://update.code.visualstudio.com/latest/win32-x64-user/stable";
}
