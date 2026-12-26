using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClaudeCodeInstaller.Claude;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Installers;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.DeepSeek;

/// <summary>
/// Installs DeepSeek Harness (<c>@deepseek-ai/dsh</c>), prompts for and stores the OpenRouter API key,
/// configures the OpenRouter provider and language servers in the profile <c>cordis.patch.yml</c>,
/// and mirrors Claude Code user/plugin skills and rules into <c>~/.dsh/skills</c>.
/// </summary>
public sealed class DeepSeekHarnessService
{
    public const string ComponentName = "DeepSeek Harness (dsh)";
    public const string OpenRouterApiKeyEnv = "OPENROUTER_API_KEY";

    private const string DefaultNodeLtsPackageId = "OpenJS.NodeJS.LTS";

    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(30);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly Regex KebabCaseRegex = new(
        "^[a-z0-9]+(?:-[a-z0-9]+)*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex NodeVersionRegex = new(
        @"v?(\d+)\.(\d+)\.(\d+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SemVerRegex = new(
        @"(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] NpmCandidatePaths =
    [
        @"C:\Program Files\nodejs\npm.cmd",
        @"%LOCALAPPDATA%\Programs\nodejs\npm.cmd"
    ];

    private static readonly string[] PnpmCandidatePaths =
    [
        @"%APPDATA%\npm\pnpm.cmd",
        @"C:\Program Files\nodejs\pnpm.cmd",
        @"%LOCALAPPDATA%\pnpm\pnpm.exe"
    ];

    private static readonly string[] NodeCandidatePaths =
    [
        @"C:\Program Files\nodejs\node.exe",
        @"%LOCALAPPDATA%\Programs\nodejs\node.exe"
    ];

    private static readonly string[] DshCandidatePaths =
    [
        @"%APPDATA%\npm\dsh.cmd",
        @"%APPDATA%\npm\dsh.ps1",
        @"%APPDATA%\npm\dsh"
    ];

    private static readonly string[] LspPackageNames =
    [
        "@deepseek-ai/dsh-lsp",
        "@deepseek-ai/dsh-lsp-stdio",
        "@deepseek-ai/dsh-tool-lsp"
    ];

    private static readonly LspDefinition[] LspDefinitions =
    [
        new(
            Id: "typescript",
            Command: "typescript-language-server",
            Args: ["--stdio"],
            Extensions:
            [
                (".ts", "typescript"),
                (".tsx", "typescript"),
                (".mts", "typescript"),
                (".cts", "typescript"),
                (".js", "javascript"),
                (".jsx", "javascript"),
                (".mjs", "javascript"),
                (".cjs", "javascript")
            ],
            CandidatePaths: [@"%APPDATA%\npm\typescript-language-server.cmd"]),
        new(
            Id: "pyright",
            Command: "pyright-langserver",
            Args: ["--stdio"],
            Extensions: [(".py", "python"), (".pyi", "python")],
            CandidatePaths: [@"%APPDATA%\npm\pyright-langserver.cmd"]),
        new(
            Id: "clangd",
            Command: "clangd",
            Args: [],
            Extensions:
            [
                (".c", "c"),
                (".h", "c"),
                (".cc", "cpp"),
                (".cpp", "cpp"),
                (".cxx", "cpp"),
                (".hpp", "cpp"),
                (".hh", "cpp"),
                (".hxx", "cpp")
            ],
            CandidatePaths: [@"C:\Program Files\LLVM\bin\clangd.exe"]),
        new(
            Id: "rust-analyzer",
            Command: "rust-analyzer",
            Args: [],
            Extensions: [(".rs", "rust")],
            CandidatePaths: [@"%USERPROFILE%\.cargo\bin\rust-analyzer.exe"]),
        new(
            Id: "csharp",
            Command: "csharp-ls",
            Args: [],
            Extensions: [(".cs", "csharp")],
            CandidatePaths: [@"%USERPROFILE%\.dotnet\tools\csharp-ls.exe"]),
        new(
            Id: "gopls",
            Command: "gopls",
            Args: [],
            Extensions: [(".go", "go")],
            CandidatePaths: [@"C:\holyclauder\bin\gopls.exe"]),
        new(
            Id: "lua",
            Command: "lua-language-server",
            Args: [],
            Extensions: [(".lua", "lua")],
            CandidatePaths: [@"C:\holyclauder\tools\lua-language-server\bin\lua-language-server.exe"])
    ];

    private readonly IProcessRunner _runner;
    private readonly bool _allowSystemWrites;

    private sealed record LspDefinition(
        string Id,
        string Command,
        IReadOnlyList<string> Args,
        IReadOnlyList<(string Extension, string LanguageId)> Extensions,
        IReadOnlyList<string> CandidatePaths);

    private sealed record PlannedSkill(
        string Kind,
        string TargetPath,
        string? SourcePath,
        string? Content);

    private sealed record SkillSyncSummary(
        int Mirrored,
        int SkippedExisting,
        List<string> Warnings);

    private sealed class SyncEntry
    {
        public string Kind { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
    }

    private sealed class SyncManifest
    {
        public List<SyncEntry> Entries { get; set; } = [];
    }

    public DeepSeekHarnessService(
        IProcessRunner processRunner,
        string? userProfilePath = null,
        bool allowSystemWrites = true)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _runner = processRunner;
        _allowSystemWrites = allowSystemWrites;

        bool customProfile = !string.IsNullOrWhiteSpace(userProfilePath);
        UserProfilePath = customProfile
            ? Path.GetFullPath(userProfilePath!.Trim())
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string? envDshHome = customProfile ? null : Environment.GetEnvironmentVariable("DSH_HOME");
        DshHomePath = !string.IsNullOrWhiteSpace(envDshHome)
            ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(envDshHome.Trim()))
            : Path.Combine(UserProfilePath, ".dsh");
    }

    public string UserProfilePath { get; }

    public string DshHomePath { get; }

    public string CredentialsFilePath => Path.Combine(DshHomePath, ".credentials.yaml");

    public string DshEnvFilePath => Path.Combine(DshHomePath, ".env");

    public string SkillsDirectoryPath => Path.Combine(DshHomePath, "skills");

    public string SyncManifestPath => Path.Combine(DshHomePath, "claude-code-installer-sync.json");

