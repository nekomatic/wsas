using System.Runtime.InteropServices;

namespace WSAS.Client;

/// <summary>
/// Manages Ctrl+C (SIGINT) and SIGTERM cancellation cleanly so in-flight uploads abort
/// on first signal while a second Ctrl+C still allows immediate OS termination.
/// </summary>
internal sealed class GracefulShutdownScope : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly TextWriter _stderr;
    private readonly PosixSignalRegistration? _sigTermRegistration;
    private int _cancelSignaled;

    public GracefulShutdownScope(TextWriter stderr)
    {
        _stderr = stderr;
        Console.CancelKeyPress += OnCancelKeyPress;

        if (!OperatingSystem.IsWindows())
        {
            _sigTermRegistration = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSigTerm);
        }
    }

    public CancellationToken Token => _cts.Token;

    public bool IsCancellationRequested => Volatile.Read(ref _cancelSignaled) != 0 || _cts.IsCancellationRequested;

    public void Dispose()
    {
        Console.CancelKeyPress -= OnCancelKeyPress;
        _sigTermRegistration?.Dispose();
        _cts.Dispose();
    }

    private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
    {
        if (Interlocked.Exchange(ref _cancelSignaled, 1) == 0)
        {
            e.Cancel = true;
            _stderr.WriteLine();
            _stderr.WriteLine("Cancellation requested (Ctrl+C). Aborting stream and cleaning up...");
            _cts.Cancel();
        }
        // Second Ctrl+C leaves e.Cancel = false so the OS can terminate immediately.
    }

    private void OnSigTerm(PosixSignalContext context)
    {
        if (Interlocked.Exchange(ref _cancelSignaled, 1) == 0)
        {
            context.Cancel = true;
            _stderr.WriteLine("Cancellation requested (SIGTERM). Aborting stream and cleaning up...");
            _cts.Cancel();
        }
    }
}
