using System.Text;
using System.Text.Json;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Installers;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Claude;

/// <summary>
/// Installs Google Antigravity CLI (<c>agy</c>), mirrors Claude Code global skills/rules into
/// Antigravity's global config, and imports enabled user-scope Claude Code plugins with
/// <c>agy plugin import claude --force</c>.
/// </summary>
public sealed class AntigravityCliService
{
    public const string ComponentName = "Antigravity CLI (agy)";
    public const string InstallScriptUrl = "https://antigravity.google/cli/install.ps1";

    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(10);

    private sealed class SyncEntry
    {
        public string Kind { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
    }

    private sealed class SyncManifest
    {
        public List<SyncEntry> Entries { get; set; } = [];
    }

    private readonly IProcessRunner _runner;
    private readonly string _userProfilePath;
    private readonly string _localAppDataPath;
    private readonly bool _allowSystemWrites;

    public AntigravityCliService(
        IProcessRunner processRunner,
        string? userProfilePath = null,
        string? localAppDataPath = null,
        bool allowSystemWrites = true)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _runner = processRunner;
        _userProfilePath = !string.IsNullOrWhiteSpace(userProfilePath)
            ? userProfilePath
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _localAppDataPath = !string.IsNullOrWhiteSpace(localAppDataPath)
            ? localAppDataPath
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _allowSystemWrites = allowSystemWrites;
    }

    public string AgyExecutablePath => Path.Combine(_localAppDataPath, "agy", "bin", "agy.exe");

    private string AgyInstallDirectory => Path.Combine(_localAppDataPath, "agy");

    private string InstallerMarkerPath => Path.Combine(AgyInstallDirectory, ".installed-by-claude-code-installer");

    private string SyncManifestPath => Path.Combine(_userProfilePath, ".gemini", "config", "claude-code-installer-sync.json");

    private string ClaudeSkillsDirectory => Path.Combine(_userProfilePath, ".claude", "skills");

    private string ClaudeRulesDirectory => Path.Combine(_userProfilePath, ".claude", "rules");

    private string ClaudePluginsDirectory => Path.Combine(_userProfilePath, ".claude", "plugins");

    private string AntigravitySkillsDirectory => Path.Combine(_userProfilePath, ".gemini", "config", "skills");

    private string AntigravityRulesDirectory => Path.Combine(_userProfilePath, ".gemini", "config", "rules");

    public string? ResolveAgyExecutable() =>
        _runner.FindExecutable("agy", [AgyExecutablePath, @"%LOCALAPPDATA%\agy\bin\agy.exe"]);

    public async Task<InstallStepResult> InstallAndSyncAsync(InstallerConfig config, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!config.InstallAntigravityCli)
        {
            return new InstallStepResult(ComponentName, InstallStatus.Skipped, "Skipped by configuration (InstallAntigravityCli=false).");
        }

        var details = new List<string>();
        bool installed = false;
        bool failed = false;
        string? agy = ResolveAgyExecutable();

        if (agy is null)
        {
            if (config.DryRun)
            {
                details.Add($"would install agy via '{InstallScriptUrl}'");
            }
            else
            {
                string? shell = ResolvePowerShell();
                if (shell is null)
                {
                    ConsoleUi.WriteWarning("PowerShell not found; cannot install Antigravity CLI (agy).");
                    return new InstallStepResult(ComponentName, InstallStatus.Failed, "PowerShell not found.");
                }
                string escapedUrl = InstallScriptUrl.Replace("'", "''");
                ProcessResult installResult = await _runner.RunAsync(
                    shell,
                    ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", $"irm '{escapedUrl}' | iex"],
                    timeout: InstallTimeout,
                    cancellationToken: ct).ConfigureAwait(false);

                if (!installResult.IsSuccess)
                {
                    ConsoleUi.WriteWarning($"Antigravity CLI installer failed (exit {installResult.ExitCode}).");
                    failed = true;
                    details.Add($"agy install failed (exit {installResult.ExitCode})");
                }
                else
                {
                    installed = true;
                    details.Add("installed agy");
                    if (_allowSystemWrites)
                    {
                        Directory.CreateDirectory(AgyInstallDirectory);
                        File.WriteAllText(InstallerMarkerPath, DateTime.UtcNow.ToString("O"), new UTF8Encoding(false));
                        string agyBinDir = Path.GetDirectoryName(AgyExecutablePath)!;
                        if (Directory.Exists(agyBinDir))
                        {
                            PathRefresher.EnsureUserPathContains(agyBinDir, dryRun: false);
                        }
                    }
                    RefreshPathIfAllowed();
                    agy = ResolveAgyExecutable() ?? AgyExecutablePath;
                }
            }
        }
        else
        {
            details.Add("agy already present");
        }

