using RevitWorkerPool.Launching;
using RevitWorkerPool.Startup;

namespace RevitWorkerPool.Pipe;

/// <summary>
/// Factory creating <see cref="IPipeTestClient"/> instances for launched worker processes.
/// </summary>
public interface IPipeTestClientFactory
{
    IPipeTestClient CreateClient(LaunchedWorkerProcess worker);
}

/// <summary>
/// Default production <see cref="IPipeTestClientFactory"/> creating <see cref="RevitPipeTestClient"/> instances.
/// </summary>
public sealed class RevitPipeTestClientFactory : IPipeTestClientFactory
{
    private readonly Action<string>? _diagnosticLogger;
    private readonly IDesktopLockProbe? _desktopLockProbe;
    private readonly TimeProvider _timeProvider;

    public RevitPipeTestClientFactory(
        Action<string>? diagnosticLogger = null,
        IDesktopLockProbe? desktopLockProbe = null,
        TimeProvider? timeProvider = null)
    {
        _diagnosticLogger = diagnosticLogger;
        _desktopLockProbe = desktopLockProbe;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public IPipeTestClient CreateClient(LaunchedWorkerProcess worker)
    {
        ArgumentNullException.ThrowIfNull(worker);
        return new RevitPipeTestClient(worker.PipeName, _diagnosticLogger, _desktopLockProbe, _timeProvider);
    }
}
