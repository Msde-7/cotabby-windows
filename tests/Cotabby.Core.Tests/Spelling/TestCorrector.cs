using Cotabby.Core.Spelling;

namespace Cotabby.Core.Tests.Spelling;

/// <summary>Builds correctors over in-memory dictionaries, so no bundled word list is read.</summary>
internal static class TestCorrector
{
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// One resolver for every test that types into a coordinator. It reads two bundled word lists
    /// on first use, which on a busy PC takes longer than those tests wait for the overlay.
    /// </summary>
    public static SpellingLanguageResolver Languages { get; } = LoadedResolver();

    private static SpellingLanguageResolver LoadedResolver()
    {
        var resolver = new SpellingLanguageResolver();
        resolver.Resolve("hello", "hello", [SpellingDictionaryLanguage.English, SpellingDictionaryLanguage.Hebrew]);
        return resolver;
    }

    /// <summary>A corrector that can read the given dictionaries and has loaded none of them.</summary>
    public static SymSpellCorrector Cold(params (SpellingDictionaryLanguage Language, string Contents)[] dictionaries) =>
        Cold(cacheLimit: null, dictionaries);

    public static SymSpellCorrector Cold(
        int? cacheLimit, params (SpellingDictionaryLanguage Language, string Contents)[] dictionaries)
    {
        var contents = dictionaries.ToDictionary(dictionary => dictionary.Language, dictionary => dictionary.Contents);
        return new SymSpellCorrector(resourceLoader: language => contents.GetValueOrDefault(language), cacheLimit: cacheLimit);
    }

    public static SymSpellCorrector Loaded(params (SpellingDictionaryLanguage Language, string Contents)[] dictionaries)
    {
        var corrector = Cold(dictionaries);
        foreach (var (language, _) in dictionaries) Load(corrector, language);
        return corrector;
    }

    /// <summary>
    /// Starts the background load and waits for it. A cold dictionary vouches for every word, so
    /// the load is done once a nonsense word is no longer known.
    /// </summary>
    public static void Load(SymSpellCorrector corrector, SpellingDictionaryLanguage language) =>
        Assert.True(
            SpinWait.SpinUntil(() => !corrector.IsKnownWord("qqzzxxqq", language), LoadTimeout),
            $"The {language} dictionary never loaded.");
}
