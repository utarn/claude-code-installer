using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeCodeInstaller.DeepSeek;

/// <summary>
/// One language server entry to write into DeepSeek Harness <c>lsp-stdio</c> configuration.
/// </summary>
internal sealed record DeepSeekLspServerConfig(
    string Id,
    string Command,
    IReadOnlyList<string> Args,
    IReadOnlyList<KeyValuePair<string, string>> ExtensionToLanguage);

/// <summary>
/// Result of non-destructively merging installer-managed settings into a profile <c>cordis.patch.yml</c>.
/// </summary>
internal sealed record DeepSeekPatchMergeResult(
    string Text,
    bool ProviderAdded,
    bool DefaultModelAdded,
    bool LspConfigured,
    bool ExistingProviderPreserved,
    bool ExistingLspPreserved);

/// <summary>
/// Line-oriented YAML helpers for DeepSeek Harness configuration files. Only the small subset of YAML
/// that dsh writes for <c>.credentials.yaml</c> and <c>cordis.patch.yml</c> is needed; unrelated user
/// content and comments are preserved verbatim.
/// </summary>
internal static class DeepSeekConfigFiles
{
    internal const string ManagedLspStart = "# >>> deepseek-harness lsp (managed by ClaudeCodeInstaller) >>>";
    internal const string ManagedLspEnd = "# <<< deepseek-harness lsp (managed by ClaudeCodeInstaller) <<<";

    private static readonly Regex PlainSafeScalarRegex = new(
        "^[A-Za-z0-9_][A-Za-z0-9._/@+:-]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex OpenRouterProviderIdRegex = new(
        @"^\s*(?:-\s*)?id:\s*['""]?openrouter-provider['""]?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    private static readonly Regex OpenRouterProviderKeyRegex = new(
        @"^\s+openrouter:\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    private static readonly Regex OpenRouterProviderFieldRegex = new(
        @"^\s+provider:\s*['""]?openrouter['""]?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    private static readonly HashSet<string> YamlReservedScalars = new(StringComparer.OrdinalIgnoreCase)
    {
        "true", "false", "null", "~", "yes", "no", "on", "off"
    };

    internal static string YamlScalar(string? value)
    {
        string text = value ?? string.Empty;
        if (text.Length > 0 &&
            PlainSafeScalarRegex.IsMatch(text) &&
            !YamlReservedScalars.Contains(text) &&
            !text.EndsWith(':') &&
            !text.StartsWith('-'))
        {
            return text;
        }

        return "'" + text.Replace("'", "''") + "'";
    }

    internal static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    internal static string BuildOpenRouterProviderBlock(string baseUrl, IReadOnlyList<string> models)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# DeepSeek Harness OpenRouter provider (added by ClaudeCodeInstaller; edit freely).");
        sb.AppendLine("# API key: .dsh/.credentials.yaml -> refs.OPENROUTER_API_KEY");
        sb.AppendLine("- insert:");
        sb.AppendLine("    - id: openrouter-provider");
        sb.AppendLine($"      name: {YamlScalar("@deepseek-ai/dsh-llm-pi-ai/provider")}");
        sb.AppendLine("      config:");
        sb.AppendLine("        provider: openrouter");
        sb.AppendLine("        displayName: OpenRouter");
        sb.AppendLine("        apiKeyEnv: OPENROUTER_API_KEY");
        sb.AppendLine("        api: openai-completions");
        sb.AppendLine($"        baseURL: {YamlScalar(baseUrl)}");
        sb.AppendLine("        models:");
        foreach (string model in models)
        {
            sb.AppendLine($"          - id: {YamlScalar(model)}");
        }

        return sb.ToString().TrimEnd('\n');
    }

    internal static string BuildDefaultModelBlock(string model)
    {
        var sb = new StringBuilder();
        sb.AppendLine("- id: agent-default-model");
        sb.AppendLine("  config:");
        sb.AppendLine("    provider: openrouter");
        sb.AppendLine($"    model: {YamlScalar(model)}");
        return sb.ToString().TrimEnd('\n');
    }

