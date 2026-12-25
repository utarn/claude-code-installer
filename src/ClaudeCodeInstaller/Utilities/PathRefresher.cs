using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClaudeCodeInstaller.Utilities;

/// <summary>
/// Refreshes the current process <c>PATH</c> from Windows Machine and User registry hives
/// and safely appends missing directories to <c>HKCU\Environment\Path</c>.
/// </summary>
public static class PathRefresher
{
    private const string MachineEnvironmentSubKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string UserEnvironmentSubKey = @"Environment";
    private const string PathValueName = "Path";

    private static readonly nint HwndBroadcast = 0xffff;
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint BroadcastTimeoutMs = 2000;

    /// <summary>
    /// Reads <c>HKLM</c> and <c>HKCU</c> <c>Path</c> values (expanding environment variables),
    /// merges them with the current session <c>PATH</c>, and updates the current process <c>PATH</c>.
    /// </summary>
    public static string RefreshProcessPath()
    {
        string machinePath = ReadExpandedRegistryPath(Registry.LocalMachine, MachineEnvironmentSubKey);
        string userPath = ReadExpandedRegistryPath(Registry.CurrentUser, UserEnvironmentSubKey);
        string currentProcessPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

        string merged = MergePathStrings(machinePath, userPath, currentProcessPath);
        Environment.SetEnvironmentVariable("PATH", merged, EnvironmentVariableTarget.Process);
        return merged;
    }

    /// <summary>
    /// Ensures <paramref name="dirPath"/> is present in <c>HKCU\Environment\Path</c> and in the current
    /// process <c>PATH</c>. Returns <see langword="true"/> if the directory was missing from user <c>Path</c>
    /// (and added, or would be added when <paramref name="dryRun"/> is <see langword="true"/>);
    /// returns <see langword="false"/> if already present.
    /// </summary>
    public static bool EnsureUserPathContains(string dirPath, bool dryRun = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dirPath);

        string trimmedInput = dirPath.Trim().Trim('"');
        string expandedDir = NormalizeDirectoryPath(Environment.ExpandEnvironmentVariables(trimmedInput));

        string rawUserPath = ReadRawUserRegistryPath();
        bool alreadyInUserPath = ContainsDirectory(rawUserPath, expandedDir);

        if (!dryRun)
        {
            EnsureProcessPathContains(expandedDir);
        }

        if (alreadyInUserPath)
        {
            return false;
        }

        if (dryRun)
        {
            return true;
        }

        using RegistryKey envKey = Registry.CurrentUser.CreateSubKey(UserEnvironmentSubKey, writable: true);
        string updatedUserPath = string.IsNullOrWhiteSpace(rawUserPath)
            ? trimmedInput
            : $"{rawUserPath.TrimEnd(';')};{trimmedInput}";

        envKey.SetValue(PathValueName, updatedUserPath, RegistryValueKind.ExpandString);

        RefreshProcessPath();
        EnsureProcessPathContains(expandedDir);
        BroadcastEnvironmentChange();

        return true;
    }

    /// <summary>
    /// Broadcasts <c>WM_SETTINGCHANGE</c> (<c>"Environment"</c>) to top-level windows with a 2000ms timeout.
    /// </summary>
    public static void BroadcastEnvironmentChange()
    {
        try
        {
            _ = SendMessageTimeoutW(
                HwndBroadcast,
                WmSettingChange,
                nuint.Zero,
                "Environment",
                SmtoAbortIfHung,
                BroadcastTimeoutMs,
                out _);
        }
        catch
        {
            // Best-effort notification; ignore failures in headless/sandboxed sessions.
        }
    }

    /// <summary>
    /// Checks whether a semicolon-delimited <c>PATH</c> string contains <paramref name="targetDir"/>
    /// (case-insensitive, environment-variable expanded, trailing-separator normalized).
    /// </summary>
    public static bool ContainsDirectory(string? pathList, string targetDir)
    {
        if (string.IsNullOrWhiteSpace(pathList) || string.IsNullOrWhiteSpace(targetDir))
        {
            return false;
        }

        string normalizedTarget = NormalizeDirectoryPath(Environment.ExpandEnvironmentVariables(targetDir));
        if (string.IsNullOrWhiteSpace(normalizedTarget))
        {
            return false;
        }

        string[] entries = pathList.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string entry in entries)
        {
            string expandedEntry = NormalizeDirectoryPath(Environment.ExpandEnvironmentVariables(entry));
            if (expandedEntry.Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Normalizes a directory path for case-insensitive comparison.
    /// </summary>
    public static string NormalizeDirectoryPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        char separator = Path.DirectorySeparatorChar;
        string cleaned = path.Trim().Trim('"')
            .Replace('\\', separator)
            .Replace('/', separator);

        try
        {
            if (Path.IsPathRooted(cleaned))
            {
                cleaned = Path.GetFullPath(cleaned);
            }
        }
        catch
        {
            // Keep cleaned path if Path.GetFullPath fails on unusual characters.
        }

        string? root = Path.GetPathRoot(cleaned);
        if (!string.IsNullOrEmpty(root) && cleaned.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            return cleaned;
        }

        return cleaned.TrimEnd(Path.DirectorySeparatorChar);
    }

    /// <summary>
    /// Merges multiple semicolon-delimited <c>PATH</c> strings while preserving order and removing duplicates.
    /// </summary>
    public static string MergePathStrings(params string?[] pathLists)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        foreach (string? list in pathLists)
        {
            if (string.IsNullOrWhiteSpace(list))
            {
                continue;
            }

            string[] segments = list.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (string segment in segments)
            {
                string expanded = Environment.ExpandEnvironmentVariables(segment.Trim('"')).Trim();
                if (string.IsNullOrWhiteSpace(expanded))
                {
                    continue;
                }

                string normalized = NormalizeDirectoryPath(expanded);
                if (!string.IsNullOrWhiteSpace(normalized) && seen.Add(normalized))
                {
                    result.Add(expanded);
                }
            }
        }

        return string.Join(';', result);
    }

    private static void EnsureProcessPathContains(string expandedDir)
    {
        string current = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        if (!ContainsDirectory(current, expandedDir))
        {
            string updated = string.IsNullOrWhiteSpace(current)
                ? expandedDir
                : $"{current.TrimEnd(';')};{expandedDir}";
            Environment.SetEnvironmentVariable("PATH", updated, EnvironmentVariableTarget.Process);
        }
    }

    private static string ReadExpandedRegistryPath(RegistryKey hive, string subKeyPath)
    {
        try
        {
            using RegistryKey? key = hive.OpenSubKey(subKeyPath, writable: false);
            if (key?.GetValue(PathValueName, string.Empty, RegistryValueOptions.None) is string value)
            {
                return Environment.ExpandEnvironmentVariables(value);
            }
        }
        catch
        {
            // Ignore registry access failures and fall back to existing process PATH.
        }

        return string.Empty;
    }

    private static string ReadRawUserRegistryPath()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(UserEnvironmentSubKey, writable: false);
            if (key?.GetValue(PathValueName, string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value)
            {
                return value;
            }
        }
        catch
        {
            // Ignore read failure.
        }

        return string.Empty;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeoutW(
        nint hWnd,
        uint msg,
        nuint wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out nuint lpdwResult);
}
