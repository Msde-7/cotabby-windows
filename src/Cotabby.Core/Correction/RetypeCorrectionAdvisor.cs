using Cotabby.Core.Input;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Support;

namespace Cotabby.Core.Correction;

/// <summary>
/// Outcome of checking the text just before the caret with the Rust <c>retype</c> engine.
/// </summary>
public readonly record struct RetypeAdvice(
    TypoGateDecision Decision,
    TypoCorrectionReplacement? Replacement = null,
    string? SwitchToLayout = null)
{
    public static RetypeAdvice Proceed => new(TypoGateDecision.Proceed);
}

/// <summary>
/// Adapts <see cref="IRetypeEngine"/> (Rust <c>uriva/retype</c> v0.3.4) to Cotabby's coordinator
/// pipeline. Handles English/Hebrew minor typos, missing-space splits, space-shift merges,
/// contextual real-word fixes, and optional automatic English/Hebrew keyboard layout switching.
/// </summary>
/// <remarks>
/// The engine and <see cref="CommonMisspellings"/> are the only sources of typo fixes. A word they
/// leave alone stays as typed. A dictionary is never asked, because it takes every name, brand,
/// technical term and foreign word it does not list for a typo and rewrites it.
/// </remarks>
public sealed class RetypeCorrectionAdvisor(IRetypeEngine engine, IKeyboardLayoutService? layouts = null)
{
    public bool IsReady => engine.IsReady;

    /// <summary>
    /// Evaluates a committed word (trailing space or punctuation) in <paramref name="precedingText"/>.
    /// </summary>
    public RetypeAdvice Advise(string precedingText, SuggestionSettings settings)
    {
        if (!settings.RetypeEnabled || !engine.IsReady) return RetypeAdvice.Proceed;
        if (CaretWordContext.CommittedWordIn(precedingText) is not { } current) return RetypeAdvice.Proceed;

        int wordStart = precedingText.Length - current.Word.Length - current.Delimiter.Length;
        // Extract up to 6 preceding words on the same line for ContextGRU-LM & two-word fixes.
        var (prevWord, prevContext) = ExtractContext(precedingText, wordStart);
        bool trailingSpace = current.Delimiter is " " or "\u00A0";

        IReadOnlyList<string> enabledLayouts = ResolveEnabledLayouts(settings);
        bool allowSwitch = settings.AutoSwitchKeyboardLayout && enabledLayouts.Count >= 2 && trailingSpace;
        bool allowTypos = settings.Typos.SuppressCompletionsOnTypo;
        if (!allowSwitch && !allowTypos) return RetypeAdvice.Proceed;

        string? activeLayout = layouts?.GetActiveLayoutCode();
        var decision = engine.Evaluate(new RetypeEvaluationRequest
        {
            Mode = "committed",
            Word = current.Word,
            PrevWord = prevWord,
            PrevContext = prevContext,
            Layout = activeLayout,
            EnabledLayouts = enabledLayouts,
            AllowTypoCorrection = allowTypos,
            AllowContextAndSpaceFixes = allowTypos && trailingSpace,
            AllowLayoutSwitch = allowSwitch,
        });

        if (decision.Action == RetypeAction.Switch && decision.ToText.Length > 0)
        {
            return Plan(
                TypoGateDecision.ApplyCorrection(current.Word, decision.ToText), precedingText, decision.ToLayout);
        }

        string typo = current.Word;
        string? corrected = null;
        if (decision.Action == RetypeAction.Typo && decision.ToText.Length > 0)
        {
            // A space-shift, merge or contextual fix covers the word before as well.
            if (decision.ReplacesPrevWord && prevWord is not null) typo = prevWord + " " + current.Word;
            corrected = decision.ToText;
        }
        else if (allowTypos)
        {
            corrected = CommonMisspellings.FixFor(current.Word);
        }
        if (corrected is null || corrected == typo) return RetypeAdvice.Proceed;

        if (trailingSpace && settings.Typos.AutomaticallyFixTypos)
        {
            return Plan(TypoGateDecision.ApplyCorrection(typo, corrected), precedingText);
        }
        return settings.Typos.OfferTypoCorrections
            ? Plan(TypoGateDecision.OfferCorrection(typo, corrected), precedingText)
            : new RetypeAdvice(TypoGateDecision.Suppress);
    }

    /// <summary>The advice with its edit, or nothing to do when the text does not end in the words to replace.</summary>
    private static RetypeAdvice Plan(TypoGateDecision decision, string precedingText, string? switchToLayout = null) =>
        TypoCorrectionReplacementPlanner.Plan(
            precedingText, decision.Word!, decision.CorrectedWord!,
            requiresTrailingSpace: decision.Action == TypoGateAction.ApplyCorrection) is { } replacement
            ? new RetypeAdvice(decision, replacement, switchToLayout)
            : RetypeAdvice.Proceed;

    internal static (string? PrevWord, IReadOnlyList<string> PrevContext) ExtractContext(
        string precedingText, int wordStart)
    {
        if (wordStart <= 0) return (null, []);
        int lineStart = precedingText.LastIndexOfAny(['\r', '\n'], wordStart - 1) + 1;
        string before = SuggestionSessionReconciler.SpaceNormalized(precedingText[lineStart..wordStart]);
        if (string.IsNullOrWhiteSpace(before)) return (null, []);

        var tokens = before.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return (null, []);

        // Two-word fixes (space-shift, space-merge, contextual lookahead) only apply when separated
        // by a single space with no extra punctuation/breaks between them.
        bool singleSpaceSeparated = before.EndsWith(' ') && (before.Length < 2 || before[^2] != ' ');
        string? prevWord = singleSpaceSeparated ? tokens[^1] : null;

        int skip = Math.Max(0, tokens.Length - 6);
        var context = new List<string>(tokens.Length - skip);
        for (int i = skip; i < tokens.Length; i++) context.Add(tokens[i]);
        return (prevWord, context);
    }

    private IReadOnlyList<string> ResolveEnabledLayouts(SuggestionSettings settings)
    {
        if (layouts is not null)
        {
            return layouts.GetInstalledLayoutCodes();
        }
        var codes = new List<string>(2);
        foreach (string dict in settings.SpellingDictionaries)
        {
            string? layout = dict.ToLowerInvariant() switch
            {
                "en" => "us",
                "he" => "il",
                _ => null,
            };
            if (layout is not null && !codes.Contains(layout)) codes.Add(layout);
        }
        return codes.Count > 0 ? codes : ["us"];
    }
}