        if (!config.DryRun && !failed)
        {
            int syncedSkills = SyncDirectoryTree(ClaudeSkillsDirectory, AntigravitySkillsDirectory, "skill");
            if (syncedSkills > 0) details.Add($"synced {syncedSkills} Claude skill(s)");

            int syncedRules = SyncRules();
            if (syncedRules > 0) details.Add($"synced {syncedRules} Claude rule(s)");

            if (Directory.Exists(ClaudePluginsDirectory))
            {
                string agyCommand = agy ?? AgyExecutablePath;
                ProcessResult importResult = await _runner.RunAsync(
                    agyCommand,
                    ["plugin", "import", "claude", "--force"],
                    timeout: CommandTimeout,
                    cancellationToken: ct).ConfigureAwait(false);
                if (importResult.IsSuccess)
                {
                    details.Add("imported Claude Code plugins");
                }
                else
                {
                    ConsoleUi.WriteWarning($"'agy plugin import claude --force' failed (exit {importResult.ExitCode}).");
                    details.Add($"plugin import failed (exit {importResult.ExitCode})");
                }
            }
        }
        else if (config.DryRun)
        {
            int skills = Directory.Exists(ClaudeSkillsDirectory) ? Directory.GetDirectories(ClaudeSkillsDirectory).Length : 0;
            int rules = Directory.Exists(ClaudeRulesDirectory) ? Directory.GetFiles(ClaudeRulesDirectory, "*.md").Length : 0;
            details.Add($"would sync {skills} Claude skill(s), {rules} rule(s), and import Claude Code plugins via 'agy plugin import claude --force'");
        }

