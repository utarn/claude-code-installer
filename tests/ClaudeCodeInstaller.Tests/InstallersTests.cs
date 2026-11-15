using System.Text;
using System.Text.Json.Nodes;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Installers;
using ClaudeCodeInstaller.Tests.TestHelpers;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Tests;

public sealed class InstallersTests
{
    [Fact]
    public async Task SoftwareInstallerService_InstallsMissingToolsViaWinget()
    {
        var runner = new FakeProcessRunner()
            .RegisterExecutable("winget.exe", @"C:\FakeWindowsApps\winget.exe");

        var service = new SoftwareInstallerService(runner);
        var config = new InstallerConfig();

        IReadOnlyList<InstallStepResult> results = await service.InstallPrerequisitesAsync(config);

        Assert.Equal(4, results.Count);
        Assert.All(results, static r => Assert.Equal(InstallStatus.Installed, r.Status));

        Assert.Contains(runner.Calls, c => c.Arguments.Take(3).SequenceEqual(["install", "--id", "Git.Git"]));
        Assert.Contains(runner.Calls, c => c.Arguments.Take(3).SequenceEqual(["install", "--id", "Microsoft.PowerShell"]));
        Assert.Contains(runner.Calls, c => c.Arguments.Take(3).SequenceEqual(["install", "--id", "Microsoft.WindowsTerminal"]));
        Assert.Contains(runner.Calls, c => c.Arguments.Take(3).SequenceEqual(["install", "--id", "Microsoft.VisualStudioCode"]));
    }

    [Fact]
    public async Task SoftwareInstallerService_WhenWingetFails_FallsBackToDirectDownloadInstallers()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner()
            .RegisterExecutable("winget.exe", @"C:\FakeWindowsApps\winget.exe")
            .RegisterExecutable("powershell.exe", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe");

        // Simulate winget failing for every package so DirectDownloadFallback is triggered
        runner.When(
            static c => c.FileName.EndsWith("winget.exe", StringComparison.OrdinalIgnoreCase),
            new ProcessResult(1, string.Empty, "Simulated winget source failure"));

        var httpStub = new StubHttpMessageHandler()
            .RegisterJson(
                DirectDownloadFallback.GitLatestReleaseApiUrl,
                """
                {
                  "assets": [
                    { "name": "PortableGit-2.49.0-64-bit.7z.exe", "browser_download_url": "https://downloads.example/PortableGit.7z.exe" },
                    { "name": "Git-2.49.0-64-bit.exe", "browser_download_url": "https://downloads.example/Git-2.49.0-64-bit.exe" }
                  ]
                }
                """)
            .RegisterBytes("https://downloads.example/Git-2.49.0-64-bit.exe", [0x4D, 0x5A, 0x90, 0x00])
            .RegisterJson(
                DirectDownloadFallback.PowerShellLatestReleaseApiUrl,
                """
                {
                  "assets": [
                    { "name": "PowerShell-7.5.0-win-arm64.msi", "browser_download_url": "https://downloads.example/pwsh-arm64.msi" },
                    { "name": "PowerShell-7.5.0-win-x64.msi", "browser_download_url": "https://downloads.example/PowerShell-7.5.0-win-x64.msi" }
                  ]
                }
                """)
            .RegisterBytes("https://downloads.example/PowerShell-7.5.0-win-x64.msi", [0xD0, 0xCF, 0x11, 0xE0])
            .RegisterJson(
                DirectDownloadFallback.WindowsTerminalLatestReleaseApiUrl,
                """
                {
                  "assets": [
                    { "name": "Microsoft.WindowsTerminal_1.22.10731.0_8wekyb3d8bbwe.msixbundle", "browser_download_url": "https://downloads.example/wt.msixbundle" }
                  ]
                }
                """)
            .RegisterBytes("https://downloads.example/wt.msixbundle", [0x50, 0x4B, 0x03, 0x04])
            .RegisterBytes(DefaultValues.VSCodeDownloadUrl, [0x4D, 0x5A, 0x01, 0x02]);

        using var httpClient = new HttpClient(httpStub);
        var service = new SoftwareInstallerService(runner, httpClient, temp.DownloadsPath);
        var config = new InstallerConfig();

        IReadOnlyList<InstallStepResult> results = await service.InstallPrerequisitesAsync(config);

        Assert.Equal(4, results.Count);
        Assert.All(results, static r => Assert.Equal(InstallStatus.Installed, r.Status));

        // Verify silent installer arguments for all 4 direct fallback installers
        Assert.Contains(
            runner.Calls,
            c => c.FileName.EndsWith("Git-2.49.0-64-bit.exe", StringComparison.OrdinalIgnoreCase) &&
                 c.Arguments.SequenceEqual(["/VERYSILENT", "/NORESTART", "/NOCANCEL", "/SP-"]));

        Assert.Contains(
            runner.Calls,
            c => c.FileName.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) &&
                 c.Arguments.Contains("/qn") &&
                 c.Arguments.Any(a => a.EndsWith("PowerShell-7.5.0-win-x64.msi", StringComparison.OrdinalIgnoreCase)));

