using System.Globalization;

namespace Cotabby.Core.Spelling;

/// <summary>
/// A bundled SymSpell frequency dictionary. Declaration order is the stable catalog order used
/// for persisted codes and for rendering.
/// </summary>
public enum SpellingDictionaryLanguage
{
    English,
    German,
    Spanish,
    French,
    Hebrew,
    Italian,
    Russian,
    Turkish,
    Macedonian,
}

public static class SpellingDictionaryLanguageExtensions
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>The ISO 639-1 code persisted in settings.</summary>
    public static string Code(this SpellingDictionaryLanguage language) => language switch
    {
        SpellingDictionaryLanguage.English => "en",
        SpellingDictionaryLanguage.German => "de",
        SpellingDictionaryLanguage.Spanish => "es",
        SpellingDictionaryLanguage.French => "fr",
        SpellingDictionaryLanguage.Hebrew => "he",
        SpellingDictionaryLanguage.Italian => "it",
        SpellingDictionaryLanguage.Russian => "ru",
        SpellingDictionaryLanguage.Turkish => "tr",
        SpellingDictionaryLanguage.Macedonian => "mk",
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };

    /// <summary>English name shown in settings.</summary>
    public static string DisplayName(this SpellingDictionaryLanguage language) => language.ToString();

    /// <summary>Basename of the bundled frequency dictionary.</summary>
    public static string ResourceName(this SpellingDictionaryLanguage language) => language switch
    {
        SpellingDictionaryLanguage.English => "frequency_dictionary_en_82_765",
        SpellingDictionaryLanguage.German => "de-100k",
        // SymSpell ships the Spanish list as "es-100l" with a letter l, and the bundled file keeps that name.
        SpellingDictionaryLanguage.Spanish => "es-100l",
        SpellingDictionaryLanguage.French => "fr-100k",
        SpellingDictionaryLanguage.Hebrew => "he-100k",
        SpellingDictionaryLanguage.Italian => "it-100k",
        SpellingDictionaryLanguage.Russian => "ru-100k",
        SpellingDictionaryLanguage.Turkish => "tr-100k",
        SpellingDictionaryLanguage.Macedonian => "mk-100k",
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };

    /// <summary>
    /// The case rules of the language. Turkish pairs I with ı and İ with i, unlike every other
    /// bundled language, so invariant lowercasing would look up words that do not exist.
    /// </summary>
    public static CultureInfo CaseCulture(this SpellingDictionaryLanguage language) =>
        language == SpellingDictionaryLanguage.Turkish ? Turkish : CultureInfo.InvariantCulture;
}

/// <summary>Pure catalog rules for the spelling-dictionary setting.</summary>
public static class SpellingDictionaryCatalog
{
    public static IReadOnlyList<SpellingDictionaryLanguage> AllLanguages { get; } =
        Enum.GetValues<SpellingDictionaryLanguage>();

    public static IReadOnlyList<string> DefaultEnabledCodes { get; } = [SpellingDictionaryLanguage.English.Code()];

    /// <summary>Drops unknown and duplicate codes and returns the rest in catalog order.</summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string> codes) =>
        Languages(codes).Select(language => language.Code()).ToArray();

    public static IReadOnlyList<SpellingDictionaryLanguage> Languages(IEnumerable<string> codes)
    {
        var requested = codes.Select(code => code.Trim().ToLowerInvariant()).ToHashSet();
        return AllLanguages.Where(language => requested.Contains(language.Code())).ToArray();
    }
}
