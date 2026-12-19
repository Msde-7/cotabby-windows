using System.Collections.Concurrent;
using Cotabby.Core.Correction.Data;

namespace Cotabby.Core.Correction.Models;

/// <summary>All loaded resources for one language/layout. The context model is loaded on first use.</summary>
public sealed class CorrectionLanguageModels
{
    private readonly Lazy<ContextGruLanguageModel> _contextLm;

    public CorrectionLanguageModels(
        string language, string layout, CharacterGruModel charLm, TypoMlpModel typoMlp,
        FrequencyLexicon lexicon, string contextModelPath)
    {
        Language = language;
        Layout = layout;
        CharLm = charLm;
        TypoMlp = typoMlp;
        Lexicon = lexicon;
        _contextLm = new Lazy<ContextGruLanguageModel>(() =>
            ContextGruLanguageModel.Load(CBinReader.Open(contextModelPath), language));
    }

    public string Language { get; }
    public string Layout { get; }
    public CharacterGruModel CharLm { get; }
    public TypoMlpModel TypoMlp { get; }
    public FrequencyLexicon Lexicon { get; }
    public ContextGruLanguageModel ContextLm => _contextLm.Value;
}

/// <summary>
/// Lazily loads the correction model resources per layout on background tasks, following the
/// cold-dictionary pattern used by <c>SymSpellCorrector</c>: callers see "not ready" until a
/// language has finished loading, so no keystroke ever waits on disk or model warmup. A load
/// failure is remembered and reported as unavailable instead of being retried on every call.
/// </summary>
public sealed class CorrectionModelSet
{
    public static string DefaultResourceDirectory =>
        Path.Combine(AppContext.BaseDirectory, "Resources", "Correction");

    private readonly string _resourceDirectory;
    private readonly ConcurrentDictionary<string, CorrectionLanguageModels> _loaded = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<CorrectionLanguageModels?>> _loads = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Exception> _failures = new(StringComparer.Ordinal);

    public CorrectionModelSet(string? resourceDirectory = null)
    {
        _resourceDirectory = resourceDirectory ?? DefaultResourceDirectory;
    }

    public string ResourceDirectory => _resourceDirectory;

    /// <summary>Raised once per layout after its resources finish loading.</summary>
    public event Action<string>? LayoutLoaded;

    /// <summary>True when resources for the layout are loaded and usable.</summary>
    public bool IsReady(string layout) => _loaded.ContainsKey(layout);

    /// <summary>The last load error for a layout, if loading failed.</summary>
    public Exception? GetFailure(string layout) => _failures.TryGetValue(layout, out var ex) ? ex : null;

    /// <summary>The loaded models for a layout, or null while loading or after a failure.</summary>
    public CorrectionLanguageModels? TryGet(string layout) =>
        _loaded.TryGetValue(layout, out var models) ? models : null;

    /// <summary>Kicks off background loading for both supported layouts. Safe to call repeatedly.</summary>
    public void Start()
    {
        foreach (string layout in LayoutCodes.SupportedLayouts) _ = EnsureLoadedAsync(layout);
    }

    /// <summary>Starts (if needed) and awaits loading for both supported layouts.</summary>
    public Task StartAsync() => Task.WhenAll(
        LayoutCodes.SupportedLayouts.Select(layout => (Task)EnsureLoadedAsync(layout)));

    /// <summary>Starts (if needed) and awaits loading for one layout.</summary>
    public Task<CorrectionLanguageModels?> EnsureLoadedAsync(string layout)
    {
        if (_loaded.TryGetValue(layout, out var ready)) return Task.FromResult<CorrectionLanguageModels?>(ready);
        var task = _loads.GetOrAdd(layout, l => Task.Run(() => Load(l)));
        return task;
    }

    private CorrectionLanguageModels? Load(string layout)
    {
        try
        {
            string language = LayoutCodes.LanguageForLayout(layout)
                ?? throw new InvalidOperationException($"Unsupported layout '{layout}'.");
            string languageDir = Path.Combine(_resourceDirectory, language);
            var charReader = CBinReader.Open(Path.Combine(languageDir, "char_lm.cbin"));
            var mlpReader = CBinReader.Open(Path.Combine(languageDir, "typo_mlp.cbin"));
            var lexiconReader = CBinReader.Open(Path.Combine(languageDir, "wordfreq.cbin.gz"));
            var models = new CorrectionLanguageModels(
                language, layout,
                CharacterGruModel.Load(charReader),
                TypoMlpModel.Load(mlpReader),
                FrequencyLexicon.Load(lexiconReader),
                Path.Combine(languageDir, "ctx_lm.cbin"));
            _loaded[layout] = models;
            LayoutLoaded?.Invoke(layout);
            return models;
        }
        catch (Exception ex)
        {
            _failures[layout] = ex;
            return null;
        }
    }
}
