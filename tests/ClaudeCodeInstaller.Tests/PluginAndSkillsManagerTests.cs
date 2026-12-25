using ClaudeCodeInstaller.Claude;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Tests.TestHelpers;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Tests;

public sealed class PluginAndSkillsManagerTests
{
    private const string FakeClaudeExe = @"D:\fake\bin\claude.exe";

    [Fact]
    public async Task SyncMarketplacesAndPluginsAsync_AddsMissingMarketplacesRefreshesRunsUtarnFirstAndManagesScopes()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner()
            .RegisterExecutable("claude", FakeClaudeExe);

        // Marketplace list returns empty -> all 3 configured marketplaces are missing and must be added
        runner.When(
            static c => c.Arguments.SequenceEqual(["plugin", "marketplace", "list"]),
            new ProcessResult(0, "Configured marketplaces:\n  ❯ claude-plugins-official (anthropics/claude-plugins-official)\n", string.Empty));

        // Installed plugins JSON covers:
        // 1) done@done -> installed in "user" scope, enabled: true => should UPDATE only
        // 2) superpowers@claude-plugins-official -> installed in "user" scope, enabled: false => should UPDATE + ENABLE
        // 3) playwright@claude-plugins-official -> installed ONLY in "local" scope => should INSTALL in "user" scope
        // 4) gopls-lsp@claude-plugins-official -> installed in "user" scope, enabled: true => configured disabled => should DISABLE
        // 5) jdtls-lsp@claude-plugins-official -> installed in "user" scope, enabled: false => already disabled => should NOT call disable
        const string installedPluginsJson = """
            [
              { "id": "done@done", "scope": "user", "enabled": true },
              { "id": "superpowers@claude-plugins-official", "scope": "user", "enabled": false },
              { "id": "playwright@claude-plugins-official", "scope": "local", "enabled": true },
              { "id": "gopls-lsp@claude-plugins-official", "scope": "user", "enabled": true },
              { "id": "jdtls-lsp@claude-plugins-official", "scope": "user", "enabled": false }
            ]
            """;

        runner.When(
            static c => c.Arguments.SequenceEqual(["plugin", "list", "--json"]),
            new ProcessResult(0, installedPluginsJson, string.Empty));

        // Intentionally place utarn-skills@utarn AFTER other plugins to prove it is prioritized first
        var config = new InstallerConfig
        {
            Marketplaces =
            [
                new MarketplaceDefinition("utarn", "utarn/engineer-skills"),
                new MarketplaceDefinition("done", "handgemacht-ai/done")
            ],
            EnabledPlugins =
            [
                "done@done",
                "superpowers@claude-plugins-official",
                "playwright@claude-plugins-official",
                "brightdata-plugin@claude-plugins-official",
                "utarn-skills@utarn"
            ],
            DisabledPlugins =
            [
                "gopls-lsp@claude-plugins-official",
                "jdtls-lsp@claude-plugins-official",
                "ruby-lsp@claude-plugins-official"
            ]
        };

        var manager = new PluginAndSkillsManager(runner, temp.UserProfilePath);
        PluginSyncSummary summary = await manager.SyncMarketplacesAndPluginsAsync(config, FakeClaudeExe);

        Assert.Empty(summary.Warnings);
        Assert.Equal(2, summary.MarketplacesAddedOrChecked);
        Assert.True(summary.MarketplacesUpdated);

        // Installed in user scope: utarn-skills@utarn, playwright (was local-only), brightdata-plugin,
        // and the configured-disabled ruby-lsp plugin (installed then disabled)
        Assert.Equal(
            [
                "utarn-skills@utarn",
                "playwright@claude-plugins-official",
                "brightdata-plugin@claude-plugins-official",
                "ruby-lsp@claude-plugins-official"
            ],
            summary.InstalledPlugins);

        // Updated in user scope: done@done, superpowers, gopls-lsp, jdtls-lsp
        Assert.Equal(
            [
                "done@done",
                "superpowers@claude-plugins-official",
                "gopls-lsp@claude-plugins-official",
                "jdtls-lsp@claude-plugins-official"
            ],
            summary.UpdatedPlugins);

        // Disabled in user scope: gopls-lsp (was enabled) and ruby-lsp (newly installed, installed enabled by default)
        Assert.Equal(
            [
                "gopls-lsp@claude-plugins-official",
                "ruby-lsp@claude-plugins-official"
            ],
            summary.DisabledPlugins);

        IReadOnlyList<RecordedProcessCall> calls = runner.Calls;

