using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Installers;
using ClaudeCodeInstaller.Tests.TestHelpers;
using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Tests;

public sealed class ShellCustomizationServiceTests
{
    [Fact]
    public async Task ShellCustomizationService_InstallsFontOhMyPoshThemeAndConfiguresBothProfiles()
    {
        using var temp = new TempDirectoryScope();
        string profile = temp.UserProfilePath;
        string localAppData = temp.LocalAppDataPath;
        string documents = temp.DocumentsPath;

        Directory.CreateDirectory(Path.Combine(documents, "PowerShell"));
        string ps7Profile = Path.Combine(documents, "PowerShell", "Microsoft.PowerShell_profile.ps1");
        File.WriteAllText(ps7Profile, "# old\noh-my-posh init pwsh --config \"$HOME\\.config\\oh-my-posh\\old.omp.json\" | Invoke-Expression\n");

        byte[] zipBytes = CreateZipWithEntry("CaskaydiaCoveNerdFont-Regular.ttf", [0x00, 0x01, 0x00, 0x00])
            .Concat(CreateZipWithEntry("CaskaydiaCoveNerdFont-Bold.ttf", [0x00, 0x01, 0x00, 0x00]))
            .ToArray();
        // Build a single zip containing both font files.
        string sourceDir = temp.EnsureSubdirectory("font-src");
        File.WriteAllBytes(Path.Combine(sourceDir, "CaskaydiaCoveNerdFont-Regular.ttf"), [0x00, 0x01, 0x00, 0x00]);
        File.WriteAllBytes(Path.Combine(sourceDir, "CaskaydiaCoveNerdFont-Bold.ttf"), [0x00, 0x01, 0x00, 0x00]);
        string zipPath = temp.GetPath("CascadiaCode.zip");
        ZipFile.CreateFromDirectory(sourceDir, zipPath);
        zipBytes = await File.ReadAllBytesAsync(zipPath);

        var handler = new StubHttpMessageHandler()
            .RegisterJson(
                ShellCustomizationService.NerdFontsLatestReleaseApiUrl,
                """
                { "assets": [ { "name": "CascadiaCode.zip", "browser_download_url": "https://downloads.example/CascadiaCode.zip" } ] }
                """)
            .RegisterBytes("https://downloads.example/CascadiaCode.zip", zipBytes)
            .RegisterJson(ShellCustomizationService.OhMyPoshThemeUrl, "{\"version\":4,\"blocks\":[]}");
        using var httpClient = new HttpClient(handler);

        var runner = new FakeProcessRunner()
            .RegisterExecutable("winget.exe", @"C:\FakeWindowsApps\winget.exe");
        var service = new ShellCustomizationService(runner, httpClient, profile, localAppData, documents, allowSystemWrites: true);

        InstallStepResult result = await service.InstallAndConfigureAsync(new InstallerConfig());
        Assert.Equal(InstallStatus.Installed, result.Status);
        Assert.True(File.Exists(Path.Combine(service.UserFontsDirectory, "CaskaydiaCoveNerdFont-Regular.ttf")));
        Assert.True(File.Exists(service.ThemePath));
        string ps7Content = File.ReadAllText(ps7Profile);
        Assert.Contains(ShellCustomizationService.OhMyPoshInitLine, ps7Content);
        Assert.DoesNotContain("old.omp.json", ps7Content);
        string ps5Content = File.ReadAllText(service.WindowsPowerShellProfilePath);
        Assert.Contains(ShellCustomizationService.OhMyPoshInitLine, ps5Content);
        Assert.Contains(runner.Calls, c => c.Arguments.Contains("JanDeDobbeleer.OhMyPosh"));

        runner.RegisterExecutable("oh-my-posh", @"C:\FakeApps\oh-my-posh.exe");
        InstallStepResult second = await service.InstallAndConfigureAsync(new InstallerConfig());
        Assert.Equal(InstallStatus.AlreadyInstalled, second.Status);
    }

    [Fact]
    public async Task ShellCustomizationService_DryRun_DoesNotSpawnProcessesOrWriteFiles()
    {
        using var temp = new TempDirectoryScope();
        var runner = new FakeProcessRunner();
        using var httpClient = new HttpClient(new StubHttpMessageHandler());
        var service = new ShellCustomizationService(runner, httpClient, temp.UserProfilePath, temp.LocalAppDataPath, temp.DocumentsPath);

        InstallStepResult result = await service.InstallAndConfigureAsync(new InstallerConfig { DryRun = true });

        Assert.Equal(InstallStatus.DryRun, result.Status);
        Assert.Empty(runner.Calls);
        Assert.Empty(Directory.GetFileSystemEntries(temp.DocumentsPath));
    }

    private static byte[] CreateZipWithEntry(string entryName, byte[] content)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryName);
            using Stream s = entry.Open();
            s.Write(content);
        }
        return ms.ToArray();
    }
}
