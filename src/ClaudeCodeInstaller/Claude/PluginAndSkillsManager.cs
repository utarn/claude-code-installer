using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Claude;

/// <summary>
/// Summary of marketplace registrations, refreshes, plugin installations/updates, disablings, and non-fatal warnings.
/// </summary>
public sealed record PluginSyncSummary(
    int MarketplacesAddedOrChecked,
    bool MarketplacesUpdated,
    List<string> InstalledPlugins,
    List<string> UpdatedPlugins,
    List<string> DisabledPlugins,
    List<string> Warnings);

/// <summary>
/// Represents an installed Claude Code plugin entry parsed from <c>claude plugin list --json</c>.
/// </summary>
public sealed record InstalledPluginInfo(string Id, string Scope, bool Enabled);

/// <summary>
/// Automates registration and updates of Claude Code plugin marketplaces (including <c>utarn/engineer-skills</c>),
/// installs/updates <c>utarn-skills@utarn</c> and enabled plugins in user scope, and disables unwanted plugins.
/// </summary>
public sealed partial class PluginAndSkillsManager
{
    public const string UtarnSkillsPluginId = "utarn-skills@utarn";

    private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromMinutes(5);

    private static readonly JsonDocumentOptions LenientJsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private static readonly char[] BulletTrimChars = [' ', '\t', '\r', '\n', '❯', '>', '*', '-', '•'];

    private readonly IProcessRunner _processRunner;

    /// <summary>
    /// Initializes a new <see cref="PluginAndSkillsManager"/> using the provided <see cref="IProcessRunner"/>
    /// and optional user profile path.
    /// </summary>
    public PluginAndSkillsManager(IProcessRunner processRunner, string? userProfilePath = null)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _processRunner = processRunner;
        UserProfilePath = !string.IsNullOrWhiteSpace(userProfilePath)
            ? Path.GetFullPath(userProfilePath.Trim())
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    /// <summary>
    /// Root user profile directory used to locate <c>.local\bin\claude.exe</c> when needed.
    /// </summary>
    public string UserProfilePath { get; }

