using System;

namespace RevitWorkerPool.Pipe;

/// <summary>
/// Exception thrown strictly when a worker process exits before its named pipe opens.
/// Post-pipe disconnects and readiness-handshake exits continue to throw
/// <see cref="System.IO.IOException"/> or <see cref="InvalidOperationException"/>.
/// </summary>
public sealed class PrePipeWorkerExitException : InvalidOperationException
{
    public PrePipeWorkerExitException(
        int processId,
        int? exitCode,
        string pipeName,
        string workerId,
        string? message = null,
        Exception? innerException = null)
        : base(
            message ?? $"Worker PID {processId} exited (code {exitCode?.ToString() ?? "unknown"}) before named pipe '{pipeName}' opened.",
            innerException)
    {
        ProcessId = processId;
        ExitCode = exitCode;
        PipeName = pipeName;
        WorkerId = workerId;
    }

    public int ProcessId { get; }

    public int? ExitCode { get; }

    public string PipeName { get; }

    public string WorkerId { get; }
}
