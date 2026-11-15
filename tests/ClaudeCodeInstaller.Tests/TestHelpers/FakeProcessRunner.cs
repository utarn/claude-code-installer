using ClaudeCodeInstaller.Utilities;

namespace ClaudeCodeInstaller.Tests.TestHelpers;

internal sealed record RecordedProcessCall(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory)
{
    public string CommandLine => Arguments.Count == 0
        ? FileName
        : $"{FileName} {string.Join(' ', Arguments)}";
}

/// <summary>
/// Deterministic in-memory <see cref="IProcessRunner"/> fake that never spawns real processes
/// or resolves host executables unless explicitly registered by the test.
/// </summary>
internal sealed class FakeProcessRunner : IProcessRunner
{
    private readonly Lock _sync = new();
    private readonly List<RecordedProcessCall> _calls = [];
    private readonly Dictionary<string, string> _executables = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(Func<RecordedProcessCall, bool> Predicate, Func<RecordedProcessCall, ProcessResult> Handler)> _rules = [];

    public Func<string, IEnumerable<string>?, string?>? CustomExecutableResolver { get; set; }

    public ProcessResult DefaultResult { get; set; } = new(0, string.Empty, string.Empty);

    public IReadOnlyList<RecordedProcessCall> Calls
    {
        get
        {
            lock (_sync)
            {
                return _calls.ToList();
            }
        }
    }

    public FakeProcessRunner RegisterExecutable(string commandOrName, string resolvedPath)
    {
        lock (_sync)
        {
            _executables[commandOrName] = resolvedPath;
            string withoutExt = Path.GetFileNameWithoutExtension(commandOrName);
            if (!string.IsNullOrWhiteSpace(withoutExt) && !_executables.ContainsKey(withoutExt))
            {
                _executables[withoutExt] = resolvedPath;
            }
        }

        return this;
    }

    public FakeProcessRunner UnregisterExecutable(string commandOrName)
    {
        lock (_sync)
        {
            _executables.Remove(commandOrName);
            string withoutExt = Path.GetFileNameWithoutExtension(commandOrName);
            if (!string.IsNullOrWhiteSpace(withoutExt))
            {
                _executables.Remove(withoutExt);
            }
        }

        return this;
    }

    public FakeProcessRunner When(
        Func<RecordedProcessCall, bool> predicate,
        Func<RecordedProcessCall, ProcessResult> handler)
    {
        lock (_sync)
        {
            _rules.Add((predicate, handler));
        }

        return this;
    }

    public FakeProcessRunner When(
        Func<RecordedProcessCall, bool> predicate,
        ProcessResult fixedResult) =>
        When(predicate, _ => fixedResult);

    public Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string?>? environmentVariables = null,
        bool streamToConsole = false,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var call = new RecordedProcessCall(
            fileName,
            arguments.ToList(),
            workingDirectory);

        Func<RecordedProcessCall, ProcessResult>? matchedHandler = null;
        ProcessResult fallback;

        lock (_sync)
        {
            _calls.Add(call);
            fallback = DefaultResult;

            // Evaluate rules in reverse registration order so later overrides win if needed, or first match?
            // First-match is most intuitive when ordered from specific to general.
            foreach ((Func<RecordedProcessCall, bool> predicate, Func<RecordedProcessCall, ProcessResult> handler) in _rules)
            {
                if (predicate(call))
                {
                    matchedHandler = handler;
                    break;
                }
            }
        }

        ProcessResult result = matchedHandler is not null
            ? matchedHandler(call)
            : fallback;

        return Task.FromResult(result);
    }

    public string? FindExecutable(string commandOrExe, IEnumerable<string>? candidatePaths = null)
    {
        if (CustomExecutableResolver is not null)
        {
            return CustomExecutableResolver(commandOrExe, candidatePaths);
        }

        lock (_sync)
        {
            if (_executables.TryGetValue(commandOrExe, out string? direct))
            {
                return direct;
            }

            string fileName = Path.GetFileName(commandOrExe);
            if (_executables.TryGetValue(fileName, out string? byFile))
            {
                return byFile;
            }

            string stem = Path.GetFileNameWithoutExtension(fileName);
            if (!string.IsNullOrWhiteSpace(stem) && _executables.TryGetValue(stem, out string? byStem))
            {
                return byStem;
            }
        }

        return null;
    }
}