    /// <summary>
    /// Synchronizes configured marketplaces, refreshes upstream commits, installs/updates <c>utarn-skills@utarn</c>
    /// and all enabled plugins in <c>user</c> scope, and disables configured disabled plugins.
    /// </summary>
    public async Task<PluginSyncSummary> SyncMarketplacesAndPluginsAsync(
        InstallerConfig config,
        string? claudeExePath = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ct.ThrowIfCancellationRequested();

        var installedPlugins = new List<string>();
        var updatedPlugins = new List<string>();
        var disabledPlugins = new List<string>();
        var warnings = new List<string>();

        if (!config.InstallAndUpdatePlugins)
        {
            ConsoleUi.WriteInfo("Skipping marketplace and plugin synchronization (InstallAndUpdatePlugins is false).");
            return new PluginSyncSummary(0, false, installedPlugins, updatedPlugins, disabledPlugins, warnings);
        }

        List<string> orderedEnabled = OrderEnabledPlugins(config.EnabledPlugins);
        List<string> distinctDisabled = GetEffectiveDisabledPlugins(config.DisabledPlugins, orderedEnabled);

        if (config.DryRun)
        {
            foreach (MarketplaceDefinition mp in config.Marketplaces)
            {
                if (!string.IsNullOrWhiteSpace(mp.Name) && !string.IsNullOrWhiteSpace(mp.Repo))
                {
                    ConsoleUi.WriteInfo($"[Dry-Run] Would ensure marketplace '{mp.Name}' ({mp.Repo}) is registered in user scope.");
                }
            }

            ConsoleUi.WriteInfo("[Dry-Run] Would run 'claude plugin marketplace update' to fetch latest upstream skills/plugins.");

            foreach (string pluginId in orderedEnabled)
            {
                ConsoleUi.WriteInfo($"[Dry-Run] Would install or update plugin '{pluginId}' in user scope.");
            }

            foreach (string pluginId in distinctDisabled)
            {
                ConsoleUi.WriteInfo($"[Dry-Run] Would install/update plugin '{pluginId}' in user scope, then ensure it is disabled.");
            }

            return new PluginSyncSummary(0, false, installedPlugins, updatedPlugins, disabledPlugins, warnings);
        }

        string? resolvedClaude = !string.IsNullOrWhiteSpace(claudeExePath)
            ? claudeExePath.Trim()
            : _processRunner.FindExecutable("claude", [Path.Combine(UserProfilePath, @".local\bin\claude.exe")]);

        if (string.IsNullOrWhiteSpace(resolvedClaude))
        {
            const string msg = "Could not locate 'claude' executable; skipping marketplace and plugin synchronization.";
            warnings.Add(msg);
            ConsoleUi.WriteWarning(msg);
            return new PluginSyncSummary(0, false, installedPlugins, updatedPlugins, disabledPlugins, warnings);
        }

        // Step 1 — Register Marketplaces
        int marketplacesAddedOrChecked = 0;
        string existingMarketplacesOutput = string.Empty;

        ProcessResult mpListResult = await _processRunner.RunAsync(
            resolvedClaude,
            ["plugin", "marketplace", "list"],
            timeout: DefaultCommandTimeout,
            cancellationToken: ct).ConfigureAwait(false);

        if (mpListResult.IsSuccess)
        {
            existingMarketplacesOutput = mpListResult.StdOut;
        }
        else
        {
            string warn = $"Failed to query configured marketplaces: {FormatFailureDetail(mpListResult)}";
            warnings.Add(warn);
            ConsoleUi.WriteWarning(warn);
        }

        foreach (MarketplaceDefinition marketplace in config.Marketplaces)
        {
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(marketplace.Name) || string.IsNullOrWhiteSpace(marketplace.Repo))
            {
                continue;
            }

            string mpName = marketplace.Name.Trim();
            string mpRepo = marketplace.Repo.Trim();

            if (IsMarketplaceConfigured(existingMarketplacesOutput, marketplace))
            {
                ConsoleUi.WriteInfo($"Marketplace '{mpName}' ({mpRepo}) is already registered.");
                marketplacesAddedOrChecked++;
                continue;
            }

            ConsoleUi.WriteInfo($"Adding marketplace '{mpName}' ({mpRepo})...");
            ProcessResult addResult = await _processRunner.RunAsync(
                resolvedClaude,
                ["plugin", "marketplace", "add", mpRepo, "--scope", "user"],
                timeout: DefaultCommandTimeout,
                cancellationToken: ct).ConfigureAwait(false);

            if (addResult.IsSuccess || OutputIndicatesAlreadyExists(addResult))
            {
                ConsoleUi.WriteSuccess($"Registered marketplace '{mpName}' ({mpRepo}).");
                marketplacesAddedOrChecked++;
            }
            else
            {
                string warn = $"Failed to add marketplace '{mpName}' ({mpRepo}): {FormatFailureDetail(addResult)}";
                warnings.Add(warn);
                ConsoleUi.WriteWarning(warn);
            }
        }

        // Step 2 — Refresh All Marketplaces
        ct.ThrowIfCancellationRequested();
        ConsoleUi.WriteInfo("Refreshing all plugin marketplaces to latest upstream commits...");
        ProcessResult mpUpdateResult = await _processRunner.RunAsync(
            resolvedClaude,
            ["plugin", "marketplace", "update"],
            timeout: DefaultCommandTimeout,
            cancellationToken: ct).ConfigureAwait(false);

        bool marketplacesUpdated = mpUpdateResult.IsSuccess;
        if (marketplacesUpdated)
        {
            ConsoleUi.WriteSuccess("Updated all plugin marketplaces.");
        }
        else
        {
            string warn = $"Failed to update plugin marketplaces: {FormatFailureDetail(mpUpdateResult)}";
            warnings.Add(warn);
            ConsoleUi.WriteWarning(warn);
        }

        // Step 3 — Install & Update all configured plugins (utarn skills first); enabled stay enabled, disabled stay disabled
        ct.ThrowIfCancellationRequested();
        ProcessResult pluginListResult = await _processRunner.RunAsync(
            resolvedClaude,
            ["plugin", "list", "--json"],
            timeout: DefaultCommandTimeout,
            cancellationToken: ct).ConfigureAwait(false);

