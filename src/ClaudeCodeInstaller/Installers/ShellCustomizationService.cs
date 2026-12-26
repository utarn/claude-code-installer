using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClaudeCodeInstaller.Config;
using ClaudeCodeInstaller.Utilities;
using Microsoft.Win32;

namespace ClaudeCodeInstaller.Installers;

/// <summary>
/// Installs the Cascadia Code Nerd Font (CaskaydiaCove NF), installs Oh My Posh, downloads the
/// M365Princess theme, and configures both Windows PowerShell 5.1 and PowerShell 7 profiles.
/// </summary>
public sealed partial class ShellCustomizationService
{
    public const string ComponentName = "Cascadia Code Nerd Font & Oh My Posh";
    public const string NerdFontFace = "CaskaydiaCove NF";
    public const string NerdFontRegularFileName = "CaskaydiaCoveNerdFont-Regular.ttf";
    public const string NerdFontsLatestReleaseApiUrl = "https://api.github.com/repos/ryanoasis/nerd-fonts/releases/latest";
    public const string NerdFontAssetName = "CascadiaCode.zip";
    public const string OhMyPoshWingetId = "JanDeDobbeleer.OhMyPosh";
    public const string OhMyPoshThemeName = "M365Princess";
    public const string OhMyPoshThemeUrl = "https://raw.githubusercontent.com/JanDeDobbeleer/oh-my-posh/main/themes/M365Princess.omp.json";
    public const string OhMyPoshInitLine = "oh-my-posh init pwsh --config \"$HOME\\.config\\oh-my-posh\\M365Princess.omp.json\" | Invoke-Expression";

    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);

    private readonly IProcessRunner _runner;
    private readonly HttpClient _httpClient;
    private readonly WingetHelper _wingetHelper;
    private readonly string _userProfilePath;
    private readonly string _localAppDataPath;
    private readonly string _documentsPath;
    private readonly bool _allowSystemWrites;

    public ShellCustomizationService(
        IProcessRunner processRunner,
        HttpClient? httpClient = null,
        string? userProfilePath = null,
        string? localAppDataPath = null,
        string? documentsPath = null,
        bool allowSystemWrites = true)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _runner = processRunner;
        _httpClient = httpClient ?? CreateDefaultHttpClient();
        _wingetHelper = new WingetHelper(processRunner);
        _userProfilePath = !string.IsNullOrWhiteSpace(userProfilePath)
            ? userProfilePath
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _localAppDataPath = !string.IsNullOrWhiteSpace(localAppDataPath)
            ? localAppDataPath
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string defaultDocuments = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(defaultDocuments))
        {
            defaultDocuments = Path.Combine(_userProfilePath, "Documents");
        }
        _documentsPath = !string.IsNullOrWhiteSpace(documentsPath) ? documentsPath : defaultDocuments;
        _allowSystemWrites = allowSystemWrites;
    }

    public string UserFontsDirectory => Path.Combine(_localAppDataPath, "Microsoft", "Windows", "Fonts");

    public string PowerShell7ProfilePath => Path.Combine(_documentsPath, "PowerShell", "Microsoft.PowerShell_profile.ps1");

    public string WindowsPowerShellProfilePath => Path.Combine(_documentsPath, "WindowsPowerShell", "Microsoft.PowerShell_profile.ps1");

    public string ThemePath => Path.Combine(_userProfilePath, ".config", "oh-my-posh", OhMyPoshThemeName + ".omp.json");

    private static readonly string[] OhMyPoshCandidatePaths =
    [
        @"%LOCALAPPDATA%\Programs\oh-my-posh\bin\oh-my-posh.exe",
        @"%LOCALAPPDATA%\Microsoft\WindowsApps\oh-my-posh.exe"
    ];

    public async Task<InstallStepResult> InstallAndConfigureAsync(
        InstallerConfig config,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!config.InstallShellCustomization)
        {
            return new InstallStepResult(ComponentName, InstallStatus.Skipped, "Skipped by configuration (InstallShellCustomization=false).");
        }

        var details = new List<string>();
        bool anyChange = false;
        bool anyFailure = false;

        bool fontPresent = IsFontInstalled();
        if (fontPresent)
        {
            details.Add("font already installed");
        }
        else if (config.DryRun)
        {
            details.Add($"would download latest {NerdFontAssetName} from Nerd Fonts and install per-user");
        }
        else
        {
            try
            {
                int installedCount = await InstallNerdFontAsync(ct).ConfigureAwait(false);
                anyChange = true;
                details.Add($"installed {installedCount} font file(s)");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                anyFailure = true;
                ConsoleUi.WriteWarning($"Cascadia Code Nerd Font install failed: {ex.Message}");
                details.Add("font install failed");
            }
        }

        string? omp = ResolveOhMyPosh();
        if (omp is not null)
        {
            details.Add("Oh My Posh already installed");
        }
        else if (config.DryRun)
        {
            details.Add($"would install Oh My Posh via winget ({OhMyPoshWingetId})");
        }
        else
        {
            InstallStepResult ompResult = await _wingetHelper.InstallOrUpgradeAsync(
                OhMyPoshWingetId,
                "Oh My Posh",
                upgradeIfPresent: false,
                dryRun: false,
                ct: ct).ConfigureAwait(false);
            if (ompResult.IsSuccess)
            {
                anyChange = true;
                details.Add("installed Oh My Posh");
                RefreshPathIfAllowed();
            }
            else
            {
                anyFailure = true;
                ConsoleUi.WriteWarning($"Oh My Posh winget install failed: {ompResult.Message}");
                details.Add("Oh My Posh install failed");
            }
        }

        bool themeValid = IsThemeFileValid();
        if (themeValid)
        {
            details.Add("theme already present");
        }
        else if (config.DryRun)
        {
            details.Add($"would download {OhMyPoshThemeName}.omp.json");
        }
        else
        {
            try
            {
                await DownloadThemeAsync(ct).ConfigureAwait(false);
                anyChange = true;
                details.Add("downloaded M365Princess theme");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                anyFailure = true;
                ConsoleUi.WriteWarning($"Oh My Posh theme download failed: {ex.Message}");
                details.Add("theme download failed");
            }
        }

        foreach (string profilePath in new[] { PowerShell7ProfilePath, WindowsPowerShellProfilePath })
        {
            bool hasThemeInit = ProfileHasM365PrincessInit(profilePath);
            if (hasThemeInit)
            {
                continue;
            }
            if (config.DryRun)
            {
                details.Add($"would configure {Path.GetFileName(Path.GetDirectoryName(profilePath))} profile with M365Princess");
                anyChange = true;
                continue;
            }
            if (!_allowSystemWrites) continue;
            try
            {
                ConfigureProfile(profilePath);
                anyChange = true;
                details.Add($"configured {Path.GetFileName(Path.GetDirectoryName(profilePath))} profile");
            }
            catch (Exception ex)
            {
                anyFailure = true;
                ConsoleUi.WriteWarning($"Could not configure PowerShell profile '{profilePath}': {ex.Message}");
            }
        }

        string message = string.Join("; ", details) + ".";
        if (config.DryRun)
        {
            ConsoleUi.WriteInfo($"[DryRun] {ComponentName}: {message}");
            return new InstallStepResult(ComponentName, InstallStatus.DryRun, message);
        }
        if (anyFailure)
        {
            ConsoleUi.WriteWarning($"{ComponentName}: {message}");
            return new InstallStepResult(ComponentName, InstallStatus.Failed, message);
        }
        ConsoleUi.WriteSuccess($"{ComponentName}: {message}");
        return new InstallStepResult(
            ComponentName,
            anyChange ? InstallStatus.Installed : InstallStatus.AlreadyInstalled,
            message);
    }

    private bool IsFontInstalled()
    {
        if (File.Exists(Path.Combine(UserFontsDirectory, NerdFontRegularFileName)))
        {
            return true;
        }
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Fonts");
            if (key is null) return false;
            string fontsRoot = Path.GetFullPath(UserFontsDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (string valueName in key.GetValueNames())
            {
                if (!valueName.Contains("CaskaydiaCove", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (key.GetValue(valueName) is not string registeredPath || string.IsNullOrWhiteSpace(registeredPath))
                {
                    continue;
                }
                try
                {
                    string fullPath = Path.GetFullPath(registeredPath);
                    if (fullPath.StartsWith(fontsRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath))
                    {
                        return true;
                    }
                }
                catch
                {
                    // Ignore malformed registry paths.
                }
            }
        }
        catch
        {
            // Ignore registry probe failures.
        }
        return false;
    }

    private async Task<int> InstallNerdFontAsync(CancellationToken ct)
    {
        string releaseJson = await GetStringAsync(NerdFontsLatestReleaseApiUrl, ct).ConfigureAwait(false);
        string? downloadUrl = null;
        using (JsonDocument doc = JsonDocument.Parse(releaseJson))
        {
            if (doc.RootElement.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assets.EnumerateArray())
                {
                    string? name = asset.TryGetProperty("name", out JsonElement n) ? n.GetString() : null;
                    string? url = asset.TryGetProperty("browser_download_url", out JsonElement u) ? u.GetString() : null;
                    if (string.Equals(name, NerdFontAssetName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(url))
                    {
                        downloadUrl = url;
                        break;
                    }
                }
            }
        }
        if (downloadUrl is null)
        {
            throw new InvalidOperationException($"Could not find asset '{NerdFontAssetName}' in the latest Nerd Fonts release.");
        }

        string zipPath = await DownloadAsync(downloadUrl, NerdFontAssetName, ct).ConfigureAwait(false);
        string extractDir = Path.Combine(Path.GetTempPath(), "ClaudeCodeInstaller", "nerd-font-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(extractDir);
        try
        {
            ZipFile.ExtractToDirectory(zipPath, extractDir);
            Directory.CreateDirectory(UserFontsDirectory);
            var installed = new List<string>();
            foreach (string ttf in Directory.GetFiles(extractDir, "*.ttf", SearchOption.AllDirectories))
            {
                string dest = Path.Combine(UserFontsDirectory, Path.GetFileName(ttf));
                File.Copy(ttf, dest, overwrite: true);
                RegisterUserFont(dest);
                installed.Add(dest);
            }
            if (installed.Count == 0)
            {
                throw new InvalidOperationException("The CascadiaCode Nerd Font archive contained no .ttf files.");
            }
            return installed.Count;
        }
        finally
        {
            try { if (Directory.Exists(extractDir)) Directory.Delete(extractDir, recursive: true); } catch { }
        }
    }

    private static void RegisterUserFont(string fontFilePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        string fullName = ReadFontFullName(fontFilePath) ?? Path.GetFileNameWithoutExtension(fontFilePath);
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Fonts", writable: true);
        key.SetValue($"{fullName} (TrueType)", fontFilePath, RegistryValueKind.String);
    }

    private static string? ReadFontFullName(string ttfPath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(ttfPath);
            if (bytes.Length < 12) return null;
            int numTables = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4, 2));
            for (int i = 0; i < numTables; i++)
            {
                int rec = 12 + i * 16;
                if (rec + 16 > bytes.Length) break;
                if (bytes[rec] != 'n' || bytes[rec + 1] != 'a' || bytes[rec + 2] != 'm' || bytes[rec + 3] != 'e') continue;
                uint tableOffset = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(rec + 8, 4));
                if (tableOffset + 6 > bytes.Length) continue;
                int count = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan((int)tableOffset + 2, 2));
                int stringOffset = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan((int)tableOffset + 4, 2));
                int stringsBase = (int)tableOffset + stringOffset;
                string? best = null;
                int bestScore = -1;
                for (int j = 0; j < count; j++)
                {
                    int r = (int)tableOffset + 6 + j * 12;
                    if (r + 12 > bytes.Length) break;
                    int platform = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(r, 2));
                    int encoding = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(r + 2, 2));
                    int language = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(r + 4, 2));
                    int nameId = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(r + 6, 2));
                    int length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(r + 8, 2));
                    int offset = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(r + 10, 2));
                    if (nameId != 4) continue;
                    int start = stringsBase + offset;
                    if (start + length > bytes.Length) continue;
                    string value;
                    int score;
                    if (platform == 3)
                    {
                        value = Encoding.BigEndianUnicode.GetString(bytes, start, length);
                        score = language == 0x0409 ? 3 : 2;
                    }
                    else if (platform == 1)
                    {
                        value = Encoding.Latin1.GetString(bytes, start, length);
                        score = 1;
                    }
                    else
                    {
                        continue;
                    }
                    value = value.Trim('\0').Trim();
                    if (!string.IsNullOrWhiteSpace(value) && score > bestScore)
                    {
                        best = value;
                        bestScore = score;
                    }
                }
                return best;
            }
        }
        catch
        {
            // Fall back to filename when the font table cannot be parsed.
        }
        return null;
    }

    private string? ResolveOhMyPosh() =>
        _runner.FindExecutable("oh-my-posh", OhMyPoshCandidatePaths.Select(Environment.ExpandEnvironmentVariables));

    private bool IsThemeFileValid()
    {
        if (!File.Exists(ThemePath)) return false;
        try
        {
            using JsonDocument _ = JsonDocument.Parse(File.ReadAllText(ThemePath, Encoding.UTF8));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task DownloadThemeAsync(CancellationToken ct)
    {
        string themeJson = await GetStringAsync(OhMyPoshThemeUrl, ct).ConfigureAwait(false);
        using JsonDocument _ = JsonDocument.Parse(themeJson);
        Directory.CreateDirectory(Path.GetDirectoryName(ThemePath)!);
        string tmp = ThemePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(tmp, themeJson, new UTF8Encoding(false), ct).ConfigureAwait(false);
        File.Move(tmp, ThemePath, overwrite: true);
    }

    private static bool ProfileHasM365PrincessInit(string profilePath)
    {
        if (!File.Exists(profilePath)) return false;
        string content = File.ReadAllText(profilePath, Encoding.UTF8);
        return content.Contains("oh-my-posh init", StringComparison.OrdinalIgnoreCase) &&
               content.Contains(OhMyPoshThemeName, StringComparison.OrdinalIgnoreCase);
    }

    private static void ConfigureProfile(string profilePath)
    {
        string? dir = Path.GetDirectoryName(profilePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        string content = File.Exists(profilePath) ? File.ReadAllText(profilePath, Encoding.UTF8) : string.Empty;

        MatchCollection matches = OhMyPoshInitRegex().Matches(content);
        if (matches.Count > 0)
        {
            content = OhMyPoshInitRegex().Replace(content, OhMyPoshInitLine);
        }
        else
        {
            if (!string.IsNullOrEmpty(content) && !content.EndsWith('\n')) content += Environment.NewLine;
            if (!string.IsNullOrEmpty(content)) content += Environment.NewLine;
            content += "# Oh My Posh" + Environment.NewLine + OhMyPoshInitLine + Environment.NewLine;
        }

        File.WriteAllText(profilePath, content, new UTF8Encoding(false));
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

    private void RefreshPathIfAllowed()
    {
        if (!_allowSystemWrites) return;
        try { PathRefresher.RefreshProcessPath(); } catch { }
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = DownloadTimeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ClaudeCodeInstaller/1.0");
        return client;
    }

    [GeneratedRegex(@"(?m)^[ \t]*oh-my-posh[ \t]+init[ \t]+(?:pwsh|powershell)\b[^\r\n]*$", RegexOptions.IgnoreCase)]
    private static partial Regex OhMyPoshInitRegex();
}
