using System;

namespace RevitWorkerPool.Pipe;

/// <summary>
/// Exception thrown when named-pipe test execution exceeds either the resettable
/// per-test inactivity watchdog or the hard outer wall-clock ceiling.
/// </summary>
public sealed class PipeExecutionTimeoutException : TimeoutException
{
    public const string InactivityKind = "inactivity";
    public const string HardKind = "hard";
    public const string NoCompletedTestSentinel = "<none>";

    public PipeExecutionTimeoutException(
        string timeoutKind,
        string? lastCompletedTest,
        TimeSpan silentDuration,
        TimeSpan configuredTimeout,
        int processId,
        string? message = null)
        : base(message ?? BuildMessage(timeoutKind, lastCompletedTest, silentDuration, configuredTimeout, processId))
    {
        TimeoutKind = string.IsNullOrWhiteSpace(timeoutKind) ? InactivityKind : timeoutKind;
        LastCompletedTest = string.IsNullOrWhiteSpace(lastCompletedTest)
            ? NoCompletedTestSentinel
            : lastCompletedTest;
        SilentDuration = silentDuration < TimeSpan.Zero ? TimeSpan.Zero : silentDuration;
        ConfiguredTimeout = configuredTimeout;
        ProcessId = processId;
    }

    public string TimeoutKind { get; }

    public string LastCompletedTest { get; }

    public TimeSpan SilentDuration { get; }

    public TimeSpan ConfiguredTimeout { get; }

    public int ProcessId { get; }

    private static string BuildMessage(
        string timeoutKind,
        string? lastCompletedTest,
        TimeSpan silentDuration,
        TimeSpan configuredTimeout,
        int processId)
    {
        string normalizedLast = string.IsNullOrWhiteSpace(lastCompletedTest)
            ? NoCompletedTestSentinel
            : lastCompletedTest;
        return
            $"Test execution timed out ({timeoutKind}, limit={configuredTimeout.TotalSeconds:F1}s) " +
            $"on worker PID {processId}. Last completed test: '{normalizedLast}'. " +
            $"Silent duration: {silentDuration.TotalSeconds:F1}s.";
    }
}
