namespace ClaudeCodeInstaller.Utilities;

/// <summary>
/// Captures the exit code and standard output/error streams of an external process.
/// </summary>
public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr)
{
    public bool IsSuccess => ExitCode == 0;
}

/// <summary>
/// Abstraction over external process execution and executable path discovery.
/// </summary>
public interface IProcessRunner
{
    /// <summary>
    /// Executes an external command asynchronously using proper argument list escaping.
    /// </summary>
    Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string?>? environmentVariables = null,
        bool streamToConsole = false,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Searches <c>PATH</c> (<c>PATHEXT</c>-aware) and optional candidate files/directories for an executable.
    /// </summary>
    string? FindExecutable(string commandOrExe, IEnumerable<string>? candidatePaths = null);
}
