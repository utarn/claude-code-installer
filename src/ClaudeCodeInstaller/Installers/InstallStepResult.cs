namespace ClaudeCodeInstaller.Installers;

/// <summary>
/// Represents the outcome status of an individual installation or configuration step.
/// </summary>
public enum InstallStatus
{
    AlreadyInstalled,
    Installed,
    Updated,
    Skipped,
    Failed,
    DryRun
}

/// <summary>
/// Immutable result summary for a prerequisite, CLI, or profile installation step.
/// </summary>
public sealed record InstallStepResult(
    string ComponentName,
    InstallStatus Status,
    string Message,
    string? VersionOrPath = null)
{
    /// <summary>
    /// Gets a value indicating whether the step completed without failure.
    /// </summary>
    public bool IsSuccess => Status is not InstallStatus.Failed;
}