    public string InstallerMarkerPath => Path.Combine(DshHomePath, ".installed-by-claude-code-installer");

    public string GetProfilePatchPath(string profileName) =>
        Path.Combine(DshHomePath, "profiles", profileName, "cordis.patch.yml");

    private string BackupsDirectoryPath => Path.Combine(DshHomePath, "backups");

    private string NpmGlobalBinDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");

    public string? ResolveDshExecutable() =>
        _runner.FindExecutable("dsh", DshCandidatePaths);

    public string? ReadExistingOpenRouterApiKey()
    {
        if (File.Exists(CredentialsFilePath))
        {
            try
            {
                string? fromCredentials = DeepSeekConfigFiles.ReadCredentialRef(
                    File.ReadAllText(CredentialsFilePath, Encoding.UTF8),
                    OpenRouterApiKeyEnv);
                if (!string.IsNullOrWhiteSpace(fromCredentials))
                {
                    return fromCredentials.Trim();
                }
            }
            catch
            {
                // Fall through to environment fallbacks.
            }
        }

        if (File.Exists(DshEnvFilePath))
        {
            try
            {
                string? fromEnvFile = DeepSeekConfigFiles.ReadEnvValue(
                    File.ReadAllText(DshEnvFilePath, Encoding.UTF8),
                    OpenRouterApiKeyEnv);
                if (!string.IsNullOrWhiteSpace(fromEnvFile))
                {
                    return fromEnvFile.Trim();
                }
            }
            catch
            {
                // Fall through to the process environment.
            }
        }

        string? fromEnvironment = Environment.GetEnvironmentVariable(OpenRouterApiKeyEnv);
        return string.IsNullOrWhiteSpace(fromEnvironment) ? null : fromEnvironment.Trim();
    }

    /// <summary>
    /// Installs or updates the dsh CLI, stores the OpenRouter key, merges the OpenRouter provider and
    /// LSP configuration into the profile patch, and mirrors Claude Code skills/rules.
    /// </summary>
    public async Task<InstallStepResult> InstallAndConfigureAsync(
        InstallerConfig config,
        string? fallbackApiKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!config.InstallDeepSeekHarness)
        {
            const string skipMsg = "Skipped by configuration (InstallDeepSeekHarness=false).";
            ConsoleUi.WriteInfo($"Skipping {ComponentName} (InstallDeepSeekHarness=false).");
            return new InstallStepResult(ComponentName, InstallStatus.Skipped, skipMsg);
        }

        string profile = string.IsNullOrWhiteSpace(config.DeepSeekHarnessProfile)
            ? DefaultValues.DeepSeekHarnessProfile
            : config.DeepSeekHarnessProfile.Trim();
        string package = string.IsNullOrWhiteSpace(config.DeepSeekHarnessPackage)
            ? DefaultValues.DeepSeekHarnessPackage
            : config.DeepSeekHarnessPackage.Trim();
        string openRouterBaseUrl = string.IsNullOrWhiteSpace(config.OpenRouterBaseUrl)
            ? DefaultValues.OpenRouterBaseUrl
            : config.OpenRouterBaseUrl.Trim();
        string patchPath = GetProfilePatchPath(profile);
        string profileDirectory = Path.Combine(DshHomePath, "profiles", profile);

        List<string> models = BuildModelList(config);
        string defaultModel = !string.IsNullOrWhiteSpace(config.DefaultSonnetModel)
            ? config.DefaultSonnetModel.Trim()
            : models[0];

        if (!models.Contains(defaultModel, StringComparer.Ordinal))
        {
            models.Insert(0, defaultModel);
        }

        IReadOnlyList<DeepSeekLspServerConfig> detectedLspServers = DetectLspServers();

        if (config.DryRun)
        {
            string lspDetail = detectedLspServers.Count > 0
                ? $"{detectedLspServers.Count} language server(s) ({string.Join(", ", detectedLspServers.Select(static s => s.Id))})"
                : "no detected language servers";
            string dryMessage =
                $"[DryRun] Would install/update {package} via npm, prompt for or reuse an OpenRouter API key, " +
                $"write '{CredentialsFilePath}', merge OpenRouter/LSP settings into '{patchPath}', " +
                $"mirror Claude skills/rules to '{SkillsDirectoryPath}', and configure {lspDetail}.";
            ConsoleUi.WriteInfo(dryMessage);
            return new InstallStepResult(ComponentName, InstallStatus.DryRun, dryMessage, patchPath);
        }

        var warnings = new List<string>();
        bool failed = false;
        bool installedByInstaller = false;
        bool updatedExisting = false;
        string? dshPath = null;

        // 1. Verify Node.js and npm, then install or update the dsh CLI.
        string? node = FindNode();
        string? npm = FindNpm();

        if (node is null)
        {
            failed = true;
            warnings.Add("Node.js was not found; DeepSeek Harness requires Node.js ^24.22.3 or >=26.13.1.");
        }
        else
        {
            Version? nodeVersion = await TryQueryNodeVersionAsync(node, ct).ConfigureAwait(false);
            if (nodeVersion is not null && !IsNodeVersionSupportedByDsh(nodeVersion))
            {
                ConsoleUi.WriteWarning(
                    $"Node.js {nodeVersion} is older than DeepSeek Harness requires (^24.22.3 or >=26.13.1). Attempting Node.js LTS upgrade...");
                var winget = new WingetHelper(_runner);
                InstallStepResult upgrade = await winget
                    .InstallOrUpgradeAsync(DefaultNodeLtsPackageId, "Node.js LTS", upgradeIfPresent: true, dryRun: false, ct: ct)
                    .ConfigureAwait(false);
                if (upgrade.IsSuccess)
                {
                    RefreshPathIfAllowed();
                    node = FindNode();
                    if (node is not null)
                    {
                        nodeVersion = await TryQueryNodeVersionAsync(node, ct).ConfigureAwait(false);
                    }
                }

                if (node is null || (nodeVersion is not null && !IsNodeVersionSupportedByDsh(nodeVersion)))
                {
                    failed = true;
                    warnings.Add(
                        $"Node.js {nodeVersion?.ToString() ?? "(unknown)"} does not satisfy DeepSeek Harness requirements (^24.22.3 or >=26.13.1). Upgrade Node.js LTS and re-run.");
                }
            }
        }

