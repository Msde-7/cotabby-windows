using System.Globalization;
using Cotabby.Core.Correction.Data;

namespace Cotabby.Core.Correction.Engine;

/// <summary>
/// Facade over the retype-derived typo engine. It applies the user-facing guards from retype's
/// <c>suggest_minor_typo</c> (non-prose characters, casing, script, apostrophes, elongations,
/// outer punctuation, proper-prefix and other-layout conflicts) before asking the neural noisy
/// channel engine, and returns an immutable decision. It is pure: no OS, hook or UI calls.
/// </summary>
public sealed class WordDecisionEngine
{
    private const string NonProseChars = "0123456789_@=+*&|$#%^~\\<>";
    private const string OuterLeadUs = "([\"{'";
    private const string OuterLeadIl = "([\"{";
    private const string OuterTrailUs = ".,!?;:)]}\"'";
    private const string OuterTrailIl = ".,!?;:)]}\"";

    private readonly Func<string, TypoEngine?> _engineForLayout;
    private readonly Func<string, FrequencyLexicon?> _lexiconForLayout;

    public WordDecisionEngine(
        Func<string, TypoEngine?> engineForLayout, Func<string, FrequencyLexicon?> lexiconForLayout)
    {
        _engineForLayout = engineForLayout;
        _lexiconForLayout = lexiconForLayout;
    }

    /// <summary>Decides what to do with one committed word in the given layout ("us" or "il").</summary>
    public WordDecision DecideWord(string layout, string word)
    {
        if (string.IsNullOrEmpty(word) || layout is not ("us" or "il")) return WordDecision.KeepDecision;
        var engine = _engineForLayout(layout);
        if (engine is null) return WordDecision.KeepDecision;

        // Mirrors the guards retype's suggest_minor_typo applies before its neural stage.
        if (word.Length < 3 || word.Length > 48) return WordDecision.KeepDecision;
        if (word.Any(c => NonProseChars.Contains(c)) || word.StartsWith('-')) return WordDecision.KeepDecision;
        if (layout == "us" && word.StartsWith(':')) return WordDecision.KeepDecision;

        string lang = layout == "us" ? "en" : "he";
        string core = StripOuterPunct(word, layout);
        if (!IsCleanScriptToken(core, lang)) return WordDecision.KeepDecision;
        if (core.Contains('-') || core.Contains('"')) return WordDecision.KeepDecision;

        // Apostrophe/contraction handling is a separate retype stage; the neural layer abstains.
        if (core.Contains('\'')) return WordDecision.KeepDecision;

        // Dotted identifiers/file names and URLs are not prose for the neural layer.
        if (word.TrimEnd('.', '!', '?', ',', ';', ':', '\'', '"', ')').Contains('.'))
        {
            return WordDecision.KeepDecision;
        }

        // Preserve intentional 4+ trailing elongations ("noooo", "חחחח").
        if (core.Length >= 4 && char.ToLowerInvariant(core[^1]) == char.ToLowerInvariant(core[^2])
            && char.ToLowerInvariant(core[^2]) == char.ToLowerInvariant(core[^3])
            && char.ToLowerInvariant(core[^3]) == char.ToLowerInvariant(core[^4]))
        {
            return WordDecision.KeepDecision;
        }

        bool isTitle = false;
        string low;
        if (layout == "us")
        {
            isTitle = core.Length > 0 && char.IsUpper(core[0]) && IsPythonLower(core[1..]);
            if (!(IsPythonLower(core) || isTitle)) return WordDecision.KeepDecision;
            // The neural stage itself only runs on strictly lowercase cores; Title-case fixes
            // come from retype's earlier special-case stages.
            if (!IsPythonLower(core)) return WordDecision.KeepDecision;
            low = core;
        }
        else
        {
            // Hebrew has no letter case and Python's islower() is false for it; retype's earlier
            // stages handle Hebrew, and the neural layer accepts it the same way.
            if (core.Any(char.IsUpper)) return WordDecision.KeepDecision;
            low = core;
        }

        // Neural noisy-channel layer conditions.
        if (low.Length < 4 || !IsCleanScriptToken(low, lang)) return WordDecision.KeepDecision;
        double curZipf = engine.Lexicon.SingleTokenZipf(low);
        if (curZipf >= 2.2) return WordDecision.KeepDecision;

        bool isProperPrefix = engine.Lexicon.IsCommonPrefix(low);
        double otherLayoutZipf = OtherLayoutZipf(core, layout);
        var pred = engine.Suggest(low, curZipf, isProperPrefix, otherLayoutZipf);
        if (pred is null || pred.Target == low) return WordDecision.KeepDecision;

        string fixedCore = isTitle ? char.ToUpperInvariant(pred.Target[0]) + pred.Target[1..] : pred.Target;
        int coreIndex = word.IndexOf(core, StringComparison.Ordinal);
        if (coreIndex < 0) return WordDecision.KeepDecision;
        string fixedWord = string.Concat(word.AsSpan(0, coreIndex), fixedCore, word.AsSpan(coreIndex + core.Length));
        if (fixedWord == word) return WordDecision.KeepDecision;

        var fixedKeys = PhysicalKeymap.StringToKeys(fixedWord, layout) ?? [];
        double curLm = engine.CharLm.MeanLogProb(low);
        double candLm = engine.CharLm.MeanLogProb(pred.Target);
        double deltaLm = candLm - curLm;
        string kind = pred.Align.DelCnt > 0 && pred.Align.DlOps == pred.Align.DelCnt ? "omit" : "ml";
        string reason = string.Create(CultureInfo.InvariantCulture,
            $"typo:{kind}(z:{curZipf:0.0}->{pred.TargetZipf:0.0}, Δlm:{deltaLm:+0.00;-0.00;0.00})");
        return new WordDecision.TypoFix(layout, word, fixedWord, kind, reason, pred.TargetZipf, fixedKeys);
    }

