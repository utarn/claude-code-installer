using System.Text;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.DeepSeek;
using ClaudeCodeInstaller.Installers;
using ClaudeCodeInstaller.Tests.TestHelpers;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Tests;

public sealed class DeepSeekHarnessServiceTests
{
    private const string FakeDshPath = @"C:\Users\Test\AppData\Roaming\npm\dsh.cmd";

    [Fact]
    public async Task InstallAndConfigure_InstallsDshConfiguresOpenRouterMirrorsSkillsAndLsp()
    {
        using var temp = new TempDirectoryScope();
        string profile = temp.UserProfilePath;

        CreateClaudeSkill(profile, ".claude/skills/find-docs/SKILL.md", "find-docs", "Retrieves library docs.");
        CreateClaudeSkill(profile, ".claude/plugins/cache/utarn/skills/utarn-skill/SKILL.md", "utarn-skill", "Engineer skill.");
        Directory.CreateDirectory(Path.Combine(profile, ".claude", "rules"));
        File.WriteAllText(
            Path.Combine(profile, ".claude", "rules", "web-search.md"),
            "# Web Search Rule\n\nUse bdata for web searches.\n");

        string dshPath = Path.Combine(temp.RootPath, "npm-bin", "dsh.cmd");
        Directory.CreateDirectory(Path.GetDirectoryName(dshPath)!);
        File.WriteAllText(dshPath, "stub");

        var runner = new FakeProcessRunner()
            .RegisterExecutable("node", @"C:\Program Files\nodejs\node.exe")
            .RegisterExecutable("npm", @"C:\Program Files\nodejs\npm.cmd")
            .RegisterExecutable("pnpm", @"C:\Program Files\nodejs\pnpm.cmd")
            .RegisterExecutable("typescript-language-server", @"C:\Users\Test\AppData\Roaming\npm\typescript-language-server.cmd")
            .RegisterExecutable("pyright-langserver", @"C:\Users\Test\AppData\Roaming\npm\pyright-langserver.cmd");

        runner.When(
            static c => c.FileName.EndsWith("node.exe", StringComparison.OrdinalIgnoreCase) &&
                        c.Arguments.SequenceEqual(["--version"]),
            new ProcessResult(0, "v24.22.3\r\n", string.Empty));
        runner.When(
            static c => c.FileName.EndsWith("npm.cmd", StringComparison.OrdinalIgnoreCase) &&
                        c.Arguments.Take(2).SequenceEqual(["install", "-g"]),
            _ =>
            {
                runner.RegisterExecutable("dsh", dshPath);
                return new ProcessResult(0, "added 1 package", string.Empty);
            });
        runner.When(
            static c => c.FileName.EndsWith("dsh.cmd", StringComparison.OrdinalIgnoreCase) &&
                        c.Arguments.SequenceEqual(["--version"]),
            new ProcessResult(0, "0.3.0-rc.4\n", string.Empty));

        var config = new InstallerConfig
        {
            OpenRouterApiKey = "sk-or-test-key-123456789",
            DefaultOpusModel = "thinkingmachines/inkling-2-small:floor",
            DefaultSonnetModel = "deepseek/deepseek-v4.1-flash-1214:floor",
            DefaultHaikuModel = "deepseek/deepseek-v4.1-flash-1214:floor",
            SubagentModel = "deepseek/deepseek-v4.1-flash-1214:floor",
            Unattended = true
        };

        var service = new DeepSeekHarnessService(runner, profile, allowSystemWrites: false);
        InstallStepResult result = await service.InstallAndConfigureAsync(config, fallbackApiKey: null);

        Assert.True(result.IsSuccess);
        Assert.Equal(InstallStatus.Installed, result.Status);

        string patchPath = service.GetProfilePatchPath("web");
        Assert.Equal(patchPath, result.VersionOrPath);
        Assert.True(File.Exists(patchPath));

        string patch = File.ReadAllText(patchPath);
        Assert.Contains("id: openrouter-provider", patch);
        Assert.Contains("'@deepseek-ai/dsh-llm-pi-ai/provider'", patch);
        Assert.Contains("provider: openrouter", patch);
        Assert.Contains("apiKeyEnv: OPENROUTER_API_KEY", patch);
        Assert.Contains("api: openai-completions", patch);
        Assert.Contains("baseURL: https://openrouter.ai/api/v1", patch);
        Assert.Contains("- id: deepseek/deepseek-v4.1-flash-1214:floor", patch);
        Assert.Contains("- id: thinkingmachines/inkling-2-small:floor", patch);
        Assert.Contains("id: agent-default-model", patch);
        Assert.Contains("model: deepseek/deepseek-v4.1-flash-1214:floor", patch);
        Assert.Contains("id: lsp-stdio", patch);
        Assert.Contains("command: typescript-language-server", patch);
        Assert.Contains("command: pyright-langserver", patch);
        Assert.Contains("'.ts': typescript", patch);
        Assert.Contains("'.py': python", patch);
        Assert.Contains("id: tool-lsp", patch);
        Assert.Contains(DeepSeekConfigFiles.ManagedLspStart, patch);
        Assert.Contains(DeepSeekConfigFiles.ManagedLspEnd, patch);

        string credentials = File.ReadAllText(service.CredentialsFilePath);
        Assert.Contains("version: 1", credentials);
        Assert.Contains("refs:", credentials);
        Assert.Contains("OPENROUTER_API_KEY: sk-or-test-key-123456789", credentials);

        Assert.True(File.Exists(Path.Combine(service.SkillsDirectoryPath, "find-docs", "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(service.SkillsDirectoryPath, "utarn-skill", "SKILL.md")));
        string webSearchSkill = File.ReadAllText(Path.Combine(service.SkillsDirectoryPath, "web-search.md"));
        Assert.StartsWith("---", webSearchSkill);
        Assert.Contains("name: web-search", webSearchSkill);
        Assert.Contains("description:", webSearchSkill);
        Assert.Contains("Use bdata for web searches.", webSearchSkill);
        Assert.True(File.Exists(service.SyncManifestPath));

        Assert.Contains(
            runner.Calls,
            c => c.FileName.EndsWith("dsh.cmd", StringComparison.OrdinalIgnoreCase) &&
                 c.Arguments.SequenceEqual(
                 [
                     "plugin", "--profile", "web", "add",
                     "@deepseek-ai/dsh-lsp@0.3.0-rc.4",
                     "@deepseek-ai/dsh-lsp-stdio@0.3.0-rc.4",
                     "@deepseek-ai/dsh-tool-lsp@0.3.0-rc.4"
                 ]));
    }

    [Fact]
    public async Task InstallAndConfigure_PreservesExistingProviderCredentialsAndUserSkills()
    {
        using var temp = new TempDirectoryScope();
        string profile = temp.UserProfilePath;
        string claudeSkill = Path.Combine(profile, ".claude", "skills", "find-docs", "SKILL.md");
        CreateClaudeSkill(profile, ".claude/skills/find-docs/SKILL.md", "find-docs", "Claude version.");

        var service = new DeepSeekHarnessService(
            new FakeProcessRunner()
                .RegisterExecutable("node", @"C:\Program Files\nodejs\node.exe")
                .RegisterExecutable("npm", @"C:\Program Files\nodejs\npm.cmd")
                .RegisterExecutable("dsh", FakeDshPath),
            profile,
            allowSystemWrites: false);

        string patchPath = service.GetProfilePatchPath("web");
        Directory.CreateDirectory(Path.GetDirectoryName(patchPath)!);
        File.WriteAllText(
            patchPath,
            """
            # personal settings
            - id: llm-pi-ai
              config:
                providers:
                  openrouter:
                    apiKeyEnv: OPENROUTER_API_KEY
                    models:
                      - id: my/manual-model
            """);

        Directory.CreateDirectory(Path.GetDirectoryName(service.CredentialsFilePath)!);
        File.WriteAllText(
            service.CredentialsFilePath,
            """
            version: 1

            refs:
              DEEPSEEK_API_KEY: sk-deep-existing
            """);

        string existingDshSkill = Path.Combine(service.SkillsDirectoryPath, "find-docs", "SKILL.md");
        Directory.CreateDirectory(Path.GetDirectoryName(existingDshSkill)!);
        File.WriteAllText(existingDshSkill, "user dsh version");

        var config = new InstallerConfig
        {
            OpenRouterApiKey = "sk-or-new-key-987654321",
            Unattended = true
        };

        InstallStepResult result = await service.InstallAndConfigureAsync(config);

        Assert.True(result.IsSuccess);

        string patch = File.ReadAllText(patchPath);
        Assert.Contains("# personal settings", patch);
        Assert.Contains("- id: my/manual-model", patch);
        Assert.DoesNotContain("id: openrouter-provider", patch);
        Assert.Contains("id: agent-default-model", patch);

        string credentials = File.ReadAllText(service.CredentialsFilePath);
        Assert.Contains("DEEPSEEK_API_KEY: sk-deep-existing", credentials);
        Assert.Contains("OPENROUTER_API_KEY: sk-or-new-key-987654321", credentials);

        Assert.Equal("user dsh version", File.ReadAllText(existingDshSkill));
        Assert.True(Directory.Exists(Path.Combine(service.DshHomePath, "backups")));
        Assert.True(File.Exists(claudeSkill));
    }

    [Fact]
    public async Task InstallAndConfigure_DryRun_WritesNothingAndSpawnsNothing()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner();
        var service = new DeepSeekHarnessService(runner, temp.UserProfilePath, allowSystemWrites: false);

        InstallStepResult result = await service.InstallAndConfigureAsync(
            new InstallerConfig { DryRun = true, Unattended = true });

        Assert.Equal(InstallStatus.DryRun, result.Status);
        Assert.Empty(runner.Calls);
        Assert.False(Directory.Exists(service.DshHomePath));
    }

    [Fact]
    public async Task InstallAndConfigure_UnattendedWithoutKey_WritesProviderButNoCredentials()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner()
            .RegisterExecutable("node", @"C:\Program Files\nodejs\node.exe")
            .RegisterExecutable("npm", @"C:\Program Files\nodejs\npm.cmd")
            .RegisterExecutable("dsh", FakeDshPath);

        var service = new DeepSeekHarnessService(runner, temp.UserProfilePath, allowSystemWrites: false);
        InstallStepResult result = await service.InstallAndConfigureAsync(
            new InstallerConfig { Unattended = true });

        Assert.True(result.IsSuccess);
        Assert.False(File.Exists(service.CredentialsFilePath));
        Assert.Contains("id: openrouter-provider", File.ReadAllText(service.GetProfilePatchPath("web")));
    }

    [Fact]
    public async Task InstallAndConfigure_ReusesFallbackSkOrKeyInUnattendedMode()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner()
            .RegisterExecutable("node", @"C:\Program Files\nodejs\node.exe")
            .RegisterExecutable("npm", @"C:\Program Files\nodejs\npm.cmd")
            .RegisterExecutable("dsh", FakeDshPath);

        var service = new DeepSeekHarnessService(runner, temp.UserProfilePath, allowSystemWrites: false);
        InstallStepResult result = await service.InstallAndConfigureAsync(
            new InstallerConfig { Unattended = true },
            fallbackApiKey: "sk-or-fallback-key-123456");

        Assert.True(result.IsSuccess);
        string credentials = File.ReadAllText(service.CredentialsFilePath);
        Assert.Contains("OPENROUTER_API_KEY: sk-or-fallback-key-123456", credentials);
    }