    internal static string BuildLspManagedBlock(IReadOnlyList<DeepSeekLspServerConfig> lspServers)
    {
        var sb = new StringBuilder();
        sb.AppendLine(ManagedLspStart);
        sb.AppendLine("- insert:");
        sb.AppendLine("    - id: lsp");
        sb.AppendLine($"      name: {YamlScalar("@deepseek-ai/dsh-lsp")}");
        sb.AppendLine("    - id: lsp-stdio");
        sb.AppendLine($"      name: {YamlScalar("@deepseek-ai/dsh-lsp-stdio")}");
        sb.AppendLine("      config:");
        sb.AppendLine("        servers:");

        foreach (DeepSeekLspServerConfig server in lspServers)
        {
            sb.AppendLine($"          {YamlScalar(server.Id)}:");
            sb.AppendLine($"            command: {YamlScalar(server.Command)}");
            if (server.Args.Count > 0)
            {
                sb.AppendLine("            args:");
                foreach (string arg in server.Args)
                {
                    sb.AppendLine($"              - {YamlScalar(arg)}");
                }
            }

            sb.AppendLine("            extensionToLanguage:");
            foreach ((string extension, string languageId) in server.ExtensionToLanguage)
            {
                sb.AppendLine($"              {YamlScalar(extension)}: {YamlScalar(languageId)}");
            }
        }

        sb.AppendLine("    - id: tool-lsp");
        sb.AppendLine($"      name: {YamlScalar("@deepseek-ai/dsh-tool-lsp")}");
        sb.AppendLine(ManagedLspEnd);
        return sb.ToString().TrimEnd('\n');
    }

    internal static DeepSeekPatchMergeResult MergeProfilePatch(
        string? existingText,
        string openRouterBaseUrl,
        IReadOnlyList<string> models,
        string defaultModel,
        IReadOnlyList<DeepSeekLspServerConfig> lspServers)
    {
        string text = NormalizeLineEndings(existingText ?? string.Empty);
        bool providerAdded = false;
        bool defaultModelAdded = false;
        bool lspConfigured = false;
        bool existingProviderPreserved = false;
        bool existingLspPreserved = false;

        if (models.Count > 0)
        {
            if (ContainsOpenRouterProvider(text))
            {
                existingProviderPreserved = true;
            }
            else
            {
                text = AppendBlock(text, BuildOpenRouterProviderBlock(openRouterBaseUrl, models));
                providerAdded = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(defaultModel) && !ContainsRowId(text, "agent-default-model"))
        {
            text = AppendBlock(text, BuildDefaultModelBlock(defaultModel));
            defaultModelAdded = true;
        }

        if (lspServers.Count > 0)
        {
            if (ContainsAnyLspRowOutsideManagedBlock(text))
            {
                existingLspPreserved = true;
            }
            else
            {
                text = ReplaceOrAppendManagedLspBlock(text, BuildLspManagedBlock(lspServers));
                lspConfigured = true;
            }
        }

        return new DeepSeekPatchMergeResult(
            Text: text,
            ProviderAdded: providerAdded,
            DefaultModelAdded: defaultModelAdded,
            LspConfigured: lspConfigured,
            ExistingProviderPreserved: existingProviderPreserved,
            ExistingLspPreserved: existingLspPreserved);
    }

    internal static bool ContainsOpenRouterProvider(string text) =>
        OpenRouterProviderIdRegex.IsMatch(text) ||
        OpenRouterProviderKeyRegex.IsMatch(text) ||
        OpenRouterProviderFieldRegex.IsMatch(text);

    internal static bool ContainsRowId(string text, string id)
    {
        string pattern = $@"^\s*(?:-\s*)?id:\s*['""]?{Regex.Escape(id)}['""]?\s*$";
        return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline);
    }

    internal static bool ContainsAnyLspRowOutsideManagedBlock(string text)
    {
        string withoutManaged = RemoveManagedLspBlock(text);
        return ContainsRowId(withoutManaged, "lsp") ||
               ContainsRowId(withoutManaged, "lsp-stdio") ||
               ContainsRowId(withoutManaged, "tool-lsp");
    }