        // 1. Verify both missing marketplaces were added with --scope user
        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "marketplace", "add", "utarn/engineer-skills", "--scope", "user"]));
        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "marketplace", "add", "handgemacht-ai/done", "--scope", "user"]));

        // 2. Verify 'claude plugin marketplace update' ran AFTER marketplace additions and BEFORE plugin install/update
        int lastMarketplaceAddIdx = calls
            .Select((call, idx) => (call, idx))
            .Where(x => x.call.Arguments.Take(3).SequenceEqual(["plugin", "marketplace", "add"]))
            .Max(x => x.idx);

        int marketplaceUpdateIdx = calls
            .Select((call, idx) => (call, idx))
            .Single(x => x.call.Arguments.SequenceEqual(["plugin", "marketplace", "update"]))
            .idx;

        List<(RecordedProcessCall Call, int Index)> pluginMutations = calls
            .Select((call, idx) => (call, idx))
            .Where(x => x.call.Arguments.Count >= 3 &&
                        x.call.Arguments[0] == "plugin" &&
                        x.call.Arguments[1] is "install" or "update" or "enable" or "disable")
            .ToList();

        Assert.True(marketplaceUpdateIdx > lastMarketplaceAddIdx);
        Assert.True(pluginMutations[0].Index > marketplaceUpdateIdx);

        // 3. Verify utarn-skills@utarn ran FIRST among all plugin install/update operations
        Assert.Equal(
            ["plugin", "install", "utarn-skills@utarn", "--scope", "user", "-y"],
            pluginMutations[0].Call.Arguments);

        // 4. Verify exact CLI invocations for install, update, enable, and disable
        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "update", "done@done", "--scope", "user", "-y"]));
        Assert.DoesNotContain(calls, c => c.Arguments.SequenceEqual(["plugin", "enable", "done@done", "--scope", "user"]));

        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "update", "superpowers@claude-plugins-official", "--scope", "user", "-y"]));
        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "enable", "superpowers@claude-plugins-official", "--scope", "user"]));

        // Local-only plugin gets installed at user scope
        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "install", "playwright@claude-plugins-official", "--scope", "user", "-y"]));

        // Missing plugin gets installed at user scope
        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "install", "brightdata-plugin@claude-plugins-official", "--scope", "user", "-y"]));

        // Configured disabled plugins
        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "install", "ruby-lsp@claude-plugins-official", "--scope", "user", "-y"]));
        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "update", "gopls-lsp@claude-plugins-official", "--scope", "user", "-y"]));
        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "update", "jdtls-lsp@claude-plugins-official", "--scope", "user", "-y"]));
        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "disable", "gopls-lsp@claude-plugins-official", "--scope", "user"]));
        Assert.Contains(calls, c => c.Arguments.SequenceEqual(["plugin", "disable", "ruby-lsp@claude-plugins-official", "--scope", "user"]));
        Assert.DoesNotContain(calls, c => c.Arguments.SequenceEqual(["plugin", "disable", "jdtls-lsp@claude-plugins-official", "--scope", "user"]));
    }

    [Fact]
    public async Task SyncMarketplacesAndPluginsAsync_SkipsAlreadyRegisteredMarketplaces()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner()
            .RegisterExecutable("claude", FakeClaudeExe);

        runner.When(
            static c => c.Arguments.SequenceEqual(["plugin", "marketplace", "list"]),
            new ProcessResult(
                0,
                """
                Configured marketplaces:
                  ❯ utarn
                    Source: GitHub (utarn/engineer-skills)
                """,
                string.Empty));

        runner.When(
            static c => c.Arguments.SequenceEqual(["plugin", "list", "--json"]),
            new ProcessResult(0, "[]", string.Empty));

        var config = new InstallerConfig
        {
            EnabledPlugins = [],
            DisabledPlugins = []
        };

        var manager = new PluginAndSkillsManager(runner, temp.UserProfilePath);
        PluginSyncSummary summary = await manager.SyncMarketplacesAndPluginsAsync(config, FakeClaudeExe);

        Assert.Equal(2, summary.MarketplacesAddedOrChecked);
        Assert.DoesNotContain(runner.Calls, c => c.Arguments.SequenceEqual(["plugin", "marketplace", "add", "utarn/engineer-skills", "--scope", "user"]));
        Assert.Contains(runner.Calls, c => c.Arguments.SequenceEqual(["plugin", "marketplace", "add", "handgemacht-ai/done", "--scope", "user"]));
    }

    [Fact]
    public async Task SyncMarketplacesAndPluginsAsync_WhenDryRunTrue_SpawnsZeroProcesses()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner()
            .RegisterExecutable("claude", FakeClaudeExe);

        var config = new InstallerConfig
        {
            DryRun = true
        };

        var manager = new PluginAndSkillsManager(runner, temp.UserProfilePath);
        PluginSyncSummary summary = await manager.SyncMarketplacesAndPluginsAsync(config, FakeClaudeExe);

        Assert.Empty(runner.Calls);
        Assert.Equal(0, summary.MarketplacesAddedOrChecked);
        Assert.False(summary.MarketplacesUpdated);
        Assert.Empty(summary.InstalledPlugins);
        Assert.Empty(summary.UpdatedPlugins);
    }

    [Fact]
    public void ParseInstalledPluginsJson_HandlesWrappedObjectAndMapShapesDefensively()
    {
        const string wrappedJson = """
            {
              "plugins": [
                { "name": "utarn-skills", "marketplace": "utarn", "scope": "user", "isEnabled": true },
                { "pluginId": "done@done", "scope": "local", "enabled": "false" }
              ]
            }
            """;

        List<InstalledPluginInfo> wrappedParsed = PluginAndSkillsManager.ParseInstalledPluginsJson(wrappedJson, out string? warn1);
        Assert.Null(warn1);
        Assert.Equal(
            [
                new InstalledPluginInfo("utarn-skills@utarn", "user", true),
                new InstalledPluginInfo("done@done", "local", false)
            ],
            wrappedParsed);

        const string mapJson = """
            {
              "pyright-lsp@claude-plugins-official": { "scope": "user", "enabled": true },
              "gopls-lsp@claude-plugins-official": false
            }
            """;

        List<InstalledPluginInfo> mapParsed = PluginAndSkillsManager.ParseInstalledPluginsJson(mapJson, out string? warn2);
        Assert.Null(warn2);
        Assert.Equal(
            [
                new InstalledPluginInfo("pyright-lsp@claude-plugins-official", "user", true),
                new InstalledPluginInfo("gopls-lsp@claude-plugins-official", "user", false)
            ],
            mapParsed);
    }
}
