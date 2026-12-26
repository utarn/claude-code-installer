using System.Text;
using System.Text.Json.Nodes;
using ClaudeCodeInstaller.Claude;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Tests.TestHelpers;

namespace ClaudeCodeInstaller.Tests;

public sealed class ClaudeSettingsManagerTests
{
    [Fact]
    public void ApplySettingsAndRules_OnFreshTempProfile_WritesUtf8NoBomSettingsOnboardingAndTemplates()
    {
        using var temp = new TempDirectoryScope();
        var manager = new ClaudeSettingsManager(temp.UserProfilePath);
        var config = new InstallerConfig();
        const string testApiKey = "dummy-fresh-token-1234567890";

        ClaudeSettingsApplyResult result = manager.ApplySettingsAndRules(config, testApiKey);

        Assert.False(result.DryRun);
        Assert.Null(result.BackupPath);
        Assert.Empty(result.Warnings);
        Assert.True(File.Exists(manager.SettingsFilePath));
        Assert.True(File.Exists(manager.ClaudeJsonFilePath));
        Assert.Equal(5, result.SeededRuleAndSkillPaths.Count);

        // Verify UTF-8 without BOM on all written files
        AssertUtf8WithoutBom(manager.SettingsFilePath);
        AssertUtf8WithoutBom(manager.ClaudeJsonFilePath);
        foreach (string seededPath in result.SeededRuleAndSkillPaths)
        {
            Assert.True(File.Exists(seededPath));
            AssertUtf8WithoutBom(seededPath);
        }

        // Inspect ~/.claude/settings.json structure
        JsonObject settings = JsonNode.Parse(File.ReadAllText(manager.SettingsFilePath, Encoding.UTF8))!.AsObject();
        JsonObject env = settings["env"]!.AsObject();
        Assert.Equal(testApiKey, env["ANTHROPIC_AUTH_TOKEN"]?.GetValue<string>());
        Assert.Equal(DefaultValues.AnthropicBaseUrl, env["ANTHROPIC_BASE_URL"]?.GetValue<string>());
        Assert.Equal("3000000", env["API_TIMEOUT_MS"]?.GetValue<string>());
        Assert.Equal(DefaultValues.DefaultOpusModel, env["ANTHROPIC_DEFAULT_OPUS_MODEL"]?.GetValue<string>());
        Assert.Equal(DefaultValues.DefaultSonnetModel, env["ANTHROPIC_DEFAULT_SONNET_MODEL"]?.GetValue<string>());
        Assert.Equal(DefaultValues.DefaultHaikuModel, env["ANTHROPIC_DEFAULT_HAIKU_MODEL"]?.GetValue<string>());
        Assert.Equal(DefaultValues.SubagentModel, env["CLAUDE_CODE_SUBAGENT_MODEL"]?.GetValue<string>());
        Assert.Equal("true", env["CLAUDE_CODE_DISABLE_UNKNOWN_MODEL_WINDOW_ENFORCEMENT"]?.GetValue<string>());

        // permissions.deny
        JsonArray denyArray = settings["permissions"]!["deny"]!.AsArray();
        List<string> denied = denyArray.Select(static n => n!.GetValue<string>()).ToList();
        Assert.Equal(config.DeniedPermissions, denied);

        // Root preferences
        Assert.Equal("opus", settings["model"]?.GetValue<string>());
        Assert.Equal("xhigh", settings["effortLevel"]?.GetValue<string>());
        Assert.Equal(true, settings["alwaysThinkingEnabled"]?.GetValue<bool>());
        Assert.Equal(true, settings["disableClaudeAiConnectors"]?.GetValue<bool>());
        Assert.Equal(true, settings["disableBundledSkills"]?.GetValue<bool>());
        Assert.Equal(true, settings["disableRemoteControl"]?.GetValue<bool>());
        Assert.Equal(true, settings["disableWorkflows"]?.GetValue<bool>());
        Assert.Equal(true, settings["disableArtifact"]?.GetValue<bool>());
        Assert.Equal("latest", settings["autoUpdatesChannel"]?.GetValue<string>());
        Assert.Equal("default", settings["tui"]?.GetValue<string>());
        Assert.Equal(true, settings["skipDangerousModePermissionPrompt"]?.GetValue<bool>());
        Assert.Equal("dark", settings["theme"]?.GetValue<string>());
        Assert.Equal(true, settings["autoCompactEnabled"]?.GetValue<bool>());

        // modelSettings
        JsonObject modelSettings = settings["modelSettings"]!.AsObject();
        Assert.Equal("medium", modelSettings["deepseek/deepseek-v4.1-flash-1214:floor"]?["effortLevel"]?.GetValue<string>());
        Assert.Equal("high", modelSettings["glm-latest"]?["effortLevel"]?.GetValue<string>());
        Assert.Equal("high", modelSettings["gemini-3.7-flash"]?["effortLevel"]?.GetValue<string>());

        // extraKnownMarketplaces
        JsonObject marketplaces = settings["extraKnownMarketplaces"]!.AsObject();
        Assert.Equal("utarn/engineer-skills", marketplaces["utarn"]?["source"]?["repo"]?.GetValue<string>());
        Assert.Equal("handgemacht-ai/done", marketplaces["done"]?["source"]?["repo"]?.GetValue<string>());
        Assert.Null(marketplaces["brightdata-plugins"]);

        // enabledPlugins
        JsonObject enabledPlugins = settings["enabledPlugins"]!.AsObject();
        foreach (string enabledId in config.EnabledPlugins)
        {
            Assert.Equal(true, enabledPlugins[enabledId]?.GetValue<bool>());
        }

        foreach (string disabledId in config.DisabledPlugins)
        {
            Assert.Equal(false, enabledPlugins[disabledId]?.GetValue<bool>());
        }

        // Inspect ~/.claude.json onboarding state
        JsonObject claudeJson = JsonNode.Parse(File.ReadAllText(manager.ClaudeJsonFilePath, Encoding.UTF8))!.AsObject();
        Assert.Equal(true, claudeJson["hasCompletedOnboarding"]?.GetValue<bool>());
        Assert.Equal("native", claudeJson["installMethod"]?.GetValue<string>());

        // Verify seeded rule/skill templates match RuleTemplates
        Assert.Equal(
            RuleTemplates.Context7RuleMarkdown,
            File.ReadAllText(Path.Combine(manager.ClaudeDirectoryPath, "rules", "context7.md"), Encoding.UTF8));
        Assert.Equal(
            RuleTemplates.GitLabMrWaitingRuleMarkdown,
            File.ReadAllText(Path.Combine(manager.ClaudeDirectoryPath, "rules", "gitlab-mr-waiting.md"), Encoding.UTF8));
        Assert.Equal(
            RuleTemplates.WebSearchRuleMarkdown,
            File.ReadAllText(Path.Combine(manager.ClaudeDirectoryPath, "rules", "web-search.md"), Encoding.UTF8));
        Assert.Equal(
            RuleTemplates.ModelRoutingRuleMarkdown,
            File.ReadAllText(Path.Combine(manager.ClaudeDirectoryPath, "rules", "model-routing.md"), Encoding.UTF8));
        Assert.Equal(
            RuleTemplates.FindDocsSkillMarkdown,
            File.ReadAllText(Path.Combine(manager.ClaudeDirectoryPath, "skills", "find-docs", "SKILL.md"), Encoding.UTF8));
    }