        List<InstalledPluginInfo> currentPlugins;
        if (pluginListResult.IsSuccess)
        {
            currentPlugins = ParseInstalledPluginsJson(pluginListResult.StdOut, out string? parseWarning);
            if (parseWarning is not null)
            {
                warnings.Add(parseWarning);
                ConsoleUi.WriteWarning(parseWarning);
            }
        }
        else
        {
            string warn = $"Failed to list installed plugins: {FormatFailureDetail(pluginListResult)}";
            warnings.Add(warn);
            ConsoleUi.WriteWarning(warn);
            currentPlugins = ParseInstalledPluginsJson(pluginListResult.StdOut, out _);
        }

        var enabledSet = new HashSet<string>(orderedEnabled, StringComparer.OrdinalIgnoreCase);
        List<string> orderedAll = OrderEnabledPlugins(orderedEnabled.Concat(distinctDisabled));
        var userScopeState = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (InstalledPluginInfo plugin in currentPlugins)
        {
            if (plugin.Scope.Equals("user", StringComparison.OrdinalIgnoreCase))
            {
                userScopeState[plugin.Id] = plugin.Enabled;
            }
        }

        foreach (string pluginId in orderedAll)
        {
            ct.ThrowIfCancellationRequested();
            bool isEnabledTarget = enabledSet.Contains(pluginId);

            if (!userScopeState.ContainsKey(pluginId))
            {
                ConsoleUi.WriteInfo($"Installing plugin '{pluginId}' (user scope)...");
                ProcessResult installResult = await _processRunner.RunAsync(
                    resolvedClaude,
                    ["plugin", "install", pluginId, "--scope", "user", "-y"],
                    timeout: DefaultCommandTimeout,
                    cancellationToken: ct).ConfigureAwait(false);

                if (installResult.IsSuccess)
                {
                    installedPlugins.Add(pluginId);
                    userScopeState[pluginId] = true;
                    ConsoleUi.WriteSuccess($"Installed '{pluginId}'.");
                }
                else
                {
                    string warn = $"Failed to install plugin '{pluginId}': {FormatFailureDetail(installResult)}";
                    warnings.Add(warn);
                    ConsoleUi.WriteWarning(warn);
                    continue;
                }
            }
            else
            {
                ConsoleUi.WriteInfo($"Updating plugin '{pluginId}' (user scope)...");
                ProcessResult updateResult = await _processRunner.RunAsync(
                    resolvedClaude,
                    ["plugin", "update", pluginId, "--scope", "user", "-y"],
                    timeout: DefaultCommandTimeout,
                    cancellationToken: ct).ConfigureAwait(false);

                if (updateResult.IsSuccess)
                {
                    updatedPlugins.Add(pluginId);
                    ConsoleUi.WriteSuccess($"Updated '{pluginId}'.");
                }
                else
                {
                    string warn = $"Failed to update plugin '{pluginId}': {FormatFailureDetail(updateResult)}";
                    warnings.Add(warn);
                    ConsoleUi.WriteWarning(warn);
                }
            }

            bool currentlyEnabled = userScopeState.TryGetValue(pluginId, out bool enabledState) && enabledState;
            if (isEnabledTarget && !currentlyEnabled)
            {
                ConsoleUi.WriteInfo($"Enabling plugin '{pluginId}' (user scope)...");
                ProcessResult enableResult = await _processRunner.RunAsync(
                    resolvedClaude,
                    ["plugin", "enable", pluginId, "--scope", "user"],
                    timeout: DefaultCommandTimeout,
                    cancellationToken: ct).ConfigureAwait(false);

                if (enableResult.IsSuccess)
                {
                    userScopeState[pluginId] = true;
                    ConsoleUi.WriteSuccess($"Enabled '{pluginId}'.");
                }
                else
                {
                    string warn = $"Failed to enable plugin '{pluginId}': {FormatFailureDetail(enableResult)}";
                    warnings.Add(warn);
                    ConsoleUi.WriteWarning(warn);
                }
            }
            else if (!isEnabledTarget && currentlyEnabled)
            {
                ConsoleUi.WriteInfo($"Disabling plugin '{pluginId}' (user scope)...");
                ProcessResult disableResult = await _processRunner.RunAsync(
                    resolvedClaude,
                    ["plugin", "disable", pluginId, "--scope", "user"],
                    timeout: DefaultCommandTimeout,
                    cancellationToken: ct).ConfigureAwait(false);

                if (disableResult.IsSuccess)
                {
                    userScopeState[pluginId] = false;
                    disabledPlugins.Add(pluginId);
                    ConsoleUi.WriteSuccess($"Disabled '{pluginId}'.");
                }
                else
                {
                    string warn = $"Failed to disable plugin '{pluginId}': {FormatFailureDetail(disableResult)}";
                    warnings.Add(warn);
                    ConsoleUi.WriteWarning(warn);
                }
            }
        }

