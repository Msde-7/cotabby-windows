using System.Collections.Concurrent;
using System.Globalization;
using Cotabby.Core.Correction.Data;
using Cotabby.Core.Correction.Engine;
using Cotabby.Core.Correction.Models;

namespace Cotabby.Core.Correction;

/// <summary>
/// The retype-derived correction engine for English and Hebrew. It owns the lazy model set,
/// builds each layout's <see cref="TypoEngine"/> (including the skip-bigram index) on a background
/// task once its resources load, and exposes the pure <see cref="WordDecisionEngine"/> facade.
/// Until a layout is ready <see cref="IsReady"/> is false, so callers can fall back without ever
/// blocking a keystroke on model loading.
/// </summary>
public sealed class RetypeCorrectionEngine
{
    private readonly CorrectionModelSet _models;
    private readonly ConcurrentDictionary<string, TypoEngine> _engines = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task> _builds = new(StringComparer.Ordinal);
    private bool _started;

    public RetypeCorrectionEngine(string? resourceDirectory = null)
    {
        _models = new CorrectionModelSet(resourceDirectory);
        _models.LayoutLoaded += OnLayoutLoaded;
        Decisions = new WordDecisionEngine(
            layout => TryGetEngine(layout),
            layout => _models.TryGet(layout)?.Lexicon);
    }

    public CorrectionModelSet Models => _models;

    public WordDecisionEngine Decisions { get; }

    public bool IsReady(string layout) => _engines.ContainsKey(layout);

    /// <summary>Exception from a failed model or engine load, if any.</summary>
    public Exception? GetFailure(string layout) =>
        _models.GetFailure(layout)
        ?? (_builds.TryGetValue(layout, out var task) && task.IsFaulted ? task.Exception?.InnerException : null);

    public TypoEngine? TryGetEngine(string layout) =>
        _engines.TryGetValue(layout, out var engine) ? engine : null;

    /// <summary>Starts loading models and building engines for both layouts on background tasks.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        _models.Start();
    }

    /// <summary>Starts and awaits loading/building for both layouts.</summary>
    public async Task StartAsync()
    {
        _started = true;
        await _models.StartAsync().ConfigureAwait(false);
        await Task.WhenAll(_builds.Values).ConfigureAwait(false);
    }

    private void OnLayoutLoaded(string layout)
    {
        var models = _models.TryGet(layout);
        if (models is null) return;
        try
        {
            var engine = new TypoEngine(layout, models.CharLm, models.TypoMlp, models.Lexicon);
            _ = engine.Index; // Build the skip-bigram index now, still off the hook thread.
            _engines[layout] = engine;
        }
        catch (Exception ex)
        {
            _builds[layout] = Task.FromException(ex);
        }
    }
}