        string message = string.Join("; ", details) + ".";
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] Antigravity CLI: {message}");
            return new InstallStepResult(ComponentName, InstallStatus.DryRun, message);
        }
        if (failed)
        {
            return new InstallStepResult(ComponentName, InstallStatus.Failed, message, agy);
        }
        ConsoleUi.WriteSuccess($"Antigravity CLI: {message}");
        return new InstallStepResult(
            ComponentName,
            installed || details.Count > 1 ? InstallStatus.Installed : InstallStatus.AlreadyInstalled,
            message,
            agy);
    }

    public async Task<InstallStepResult> UninstallAsync(InstallerConfig config, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        bool hasMarker = File.Exists(InstallerMarkerPath);
        SyncManifest? manifest = LoadSyncManifest();
        bool hasSync = manifest is not null && manifest.Entries.Count > 0;
        if (!hasMarker && !hasSync)
        {
            return new InstallStepResult(ComponentName + " uninstall", InstallStatus.Skipped, "No recorded Antigravity CLI installation found.");
        }

        if (config.DryRun)
        {
            string dry = $"Would uninstall Antigravity CLI (marker={hasMarker}) and remove {manifest?.Entries.Count ?? 0} synced Claude customization item(s).";
            ConsoleUi.WriteInfo("[DryRun] " + dry);
            return new InstallStepResult(ComponentName + " uninstall", InstallStatus.DryRun, dry);
        }

        int removed = 0;
        if (hasSync)
        {
            foreach (SyncEntry entry in manifest!.Entries.AsEnumerable().Reverse())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (entry.Kind.Equals("directory", StringComparison.OrdinalIgnoreCase) && Directory.Exists(entry.Path))
                    {
                        Directory.Delete(entry.Path, recursive: true);
                        removed++;
                    }
                    else if (entry.Kind.Equals("file", StringComparison.OrdinalIgnoreCase) && File.Exists(entry.Path))
                    {
                        File.Delete(entry.Path);
                        removed++;
                    }
                }
                catch (Exception ex)
                {
                    ConsoleUi.WriteWarning($"Could not remove synced item '{entry.Path}': {ex.Message}");
                }
            }
            try { File.Delete(SyncManifestPath); } catch { }
        }

        if (hasMarker)
        {
            if (Directory.Exists(AgyInstallDirectory))
            {
                Directory.Delete(AgyInstallDirectory, recursive: true);
                removed++;
            }
            await Task.CompletedTask;
        }

        string message = $"Removed {removed} recorded Antigravity CLI/sync item(s).";
        ConsoleUi.WriteSuccess(message);
        return new InstallStepResult(ComponentName + " uninstall", InstallStatus.Installed, message);
    }

    private string? ResolvePowerShell()
    {
        string? pwsh = _runner.FindExecutable("pwsh", [@"C:\Program Files\PowerShell\7\pwsh.exe", @"%LOCALAPPDATA%\Microsoft\WindowsApps\pwsh.exe"]);
        if (pwsh is not null) return pwsh;
        string systemPs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        return _runner.FindExecutable("powershell", [systemPs]);
    }

    private void RefreshPathIfAllowed()
    {
        if (!_allowSystemWrites) return;
        try { PathRefresher.RefreshProcessPath(); } catch { }
    }

    private int SyncDirectoryTree(string sourceDir, string destinationDir, string kind)
    {
        if (!Directory.Exists(sourceDir)) return 0;
        if (!_allowSystemWrites) return 0;
        Directory.CreateDirectory(destinationDir);
        SyncManifest manifest = LoadSyncManifest() ?? new SyncManifest();
        int count = 0;
        foreach (string skillDir in Directory.GetDirectories(sourceDir))
        {
            string name = Path.GetFileName(skillDir);
            string target = Path.Combine(destinationDir, name);
            if (Directory.Exists(target))
            {
                continue;
            }
            CopyDirectory(skillDir, target);
            if (!manifest.Entries.Any(e => e.Path.Equals(target, StringComparison.OrdinalIgnoreCase)))
            {
                manifest.Entries.Add(new SyncEntry { Kind = "directory", Path = target });
            }
            count++;
        }
        SaveSyncManifest(manifest);
        return count;
    }

    private int SyncRules()
    {
        if (!Directory.Exists(ClaudeRulesDirectory)) return 0;
        if (!_allowSystemWrites) return 0;
        Directory.CreateDirectory(AntigravityRulesDirectory);
        SyncManifest manifest = LoadSyncManifest() ?? new SyncManifest();
        int count = 0;
        foreach (string ruleFile in Directory.GetFiles(ClaudeRulesDirectory, "*.md"))
        {
            string fileName = Path.GetFileName(ruleFile);
            string target = Path.Combine(AntigravityRulesDirectory, fileName);
            if (File.Exists(target))
            {
                continue;
            }
            string content = File.ReadAllText(ruleFile, Encoding.UTF8);
            string normalized = content.TrimStart();
            if (!normalized.StartsWith("---", StringComparison.Ordinal))
            {
                content = "---\r\ntrigger: always_on\r\ndescription: \"Imported from Claude Code rule " +
                          fileName.Replace("\"", "'") + "\"\r\n---\r\n\r\n" + content;
            }
            File.WriteAllText(target, content, new UTF8Encoding(false));
            if (!manifest.Entries.Any(e => e.Path.Equals(target, StringComparison.OrdinalIgnoreCase)))
            {
                manifest.Entries.Add(new SyncEntry { Kind = "file", Path = target });
            }
            count++;
        }
        SaveSyncManifest(manifest);
        return count;
    }

    private SyncManifest? LoadSyncManifest()
    {
        if (!File.Exists(SyncManifestPath)) return null;
        try
        {
            return JsonSerializer.Deserialize<SyncManifest>(File.ReadAllText(SyncManifestPath, Encoding.UTF8));
        }
        catch
        {
            return null;
        }
    }

    private void SaveSyncManifest(SyncManifest manifest)
    {
        if (!_allowSystemWrites) return;
        Directory.CreateDirectory(Path.GetDirectoryName(SyncManifestPath)!);
        File.WriteAllText(SyncManifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }

    private static void CopyDirectory(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(sourceDir, file);
            string target = Path.Combine(destinationDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
