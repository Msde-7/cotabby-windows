using System.Collections.Concurrent;
using System.Text;
using Cotabby.Core.Text;

namespace Cotabby.Core.Spelling;

/// <summary>
/// Selects one enabled spelling dictionary from the text around the current typo. The resolver
/// is deliberately conservative because a wrong dictionary can produce a fluent but destructive
/// correction, while returning null only skips the correction. A single enabled dictionary is
/// the user's explicit choice and wins without detection. With several enabled, the text must
/// identify one with sufficient confidence.
/// </summary>
public sealed class SpellingLanguageResolver(Func<SpellingDictionaryLanguage, string?>? resourceLoader = null)
{
    // Enough recent prose for reliable identification without scanning a large editor buffer on
    // the typing path. Upstream counts grapheme clusters here and this counts UTF-16 units.
    private const int MaximumContextCharacters = 800;

    // Short Latin-script words are often ambiguous across languages. Requiring a majority keeps
    // such a word from selecting an arbitrary enabled dictionary.
    private const double MinimumConfidence = 0.55;

    // What CaretWordContext.CommittedWordIn accepts after a word: a space (or Chromium's no-break
    // space) and the punctuation that commits a word.
    private static readonly char[] CommittingDelimiters = [' ', '\u00A0', ',', ';', ':', '!', '?'];

    private const string MacedonianOnlyLetters = "ѓќѕјљњџ";
    private const string RussianOnlyLetters = "ыэёщъй";

    private readonly LanguageVocabularyScorer _scorer = new(resourceLoader ?? SpellingDictionaryResources.Loader());

    /// <summary>
    /// Returns the one enabled dictionary appropriate for <paramref name="precedingText"/>, or null
    /// when the language is ambiguous.
    /// </summary>
    public SpellingDictionaryLanguage? Resolve(
        string precedingText, string currentWord, IReadOnlyList<SpellingDictionaryLanguage> enabledLanguages)
    {
        if (enabledLanguages.Count <= 1) return enabledLanguages.Count == 0 ? null : enabledLanguages[0];

        var sample = ContextSample(precedingText, currentWord);
        if (sample.Length == 0) return null;
        return CyrillicLanguageByLetters(sample, enabledLanguages)
            ?? ConfidentLanguage(_scorer.Score(sample, enabledLanguages));
    }

    /// <summary>
    /// Tells Macedonian and Russian apart by the letters only one of them has. The letter nearest
    /// the caret decides, because the sample can hold a sentence of each and the word being typed
    /// belongs with the text around it.
    /// </summary>
    private static SpellingDictionaryLanguage? CyrillicLanguageByLetters(
        string sample, IReadOnlyList<SpellingDictionaryLanguage> enabledLanguages)
    {
        if (!enabledLanguages.Contains(SpellingDictionaryLanguage.Macedonian)) return null;

        bool russianEnabled = enabledLanguages.Contains(SpellingDictionaryLanguage.Russian);
        var letters = FrequencyDictionaryFormat.Canonical(sample);
        for (int index = letters.Length - 1; index >= 0; index--)
        {
            if (MacedonianOnlyLetters.Contains(letters[index])) return SpellingDictionaryLanguage.Macedonian;
            if (russianEnabled && RussianOnlyLetters.Contains(letters[index])) return SpellingDictionaryLanguage.Russian;
        }
        return null;
    }

    /// <summary>The pure selection rule. The best score wins only when it reaches the confidence threshold.</summary>
    public static SpellingDictionaryLanguage? ConfidentLanguage(
        IReadOnlyDictionary<SpellingDictionaryLanguage, double> scores)
    {
        if (scores.Count == 0) return null;
        var best = scores.MaxBy(score => score.Value);
        return best.Value >= MinimumConfidence ? best.Key : null;
    }

    /// <summary>
    /// Removes the known typo from the end so a malformed current word cannot outweigh the valid
    /// sentence before it. With no earlier context the word itself remains useful for languages
    /// with a distinct script, such as Hebrew and Russian.
    /// </summary>
    private static string ContextSample(string precedingText, string currentWord)
    {
        // The typo gate passes the text with the delimiter that committed the word ("wrold, "), so
        // the delimiter is set aside before the word is matched. Upstream checks the raw text and
        // so never removes the typo there.
        var body = precedingText.TrimEnd(CommittingDelimiters);
        var context = body.EndsWith(currentWord, StringComparison.Ordinal)
            ? body[..^currentWord.Length]
            : precedingText;
        context = context.Trim();
        var source = context.Length == 0 ? currentWord : context;
        return source[Math.Max(0, source.Length - MaximumContextCharacters)..];
    }
}

