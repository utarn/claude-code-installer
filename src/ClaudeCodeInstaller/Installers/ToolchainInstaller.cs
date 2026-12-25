using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Installers;

/// <summary>
/// Installs the extended developer toolchain (language toolchains, global npm/Python packages,
/// CLI/document tools, browser/LSP runtimes, PostgreSQL and pgAdmin) using static commands.
/// Any component that already exists is left untouched; missing components receive the latest
/// stable release from winget, npm, pip, or the vendor's official download endpoint.
/// </summary>
public sealed class ToolchainInstaller
{
    public const string DefaultRootPath = @"C:\holyclauder";

    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan PackageManagerTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(60);

    private readonly IProcessRunner _runner;
    private readonly HttpClient _httpClient;
    private readonly WingetHelper _wingetHelper;
    private readonly string _rootPath;
    private readonly bool _allowSystemWrites;

    public ToolchainInstaller(
        IProcessRunner processRunner,
        HttpClient? httpClient = null,
        string? rootPath = null,
        bool allowSystemWrites = true)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _runner = processRunner;
        _httpClient = httpClient ?? CreateDefaultHttpClient();
        _wingetHelper = new WingetHelper(processRunner);
        _rootPath = string.IsNullOrWhiteSpace(rootPath) ? DefaultRootPath : rootPath.Trim();
        _allowSystemWrites = allowSystemWrites;
    }

    public string RootPath => _rootPath;

    private string StateFilePath => Path.Combine(_rootPath, "install-state.json");

    private static readonly JsonSerializerOptions StateJsonOptions = new() { WriteIndented = true };

    private static readonly (string Name, string Id, string Command, string[]? Paths)[] CliWingetSpecs =
    [
        ("ripgrep", "BurntSushi.ripgrep.MSVC", "rg", null),
        ("fd", "sharkdp.fd", "fd", null),
        ("bat", "sharkdp.bat", "bat", null),
        ("fzf", "junegunn.fzf", "fzf", null),
        ("jq", "jqlang.jq", "jq", null),
        ("tree", "GnuWin32.Tree", "tree", null),
        ("shellcheck", "koalaman.shellcheck", "shellcheck", null),
        ("7-Zip", "7zip.7zip", "7z", [@"C:\Program Files\7-Zip\7z.exe"]),
        ("SQLite CLI", "SQLite.SQLite", "sqlite3", null),
        ("Poppler", "oschwartz10612.Poppler", "pdftotext", null),
        ("QPDF", "QPDF.QPDF", "qpdf", null),
        ("mutool", "ArtifexSoftware.mutool", "mutool", null),
        ("GnuPG", "GnuPG.Gpg4win", "gpg", null),
        ("Sysinternals Suite", "Microsoft.Sysinternals.Suite", "", [@"C:\Program Files\SysinternalsSuite"])
    ];

    private enum Outcome { Existing, Installed, DryRun, Skipped, Failed }

    private sealed class InstallRecord
    {
        public string Kind { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
    }

    private sealed class InstallState
    {
        public List<InstallRecord> Components { get; set; } = [];
    }

    private sealed class Section
    {
        public Section(string name) => Name = name;
        public string Name { get; }
        public int Installed { get; private set; }
        public int Existing { get; private set; }
        public int Skipped { get; private set; }
        public int Planned { get; private set; }
        public int Failed { get; private set; }
        public List<string> FailureMessages { get; } = [];

        public void Record(Outcome outcome)
        {
            switch (outcome)
            {
                case Outcome.Installed: Installed++; break;
                case Outcome.Existing: Existing++; break;
                case Outcome.Skipped: Skipped++; break;
                case Outcome.DryRun: Planned++; break;
                case Outcome.Failed: Failed++; break;
            }
        }

        public InstallStepResult ToResult(bool dryRun)
        {
            var parts = new List<string>();
            if (Installed > 0) parts.Add($"installed {Installed}");
            if (Existing > 0) parts.Add($"already present {Existing}");
            if (Planned > 0) parts.Add($"planned {Planned}");
            if (Skipped > 0) parts.Add($"skipped {Skipped}");
            if (Failed > 0) parts.Add($"failed {Failed}");
            string message = parts.Count == 0 ? "Nothing to do." : string.Join(", ", parts) + ".";
            if (FailureMessages.Count > 0)
            {
                message += " " + string.Join(" ", FailureMessages.Take(3));
            }

            if (dryRun)
            {
                return new InstallStepResult(Name, InstallStatus.DryRun, message);
            }

            InstallStatus status;
            if (Failed > 0) status = InstallStatus.Failed;
            else if (Installed > 0) status = InstallStatus.Installed;
            else if (Existing > 0 || Skipped > 0) status = InstallStatus.AlreadyInstalled;
            else status = InstallStatus.Skipped;
            return new InstallStepResult(Name, status, message);
        }
    }

    /// <summary>
    /// Installs all extended toolchain sections, skipping existing components.
    /// </summary>
    public async Task<IReadOnlyList<InstallStepResult>> InstallAllAsync(
        InstallerConfig config,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var results = new List<InstallStepResult>();

        if (config.SkipPrereqs)
        {
            results.Add(new InstallStepResult("Extended toolchain", InstallStatus.Skipped, "Skipped (--skip-prereqs)."));
            return results;
        }

        if (!config.InstallExtendedToolchain)
        {
            results.Add(new InstallStepResult("Extended toolchain", InstallStatus.Skipped, "Skipped by configuration (InstallExtendedToolchain=false)."));
            return results;
        }

        var foundation = new Section("Foundation & language toolchains");
        await InstallFoundationAsync(foundation, config, ct).ConfigureAwait(false);
        results.Add(foundation.ToResult(config.DryRun));

        var packages = new Section("npm & Python global packages");
        await InstallNpmAndPythonPackagesAsync(packages, config, ct).ConfigureAwait(false);
        results.Add(packages.ToResult(config.DryRun));

        var cliTools = new Section("Developer CLI & document tools");
        await InstallCliToolsAsync(cliTools, config, ct).ConfigureAwait(false);
        results.Add(cliTools.ToResult(config.DryRun));

        var lsp = new Section("Browser & LSP runtimes");
        await InstallBrowserAndLspAsync(lsp, config, ct).ConfigureAwait(false);
        results.Add(lsp.ToResult(config.DryRun));

        var database = new Section("PostgreSQL & pgAdmin");
        await InstallDatabaseAsync(database, config, ct).ConfigureAwait(false);
        results.Add(database.ToResult(config.DryRun));

        return results;
    }

    /// <summary>
    /// Installs a single matching winget-backed extended tool (used for targeted smoke tests)
    /// and records it in the install state manifest.
    /// </summary>
    public async Task<IReadOnlyList<InstallStepResult>> InstallOnlyAsync(
        string match,
        InstallerConfig config,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(match);
        ArgumentNullException.ThrowIfNull(config);

        (string Name, string Id, string Command, string[]? Paths)? found = null;
        foreach (var spec in CliWingetSpecs)
        {
            if (spec.Name.Contains(match, StringComparison.OrdinalIgnoreCase) ||
                spec.Id.Contains(match, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(spec.Command) &&
                 spec.Command.Contains(match, StringComparison.OrdinalIgnoreCase)))
            {
                found = spec;
                break;
            }
        }

        if (found is null)
        {
            return [new InstallStepResult("Extended toolchain", InstallStatus.Failed, $"No extended tool matches '{match}'.")];
        }

        var section = new Section(found.Value.Name);
        Outcome outcome = await EnsureWingetToolAsync(
            found.Value.Name,
            found.Value.Id,
            string.IsNullOrWhiteSpace(found.Value.Command) ? null : found.Value.Command,
            found.Value.Paths,
            null,
            config,
            ct).ConfigureAwait(false);
        section.Record(outcome);
        return [section.ToResult(config.DryRun)];
    }

    /// <summary>
    /// Removes components recorded in <c>install-state.json</c>, leaving pre-existing tools untouched.
    /// </summary>
    public async Task<IReadOnlyList<InstallStepResult>> UninstallAllAsync(
        InstallerConfig config,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        InstallState? state = LoadState();
        if (state is null || state.Components.Count == 0)
        {
            return [new InstallStepResult("Extended toolchain uninstall", InstallStatus.Skipped, "No recorded installed components found.")];
        }

        int uninstalled = 0;
        int planned = 0;
        var failures = new List<string>();

        foreach (InstallRecord record in state.Components.AsEnumerable().Reverse())
        {
            ct.ThrowIfCancellationRequested();
            if (config.DryRun)
            {
                ConsoleUi.WriteInfo($"[DryRun] Would uninstall recorded component: {record.Kind} {record.Target} ({record.Name}).");
                planned++;
                continue;
            }

            bool ok = await UninstallRecordAsync(record, ct).ConfigureAwait(false);
            if (ok) uninstalled++;
            else failures.Add($"{record.Name} ({record.Kind}:{record.Target})");
        }

        if (!config.DryRun)
        {
            try
            {
                if (File.Exists(StateFilePath)) File.Delete(StateFilePath);
            }
            catch (Exception ex)
            {
                failures.Add("state file cleanup: " + ex.Message);
            }
        }

        string message = config.DryRun
            ? $"[DryRun] Would uninstall {planned} recorded component(s)."
            : $"Uninstalled {uninstalled} component(s)" + (failures.Count > 0 ? $", {failures.Count} failed." : ".");

        InstallStatus status = config.DryRun
            ? InstallStatus.DryRun
            : failures.Count > 0
                ? InstallStatus.Failed
                : uninstalled > 0 ? InstallStatus.Installed : InstallStatus.AlreadyInstalled;

        return [new InstallStepResult("Extended toolchain uninstall", status, message)];
    }

    private async Task<bool> UninstallRecordAsync(InstallRecord record, CancellationToken ct)
    {
        switch (record.Kind.ToLowerInvariant())
        {
            case "winget":
            {
                InstallStepResult result = await _wingetHelper.UninstallAsync(record.Target, record.Name, dryRun: false, ct).ConfigureAwait(false);
                return result.IsSuccess;
            }
            case "npm":
            {
                string? npm = FindNpm();
                if (npm is null) return false;
                ProcessResult result = await _runner.RunAsync(npm, ["uninstall", "-g", record.Target], timeout: PackageManagerTimeout, cancellationToken: ct).ConfigureAwait(false);
                return result.IsSuccess;
            }
            case "pip":
            {
                string? python = FindPython();
                if (python is null) return false;
                ProcessResult result = await _runner.RunAsync(python, ["-m", "pip", "uninstall", "-y", record.Target], timeout: PackageManagerTimeout, cancellationToken: ct).ConfigureAwait(false);
                return result.IsSuccess;
            }
            case "pacman":
            {
                string? pacman = _runner.FindExecutable("pacman", [@"C:\msys64\usr\bin\pacman.exe"]);
                if (pacman is null) return false;
                ProcessResult result = await _runner.RunAsync(pacman, ["-R", "--noconfirm", record.Target], timeout: PackageManagerTimeout, cancellationToken: ct).ConfigureAwait(false);
                return result.IsSuccess;
            }
            case "gem":
            {
                string? gem = _runner.FindExecutable("gem", [@"C:\Ruby40-x64\bin\gem.cmd"]);
                if (gem is null) return false;
                ProcessResult result = await _runner.RunAsync(gem, ["uninstall", "-y", record.Target], timeout: PackageManagerTimeout, cancellationToken: ct).ConfigureAwait(false);
                return result.IsSuccess;
            }
            case "directory":
            {
                if (!Directory.Exists(record.Target)) return true;
                Directory.Delete(record.Target, recursive: true);
                return true;
            }
            case "file":
            {
                if (File.Exists(record.Target)) File.Delete(record.Target);
                return true;
            }
            case "env":
            {
                Environment.SetEnvironmentVariable(record.Target, null, EnvironmentVariableTarget.User);
                return true;
            }
            case "postgres":
            {
                string uninstaller = Path.Combine(record.Target, "uninstall-postgresql.exe");
                if (!File.Exists(uninstaller)) return false;
                ProcessResult result = await _runner.RunAsync(uninstaller, ["--mode", "unattended"], timeout: InstallTimeout, cancellationToken: ct).ConfigureAwait(false);
                return result.IsSuccess;
            }
            default:
                return false;
        }
    }

    private InstallState? LoadState()
    {
        if (!File.Exists(StateFilePath)) return null;
        try
        {
            return JsonSerializer.Deserialize<InstallState>(File.ReadAllText(StateFilePath, Encoding.UTF8));
        }
        catch
        {
            return null;
        }
    }

    private void SaveState(InstallState state)
    {
        if (!_allowSystemWrites) return;
        Directory.CreateDirectory(_rootPath);
        File.WriteAllText(StateFilePath, JsonSerializer.Serialize(state, StateJsonOptions), new UTF8Encoding(false));
    }

    private void RecordInstalled(string kind, string target, string name)
    {
        if (!_allowSystemWrites) return;
        InstallState state = LoadState() ?? new InstallState();
        bool existsList = state.Components.Any(r =>
            string.Equals(r.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Target, target, StringComparison.OrdinalIgnoreCase));
        if (existsList) return;
        state.Components.Add(new InstallRecord { Kind = kind, Target = target, Name = name });
        SaveState(state);
    }

    // -------------------------------------------------------------------------
    // Block 1 - Foundation and language toolchains
    // -------------------------------------------------------------------------
    private async Task InstallFoundationAsync(Section section, InstallerConfig config, CancellationToken ct)
    {
        if (_allowSystemWrites && !config.DryRun)
        {
            foreach (string relative in new[] { "", "workspace", "data\\claude", "tools", "bin", "plugins", "share", "src", "reports" })
            {
                Directory.CreateDirectory(string.IsNullOrEmpty(relative) ? _rootPath : Path.Combine(_rootPath, relative));
            }
            EnsureLockHelperFile();
        }

        // Windows bootstrap components that were not already in SoftwareInstallerService.
        section.Record(await EnsureWingetToolAsync(
            "Visual C++ Redistributable x64", "Microsoft.VCRedist.2015+.x64",
            command: null, paths: null,
            checkFile: @"C:\Windows\System32\vcruntime140_1.dll",
            config, ct).ConfigureAwait(false));

        section.Record(await EnsureWingetToolAsync(
            "OpenSSH Client", "Microsoft.OpenSSH",
            command: "ssh", paths: [@"C:\Windows\System32\OpenSSH\ssh.exe"],
            checkFile: null, config, ct).ConfigureAwait(false));

        section.Record(await EnsureSourceRepoAsync(config, ct).ConfigureAwait(false));

        section.Record(await EnsureNpmGroupAsync(
            "TypeScript & tsx",
            [
                new NpmPackage("typescript", "tsc"),
                new NpmPackage("tsx", "tsx")
            ],
            legacyPeerDeps: false,
            config, ct).ConfigureAwait(false));

        section.Record(await EnsurePythonAsync(config, ct).ConfigureAwait(false));
        section.Record(await EnsureUvAsync(config, ct).ConfigureAwait(false));
        section.Record(await EnsureGoAsync(config, ct).ConfigureAwait(false));
        section.Record(await EnsureRustAsync(config, ct).ConfigureAwait(false));
        section.Record(await EnsureRustAnalyzerAsync(config, ct).ConfigureAwait(false));

        section.Record(await EnsureWingetToolAsync(
            "Visual Studio 2022 Build Tools (VCTools)", "Microsoft.VisualStudio.2022.BuildTools",
            command: null, paths: null,
            checkFile: @"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe",
            config, ct,
            extraArgs: ["--override", "--wait --quiet --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"]).ConfigureAwait(false));

        section.Record(await EnsureWingetToolAsync(
            "LLVM (clang/clangd/lld)", "LLVM.LLVM",
            command: "clang", paths: [@"C:\Program Files\LLVM\bin\clang.exe"],
            checkFile: null, config, ct).ConfigureAwait(false));

        section.Record(await EnsureWingetToolAsync(
            "CMake", "Kitware.CMake",
            command: "cmake", paths: [@"C:\Program Files\CMake\bin\cmake.exe"],
            checkFile: null, config, ct).ConfigureAwait(false));

        section.Record(await EnsureWingetToolAsync(
            "Ninja", "Ninja-build.Ninja",
            command: "ninja", paths: [@"C:\Program Files\Ninja\ninja.exe"],
            checkFile: null, config, ct).ConfigureAwait(false));

        section.Record(await EnsureMsys2Async(config, ct).ConfigureAwait(false));

        EnsureShim(Path.Combine(_rootPath, "bin", "python3.cmd"), "@ \"C:\\Program Files\\Python314\\python.exe\" %*", config.DryRun);
        EnsureShim(Path.Combine(_rootPath, "bin", "make.cmd"), "@ \"C:\\msys64\\ucrt64\\bin\\mingw32-make.exe\" %*", config.DryRun);

        ApplyPathEntries(config.DryRun,
            Path.Combine(_rootPath, "bin"),
            Path.Combine(_rootPath, "tools", "go", "bin"),
            Path.Combine(_rootPath, "tools", "cargo", "bin"),
            @"C:\Program Files\nodejs",
            @"C:\Program Files\Python314",
            @"C:\Program Files\Python314\Scripts",
            @"C:\Program Files\LLVM\bin",
            @"C:\msys64\ucrt64\bin",
            @"C:\msys64\usr\bin",
            @"%APPDATA%\npm",
            @"%USERPROFILE%\.local\bin");

        ApplyUserEnvironmentVariables(config.DryRun, new Dictionary<string, string>
        {
            ["NODE_OPTIONS"] = "--max-old-space-size=4096",
            ["CARGO_HOME"] = Path.Combine(_rootPath, "tools", "cargo"),
            ["RUSTUP_HOME"] = Path.Combine(_rootPath, "tools", "rustup"),
            ["GOBIN"] = Path.Combine(_rootPath, "bin"),
            ["HOLYCLAUDER_WORKSPACE_ROOT"] = Path.Combine(_rootPath, "workspace"),
            ["HOLYCLAUDER_PUBLISHED_PORTS"] = "3000,5173,5174,5175,4321,4322,4323,4173,4174,4175,8000,8001,8002",
            ["PKG_CONFIG_PATH"] = Path.Combine(_rootPath, "tools", "pkgconfig")
        });
    }

    private async Task<Outcome> EnsureSourceRepoAsync(InstallerConfig config, CancellationToken ct)
    {
        string srcDir = Path.Combine(_rootPath, "src");
        string gitDir = Path.Combine(srcDir, ".git");
        if (Directory.Exists(gitDir))
        {
            ConsoleUi.WriteSuccess($"Source repository already present ({srcDir}).");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] Would clone https://github.com/utarn/holyclauder.git (depth 1) to '{srcDir}'.");
            return Outcome.DryRun;
        }
        string? git = _runner.FindExecutable("git", [@"C:\Program Files\Git\cmd\git.exe"]);
        if (git is null)
        {
            ConsoleUi.WriteWarning("git not found; cannot clone source repository.");
            return Outcome.Failed;
        }
        ProcessResult result = await _runner.RunAsync(git, ["clone", "--depth", "1", "https://github.com/utarn/holyclauder.git", srcDir], timeout: InstallTimeout, cancellationToken: ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            ConsoleUi.WriteWarning($"git clone failed (exit {result.ExitCode}).");
            return Outcome.Failed;
        }
        ConsoleUi.WriteSuccess("Cloned source repository.");
        RecordInstalled("directory", srcDir, "Source repo");
        return Outcome.Installed;
    }

    private async Task<Outcome> EnsurePythonAsync(InstallerConfig config, CancellationToken ct)
    {
        return await EnsureWingetToolAsync(
            "Python", "Python.Python.3.14", "python", null, null, config, ct).ConfigureAwait(false);
    }

    private async Task<Outcome> EnsureUvAsync(InstallerConfig config, CancellationToken ct)
    {
        string? existing = _runner.FindExecutable("uv", [@"%APPDATA%\Python\Scripts\uv.exe", @"C:\Program Files\Python314\Scripts\uv.exe"]);
        if (existing is not null)
        {
            ConsoleUi.WriteSuccess($"uv already present ({existing}).");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo("[DryRun] Would install latest uv via 'python -m pip install --upgrade uv'.");
            return Outcome.DryRun;
        }
        string? python = FindPython();
        if (python is null)
        {
            ConsoleUi.WriteWarning("Python not found; cannot install uv.");
            return Outcome.Failed;
        }
        ProcessResult result = await _runner.RunAsync(python, ["-m", "pip", "install", "--no-warn-script-location", "--upgrade", "uv"], timeout: PackageManagerTimeout, cancellationToken: ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            ConsoleUi.WriteWarning($"uv install failed (exit {result.ExitCode}).");
            return Outcome.Failed;
        }
        ConsoleUi.WriteSuccess("Installed uv.");
        RecordInstalled("pip", "uv", "uv");
        return Outcome.Installed;
    }

    private async Task<Outcome> EnsureGoAsync(InstallerConfig config, CancellationToken ct)
    {
        string? existing = _runner.FindExecutable("go", [Path.Combine(_rootPath, "tools", "go", "bin", "go.exe"), @"C:\Program Files\Go\bin\go.exe"]);
        if (existing is not null)
        {
            ConsoleUi.WriteSuccess($"Go already present ({existing}).");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo("[DryRun] Would resolve latest Go from https://go.dev/dl/?mode=json, verify SHA-256, and extract to tools\\go.");
            return Outcome.DryRun;
        }
        try
        {
            string json = await GetStringAsync("https://go.dev/dl/?mode=json", ct).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            string? url = null;
            string? fileName = null;
            string? sha = null;
            string? version = null;
            foreach (JsonElement release in doc.RootElement.EnumerateArray())
            {
                if (!release.TryGetProperty("stable", out JsonElement stable) || stable.ValueKind != JsonValueKind.True) continue;
                foreach (JsonElement file in release.GetProperty("files").EnumerateArray())
                {
                    if (file.GetProperty("os").GetString() == "windows" &&
                        file.GetProperty("arch").GetString() == "amd64" &&
                        file.GetProperty("kind").GetString() == "archive")
                    {
                        fileName = file.GetProperty("filename").GetString();
                        sha = file.TryGetProperty("sha256", out JsonElement shaProp) ? shaProp.GetString() : null;
                        version = release.TryGetProperty("version", out JsonElement ver) ? ver.GetString() : null;
                        url = "https://go.dev/dl/" + fileName;
                        break;
                    }
                }
                if (url is not null) break;
            }
            if (url is null || fileName is null) throw new InvalidOperationException("No stable Go windows/amd64 archive found.");
            string zipPath = await DownloadAsync(url, fileName, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(sha))
            {
                string actual = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(zipPath, ct).ConfigureAwait(false))).ToLowerInvariant();
                if (!string.Equals(actual, sha, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"Go archive SHA-256 mismatch ({actual}).");
            }
            string toolsDir = Path.Combine(_rootPath, "tools");
            Directory.CreateDirectory(toolsDir);
            string staging = Path.Combine(Path.GetTempPath(), "ClaudeCodeInstaller", "go-extract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                ZipFile.ExtractToDirectory(zipPath, staging);
                string goSource = Path.Combine(staging, "go");
                string goTarget = Path.Combine(toolsDir, "go");
                if (Directory.Exists(goTarget)) Directory.Delete(goTarget, recursive: true);
                Directory.Move(goSource, goTarget);
            }
            finally
            {
                TryDeleteDirectory(staging);
            }
            ConsoleUi.WriteSuccess($"Installed Go {version}.");
            RecordInstalled("directory", Path.Combine(_rootPath, "tools", "go"), "Go");
            return Outcome.Installed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            ConsoleUi.WriteWarning($"Go install failed: {ex.Message}");
            return Outcome.Failed;
        }
    }

    private async Task<Outcome> EnsureRustAsync(InstallerConfig config, CancellationToken ct)
    {
        string? rustc = _runner.FindExecutable("rustc", [@"%USERPROFILE%\.cargo\bin\rustc.exe", Path.Combine(_rootPath, "tools", "cargo", "bin", "rustc.exe")]);
        if (rustc is not null)
        {
            ConsoleUi.WriteSuccess($"Rust already present ({rustc}).");
            return Outcome.Existing;
        }
        Outcome wingetOutcome = await EnsureWingetToolAsync("Rustup", "Rustlang.Rustup", "rustup", [@"%USERPROFILE%\.cargo\bin\rustup.exe"], null, config, ct).ConfigureAwait(false);
        if (wingetOutcome != Outcome.Installed)
        {
            return wingetOutcome;
        }
        string? rustup = _runner.FindExecutable("rustup", [@"%USERPROFILE%\.cargo\bin\rustup.exe"]);
        if (rustup is not null)
        {
            await _runner.RunAsync(rustup, ["default", "stable-x86_64-pc-windows-msvc"], timeout: InstallTimeout, cancellationToken: ct).ConfigureAwait(false);
        }
        return Outcome.Installed;
    }

    private async Task<Outcome> EnsureRustAnalyzerAsync(InstallerConfig config, CancellationToken ct)
    {
        string? existing = _runner.FindExecutable("rust-analyzer", [@"%USERPROFILE%\.cargo\bin\rust-analyzer.exe"]);
        if (existing is not null)
        {
            ConsoleUi.WriteSuccess($"rust-analyzer already present ({existing}).");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo("[DryRun] Would add rust-analyzer component via 'rustup component add rust-analyzer --toolchain stable-x86_64-pc-windows-msvc'.");
            return Outcome.DryRun;
        }
        string? rustup = _runner.FindExecutable("rustup", [@"%USERPROFILE%\.cargo\bin\rustup.exe"]);
        if (rustup is null)
        {
            ConsoleUi.WriteWarning("rustup not available; cannot add rust-analyzer.");
            return Outcome.Failed;
        }
        ProcessResult result = await _runner.RunAsync(rustup, ["component", "add", "rust-analyzer", "--toolchain", "stable-x86_64-pc-windows-msvc"], timeout: InstallTimeout, cancellationToken: ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            ConsoleUi.WriteWarning($"rust-analyzer component install failed (exit {result.ExitCode}).");
            return Outcome.Failed;
        }
        ConsoleUi.WriteSuccess("Added rust-analyzer component.");
        return Outcome.Installed;
    }

    private async Task<Outcome> EnsureMsys2Async(InstallerConfig config, CancellationToken ct)
    {
        string? pacman = _runner.FindExecutable("pacman", [@"C:\msys64\usr\bin\pacman.exe"]);
        if (pacman is null)
        {
            Outcome wingetOutcome = await EnsureWingetToolAsync("MSYS2", "MSYS2.MSYS2", "pacman", [@"C:\msys64\usr\bin\pacman.exe"], null, config, ct).ConfigureAwait(false);
            if (wingetOutcome == Outcome.Failed) return wingetOutcome;
            if (config.DryRun)
            {
                ConsoleUi.WriteInfo("[DryRun] Would install MSYS2 pacman packages: gcc, gdb, make, pkgconf, autoconf, automake, libtool.");
                return Outcome.DryRun;
            }
            pacman = _runner.FindExecutable("pacman", [@"C:\msys64\usr\bin\pacman.exe"]);
        }
        else
        {
            ConsoleUi.WriteSuccess($"MSYS2 already present ({pacman}).");
        }

        var needed = new List<string>();
        if (_runner.FindExecutable("gcc", [@"C:\msys64\ucrt64\bin\gcc.exe"]) is null) needed.Add("mingw-w64-ucrt-x86_64-gcc");
        if (_runner.FindExecutable("gdb", [@"C:\msys64\ucrt64\bin\gdb.exe"]) is null) needed.Add("mingw-w64-ucrt-x86_64-gdb");
        if (_runner.FindExecutable("make", [Path.Combine(_rootPath, "bin", "make.cmd"), @"C:\msys64\ucrt64\bin\mingw32-make.exe"]) is null) needed.Add("mingw-w64-ucrt-x86_64-make");
        if (_runner.FindExecutable("pkg-config", [@"C:\msys64\ucrt64\bin\pkg-config.exe", @"C:\msys64\usr\bin\pkg-config.exe"]) is null) needed.Add("mingw-w64-ucrt-x86_64-pkgconf");
        if (_runner.FindExecutable("autoconf", [@"C:\msys64\usr\bin\autoconf"]) is null)
        {
            needed.Add("autoconf");
            needed.Add("automake");
            needed.Add("libtool");
        }
        if (needed.Count == 0)
        {
            ConsoleUi.WriteSuccess("MSYS2 GNU toolchain already present.");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] Would run pacman -S --noconfirm --needed {string.Join(' ', needed)}");
            return Outcome.DryRun;
        }
        if (pacman is null)
        {
            ConsoleUi.WriteWarning("pacman not found; cannot install MSYS2 GNU toolchain.");
            return Outcome.Failed;
        }
        ProcessResult result = await _runner.RunAsync(pacman, ["-S", "--noconfirm", "--needed", .. needed.Distinct()], timeout: InstallTimeout, cancellationToken: ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            ConsoleUi.WriteWarning($"pacman install failed (exit {result.ExitCode}).");
            return Outcome.Failed;
        }
        ConsoleUi.WriteSuccess("Installed MSYS2 GNU toolchain.");
        foreach (string pkg in needed.Distinct())
        {
            RecordInstalled("pacman", pkg, pkg);
        }
        return Outcome.Installed;
    }

    // -------------------------------------------------------------------------
    // Block 2 - npm globals, Python packages
    // -------------------------------------------------------------------------
    private async Task InstallNpmAndPythonPackagesAsync(Section section, InstallerConfig config, CancellationToken ct)
    {
        section.Record(await EnsureNpmGroupAsync("npm core globals", [
            new("playwright", "playwright"), new("pnpm", "pnpm"), new("vite", "vite"), new("esbuild", "esbuild"),
            new("eslint", "eslint"), new("prettier", "prettier"), new("serve", "serve"), new("nodemon", "nodemon"),
            new("concurrently", "concurrently"), new("dotenv-cli", "dotenv")
        ], false, config, ct).ConfigureAwait(false));

        section.Record(await EnsureNpmGroupAsync("npm deployment/utility globals", [
            new("wrangler", "wrangler"), new("vercel", "vercel"), new("netlify-cli", "netlify"), new("pm2", "pm2"),
            new("prisma", "prisma"), new("drizzle-kit", "drizzle-kit"), new("eas-cli", "eas"), new("lighthouse", "lighthouse"),
            new("@lhci/cli", "lhci"), new("sharp-cli", "sharp"), new("json-server", "json-server"), new("http-server", "http-server")
        ], false, config, ct).ConfigureAwait(false));

        section.Record(await EnsureNpmGroupAsync("next-on-pages", [
            new("@cloudflare/next-on-pages", null, ModuleDirectory: "next-on-pages")
        ], true, config, ct).ConfigureAwait(false));

        section.Record(await EnsureNpmGroupAsync("Bright Data CLI", [
            new("@brightdata/cli", "bdata")
        ], false, config, ct).ConfigureAwait(false));

        section.Record(await EnsureNpmGroupAsync("npm LSP servers", [
            new("intelephense", "intelephense"), new("pyright", "pyright-langserver"),
            new("typescript-language-server", "typescript-language-server"), new("@shopify/cli", "shopify")
        ], false, config, ct).ConfigureAwait(false));

        section.Record(await EnsureNestedTypeScriptAsync(config, ct).ConfigureAwait(false));

        section.Record(await EnsurePipGroupAsync("Python core packages", [
            new("requests", "requests"), new("httpx", "httpx"), new("beautifulsoup4", "bs4"), new("lxml", "lxml"),
            new("Pillow", "PIL"), new("pandas", "pandas"), new("numpy", "numpy"), new("jinja2", "jinja2"),
            new("pyyaml", "yaml"), new("python-dotenv", "dotenv"), new("markdown", "markdown"), new("rich", "rich"),
            new("click", "click"), new("tqdm", "tqdm"), new("bandit", "bandit"), new("defusedxml", "defusedxml"),
            new("tree-sitter", "tree_sitter"), new("tree-sitter-language-pack", "tree_sitter_language_pack"),
            new("stevedore", "stevedore"), new("playwright", "playwright"), new("apprise", "apprise"),
            new("pytest", "pytest"), new("pytest-asyncio", "pytest_asyncio"), new("flake8", "flake8"),
            new("aiomqtt", "aiomqtt"), new("aiohttp", "aiohttp"), new("fastapi", "fastapi"), new("uvicorn", "uvicorn")
        ], config, ct).ConfigureAwait(false));

        section.Record(await EnsurePipGroupAsync("Python document packages", [
            new("pypdf", "pypdf"), new("PyPDF2", "PyPDF2"), new("pdfminer.six", "pdfminer"),
            new("openpyxl", "openpyxl"), new("python-docx", "docx"), new("xlrd", "xlrd"), new("olefile", "olefile"),
            new("XlsxWriter", "xlsxwriter"), new("odfpy", "odf"), new("msoffcrypto-tool", "msoffcrypto"),
            new("xlsx2csv", "xlsx2csv"), new("docx2txt", "docx2txt")
        ], config, ct).ConfigureAwait(false));
    }

    private sealed record NpmPackage(string Package, string? Command, string? ModuleDirectory = null);
    private sealed record PipPackage(string Package, string Module);

    private async Task<Outcome> EnsureNpmGroupAsync(
        string groupName,
        IReadOnlyList<NpmPackage> packages,
        bool legacyPeerDeps,
        InstallerConfig config,
        CancellationToken ct)
    {
        string? npm = FindNpm();
        var missing = new List<string>();
        foreach (NpmPackage pkg in packages)
        {
            bool present = false;
            if (!string.IsNullOrWhiteSpace(pkg.Command))
            {
                present = _runner.FindExecutable(pkg.Command, [Path.Combine(@"%APPDATA%\npm", pkg.Command + ".cmd")]) is not null;
            }
            if (!present && pkg.ModuleDirectory is not null && npm is not null && !config.DryRun)
            {
                ProcessResult rootResult = await _runner.RunAsync(npm, ["root", "-g"], timeout: VersionTimeout, cancellationToken: ct).ConfigureAwait(false);
                string npmRoot = rootResult.StdOut.Trim();
                if (!string.IsNullOrWhiteSpace(npmRoot) && Directory.Exists(Path.Combine(npmRoot, "node_modules", pkg.ModuleDirectory)))
                {
                    present = true;
                }
            }
            if (!present) missing.Add(pkg.Package);
        }

        if (missing.Count == 0)
        {
            ConsoleUi.WriteSuccess($"{groupName} already present.");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] Would install latest npm global package(s): {string.Join(", ", missing)}");
            return Outcome.DryRun;
        }
        if (npm is null)
        {
            ConsoleUi.WriteWarning($"npm not found; cannot install {groupName}.");
            return Outcome.Failed;
        }

        var args = new List<string> { "install", "-g", "--no-audit", "--no-fund" };
        if (legacyPeerDeps) args.Add("--legacy-peer-deps");
        args.AddRange(missing.Select(static p => p + "@latest"));
        var env = new Dictionary<string, string?> { ["PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD"] = "1" };
        ProcessResult result = await _runner.RunAsync(npm, args, environmentVariables: env, timeout: PackageManagerTimeout, cancellationToken: ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            ConsoleUi.WriteWarning($"npm install failed for {groupName} (exit {result.ExitCode}).");
            return Outcome.Failed;
        }
        ConsoleUi.WriteSuccess($"Installed {groupName}: {string.Join(", ", missing)}");
        foreach (string pkg in missing)
        {
            RecordInstalled("npm", pkg, pkg);
        }
        RefreshPathIfAllowed();
        return Outcome.Installed;
    }

    private async Task<Outcome> EnsureNestedTypeScriptAsync(InstallerConfig config, CancellationToken ct)
    {
        string? npm = FindNpm();
        if (npm is null)
        {
            return config.DryRun ? Outcome.DryRun : Outcome.Skipped;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo("[DryRun] Would ensure nested TypeScript with lib\\tsserver.js for typescript-language-server when missing.");
            return Outcome.DryRun;
        }
        ProcessResult rootResult = await _runner.RunAsync(npm, ["root", "-g"], timeout: VersionTimeout, cancellationToken: ct).ConfigureAwait(false);
        string npmRoot = rootResult.StdOut.Trim();
        if (string.IsNullOrWhiteSpace(npmRoot)) return Outcome.Skipped;
        string tslsDir = Path.Combine(npmRoot, "node_modules", "typescript-language-server");
        string nestedTs = Path.Combine(tslsDir, "node_modules", "typescript");
        if (!Directory.Exists(tslsDir)) return Outcome.Skipped;
        if (File.Exists(Path.Combine(nestedTs, "lib", "tsserver.js")))
        {
            ConsoleUi.WriteSuccess("Nested TypeScript for typescript-language-server already present.");
            return Outcome.Existing;
        }
        ProcessResult versionsResult = await _runner.RunAsync(npm, ["view", "typescript", "versions", "--json"], timeout: VersionTimeout, cancellationToken: ct).ConfigureAwait(false);
        string? pick = null;
        Version? best = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(versionsResult.StdOut);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement v in doc.RootElement.EnumerateArray())
                {
                    string? s = v.GetString();
                    if (s is not null && Version.TryParse(s, out Version? parsed) && parsed < new Version(7, 0, 0) &&
                        s.Split('.').Length == 3 && (best is null || parsed > best))
                    {
                        best = parsed;
                        pick = s;
                    }
                }
            }
        }
        catch (JsonException)
        {
            return Outcome.Failed;
        }
        if (pick is null) return Outcome.Failed;
        string tempPrefix = Path.Combine(Path.GetTempPath(), "ClaudeCodeInstaller", "tsls-typescript");
        ProcessResult installResult = await _runner.RunAsync(npm, ["install", "--prefix", tempPrefix, "--no-save", "--no-audit", "--no-fund", "typescript@" + pick], timeout: PackageManagerTimeout, cancellationToken: ct).ConfigureAwait(false);
        if (!installResult.IsSuccess) return Outcome.Failed;
        string source = Path.Combine(tempPrefix, "node_modules", "typescript");
        if (!Directory.Exists(source)) return Outcome.Failed;
        if (Directory.Exists(nestedTs)) Directory.Delete(nestedTs, recursive: true);
        CopyDirectory(source, nestedTs);
        ConsoleUi.WriteSuccess($"Installed nested TypeScript {pick} for typescript-language-server.");
        return Outcome.Installed;
    }

    private async Task<Outcome> EnsurePipGroupAsync(
        string groupName,
        IReadOnlyList<PipPackage> packages,
        InstallerConfig config,
        CancellationToken ct)
    {
        string? python = FindPython();
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] Would check/install latest Python package(s) for {groupName}.");
            return Outcome.DryRun;
        }
        if (python is null)
        {
            ConsoleUi.WriteWarning("Python not found; cannot install Python packages.");
            return Outcome.Failed;
        }
        string modulesLiteral = string.Join(", ", packages.Select(static p => $"'{p.Module}'"));
        string script = $"import importlib.util; mods=[{modulesLiteral}]; print(','.join(m for m in mods if importlib.util.find_spec(m) is None))";
        ProcessResult checkResult = await _runner.RunAsync(python, ["-c", script], timeout: VersionTimeout, cancellationToken: ct).ConfigureAwait(false);
        if (!checkResult.IsSuccess)
        {
            ConsoleUi.WriteWarning($"Python module probe failed (exit {checkResult.ExitCode}).");
            return Outcome.Failed;
        }
        var missingModules = checkResult.StdOut.Trim().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(static s => s.Trim()).ToHashSet(StringComparer.Ordinal);
        if (missingModules.Count == 0)
        {
            ConsoleUi.WriteSuccess($"{groupName} already present.");
            return Outcome.Existing;
        }
        var pipNames = packages.Where(p => missingModules.Contains(p.Module)).Select(static p => p.Package).ToList();
        if (pipNames.Count == 0) return Outcome.Existing;
        var args = new List<string> { "-m", "pip", "install", "--upgrade", "--no-warn-script-location" };
        args.AddRange(pipNames);
        ProcessResult installResult = await _runner.RunAsync(python, args, timeout: PackageManagerTimeout, cancellationToken: ct).ConfigureAwait(false);
        if (!installResult.IsSuccess)
        {
            ConsoleUi.WriteWarning($"pip install failed for {groupName} (exit {installResult.ExitCode}).");
            return Outcome.Failed;
        }
        ConsoleUi.WriteSuccess($"Installed {groupName}: {string.Join(", ", pipNames)}");
        foreach (string pkg in pipNames)
        {
            RecordInstalled("pip", pkg, pkg);
        }
        return Outcome.Installed;
    }

    // -------------------------------------------------------------------------
    // Block 2 - CLI, system, document tools
    // -------------------------------------------------------------------------
    private async Task InstallCliToolsAsync(Section section, InstallerConfig config, CancellationToken ct)
    {
        (string Name, string Id, string Command, string[]? Paths)[] specs =
        [
            ("ripgrep", "BurntSushi.ripgrep.MSVC", "rg", null),
            ("fd", "sharkdp.fd", "fd", null),
            ("bat", "sharkdp.bat", "bat", null),
            ("fzf", "junegunn.fzf", "fzf", null),
            ("jq", "jqlang.jq", "jq", null),
            ("tree", "GnuWin32.Tree", "tree", null),
            ("shellcheck", "koalaman.shellcheck", "shellcheck", null),
            ("7-Zip", "7zip.7zip", "7z", [@"C:\Program Files\7-Zip\7z.exe"]),
            ("SQLite CLI", "SQLite.SQLite", "sqlite3", null),
            ("Poppler", "oschwartz10612.Poppler", "pdftotext", null),
            ("QPDF", "QPDF.QPDF", "qpdf", null),
            ("mutool", "ArtifexSoftware.mutool", "mutool", null),
            ("GnuPG", "GnuPG.Gpg4win", "gpg", null),
            ("Sysinternals Suite", "Microsoft.Sysinternals.Suite", "", [@"C:\Program Files\SysinternalsSuite"]),
        ];
        foreach ((string name, string id, string command, string[]? paths) in specs)
        {
            section.Record(await EnsureWingetToolAsync(name, id, command, paths, null, config, ct).ConfigureAwait(false));
        }
        EnsureShim(Path.Combine(_rootPath, "bin", "openssl.cmd"), "@ \"C:\\Program Files\\Git\\usr\\bin\\openssl.exe\" %*", config.DryRun);
    }

    // -------------------------------------------------------------------------
    // Block 2 - Browser, LSP runtimes, lsp-servers.json
    // -------------------------------------------------------------------------
    private async Task InstallBrowserAndLspAsync(Section section, InstallerConfig config, CancellationToken ct)
    {
        section.Record(await EnsureWingetToolAsync(
            "Google Chrome", "Google.Chrome", "chrome", [@"C:\Program Files\Google\Chrome\Application\chrome.exe"], null, config, ct).ConfigureAwait(false));

        string? playwright = _runner.FindExecutable("playwright", [@"%APPDATA%\npm\playwright.cmd"]);
        if (playwright is not null)
        {
            string? localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string browserDir = Path.Combine(localAppData, "ms-playwright");
            if (Directory.Exists(browserDir))
            {
                ConsoleUi.WriteSuccess($"Playwright browsers already present ({browserDir}).");
                section.Record(Outcome.Existing);
            }
            else if (config.DryRun)
            {
                ConsoleUi.WriteInfo("[DryRun] Would run 'playwright install chromium'.");
                section.Record(Outcome.DryRun);
            }
            else
            {
                ProcessResult result = await _runner.RunAsync(playwright, ["install", "chromium"], timeout: InstallTimeout, cancellationToken: ct).ConfigureAwait(false);
                section.Record(result.IsSuccess ? Outcome.Installed : Outcome.Failed);
                if (!result.IsSuccess) ConsoleUi.WriteWarning($"playwright install failed (exit {result.ExitCode}).");
                else RecordInstalled("directory", browserDir, "Playwright browsers");
            }
        }
        else if (config.DryRun)
        {
            ConsoleUi.WriteInfo("[DryRun] Would install Playwright Chromium browser after the npm package.");
            section.Record(Outcome.DryRun);
        }
        else
        {
            ConsoleUi.WriteWarning("playwright command not found; skipping browser download.");
            section.Record(Outcome.Skipped);
        }

        section.Record(await EnsureWingetToolAsync("LLVM clangd", "LLVM.LLVM", "clangd", [@"C:\Program Files\LLVM\bin\clangd.exe"], null, config, ct).ConfigureAwait(false));
        section.Record(await EnsureGoplsAsync(config, ct).ConfigureAwait(false));
        section.Record(await EnsureWingetToolAsync("Lua Language Server", "LuaLS.lua-language-server", "lua-language-server", null, null, config, ct).ConfigureAwait(false));
        section.Record(await EnsureWingetToolAsync("PHP", "PHP.PHP.8.6", "php", null, null, config, ct).ConfigureAwait(false));
        section.Record(await EnsureWingetToolAsync("Ruby", "RubyInstallerTeam.RubyWithDevKit.4.0", "ruby", null, null, config, ct).ConfigureAwait(false));
        section.Record(await EnsureRubyLspAsync(config, ct).ConfigureAwait(false));
        section.Record(await EnsureJdtlsAsync(config, ct).ConfigureAwait(false));
        section.Record(await EnsureKotlinLspAsync(config, ct).ConfigureAwait(false));
        section.Record(await EnsureWingetToolAsync("Swift toolchain (sourcekit-lsp, best effort)", "Swift.Toolchain", "sourcekit-lsp", null, null, config, ct).ConfigureAwait(false));

        ApplyPathEntries(config.DryRun,
            Path.Combine(_rootPath, "tools", "java", "bin"),
            Path.Combine(_rootPath, "tools", "jdtls", "bin"),
            Path.Combine(_rootPath, "tools", "lua-language-server", "bin"),
            Path.Combine(_rootPath, "tools", "poppler", "bin"),
            Path.Combine(_rootPath, "bin"));

        ApplyUserEnvironmentVariables(config.DryRun, new Dictionary<string, string>
        {
            ["JAVA_HOME"] = Path.Combine(_rootPath, "tools", "java"),
            ["CHROME_PATH"] = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            ["PUPPETEER_EXECUTABLE_PATH"] = @"C:\Program Files\Google\Chrome\Application\chrome.exe"
        });

        WriteLspCatalog(config.DryRun);
    }

    private async Task<Outcome> EnsureGoplsAsync(InstallerConfig config, CancellationToken ct)
    {
        string? existing = _runner.FindExecutable("gopls", [Path.Combine(_rootPath, "bin", "gopls.exe")]);
        if (existing is not null)
        {
            ConsoleUi.WriteSuccess($"gopls already present ({existing}).");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] Would run 'go install golang.org/x/tools/gopls@latest' with GOBIN={Path.Combine(_rootPath, "bin")}.");
            return Outcome.DryRun;
        }
        string? go = _runner.FindExecutable("go", [Path.Combine(_rootPath, "tools", "go", "bin", "go.exe")]);
        if (go is null)
        {
            ConsoleUi.WriteWarning("go.exe not found; cannot install gopls.");
            return Outcome.Failed;
        }
        string gobin = Path.Combine(_rootPath, "bin");
        Directory.CreateDirectory(gobin);
        var env = new Dictionary<string, string?> { ["GOBIN"] = gobin };
        ProcessResult result = await _runner.RunAsync(go, ["install", "golang.org/x/tools/gopls@latest"], environmentVariables: env, timeout: InstallTimeout, cancellationToken: ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            ConsoleUi.WriteWarning($"gopls install failed (exit {result.ExitCode}).");
            return Outcome.Failed;
        }
        ConsoleUi.WriteSuccess("Installed gopls.");
        RecordInstalled("file", Path.Combine(gobin, "gopls.exe"), "gopls");
        return Outcome.Installed;
    }

    private async Task<Outcome> EnsureRubyLspAsync(InstallerConfig config, CancellationToken ct)
    {
        string? ruby = _runner.FindExecutable("ruby");
        string? gem = _runner.FindExecutable("gem", [@"C:\Ruby40-x64\bin\gem.cmd"]);
        if (ruby is null || gem is null)
        {
            return config.DryRun ? Outcome.DryRun : Outcome.Skipped;
        }
        string? rubyLsp = _runner.FindExecutable("ruby-lsp");
        if (rubyLsp is not null)
        {
            ConsoleUi.WriteSuccess($"ruby-lsp already present ({rubyLsp}).");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo("[DryRun] Would install ruby-lsp and bundler gems.");
            return Outcome.DryRun;
        }
        ProcessResult r1 = await _runner.RunAsync(gem, ["install", "ruby-lsp", "--no-document"], timeout: PackageManagerTimeout, cancellationToken: ct).ConfigureAwait(false);
        ProcessResult r2 = await _runner.RunAsync(gem, ["install", "bundler", "--no-document"], timeout: PackageManagerTimeout, cancellationToken: ct).ConfigureAwait(false);
        if (!r1.IsSuccess || !r2.IsSuccess) return Outcome.Failed;
        ConsoleUi.WriteSuccess("Installed ruby-lsp and bundler.");
        RecordInstalled("gem", "ruby-lsp", "ruby-lsp");
        RecordInstalled("gem", "bundler", "bundler");
        return Outcome.Installed;
    }

    private async Task<Outcome> EnsureJdtlsAsync(InstallerConfig config, CancellationToken ct)
    {
        string? existing = _runner.FindExecutable("jdtls", [Path.Combine(_rootPath, "bin", "jdtls.cmd")]);
        if (existing is not null)
        {
            ConsoleUi.WriteSuccess($"jdtls already present ({existing}).");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] Would install Temurin JDK 25 and latest JDT.LS under '{Path.Combine(_rootPath, "tools")}'.");
            return Outcome.DryRun;
        }
        try
        {
            string jdkJson = await GetStringAsync("https://api.adoptium.net/v3/assets/latest/25/hotspot?architecture=x64&image_type=jdk&os=windows&vendor=eclipse", ct).ConfigureAwait(false);
            string? jdkUrl = null;
            using (JsonDocument doc = JsonDocument.Parse(jdkJson))
            {
                foreach (JsonElement asset in doc.RootElement.EnumerateArray())
                {
                    if (asset.TryGetProperty("binary", out JsonElement binary) &&
                        binary.TryGetProperty("package", out JsonElement package) &&
                        package.TryGetProperty("link", out JsonElement link))
                    {
                        jdkUrl = link.GetString();
                        if (!string.IsNullOrWhiteSpace(jdkUrl)) break;
                    }
                }
            }
            if (jdkUrl is null) return Outcome.Failed;
            string jdkZip = await DownloadAsync(jdkUrl, "temurin-jdk25.zip", ct).ConfigureAwait(false);
            string javaTarget = Path.Combine(_rootPath, "tools", "java");
            if (Directory.Exists(javaTarget)) Directory.Delete(javaTarget, recursive: true);
            ZipFile.ExtractToDirectory(jdkZip, Path.Combine(_rootPath, "tools"), overwriteFiles: true);
            string? extracted = Directory.EnumerateDirectories(Path.Combine(_rootPath, "tools"), "jdk-25*").FirstOrDefault();
            if (extracted is not null) Directory.Move(extracted, javaTarget);

            string milestones = await GetStringAsync("https://download.eclipse.org/jdtls/milestones/", ct).ConfigureAwait(false);
            MatchCollection matches = Regex.Matches(milestones, "href=\"(\\d+\\.\\d+\\.\\d+)/\"");
            if (matches.Count == 0) return Outcome.Failed;
            string jdtVersion = matches[^1].Groups[1].Value;
            string dirListing = await GetStringAsync($"https://download.eclipse.org/jdtls/milestones/{jdtVersion}/", ct).ConfigureAwait(false);
            Match tarMatch = Regex.Match(dirListing, "href=\"(jdt-language-server-[^\"]+\\.tar\\.gz)\"");
            if (!tarMatch.Success) return Outcome.Failed;
            string tarName = tarMatch.Groups[1].Value;
            string tarPath = await DownloadAsync($"https://download.eclipse.org/jdtls/milestones/{jdtVersion}/{tarName}", tarName, ct).ConfigureAwait(false);
            string jdtTarget = Path.Combine(_rootPath, "tools", "jdtls");
            Directory.CreateDirectory(jdtTarget);
            ProcessResult tarResult = await _runner.RunAsync("tar.exe", ["-xzf", tarPath, "-C", jdtTarget], timeout: InstallTimeout, cancellationToken: ct).ConfigureAwait(false);
            if (!tarResult.IsSuccess) return Outcome.Failed;
            ConsoleUi.WriteSuccess($"Installed JDK 25 and JDT.LS {jdtVersion}.");
            RecordInstalled("directory", Path.Combine(_rootPath, "tools", "java"), "Temurin JDK 25");
            RecordInstalled("directory", Path.Combine(_rootPath, "tools", "jdtls"), "JDT.LS");
            return Outcome.Installed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            ConsoleUi.WriteWarning($"jdtls install skipped ({ex.Message}).");
            return Outcome.Failed;
        }
    }

    private async Task<Outcome> EnsureKotlinLspAsync(InstallerConfig config, CancellationToken ct)
    {
        string? existing = _runner.FindExecutable("kotlin-lsp", [Path.Combine(_rootPath, "bin", "kotlin-lsp.cmd")]);
        if (existing is not null)
        {
            ConsoleUi.WriteSuccess($"kotlin-lsp already present ({existing}).");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] Would install Kotlin LSP (best effort) into '{Path.Combine(_rootPath, "tools", "kotlin-lsp")}'.");
            return Outcome.DryRun;
        }
        try
        {
            string url = "https://download.jetbrains.com/language-server/kotlin-server/kotlin-server-271.3588.0.tar.gz";
            string archive = await DownloadAsync(url, "kotlin-server.tar.gz", ct).ConfigureAwait(false);
            string target = Path.Combine(_rootPath, "tools", "kotlin-lsp");
            Directory.CreateDirectory(target);
            ProcessResult result = await _runner.RunAsync("tar.exe", ["-xzf", archive, "-C", target], timeout: InstallTimeout, cancellationToken: ct).ConfigureAwait(false);
            if (!result.IsSuccess) return Outcome.Failed;
            ConsoleUi.WriteSuccess("Installed Kotlin LSP 271.3588.0 (best effort).");
            RecordInstalled("directory", Path.Combine(_rootPath, "tools", "kotlin-lsp"), "Kotlin LSP");
            return Outcome.Installed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            ConsoleUi.WriteWarning($"Kotlin LSP install skipped ({ex.Message}).");
            return Outcome.Failed;
        }
    }

    private void WriteLspCatalog(bool dryRun)
    {
        string lspPath = Path.Combine(_rootPath, "share", "lsp-servers.json");
        if (File.Exists(lspPath))
        {
            ConsoleUi.WriteSuccess($"LSP catalog already present ({lspPath}).");
            return;
        }
        if (dryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] Would write LSP catalog with 12 servers to '{lspPath}'.");
            return;
        }
        if (!_allowSystemWrites) return;
        Directory.CreateDirectory(Path.GetDirectoryName(lspPath)!);
        var payload = new
        {
            schema_version = 1,
            server_count = 12,
            servers = new object[]
            {
                new { plugin = "clangd-lsp@claude-plugins-official", command = "clangd", args = Array.Empty<string>(), runtime = "LLVM" },
                new { plugin = "gopls-lsp@claude-plugins-official", command = "gopls", args = Array.Empty<string>(), runtime = "Go" },
                new { plugin = "jdtls-lsp@claude-plugins-official", command = "jdtls", args = Array.Empty<string>(), runtime = "JDK 25" },
                new { plugin = "kotlin-lsp@claude-plugins-official", command = "kotlin-lsp", args = Array.Empty<string>(), runtime = "Kotlin" },
                new { plugin = "lua-lsp@claude-plugins-official", command = "lua-language-server", args = Array.Empty<string>(), runtime = "LuaLS" },
                new { plugin = "php-lsp@claude-plugins-official", command = "intelephense", args = new[] { "--stdio" }, runtime = "PHP + npm" },
                new { plugin = "pyright-lsp@claude-plugins-official", command = "pyright-langserver", args = new[] { "--stdio" }, runtime = "npm" },
                new { plugin = "ruby-lsp@claude-plugins-official", command = "ruby-lsp", args = Array.Empty<string>(), runtime = "Ruby" },
                new { plugin = "rust-analyzer-lsp@claude-plugins-official", command = "rust-analyzer", args = Array.Empty<string>(), runtime = "Rust" },
                new { plugin = "swift-lsp@claude-plugins-official", command = "sourcekit-lsp", args = Array.Empty<string>(), runtime = "Swift (best effort)" },
                new { plugin = "typescript-lsp@claude-plugins-official", command = "typescript-language-server", args = new[] { "--stdio" }, runtime = "npm + nested TypeScript" },
                new { plugin = "shopify@claude-plugins-official", command = "shopify", args = Array.Empty<string>(), runtime = "Shopify CLI" }
            }
        };
        File.WriteAllText(lspPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        ConsoleUi.WriteSuccess($"Wrote LSP catalog ({lspPath}).");
    }

    // -------------------------------------------------------------------------
    // Block 4 - PostgreSQL and pgAdmin
    // -------------------------------------------------------------------------
    private async Task InstallDatabaseAsync(Section section, InstallerConfig config, CancellationToken ct)
    {
        section.Record(await EnsurePostgresAsync(config, ct).ConfigureAwait(false));
        section.Record(await EnsurePgAdminAsync(config, ct).ConfigureAwait(false));
    }

    private async Task<Outcome> EnsurePostgresAsync(InstallerConfig config, CancellationToken ct)
    {
        string? existing = _runner.FindExecutable("psql", [Path.Combine(_rootPath, "tools", "postgresql", "bin", "psql.exe"), @"C:\Program Files\PostgreSQL\19\bin\psql.exe"]);
        if (existing is not null)
        {
            ConsoleUi.WriteSuccess($"PostgreSQL already present ({existing}).");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo("[DryRun] Would install latest PostgreSQL 19 for Windows, configure the service, create role/database holyclauder, write .env, env vars, and libpq.pc.");
            return Outcome.DryRun;
        }
        try
        {
            const string version = "19.0";
            const string major = "19";
            string url = $"https://get.enterprisedb.com/postgresql/postgresql-{version}-4-windows-x64.exe";
            string installer = await DownloadAsync(url, $"postgresql-{version}-windows-x64.exe", ct).ConfigureAwait(false);
            try
            {
                string shaUrl = url + ".sha256";
                string shaText = await GetStringAsync(shaUrl, ct).ConfigureAwait(false);
                string expected = shaText.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant() ?? string.Empty;
                string actual = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(installer, ct).ConfigureAwait(false))).ToLowerInvariant();
                if (expected.Length == 64 && expected != actual) throw new InvalidOperationException($"PostgreSQL installer SHA-256 mismatch ({actual}).");
            }
            catch (HttpRequestException)
            {
                // Checksum endpoint unavailable; proceed with official HTTPS source.
            }

            string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            string prefix = $@"C:\PostgreSQL\{major}";
            string[] installerArgs =
            [
                "--mode", "unattended", "--unattendedmodeui", "none",
                "--superpassword", password,
                "--servicename", $"postgresql-x64-{major}",
                "--serviceaccount", "postgres", "--servicepassword", password,
                "--serverport", "5432",
                "--prefix", prefix,
                "--datadir", Path.Combine(prefix, "data"),
                "--enable-components", "server,commandlinetools",
                "--disable-components", "stackbuilder,pgAdmin"
            ];
            ProcessResult result = await _runner.RunAsync(installer, installerArgs, timeout: InstallTimeout, cancellationToken: ct).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                ConsoleUi.WriteWarning($"PostgreSQL installer exited with code {result.ExitCode}.");
                return Outcome.Failed;
            }
            ConsoleUi.WriteSuccess($"Installed PostgreSQL {version}.");
            RecordInstalled("postgres", prefix, $"PostgreSQL {version}");

            string psql = Path.Combine(prefix, "bin", "psql.exe");
            var pgEnv = new Dictionary<string, string?> { ["PGPASSWORD"] = password };
            string roleSql = $"DO $$ BEGIN IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'holyclauder') THEN CREATE ROLE holyclauder LOGIN SUPERUSER PASSWORD '{password}'; ELSE ALTER ROLE holyclauder PASSWORD '{password}'; END IF; END $$;";
            await _runner.RunAsync(psql, ["-U", "postgres", "-h", "localhost", "-p", "5432", "-v", "ON_ERROR_STOP=1", "-c", roleSql], environmentVariables: pgEnv, timeout: VersionTimeout, cancellationToken: ct).ConfigureAwait(false);
            ProcessResult dbCheck = await _runner.RunAsync(psql, ["-U", "postgres", "-h", "localhost", "-p", "5432", "-tAc", "SELECT 1 FROM pg_database WHERE datname = 'holyclauder'"], environmentVariables: pgEnv, timeout: VersionTimeout, cancellationToken: ct).ConfigureAwait(false);
            if (dbCheck.StdOut.Trim() != "1")
            {
                await _runner.RunAsync(psql, ["-U", "postgres", "-h", "localhost", "-p", "5432", "-c", "CREATE DATABASE holyclauder OWNER holyclauder;"], environmentVariables: pgEnv, timeout: VersionTimeout, cancellationToken: ct).ConfigureAwait(false);
            }

            if (_allowSystemWrites)
            {
                Directory.CreateDirectory(_rootPath);
                string envPath = Path.Combine(_rootPath, ".env");
                string envContent = string.Join("\r\n", [
                    "POSTGRES_USER=holyclauder",
                    $"POSTGRES_PASSWORD={password}",
                    "POSTGRES_DB=holyclauder",
                    $"HOLYCLAUDER_WORKSPACE={Path.Combine(_rootPath, "workspace")}",
                    "HOLYCLAUDER_PUBLISHED_PORTS=3000,5173,5174,5175,4321,4322,4323,4173,4174,4175,8000,8001,8002"
                ]) + "\r\n";
                File.WriteAllText(envPath, envContent, new UTF8Encoding(false));
                RecordInstalled("file", envPath, ".env");
                ApplyUserEnvironmentVariables(false, new Dictionary<string, string>
                {
                    ["PGHOST"] = "localhost",
                    ["PGPORT"] = "5432",
                    ["PGUSER"] = "holyclauder",
                    ["PGPASSWORD"] = password,
                    ["PGDATABASE"] = "holyclauder",
                    ["DATABASE_URL"] = $"postgresql://holyclauder:{password}@localhost:5432/holyclauder"
                });
                string pkgConfigPath = Path.Combine(_rootPath, "tools", "pkgconfig", "libpq.pc");
                Directory.CreateDirectory(Path.GetDirectoryName(pkgConfigPath)!);
                string pc = $"prefix=C:/PostgreSQL/{major}\n" +
                            "includedir=${prefix}/include\n" +
                            "libdir=${prefix}/lib\n\n" +
                            "Name: libpq\nDescription: PostgreSQL libpq library\nVersion: 19.0\n" +
                            "Libs: -L${libdir} -lpq\nCflags: -I${includedir}\n";
                File.WriteAllText(pkgConfigPath, pc, new UTF8Encoding(false));
                RecordInstalled("file", pkgConfigPath, "libpq.pc");
            }
            return Outcome.Installed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            ConsoleUi.WriteWarning($"PostgreSQL install failed: {ex.Message}");
            return Outcome.Failed;
        }
    }

    private async Task<Outcome> EnsurePgAdminAsync(InstallerConfig config, CancellationToken ct)
    {
        string? existing = _runner.FindExecutable("pgAdmin4", [@"C:\Program Files\pgAdmin 4\v9\runtime\pgAdmin4.exe"]);
        if (existing is not null)
        {
            ConsoleUi.WriteSuccess($"pgAdmin 4 already present ({existing}).");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo("[DryRun] Would install latest pgAdmin 4 via winget PostgreSQL.pgAdmin and preconfigure servers.json/pgpass.conf.");
            return Outcome.DryRun;
        }
        Outcome wingetOutcome = await EnsureWingetToolAsync("pgAdmin 4", "PostgreSQL.pgAdmin", "pgAdmin4", [@"C:\Program Files\pgAdmin 4\v9\runtime\pgAdmin4.exe"], null, config, ct).ConfigureAwait(false);
        if (wingetOutcome != Outcome.Installed) return wingetOutcome;

        if (_allowSystemWrites)
        {
            string pgAdminDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "pgAdmin");
            Directory.CreateDirectory(pgAdminDir);
            var servers = new
            {
                Servers = new Dictionary<string, object>
                {
                    ["1"] = new
                    {
                        Name = "HolyClauder",
                        Group = "Servers",
                        Host = "localhost",
                        Port = 5432,
                        MaintenanceDB = "holyclauder",
                        Username = "holyclauder",
                        ConnectionParameters = new { sslmode = "prefer", connect_timeout = 10, passfile = ".pgpass" }
                    }
                }
            };
            string serversPath = Path.Combine(pgAdminDir, "servers.json");
            bool serversExisted = File.Exists(serversPath);
            File.WriteAllText(serversPath, JsonSerializer.Serialize(servers, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            if (!serversExisted) RecordInstalled("file", serversPath, "pgAdmin servers.json");
            string pgPassDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "postgresql");
            Directory.CreateDirectory(pgPassDir);
            string pgPassPath = Path.Combine(pgPassDir, "pgpass.conf");
            string? password = Environment.GetEnvironmentVariable("PGPASSWORD", EnvironmentVariableTarget.User);
            if (!File.Exists(pgPassPath) && !string.IsNullOrWhiteSpace(password))
            {
                File.WriteAllText(pgPassPath, $"localhost:5432:holyclauder:holyclauder:{password}", new UTF8Encoding(false));
                RecordInstalled("file", pgPassPath, "pgpass.conf");
            }
        }
        ConsoleUi.WriteSuccess("Installed and preconfigured pgAdmin 4.");
        return Outcome.Installed;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------
    private async Task<Outcome> EnsureWingetToolAsync(
        string name,
        string packageId,
        string? command,
        string[]? paths,
        string? checkFile,
        InstallerConfig config,
        CancellationToken ct,
        string[]? extraArgs = null)
    {
        if (IsPresent(command, paths, checkFile))
        {
            ConsoleUi.WriteSuccess($"{name} already present.");
            return Outcome.Existing;
        }
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] Would install latest {name} via winget (--id {packageId}).");
            return Outcome.DryRun;
        }
        InstallStepResult result = await _wingetHelper.InstallOrUpgradeAsync(
            packageId,
            name,
            upgradeIfPresent: false,
            dryRun: false,
            ct: ct,
            extraArguments: extraArgs).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            ConsoleUi.WriteWarning($"winget could not install {name}: {result.Message}");
            return Outcome.Failed;
        }
        RecordInstalled("winget", packageId, name);
        RefreshPathIfAllowed();
        return Outcome.Installed;
    }

    private bool IsPresent(string? command, string[]? paths, string? checkFile)
    {
        if (!string.IsNullOrWhiteSpace(checkFile) && File.Exists(ExpandEnvironment(checkFile)))
        {
            return true;
        }
        if (!string.IsNullOrWhiteSpace(command))
        {
            IEnumerable<string>? expanded = paths?.Select(ExpandEnvironment);
            return _runner.FindExecutable(command, expanded) is not null;
        }
        if (paths is not null)
        {
            foreach (string path in paths)
            {
                string expanded = ExpandEnvironment(path);
                if (File.Exists(expanded) || Directory.Exists(expanded)) return true;
            }
        }
        return false;
    }

    private string? FindPython() =>
        _runner.FindExecutable("python", [@"C:\Program Files\Python314\python.exe", @"C:\Program Files\Python313\python.exe", @"C:\Program Files\Python312\python.exe", @"%LOCALAPPDATA%\Programs\Python\Python314\python.exe"]);

    private string? FindNpm() =>
        _runner.FindExecutable("npm", [@"C:\Program Files\nodejs\npm.cmd", @"%LOCALAPPDATA%\Programs\nodejs\npm.cmd"]);

    private static string ExpandEnvironment(string value) => Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));

    private void EnsureShim(string path, string content, bool dryRun)
    {
        if (File.Exists(path))
        {
            ConsoleUi.WriteSuccess($"Shim already present ({path}).");
            return;
        }
        if (dryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] Would create shim: {path}");
            return;
        }
        if (!_allowSystemWrites) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        ConsoleUi.WriteSuccess($"Created shim: {path}");
        RecordInstalled("file", path, "shim");
    }

    private void EnsureLockHelperFile()
    {
        string helperPath = Path.Combine(_rootPath, "bin", "hc-install-lock.ps1");
        if (File.Exists(helperPath)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(helperPath)!);
        const string helper = """
            $script:HCInstallMutexName = 'Global\HolyClauderInstallLock'

            function Use-HCInstallLock {
                param([Parameter(Mandatory)][scriptblock]$Action, [int]$TimeoutMilliseconds = 1800000)
                $mutex = New-Object System.Threading.Mutex($false, $script:HCInstallMutexName)
                $acquired = $false
                try {
                    try { $acquired = $mutex.WaitOne($TimeoutMilliseconds) }
                    catch [System.Threading.AbandonedMutexException] { $acquired = $true }
                    if (-not $acquired) { throw 'Timed out waiting for the HolyClauder install lock' }
                    & $Action
                } finally {
                    if ($acquired) { $mutex.ReleaseMutex() }
                    $mutex.Dispose()
                }
            }

            function Update-HCPathFromRegistry {
                $machine = [Environment]::GetEnvironmentVariable('Path', 'Machine')
                $user = [Environment]::GetEnvironmentVariable('Path', 'User')
                $env:Path = (@($machine, $user) | Where-Object { $_ }) -join ';'
            }

            function Add-HCPathEntry {
                param([Parameter(Mandatory)][string]$Path, [ValidateSet('Machine', 'User')][string]$Scope = 'Machine')
                $current = [Environment]::GetEnvironmentVariable('Path', $Scope)
                $parts = @($current -split ';' | Where-Object { $_ -and ($_ -ne $Path) })
                [Environment]::SetEnvironmentVariable('Path', (($parts + $Path) -join ';'), $Scope)
                Update-HCPathFromRegistry
            }
            """;
        File.WriteAllText(helperPath, helper, new UTF8Encoding(false));
        RecordInstalled("file", helperPath, "hc-install-lock.ps1");
    }

    private void ApplyPathEntries(bool dryRun, params string[] entries)
    {
        foreach (string raw in entries)
        {
            string expanded = ExpandEnvironment(raw);
            if (!Directory.Exists(expanded))
            {
                ConsoleUi.WriteInfo($"PATH entry skipped (does not exist): {expanded}");
                continue;
            }
            if (dryRun)
            {
                ConsoleUi.WriteInfo($"[DryRun] Would add to User PATH: {expanded}");
                continue;
            }
            if (!_allowSystemWrites) continue;
            PathRefresher.EnsureUserPathContains(expanded, dryRun: false);
        }
    }

    private void ApplyUserEnvironmentVariables(bool dryRun, IReadOnlyDictionary<string, string> variables)
    {
        foreach ((string key, string value) in variables)
        {
            string? current = null;
            try { current = Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.User); } catch { }
            if (!string.IsNullOrWhiteSpace(current)) continue;
            if (dryRun)
            {
                ConsoleUi.WriteInfo($"[DryRun] Would set User environment variable {key}={value}");
                continue;
            }
            if (!_allowSystemWrites) continue;
            Environment.SetEnvironmentVariable(key, value, EnvironmentVariableTarget.User);
            RecordInstalled("env", key, key);
            ConsoleUi.WriteInfo($"Set User environment variable {key}.");
        }
    }

    private void RefreshPathIfAllowed()
    {
        if (!_allowSystemWrites) return;
        try { PathRefresher.RefreshProcessPath(); } catch { }
    }

    private async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("ClaudeCodeInstaller/1.0");
        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private async Task<string> DownloadAsync(string url, string fileName, CancellationToken ct)
    {
        string dir = Path.Combine(Path.GetTempPath(), "ClaudeCodeInstaller");
        Directory.CreateDirectory(dir);
        string target = Path.Combine(dir, fileName);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("ClaudeCodeInstaller/1.0");
        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using Stream source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using FileStream destination = File.Create(target);
        await source.CopyToAsync(destination, ct).ConfigureAwait(false);
        return target;
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ClaudeCodeInstaller/1.0");
        return client;
    }

    private static bool IsMsiRebootSuccess(int exitCode) => exitCode is 3010 or 1641;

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

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}
