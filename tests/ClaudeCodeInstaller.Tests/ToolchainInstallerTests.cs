using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Installers;
using ClaudeCodeInstaller.Tests.TestHelpers;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Tests;

public sealed class ToolchainInstallerTests
{
    [Fact]
    public async Task ToolchainInstaller_DryRun_DoesNotSpawnProcessesOrWriteFiles()
    {
        using var temp = new TempDirectoryScope();
        string root = temp.GetPath("holyclauder");
        var runner = new FakeProcessRunner();
        using var httpClient = new HttpClient(new StubHttpMessageHandler());
        var installer = new ToolchainInstaller(runner, httpClient, rootPath: root);

        IReadOnlyList<InstallStepResult> results = await installer.InstallAllAsync(new InstallerConfig { DryRun = true });

        Assert.NotEmpty(results);
        Assert.All(results, static r => Assert.Equal(InstallStatus.DryRun, r.Status));
        Assert.Empty(runner.Calls);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task ToolchainInstaller_SkipsExistingComponentsAndInstallsMissingViaWingetAndNpm()
    {
        using var temp = new TempDirectoryScope();
        string root = temp.GetPath("holyclauder");
        Directory.CreateDirectory(Path.Combine(root, "src", ".git"));

        var runner = new FakeProcessRunner()
            .RegisterExecutable("winget.exe", @"C:\FakeWindowsApps\winget.exe")
            .RegisterExecutable("npm", @"C:\Program Files\nodejs\npm.cmd")
            .RegisterExecutable("python", @"C:\Program Files\Python314\python.exe")
            .RegisterExecutable("uv", @"C:\Program Files\Python314\Scripts\uv.exe")
            .RegisterExecutable("go", @"C:\holyclauder\tools\go\bin\go.exe")
            .RegisterExecutable("rustc", @"C:\Users\test\.cargo\bin\rustc.exe")
            .RegisterExecutable("rust-analyzer", @"C:\Users\test\.cargo\bin\rust-analyzer.exe")
            .RegisterExecutable("pacman", @"C:\msys64\usr\bin\pacman.exe")
            .RegisterExecutable("gcc", @"C:\msys64\ucrt64\bin\gcc.exe")
            .RegisterExecutable("gdb", @"C:\msys64\ucrt64\bin\gdb.exe")
            .RegisterExecutable("make", @"C:\holyclauder\bin\make.cmd")
            .RegisterExecutable("pkg-config", @"C:\msys64\ucrt64\bin\pkg-config.exe")
            .RegisterExecutable("autoconf", @"C:\msys64\usr\bin\autoconf")
            .RegisterExecutable("clang", @"C:\Program Files\LLVM\bin\clang.exe")
            .RegisterExecutable("cmake", @"C:\Program Files\CMake\bin\cmake.exe")
            .RegisterExecutable("ninja", @"C:\Program Files\Ninja\ninja.exe")
            .RegisterExecutable("clangd", @"C:\Program Files\LLVM\bin\clangd.exe")
            .RegisterExecutable("gopls", @"C:\holyclauder\bin\gopls.exe")
            .RegisterExecutable("lua-language-server", @"C:\FakeApps\lua-language-server.exe")
            .RegisterExecutable("sqlite3", @"C:\FakeApps\sqlite3.exe")
            .RegisterExecutable("playwright", @"C:\FakeApps\playwright.cmd")
            .RegisterExecutable("chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe")
            .RegisterExecutable("psql", @"C:\Program Files\PostgreSQL\19\bin\psql.exe")
            .RegisterExecutable("pgAdmin4", @"C:\Program Files\pgAdmin 4\v9\runtime\pgAdmin4.exe");

        using var httpClient = new HttpClient(new StubHttpMessageHandler());
        var installer = new ToolchainInstaller(
            runner,
            httpClient,
            rootPath: root,
            allowSystemWrites: false,
            fileExists: _ => false,
            directoryExists: _ => false);

        IReadOnlyList<InstallStepResult> results = await installer.InstallAllAsync(new InstallerConfig());

        Assert.Equal(5, results.Count);
        Assert.Contains(runner.Calls, c =>
            c.FileName.EndsWith("winget.exe", StringComparison.OrdinalIgnoreCase) &&
            c.Arguments.Contains("Microsoft.VCRedist.2015+.x64"));
        Assert.Contains(runner.Calls, c =>
            c.Arguments.Any(a => a.Contains("@brightdata/cli@latest", StringComparison.Ordinal)));
        Assert.Contains(runner.Calls, c => c.Arguments.Contains("DBBrowserForSQLite.DBBrowserForSQLite"));
        Assert.DoesNotContain(runner.Calls, c => c.Arguments.Any(a =>
            a.Contains("PHP.PHP", StringComparison.OrdinalIgnoreCase) ||
            a.Contains("RubyInstallerTeam", StringComparison.OrdinalIgnoreCase) ||
            a.Contains("Swift.Toolchain", StringComparison.OrdinalIgnoreCase) ||
            a.Contains("intelephense", StringComparison.OrdinalIgnoreCase) ||
            a.Contains("jdtls", StringComparison.OrdinalIgnoreCase) ||
            a.Contains("kotlin-lsp", StringComparison.OrdinalIgnoreCase) ||
            a.Contains("ruby-lsp", StringComparison.OrdinalIgnoreCase) ||
            a.Contains("sourcekit-lsp", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(results, r => r.ComponentName == "Developer CLI & document tools" && r.Status == InstallStatus.Installed);
        Assert.Contains(results, r => r.ComponentName == "PostgreSQL & pgAdmin" && r.Status == InstallStatus.AlreadyInstalled);
    }

    [Fact]
    public async Task ToolchainInstaller_WhenSkipPrereqs_ReturnsSkipped()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner();
        var installer = new ToolchainInstaller(runner, rootPath: temp.GetPath("holyclauder"));

        IReadOnlyList<InstallStepResult> results = await installer.InstallAllAsync(new InstallerConfig { SkipPrereqs = true });

        InstallStepResult result = Assert.Single(results);
        Assert.Equal(InstallStatus.Skipped, result.Status);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task ToolchainInstaller_InstallOnlyThenUninstall_UsesStateManifestAndRemovesOnlyRecordedTool()
    {
        using var temp = new TempDirectoryScope();
        string root = temp.GetPath("holyclauder");
        var runner = new FakeProcessRunner()
            .RegisterExecutable("winget.exe", @"C:\FakeWindowsApps\winget.exe");
        var installer = new ToolchainInstaller(runner, rootPath: root, allowSystemWrites: true);

        IReadOnlyList<InstallStepResult> installResults = await installer.InstallOnlyAsync("jq", new InstallerConfig());
        Assert.Equal(InstallStatus.Installed, Assert.Single(installResults).Status);
        Assert.True(File.Exists(Path.Combine(root, "install-state.json")));
        Assert.Contains(runner.Calls, c => c.Arguments.Contains("jqlang.jq"));

        IReadOnlyList<InstallStepResult> uninstallResults = await installer.UninstallAllAsync(new InstallerConfig { Uninstall = true });
        Assert.Equal(InstallStatus.Installed, Assert.Single(uninstallResults).Status);
        Assert.False(File.Exists(Path.Combine(root, "install-state.json")));
        Assert.Contains(runner.Calls, c => c.Arguments.Contains("uninstall") && c.Arguments.Contains("jqlang.jq"));
    }

    [Fact]
    public async Task ToolchainInstaller_UninstallDryRun_DoesNotSpawnProcesses()
    {
        using var temp = new TempDirectoryScope();
        string root = temp.GetPath("holyclauder");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "install-state.json"), "{\"Components\":[{\"Kind\":\"winget\",\"Target\":\"jqlang.jq\",\"Name\":\"jq\"}]}");
        var runner = new FakeProcessRunner();
        var installer = new ToolchainInstaller(runner, rootPath: root, allowSystemWrites: true);

        IReadOnlyList<InstallStepResult> results = await installer.UninstallAllAsync(new InstallerConfig { DryRun = true });

        Assert.Equal(InstallStatus.DryRun, Assert.Single(results).Status);
        Assert.Empty(runner.Calls);
        Assert.True(File.Exists(Path.Combine(root, "install-state.json")));
    }
}
