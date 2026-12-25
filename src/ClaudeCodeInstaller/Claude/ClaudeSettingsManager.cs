using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Claude;

/// <summary>
/// Summary of file paths and actions produced when applying Claude Code settings, onboarding state, and user rules.
/// </summary>
public sealed record ClaudeSettingsApplyResult(
    string SettingsPath,
    string ClaudeJsonPath,
    string? BackupPath,
    List<string> SeededRuleAndSkillPaths,
    bool DryRun,
    List<string> Warnings);

/// <summary>
/// Resolves authentication tokens and non-destructively merges <c>~/.claude/settings.json</c>,
/// <c>~/.claude.json</c>, and user-level rules/skills templates.
/// </summary>
public sealed class ClaudeSettingsManager
{
    public const string DryRunPlaceholderToken = "<DRY_RUN_PLACEHOLDER>";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonDocumentOptions LenientJsonDocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private static readonly JsonSerializerOptions IndentedJsonSerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Initializes a new <see cref="ClaudeSettingsManager"/> rooted at <paramref name="userProfilePath"/>
    /// (defaults to <see cref="Environment.SpecialFolder.UserProfile"/>).
    /// </summary>
    public ClaudeSettingsManager(string? userProfilePath = null)
    {
        UserProfilePath = !string.IsNullOrWhiteSpace(userProfilePath)
            ? Path.GetFullPath(userProfilePath.Trim())
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    /// <summary>
    /// Root user profile directory (e.g. <c>C:\Users\&lt;Name&gt;</c>).
    /// </summary>
    public string UserProfilePath { get; }

    /// <summary>
    /// Path to <c>&lt;userProfile&gt;\.claude</c>.
    /// </summary>
    public string ClaudeDirectoryPath => Path.Combine(UserProfilePath, ".claude");

    /// <summary>
    /// Path to <c>&lt;userProfile&gt;\.claude\settings.json</c>.
    /// </summary>
    public string SettingsFilePath => Path.Combine(ClaudeDirectoryPath, "settings.json");

    /// <summary>
    /// Path to <c>&lt;userProfile&gt;\.claude\backups</c>.
    /// </summary>
    public string BackupsDirectoryPath => Path.Combine(ClaudeDirectoryPath, "backups");

    /// <summary>
    /// Path to <c>&lt;userProfile&gt;\.claude.json</c>.
    /// </summary>
    public string ClaudeJsonFilePath => Path.Combine(UserProfilePath, ".claude.json");

    /// <summary>
    /// Reads <c>&lt;userProfile&gt;\.claude\settings.json</c> if present and returns
    /// <c>env.ANTHROPIC_AUTH_TOKEN</c> (or <see langword="null"/> if missing, empty, or malformed).
    /// </summary>
    public string? ReadExistingAuthToken()
    {
        string settingsPath = SettingsFilePath;
        if (!File.Exists(settingsPath))
        {
            return null;
        }

        try
        {
            string raw = File.ReadAllText(settingsPath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            if (JsonNode.Parse(raw, documentOptions: LenientJsonDocumentOptions) is not JsonObject root)
            {
                return null;
            }

            if (root["env"] is not JsonObject envObj)
            {
                return null;
            }

            if (envObj["ANTHROPIC_AUTH_TOKEN"] is JsonValue tokenNode &&
                tokenNode.TryGetValue<string>(out string? token) &&
                !string.IsNullOrWhiteSpace(token))
            {
                return token.Trim();
            }
        }
        catch
        {
            // Return null on malformed JSON or I/O read failures.
        }

        return null;
    }

    /// <summary>
    /// Resolves the API authentication token from <paramref name="config"/>, existing <c>settings.json</c>,
    /// dry-run unattended placeholder, or interactive masked prompt.
    /// </summary>
    public string ResolveApiKey(InstallerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!string.IsNullOrWhiteSpace(config.AnthropicAuthToken))
        {
            string configuredToken = config.AnthropicAuthToken.Trim();
            ConsoleUi.WriteInfo($"Using configured Anthropic Auth Token ({ConsoleUi.MaskSecret(configuredToken)}).");
            return configuredToken;
        }

        string? existing = ReadExistingAuthToken();

        if (config.DryRun && config.Unattended && string.IsNullOrWhiteSpace(existing))
        {
            ConsoleUi.WriteInfo("Dry-run unattended mode with no existing token; using placeholder.");
            return DryRunPlaceholderToken;
        }

        string resolved = ConsoleUi.PromptApiKey(existing, config.Unattended);
        if (!string.IsNullOrWhiteSpace(resolved))
        {
            ConsoleUi.WriteInfo($"Resolved Anthropic Auth Token ({ConsoleUi.MaskSecret(resolved)}).");
        }

        return resolved;
    }

    /// <summary>
    /// Non-destructively merges <c>settings.json</c> and <c>.claude.json</c>, creates a timestamped backup
    /// when <c>settings.json</c> already exists, and seeds user rules and skill templates when enabled.
    /// </summary>
    public ClaudeSettingsApplyResult ApplySettingsAndRules(InstallerConfig config, string apiKey)
    {
        ArgumentNullException.ThrowIfNull(config);
        apiKey ??= string.Empty;

        var warnings = new List<string>();
        string settingsPath = SettingsFilePath;
        string claudeJsonPath = ClaudeJsonFilePath;
        bool settingsExists = File.Exists(settingsPath);
        string? backupPath = settingsExists ? BuildBackupFilePath("settings.json") : null;

        IReadOnlyList<(string FullPath, string Content)> ruleTargets = GetRuleAndSkillTargets();
        List<string> plannedRulePaths = config.InstallUserRules
            ? ruleTargets.Select(static t => t.FullPath).ToList()
            : [];

        if (config.DryRun)
        {
            if (backupPath is not null)
            {
                ConsoleUi.WriteInfo($"[Dry-Run] Would back up existing settings.json to '{backupPath}'.");
            }

            ConsoleUi.WriteInfo($"[Dry-Run] Would merge Claude settings into '{settingsPath}'.");
            ConsoleUi.WriteInfo($"[Dry-Run] Would merge onboarding state into '{claudeJsonPath}'.");

            if (config.InstallUserRules)
            {
                foreach (string targetPath in plannedRulePaths)
                {
                    ConsoleUi.WriteInfo($"[Dry-Run] Would seed rule/skill template '{targetPath}'.");
                }
            }

            return new ClaudeSettingsApplyResult(
                SettingsPath: settingsPath,
                ClaudeJsonPath: claudeJsonPath,
                BackupPath: backupPath,
                SeededRuleAndSkillPaths: plannedRulePaths,
                DryRun: true,
                Warnings: warnings);
        }

        // 1. Backup existing settings.json before modifying
        if (settingsExists && backupPath is not null)
        {
            Directory.CreateDirectory(BackupsDirectoryPath);
            File.Copy(settingsPath, backupPath, overwrite: true);
            ConsoleUi.WriteInfo($"Backed up existing settings.json to '{backupPath}'.");
        }

        // 2. Load & non-destructively merge ~/.claude/settings.json
        JsonObject settingsRoot = LoadExistingJsonObject(
            settingsPath,
            backupOnCorrupt: false, // Already backed up above if settingsExists was true
            warnings: warnings);

        MergeSettingsObject(settingsRoot, config, apiKey, warnings);

        Directory.CreateDirectory(ClaudeDirectoryPath);
        WriteJsonAtomic(settingsPath, settingsRoot);
        ConsoleUi.WriteSuccess($"Updated Claude settings at '{settingsPath}'.");

        // 3. Load & non-destructively merge ~/.claude.json
        JsonObject claudeJsonRoot = LoadExistingJsonObject(
            claudeJsonPath,
            backupOnCorrupt: true,
            warnings: warnings);

        MergeClaudeJsonObject(claudeJsonRoot);
        WriteJsonAtomic(claudeJsonPath, claudeJsonRoot);
        ConsoleUi.WriteSuccess($"Updated Claude onboarding configuration at '{claudeJsonPath}'.");

        // 4. Seed user rules & find-docs skill when enabled
        var seededPaths = new List<string>();
        if (config.InstallUserRules)
        {
            foreach ((string fullPath, string content) in ruleTargets)
            {
                SeedMarkdownFile(fullPath, content);
                seededPaths.Add(fullPath);
            }

            ConsoleUi.WriteSuccess($"Seeded {seededPaths.Count} user rule/skill markdown templates.");
        }

        return new ClaudeSettingsApplyResult(
            SettingsPath: settingsPath,
            ClaudeJsonPath: claudeJsonPath,
            BackupPath: backupPath,
            SeededRuleAndSkillPaths: seededPaths,
            DryRun: false,
            Warnings: warnings);
    }

    private IReadOnlyList<(string FullPath, string Content)> GetRuleAndSkillTargets() =>
    [
        (Path.Combine(ClaudeDirectoryPath, "rules", "context7.md"), RuleTemplates.Context7RuleMarkdown),
        (Path.Combine(ClaudeDirectoryPath, "rules", "gitlab-mr-waiting.md"), RuleTemplates.GitLabMrWaitingRuleMarkdown),
        (Path.Combine(ClaudeDirectoryPath, "rules", "web-search.md"), RuleTemplates.WebSearchRuleMarkdown),
        (Path.Combine(ClaudeDirectoryPath, "rules", "model-routing.md"), RuleTemplates.ModelRoutingRuleMarkdown),
        (Path.Combine(ClaudeDirectoryPath, "skills", "find-docs", "SKILL.md"), RuleTemplates.FindDocsSkillMarkdown)
    ];

    private string BuildBackupFilePath(string baseFileName)
    {
        string timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string candidate = Path.Combine(BackupsDirectoryPath, $"{baseFileName}.{timestamp}.bak");
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        int suffix = 1;
        while (true)
        {
            string numbered = Path.Combine(BackupsDirectoryPath, $"{baseFileName}.{timestamp}-{suffix}.bak");
            if (!File.Exists(numbered))
            {
                return numbered;
            }

            suffix++;
        }
    }

    private JsonObject LoadExistingJsonObject(string path, bool backupOnCorrupt, List<string> warnings)
    {
        if (!File.Exists(path))
        {
            return new JsonObject();
        }

        string raw;
        try
        {
            raw = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            warnings.Add($"Unable to read existing '{path}' ({ex.Message}); initializing fresh JSON object.");
            return new JsonObject();
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return new JsonObject();
        }

        try
        {
            if (JsonNode.Parse(raw, documentOptions: LenientJsonDocumentOptions) is JsonObject obj)
            {
                return obj;
            }

            warnings.Add($"Existing '{path}' did not contain a root JSON object; replacing root with a new JSON object.");
        }
        catch (JsonException ex)
        {
            warnings.Add($"Existing '{path}' contained malformed JSON ({ex.Message}); starting from a clean JSON object.");
        }

        if (backupOnCorrupt)
        {
            try
            {
                Directory.CreateDirectory(BackupsDirectoryPath);
                string corruptBackup = BuildBackupFilePath(Path.GetFileName(path));
                File.Copy(path, corruptBackup, overwrite: true);
            }
            catch
            {
                // Best-effort backup of malformed file.
            }
        }

        return new JsonObject();
    }

    private static void MergeSettingsObject(
        JsonObject root,
        InstallerConfig config,
        string apiKey,
        List<string> warnings)
    {
        // env
        JsonObject envObj = GetOrCreateObject(root, "env");
        string trimmedKey = apiKey.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedKey))
        {
            envObj["ANTHROPIC_AUTH_TOKEN"] = trimmedKey;
        }
        else if (envObj["ANTHROPIC_AUTH_TOKEN"] is null)
        {
            envObj["ANTHROPIC_AUTH_TOKEN"] = string.Empty;
        }

