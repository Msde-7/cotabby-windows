namespace Cotabby.Core.Suggestions;

/// <summary>
/// How long the last few requests took to produce their first text. The median is used so that one
/// request that had to evaluate its whole prompt again does not slow down the next key. Partials
/// arrive on the decode thread, so access is locked.
/// </summary>
public sealed class FirstTextLatency
{
    private const int SampleCount = 3;

    private readonly Lock _lock = new();
    private readonly List<int> _samples = [];

    public void Record(int milliseconds)
    {
        lock (_lock)
        {
            _samples.Add(milliseconds);
            if (_samples.Count > SampleCount) _samples.RemoveAt(0);
        }
    }

    public void Clear()
    {
        lock (_lock) _samples.Clear();
    }

    /// <summary>The median of the recent requests, or null before the first.</summary>
    public int? Typical
    {
        get
        {
            lock (_lock) return _samples.Count == 0 ? null : _samples.Order().ElementAt(_samples.Count / 2);
        }
    }
}
