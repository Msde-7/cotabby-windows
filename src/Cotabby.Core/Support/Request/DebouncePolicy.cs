namespace Cotabby.Core.Support;

/// <summary>
/// Chooses the prediction debounce from the last observed generation latency. A fixed debounce adds
/// avoidable delay on fast hardware and lets keystrokes pile doomed generations onto a model that
/// cannot keep up on slow hardware. The configured value remains the fallback until a first latency
/// exists.
/// <para>
/// For the local engine, what a debounce saves is the start of a request. A superseded one stops at
/// its next token, and a warm one evaluates only the typed text. So once the time to a request's
/// first text is known it decides, and a fast engine gets no debounce at all.
/// </para>
/// </summary>
public static class DebouncePolicy
{
    /// <param name="lastGenerationLatencyMilliseconds">Latency of the most recent generation, if any.</param>
    /// <param name="fallback">The configured debounce.</param>
    /// <param name="isRemoteEndpoint">True for an HTTP endpoint engine. It cannot reuse the in-process
    /// KV cache and cancelling does not stop the server at once, so a longer trailing-edge pause
    /// collapses a typing burst into one useful request.</param>
    /// <param name="firstTextLatencyMilliseconds">Typical time to the first text of a local request, if known.</param>
    public static int Milliseconds(
        int? lastGenerationLatencyMilliseconds, int fallback, bool isRemoteEndpoint = false,
        int? firstTextLatencyMilliseconds = null)
    {
        int? last = lastGenerationLatencyMilliseconds is > 0 ? lastGenerationLatencyMilliseconds : null;
        if (isRemoteEndpoint)
        {
            return last switch
            {
                null => Math.Max(fallback, 180),
                <= 300 => 100,
                <= 700 => 150,
                _ => 220,
            };
        }
        if (firstTextLatencyMilliseconds is > 0 and var firstText)
        {
            return firstText switch
            {
                <= 60 => 0,
                <= 120 => 10,
                _ => 20,
            };
        }
        return last switch
        {
            null => fallback,
            <= 70 => 15,
            <= 140 => 25,
            _ => 55,
        };
    }
}