/// <summary>
/// Scores how strongly a text sample belongs to each enabled language. The macOS app asks Apple's
/// language recognizer, which has no Windows counterpart, so the bundled frequency dictionaries
/// supply the evidence. Each word of the sample votes for the enabled languages written in its
/// script, split by how common the word is in each one. A word found in none of them still votes
/// when only one enabled language uses its script. A score is a language's share of the votes.
/// </summary>
internal sealed class LanguageVocabularyScorer(Func<SpellingDictionaryLanguage, string?> resourceLoader)
{
    // The dictionaries are sorted by frequency, so the head holds the words that carry evidence.
    private const int VocabularySize = 20_000;

    private enum Script { Latin, Cyrillic, Hebrew, Other }

    private readonly ConcurrentDictionary<SpellingDictionaryLanguage, Dictionary<string, double>> _vocabularies = new();

    public IReadOnlyDictionary<SpellingDictionaryLanguage, double> Score(
        string sample, IReadOnlyList<SpellingDictionaryLanguage> languages)
    {
        var votes = languages.ToDictionary(language => language, _ => 0.0);
        var writersByScript = new Dictionary<Script, (SpellingDictionaryLanguage Language, Dictionary<string, double> Vocabulary)[]>();
        Span<double> shares = stackalloc double[languages.Count];
        int voters = 0;
        foreach (var word in Words(sample))
        {
            var script = ScriptOf(word);
            if (!writersByScript.TryGetValue(script, out var writers))
            {
                writers = languages.Where(language => ScriptOf(language) == script)
                    .Select(language => (language, Vocabulary(language))).ToArray();
                writersByScript[script] = writers;
            }
            double total = 0;
            for (int index = 0; index < writers.Length; index++)
            {
                shares[index] = writers[index].Vocabulary.GetValueOrDefault(
                    word.ToLower(writers[index].Language.CaseCulture()));
                total += shares[index];
            }
            if (total == 0 && writers.Length != 1) continue;

            voters++;
            for (int index = 0; index < writers.Length; index++)
            {
                votes[writers[index].Language] += total == 0 ? 1 : shares[index] / total;
            }
        }
        return votes.ToDictionary(vote => vote.Key, vote => voters == 0 ? 0 : vote.Value / voters);
    }

    /// <summary>The relative frequency of each word in the head of a language's dictionary.</summary>
    private Dictionary<string, double> Vocabulary(SpellingDictionaryLanguage language) =>
        _vocabularies.GetOrAdd(language, _ =>
        {
            var entries = FrequencyDictionaryFormat.Entries(resourceLoader(language) ?? "")
                .Where(entry => entry.Count > 0)
                .Take(VocabularySize)
                .Select(entry => (Word: entry.Word.ToLower(language.CaseCulture()), entry.Count))
                .DistinctBy(entry => entry.Word)
                .ToArray();
            double total = entries.Sum(entry => (double)entry.Count);
            return entries.ToDictionary(entry => entry.Word, entry => entry.Count / total, StringComparer.Ordinal);
        });

    private static IEnumerable<string> Words(string sample)
    {
        var text = FrequencyDictionaryFormat.Canonical(sample).ToLowerInvariant();
        return new GraphemeString(text).Split(c => !c.IsLetter).Select(range => text[range]);
    }

    private static Script ScriptOf(SpellingDictionaryLanguage language) => language switch
    {
        SpellingDictionaryLanguage.Russian or SpellingDictionaryLanguage.Macedonian => Script.Cyrillic,
        SpellingDictionaryLanguage.Hebrew => Script.Hebrew,
        _ => Script.Latin,
    };

    private static Script ScriptOf(string word) => Rune.GetRuneAt(word, 0).Value switch
    {
        < 0x0250 or (>= 0x1E00 and <= 0x1EFF) => Script.Latin,
        >= 0x0400 and <= 0x052F => Script.Cyrillic,
        >= 0x0590 and <= 0x05FF => Script.Hebrew,
        _ => Script.Other,
    };
}