        if (npm is null)
        {
            failed = true;
            warnings.Add("npm was not found on PATH; install Node.js LTS first, then re-run to install DeepSeek Harness.");
        }
        else if (!failed)
        {
            dshPath = ResolveDshExecutable();
            bool shouldInstall = dshPath is null || config.UpdateOnly;

            if (shouldInstall)
            {
                string packageSpec = HasExplicitVersionSpec(package) ? package : $"{package}@latest";
                ConsoleUi.WriteInfo(
                    $"{(dshPath is null ? "Installing" : "Updating")} DeepSeek Harness CLI via npm ('npm install -g {packageSpec}')...");
                ProcessResult npmResult = await _runner
                    .RunAsync(npm, ["install", "-g", packageSpec], timeout: InstallTimeout, cancellationToken: ct)
                    .ConfigureAwait(false);

                if (!npmResult.IsSuccess)
                {
                    string detail = SummarizeFailure(npmResult);
                    if (dshPath is null)
                    {
                        failed = true;
                        warnings.Add($"Failed to install DeepSeek Harness CLI via npm (exit {npmResult.ExitCode}){detail}.");
                    }
                    else
                    {
                        warnings.Add($"Failed to update DeepSeek Harness CLI (exit {npmResult.ExitCode}); continuing with the existing installation{detail}.");
                    }
                }
                else
                {
                    installedByInstaller = dshPath is null;
                    updatedExisting = dshPath is not null;
                    EnsureNpmGlobalBinOnPath();
                    RefreshPathIfAllowed();
                    dshPath = ResolveDshExecutable();
                    if (dshPath is null)
                    {
                        warnings.Add("npm reported success but the 'dsh' executable could not be located; open a new terminal or add '%APPDATA%\\npm' to PATH.");
                    }
                }
            }
            else
            {
                ConsoleUi.WriteSuccess($"DeepSeek Harness CLI is already installed ({dshPath}).");
            }
        }

        // 2. Resolve, prompt for, and store the OpenRouter API key.
        string? storedKey = ReadExistingOpenRouterApiKey();
        string? suggestedKey = !string.IsNullOrWhiteSpace(storedKey)
            ? storedKey
            : !string.IsNullOrWhiteSpace(fallbackApiKey) &&
              fallbackApiKey.Trim().StartsWith("sk-or-", StringComparison.OrdinalIgnoreCase)
                ? fallbackApiKey.Trim()
                : null;

        string openRouterKey;
        if (!string.IsNullOrWhiteSpace(config.OpenRouterApiKey))
        {
            openRouterKey = config.OpenRouterApiKey.Trim();
            ConsoleUi.WriteInfo($"Using configured OpenRouter API Key ({ConsoleUi.MaskSecret(openRouterKey)}).");
        }
        else if (config.Unattended)
        {
            openRouterKey = suggestedKey ?? string.Empty;
            if (string.IsNullOrWhiteSpace(openRouterKey))
            {
                warnings.Add(
                    $"No OpenRouter API key provided; edit '{CredentialsFilePath}' manually (refs.{OpenRouterApiKeyEnv}) or pass --openrouter-api-key.");
            }
        }
        else
        {
            ConsoleUi.WriteInfo("DeepSeek Harness uses an OpenRouter API key (create one at https://openrouter.ai/settings/keys).");
            openRouterKey = ConsoleUi.PromptSecret(
                "OpenRouter API Key",
                suggestedKey,
                unattended: false,
                allowEmpty: true,
                allowEmptyHint: "Enter to skip and edit manually later");
            if (!string.IsNullOrWhiteSpace(openRouterKey))
            {
                ConsoleUi.WriteInfo($"Resolved OpenRouter API Key ({ConsoleUi.MaskSecret(openRouterKey)}).");
            }
            else
            {
                ConsoleUi.WriteWarning(
                    $"OpenRouter API Key left empty; edit '{CredentialsFilePath}' manually (refs.{OpenRouterApiKeyEnv}).");
            }
        }

        bool credentialsWritten = false;
        if (!string.IsNullOrWhiteSpace(openRouterKey))
        {
            try
            {
                string? existingCredentials = File.Exists(CredentialsFilePath)
                    ? File.ReadAllText(CredentialsFilePath, Encoding.UTF8)
                    : null;
                string updatedCredentials = DeepSeekConfigFiles.UpsertCredentialRef(
                    existingCredentials,
                    OpenRouterApiKeyEnv,
                    openRouterKey);
                WriteFileAtomic(CredentialsFilePath, updatedCredentials);
                credentialsWritten = true;
                ConsoleUi.WriteSuccess($"Saved OpenRouter API key reference to '{CredentialsFilePath}' ({OpenRouterApiKeyEnv}).");
            }
            catch (Exception ex)
            {
                warnings.Add($"Failed to write '{CredentialsFilePath}': {ex.Message}");
            }
        }

        // 3. Mirror Claude Code user/plugin skills and rules into ~/.dsh/skills.
        List<PlannedSkill> plannedSkills = PlanSkills(warnings);
        SkillSyncSummary skillSummary = ApplySkillSync(plannedSkills, warnings);
        if (skillSummary.Mirrored > 0)
        {
            ConsoleUi.WriteSuccess($"Mirrored {skillSummary.Mirrored} Claude Code skill/rule item(s) into '{SkillsDirectoryPath}'.");
        }

