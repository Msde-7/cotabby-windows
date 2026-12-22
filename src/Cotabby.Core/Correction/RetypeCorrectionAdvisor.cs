using Cotabby.Core.Input;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Support;

namespace Cotabby.Core.Correction;

/// <summary>
/// Outcome of checking the text just before the caret with the Rust <c>retype</c> engine
/// (and optional dictionary fallback for non-EN/HE languages).
/// </summary>
public readonly record struct RetypeAdvice(
    TypoGateDecision Decision,
    TypoCorrectionReplacement? Replacement = null,
    string? SwitchToLayout = null);

/// <summary>
/// Adapts <see cref="IRetypeEngine"/> (Rust <c>uriva/retype</c> v0.3.4) to Cotabby's coordinator
/// pipeline. Handles English/Hebrew minor typos, missing-space splits, space-shift merges,
/// contextual real-word fixes, and optional automatic English/Hebrew keyboard layout switching.
/// </summary>
public sealed class RetypeCorrectionAdvisor(
    IRetypeEngine engine,
    IKeyboardLayoutService? layouts = null,
    TypoCorrectionAdvisor? fallback = null)
{
    public bool IsReady => engine.IsReady;

    /// <summary>
    /// Evaluates a committed word (trailing space or punctuation) in <paramref name="precedingText"/>.
    /// </summary>
    public RetypeAdvice Advise(string precedingText, SuggestionSettings settings)
    {
        if (settings.RetypeEnabled && engine.IsReady)
        {
            var retypeAdvice = AdviseWithRetype(precedingText, settings);
            if (retypeAdvice.Decision.Action != TypoGateAction.Proceed)
            {
                return retypeAdvice;
            }
        }

        if (fallback is not null && settings.Typos.SuppressCompletionsOnTypo)
        {
            var dict = fallback.Advise(precedingText, settings.SpellingDictionaries, settings.Typos);
            if (dict.Decision.Action != TypoGateAction.Proceed)
            {
                return new RetypeAdvice(dict.Decision, dict.Replacement);
            }
        }

        return new RetypeAdvice(TypoGateDecision.Proceed);
    }

    private RetypeAdvice AdviseWithRetype(string precedingText, SuggestionSettings settings)
    {
        var committed = CaretWordContext.CommittedWordIn(precedingText);
        if (committed is not { } current) return new RetypeAdvice(TypoGateDecision.Proceed);

        int wordStart = precedingText.Length - current.Word.Length - current.Delimiter.Length;
        // Extract up to 6 preceding words on the same line for ContextGRU-LM & two-word fixes.
        var (prevWord, prevContext) = ExtractContext(precedingText, wordStart);
        bool trailingSpace = current.Delimiter is " " or "\u00A0";

        IReadOnlyList<string> enabledLayouts = ResolveEnabledLayouts(settings);
        bool allowSwitch = settings.AutoSwitchKeyboardLayout && enabledLayouts.Count >= 2 && trailingSpace;
        bool allowTypos = settings.Typos.SuppressCompletionsOnTypo && settings.Typos.OfferTypoCorrections;
        if (!allowSwitch && !allowTypos) return new RetypeAdvice(TypoGateDecision.Proceed);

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

        if (decision.Action == RetypeAction.None || string.IsNullOrEmpty(decision.ToText))
        {
            return new RetypeAdvice(TypoGateDecision.Proceed);
        }

        if (decision.Action == RetypeAction.Switch)
        {
            int deleteCount = current.Word.Length + current.Delimiter.Length;
            string replacementText = decision.ToText + current.Delimiter;
            var gateDecision = new TypoGateDecision(TypoGateAction.ApplyCorrection, current.Word, decision.ToText);
            return new RetypeAdvice(
                gateDecision,
                new TypoCorrectionReplacement(deleteCount, replacementText),
                SwitchToLayout: decision.ToLayout);
        }

        // Typo, missing-space, space-shift, or contextual fix.
        string targetSpan = decision.ReplacesPrevWord && prevWord is not null
            ? prevWord + " " + current.Word
            : current.Word;
        if (string.Equals(targetSpan, decision.ToText, StringComparison.Ordinal))
        {
            return new RetypeAdvice(TypoGateDecision.Proceed);
        }

        int spanDelete = targetSpan.Length + current.Delimiter.Length;
        // Verify the preceding text actually ends with the exact span we plan to delete.
        string expectedSuffix = targetSpan + current.Delimiter;
        if (!SuggestionSessionReconciler.SpaceNormalized(precedingText)
                .EndsWith(SuggestionSessionReconciler.SpaceNormalized(expectedSuffix), StringComparison.Ordinal))
        {
            return new RetypeAdvice(TypoGateDecision.Proceed);
        }

        bool autoApply = trailingSpace && settings.Typos.AutomaticallyFixTypos;
        var action = autoApply ? TypoGateAction.ApplyCorrection : TypoGateAction.OfferCorrection;
        return new RetypeAdvice(
            new TypoGateDecision(action, targetSpan, decision.ToText),
            new TypoCorrectionReplacement(spanDelete, decision.ToText + current.Delimiter));
    }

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