    private double OtherLayoutZipf(string core, string layout)
    {
        if (PhysicalKeymap.StringToKeys(core, layout) is not { } keys) return 0.0;
        string otherLayout = layout == "us" ? "il" : "us";
        string rendered = PhysicalKeymap.Render(keys, otherLayout);
        if (rendered.Length == 0) return 0.0;
        string otherCore = StripOuterPunct(rendered, otherLayout);
        if (otherCore.Length == 0) return 0.0;
        var otherLexicon = _lexiconForLayout(otherLayout);
        if (otherLexicon is null) return 0.0;
        string lookup = otherLayout == "us" ? otherCore.ToLowerInvariant() : otherCore;
        return otherLexicon.SingleTokenZipf(lookup);
    }

    internal static string StripOuterPunct(string text, string layout)
    {
        string lead = layout == "us" ? OuterLeadUs : OuterLeadIl;
        string trail = layout == "us" ? OuterTrailUs : OuterTrailIl;
        int start = 0;
        int end = text.Length;
        while (start < end && lead.Contains(text[start])) start++;
        while (end > start && trail.Contains(text[end - 1])) end--;
        return text[start..end];
    }

    internal static bool IsCleanScriptToken(string core, string lang)
    {
        if (core.Length == 0) return false;
        if (lang == "en")
        {
            if (core.StartsWith('\'') || core.StartsWith('-') || core.EndsWith('-')) return false;
            foreach (char c in core)
            {
                char lower = char.ToLowerInvariant(c);
                if (!((lower >= 'a' && lower <= 'z') || c == '\'' || c == '-')) return false;
            }
            return true;
        }
        if (lang == "he")
        {
            if (core.StartsWith('\'') || core.StartsWith('"') || core.StartsWith('-') || core.EndsWith('-')) return false;
            foreach (char c in core)
            {
                if (!((c >= '\u05d0' && c <= '\u05ea') || c == '\'' || c == '"' || c == '-')) return false;
            }
            return true;
        }
        return true;
    }

    private static bool IsPythonLower(string text)
    {
        bool hasCased = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (System.Text.Rune.IsUpper(rune)) return false;
            if (System.Text.Rune.IsLower(rune)) hasCased = true;
        }
        return hasCased;
    }
}