        envObj["ANTHROPIC_BASE_URL"] = config.AnthropicBaseUrl;
        envObj["API_TIMEOUT_MS"] = config.ApiTimeoutMs.ToString(CultureInfo.InvariantCulture);
        envObj["ANTHROPIC_DEFAULT_OPUS_MODEL"] = config.DefaultOpusModel;
        envObj["ANTHROPIC_DEFAULT_SONNET_MODEL"] = config.DefaultSonnetModel;
        envObj["ANTHROPIC_DEFAULT_HAIKU_MODEL"] = config.DefaultHaikuModel;
        envObj["CLAUDE_CODE_SUBAGENT_MODEL"] = config.SubagentModel;
        envObj["CLAUDE_CODE_DISABLE_UNKNOWN_MODEL_WINDOW_ENFORCEMENT"] =
            config.DisableUnknownModelWindowEnforcement ? "true" : "false";

        // permissions (preserve allow and any other custom keys, set deny)
        JsonObject permissionsObj = GetOrCreateObject(root, "permissions");
        var denyArray = new JsonArray();
        foreach (string permission in config.DeniedPermissions)
        {
            if (!string.IsNullOrWhiteSpace(permission))
            {
                denyArray.Add(permission.Trim());
            }
        }
        permissionsObj["deny"] = denyArray;