    [Fact]
    public void ApplySettingsAndRules_WithExistingSettingsAndClaudeJson_CreatesBackupAndPreservesCustomUserState()
    {
        using var temp = new TempDirectoryScope();
        var manager = new ClaudeSettingsManager(temp.UserProfilePath);
        Directory.CreateDirectory(manager.ClaudeDirectoryPath);

        const string originalSettingsJson = """
            {
              "env": {
                "ANTHROPIC_AUTH_TOKEN": "old-token-value-1111",
                "ANTHROPIC_BASE_URL": "https://old.endpoint.local",
                "CUSTOM_TEAM_FLAG": "keep-me"
              },
              "permissions": {
                "allow": [
                  "Bash(dotnet test:*)",
                  "Read"
                ],
                "deny": [
                  "OldDeniedTool"
                ]
              },
              "statusLine": {
                "type": "command",
                "command": "my-status-bar"
              },
              "modelSettings": {
                "glm-latest": {
                  "effortLevel": "low",
                  "customField": 42
                },
                "my-private-model": {
                  "effortLevel": "medium"
                }
              },
              "enabledPlugins": {
                "my-team-plugin@internal": true
              }
            }
            """;

        const string originalClaudeJson = """
            {
              "numStartups": 57,
              "machineID": "machine-abc-999",
              "projects": {
                "D:/projects/demo": {
                  "hasTrustDialogAccepted": true
                }
              }
            }
            """;

        File.WriteAllText(manager.SettingsFilePath, originalSettingsJson, Encoding.UTF8);
        File.WriteAllText(manager.ClaudeJsonFilePath, originalClaudeJson, Encoding.UTF8);

        var config = new InstallerConfig
        {
            AnthropicBaseUrl = "https://updated.scigrad.example",
            DefaultOpusModel = "updated-opus-model",
            DefaultSonnetModel = "updated-sonnet-model"
        };

        ClaudeSettingsApplyResult result = manager.ApplySettingsAndRules(config, "new-token-value-22223333");

        // 1. Verify timestamped backup created in .claude/backups/
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath!));
        Assert.StartsWith(manager.BackupsDirectoryPath, result.BackupPath!, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".bak", result.BackupPath!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalSettingsJson, File.ReadAllText(result.BackupPath!, Encoding.UTF8));

        // 2. Verify non-destructive merge of settings.json
        JsonObject mergedSettings = JsonNode.Parse(File.ReadAllText(manager.SettingsFilePath, Encoding.UTF8))!.AsObject();
        Assert.Equal("new-token-value-22223333", mergedSettings["env"]?["ANTHROPIC_AUTH_TOKEN"]?.GetValue<string>());
        Assert.Equal("https://updated.scigrad.example", mergedSettings["env"]?["ANTHROPIC_BASE_URL"]?.GetValue<string>());
        Assert.Equal("updated-opus-model", mergedSettings["env"]?["ANTHROPIC_DEFAULT_OPUS_MODEL"]?.GetValue<string>());
        Assert.Equal("updated-sonnet-model", mergedSettings["env"]?["ANTHROPIC_DEFAULT_SONNET_MODEL"]?.GetValue<string>());
        Assert.Equal("keep-me", mergedSettings["env"]?["CUSTOM_TEAM_FLAG"]?.GetValue<string>());

        // Preserved permissions.allow & custom top-level keys & custom plugin & custom modelSettings fields
        JsonArray allowArray = mergedSettings["permissions"]!["allow"]!.AsArray();
        Assert.Equal(["Bash(dotnet test:*)", "Read"], allowArray.Select(static x => x!.GetValue<string>()).ToList());
        Assert.Equal("my-status-bar", mergedSettings["statusLine"]?["command"]?.GetValue<string>());
        Assert.Equal("high", mergedSettings["modelSettings"]?["glm-latest"]?["effortLevel"]?.GetValue<string>());
        Assert.Equal(42, mergedSettings["modelSettings"]?["glm-latest"]?["customField"]?.GetValue<int>());
        Assert.Equal("medium", mergedSettings["modelSettings"]?["my-private-model"]?["effortLevel"]?.GetValue<string>());
        Assert.Equal(true, mergedSettings["enabledPlugins"]?["my-team-plugin@internal"]?.GetValue<bool>());

        // 3. Verify non-destructive merge of .claude.json
        JsonObject mergedClaudeJson = JsonNode.Parse(File.ReadAllText(manager.ClaudeJsonFilePath, Encoding.UTF8))!.AsObject();
        Assert.Equal(true, mergedClaudeJson["hasCompletedOnboarding"]?.GetValue<bool>());
        Assert.Equal("native", mergedClaudeJson["installMethod"]?.GetValue<string>());
        Assert.Equal(57, mergedClaudeJson["numStartups"]?.GetValue<int>());
        Assert.Equal("machine-abc-999", mergedClaudeJson["machineID"]?.GetValue<string>());
        Assert.Equal(
            true,
            mergedClaudeJson["projects"]?["D:/projects/demo"]?["hasTrustDialogAccepted"]?.GetValue<bool>());
    }

    [Fact]
    public void ApplySettingsAndRules_WhenDryRunTrue_WritesZeroFilesInTempProfile()
    {
        using var temp = new TempDirectoryScope();
        var manager = new ClaudeSettingsManager(temp.UserProfilePath);
        var config = new InstallerConfig
        {
            DryRun = true,
            Unattended = true
        };

        string resolvedKey = manager.ResolveApiKey(config);
        Assert.Equal(ClaudeSettingsManager.DryRunPlaceholderToken, resolvedKey);

        ClaudeSettingsApplyResult result = manager.ApplySettingsAndRules(config, resolvedKey);

        Assert.True(result.DryRun);
        Assert.False(Directory.Exists(manager.ClaudeDirectoryPath));
        Assert.False(File.Exists(manager.SettingsFilePath));
        Assert.False(File.Exists(manager.ClaudeJsonFilePath));
        Assert.Empty(Directory.GetFileSystemEntries(temp.UserProfilePath));
    }

    [Fact]
    public void ApplySettingsAndRules_BacksUpCustomizedRuleBeforeOverwriteAndSkipsBackupWhenOnlyLineEndingsDiffer()
    {
        using var temp = new TempDirectoryScope();
        var manager = new ClaudeSettingsManager(temp.UserProfilePath);
        string rulesDir = Path.Combine(manager.ClaudeDirectoryPath, "rules");
        Directory.CreateDirectory(rulesDir);

        string webSearchRulePath = Path.Combine(rulesDir, "web-search.md");
        string context7RulePath = Path.Combine(rulesDir, "context7.md");

        const string customWebSearchContent = "# Custom user web-search rule\nDo not lose me.\n";
        File.WriteAllText(webSearchRulePath, customWebSearchContent, Encoding.UTF8);

        // Write context7.md with LF-only line endings matching template content
        string lfContext7 = RuleTemplates.Context7RuleMarkdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        File.WriteAllText(context7RulePath, lfContext7, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var config = new InstallerConfig();
        manager.ApplySettingsAndRules(config, "dummy-token-9999");

        // Customized web-search.md should be backed up before overwrite
        Assert.True(Directory.Exists(manager.BackupsDirectoryPath));
        string[] webSearchBackups = Directory.GetFiles(manager.BackupsDirectoryPath, "rules-web-search.md.*.bak");
        Assert.Single(webSearchBackups);
        Assert.Equal(customWebSearchContent, File.ReadAllText(webSearchBackups[0], Encoding.UTF8));
        Assert.Equal(RuleTemplates.WebSearchRuleMarkdown, File.ReadAllText(webSearchRulePath, Encoding.UTF8));

        // Identical-content context7.md (only LF vs CRLF difference) should NOT create a backup or alter line endings
        string[] context7Backups = Directory.GetFiles(manager.BackupsDirectoryPath, "rules-context7.md.*.bak");
        Assert.Empty(context7Backups);
        Assert.Equal(lfContext7, File.ReadAllText(context7RulePath, Encoding.UTF8));
    }

    private static void AssertUtf8WithoutBom(string filePath)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        bool hasUtf8Bom = bytes.Length >= 3 &&
                          bytes[0] == 0xEF &&
                          bytes[1] == 0xBB &&
                          bytes[2] == 0xBF;
        Assert.False(hasUtf8Bom, $"Expected '{filePath}' to be encoded as UTF-8 without BOM.");
    }
}