    [Fact]
    public async Task InstallAndConfigure_RerunIsIdempotentAndKeepsManualProviderEdits()
    {
        using var temp = new TempDirectoryScope();
        string profile = temp.UserProfilePath;
        string dshPath = Path.Combine(temp.RootPath, "npm-bin", "dsh.cmd");
        Directory.CreateDirectory(Path.GetDirectoryName(dshPath)!);
        File.WriteAllText(dshPath, "stub");

        var runner = new FakeProcessRunner()
            .RegisterExecutable("node", @"C:\Program Files\nodejs\node.exe")
            .RegisterExecutable("npm", @"C:\Program Files\nodejs\npm.cmd")
            .RegisterExecutable("pnpm", @"C:\Program Files\nodejs\pnpm.cmd")
            .RegisterExecutable("dsh", dshPath)
            .RegisterExecutable("typescript-language-server", @"C:\Users\Test\AppData\Roaming\npm\typescript-language-server.cmd");

        runner.When(
            static c => c.FileName.EndsWith("dsh.cmd", StringComparison.OrdinalIgnoreCase) &&
                        c.Arguments.SequenceEqual(["--version"]),
            new ProcessResult(0, "0.3.0-rc.4\n", string.Empty));

        var config = new InstallerConfig
        {
            OpenRouterApiKey = "sk-or-rerun-key-123456",
            Unattended = true
        };

        var service = new DeepSeekHarnessService(runner, profile, allowSystemWrites: false);
        Assert.True((await service.InstallAndConfigureAsync(config)).IsSuccess);

        string patchPath = service.GetProfilePatchPath("web");
        string firstPatch = File.ReadAllText(patchPath);
        string editedPatch = firstPatch.Replace(
            "baseURL: https://openrouter.ai/api/v1",
            "baseURL: https://manual.example/v1",
            StringComparison.Ordinal);
        File.WriteAllText(patchPath, editedPatch);

        Assert.True((await service.InstallAndConfigureAsync(config)).IsSuccess);

        string secondPatch = File.ReadAllText(patchPath);
        Assert.Contains("baseURL: https://manual.example/v1", secondPatch);
        Assert.Equal(1, CountOccurrences(secondPatch, "id: openrouter-provider"));
        Assert.Equal(1, CountOccurrences(secondPatch, "id: agent-default-model"));
        Assert.Equal(1, CountOccurrences(secondPatch, "id: lsp-stdio"));
        Assert.Equal(1, CountOccurrences(secondPatch, DeepSeekConfigFiles.ManagedLspStart));
    }