        // Primary model & feature toggles
        root["model"] = config.PrimaryModel;
        root["disableClaudeAiConnectors"] = config.DisableClaudeAiConnectors;
        root["disableBundledSkills"] = config.DisableBundledSkills;
        root["disableRemoteControl"] = config.DisableRemoteControl;
        root["disableWorkflows"] = config.DisableWorkflows;
        root["disableArtifact"] = config.DisableArtifact;

        // Reasoning, updates, TUI, permissions, theme & compaction
        root["alwaysThinkingEnabled"] = config.AlwaysThinkingEnabled;
        root["effortLevel"] = config.EffortLevel;
        root["autoUpdatesChannel"] = config.AutoUpdatesChannel;
        root["tui"] = config.TuiMode;
        root["skipDangerousModePermissionPrompt"] = config.SkipDangerousModePermissionPrompt;
        root["theme"] = config.Theme;
        root["autoCompactEnabled"] = config.AutoCompactEnabled;

        // modelSettings (non-destructive deep merge per model entry)
        if (!string.IsNullOrWhiteSpace(config.ModelSettingsJson))
        {
            try
            {
                if (JsonNode.Parse(config.ModelSettingsJson, documentOptions: LenientJsonDocumentOptions) is JsonObject parsedModelSettings)
                {
                    JsonObject modelSettingsObj = GetOrCreateObject(root, "modelSettings");
                    foreach ((string modelKey, JsonNode? modelValue) in parsedModelSettings)
                    {
                        if (modelValue is JsonObject incomingModelProps &&
                            modelSettingsObj[modelKey] is JsonObject existingModelProps)
                        {
                            foreach ((string propKey, JsonNode? propVal) in incomingModelProps)
                            {
                                existingModelProps[propKey] = propVal?.DeepClone();
                            }
                        }
                        else
                        {
                            modelSettingsObj[modelKey] = modelValue?.DeepClone();
                        }
                    }
                }
                else
                {
                    warnings.Add("ModelSettingsJson did not evaluate to a JSON object; skipping modelSettings merge.");
                }
            }
            catch (JsonException ex)
            {
                warnings.Add($"Failed to parse ModelSettingsJson ({ex.Message}); skipping modelSettings merge.");
            }
        }

