using System.Text;
using Cotabby.Core.Spelling;
using Cotabby.Core.Text;

namespace Cotabby.Core.Support;

/// <summary>
/// A lexical snapshot of the caret, shared by correction and completion policy. A pause carries
/// no evidence that a word is finished. Only a delimiter commits a word.
/// </summary>
public static class CaretWordContext
{
    private const string ProseOpeners = "(\"'“‘«‹";
    private const string Connectors = "'’-";
    private const string CommittingPunctuation = ",;:!?";

    public readonly record struct CommittedWord(string Word, string Delimiter);

    /// <summary>
    /// The word being typed at the end of <paramref name="text"/>. Apostrophes and hyphens stay
    /// inside words. Code-like tokens and scripts without space-delimited words return null.
    /// </summary>
    public static string? UnfinishedWord(string text)
    {
        // An opening quote or parenthesis frames prose and is not part of the word. Only leading
        // openers are stripped, so punctuation inside call(wor, URLs and identifiers still excludes the token.
        var token = new GraphemeString(CurrentWordExtractor.TrailingToken(text));
        int start = token.PrefixLength(c => c.IsAnyOf(ProseOpeners));
        if (start == token.Count || !token[start].IsLetter
            || token.PrefixLength(c => c.IsLetter || IsConnector(c), start) != token.Count - start)
        {
            return null;
        }

        var word = token.Text[token.Offset(start)..];
        return word.EnumerateRunes().Any(IsUnspacedScript) ? null : word;
    }

    /// <summary>
    /// The word a delimiter just committed. The delimiter is one of <c>,;:!?</c>, a single space,
    /// or both in that order. A period is excluded because a dotted identifier or URL looks the
    /// same at this boundary, and any further whitespace means the writer has moved on.
    /// </summary>
    /// <remarks>
    /// Chromium and Electron editors publish a trailing typed space as U+00A0, so a no-break space
    /// at the very end commits the word too. It is reported as <c>" "</c>: it is one UTF-16 unit
    /// like the space, so delete counts stay exact, and a replacement re-types the plain space the
    /// user pressed rather than a literal no-break space.
    /// </remarks>
    public static CommittedWord? CommittedWordIn(string text)
    {
        var body = text;
        var delimiter = "";
        if (body.Length > 0 && IsTypedSpace(body[^1]))
        {
            body = body[..^1];
            delimiter = " ";
        }
        if (body.Length > 0 && CommittingPunctuation.Contains(body[^1]))
        {
            delimiter = body[^1] + delimiter;
            body = body[..^1];
        }

        if (delimiter.Length == 0 || CurrentWordExtractor.Extract(body) is not { } word
            || UnfinishedWord(body) != word)
        {
            return null;
        }
        return new CommittedWord(word, delimiter);
    }

    internal static bool IsConnector(Grapheme character) => character.IsAnyOf(Connectors);

    /// <summary>A space key press as the field reports it: a space, or Chromium's trailing no-break space.</summary>
    private static bool IsTypedSpace(char character) => character is ' ' or '\u00A0';

    // Upstream keeps this list apart from the CJK test in CompletionSeamGuard and the acceptance
    // list in SuggestionSessionReconciler. This one adds Thai and Lao and leaves out compatibility forms.
    internal static bool IsUnspacedScript(Rune scalar) => scalar.Value
        is (>= 0x0E00 and <= 0x0EFF) or (>= 0x3040 and <= 0x30FF) or (>= 0x3400 and <= 0x9FFF)
        or (>= 0xAC00 and <= 0xD7AF) or (>= 0x20000 and <= 0x3134F);
}