    [Fact]
    public void UpsertCredentialRef_UpdatesKeyAndPreservesOtherRefsCommentsAndRecords()
    {
        const string existing = """
            version: 1

            refs:
              DEEPSEEK_API_KEY: sk-deep
              OPENROUTER_API_KEY: old-key
              # keep this comment

            records:
              llm-pi-ai/openai-codex:
                kind: api-key
            """;

        string updated = DeepSeekConfigFiles.UpsertCredentialRef(existing, "OPENROUTER_API_KEY", "sk-or-new");

        Assert.Contains("DEEPSEEK_API_KEY: sk-deep", updated);
        Assert.Contains("OPENROUTER_API_KEY: sk-or-new", updated);
        Assert.DoesNotContain("old-key", updated);
        Assert.Contains("# keep this comment", updated);
        Assert.Contains("records:", updated);
        Assert.Contains("llm-pi-ai/openai-codex:", updated);
        Assert.Equal("sk-or-new", DeepSeekConfigFiles.ReadCredentialRef(updated, "OPENROUTER_API_KEY"));
    }

    [Fact]
    public void UpsertCredentialRef_AddsRefsSectionWhenMissing()
    {
        string updated = DeepSeekConfigFiles.UpsertCredentialRef("version: 1\n", "OPENROUTER_API_KEY", "sk-or-key");

        Assert.Equal("version: 1", updated.Split('\n')[0]);
        Assert.Contains("refs:\n  OPENROUTER_API_KEY: sk-or-key", updated);
        Assert.Equal("sk-or-key", DeepSeekConfigFiles.ReadCredentialRef(updated, "OPENROUTER_API_KEY"));
    }