        // 4. Detect language servers and ensure dsh LSP plugin packages are present.
        string? existingPatch = null;
        if (File.Exists(patchPath))
        {
            try
            {
                existingPatch = File.ReadAllText(patchPath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not read existing '{patchPath}' ({ex.Message}); it will be appended to after backup.");
            }
        }

        bool existingLspOutsideManaged =
            existingPatch is not null && DeepSeekConfigFiles.ContainsAnyLspRowOutsideManagedBlock(existingPatch);
        bool lspPluginsReady = false;
        if (detectedLspServers.Count > 0)
        {
            if (existingLspOutsideManaged)
            {
                lspPluginsReady = true;
            }
            else if (dshPath is not null)
            {
                lspPluginsReady = await EnsureLspPluginsAsync(
                    dshPath,
                    profile,
                    profileDirectory,
                    warnings,
                    ct).ConfigureAwait(false);
            }
            else
            {
                warnings.Add("DeepSeek Harness CLI is unavailable; skipped automatic LSP plugin installation.");
            }
        }
        else
        {
            ConsoleUi.WriteInfo(
                "No supported language servers detected on PATH; run the extended toolchain or add lsp-stdio servers manually in the config file.");
        }

        IReadOnlyList<DeepSeekLspServerConfig> lspToWrite =
            lspPluginsReady ? detectedLspServers : [];

        // 5. Merge provider, default model, and managed LSP rows into the profile cordis.patch.yml.
        DeepSeekPatchMergeResult mergeResult = DeepSeekConfigFiles.MergeProfilePatch(
            existingPatch,
            openRouterBaseUrl,
            models,
            defaultModel,
            lspToWrite);

        bool patchChanged = !string.Equals(
            DeepSeekConfigFiles.NormalizeLineEndings(existingPatch ?? string.Empty),
            mergeResult.Text,
            StringComparison.Ordinal);

        if (patchChanged && mergeResult.Text.Length > 0)
        {
            try
            {
                if (existingPatch is not null)
                {
                    BackupProfilePatch(patchPath);
                }

                WriteFileAtomic(patchPath, mergeResult.Text);
                ConsoleUi.WriteSuccess($"Updated DeepSeek Harness profile config at '{patchPath}'.");
            }
            catch (Exception ex)
            {
                warnings.Add($"Failed to write '{patchPath}': {ex.Message}");
                failed = true;
            }
        }
        else if (mergeResult.ExistingProviderPreserved || mergeResult.ExistingLspPreserved)
        {
            ConsoleUi.WriteInfo($"Kept existing DeepSeek Harness settings in '{patchPath}'.");
        }

        if (mergeResult.ExistingProviderPreserved)
        {
            ConsoleUi.WriteInfo("Existing OpenRouter provider configuration kept; see the config file path below to edit it manually.");
        }

        if (mergeResult.ExistingLspPreserved)
        {
            ConsoleUi.WriteInfo("Existing LSP server rows kept; edit them manually in the config file if needed.");
        }
        else if (detectedLspServers.Count > 0 && !lspPluginsReady)
        {
            warnings.Add(
                "Language servers were detected but the dsh LSP plugin packages could not be installed; add the lsp rows manually in the config file.");
        }

        // 6. Persist the installer marker when this installer installed the dsh CLI.
        if (installedByInstaller)
        {
            try
            {
                Directory.CreateDirectory(DshHomePath);
                File.WriteAllText(InstallerMarkerPath, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), Utf8NoBom);
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not write DeepSeek Harness install marker: {ex.Message}");
            }
        }

        // 7. Tell the user exactly where to edit the configuration manually.
        ConsoleUi.WriteInfo("DeepSeek Harness manual configuration paths:");
        ConsoleUi.WriteKeyValue("Config file", patchPath);
        ConsoleUi.WriteKeyValue("Credentials file", CredentialsFilePath);
        ConsoleUi.WriteKeyValue("Skills folder", SkillsDirectoryPath);
        ConsoleUi.WriteKeyValue(
            "Manual edit",
            "Edit providers.openrouter/models in the config file, or OPENROUTER_API_KEY in .credentials.yaml, then run 'dsh web'.");

        foreach (string warning in warnings)
        {
            ConsoleUi.WriteWarning(warning);
        }

        var details = new List<string>();
        if (failed)
        {
            details.Add("dsh CLI install failed");
        }
        else if (installedByInstaller)
        {
            details.Add("installed dsh via npm");
        }
        else if (updatedExisting)
        {
            details.Add("updated dsh via npm");
        }
        else
        {
            details.Add("dsh already present");
        }

        details.Add(credentialsWritten
            ? $"OpenRouter key stored ({ConsoleUi.MaskSecret(openRouterKey)})"
            : "OpenRouter key not written");
        if (mergeResult.ProviderAdded)
        {
            details.Add("OpenRouter provider configured");
        }
        else if (mergeResult.ExistingProviderPreserved)
        {
            details.Add("existing OpenRouter provider kept");
        }

        if (mergeResult.DefaultModelAdded)
        {
            details.Add($"default model set to {defaultModel}");
        }

        if (mergeResult.LspConfigured)
        {
            details.Add($"{detectedLspServers.Count} LSP server(s) configured");
        }
        else if (mergeResult.ExistingLspPreserved)
        {
            details.Add("existing LSP config kept");
        }

        details.Add($"{skillSummary.Mirrored} Claude skill(s) mirrored");

        string message = string.Join("; ", details) + ".";
        if (failed)
        {
            return new InstallStepResult(ComponentName, InstallStatus.Failed, message, patchPath);
        }

        InstallStatus status;
        if (installedByInstaller)
        {
            status = InstallStatus.Installed;
        }
        else if (updatedExisting)
        {
            status = InstallStatus.Updated;
        }
        else if (patchChanged || credentialsWritten || skillSummary.Mirrored > 0)
        {
            status = InstallStatus.Installed;
        }
        else
        {
            status = InstallStatus.AlreadyInstalled;
        }

