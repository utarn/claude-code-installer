namespace ClaudeCodeInstaller.Tests.TestHelpers;

/// <summary>
/// Creates a unique isolated temporary directory for a test and deletes it on disposal.
/// </summary>
internal sealed class TempDirectoryScope : IDisposable
{
    public TempDirectoryScope()
    {
        RootPath = Path.Combine(
            Path.GetTempPath(),
            "ClaudeCodeInstaller.Tests",
            $"{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}");

        Directory.CreateDirectory(RootPath);
    }

    public string RootPath { get; }

    public string UserProfilePath => EnsureSubdirectory("UserProfile");

    public string LocalAppDataPath => EnsureSubdirectory("LocalAppData");

    public string DocumentsPath => EnsureSubdirectory("Documents");

    public string DownloadsPath => EnsureSubdirectory("Downloads");

    public string GetPath(params string[] segments)
    {
        string combined = RootPath;
        foreach (string segment in segments)
        {
            combined = Path.Combine(combined, segment);
        }

        return combined;
    }

    public string EnsureSubdirectory(params string[] segments)
    {
        string path = GetPath(segments);
        Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(RootPath))
            {
                Directory.Delete(RootPath, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup if Windows Search or AV briefly holds a handle.
        }
    }
}