    internal static bool HasManagedLspBlock(string text)
    {
        string[] lines = NormalizeLineEndings(text).Split('\n');
        return Array.Exists(lines, line => line.Trim() == ManagedLspStart);
    }

    internal static string RemoveManagedLspBlock(string text)
    {
        List<string> lines = NormalizeLineEndings(text).Split('\n').ToList();
        int start = lines.FindIndex(line => line.Trim() == ManagedLspStart);
        if (start < 0)
        {
            return NormalizeLineEndings(text);
        }

        int end = lines.FindIndex(start, line => line.Trim() == ManagedLspEnd);
        if (end < 0)
        {
            end = lines.Count - 1;
        }

        lines.RemoveRange(start, end - start + 1);

        var sb = new StringBuilder();
        sb.Append(string.Join("\n", lines));
        string joined = sb.ToString();
        while (joined.Contains("\n\n\n", StringComparison.Ordinal))
        {
            joined = joined.Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
        }

        joined = joined.TrimEnd('\n');
        return joined.Length == 0 ? string.Empty : joined + "\n";
    }

    internal static string? ReadCredentialRef(string? yaml, string key)
    {
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return null;
        }

        string[] lines = NormalizeLineEndings(yaml).Split('\n');
        int refsIndex = Array.FindIndex(lines, line => Regex.IsMatch(line, @"^refs:\s*(?:#.*)?$"));

        if (refsIndex < 0)
        {
            // Tolerate a pre-release flat mapping of key: value pairs.
            foreach (string line in lines)
            {
                if (TryParseCredentialEntry(line, out string entryKey, out string entryValue, out _) &&
                    entryKey.Equals(key, StringComparison.Ordinal))
                {
                    return entryValue;
                }
            }

            return null;
        }

        int blockEnd = FindTopLevelBlockEnd(lines, refsIndex);
        for (int i = refsIndex + 1; i < blockEnd; i++)
        {
            if (TryParseCredentialEntry(lines[i], out string entryKey, out string entryValue, out _) &&
                entryKey.Equals(key, StringComparison.Ordinal))
            {
                return entryValue;
            }
        }

