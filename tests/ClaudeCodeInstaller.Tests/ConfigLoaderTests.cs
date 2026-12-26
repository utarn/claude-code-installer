using System.Text;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Tests.TestHelpers;

namespace ClaudeCodeInstaller.Tests;

public sealed class ConfigLoaderTests
{
    [Fact]
    public void Load_WhenExeConfigMissing_FallsBackToDefaultValuesWithWarning()
    {
        using var temp = new TempDirectoryScope();
        string missingConfigPath = temp.GetPath("NonExistent.exe.config");

        InstallerConfig config = ConfigLoader.Load(args: [], configPathOverride: missingConfigPath);

        Assert.False(config.ConfigFileLoaded);
        Assert.Equal(Path.GetFullPath(missingConfigPath), config.ConfigFilePath);
        Assert.False(string.IsNullOrWhiteSpace(config.ConfigLoadWarning));
        Assert.Contains("not found", config.ConfigLoadWarning, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("https://openrouter.ai/api", config.AnthropicBaseUrl);
        Assert.Equal(string.Empty, config.AnthropicAuthToken);
        Assert.Equal(3_000_000, config.ApiTimeoutMs);
        Assert.Equal("https://openrouter.ai/api/v1", config.OpenRouterBaseUrl);
        Assert.Equal(string.Empty, config.OpenRouterApiKey);
        Assert.True(config.InstallDeepSeekHarness);
        Assert.Equal("@deepseek-ai/dsh", config.DeepSeekHarnessPackage);
        Assert.Equal("web", config.DeepSeekHarnessProfile);

        Assert.Equal("thinkingmachines/inkling-2-small:floor", config.DefaultOpusModel);
        Assert.Equal("deepseek/deepseek-v4.1-flash-1214:floor", config.DefaultSonnetModel);
        Assert.Equal("deepseek/deepseek-v4.1-flash-1214:floor", config.DefaultHaikuModel);
        Assert.Equal("deepseek/deepseek-v4.1-flash-1214:floor", config.SubagentModel);
        Assert.True(config.DisableUnknownModelWindowEnforcement);

        Assert.Equal("opus", config.PrimaryModel);
        Assert.Equal("xhigh", config.EffortLevel);
        Assert.True(config.AlwaysThinkingEnabled);

        Assert.Collection(
            config.Marketplaces,
            mp =>
            {
                Assert.Equal("utarn", mp.Name);
                Assert.Equal("utarn/engineer-skills", mp.Repo);
            },
            mp =>
            {
                Assert.Equal("done", mp.Name);
                Assert.Equal("handgemacht-ai/done", mp.Repo);
            });

        Assert.Equal(13, config.EnabledPlugins.Count);
        Assert.Contains("utarn-skills@utarn", config.EnabledPlugins);
        Assert.Contains("done@done", config.EnabledPlugins);
        Assert.Contains("brightdata-plugin@claude-plugins-official", config.EnabledPlugins);
        Assert.Contains("csharp-lsp@claude-plugins-official", config.EnabledPlugins);

        Assert.Equal(8, config.DisabledPlugins.Count);
        Assert.Contains("gopls-lsp@claude-plugins-official", config.DisabledPlugins);
        Assert.Contains("security-guidance@claude-plugins-official", config.DisabledPlugins);
    }

    [Fact]
    public void Load_WhenCustomExeConfigProvided_OverridesAllConfiguredValues()
    {
        using var temp = new TempDirectoryScope();
        string customConfigPath = temp.GetPath("CustomInstaller.exe.config");

        const string xml = """
            <?xml version="1.0" encoding="utf-8" ?>
            <configuration>
              <appSettings>
                <add key="AnthropicBaseUrl" value="https://proxy.example.internal" />
                <add key="AnthropicAuthToken" value="dummy-auth-token-000111222" />
                <add key="ApiTimeoutMs" value="120000" />
                <add key="OpenRouterBaseUrl" value="https://openrouter.example/v1" />
                <add key="OpenRouterApiKey" value="sk-or-custom-config-key" />
                <add key="DefaultOpusModel" value="custom-opus-v2" />
                <add key="DefaultSonnetModel" value="custom-sonnet-v2" />
                <add key="DefaultHaikuModel" value="custom-haiku-v2" />
                <add key="SubagentModel" value="custom-subagent-v2" />
                <add key="DisableUnknownModelWindowEnforcement" value="false" />
                <add key="PrimaryModel" value="sonnet" />
                <add key="EffortLevel" value="high" />
                <add key="AlwaysThinkingEnabled" value="false" />
                <add key="Marketplaces" value="corp=acme/claude-skills;extra=acme/extra-plugins" />
                <add key="EnabledPlugins" value="corp-core@corp, extra-tool@extra" />
                <add key="DisabledPlugins" value="legacy-lsp@corp" />
                <add key="InstallGit" value="false" />
                <add key="InstallPowerShell7" value="false" />
                <add key="InstallWindowsTerminal" value="false" />
                <add key="InstallVSCode" value="false" />
                <add key="InstallClaudeCode" value="false" />
                <add key="InstallDeepSeekHarness" value="false" />
                <add key="DeepSeekHarnessPackage" value="@deepseek-ai/dsh-next" />
                <add key="DeepSeekHarnessProfile" value="headless" />
                <add key="InstallAndUpdatePlugins" value="false" />
                <add key="InstallUserRules" value="false" />
                <add key="ConfigureTerminalAndPwshProfile" value="false" />
              </appSettings>
            </configuration>
            """;

        File.WriteAllText(customConfigPath, xml, Encoding.UTF8);

        InstallerConfig config = ConfigLoader.Load(args: [], configPathOverride: customConfigPath);

        Assert.True(config.ConfigFileLoaded);
        Assert.Null(config.ConfigLoadWarning);

        Assert.Equal("https://proxy.example.internal", config.AnthropicBaseUrl);
        Assert.Equal("dummy-auth-token-000111222", config.AnthropicAuthToken);
        Assert.Equal(120_000, config.ApiTimeoutMs);
        Assert.Equal("https://openrouter.example/v1", config.OpenRouterBaseUrl);
        Assert.Equal("sk-or-custom-config-key", config.OpenRouterApiKey);

        Assert.Equal("custom-opus-v2", config.DefaultOpusModel);
        Assert.Equal("custom-sonnet-v2", config.DefaultSonnetModel);
        Assert.Equal("custom-haiku-v2", config.DefaultHaikuModel);
        Assert.Equal("custom-subagent-v2", config.SubagentModel);
        Assert.False(config.DisableUnknownModelWindowEnforcement);

        Assert.Equal("sonnet", config.PrimaryModel);
        Assert.Equal("high", config.EffortLevel);
        Assert.False(config.AlwaysThinkingEnabled);

        Assert.Equal(
            [new MarketplaceDefinition("corp", "acme/claude-skills"), new MarketplaceDefinition("extra", "acme/extra-plugins")],
            config.Marketplaces);
        Assert.Equal(["corp-core@corp", "extra-tool@extra"], config.EnabledPlugins);
        Assert.Equal(["legacy-lsp@corp"], config.DisabledPlugins);

        Assert.False(config.InstallGit);
        Assert.False(config.InstallPowerShell7);
        Assert.False(config.InstallWindowsTerminal);
        Assert.False(config.InstallVSCode);
        Assert.False(config.InstallClaudeCode);
        Assert.False(config.InstallDeepSeekHarness);
        Assert.Equal("@deepseek-ai/dsh-next", config.DeepSeekHarnessPackage);
        Assert.Equal("headless", config.DeepSeekHarnessProfile);
        Assert.False(config.InstallAndUpdatePlugins);
        Assert.False(config.InstallUserRules);
        Assert.False(config.ConfigureTerminalAndPwshProfile);
    }

    [Fact]
    public void Load_WhenPartialExeConfigProvided_MergesSpecifiedKeysWithCompiledDefaults()
    {
        using var temp = new TempDirectoryScope();
        string partialConfigPath = temp.GetPath("Partial.exe.config");

        const string xml = """
            <?xml version="1.0" encoding="utf-8" ?>
            <configuration>
              <appSettings>
                <add key="DefaultOpusModel" value="custom-opus-partial" />
                <add key="InstallVSCode" value="false" />
              </appSettings>
            </configuration>
            """;

        File.WriteAllText(partialConfigPath, xml, Encoding.UTF8);

        InstallerConfig config = ConfigLoader.Load(args: [], configPathOverride: partialConfigPath);

        Assert.True(config.ConfigFileLoaded);
        Assert.Null(config.ConfigLoadWarning);

        // Overridden keys
        Assert.Equal("custom-opus-partial", config.DefaultOpusModel);
        Assert.False(config.InstallVSCode);

        // Compiled fallback defaults preserved
        Assert.Equal(DefaultValues.AnthropicBaseUrl, config.AnthropicBaseUrl);
        Assert.Equal(DefaultValues.DefaultSonnetModel, config.DefaultSonnetModel);
        Assert.Equal(DefaultValues.DefaultHaikuModel, config.DefaultHaikuModel);
        Assert.Equal(DefaultValues.SubagentModel, config.SubagentModel);
        Assert.Equal(DefaultValues.ApiTimeoutMs, config.ApiTimeoutMs);
        Assert.True(config.InstallGit);
        Assert.True(config.InstallPowerShell7);
        Assert.True(config.InstallClaudeCode);
        Assert.Equal(2, config.Marketplaces.Count);
        Assert.Equal(13, config.EnabledPlugins.Count);
    }

    [Fact]
    public void Load_WhenMalformedXmlConfig_SetsConfigLoadWarningWithoutThrowingAndUsesDefaults()
    {
        using var temp = new TempDirectoryScope();
        string brokenConfigPath = temp.GetPath("Broken.exe.config");

        File.WriteAllText(
            brokenConfigPath,
            "<configuration><appSettings><add key=\"AnthropicBaseUrl\" value=\"unclosed",
            Encoding.UTF8);

        InstallerConfig config = ConfigLoader.Load(args: [], configPathOverride: brokenConfigPath);

        Assert.False(config.ConfigFileLoaded);
        Assert.False(string.IsNullOrWhiteSpace(config.ConfigLoadWarning));
        Assert.Contains("Failed to parse", config.ConfigLoadWarning, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(DefaultValues.AnthropicBaseUrl, config.AnthropicBaseUrl);
        Assert.Equal(DefaultValues.DefaultOpusModel, config.DefaultOpusModel);
        Assert.Equal(DefaultValues.DefaultSonnetModel, config.DefaultSonnetModel);
        Assert.Equal(DefaultValues.DefaultHaikuModel, config.DefaultHaikuModel);
        Assert.Equal(DefaultValues.SubagentModel, config.SubagentModel);
    }

    [Fact]
    public void ResolveDefaultConfigPath_WithCustomRenamedExe_ReturnsMatchingExeConfigPath()
    {
        string resolved = ConfigLoader.ResolveDefaultConfigPath(
            @"D:\tools\CustomInstaller.exe",
            @"D:\tools");

        Assert.Equal(@"D:\tools\CustomInstaller.exe.config", resolved);
    }

    [Fact]
    public void ResolveDefaultConfigPath_WhenHostedByDotnetExe_FallsBackToBaseDirectoryConfig()
    {
        using var temp = new TempDirectoryScope();
        string expectedExeConfig = temp.GetPath("ClaudeCodeInstaller.exe.config");
        File.WriteAllText(expectedExeConfig, "<configuration><appSettings /></configuration>", Encoding.UTF8);

        string resolved = ConfigLoader.ResolveDefaultConfigPath(
            @"C:\Program Files\dotnet\dotnet.exe",
            temp.RootPath);

        Assert.Equal(expectedExeConfig, resolved);
    }

    [Fact]
    public void Load_CliFlagsOverrideExeConfigValues()
    {
        using var temp = new TempDirectoryScope();
        string exeConfigPath = temp.GetPath("ClaudeCodeInstaller.exe.config");
        string generatedTarget = temp.GetPath("out", "Generated.exe.config");

        const string xml = """
            <?xml version="1.0" encoding="utf-8" ?>
            <configuration>
              <appSettings>
                <add key="AnthropicBaseUrl" value="https://from-xml.example.com" />
                <add key="AnthropicAuthToken" value="xml-token-value-1234" />
                <add key="DefaultOpusModel" value="xml-opus" />
                <add key="DefaultSonnetModel" value="xml-sonnet" />
                <add key="DefaultHaikuModel" value="xml-haiku" />
                <add key="SubagentModel" value="xml-subagent" />
              </appSettings>
            </configuration>
            """;

        File.WriteAllText(exeConfigPath, xml, Encoding.UTF8);

        string[] args =
        [
            "--config", exeConfigPath,
            "--api-key", "cli-override-token-9999",
            "--base-url", "https://from-cli.example.com",
            "--openrouter-api-key", "cli-openrouter-key-5555",
            "--openrouter-base-url=https://openrouter.cli.example/v1",
            "--opus-model", "cli-opus",
            "--sonnet-model=cli-sonnet",
            "--haiku-model", "cli-haiku",
            "--subagent-model=cli-subagent",
            "--dry-run",
            "--unattended",
            "--update-only",
            "--skip-prereqs",
            "--wsl-distro", "Ubuntu-24.04",
            "--generate-config", generatedTarget
        ];

        InstallerConfig config = ConfigLoader.Load(args);

        Assert.True(config.ConfigFileLoaded);
        Assert.Null(config.ConfigLoadWarning);
        Assert.Equal("cli-override-token-9999", config.AnthropicAuthToken);
        Assert.Equal("https://from-cli.example.com", config.AnthropicBaseUrl);
        Assert.Equal("cli-openrouter-key-5555", config.OpenRouterApiKey);
        Assert.Equal("https://openrouter.cli.example/v1", config.OpenRouterBaseUrl);
        Assert.Equal("cli-opus", config.DefaultOpusModel);
        Assert.Equal("cli-sonnet", config.DefaultSonnetModel);
        Assert.Equal("cli-haiku", config.DefaultHaikuModel);
        Assert.Equal("cli-subagent", config.SubagentModel);
        Assert.True(config.DryRun);
        Assert.True(config.Unattended);
        Assert.True(config.UpdateOnly);
        Assert.True(config.SkipPrereqs);
        Assert.True(config.InstallWsl);
        Assert.True(config.InstallUbuntuWsl);
        Assert.Equal("Ubuntu-24.04", config.WslDistroName);
        Assert.Equal(generatedTarget, config.GenerateConfigPath);
    }

    [Fact]
    public void Load_DeepSeekHarnessCliFlags_DisableOrSelectOnlyDeepSeekHarness()
    {
        using var temp = new TempDirectoryScope();
        string configPath = temp.GetPath("ClaudeCodeInstaller.exe.config");
        ConfigLoader.WriteDefaultConfigTemplate(configPath);

        InstallerConfig skipped = ConfigLoader.Load(["--config", configPath, "--skip-deepseek-harness"]);
        Assert.False(skipped.InstallDeepSeekHarness);
        Assert.False(skipped.OnlyDeepSeekHarness);

        InstallerConfig only = ConfigLoader.Load(["--config", configPath, "--only-deepseek-harness"]);
        Assert.True(only.OnlyDeepSeekHarness);
        Assert.True(only.InstallDeepSeekHarness);
    }

    [Fact]
    public void WriteDefaultConfigTemplate_WritesValidUtf8NoBomXmlThatRoundTripsCleanly()
    {
        using var temp = new TempDirectoryScope();
        string templatePath = temp.GetPath("Generated.exe.config");

        ConfigLoader.WriteDefaultConfigTemplate(templatePath);

        Assert.True(File.Exists(templatePath));
        byte[] rawBytes = File.ReadAllBytes(templatePath);
        Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);

        InstallerConfig reloaded = ConfigLoader.Load(args: [], configPathOverride: templatePath);
        Assert.True(reloaded.ConfigFileLoaded);
        Assert.Null(reloaded.ConfigLoadWarning);
        Assert.Equal(DefaultValues.AnthropicBaseUrl, reloaded.AnthropicBaseUrl);
        Assert.Equal(string.Empty, reloaded.AnthropicAuthToken);
        Assert.Equal(DefaultValues.OpenRouterBaseUrl, reloaded.OpenRouterBaseUrl);
        Assert.Equal(string.Empty, reloaded.OpenRouterApiKey);
        Assert.True(reloaded.InstallDeepSeekHarness);
        Assert.Equal(DefaultValues.DeepSeekHarnessPackage, reloaded.DeepSeekHarnessPackage);
        Assert.Equal(DefaultValues.DeepSeekHarnessProfile, reloaded.DeepSeekHarnessProfile);
        Assert.Equal(DefaultValues.DefaultOpusModel, reloaded.DefaultOpusModel);
        Assert.Equal(DefaultValues.DefaultSonnetModel, reloaded.DefaultSonnetModel);
        Assert.Equal(DefaultValues.DefaultHaikuModel, reloaded.DefaultHaikuModel);
        Assert.Equal(DefaultValues.SubagentModel, reloaded.SubagentModel);
    }
}