        return new PluginSyncSummary(
            MarketplacesAddedOrChecked: marketplacesAddedOrChecked,
            MarketplacesUpdated: marketplacesUpdated,
            InstalledPlugins: installedPlugins,
            UpdatedPlugins: updatedPlugins,
            DisabledPlugins: disabledPlugins,
            Warnings: warnings);
    }

    /// <summary>
    /// Orders enabled plugin IDs so <c>utarn-skills@utarn</c> runs first while preserving the relative order of all others.
    /// </summary>
    internal static List<string> OrderEnabledPlugins(IEnumerable<string> enabledPlugins)
    {
        return enabledPlugins
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Select(static id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static id => id.Equals(UtarnSkillsPluginId, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToList();
    }

    private static List<string> GetEffectiveDisabledPlugins(
        IEnumerable<string> disabledPlugins,
        IReadOnlyCollection<string> orderedEnabled)
    {
        var enabledSet = new HashSet<string>(orderedEnabled, StringComparer.OrdinalIgnoreCase);
        return disabledPlugins
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Select(static id => id.Trim())
            .Where(id => !enabledSet.Contains(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Determines whether a <see cref="MarketplaceDefinition"/> appears in the output of <c>claude plugin marketplace list</c>.
    /// Supports both human-readable CLI output and JSON shapes.
    /// </summary>
    internal static bool IsMarketplaceConfigured(string? marketplaceListOutput, MarketplaceDefinition marketplace)
    {
        if (string.IsNullOrWhiteSpace(marketplaceListOutput))
        {
            return false;
        }

        string name = marketplace.Name.Trim();
        string repo = marketplace.Repo.Trim();
        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(repo))
        {
            return false;
        }

        string cleanText = StripAnsi(marketplaceListOutput).Trim();

        // 1. Check JSON shapes if output starts with '[' or '{'
        if (cleanText.StartsWith('[') || cleanText.StartsWith('{'))
        {
            try
            {
                JsonNode? node = JsonNode.Parse(cleanText, documentOptions: LenientJsonOptions);
                if (MatchesMarketplaceJson(node, name, repo))
                {
                    return true;
                }
            }
            catch (JsonException)
            {
                // Fall back to plain-text inspection.
            }
        }

        // 2. Check repository slug (owner/repo) with token boundaries
        if (!string.IsNullOrEmpty(repo) && ContainsRepoToken(cleanText, repo))
        {
            return true;
        }

        // 3. Check human-readable list lines (e.g. "  ❯ utarn" or "utarn (utarn/engineer-skills)")
        if (!string.IsNullOrEmpty(name))
        {
            string[] lines = cleanText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim(BulletTrimChars);
                if (line.Length == 0 || line.StartsWith("Source:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (line.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith($"{name} ", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith($"{name}:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith($"{name}\t", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith($"{name}(", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MatchesMarketplaceJson(JsonNode? node, string name, string repo)
    {
        if (node is JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                if (MatchesMarketplaceJson(item, name, repo))
                {
                    return true;
                }
            }

            return false;
        }

        if (node is JsonObject obj)
        {
            foreach ((string key, JsonNode? val) in obj)
            {
                if (!string.IsNullOrEmpty(name) && key.Equals(name, StringComparison.OrdinalIgnoreCase) && val is JsonObject)
                {
                    return true;
                }

                if (val is JsonArray childArray && MatchesMarketplaceJson(childArray, name, repo))
                {
                    return true;
                }
            }

            string? entryName = ReadStringProperty(obj, "name") ?? ReadStringProperty(obj, "id");
            if (!string.IsNullOrEmpty(name) &&
                !string.IsNullOrEmpty(entryName) &&
                entryName.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string? repoProp = ReadStringProperty(obj, "repo") ?? ReadStringProperty(obj, "url");
            if (!string.IsNullOrEmpty(repo) &&
                !string.IsNullOrEmpty(repoProp) &&
                ContainsRepoToken(repoProp, repo))
            {
                return true;
            }

            if (obj["source"] is JsonValue srcVal && srcVal.TryGetValue<string>(out string? srcStr) &&
                !string.IsNullOrEmpty(repo) && ContainsRepoToken(srcStr, repo))
            {
                return true;
            }

            if (obj["source"] is JsonObject srcObj && MatchesMarketplaceJson(srcObj, name, repo))
            {
                return true;
            }
        }

        if (node is JsonValue scalar && scalar.TryGetValue<string>(out string? str))
        {
            if (!string.IsNullOrEmpty(name) && str.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(repo) && ContainsRepoToken(str, repo))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsRepoToken(string text, string repo)
    {
        int searchStart = 0;
        while (searchStart < text.Length)
        {
            int idx = text.IndexOf(repo, searchStart, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return false;
            }

            bool validBefore = idx == 0 || IsRepoBoundaryBefore(text[idx - 1]);
            int afterIdx = idx + repo.Length;
            bool validAfter = afterIdx >= text.Length ||
                              IsRepoBoundaryAfter(text[afterIdx]) ||
                              text.AsSpan(afterIdx).StartsWith(".git", StringComparison.OrdinalIgnoreCase);

            if (validBefore && validAfter)
            {
                return true;
            }

            searchStart = idx + 1;
        }

        return false;
    }

    private static bool IsRepoBoundaryBefore(char c) =>
        char.IsWhiteSpace(c) || c is '(' or '[' or '"' or '\'' or '/' or ':' or '=' or ',';

    private static bool IsRepoBoundaryAfter(char c) =>
        char.IsWhiteSpace(c) || c is ')' or ']' or '"' or '\'' or '/' or ',' or ';';

    /// <summary>
    /// Defensively parses <c>claude plugin list --json</c> output across array, wrapped-array, and map JSON shapes.
    /// </summary>
    internal static List<InstalledPluginInfo> ParseInstalledPluginsJson(string? jsonOutput, out string? warning)
    {
        warning = null;
        var results = new List<InstalledPluginInfo>();

        if (string.IsNullOrWhiteSpace(jsonOutput))
        {
            return results;
        }

        string cleaned = StripAnsi(jsonOutput).Trim();
        if (cleaned.Length == 0)
        {
            return results;
        }

        JsonNode? root = TryParseJsonLenientOrSlice(cleaned);
        if (root is null)
        {
            warning = "Unable to parse JSON output from 'claude plugin list --json'; assuming no plugins are pre-installed.";
            return results;
        }

        if (root is JsonArray array)
        {
            ExtractPluginsFromArray(array, results);
            return results;
        }

        if (root is JsonObject obj)
        {
            // Check well-known wrapper array properties first
            string[] wrapperKeys = ["plugins", "installed", "installedPlugins", "items", "data", "results"];
            foreach (string key in wrapperKeys)
            {
                if (obj[key] is JsonArray wrappedArray)
                {
                    ExtractPluginsFromArray(wrappedArray, results);
                    return results;
                }
            }

            // Check any first JsonArray property
            foreach ((_, JsonNode? propVal) in obj)
            {
                if (propVal is JsonArray anyArray)
                {
                    ExtractPluginsFromArray(anyArray, results);
                    return results;
                }
            }

            // Or map shape: { "plugin@marketplace": { "scope": "user", "enabled": true } | true }
            foreach ((string key, JsonNode? propVal) in obj)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                if (propVal is JsonValue boolVal && boolVal.TryGetValue<bool>(out bool mapEnabled))
                {
                    results.Add(new InstalledPluginInfo(key.Trim(), "user", mapEnabled));
                }
                else if (propVal is JsonObject entryObj)
                {
                    InstalledPluginInfo? parsed = ParseSinglePluginObject(entryObj, fallbackId: key.Trim());
                    if (parsed is not null)
                    {
                        results.Add(parsed);
                    }
                }
            }
        }

        return results;
    }

    private static JsonNode? TryParseJsonLenientOrSlice(string text)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: LenientJsonOptions);
        }
        catch (JsonException)
        {
            // If CLI emitted non-JSON diagnostic lines before JSON payload, locate outermost '['..']' or '{'..'}'
            int firstBracket = text.IndexOf('[');
            int lastBracket = text.LastIndexOf(']');
            if (firstBracket >= 0 && lastBracket > firstBracket)
            {
                try
                {
                    return JsonNode.Parse(text[firstBracket..(lastBracket + 1)], documentOptions: LenientJsonOptions);
                }
                catch (JsonException)
                {
                    // Continue to brace fallback.
                }
            }

            int firstBrace = text.IndexOf('{');
            int lastBrace = text.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                try
                {
                    return JsonNode.Parse(text[firstBrace..(lastBrace + 1)], documentOptions: LenientJsonOptions);
                }
                catch (JsonException)
                {
                    return null;
                }
            }

            return null;
        }
    }

    private static void ExtractPluginsFromArray(JsonArray array, List<InstalledPluginInfo> destination)
    {
        foreach (JsonNode? item in array)
        {
            if (item is JsonObject obj)
            {
                InstalledPluginInfo? info = ParseSinglePluginObject(obj, fallbackId: null);
                if (info is not null)
                {
                    destination.Add(info);
                }
            }
            else if (item is JsonValue strVal && strVal.TryGetValue<string>(out string? idStr) && !string.IsNullOrWhiteSpace(idStr))
            {
                destination.Add(new InstalledPluginInfo(idStr.Trim(), "user", Enabled: true));
            }
        }
    }

    private static InstalledPluginInfo? ParseSinglePluginObject(JsonObject obj, string? fallbackId)
    {
        string? id = ReadStringProperty(obj, "id")
            ?? ReadStringProperty(obj, "pluginId")
            ?? ReadStringProperty(obj, "name")
            ?? fallbackId;

        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        id = id.Trim();
        if (!id.Contains('@'))
        {
            string? marketplace = ReadStringProperty(obj, "marketplace");
            if (!string.IsNullOrWhiteSpace(marketplace))
            {
                id = $"{id}@{marketplace.Trim()}";
            }
        }

        string scope = ReadStringProperty(obj, "scope")?.Trim() ?? "user";
        if (string.IsNullOrEmpty(scope))
        {
            scope = "user";
        }

        bool enabled = ReadBoolProperty(obj, "enabled")
            ?? ReadBoolProperty(obj, "isEnabled")
            ?? true;

        return new InstalledPluginInfo(id, scope, enabled);
    }

    private static string? ReadStringProperty(JsonObject obj, string propertyName)
    {
        if (TryGetPropertyCaseInsensitive(obj, propertyName, out JsonNode? node) &&
            node is JsonValue val &&
            val.TryGetValue<string>(out string? str) &&
            !string.IsNullOrWhiteSpace(str))
        {
            return str;
        }

        return null;
    }

    private static bool? ReadBoolProperty(JsonObject obj, string propertyName)
    {
        if (!TryGetPropertyCaseInsensitive(obj, propertyName, out JsonNode? node) || node is not JsonValue val)
        {
            return null;
        }

        if (val.TryGetValue<bool>(out bool boolVal))
        {
            return boolVal;
        }

        if (val.TryGetValue<string>(out string? strVal) && bool.TryParse(strVal.Trim(), out bool parsed))
        {
            return parsed;
        }

        return null;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonObject obj, string propertyName, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(propertyName, out value))
        {
            return true;
        }

        foreach ((string key, JsonNode? candidate) in obj)
        {
            if (key.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = candidate;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool OutputIndicatesAlreadyExists(ProcessResult result)
    {
        string combined = $"{result.StdOut}\n{result.StdErr}";
        return combined.Contains("already exists", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("already configured", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("already added", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatFailureDetail(ProcessResult result)
    {
        string raw = !string.IsNullOrWhiteSpace(result.StdErr) ? result.StdErr : result.StdOut;
        string cleaned = StripAnsi(raw).Trim();

        if (string.IsNullOrEmpty(cleaned))
        {
            return $"exit code {result.ExitCode}";
        }

        string singleLine = string.Join(
            " | ",
            cleaned.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        if (singleLine.Length > 240)
        {
            singleLine = $"{singleLine[..240]}...";
        }

        return $"{singleLine} (exit code {result.ExitCode})";
    }

    private static string StripAnsi(string? input) =>
        string.IsNullOrEmpty(input) ? string.Empty : AnsiEscapeRegex().Replace(input, string.Empty);

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex AnsiEscapeRegex();
}