        return null;
    }

    internal static string UpsertCredentialRef(string? existingYaml, string key, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Credential value cannot be empty.", nameof(value));
        }

        string normalized = NormalizeLineEndings(existingYaml ?? string.Empty);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return $"version: 1\n\nrefs:\n  {key}: {YamlScalar(value)}\n";
        }

        List<string> lines = normalized.TrimEnd('\n').Split('\n').ToList();
        bool hasVersion = lines.Any(line => Regex.IsMatch(line, @"^version:\s*\d+\s*(?:#.*)?$"));
        bool hasRefs = lines.Any(line => Regex.IsMatch(line, @"^refs:\s*(?:\{\s*\})?\s*(?:#.*)?$"));
        bool hasRecords = lines.Any(line => Regex.IsMatch(line, @"^records:\s*(?:\{\s*\})?\s*(?:#.*)?$"));

        if (!hasVersion && !hasRefs && !hasRecords)
        {
            // Upgrade a flat pre-release credential mapping into the versioned layout.
            var upgraded = new List<string> { "version: 1", string.Empty, "refs:" };
            upgraded.AddRange(lines.Where(static line => !string.IsNullOrWhiteSpace(line)).Select(static line => "  " + line.TrimStart()));
            upgraded.Add($"  {key}: {YamlScalar(value)}");
            return string.Join("\n", upgraded) + "\n";
        }

        if (!hasVersion)
        {
            lines.Insert(0, "version: 1");
            if (lines.Count == 1 || !string.IsNullOrWhiteSpace(lines[1]))
            {
                lines.Insert(1, string.Empty);
            }
        }

        int refsIndex = lines.FindIndex(line => Regex.IsMatch(line, @"^refs:"));
        if (refsIndex < 0)
        {
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
            {
                lines.RemoveAt(lines.Count - 1);
            }

            lines.Add(string.Empty);
            lines.Add("refs:");
            lines.Add($"  {key}: {YamlScalar(value)}");
            return string.Join("\n", lines) + "\n";
        }

        if (!Regex.IsMatch(lines[refsIndex], @"^refs:\s*(?:#.*)?$"))
        {
            lines[refsIndex] = "refs:";
        }

        int blockEnd = FindTopLevelBlockEnd(lines, refsIndex);
        for (int i = refsIndex + 1; i < blockEnd; i++)
        {
            if (TryParseCredentialEntry(lines[i], out string entryKey, out _, out string indent) &&
                entryKey.Equals(key, StringComparison.Ordinal))
            {
                lines[i] = $"{indent}{key}: {YamlScalar(value)}";
                return string.Join("\n", lines) + "\n";
            }
        }

        int insertAt = blockEnd;
        while (insertAt > refsIndex + 1 && string.IsNullOrWhiteSpace(lines[insertAt - 1]))
        {
            insertAt--;
        }

        lines.Insert(insertAt, $"  {key}: {YamlScalar(value)}");
        return string.Join("\n", lines) + "\n";
    }

    internal static string? ReadEnvValue(string? envContent, string key)
    {
        if (string.IsNullOrWhiteSpace(envContent))
        {
            return null;
        }

        foreach (string rawLine in NormalizeLineEndings(envContent).Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line["export ".Length..].TrimStart();
            }

            int equalsIndex = line.IndexOf('=');
            if (equalsIndex <= 0)
            {
                continue;
            }

            string name = line[..equalsIndex].Trim();
            if (!name.Equals(key, StringComparison.Ordinal))
            {
                continue;
            }

            string value = line[(equalsIndex + 1)..].Trim();
            if (value.Length >= 2 &&
                ((value.StartsWith('"') && value.EndsWith('"')) || (value.StartsWith('\'') && value.EndsWith('\''))))
            {
                value = value[1..^1];
            }

            return value;
        }

        return null;
    }

    private static bool TryParseCredentialEntry(string line, out string key, out string value, out string indent)
    {
        key = string.Empty;
        value = string.Empty;
        indent = string.Empty;

        Match match = Regex.Match(line, @"^(\s+)(['""]?)([A-Za-z_][A-Za-z0-9_.-]*)\2\s*:\s*(.*)$");
        if (!match.Success)
        {
            return false;
        }

        indent = match.Groups[1].Value;
        key = match.Groups[3].Value;
        string rawValue = match.Groups[4].Value.Trim();
        if (rawValue.Length >= 2 &&
            ((rawValue.StartsWith('\'') && rawValue.EndsWith('\'')) || (rawValue.StartsWith('"') && rawValue.EndsWith('"'))))
        {
            rawValue = rawValue[1..^1];
        }

        value = rawValue;
        return true;
    }

    private static int FindTopLevelBlockEnd(IReadOnlyList<string> lines, int headerIndex)
    {
        for (int i = headerIndex + 1; i < lines.Count; i++)
        {
            string line = lines[i];
            if (line.Length == 0 || line.StartsWith('#') || char.IsWhiteSpace(line[0]))
            {
                continue;
            }

            return i;
        }

        return lines.Count;
    }

    private static string AppendBlock(string existing, string block)
    {
        string trimmedExisting = existing.TrimEnd('\n', '\r', ' ', '\t');
        string normalizedBlock = NormalizeLineEndings(block).TrimEnd('\n');
        if (trimmedExisting.Length == 0)
        {
            return normalizedBlock + "\n";
        }

        return trimmedExisting + "\n\n" + normalizedBlock + "\n";
    }

    private static string ReplaceOrAppendManagedLspBlock(string text, string block)
    {
        List<string> lines = NormalizeLineEndings(text).Split('\n').ToList();
        string[] blockLines = NormalizeLineEndings(block).TrimEnd('\n').Split('\n');
        int start = lines.FindIndex(line => line.Trim() == ManagedLspStart);
        if (start < 0)
        {
            return AppendBlock(text, block);
        }

        int end = lines.FindIndex(start, line => line.Trim() == ManagedLspEnd);
        if (end < 0)
        {
            end = lines.Count - 1;
        }

        lines.RemoveRange(start, end - start + 1);
        lines.InsertRange(start, blockLines);
        return string.Join("\n", lines).TrimEnd('\n') + "\n";
    }
}
