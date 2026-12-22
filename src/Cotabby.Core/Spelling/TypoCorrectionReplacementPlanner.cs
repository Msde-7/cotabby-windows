using Cotabby.Core.Suggestions;
using Cotabby.Core.Support;

namespace Cotabby.Core.Spelling;

/// <summary>
/// The exact edit that replaces one verified trailing typo. Delete
/// <paramref name="DeletingUtf16Count"/> UTF-16 units before the caret, then insert
/// <paramref name="ReplacementText"/>. Both cover the committing delimiter as well as the word.
/// </summary>
public readonly record struct TypoCorrectionReplacement(int DeletingUtf16Count, string ReplacementText);

/// <summary>
/// Builds a fail-closed replacement from the latest text before the caret. Accepted corrections
/// and automatic fixes both plan through here, so neither can delete a different word after the
/// user keeps typing.
/// </summary>
public static class TypoCorrectionReplacementPlanner
{
    /// <param name="expectedTypo">The word to replace, or the last two words for a fix that spans both.</param>
    public static TypoCorrectionReplacement? Plan(
        string precedingText, string expectedTypo, string correctedWord, bool requiresTrailingSpace)
    {
        var correction = correctedWord.Trim();
        if (correction.Length == 0 || correction == expectedTypo
            || CaretWordContext.CommittedWordIn(precedingText) is not { } live
            || !EndsWithTypo(precedingText[..^live.Delimiter.Length], live.Word, expectedTypo)
            || (requiresTrailingSpace && live.Delimiter != " "))
        {
            return null;
        }

        return new TypoCorrectionReplacement(
            (expectedTypo + live.Delimiter).Length, correction + live.Delimiter);
    }

    /// <summary>
    /// True when <paramref name="body"/> ends in exactly the typo. A typo of several words has to
    /// start a word and end in the live one, so part of a longer word is never replaced.
    /// </summary>
    private static bool EndsWithTypo(string body, string liveWord, string typo)
    {
        if (liveWord == typo) return true;
        if (!typo.EndsWith(" " + liveWord, StringComparison.Ordinal)
            || !SuggestionSessionReconciler.SpaceNormalized(body).EndsWith(typo, StringComparison.Ordinal))
        {
            return false;
        }
        int start = body.Length - typo.Length;
        return start == 0 || char.IsWhiteSpace(body[start - 1]);
    }
}
