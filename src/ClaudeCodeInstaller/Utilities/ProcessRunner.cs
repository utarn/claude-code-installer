using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace ClaudeCodeInstaller.Utilities;

/// <summary>
/// Default <see cref="IProcessRunner"/> implementation backed by <see cref="Process"/>.
/// </summary>
public sealed class ProcessRunner : IProcessRunner
{
    private static readonly string[] DefaultWindowsExtensions = [".exe", ".cmd", ".bat"];

    /// <inheritdoc />
    public async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string?>? environmentVariables = null,
        bool streamToConsole = false,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);

        cancellationToken.ThrowIfCancellationRequested();

        string resolvedFileName = FindExecutable(fileName) ?? fileName;

        var psi = new ProcessStartInfo
        {
            FileName = resolvedFileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            psi.WorkingDirectory = workingDirectory;
        }

        if (environmentVariables is not null)
        {
            foreach ((string key, string? value) in environmentVariables)
            {
                if (value is null)
                {
                    psi.Environment.Remove(key);
                }
                else
                {
                    psi.Environment[key] = value;
                }
            }
        }

        using var process = new Process { StartInfo = psi };

        try
        {
            if (!process.Start())
            {
                return new ProcessResult(-1, string.Empty, $"Failed to start process '{resolvedFileName}'.");
            }
        }
        catch (Win32Exception ex)
        {
            return new ProcessResult(-1, string.Empty, $"Unable to start '{resolvedFileName}': {ex.Message}");
        }

        Task<string> stdOutTask = ConsumeStreamAsync(process.StandardOutput, streamToConsole, Console.Out);
        Task<string> stdErrTask = ConsumeStreamAsync(process.StandardError, streamToConsole, Console.Error);

        using var timeoutCts = timeout.HasValue ? new CancellationTokenSource(timeout.Value) : null;
        using var linkedCts = timeoutCts is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);

            string partialOut = await SafeAwaitStreamAsync(stdOutTask).ConfigureAwait(false);
            string partialErr = await SafeAwaitStreamAsync(stdErrTask).ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            string timeoutMessage = timeout.HasValue
                ? $"Process '{fileName}' timed out after {timeout.Value.TotalSeconds:0.#} seconds."
                : $"Process '{fileName}' timed out.";

            string combinedErr = string.IsNullOrWhiteSpace(partialErr)
                ? timeoutMessage
                : $"{partialErr.TrimEnd()}{Environment.NewLine}{timeoutMessage}";

            return new ProcessResult(-1, partialOut, combinedErr);
        }

        string stdOut = await stdOutTask.ConfigureAwait(false);
        string stdErr = await stdErrTask.ConfigureAwait(false);

        return new ProcessResult(process.ExitCode, stdOut, stdErr);
    }

    /// <inheritdoc />
    string? IProcessRunner.FindExecutable(string commandOrExe, IEnumerable<string>? candidatePaths) =>
        FindExecutable(commandOrExe, candidatePaths);

    /// <summary>
    /// Searches <c>PATH</c> (<c>PATHEXT</c>-aware: <c>.exe</c>, <c>.cmd</c>, <c>.bat</c>)
    /// plus optional known candidate file or directory locations.
    /// </summary>
    public static string? FindExecutable(string commandOrExe, IEnumerable<string>? candidatePaths = null)
    {
        if (string.IsNullOrWhiteSpace(commandOrExe))
        {
            return null;
        }

        string cleaned = Environment.ExpandEnvironmentVariables(commandOrExe.Trim().Trim('"'));
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return null;
        }

        List<string> extensions = GetExecutableExtensions();
        bool hasKnownExtension = HasKnownExecutableExtension(cleaned, extensions);

        // 1. Direct / relative path containing directory separator
        if (Path.IsPathRooted(cleaned) ||
            cleaned.Contains(Path.DirectorySeparatorChar) ||
            cleaned.Contains(Path.AltDirectorySeparatorChar))
        {
            string? directMatch = ProbeFileOrWithExtensions(cleaned, hasKnownExtension, extensions);
            if (directMatch is not null)
            {
                return directMatch;
            }
        }

        // 2. Search PATH environment variable directories
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            string[] pathDirs = pathEnv.Split(
                Path.PathSeparator,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            foreach (string rawDir in pathDirs)
            {
                string dir = Environment.ExpandEnvironmentVariables(rawDir.Trim('"'));
                if (string.IsNullOrWhiteSpace(dir))
                {
                    continue;
                }

                try
                {
                    string candidateBase = Path.Combine(dir, cleaned);
                    string? match = ProbeFileOrWithExtensions(candidateBase, hasKnownExtension, extensions);
                    if (match is not null)
                    {
                        return match;
                    }
                }
                catch (ArgumentException)
                {
                    // Ignore malformed PATH entries containing illegal path characters.
                }
            }
        }

        // 3. Search explicit candidate files or directories
        if (candidatePaths is not null)
        {
            string bareFileName = Path.GetFileName(cleaned);
            bool bareHasKnownExt = HasKnownExecutableExtension(bareFileName, extensions);

            foreach (string rawCandidate in candidatePaths)
            {
                if (string.IsNullOrWhiteSpace(rawCandidate))
                {
                    continue;
                }

                string expanded = Environment.ExpandEnvironmentVariables(rawCandidate.Trim().Trim('"'));
                if (string.IsNullOrWhiteSpace(expanded))
                {
                    continue;
                }

                try
                {
                    if (File.Exists(expanded))
                    {
                        return Path.GetFullPath(expanded);
                    }

                    if (Directory.Exists(expanded))
                    {
                        string inDir = Path.Combine(expanded, bareFileName);
                        string? dirMatch = ProbeFileOrWithExtensions(inDir, bareHasKnownExt, extensions);
                        if (dirMatch is not null)
                        {
                            return dirMatch;
                        }
                    }
                    else
                    {
                        string? fileMatch = ProbeFileOrWithExtensions(
                            expanded,
                            HasKnownExecutableExtension(expanded, extensions),
                            extensions);
                        if (fileMatch is not null)
                        {
                            return fileMatch;
                        }
                    }
                }
                catch (ArgumentException)
                {
                    // Skip malformed candidate paths.
                }
            }
        }

        return null;
    }

    private static List<string> GetExecutableExtensions()
    {
        var result = new List<string>(DefaultWindowsExtensions.Length + 4);

        foreach (string ext in DefaultWindowsExtensions)
        {
            result.Add(ext);
        }

        string? pathExt = Environment.GetEnvironmentVariable("PATHEXT");
        if (!string.IsNullOrWhiteSpace(pathExt))
        {
            string[] split = pathExt.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (string raw in split)
            {
                string normalized = raw.StartsWith('.') ? raw : $".{raw}";
                if (!result.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(normalized);
                }
            }
        }

        return result;
    }

    private static bool HasKnownExecutableExtension(string path, List<string> extensions)
    {
        string ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && extensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    private static string? ProbeFileOrWithExtensions(string basePath, bool hasKnownExtension, List<string> extensions)
    {
        if (hasKnownExtension && File.Exists(basePath))
        {
            return Path.GetFullPath(basePath);
        }

        foreach (string ext in extensions)
        {
            string withExt = $"{basePath}{ext}";
            if (File.Exists(withExt))
            {
                return Path.GetFullPath(withExt);
            }
        }

        if (!hasKnownExtension && File.Exists(basePath))
        {
            return Path.GetFullPath(basePath);
        }

        return null;
    }

    private static async Task<string> ConsumeStreamAsync(
        StreamReader reader,
        bool streamToConsole,
        TextWriter consoleWriter)
    {
        var sb = new StringBuilder();
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            sb.AppendLine(line);
            if (streamToConsole)
            {
                await consoleWriter.WriteLineAsync(line).ConfigureAwait(false);
            }
        }

        return sb.ToString();
    }

    private static async Task<string> SafeAwaitStreamAsync(Task<string> streamTask)
    {
        try
        {
            Task completed = await Task.WhenAny(streamTask, Task.Delay(500)).ConfigureAwait(false);
            return completed == streamTask ? await streamTask.ConfigureAwait(false) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort cleanup if process already exited or access denied.
        }
    }
}
