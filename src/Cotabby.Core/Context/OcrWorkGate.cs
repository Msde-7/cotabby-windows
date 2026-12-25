using System.Diagnostics;

namespace Cotabby.Core.Context;

/// <summary>
/// Runs text recognition one pass at a time and bounds how long a caller waits. A pass cannot be
/// interrupted, so one that never returns keeps its turn, and callers get null at once instead of
/// queueing behind it until it does return.
/// </summary>
public sealed class OcrWorkGate(TimeSpan timeout)
{
    private readonly SemaphoreSlim _turn = new(1, 1);

    /// <summary>When the running pass started, or 0 while none runs.</summary>
    private long _startedAt;

    /// <summary>The pass's result, or null when recognition is stuck or did not finish in time.</summary>
    public async Task<T?> RunAsync<T>(Func<Task<T?>> pass, CancellationToken ct) where T : class
    {
        if (IsStuck || !await _turn.WaitAsync(timeout, ct).ConfigureAwait(false)) return null;
        try
        {
            return await RunPassAsync(pass).WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private bool IsStuck =>
        Volatile.Read(ref _startedAt) is not 0 and var startedAt && Stopwatch.GetElapsedTime(startedAt) >= timeout;

    /// <summary>Holds the turn until the pass itself is done, also when its caller stopped waiting.</summary>
    private async Task<T?> RunPassAsync<T>(Func<Task<T?>> pass) where T : class
    {
        try
        {
            Volatile.Write(ref _startedAt, Stopwatch.GetTimestamp());
            return await pass().ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _startedAt, 0);
            _turn.Release();
        }
    }
}
