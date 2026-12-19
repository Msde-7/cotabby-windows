using Cotabby.Core.Correction;
using Cotabby.Core.Support;

namespace Cotabby.Core.Spelling;

/// <summary>
/// What the coordinator should do about the word committed before the caret.
/// </summary>
/// <param name="Decision">The gate outcome, including the typo and its recased correction.</param>
/// <param name="Replacement">
/// The edit for the two correction actions, and null otherwise. It replaces the last
/// <c>DeletingUtf16Count</c> UTF-16 units of the text before the caret, which are the typo and
/// its delimiter.
/// </param>
public readonly record struct TypoAdvice(TypoGateDecision Decision, TypoCorrectionReplacement? Replacement = null);

/// <summary>
/// Runs the typo gate against the bundled dictionaries. One language is chosen from the enabled
/// dictionaries and the surrounding text, and that language both detects and corrects the typo.
/// </summary>
public sealed class TypoCorrectionAdvisor(
    SymSpellCorrector corrector, SpellingLanguageResolver resolver, ISpellingLexicon? lexicon = null)
    : ICorrectionAdvisor
{
    private readonly CurrentWordSpellChecker _spellChecker = new(lexicon ?? corrector);

    /// <summary>
    /// Decides between a normal completion, a suppressed one, an offered correction and an
    /// automatic fix. A cold dictionary or an ambiguous language reports no typo.
    ///
    /// The replacement is planned against <paramref name="precedingText"/>. When the edit is made
    /// later, as it is when the user accepts an offer, plan it again from the live text with
    /// <see cref="TypoCorrectionReplacementPlanner"/> so a keystroke in between cannot misplace it.
    /// </summary>
    public TypoAdvice Advise(
        string precedingText, IEnumerable<string> enabledDictionaryCodes, TypoGateSettings settings)
    {
        var decision = TypoGate.Resolve(
            precedingText,
            settings,
            isTypo: word => LanguageOf(word, precedingText, enabledDictionaryCodes) is { } language
                && _spellChecker.IsTypo(word, language),
            bestCorrection: word => LanguageOf(word, precedingText, enabledDictionaryCodes) is { } language
                ? corrector.BestCorrection(word, language)
                : null);
        if (decision.Word is null || decision.CorrectedWord is null) return new TypoAdvice(decision);

        // An automatic fix is reserved for a bare trailing space. An offer keeps any committed delimiter.
        var replacement = TypoCorrectionReplacementPlanner.Plan(
            precedingText,
            decision.Word,
            decision.CorrectedWord,
            requiresTrailingSpace: decision.Action == TypoGateAction.ApplyCorrection);
        return replacement is null ? new TypoAdvice(TypoGateDecision.Suppress) : new TypoAdvice(decision, replacement);
    }

    /// <summary>
    /// SymSpell-only advice in the generalized shape the coordinator uses for every advisor.
    /// </summary>
    public CorrectionAdvice Advise(
        string precedingText, IEnumerable<string> enabledDictionaryCodes, TypoGateSettings settings,
        CorrectionSettings correctionSettings) =>
        CorrectionAdvisor.FromTypoAdvice(Advise(precedingText, enabledDictionaryCodes, settings));

    /// <summary>
    /// Dictionary words starting with <paramref name="prefix"/>, in the one language the text is in.
    /// Empty when the language is ambiguous or its dictionary is still loading.
    /// </summary>
    public IReadOnlyList<WordPrefixIndex.Candidate> CompletionCandidates(
        string prefix, string precedingText, IEnumerable<string> enabledDictionaryCodes)
    {
        return LanguageOf(prefix, precedingText, enabledDictionaryCodes) is { } language
            ? corrector.CompletionCandidates(prefix, language)
            : [];
    }

    /// <summary>Whether a word a completion would produce is known, a fixable typo or an unknown word.</summary>
    public CompletionSeamGuard.SpellingAssessment Assess(
        string word, string precedingText, IEnumerable<string> enabledDictionaryCodes)
    {
        if (LanguageOf(word, precedingText, enabledDictionaryCodes) is not { } language
            || !_spellChecker.IsTypo(word, language))
        {
            return CompletionSeamGuard.SpellingAssessment.Known;
        }
        return corrector.BestCorrection(word, language) is null
            ? CompletionSeamGuard.SpellingAssessment.UncorrectableTypo
            : CompletionSeamGuard.SpellingAssessment.CorrectableTypo;
    }

    private SpellingDictionaryLanguage? LanguageOf(string word, string precedingText, IEnumerable<string> enabledDictionaryCodes) =>
        resolver.Resolve(precedingText, word, SpellingDictionaryCatalog.Languages(enabledDictionaryCodes));
}
