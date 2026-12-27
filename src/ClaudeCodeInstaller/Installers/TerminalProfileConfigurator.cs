using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Installers;

/// <summary>
/// Configures Windows Terminal's default profile to PowerShell 7 and adds
/// <c>ccc</c> / <c>cccc</c> helper functions to the PowerShell 7 user profile non-destructively.
/// </summary>
public sealed partial class TerminalProfileConfigurator
{
    public const string ComponentDisplayName = "Terminal & PowerShell Profile";
    public const string PowerShellCoreProfileSource = "Windows.Terminal.PowershellCore";
    public const string BuiltInPowerShellCoreGuid = "{574e775e-4f2a-5b96-ac1e-a2962a402336}";
    public const string BuiltInWindowsPowerShellGuid = "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}";
    public const string NerdFontFace = "CaskaydiaCove NF";

    public const string CccFunctionLine = "function ccc  { claude --dangerously-skip-permissions @args }";
    public const string CcccFunctionLine = "function cccc { claude --dangerously-skip-permissions --continue @args }";

    private static readonly JsonDocumentOptions LenientJsonDocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions FormattedJsonSerializerOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _localAppDataDir;
    private readonly string _documentsDir;

    public TerminalProfileConfigurator(
        string? localAppDataDir = null,
        string? documentsDir = null)
    {
        _localAppDataDir = !string.IsNullOrWhiteSpace(localAppDataDir)
            ? localAppDataDir
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        string defaultDocuments = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(defaultDocuments))
        {
            defaultDocuments = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Documents");
        }

