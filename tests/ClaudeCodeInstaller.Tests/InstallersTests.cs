using System.IO.Compression;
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
    public async Task SoftwareInstallerService_InstallsMissingToolsViaWingetAndNpm()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner()
            .RegisterExecutable("winget.exe", @"C:\FakeWindowsApps\winget.exe")
            .RegisterExecutable("npm", @"C:\Program Files\nodejs\npm.cmd");

        var service = new SoftwareInstallerService(runner, localAppDataDirectory: temp.LocalAppDataPath);
        var config = new InstallerConfig();

        IReadOnlyList<InstallStepResult> results = await service.InstallPrerequisitesAsync(config);

        Assert.Equal(8, results.Count);
        Assert.All(results, static r => Assert.Equal(InstallStatus.Installed, r.Status));

        Assert.Contains(runner.Calls, c => c.Arguments.Take(3).SequenceEqual(["install", "--id", "Git.Git"]));
        Assert.Contains(runner.Calls, c => c.Arguments.Take(3).SequenceEqual(["install", "--id", "Microsoft.PowerShell"]));
        Assert.Contains(runner.Calls, c => c.Arguments.Take(3).SequenceEqual(["install", "--id", "Microsoft.WindowsTerminal"]));
        Assert.Contains(runner.Calls, c => c.Arguments.Take(3).SequenceEqual(["install", "--id", "Microsoft.VisualStudioCode"]));
        Assert.Contains(runner.Calls, c => c.Arguments.Take(3).SequenceEqual(["install", "--id", "OpenJS.NodeJS.LTS"]));
        Assert.Contains(runner.Calls, c => c.Arguments.Take(3).SequenceEqual(["install", "--id", "GitHub.cli"]));
        Assert.Contains(runner.Calls, c => c.Arguments.Take(3).SequenceEqual(["install", "--id", "GLab.GLab"]));
        Assert.Contains(runner.Calls, c => c.Arguments.SequenceEqual(["install", "-g", "@brightdata/cli"]));
    }

    [Fact]
    public async Task SoftwareInstallerService_WhenWingetFails_FallsBackToDirectDownloadInstallers()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner()
            .RegisterExecutable("winget.exe", @"C:\FakeWindowsApps\winget.exe")
            .RegisterExecutable("powershell.exe", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe")
            .RegisterExecutable("npm", @"C:\Program Files\nodejs\npm.cmd");

        // Simulate winget failing for every package so DirectDownloadFallback is triggered
        runner.When(
            static c => c.FileName.EndsWith("winget.exe", StringComparison.OrdinalIgnoreCase),
            new ProcessResult(1, string.Empty, "Simulated winget source failure"));

        byte[] fakeGlabZipBytes = CreateZipWithEntry("bin/glab.exe", [0x4D, 0x5A, 0x90, 0x00]);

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
            .RegisterBytes(DefaultValues.VSCodeDownloadUrl, [0x4D, 0x5A, 0x01, 0x02])
            .RegisterJson(
                DirectDownloadFallback.NodeJsDistIndexUrl,
                """
                [
                  { "version": "v25.0.0", "lts": false },
                  { "version": "v24.14.0", "lts": "Krypton" }
                ]
                """)
            .RegisterBytes("https://nodejs.org/dist/v24.14.0/node-v24.14.0-x64.msi", [0xD0, 0xCF, 0x11, 0xE0])
            .RegisterJson(
                DirectDownloadFallback.GitHubCliLatestReleaseApiUrl,
                """
                {
                  "assets": [
                    { "name": "gh_2.106.0_windows_amd64.msi", "browser_download_url": "https://downloads.example/gh_2.106.0_windows_amd64.msi" }
                  ]
                }
                """)
            .RegisterBytes("https://downloads.example/gh_2.106.0_windows_amd64.msi", [0xD0, 0xCF, 0x11, 0xE0])
            .RegisterJson(
                DirectDownloadFallback.GitLabCliLatestReleaseApiUrl,
                """
                {
                  "assets": {
                    "links": [
                      { "name": "glab_1.133.0_windows_amd64.zip", "direct_asset_url": "https://downloads.example/glab_1.133.0_windows_amd64.zip" }
                    ]
                  }
                }
                """)
            .RegisterBytes("https://downloads.example/glab_1.133.0_windows_amd64.zip", fakeGlabZipBytes);

        using var httpClient = new HttpClient(httpStub);
        var service = new SoftwareInstallerService(runner, httpClient, temp.DownloadsPath, temp.LocalAppDataPath);
        var config = new InstallerConfig();

        IReadOnlyList<InstallStepResult> results = await service.InstallPrerequisitesAsync(config);

        Assert.Equal(8, results.Count);
        Assert.All(results, static r => Assert.Equal(InstallStatus.Installed, r.Status));

        // Verify silent installer arguments for direct fallback installers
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

        Assert.Contains(
            runner.Calls,
            c => c.FileName.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) &&
                 c.Arguments.Any(a => a.EndsWith("node-v24.14.0-x64.msi", StringComparison.OrdinalIgnoreCase)));

        Assert.Contains(
            runner.Calls,
            c => c.FileName.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) &&
                 c.Arguments.Any(a => a.EndsWith("gh_2.106.0_windows_amd64.msi", StringComparison.OrdinalIgnoreCase)));

        // Verify glab.exe was extracted from the GitLab release ZIP into temp LocalAppData
        Assert.True(File.Exists(Path.Combine(temp.LocalAppDataPath, "Programs", "glab", "glab.exe")));

        // Verify bdata was installed globally via npm
        Assert.Contains(runner.Calls, c => c.Arguments.SequenceEqual(["install", "-g", "@brightdata/cli"]));

        // Verify User-Agent header was attached on HTTP API calls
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
            TerminalProfileConfigurator.NerdFontFace,
            updatedWt["profiles"]?["defaults"]?["font"]?["face"]?.GetValue<string>());
        foreach (JsonNode? profile in updatedWt["profiles"]?["list"]!.AsArray()!)
        {
            Assert.Equal(
                TerminalProfileConfigurator.NerdFontFace,
                profile?["font"]?["face"]?.GetValue<string>());
        }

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
    public async Task TerminalProfileConfigurator_CreatesWindowsTerminalSettingsWhenMissingAndFallsBackToBuiltInPowerShell7Guid()
    {
        using var temp = new TempDirectoryScope();
        var configurator = new TerminalProfileConfigurator(temp.LocalAppDataPath, temp.DocumentsPath);

        string wtAliasPath = Path.Combine(temp.LocalAppDataPath, "Microsoft", "WindowsApps", "wt.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(wtAliasPath)!);
        File.WriteAllBytes(wtAliasPath, [0]);

        var config = new InstallerConfig();
        InstallStepResult result = await configurator.ConfigureAsync(config);
        Assert.Equal(InstallStatus.Installed, result.Status);

        string settingsPath = configurator.StoreWindowsTerminalSettingsPath;
        Assert.True(File.Exists(settingsPath));
        JsonObject created = JsonNode.Parse(File.ReadAllText(settingsPath, Encoding.UTF8))!.AsObject();
        Assert.Equal(
            TerminalProfileConfigurator.BuiltInPowerShellCoreGuid,
            created["defaultProfile"]?.GetValue<string>());
        Assert.Equal(
            TerminalProfileConfigurator.NerdFontFace,
            created["profiles"]?["defaults"]?["font"]?["face"]?.GetValue<string>());

        // Existing settings without a listed PowerShell 7 profile still get the built-in PS7 GUID.
        string unpackagedPath = configurator.UnpackagedWindowsTerminalSettingsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(unpackagedPath)!);
        File.WriteAllText(unpackagedPath, """
            {
              "defaultProfile": "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}",
              "profiles": {
                "defaults": {},
                "list": [
                  { "guid": "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}", "name": "Windows PowerShell" }
                ]
              }
            }
            """, Encoding.UTF8);

        InstallStepResult secondResult = await configurator.ConfigureAsync(config);
        Assert.Equal(InstallStatus.Installed, secondResult.Status);
        JsonObject updated = JsonNode.Parse(File.ReadAllText(unpackagedPath, Encoding.UTF8))!.AsObject();
        Assert.Equal(
            TerminalProfileConfigurator.BuiltInPowerShellCoreGuid,
            updated["defaultProfile"]?.GetValue<string>());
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
            .RegisterExecutable("node", @"C:\Program Files\nodejs\node.exe")
            .RegisterExecutable("npm", @"C:\Program Files\nodejs\npm.cmd")
            .RegisterExecutable("gh", @"C:\Program Files\GitHub CLI\gh.exe")
            .RegisterExecutable("glab", @"C:\FakeApps\glab.exe")
            .RegisterExecutable("bdata", @"C:\FakeApps\bdata.cmd")
            .RegisterExecutable("claude", fakeClaudeExe);

        string fakeDsh = Path.Combine(temp.RootPath, "npm-bin", "dsh.cmd");
        Directory.CreateDirectory(Path.GetDirectoryName(fakeDsh)!);
        File.WriteAllText(fakeDsh, "stub");

        runner.When(
            static c => c.FileName.EndsWith("claude.exe", StringComparison.OrdinalIgnoreCase) &&
                        c.Arguments.SequenceEqual(["update"]),
            new ProcessResult(0, "Claude Code is already up to date.", string.Empty));
        runner.When(
            static c => c.FileName.EndsWith("claude.exe", StringComparison.OrdinalIgnoreCase) &&
                        c.Arguments.SequenceEqual(["--version"]),
            new ProcessResult(0, "2.1.100 (Claude Code)", string.Empty));
        runner.When(
            static c => c.FileName.EndsWith("node.exe", StringComparison.OrdinalIgnoreCase) &&
                        c.Arguments.SequenceEqual(["--version"]),
            new ProcessResult(0, "v24.22.3", string.Empty));
        runner.When(
            static c => c.FileName.EndsWith("npm.cmd", StringComparison.OrdinalIgnoreCase) &&
                        c.Arguments.Take(2).SequenceEqual(["install", "-g"]),
            _ =>
            {
                runner.RegisterExecutable("dsh", fakeDsh);
                return new ProcessResult(0, "added 1 package", string.Empty);
            });
        runner.When(
            static c => c.FileName.EndsWith("dsh.cmd", StringComparison.OrdinalIgnoreCase) &&
                        c.Arguments.SequenceEqual(["--version"]),
            new ProcessResult(0, "0.3.0-rc.4", string.Empty));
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
            "--openrouter-api-key", "sk-or-e2e-key-123456789",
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
        string dshPatch = Path.Combine(temp.UserProfilePath, ".dsh", "profiles", "web", "cordis.patch.yml");
        Assert.True(File.Exists(dshPatch));
        Assert.Contains("id: openrouter-provider", File.ReadAllText(dshPatch));
        Assert.True(File.Exists(Path.Combine(temp.UserProfilePath, ".dsh", ".credentials.yaml")));
        Assert.True(File.Exists(Path.Combine(temp.UserProfilePath, ".dsh", "skills", "find-docs", "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(temp.UserProfilePath, ".dsh", "skills", "web-search.md")));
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

        Assert.Equal(8, results.Count);
        Assert.Equal(InstallStatus.AlreadyInstalled, results[0].Status);
        Assert.Equal(InstallStatus.Updated, results[1].Status);
        Assert.Equal(InstallStatus.Skipped, results[2].Status);
        Assert.Equal(InstallStatus.Skipped, results[3].Status);
        Assert.Equal(InstallStatus.Skipped, results[4].Status);
        Assert.Equal(InstallStatus.Skipped, results[5].Status);
        Assert.Equal(InstallStatus.Skipped, results[6].Status);
        Assert.Equal(InstallStatus.Skipped, results[7].Status);
    }

    [Fact]
    public async Task WslInstaller_WhenDisabled_ReturnsSkippedAndSpawnsZeroProcesses()
    {
        var runner = new FakeProcessRunner()
            .RegisterExecutable("wsl.exe", @"C:\Windows\System32\wsl.exe");

        var installer = new WslInstaller(runner);
        var config = new InstallerConfig { InstallWsl = false };

        IReadOnlyList<InstallStepResult> results = await installer.InstallOrConfigureWslAsync(config);

        Assert.Single(results);
        Assert.Equal(InstallStatus.Skipped, results[0].Status);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task WslInstaller_WhenMissing_InstallsWsl2AndUbuntuNonInteractively()
    {
        var runner = new FakeProcessRunner()
            .RegisterExecutable("wsl.exe", @"C:\Windows\System32\wsl.exe");

        runner.When(
            static c => c.Arguments.SequenceEqual(["--version"]),
            new ProcessResult(1, string.Empty, "WSL is not installed."));
        runner.When(
            static c => c.Arguments.SequenceEqual(["--status"]),
            new ProcessResult(1, string.Empty, "WSL is not installed."));
        runner.When(
            static c => c.Arguments.SequenceEqual(["--install", "--no-distribution"]),
            new ProcessResult(0, "Installing Windows Subsystem for Linux...", string.Empty));
        runner.When(
            static c => c.Arguments.SequenceEqual(["--list", "--quiet"]),
            new ProcessResult(0, string.Empty, string.Empty));
        runner.When(
            static c => c.Arguments.SequenceEqual(["--install", "-d", "Ubuntu", "--no-launch"]),
            new ProcessResult(0, "Installing: Ubuntu", string.Empty));

        var installer = new WslInstaller(runner);
        var config = new InstallerConfig
        {
            InstallWsl = true,
            InstallUbuntuWsl = true,
            WslDistroName = "Ubuntu"
        };

        IReadOnlyList<InstallStepResult> results = await installer.InstallOrConfigureWslAsync(config);

        Assert.Equal(2, results.Count);
        Assert.Equal(InstallStatus.Installed, results[0].Status);
        Assert.Equal(InstallStatus.Installed, results[1].Status);
        Assert.Contains(runner.Calls, c => c.Arguments.SequenceEqual(["--install", "--no-distribution"]));
        Assert.Contains(runner.Calls, c => c.Arguments.SequenceEqual(["--set-default-version", "2"]));
        Assert.Contains(runner.Calls, c => c.Arguments.SequenceEqual(["--install", "-d", "Ubuntu", "--no-launch"]));
    }

    [Fact]
    public async Task WslInstaller_WhenAlreadyInstalled_HandlesUtf16LeOutputAndSkipsReinstall()
    {
        var runner = new FakeProcessRunner()
            .RegisterExecutable("wsl.exe", @"C:\Windows\System32\wsl.exe");

        // Simulate raw UTF-16LE NUL-padded output from wsl.exe
        string utf16LikeVersion = string.Join('\0', "WSL version: 2.7.13.0".ToCharArray());
        string utf16LikeList = string.Join('\0', "Ubuntu\r\ndocker-desktop\r\n".ToCharArray());

        runner.When(
            static c => c.Arguments.SequenceEqual(["--version"]),
            new ProcessResult(0, utf16LikeVersion, string.Empty));
        runner.When(
            static c => c.Arguments.SequenceEqual(["--list", "--quiet"]),
            new ProcessResult(0, utf16LikeList, string.Empty));

        var installer = new WslInstaller(runner);
        var config = new InstallerConfig { InstallWsl = true, InstallUbuntuWsl = true };

        IReadOnlyList<InstallStepResult> results = await installer.InstallOrConfigureWslAsync(config);

        Assert.Equal(2, results.Count);
        Assert.Equal(InstallStatus.AlreadyInstalled, results[0].Status);
        Assert.Equal(InstallStatus.AlreadyInstalled, results[1].Status);
        Assert.DoesNotContain(runner.Calls, c => c.Arguments.Contains("--install"));
    }

    [Fact]
    public void WslInstaller_FindMatchingInstalledDistro_MatchesVersionedUbuntuWhenUbuntuRequested()
    {
        List<string> distros = WslInstaller.ParseInstalledDistributions("docker-desktop\r\nUbuntu-24.04\r\n");
        Assert.Equal("Ubuntu-24.04", WslInstaller.FindMatchingInstalledDistro(distros, "Ubuntu"));
        Assert.Null(WslInstaller.FindMatchingInstalledDistro(distros, "Debian"));
    }

    private static byte[] CreateZipWithEntry(string entryPath, byte[] content)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryPath);
            using Stream entryStream = entry.Open();
            entryStream.Write(content, 0, content.Length);
        }

        return ms.ToArray();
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