        Assert.Contains(
            runner.Calls,
            c => c.Arguments.Any(a => a.Contains("Add-AppxPackage", StringComparison.Ordinal) &&
                                      a.Contains("Microsoft.WindowsTerminal_1.22.10731.0_8wekyb3d8bbwe.msixbundle", StringComparison.Ordinal)));

        Assert.Contains(
            runner.Calls,
            c => c.FileName.EndsWith("VSCodeUserSetup-x64.exe", StringComparison.OrdinalIgnoreCase) &&
                 c.Arguments.Contains("/VERYSILENT"));

        // Verify User-Agent header was attached on GitHub API calls
        Assert.All(
            httpStub.Requests,
            static req => Assert.Contains("ClaudeCodeInstaller/1.0", req.UserAgent, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Git-2.49.0-64-bit.exe", true)]
    [InlineData("Git-2.47.1.2-64-bit.exe", true)]
    [InlineData("PortableGit-2.49.0-64-bit.7z.exe", false)]
    [InlineData("MinGit-2.49.0-64-bit.zip", false)]
    [InlineData("Git-2.49.0-32-bit.exe", false)]
    public void IsGit64BitInstallerAsset_MatchesExpectedAssets(string assetName, bool expected)
    {
        Assert.Equal(expected, DirectDownloadFallback.IsGit64BitInstallerAsset(assetName));
    }

    [Theory]
    [InlineData("PowerShell-7.5.0-win-x64.msi", true)]
    [InlineData("PowerShell-7.4.7-win-x64.msi", true)]
    [InlineData("PowerShell-7.5.0-win-arm64.msi", false)]
    [InlineData("PowerShell-7.5.0-win-x86.msi", false)]
    [InlineData("PowerShell-7.5.0-win-x64.zip", false)]
    public void IsPowerShellWinX64MsiAsset_MatchesExpectedAssets(string assetName, bool expected)
    {
        Assert.Equal(expected, DirectDownloadFallback.IsPowerShellWinX64MsiAsset(assetName));
    }

    [Theory]
    [InlineData("Microsoft.WindowsTerminal_1.22.10731.0_8wekyb3d8bbwe.msixbundle", true)]
    [InlineData("Microsoft.WindowsTerminal_1.21.3231.0_8wekyb3d8bbwe.msixbundle", true)]
    [InlineData("Microsoft.WindowsTerminal_1.22.10731.0_8wekyb3d8bbwe.msixbundle_Windows10_PreinstallKit.zip", false)]
    [InlineData("Microsoft.WindowsTerminal_Win10_1.22.10731.0.zip", false)]
    public void IsWindowsTerminalMsixBundleAsset_MatchesExpectedAssets(string assetName, bool expected)
    {
        Assert.Equal(expected, DirectDownloadFallback.IsWindowsTerminalMsixBundleAsset(assetName));
    }

    [Fact]
    public void TrySelectGitHubReleaseAsset_SelectsMatchingAssetFromReleasePayload()
    {
        const string releaseJson = """
            {
              "tag_name": "v2.49.0.windows.1",
              "assets": [
                {
                  "name": "Git-2.49.0-32-bit.exe",
                  "browser_download_url": "https://github.com/git-for-windows/git/releases/download/v2.49.0/Git-2.49.0-32-bit.exe"
                },
                {
                  "name": "PortableGit-2.49.0-64-bit.7z.exe",
                  "browser_download_url": "https://github.com/git-for-windows/git/releases/download/v2.49.0/PortableGit-2.49.0-64-bit.7z.exe"
                },
                {
                  "name": "Git-2.49.0-64-bit.exe",
                  "browser_download_url": "https://github.com/git-for-windows/git/releases/download/v2.49.0/Git-2.49.0-64-bit.exe"
                }
              ]
            }
            """;

        bool matched = DirectDownloadFallback.TrySelectGitHubReleaseAsset(
            releaseJson,
            DirectDownloadFallback.IsGit64BitInstallerAsset,
            out string assetName,
            out string downloadUrl);

        Assert.True(matched);
        Assert.Equal("Git-2.49.0-64-bit.exe", assetName);
        Assert.Equal("https://github.com/git-for-windows/git/releases/download/v2.49.0/Git-2.49.0-64-bit.exe", downloadUrl);
    }

    [Fact]
    public async Task TerminalProfileConfigurator_SetsPowerShell7DefaultProfileAndIdempotentlyAppendsCccShortcuts()
    {
        using var temp = new TempDirectoryScope();
        var configurator = new TerminalProfileConfigurator(temp.LocalAppDataPath, temp.DocumentsPath);

        string wtSettingsPath = configurator.StoreWindowsTerminalSettingsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(wtSettingsPath)!);

        // Include JSON comments and trailing commas to verify lenient parsing
        const string initialWtSettings = """
            {
              // User Windows Terminal settings
              "defaultProfile": "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}",
              "copyFormatting": "none",
              "profiles": {
                "defaults": {
                  "font": { "face": "Cascadia Mono" }
                },
                "list": [
                  {
                    "guid": "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}",
                    "name": "Windows PowerShell",
                    "hidden": false,
                  },
                  {
                    "guid": "{574e775e-4f2a-5b96-ac1e-a2962a402336}",
                    "name": "PowerShell",
                    "source": "Windows.Terminal.PowershellCore",
                    "hidden": false,
                  },
                ]
              }
            }
            """;

        File.WriteAllText(wtSettingsPath, initialWtSettings, Encoding.UTF8);

        // Seed existing PowerShell profile content to verify non-destructive append
        Directory.CreateDirectory(Path.GetDirectoryName(configurator.PowerShellProfilePath)!);
        File.WriteAllText(configurator.PowerShellProfilePath, "Set-PSReadLineOption -EditMode Windows\n", Encoding.UTF8);

        var config = new InstallerConfig();

        // First run: updates both WT defaultProfile and PS7 $PROFILE
        InstallStepResult firstResult = await configurator.ConfigureAsync(config);
        Assert.Equal(InstallStatus.Installed, firstResult.Status);

        JsonObject updatedWt = JsonNode.Parse(File.ReadAllText(wtSettingsPath, Encoding.UTF8))!.AsObject();
        Assert.Equal(
            TerminalProfileConfigurator.BuiltInPowerShellCoreGuid,
            updatedWt["defaultProfile"]?.GetValue<string>());
        Assert.Equal("none", updatedWt["copyFormatting"]?.GetValue<string>());
        Assert.Equal(
            "Cascadia Mono",
            updatedWt["profiles"]?["defaults"]?["font"]?["face"]?.GetValue<string>());

        string profileAfterFirstRun = File.ReadAllText(configurator.PowerShellProfilePath, Encoding.UTF8);
        Assert.Contains("Set-PSReadLineOption -EditMode Windows", profileAfterFirstRun, StringComparison.Ordinal);
        Assert.Contains(TerminalProfileConfigurator.CccFunctionLine, profileAfterFirstRun, StringComparison.Ordinal);
        Assert.Contains(TerminalProfileConfigurator.CcccFunctionLine, profileAfterFirstRun, StringComparison.Ordinal);

        // Second run: strictly idempotent (AlreadyInstalled, no duplicate functions)
        InstallStepResult secondResult = await configurator.ConfigureAsync(config);
        Assert.Equal(InstallStatus.AlreadyInstalled, secondResult.Status);

        string profileAfterSecondRun = File.ReadAllText(configurator.PowerShellProfilePath, Encoding.UTF8);
        Assert.Equal(profileAfterFirstRun, profileAfterSecondRun);
    }

    [Fact]
    public async Task ClaudeCliInstaller_WhenMissing_InstallsViaPowerShellOrFallbackChainInTempProfile()
    {
        using var temp = new TempDirectoryScope();
        string fakeClaudePath = Path.Combine(temp.UserProfilePath, ".local", "bin", "claude.exe");

        var runner = new FakeProcessRunner()
            .RegisterExecutable("pwsh", @"C:\Program Files\PowerShell\7\pwsh.exe")
            .RegisterExecutable("winget.exe", @"C:\FakeWindowsApps\winget.exe");

        // PowerShell script fails -> CMD installer fails -> winget succeeds and materializes fake claude.exe
        runner.When(
            static c => c.FileName.EndsWith("pwsh.exe", StringComparison.OrdinalIgnoreCase),
            new ProcessResult(1, string.Empty, "TLS handshake failed"));

        runner.When(
            static c => c.FileName.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase),
            new ProcessResult(22, string.Empty, "curl 404"));

        runner.When(
            c => c.FileName.EndsWith("winget.exe", StringComparison.OrdinalIgnoreCase),
            _ =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fakeClaudePath)!);
                File.WriteAllBytes(fakeClaudePath, [0x4D, 0x5A]);
                runner.RegisterExecutable("claude", fakeClaudePath);
                return new ProcessResult(0, "Successfully installed", string.Empty);
            });

        runner.When(
            static c => c.Arguments.SequenceEqual(["--version"]),
            new ProcessResult(0, "2.1.99 (Claude Code)\r\n", string.Empty));

        var installer = new ClaudeCliInstaller(runner, temp.UserProfilePath);
        InstallStepResult result = await installer.InstallOrUpdateClaudeAsync(new InstallerConfig());

        Assert.Equal(InstallStatus.Installed, result.Status);
        Assert.Equal("2.1.99 (Claude Code)", result.VersionOrPath);
        Assert.Equal(fakeClaudePath, installer.ResolveClaudeExecutablePath());
    }

    [Fact]
    public async Task ProgramRunAsync_EndToEndSimulatedPipeline_SucceedsInIsolatedTempDirectories()
    {
        using var temp = new TempDirectoryScope();
        string customConfigPath = temp.GetPath("ClaudeCodeInstaller.exe.config");
        ConfigLoader.WriteDefaultConfigTemplate(customConfigPath);

        string fakeClaudeExe = Path.Combine(temp.UserProfilePath, ".local", "bin", "claude.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fakeClaudeExe)!);
        File.WriteAllBytes(fakeClaudeExe, [0x4D, 0x5A]);

        var runner = new FakeProcessRunner()
            .RegisterExecutable("git", @"C:\Program Files\Git\cmd\git.exe")
            .RegisterExecutable("pwsh", @"C:\Program Files\PowerShell\7\pwsh.exe")
            .RegisterExecutable("wt", @"C:\FakeApps\wt.exe")
            .RegisterExecutable("code", @"C:\FakeApps\code.cmd")
            .RegisterExecutable("claude", fakeClaudeExe);

        runner.When(
            static c => c.Arguments.SequenceEqual(["update"]),
            new ProcessResult(0, "Claude Code is already up to date.", string.Empty));
        runner.When(
            static c => c.Arguments.SequenceEqual(["--version"]),
            new ProcessResult(0, "2.1.100 (Claude Code)", string.Empty));
        runner.When(
            static c => c.Arguments.SequenceEqual(["plugin", "marketplace", "list"]),
            new ProcessResult(0, string.Empty, string.Empty));
        runner.When(
            static c => c.Arguments.SequenceEqual(["plugin", "list", "--json"]),
            new ProcessResult(0, "[]", string.Empty));

        string[] args =
        [
            "--config", customConfigPath,
            "--api-key", "simulated-e2e-token-123456",
            "--unattended"
        ];

        int exitCode = await Program.RunAsync(
            args,
            processRunner: runner,
            userProfilePath: temp.UserProfilePath,
            localAppDataPath: temp.LocalAppDataPath,
            documentsPath: temp.DocumentsPath);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(Path.Combine(temp.UserProfilePath, ".claude", "settings.json")));
        Assert.True(File.Exists(Path.Combine(temp.UserProfilePath, ".claude.json")));
        Assert.True(File.Exists(Path.Combine(temp.DocumentsPath, "PowerShell", "Microsoft.PowerShell_profile.ps1")));
    }

    [Fact]
    public async Task ProgramRunAsync_WhenClaudeCliFailsInRealMode_ReturnsExitCode1()
    {
        using var temp = new TempDirectoryScope();
        string customConfigPath = temp.GetPath("ClaudeCodeInstaller.exe.config");
        ConfigLoader.WriteDefaultConfigTemplate(customConfigPath);

        var runner = new FakeProcessRunner
        {
            DefaultResult = new ProcessResult(1, string.Empty, "Simulated failure")
        };

        string[] args =
        [
            "--config", customConfigPath,
            "--api-key", "simulated-fail-token-123456",
            "--skip-prereqs",
            "--unattended"
        ];

        int exitCode = await Program.RunAsync(
            args,
            processRunner: runner,
            userProfilePath: temp.UserProfilePath,
            localAppDataPath: temp.LocalAppDataPath,
            documentsPath: temp.DocumentsPath);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task SoftwareInstallerService_InUpdateOnlyMode_UpgradesInstalledAndSkipsMissingPrerequisites()
    {
        var runner = new FakeProcessRunner()
            .RegisterExecutable("winget.exe", @"C:\FakeWindowsApps\winget.exe")
            .RegisterExecutable("git", @"C:\Program Files\Git\cmd\git.exe")
            .RegisterExecutable("pwsh", @"C:\Program Files\PowerShell\7\pwsh.exe");

        // Git is already at latest version (0x8A15002B), PowerShell upgrades (exit 0)
        runner.When(
            static c => c.Arguments.Take(3).SequenceEqual(["upgrade", "--id", "Git.Git"]),
            new ProcessResult(WingetHelper.NoApplicableUpgradeExitCode, string.Empty, string.Empty));

        runner.When(
            static c => c.Arguments.Take(3).SequenceEqual(["upgrade", "--id", "Microsoft.PowerShell"]),
            new ProcessResult(0, "Successfully installed", string.Empty));

        var service = new SoftwareInstallerService(runner);
        var config = new InstallerConfig { UpdateOnly = true };

        IReadOnlyList<InstallStepResult> results = await service.InstallPrerequisitesAsync(config);

        Assert.Equal(InstallStatus.AlreadyInstalled, results[0].Status);
        Assert.Equal(InstallStatus.Updated, results[1].Status);
        Assert.Equal(InstallStatus.Skipped, results[2].Status);
        Assert.Equal(InstallStatus.Skipped, results[3].Status);
    }

    [Fact]
    public async Task ProgramRunAsync_DryRunHelpGenerateConfigAndCancellation_BehaveAsExpected()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner();

        // 1. --help -> returns 0
        int helpCode = await Program.RunAsync(
            ["--help"],
            processRunner: runner,
            userProfilePath: temp.UserProfilePath);
        Assert.Equal(0, helpCode);

        // 2. --generate-config -> writes file and returns 0
        string generatedConfig = temp.GetPath("GeneratedFromCli.exe.config");
        int genCode = await Program.RunAsync(
            ["--generate-config", generatedConfig],
            processRunner: runner,
            userProfilePath: temp.UserProfilePath);
        Assert.Equal(0, genCode);
        Assert.True(File.Exists(generatedConfig));

        // 3. --dry-run --unattended -> returns 0, writes zero files in temp profile, spawns zero processes
        int dryRunCode = await Program.RunAsync(
            ["--config", generatedConfig, "--dry-run", "--unattended"],
            processRunner: runner,
            userProfilePath: temp.UserProfilePath,
            localAppDataPath: temp.LocalAppDataPath,
            documentsPath: temp.DocumentsPath);
        Assert.Equal(0, dryRunCode);
        Assert.Empty(runner.Calls);
        Assert.Empty(Directory.GetFileSystemEntries(temp.UserProfilePath));

        // 4. Pre-cancelled token -> returns 130
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        int cancelCode = await Program.RunAsync(
            ["--dry-run", "--unattended"],
            processRunner: runner,
            userProfilePath: temp.UserProfilePath,
            externalCancellationToken: cts.Token);
        Assert.Equal(130, cancelCode);
    }

    [Fact]
    public void PathRefresherAndConsoleUi_PureHelpersWorkDeterministically()
    {
        Assert.True(PathRefresher.ContainsDirectory(@"C:\Tools\Bin\;D:\Other", @"c:/tools/bin"));
        Assert.False(PathRefresher.ContainsDirectory(@"C:\Tools\Bin2", @"C:\Tools\Bin"));

        string merged = PathRefresher.MergePathStrings(@"C:\One;C:\Two\", @"c:\one;D:\Three");
        Assert.Equal(@"C:\One;C:\Two\;D:\Three", merged);

        Assert.Equal(string.Empty, ConsoleUi.MaskSecret(null));
        Assert.Equal("********", ConsoleUi.MaskSecret("shortkey"));
        Assert.Equal("abcd********wxyz", ConsoleUi.MaskSecret("abcdefghijklmnopqrstwxyz"));
    }
}