        ConsoleUi.WriteSuccess($"DeepSeek Harness: {message}");
        return new InstallStepResult(ComponentName, status, message, patchPath);
    }

    /// <summary>
    /// Removes Claude skills/rules mirrored by this installer, the managed LSP configuration block,
    /// and the dsh npm package when this installer recorded installing it.
    /// </summary>
    public async Task<InstallStepResult> UninstallAsync(InstallerConfig config, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        string profile = string.IsNullOrWhiteSpace(config.DeepSeekHarnessProfile)
            ? DefaultValues.DeepSeekHarnessProfile
            : config.DeepSeekHarnessProfile.Trim();
        string patchPath = GetProfilePatchPath(profile);
        string package = string.IsNullOrWhiteSpace(config.DeepSeekHarnessPackage)
            ? DefaultValues.DeepSeekHarnessPackage
            : config.DeepSeekHarnessPackage.Trim();

        SyncManifest? manifest = LoadSyncManifest();
        bool hasManifest = manifest is not null && manifest.Entries.Count > 0;
        bool hasMarker = File.Exists(InstallerMarkerPath);
        string? patchText = File.Exists(patchPath) ? File.ReadAllText(patchPath, Encoding.UTF8) : null;
        bool hasManagedLsp = patchText is not null && DeepSeekConfigFiles.HasManagedLspBlock(patchText);

        if (!hasManifest && !hasMarker && !hasManagedLsp)
        {
            return new InstallStepResult(ComponentName + " uninstall", InstallStatus.Skipped, "No recorded DeepSeek Harness installation found.");
        }

        if (config.DryRun)
        {
            string dry =
                $"Would remove {manifest?.Entries.Count ?? 0} synced Claude skill/rule item(s), managed LSP config, and {(hasMarker ? "the dsh npm package" : "no dsh npm package")}.";
            ConsoleUi.WriteInfo("[DryRun] " + dry);
            return new InstallStepResult(ComponentName + " uninstall", InstallStatus.DryRun, dry);
        }

        int removed = 0;
        if (hasManifest)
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
                    ConsoleUi.WriteWarning($"Could not remove synced skill item '{entry.Path}': {ex.Message}");
                }
            }

            try { File.Delete(SyncManifestPath); } catch { }
        }

        if (hasManagedLsp && patchText is not null)
        {
            string cleaned = DeepSeekConfigFiles.RemoveManagedLspBlock(patchText);
            if (cleaned != patchText)
            {
                try
                {
                    WriteFileAtomic(patchPath, cleaned);
                    removed++;
                }
                catch (Exception ex)
                {
                    ConsoleUi.WriteWarning($"Could not update '{patchPath}': {ex.Message}");
                }
            }
        }

        if (hasMarker)
        {
            string? npm = FindNpm();
            if (npm is not null)
            {
                ProcessResult result = await _runner
                    .RunAsync(npm, ["uninstall", "-g", package], timeout: InstallTimeout, cancellationToken: ct)
                    .ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    removed++;
                    try { File.Delete(InstallerMarkerPath); } catch { }
                }
                else
                {
                    ConsoleUi.WriteWarning($"Could not uninstall {package} via npm (exit {result.ExitCode}).");
                }
            }
            else
            {
                ConsoleUi.WriteWarning($"npm not found; remove {package} manually (npm uninstall -g {package}).");
            }
        }

        string message = $"Removed {removed} recorded DeepSeek Harness item(s).";
        ConsoleUi.WriteSuccess(message);
        return new InstallStepResult(ComponentName + " uninstall", InstallStatus.Installed, message);
    }

    /// <summary>
    /// Checks Node.js semver output against the DeepSeek Harness <c>engines.node</c> range
    /// (<c>^24.22.3 || &gt;=26.13.1</c>).
    /// </summary>
    internal static bool IsNodeVersionSupportedByDsh(Version nodeVersion)
    {
        ArgumentNullException.ThrowIfNull(nodeVersion);
        if (nodeVersion.Major == 24)
        {
            return nodeVersion.Minor > 22 || (nodeVersion.Minor == 22 && nodeVersion.Build >= 3);
        }

        if (nodeVersion.Major >= 26)
        {
            return nodeVersion.Major > 26 ||
                   nodeVersion.Minor > 13 ||
                   (nodeVersion.Minor == 13 && nodeVersion.Build >= 1);
        }

        return false;
    }

    internal static Version? ParseNodeVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        Match match = NodeVersionRegex.Match(text);
        if (!match.Success)
        {
            return null;
        }

        return new Version(
            int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
    }

    private string? FindNode() => _runner.FindExecutable("node", NodeCandidatePaths);

    private string? FindNpm() => _runner.FindExecutable("npm", NpmCandidatePaths);

    private string? FindPnpm() => _runner.FindExecutable("pnpm", PnpmCandidatePaths);

    private async Task<Version?> TryQueryNodeVersionAsync(string nodePath, CancellationToken ct)
    {
        try
        {
            ProcessResult result = await _runner
                .RunAsync(nodePath, ["--version"], timeout: VersionTimeout, cancellationToken: ct)
                .ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                return null;
            }

            return ParseNodeVersion($"{result.StdOut} {result.StdErr}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> TryQueryDshVersionAsync(string dshPath, CancellationToken ct)
    {
        try
        {
            ProcessResult result = await _runner
                .RunAsync(dshPath, ["--version"], timeout: VersionTimeout, cancellationToken: ct)
                .ConfigureAwait(false);
            string combined = $"{result.StdOut} {result.StdErr}";
            Match match = SemVerRegex.Match(combined);
            if (match.Success)
            {
                return match.Groups[1].Value;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Fall back to reading the installed package manifest below.
        }

        return TryReadInstalledDshVersionFromDisk();
    }

    private string? TryReadInstalledDshVersionFromDisk()
    {
        var candidates = new List<string>
        {
            Path.Combine(NpmGlobalBinDirectory, "node_modules", "@deepseek-ai", "dsh", "package.json")
        };

        string? resolved = ResolveDshExecutable();
        if (!string.IsNullOrWhiteSpace(resolved))
        {
            string? binDir = Path.GetDirectoryName(resolved);
            if (!string.IsNullOrWhiteSpace(binDir))
            {
                candidates.Add(Path.Combine(binDir, "node_modules", "@deepseek-ai", "dsh", "package.json"));
            }
        }

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(candidate, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("version", out JsonElement versionEl) &&
                    versionEl.ValueKind == JsonValueKind.String)
                {
                    return versionEl.GetString();
                }
            }
            catch
            {
                // Try the next candidate.
            }
        }

        return null;
    }

    private bool AreLspPackagesInstalled(string profileDirectory, string runtimeVersion)
    {
        string packageJsonPath = Path.Combine(profileDirectory, "package.json");
        if (!File.Exists(packageJsonPath))
        {
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(packageJsonPath, Encoding.UTF8));
            if (!doc.RootElement.TryGetProperty("dependencies", out JsonElement dependencies) ||
                dependencies.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (string packageName in LspPackageNames)
            {
                if (!dependencies.TryGetProperty(packageName, out JsonElement installedVersion) ||
                    installedVersion.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                string? value = installedVersion.GetString();
                if (string.IsNullOrWhiteSpace(value) ||
                    !value.Trim().TrimStart('^', '~').Equals(runtimeVersion, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> EnsureLspPluginsAsync(
        string dshPath,
        string profile,
        string profileDirectory,
        List<string> warnings,
        CancellationToken ct)
    {
        string? runtimeVersion = await TryQueryDshVersionAsync(dshPath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(runtimeVersion))
        {
            warnings.Add(
                "Could not determine the DeepSeek Harness runtime version; skipped automatic LSP plugin package installation. " +
                "Install @deepseek-ai/dsh-lsp, @deepseek-ai/dsh-lsp-stdio, and @deepseek-ai/dsh-tool-lsp with 'dsh plugin --profile " +
                $"{profile} add ...' and re-run.");
            return false;
        }

        if (AreLspPackagesInstalled(profileDirectory, runtimeVersion))
        {
            return true;
        }

        string? pnpm = FindPnpm();
        if (pnpm is null)
        {
            string? npm = FindNpm();
            if (npm is not null)
            {
                ConsoleUi.WriteInfo("pnpm was not found; installing pnpm globally for DeepSeek Harness plugin management...");
                ProcessResult pnpmInstall = await _runner
                    .RunAsync(npm, ["install", "-g", "pnpm"], timeout: InstallTimeout, cancellationToken: ct)
                    .ConfigureAwait(false);
                if (pnpmInstall.IsSuccess)
                {
                    EnsureNpmGlobalBinOnPath();
                    RefreshPathIfAllowed();
                    pnpm = FindPnpm();
                }
                else
                {
                    warnings.Add($"Failed to install pnpm (exit {pnpmInstall.ExitCode}); cannot add DeepSeek Harness LSP plugin packages.");
                }
            }
        }

        if (pnpm is null)
        {
            warnings.Add(
                "pnpm is required by 'dsh plugin'; install pnpm (npm install -g pnpm) and re-run to configure LSP plugins.");
            return false;
        }

        var args = new List<string> { "plugin", "--profile", profile, "add" };
        args.AddRange(LspPackageNames.Select(name => $"{name}@{runtimeVersion}"));

        ConsoleUi.WriteInfo($"Installing DeepSeek Harness LSP plugin packages ({runtimeVersion})...");
        ProcessResult result = await _runner
            .RunAsync(dshPath, args, timeout: InstallTimeout, cancellationToken: ct)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            warnings.Add($"Failed to install DeepSeek Harness LSP plugin packages (exit {result.ExitCode}){SummarizeFailure(result)}.");
            return false;
        }

        ConsoleUi.WriteSuccess("Installed DeepSeek Harness LSP plugin packages.");
        return true;
    }

    private IReadOnlyList<DeepSeekLspServerConfig> DetectLspServers()
    {
        var detected = new List<DeepSeekLspServerConfig>();
        foreach (LspDefinition definition in LspDefinitions)
        {
            string? found = _runner.FindExecutable(definition.Command, definition.CandidatePaths);
            if (found is null)
            {
                continue;
            }

            detected.Add(new DeepSeekLspServerConfig(
                Id: definition.Id,
                Command: definition.Command,
                Args: definition.Args,
                ExtensionToLanguage: definition.Extensions
                    .Select(static pair => new KeyValuePair<string, string>(pair.Extension, pair.LanguageId))
                    .ToList()));
        }

        return detected;
    }

    private static List<string> BuildModelList(InstallerConfig config)
    {
        var models = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? candidate in new[]
                 {
                     config.DefaultOpusModel,
                     config.DefaultSonnetModel,
                     config.DefaultHaikuModel,
                     config.SubagentModel
                 })
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            string trimmed = candidate.Trim();
            if (seen.Add(trimmed))
            {
                models.Add(trimmed);
            }
        }

        if (models.Count == 0)
        {
            models.Add(DefaultValues.DefaultSonnetModel);
        }

        return models;
    }

    private static bool HasExplicitVersionSpec(string package)
    {
        int atIndex = package.IndexOf('@', startIndex: 1);
        return atIndex > 0;
    }

    private void EnsureNpmGlobalBinOnPath()
    {
        if (!_allowSystemWrites)
        {
            return;
        }

        if (Directory.Exists(NpmGlobalBinDirectory))
        {
            try
            {
                PathRefresher.EnsureUserPathContains(NpmGlobalBinDirectory, dryRun: false);
            }
            catch
            {
                // Best-effort PATH update.
            }
        }
    }

    private void RefreshPathIfAllowed()
    {
        if (!_allowSystemWrites)
        {
            return;
        }

        try
        {
            PathRefresher.RefreshProcessPath();
        }
        catch
        {
            // Ignore registry access failures in sandboxed/headless sessions.
        }
    }

    private List<PlannedSkill> PlanSkills(List<string> warnings)
    {
        var planned = new List<PlannedSkill>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string claudeDirectory = Path.Combine(UserProfilePath, ".claude");
        string claudeSkillsDirectory = Path.Combine(claudeDirectory, "skills");
        string claudePluginsDirectory = Path.Combine(claudeDirectory, "plugins");
        string claudeRulesDirectory = Path.Combine(claudeDirectory, "rules");

        if (Directory.Exists(claudeSkillsDirectory))
        {
            foreach (string skillDirectory in Directory.GetDirectories(claudeSkillsDirectory).OrderBy(static d => d, StringComparer.OrdinalIgnoreCase))
            {
                string skillFile = Path.Combine(skillDirectory, "SKILL.md");
                if (File.Exists(skillFile))
                {
                    TryAddSkillDirectory(skillDirectory, skillFile, planned, usedNames, warnings);
                }
            }

            foreach (string flatSkill in Directory.GetFiles(claudeSkillsDirectory, "*.md", SearchOption.TopDirectoryOnly).OrderBy(static f => f, StringComparer.OrdinalIgnoreCase))
            {
                TryAddFlatSkillFile(flatSkill, planned, usedNames, warnings);
            }
        }

        if (Directory.Exists(claudePluginsDirectory))
        {
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    MatchCasing = MatchCasing.CaseInsensitive
                };

                foreach (string skillFile in Directory.EnumerateFiles(claudePluginsDirectory, "SKILL.md", options))
                {
                    string? skillDirectory = Path.GetDirectoryName(skillFile);
                    if (string.IsNullOrWhiteSpace(skillDirectory))
                    {
                        continue;
                    }

                    TryAddSkillDirectory(skillDirectory, skillFile, planned, usedNames, warnings);
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not scan Claude plugin skills under '{claudePluginsDirectory}': {ex.Message}");
            }
        }

        var ruleFiles = new List<string>();
        if (Directory.Exists(claudeRulesDirectory))
        {
            ruleFiles.AddRange(Directory.GetFiles(claudeRulesDirectory, "*.md", SearchOption.TopDirectoryOnly)
                .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase));
        }

        if (ruleFiles.Count > 0)
        {
            foreach (string ruleFile in ruleFiles)
            {
                TryAddRuleFile(ruleFile, planned, usedNames, warnings);
            }
        }
        else
        {
            AddFallbackRule(planned, usedNames, "context7", "Use the ctx7 CLI and Context7 to fetch current library documentation before answering.", RuleTemplates.Context7RuleMarkdown);
            AddFallbackRule(planned, usedNames, "gitlab-mr-waiting", "Actively poll GitLab MR and pipeline status instead of waiting passively.", RuleTemplates.GitLabMrWaitingRuleMarkdown);
            AddFallbackRule(planned, usedNames, "web-search", "Use the bdata CLI for web search and scraping instead of built-in WebSearch.", RuleTemplates.WebSearchRuleMarkdown);
            AddFallbackRule(planned, usedNames, "model-routing", "Route design/graphics tasks to Opus and all other coding work to Sonnet.", RuleTemplates.ModelRoutingRuleMarkdown);
        }

        if (!usedNames.Contains("find-docs"))
        {
            string target = Path.Combine(SkillsDirectoryPath, "find-docs.md");
            planned.Add(new PlannedSkill("file", target, SourcePath: null, Content: RuleTemplates.FindDocsSkillMarkdown));
            usedNames.Add("find-docs");
        }

        return planned;
    }

    private void TryAddSkillDirectory(
        string skillDirectory,
        string skillFile,
        List<PlannedSkill> planned,
        HashSet<string> usedNames,
        List<string> warnings)
    {
        (string? frontmatterName, bool hasDescription) = ReadSkillFrontmatter(skillFile);
        string name = !string.IsNullOrWhiteSpace(frontmatterName)
            ? frontmatterName.Trim()
            : Path.GetFileName(skillDirectory);

        if (!KebabCaseRegex.IsMatch(name))
        {
            warnings.Add($"Skipped Claude skill '{skillDirectory}': invalid kebab-case name '{name}'.");
            return;
        }

        if (!hasDescription)
        {
            warnings.Add($"Skipped Claude skill '{skillFile}': missing description in YAML frontmatter.");
            return;
        }

        if (!usedNames.Add(name))
        {
            return;
        }

        planned.Add(new PlannedSkill(
            Kind: "directory",
            TargetPath: Path.Combine(SkillsDirectoryPath, name),
            SourcePath: skillDirectory,
            Content: null));
    }

    private void TryAddFlatSkillFile(
        string skillFile,
        List<PlannedSkill> planned,
        HashSet<string> usedNames,
        List<string> warnings)
    {
        (string? frontmatterName, bool hasDescription) = ReadSkillFrontmatter(skillFile);
        string name = !string.IsNullOrWhiteSpace(frontmatterName)
            ? frontmatterName.Trim()
            : Path.GetFileNameWithoutExtension(skillFile);

        if (!KebabCaseRegex.IsMatch(name))
        {
            warnings.Add($"Skipped Claude skill file '{skillFile}': invalid kebab-case name '{name}'.");
            return;
        }

        if (!hasDescription)
        {
            warnings.Add($"Skipped Claude skill file '{skillFile}': missing description in YAML frontmatter.");
            return;
        }

        if (!usedNames.Add(name))
        {
            return;
        }

        planned.Add(new PlannedSkill(
            Kind: "file",
            TargetPath: Path.Combine(SkillsDirectoryPath, name + ".md"),
            SourcePath: skillFile,
            Content: null));
    }

    private void TryAddRuleFile(
        string ruleFile,
        List<PlannedSkill> planned,
        HashSet<string> usedNames,
        List<string> warnings)
    {
        string content;
        try
        {
            content = File.ReadAllText(ruleFile, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not read Claude rule '{ruleFile}': {ex.Message}");
            return;
        }

        string fallbackName = Path.GetFileNameWithoutExtension(ruleFile).ToLowerInvariant();
        string? converted = BuildRuleSkillContent(content, fallbackName, out string skillName);
        if (converted is null || !KebabCaseRegex.IsMatch(skillName))
        {
            warnings.Add($"Skipped Claude rule '{ruleFile}': invalid kebab-case name '{skillName}'.");
            return;
        }

        if (!usedNames.Add(skillName))
        {
            return;
        }

        planned.Add(new PlannedSkill(
            Kind: "file",
            TargetPath: Path.Combine(SkillsDirectoryPath, skillName + ".md"),
            SourcePath: null,
            Content: converted));
    }

    private void AddFallbackRule(
        List<PlannedSkill> planned,
        HashSet<string> usedNames,
        string name,
        string description,
        string body)
    {
        if (!usedNames.Add(name))
        {
            return;
        }

        string content = $"---\nname: {DeepSeekConfigFiles.YamlScalar(name)}\ndescription: {DeepSeekConfigFiles.YamlScalar(description)}\n---\n\n{body.Trim()}\n";
        planned.Add(new PlannedSkill(
            Kind: "file",
            TargetPath: Path.Combine(SkillsDirectoryPath, name + ".md"),
            SourcePath: null,
            Content: content));
    }

    private static string? BuildRuleSkillContent(string ruleContent, string fallbackName, out string skillName)
    {
        string normalized = DeepSeekConfigFiles.NormalizeLineEndings(ruleContent);
        skillName = fallbackName;

        if (normalized.TrimStart().StartsWith("---", StringComparison.Ordinal))
        {
            (string? frontmatterName, bool hasDescription) = ReadSkillFrontmatterContent(normalized);
            if (!string.IsNullOrWhiteSpace(frontmatterName))
            {
                skillName = frontmatterName.Trim();
            }

            if (hasDescription && !string.IsNullOrWhiteSpace(frontmatterName))
            {
                return normalized.TrimEnd() + "\n";
            }
        }

        string description = DeriveDescription(normalized, skillName);
        string body = normalized.TrimStart();
        return $"---\nname: {DeepSeekConfigFiles.YamlScalar(skillName)}\ndescription: {DeepSeekConfigFiles.YamlScalar(description)}\n---\n\n{body.TrimEnd()}\n";
    }

    private static string DeriveDescription(string content, string fallbackName)
    {
        foreach (string rawLine in NormalizeLines(content))
        {
            string line = rawLine.Trim().TrimStart('#', '-', '*').Trim();
            if (line.Length == 0 || line.StartsWith("---"))
            {
                continue;
            }

            if (line.Length > 140)
            {
                line = line[..140].TrimEnd() + "...";
            }

            return line;
        }

        return $"Claude Code rule: {fallbackName}";
    }

    private static IEnumerable<string> NormalizeLines(string text) =>
        DeepSeekConfigFiles.NormalizeLineEndings(text).Split('\n');

    private static (string? Name, bool HasDescription) ReadSkillFrontmatter(string path)
    {
        try
        {
            string content = File.ReadAllText(path, Encoding.UTF8);
            return ReadSkillFrontmatterContent(content);
        }
        catch
        {
            return (null, false);
        }
    }

    private static (string? Name, bool HasDescription) ReadSkillFrontmatterContent(string content)
    {
        string[] lines = DeepSeekConfigFiles.NormalizeLineEndings(content).Split('\n');
        if (lines.Length == 0 || lines[0].Trim() != "---")
        {
            return (null, false);
        }

        string? name = null;
        bool hasDescription = false;
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Trim() == "---")
            {
                break;
            }

            Match nameMatch = Regex.Match(line, @"^name\s*:\s*(.+?)\s*$");
            if (nameMatch.Success)
            {
                string raw = nameMatch.Groups[1].Value.Trim().Trim('\'', '"');
                if (!string.IsNullOrWhiteSpace(raw) && !raw.StartsWith('>') && !raw.StartsWith('|'))
                {
                    name = raw;
                }
            }

            if (Regex.IsMatch(line, @"^description\s*:\s*\S+"))
            {
                hasDescription = true;
            }
        }

        return (name, hasDescription);
    }

    private SkillSyncSummary ApplySkillSync(IReadOnlyList<PlannedSkill> planned, List<string> warnings)
    {
        var syncWarnings = new List<string>();
        if (planned.Count == 0)
        {
            return new SkillSyncSummary(0, 0, syncWarnings);
        }

        Directory.CreateDirectory(SkillsDirectoryPath);
        SyncManifest manifest = LoadSyncManifest() ?? new SyncManifest();
        var recorded = new HashSet<string>(
            manifest.Entries.Select(static entry => entry.Path),
            StringComparer.OrdinalIgnoreCase);

        int mirrored = 0;
        int skipped = 0;

        foreach (PlannedSkill skill in planned)
        {
            bool targetExists = skill.Kind == "directory"
                ? Directory.Exists(skill.TargetPath)
                : File.Exists(skill.TargetPath);
            bool wasRecorded = recorded.Contains(skill.TargetPath);

            if (targetExists && !wasRecorded)
            {
                skipped++;
                continue;
            }

            try
            {
                if (targetExists)
                {
                    if (Directory.Exists(skill.TargetPath))
                    {
                        Directory.Delete(skill.TargetPath, recursive: true);
                    }
                    else if (File.Exists(skill.TargetPath))
                    {
                        File.Delete(skill.TargetPath);
                    }
                }

                if (skill.Kind == "directory" && !string.IsNullOrWhiteSpace(skill.SourcePath))
                {
                    CopyDirectory(skill.SourcePath, skill.TargetPath);
                }
                else if (!string.IsNullOrWhiteSpace(skill.SourcePath))
                {
                    string? parent = Path.GetDirectoryName(skill.TargetPath);
                    if (!string.IsNullOrWhiteSpace(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    File.Copy(skill.SourcePath, skill.TargetPath, overwrite: true);
                }
                else
                {
                    string? parent = Path.GetDirectoryName(skill.TargetPath);
                    if (!string.IsNullOrWhiteSpace(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    File.WriteAllText(skill.TargetPath, skill.Content ?? string.Empty, Utf8NoBom);
                }

                if (!wasRecorded)
                {
                    manifest.Entries.Add(new SyncEntry { Kind = skill.Kind, Path = skill.TargetPath });
                    recorded.Add(skill.TargetPath);
                }

                mirrored++;
            }
            catch (Exception ex)
            {
                syncWarnings.Add($"Could not mirror skill '{skill.TargetPath}': {ex.Message}");
            }
        }

        SaveSyncManifest(manifest);
        warnings.AddRange(syncWarnings);
        return new SkillSyncSummary(mirrored, skipped, syncWarnings);
    }

    private void BackupProfilePatch(string patchPath)
    {
        if (!File.Exists(patchPath))
        {
            return;
        }

        Directory.CreateDirectory(BackupsDirectoryPath);
        string timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string backupPath = Path.Combine(BackupsDirectoryPath, $"cordis.patch.yml.{timestamp}.bak");
        int suffix = 1;
        while (File.Exists(backupPath))
        {
            backupPath = Path.Combine(BackupsDirectoryPath, $"cordis.patch.yml.{timestamp}-{suffix}.bak");
            suffix++;
        }

        File.Copy(patchPath, backupPath, overwrite: true);
    }

    private SyncManifest? LoadSyncManifest()
    {
        if (!File.Exists(SyncManifestPath))
        {
            return null;
        }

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
        Directory.CreateDirectory(DshHomePath);
        File.WriteAllText(
            SyncManifestPath,
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }),
            Utf8NoBom);
    }

    private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        foreach (string file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(sourceDirectory, file);
            string[] segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
            if (segments.Any(static segment =>
                    segment.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                    segment.Equals("node_modules", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string target = Path.Combine(destinationDirectory, relative);
            string? parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Copy(file, target, overwrite: true);
        }
    }

    private static void WriteFileAtomic(string targetPath, string content)
    {
        string? parentDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore temp cleanup failure.
            }

            File.WriteAllText(targetPath, content, Utf8NoBom);
        }
    }

    private static string SummarizeFailure(ProcessResult result)
    {
        string raw = !string.IsNullOrWhiteSpace(result.StdErr) ? result.StdErr : result.StdOut;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string? firstLine = raw
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();

        return string.IsNullOrWhiteSpace(firstLine) ? string.Empty : $": {firstLine}";
    }
}
