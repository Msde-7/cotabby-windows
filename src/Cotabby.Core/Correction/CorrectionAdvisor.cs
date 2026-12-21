using Cotabby.Core.Correction.Data;
using Cotabby.Core.Correction.Engine;
using Cotabby.Core.Spelling;
using Cotabby.Core.Support;

namespace Cotabby.Core.Correction;

/// <summary>
/// Neural-only correction advisor. For English and Hebrew, the bundled retype-derived neural engine
/// is the sole typo-correction authority: its typo fixes become offers or automatic fixes, and its
/// Keep means leave the word alone. Dictionary/SymSpell autocorrect is not used. When the neural
/// models are still loading, unavailable, or the word is in another language, the advisor proceeds
/// without modifying the word.
/// </summary>
public sealed class CorrectionAdvisor(RetypeCorrectionEngine retype, SpellingLanguageResolver? resolver = null)
    : ICorrectionAdvisor
{
    private static readonly SpellingDictionaryLanguage[] SupportedLanguages =
        [SpellingDictionaryLanguage.English, SpellingDictionaryLanguage.Hebrew];

    private readonly SpellingLanguageResolver _resolver = resolver ?? new SpellingLanguageResolver();

    public CorrectionAdvice Advise(
        string precedingText, IEnumerable<string> enabledDictionaryCodes, TypoGateSettings settings,
        CorrectionSettings correctionSettings)
    {
        if (!settings.SuppressCompletionsOnTypo) return new CorrectionAdvice(CorrectionDecision.Proceed);
        var committed = CaretWordContext.CommittedWordIn(precedingText);
        if (committed is not { } current) return new CorrectionAdvice(CorrectionDecision.Proceed);

        var language = _resolver.Resolve(precedingText, current.Word, SupportedLanguages);
        if (language is { } resolved)
        {
            string layout = resolved == SpellingDictionaryLanguage.English ? LayoutCodes.Us : LayoutCodes.Il;
            if (retype.IsReady(layout))
            {
                var decision = retype.Decisions.DecideWord(layout, current.Word);
                if (decision is WordDecision.TypoFix fix)
                {
                    return BuildTypoFix(precedingText, current.Word, current.Delimiter, fix.ToText, fix.Kind, fix.Reason, settings);
                }
            }
        }

        return new CorrectionAdvice(CorrectionDecision.Proceed);
    }

    internal static CorrectionAdvice BuildTypoFix(
        string precedingText, string word, string delimiter, string correctedWord, string kind, string reason,
        TypoGateSettings settings)
    {
        var action = settings.AutomaticallyFixTypos && delimiter == " "
            ? CorrectionAction.ApplyCorrection
            : settings.OfferTypoCorrections
                ? CorrectionAction.OfferCorrection
                : CorrectionAction.Suppress;
        if (action == CorrectionAction.Suppress) return new CorrectionAdvice(CorrectionDecision.Suppress);
        var replacement = TypoCorrectionReplacementPlanner.Plan(
            precedingText, word, correctedWord, requiresTrailingSpace: action == CorrectionAction.ApplyCorrection);
        if (replacement is not { } plan)
        {
            return new CorrectionAdvice(CorrectionDecision.Suppress);
        }
        return new CorrectionAdvice(
            new CorrectionDecision(action, word, correctedWord, Kind: kind, Reason: reason), plan);
    }

    internal static CorrectionAdvice FromTypoAdvice(TypoAdvice advice)
    {
        var decision = advice.Decision;
        return decision.Action switch
        {
            TypoGateAction.Proceed => new CorrectionAdvice(CorrectionDecision.Proceed),
            TypoGateAction.Suppress => new CorrectionAdvice(CorrectionDecision.Suppress),
            TypoGateAction.OfferCorrection => new CorrectionAdvice(
                new CorrectionDecision(
                    CorrectionAction.OfferCorrection, decision.Word, decision.CorrectedWord, Kind: "symspell"),
                advice.Replacement),
            TypoGateAction.ApplyCorrection => new CorrectionAdvice(
                new CorrectionDecision(
                    CorrectionAction.ApplyCorrection, decision.Word, decision.CorrectedWord, Kind: "symspell"),
                advice.Replacement),
            _ => new CorrectionAdvice(CorrectionDecision.Proceed),
        };
    }
}