        // extraKnownMarketplaces
        JsonObject marketplacesObj = GetOrCreateObject(root, "extraKnownMarketplaces");
        foreach (MarketplaceDefinition marketplace in config.Marketplaces)
        {
            if (string.IsNullOrWhiteSpace(marketplace.Name) || string.IsNullOrWhiteSpace(marketplace.Repo))
            {
                continue;
            }

            marketplacesObj[marketplace.Name.Trim()] = new JsonObject
            {
                ["source"] = new JsonObject
                {
                    ["source"] = "github",
                    ["repo"] = marketplace.Repo.Trim()
                }
            };
        }

        // enabledPlugins (preserve extra custom plugin keys, set false for DisabledPlugins and true for EnabledPlugins)
        JsonObject enabledPluginsObj = GetOrCreateObject(root, "enabledPlugins");
        foreach (string disabledPlugin in config.DisabledPlugins)
        {
            if (!string.IsNullOrWhiteSpace(disabledPlugin))
            {
                enabledPluginsObj[disabledPlugin.Trim()] = false;
            }
        }

        foreach (string enabledPlugin in config.EnabledPlugins)
        {
            if (!string.IsNullOrWhiteSpace(enabledPlugin))
            {
                enabledPluginsObj[enabledPlugin.Trim()] = true;
            }
        }
    }

    private static void MergeClaudeJsonObject(JsonObject root)
    {
        root["hasCompletedOnboarding"] = true;

        bool hasInstallMethod =
            root["installMethod"] is JsonValue existingInstallMethod &&
            existingInstallMethod.TryGetValue<string>(out string? methodStr) &&
            !string.IsNullOrWhiteSpace(methodStr);

        if (!hasInstallMethod && root["installMethod"] is null)
        {
            root["installMethod"] = "native";
        }
        else if (!hasInstallMethod && root["installMethod"] is JsonValue)
        {
            root["installMethod"] = "native";
        }
    }

    private static JsonObject GetOrCreateObject(JsonObject parent, string propertyName)
    {
        if (parent[propertyName] is JsonObject existing)
        {
            return existing;
        }

        var created = new JsonObject();
        parent[propertyName] = created;
        return created;
    }

    private static void WriteJsonAtomic(string targetPath, JsonObject jsonObject)
    {
        string? parentDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        string serialized = jsonObject.ToJsonString(IndentedJsonSerializerOptions) + Environment.NewLine;
        string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            File.WriteAllText(tempPath, serialized, Utf8NoBom);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            File.WriteAllText(targetPath, serialized, Utf8NoBom);
        }
    }

    private void SeedMarkdownFile(string targetPath, string content)
    {
        string? parentDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        if (File.Exists(targetPath))
        {
            try
            {
                string existing = File.ReadAllText(targetPath, Encoding.UTF8);
                if (string.Equals(NormalizeLineEndings(existing), NormalizeLineEndings(content), StringComparison.Ordinal))
                {
                    return;
                }
            }
            catch
            {
                // Proceed to backup and rewrite if reading failed.
            }

            try
            {
                Directory.CreateDirectory(BackupsDirectoryPath);
                string relativeName = Path.GetRelativePath(ClaudeDirectoryPath, targetPath)
                    .Replace(Path.DirectorySeparatorChar, '-')
                    .Replace(Path.AltDirectorySeparatorChar, '-');
                string ruleBackupPath = BuildBackupFilePath(relativeName);
                File.Copy(targetPath, ruleBackupPath, overwrite: true);
                ConsoleUi.WriteInfo($"Backed up existing '{targetPath}' to '{ruleBackupPath}'.");
            }
            catch
            {
                // Best-effort backup before overwriting existing rule/skill file.
            }
        }

        File.WriteAllText(targetPath, content, Utf8NoBom);
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore temp cleanup failure.
        }
    }
}