        _documentsDir = !string.IsNullOrWhiteSpace(documentsDir)
            ? documentsDir
            : defaultDocuments;
    }

    /// <summary>
    /// Gets the Microsoft Store / MSIX Windows Terminal <c>settings.json</c> path.
    /// </summary>
    public string StoreWindowsTerminalSettingsPath => Path.Combine(
        _localAppDataDir,
        "Packages",
        "Microsoft.WindowsTerminal_8wekyb3d8bbwe",
        "LocalState",
        "settings.json");

    /// <summary>
    /// Gets the unpackaged Windows Terminal <c>settings.json</c> path.
    /// </summary>
    public string UnpackagedWindowsTerminalSettingsPath => Path.Combine(
        _localAppDataDir,
        "Microsoft",
        "Windows Terminal",
        "settings.json");

    /// <summary>
    /// Gets the PowerShell 7 user profile script path (<c>Documents\PowerShell\Microsoft.PowerShell_profile.ps1</c>).
    /// </summary>
    public string PowerShellProfilePath => Path.Combine(
        _documentsDir,
        "PowerShell",
        "Microsoft.PowerShell_profile.ps1");

    /// <summary>
    /// Asynchronously applies Windows Terminal and PowerShell 7 profile configuration.
    /// </summary>
    public Task<InstallStepResult> ConfigureAsync(InstallerConfig config, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Configure(config));
    }

    /// <summary>
    /// Applies Windows Terminal <c>defaultProfile</c> and PowerShell 7 <c>ccc</c>/<c>cccc</c> profile shortcuts.
    /// </summary>
    public InstallStepResult Configure(InstallerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!config.ConfigureTerminalAndPwshProfile)
        {
            const string skipMsg = "Skipped by configuration (ConfigureTerminalAndPwshProfile=false).";
            ConsoleUi.WriteInfo($"Skipping {ComponentDisplayName} (ConfigureTerminalAndPwshProfile=false).");
            return new InstallStepResult(ComponentDisplayName, InstallStatus.Skipped, skipMsg);
        }

        try
        {
            bool terminalChanged = ConfigureWindowsTerminalDefaultProfile(config.DryRun);
            bool pwshChanged = ConfigurePowerShellProfile(config.DryRun);

            if (config.DryRun)
            {
                string drySummary = BuildActionSummary(terminalChanged, pwshChanged, isDryRun: true);
                ConsoleUi.WriteInfo(drySummary);
                return new InstallStepResult(ComponentDisplayName, InstallStatus.DryRun, drySummary, PowerShellProfilePath);
            }

            if (!terminalChanged && !pwshChanged)
            {
                const string alreadyMessage = "Windows Terminal default profile and PowerShell 7 shortcuts are already configured.";
                ConsoleUi.WriteSuccess(alreadyMessage);
                return new InstallStepResult(
                    ComponentDisplayName,
                    InstallStatus.AlreadyInstalled,
                    alreadyMessage,
                    PowerShellProfilePath);
            }

            string summary = BuildActionSummary(terminalChanged, pwshChanged, isDryRun: false);
            ConsoleUi.WriteSuccess(summary);
            return new InstallStepResult(ComponentDisplayName, InstallStatus.Installed, summary, PowerShellProfilePath);
        }
        catch (Exception ex)
        {
            string errorMessage = $"Failed to configure {ComponentDisplayName}: {ex.Message}";
            ConsoleUi.WriteError(errorMessage);
            return new InstallStepResult(ComponentDisplayName, InstallStatus.Failed, errorMessage);
        }
    }

    /// <summary>
    /// Updates Windows Terminal <c>settings.json</c> (if present) so <c>defaultProfile</c> points to PowerShell 7.
    /// Returns <see langword="true"/> if an update was applied (or would be applied in dry-run mode).
    /// </summary>
    public bool ConfigureWindowsTerminalDefaultProfile(bool dryRun = false)
    {
        bool anyChanged = false;

        string storeSettingsPath = StoreWindowsTerminalSettingsPath;
        if (File.Exists(storeSettingsPath))
        {
            if (TryUpdateSingleTerminalSettingsFile(storeSettingsPath, dryRun))
            {
                anyChanged = true;
            }
        }
        else if (IsStoreWindowsTerminalPresent() &&
                 CreateDefaultTerminalSettingsFile(storeSettingsPath, dryRun))
        {
            anyChanged = true;
        }

        string unpackagedSettingsPath = UnpackagedWindowsTerminalSettingsPath;
        if (File.Exists(unpackagedSettingsPath))
        {
            if (TryUpdateSingleTerminalSettingsFile(unpackagedSettingsPath, dryRun))
            {
                anyChanged = true;
            }
        }
        else if (Directory.Exists(Path.GetDirectoryName(unpackagedSettingsPath)) &&
                 CreateDefaultTerminalSettingsFile(unpackagedSettingsPath, dryRun))
        {
            anyChanged = true;
        }

        return anyChanged;
    }

    private bool IsStoreWindowsTerminalPresent()
    {
        string? packageRoot = Path.GetDirectoryName(Path.GetDirectoryName(StoreWindowsTerminalSettingsPath));
        if (!string.IsNullOrWhiteSpace(packageRoot) && Directory.Exists(packageRoot))
        {
            return true;
        }

        string wtAliasPath = Path.Combine(_localAppDataDir, "Microsoft", "WindowsApps", "wt.exe");
        return File.Exists(wtAliasPath);
    }

    private static bool CreateDefaultTerminalSettingsFile(string settingsPath, bool dryRun)
    {
        if (dryRun)
        {
            return true;
        }

        string? settingsDir = Path.GetDirectoryName(settingsPath);
        if (!string.IsNullOrWhiteSpace(settingsDir))
        {
            Directory.CreateDirectory(settingsDir);
        }

        var root = new JsonObject
        {
            ["defaultProfile"] = BuiltInPowerShellCoreGuid,
            ["profiles"] = new JsonObject
            {
                ["defaults"] = new JsonObject
                {
                    ["font"] = new JsonObject
                    {
                        ["face"] = NerdFontFace
                    }
                },
                ["list"] = new JsonArray()
            }
        };

        string json = root.ToJsonString(FormattedJsonSerializerOptions) + Environment.NewLine;
        File.WriteAllText(settingsPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        ConsoleUi.WriteInfo($"Created Windows Terminal settings at '{settingsPath}' with PowerShell 7 as default profile.");
        return true;
    }

    /// <summary>
    /// Ensures <c>Documents\PowerShell\Microsoft.PowerShell_profile.ps1</c> defines <c>ccc</c> and <c>cccc</c>
    /// non-destructively (appending only when <c>function ccc</c> is not already present).
    /// Returns <see langword="true"/> if the profile was updated (or would be updated in dry-run mode).
    /// </summary>
    public bool ConfigurePowerShellProfile(bool dryRun = false)
    {
        string profilePath = PowerShellProfilePath;
        string existingContent = File.Exists(profilePath)
            ? File.ReadAllText(profilePath)
            : string.Empty;

        if (ContainsCccFunction(existingContent))
        {
            return false;
        }

        if (dryRun)
        {
            return true;
        }

        string? profileDir = Path.GetDirectoryName(profilePath);
        if (!string.IsNullOrWhiteSpace(profileDir))
        {
            Directory.CreateDirectory(profileDir);
        }

        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(existingContent))
        {
            sb.Append(existingContent);
            if (!existingContent.EndsWith('\n'))
            {
                sb.Append(Environment.NewLine);
            }
            sb.Append(Environment.NewLine);
        }

        sb.AppendLine("# Claude Code CLI shortcuts");
        sb.AppendLine(CccFunctionLine);

        if (!ContainsCcccFunction(existingContent))
        {
            sb.AppendLine(CcccFunctionLine);
        }

        File.WriteAllText(profilePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return true;
    }

    private static bool TryUpdateSingleTerminalSettingsFile(string settingsPath, bool dryRun)
    {
        string rawJson;
        try
        {
            rawJson = File.ReadAllText(settingsPath);
        }
        catch (IOException ex)
        {
            ConsoleUi.WriteWarning($"Could not read Windows Terminal settings at '{settingsPath}': {ex.Message}");
            return false;
        }

        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return false;
        }

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(rawJson, nodeOptions: null, documentOptions: LenientJsonDocumentOptions) as JsonObject;
        }
        catch (JsonException ex)
        {
            ConsoleUi.WriteWarning($"Skipping malformed Windows Terminal settings.json at '{settingsPath}': {ex.Message}");
            return false;
        }

        if (root is null)
        {
            return false;
        }

        string? pwshGuid = FindPowerShell7ProfileGuid(root);
        if (string.IsNullOrWhiteSpace(pwshGuid))
        {
            // Windows Terminal generates the built-in PowerShell Core profile dynamically,
            // so its GUID is valid even when it is not listed in profiles.list.
            pwshGuid = BuiltInPowerShellCoreGuid;
        }

        bool changed = false;

        string? currentDefault = root["defaultProfile"] is JsonValue defaultVal &&
                                 defaultVal.TryGetValue<string>(out string? currentStr)
            ? currentStr
            : null;
        if (!string.Equals(currentDefault, pwshGuid, StringComparison.OrdinalIgnoreCase))
        {
            changed = true;
            if (!dryRun)
            {
                root["defaultProfile"] = pwshGuid;
            }
        }

        if (EnsureTerminalFontFace(root, NerdFontFace, dryRun))
        {
            changed = true;
        }

        if (!changed)
        {
            return false;
        }

        if (dryRun)
        {
            return true;
        }

        string updatedJson = root.ToJsonString(FormattedJsonSerializerOptions) + Environment.NewLine;
        File.WriteAllText(settingsPath, updatedJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return true;
    }

    private static bool EnsureTerminalFontFace(JsonObject root, string face, bool dryRun)
    {
        bool changed = false;

        if (root["profiles"] is JsonObject profilesObj)
        {
            JsonObject? defaultsObj = profilesObj["defaults"] as JsonObject;
            if (defaultsObj is null)
            {
                changed = true;
                if (!dryRun)
                {
                    defaultsObj = new JsonObject();
                    profilesObj["defaults"] = defaultsObj;
                }
            }

            if (defaultsObj is not null && EnsureFontFaceOnObject(defaultsObj, face, dryRun))
            {
                changed = true;
            }
            else if (defaultsObj is null)
            {
                // Dry-run: defaults missing, so the font face change is already accounted for above.
            }

            if (profilesObj["list"] is JsonArray list)
            {
                changed |= EnsureFontFaceOnPowerShellProfiles(list, face, dryRun);
            }
        }
        else if (root["profiles"] is JsonArray legacyList)
        {
            changed |= EnsureFontFaceOnPowerShellProfiles(legacyList, face, dryRun);
        }

        return changed;
    }

    private static bool EnsureFontFaceOnPowerShellProfiles(JsonArray list, string face, bool dryRun)
    {
        bool changed = false;
        foreach (JsonNode? item in list)
        {
            if (item is not JsonObject profileObj)
            {
                continue;
            }

            string? guid = GetStringProperty(profileObj, "guid");
            string? source = GetStringProperty(profileObj, "source");
            string? commandLine = GetStringProperty(profileObj, "commandline");
            bool isPowerShellProfile =
                string.Equals(guid, BuiltInPowerShellCoreGuid, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(guid, BuiltInWindowsPowerShellGuid, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(source, PowerShellCoreProfileSource, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(commandLine) && ContainsPwshExecutable(commandLine)) ||
                (!string.IsNullOrWhiteSpace(commandLine) &&
                 commandLine.Contains("powershell.exe", StringComparison.OrdinalIgnoreCase));

            if (!isPowerShellProfile)
            {
                continue;
            }

            if (EnsureFontFaceOnObject(profileObj, face, dryRun))
            {
                changed = true;
            }
        }

        return changed;
    }

    private static bool EnsureFontFaceOnObject(JsonObject owner, string face, bool dryRun)
    {
        JsonObject? fontObj = owner["font"] as JsonObject;
        string? currentFace = fontObj is not null ? GetStringProperty(fontObj, "face") : null;
        if (string.Equals(currentFace, face, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (dryRun)
        {
            return true;
        }

        if (fontObj is null)
        {
            fontObj = new JsonObject();
            owner["font"] = fontObj;
        }

        fontObj["face"] = face;
        return true;
    }

    private static string? FindPowerShell7ProfileGuid(JsonObject root)
    {
        JsonArray? profileList = root["profiles"] switch
        {
            JsonObject profilesObj => profilesObj["list"] as JsonArray,
            JsonArray profilesArr => profilesArr,
            _ => null
        };

        if (profileList is null)
        {
            return null;
        }

        foreach (JsonNode? item in profileList)
        {
            if (item is not JsonObject profileObj)
            {
                continue;
            }

            if (profileObj["hidden"] is JsonValue hiddenVal &&
                hiddenVal.TryGetValue<bool>(out bool isHidden) &&
                isHidden)
            {
                continue;
            }

            string? guid = GetStringProperty(profileObj, "guid");
            if (string.IsNullOrWhiteSpace(guid))
            {
                continue;
            }

            string? source = GetStringProperty(profileObj, "source");
            if (string.Equals(source, PowerShellCoreProfileSource, StringComparison.OrdinalIgnoreCase))
            {
                return guid;
            }

            string? commandLine = GetStringProperty(profileObj, "commandline");
            if (!string.IsNullOrWhiteSpace(commandLine) && ContainsPwshExecutable(commandLine))
            {
                return guid;
            }

            if (string.Equals(guid, BuiltInPowerShellCoreGuid, StringComparison.OrdinalIgnoreCase))
            {
                return guid;
            }
        }

        return null;
    }

    private static bool ContainsPwshExecutable(string commandLine)
    {
        return commandLine.Contains("pwsh.exe", StringComparison.OrdinalIgnoreCase) ||
               PwshTokenRegex().IsMatch(commandLine);
    }

    private static string? GetStringProperty(JsonObject obj, string propertyName) =>
        obj[propertyName] is JsonValue val && val.TryGetValue<string>(out string? str)
            ? str
            : null;

    private static bool ContainsCccFunction(string content) =>
        !string.IsNullOrWhiteSpace(content) && CccFunctionRegex().IsMatch(content);

    private static bool ContainsCcccFunction(string content) =>
        !string.IsNullOrWhiteSpace(content) && CcccFunctionRegex().IsMatch(content);

    private static string BuildActionSummary(bool terminalChanged, bool pwshChanged, bool isDryRun)
    {
        if (isDryRun)
        {
            return (terminalChanged, pwshChanged) switch
            {
                (true, true) => "[DryRun] Would set Windows Terminal defaultProfile to PowerShell 7 and add ccc/cccc shortcuts to PowerShell profile.",
                (true, false) => "[DryRun] Would set Windows Terminal defaultProfile to PowerShell 7 (PowerShell profile already has ccc).",
                (false, true) => "[DryRun] Would add ccc/cccc shortcuts to 'Microsoft.PowerShell_profile.ps1' PowerShell 7 profile.",
                (false, false) => "[DryRun] Windows Terminal defaultProfile and PowerShell 7 profile are already up to date."
            };
        }

        return (terminalChanged, pwshChanged) switch
        {
            (true, true) => "Configured Windows Terminal defaultProfile to PowerShell 7 and added ccc/cccc shortcuts to PowerShell 7 profile.",
            (true, false) => "Configured Windows Terminal defaultProfile to PowerShell 7 (PowerShell 7 shortcuts already present).",
            (false, true) => "Added ccc/cccc shortcuts to PowerShell 7 user profile.",
            _ => "Terminal and PowerShell 7 profile already configured."
        };
    }

    [GeneratedRegex(@"(?m)^\s*function\s+ccc\b", RegexOptions.IgnoreCase)]
    private static partial Regex CccFunctionRegex();

    [GeneratedRegex(@"(?m)^\s*function\s+cccc\b", RegexOptions.IgnoreCase)]
    private static partial Regex CcccFunctionRegex();

    [GeneratedRegex(@"(?:^|[\\/""'\s])pwsh(?:\.exe)?(?:$|[""'\s])", RegexOptions.IgnoreCase)]
    private static partial Regex PwshTokenRegex();
}
