using ClaudeCodeInstaller.Claude;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Installers;
using ClaudeCodeInstaller.Tests.TestHelpers;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Tests;

public sealed class AntigravityCliServiceTests
{
    [Fact]
    public async Task AntigravityCliService_InstallAndSync_CopiesSkillsRulesAndImportsPlugins()
    {
        using var temp = new TempDirectoryScope();
        string profile = temp.UserProfilePath;
        string localAppData = temp.LocalAppDataPath;
        Directory.CreateDirectory(Path.Combine(profile, ".claude", "skills", "find-docs"));
        File.WriteAllText(Path.Combine(profile, ".claude", "skills", "find-docs", "SKILL.md"), "skill body");
        Directory.CreateDirectory(Path.Combine(profile, ".claude", "rules"));
        File.WriteAllText(Path.Combine(profile, ".claude", "rules", "model-routing.md"), "route body");
        Directory.CreateDirectory(Path.Combine(profile, ".claude", "plugins"));
        string agyExe = Path.Combine(localAppData, "agy", "bin", "agy.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(agyExe)!);
        File.WriteAllBytes(agyExe, [0x4D, 0x5A]);

        var runner = new FakeProcessRunner()
            .RegisterExecutable("agy", agyExe);

        var service = new AntigravityCliService(runner, profile, localAppData, allowSystemWrites: true);
        InstallStepResult result = await service.InstallAndSyncAsync(new InstallerConfig());

        Assert.True(result.IsSuccess);
        Assert.True(File.Exists(Path.Combine(profile, ".gemini", "config", "skills", "find-docs", "SKILL.md")));
        string rule = File.ReadAllText(Path.Combine(profile, ".gemini", "config", "rules", "model-routing.md"));
        Assert.Contains("trigger: always_on", rule);
        Assert.Contains(runner.Calls, c => c.Arguments.SequenceEqual(["plugin", "import", "claude", "--force"]));
    }

    [Fact]
    public async Task AntigravityCliService_DryRun_DoesNotSpawnProcessesOrWriteFiles()
    {
        using var temp = new TempDirectoryScope();
        string profile = temp.UserProfilePath;
        string root = temp.GetPath("root");
        var runner = new FakeProcessRunner();
        var service = new AntigravityCliService(runner, profile, temp.LocalAppDataPath);

        InstallStepResult result = await service.InstallAndSyncAsync(new InstallerConfig { DryRun = true });

        Assert.Equal(InstallStatus.DryRun, result.Status);
        Assert.Empty(runner.Calls);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task AntigravityCliService_InstallFailed_DoesNotSyncOrWriteMarker()
    {
        using var temp = new TempDirectoryScope();
        string profile = temp.UserProfilePath;
        string localAppData = temp.LocalAppDataPath;
        var runner = new FakeProcessRunner()
            .RegisterExecutable("pwsh", @"C:\Program Files\PowerShell\7\pwsh.exe");
        runner.When(
            static c => c.FileName.EndsWith("pwsh.exe", StringComparison.OrdinalIgnoreCase),
            new ProcessResult(1, string.Empty, "install failed"));

        var service = new AntigravityCliService(runner, profile, localAppData, allowSystemWrites: true);
        InstallStepResult result = await service.InstallAndSyncAsync(new InstallerConfig());

        Assert.Equal(InstallStatus.Failed, result.Status);
        Assert.False(File.Exists(Path.Combine(localAppData, "agy", ".installed-by-claude-code-installer")));
    }

    [Fact]
    public async Task AntigravityCliService_Uninstall_RemovesOnlyItemsItCreated()
    {
        using var temp = new TempDirectoryScope();
        string profile = temp.UserProfilePath;
        string localAppData = temp.LocalAppDataPath;
        Directory.CreateDirectory(Path.Combine(profile, ".claude", "skills", "new-skill"));
        File.WriteAllText(Path.Combine(profile, ".claude", "skills", "new-skill", "SKILL.md"), "new");
        Directory.CreateDirectory(Path.Combine(profile, ".claude", "skills", "existing-skill"));
        File.WriteAllText(Path.Combine(profile, ".claude", "skills", "existing-skill", "SKILL.md"), "claude version");
        string existingAgySkill = Path.Combine(profile, ".gemini", "config", "skills", "existing-skill");
        Directory.CreateDirectory(existingAgySkill);
        File.WriteAllText(Path.Combine(existingAgySkill, "SKILL.md"), "antigravity version");

        string agyExe = Path.Combine(localAppData, "agy", "bin", "agy.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(agyExe)!);
        File.WriteAllBytes(agyExe, [0x4D, 0x5A]);
        var runner = new FakeProcessRunner().RegisterExecutable("agy", agyExe);
        var service = new AntigravityCliService(runner, profile, localAppData, allowSystemWrites: true);

        Assert.True((await service.InstallAndSyncAsync(new InstallerConfig())).IsSuccess);
        Assert.True(File.Exists(Path.Combine(profile, ".gemini", "config", "skills", "new-skill", "SKILL.md")));
        Assert.Equal("antigravity version", File.ReadAllText(Path.Combine(existingAgySkill, "SKILL.md")));

        Assert.True((await service.UninstallAsync(new InstallerConfig())).IsSuccess);
        Assert.False(Directory.Exists(Path.Combine(profile, ".gemini", "config", "skills", "new-skill")));
        Assert.True(File.Exists(Path.Combine(existingAgySkill, "SKILL.md")));
    }
}