    [Fact]
    public void IsNodeVersionSupportedByDsh_MatchesEngineRange()
    {
        Assert.False(DeepSeekHarnessService.IsNodeVersionSupportedByDsh(new Version(24, 22, 2)));
        Assert.True(DeepSeekHarnessService.IsNodeVersionSupportedByDsh(new Version(24, 22, 3)));
        Assert.True(DeepSeekHarnessService.IsNodeVersionSupportedByDsh(new Version(24, 23, 0)));
        Assert.False(DeepSeekHarnessService.IsNodeVersionSupportedByDsh(new Version(25, 0, 0)));
        Assert.False(DeepSeekHarnessService.IsNodeVersionSupportedByDsh(new Version(26, 13, 0)));
        Assert.True(DeepSeekHarnessService.IsNodeVersionSupportedByDsh(new Version(26, 13, 1)));
        Assert.True(DeepSeekHarnessService.IsNodeVersionSupportedByDsh(new Version(27, 0, 0)));
    }

    [Fact]
    public async Task Uninstall_RemovesSyncedSkillsAndManagedLspBlock()
    {
        using var temp = new TempDirectoryScope();
        string profile = temp.UserProfilePath;
        CreateClaudeSkill(profile, ".claude/skills/find-docs/SKILL.md", "find-docs", "Docs.");

        string dshPath = Path.Combine(temp.RootPath, "npm-bin", "dsh.cmd");
        Directory.CreateDirectory(Path.GetDirectoryName(dshPath)!);
        File.WriteAllText(dshPath, "stub");

        var runner = new FakeProcessRunner()
            .RegisterExecutable("node", @"C:\Program Files\nodejs\node.exe")
            .RegisterExecutable("npm", @"C:\Program Files\nodejs\npm.cmd")
            .RegisterExecutable("pnpm", @"C:\Program Files\nodejs\pnpm.cmd")
            .RegisterExecutable("typescript-language-server", @"C:\Users\Test\AppData\Roaming\npm\typescript-language-server.cmd");
        runner.When(
            static c => c.FileName.EndsWith("npm.cmd", StringComparison.OrdinalIgnoreCase) &&
                        c.Arguments.Take(2).SequenceEqual(["install", "-g"]),
            _ =>
            {
                runner.RegisterExecutable("dsh", dshPath);
                return new ProcessResult(0, "ok", string.Empty);
            });
        runner.When(
            static c => c.FileName.EndsWith("dsh.cmd", StringComparison.OrdinalIgnoreCase) &&
                        c.Arguments.SequenceEqual(["--version"]),
            new ProcessResult(0, "0.3.0-rc.4\n", string.Empty));

        var service = new DeepSeekHarnessService(runner, profile, allowSystemWrites: false);
        var config = new InstallerConfig { OpenRouterApiKey = "sk-or-uninstall-key-123", Unattended = true };
        Assert.True((await service.InstallAndConfigureAsync(config)).IsSuccess);

        string patchPath = service.GetProfilePatchPath("web");
        Assert.Contains(DeepSeekConfigFiles.ManagedLspStart, File.ReadAllText(patchPath));

        InstallStepResult uninstall = await service.UninstallAsync(config);

        Assert.True(uninstall.IsSuccess);
        Assert.False(Directory.Exists(Path.Combine(service.SkillsDirectoryPath, "find-docs")));
        Assert.DoesNotContain(DeepSeekConfigFiles.ManagedLspStart, File.ReadAllText(patchPath));
        Assert.Contains("id: openrouter-provider", File.ReadAllText(patchPath));
        Assert.False(File.Exists(service.InstallerMarkerPath));
    }

    private static void CreateClaudeSkill(string profile, string relativePath, string name, string description)
    {
        string fullPath = Path.Combine(profile, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(
            fullPath,
            $"---\nname: {name}\ndescription: {description}\n---\n\nSkill body for {name}.\n",
            Encoding.UTF8);
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
