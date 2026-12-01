using System.Text;
using System.Xml.Linq;

namespace ClaudeCodeInstaller.Tests;

public sealed class RepositorySecurityTests
{
    private static readonly HashSet<string> ExcludedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin",
        "obj",
        ".git",
        ".vs",
        ".cache",
        "TestResults",
        "coverage"
    };

    private static readonly HashSet<string> BinaryFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe",
        ".dll",
        ".pdb",
        ".png",
        ".ico",
        ".zip",
        ".jar",
        ".msixbundle",
        ".msi"
    };

    [Fact]
    public void RepositoryFiles_ContainZeroSecretTokenLeaks()
    {
        string repoRoot = LocateRepositoryRoot();

        // Build forbidden token prefixes dynamically so this test file itself contains zero literal prefixes.
        string[] forbiddenPrefixes =
        [
            string.Concat("cpk", "_"),
            string.Concat("sk-", "1eab"),
            string.Concat("sk-", "pIrs"),
            string.Concat("sk-ant-", "api"),
            string.Concat("sk-ant-", "oat"),
            string.Concat("ghp", "_"),
            string.Concat("glpat", "-")
        ];

        List<string> scannedFiles = EnumerateScannableRepositoryFiles(repoRoot).ToList();
        Assert.NotEmpty(scannedFiles);

        var findings = new List<string>();

        foreach (string filePath in scannedFiles)
        {
            string content = File.ReadAllText(filePath, Encoding.UTF8);
            foreach (string prefix in forbiddenPrefixes)
            {
                if (content.Contains(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    string relativePath = Path.GetRelativePath(repoRoot, filePath);
                    findings.Add($"{relativePath} matched forbidden secret prefix '{prefix}'");
                }
            }
        }

        Assert.True(
            findings.Count == 0,
            $"Detected potential secret token leak(s):{Environment.NewLine}{string.Join(Environment.NewLine, findings)}");
    }

    [Fact]
    public void AppConfig_LeavesAnthropicAuthTokenEmptyByDefault()
    {
        string repoRoot = LocateRepositoryRoot();
        string appConfigPath = Path.Combine(repoRoot, "src", "ClaudeCodeInstaller", "App.config");

        Assert.True(File.Exists(appConfigPath), $"Expected App.config at '{appConfigPath}'.");

        XDocument doc = XDocument.Load(appConfigPath);
        XElement? tokenNode = doc
            .Descendants("add")
            .FirstOrDefault(static el => string.Equals(
                el.Attribute("key")?.Value,
                "AnthropicAuthToken",
                StringComparison.OrdinalIgnoreCase));

        Assert.NotNull(tokenNode);
        Assert.Equal(string.Empty, tokenNode!.Attribute("value")?.Value);
    }

    private static string LocateRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            string slnCandidate = Path.Combine(current.FullName, "ClaudeCodeInstaller.sln");
            if (File.Exists(slnCandidate))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate repository root containing ClaudeCodeInstaller.sln starting from '{AppContext.BaseDirectory}'.");
    }

    private static IEnumerable<string> EnumerateScannableRepositoryFiles(string directoryPath)
    {
        foreach (string file in Directory.EnumerateFiles(directoryPath))
        {
            string ext = Path.GetExtension(file);
            if (!BinaryFileExtensions.Contains(ext))
            {
                yield return file;
            }
        }

        foreach (string subDir in Directory.EnumerateDirectories(directoryPath))
        {
            string dirName = Path.GetFileName(subDir);
            if (ExcludedDirectoryNames.Contains(dirName))
            {
                continue;
            }

            foreach (string nestedFile in EnumerateScannableRepositoryFiles(subDir))
            {
                yield return nestedFile;
            }
        }
    }
}
