using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Cotabby.Core.Text;

namespace Cotabby.Core.Support;

/// <summary>
/// Why a raw completion was reduced to empty ghost text. Logging this separates "the model produced
/// nothing usable" from "a safety or echo filter dropped a real completion", which point at
/// opposite fixes.
/// </summary>
public enum CompletionSuppressionReason
{
    /// <summary>The model emitted only whitespace, or nothing.</summary>
    EmptyGeneration,

    /// <summary>Raw output existed but was entirely control markers, reasoning blocks, scaffolding
    /// labels or newlines.</summary>
    NormalizedToEmpty,

    /// <summary>The completion began by repeating text that already follows the caret.</summary>
    DuplicatesTrailingText,

    /// <summary>The completion echoed the tail of the preceding text in full.</summary>
    EchoesPrecedingText,

    /// <summary>Printable characters survived but carried characters <see cref="InsertionSafetyGate"/> refuses.</summary>
    UnsafeToInsert,

    /// <summary>Nothing but punctuation or symbols survived.</summary>
    NoWordContent,

    /// <summary>Closing punctuation offered right after the user typed a space.</summary>
    PunctuationAfterSpace,

    /// <summary>Forum or chat residue, stray markup, or the model talking back about the prompt.</summary>
    Scaffolding,

    /// <summary>A short word sequence looping back to back.</summary>
    RepetitiveContent,

    /// <summary>The completion restarted the words just before the caret.</summary>
    CopiesPrecedingText,
}

/// <summary>The request fields the normalizer reads.</summary>
/// <param name="Prompt">The rendered prompt, stripped when the model echoes it.</param>
/// <param name="PrecedingText">The caret prefix the prompt ends with.</param>
/// <param name="TrailingText">The field's text after the caret.</param>
/// <param name="IsMultiLineEnabled">Whether a completion may span lines.</param>
/// <param name="WordRange">The word-count preset the suggestion is held to, if any.</param>
public sealed record SuggestionNormalizationRequest(
    string Prompt,
    string PrecedingText,
    string TrailingText = "",
    bool IsMultiLineEnabled = false,
    SuggestionWordRange? WordRange = null);

/// <summary>
/// What normalizing reads from one request, derived once. A streamed completion is normalized
/// again for every partial, and deriving these from a long caret text and prompt each time cost
/// about a millisecond and half a megabyte per token.
/// </summary>
public sealed class SuggestionNormalizationContext
{
    /// <summary>Words before the caret a leading echo is looked for in.</summary>
    internal const int EchoSearchWords = 15;

    private readonly Lazy<List<string>> _precedingTailWords;
    private readonly Lazy<string?> _copiedRunTail;

    public SuggestionNormalizationContext(SuggestionNormalizationRequest request)
    {
        Request = request;
        Prompt = SuggestionTextNormalizer.NormalizeLineEndings(request.Prompt);
        PrecedingText = SuggestionTextNormalizer.NormalizeLineEndings(request.PrecedingText);
        _precedingTailWords = new(() =>
        {
            var words = GraphemeString.Words(request.PrecedingText);
            return words.GetRange(Math.Max(0, words.Count - EchoSearchWords), Math.Min(words.Count, EchoSearchWords));
        });
        _copiedRunTail = new(() => CompletionContentPolicy.CopiedRunTail(request.PrecedingText));
    }

    public SuggestionNormalizationRequest Request { get; }

    /// <summary>The prompt with the line endings the output is compared in.</summary>
    internal string Prompt { get; }

    /// <summary>The caret text with the line endings the output is compared in.</summary>
    internal string PrecedingText { get; }

    /// <summary>The last <see cref="EchoSearchWords"/> whitespace-separated words before the caret.</summary>
    internal List<string> PrecedingTailWords => _precedingTailWords.Value;

    /// <summary>The words before the caret a completion must not repeat, or null when there are too few.</summary>
    internal string? CopiedRunTail => _copiedRunTail.Value;
}

/// <summary>
/// Outcome of normalizing one raw completion. <c>Suppression</c> is null whenever <c>Text</c> is
/// non-empty.
/// </summary>
public readonly record struct SuggestionNormalizationResult(string Text, CompletionSuppressionReason? Suppression);

/// <summary>
/// The last-mile cleanup that turns raw model output into inline ghost text. Pure, so the same
/// request and raw output always give the same suggestion.
/// </summary>
public static partial class SuggestionTextNormalizer
{
    /// <summary>
    /// Section-header labels the prompts use, plus close variants small models hallucinate. Matching
    /// is anchored to this set so user text that merely contains a colon ("Note: buy milk") is never
    /// treated as scaffolding. Longest first, so "Text before the caret:" wins over a shorter sibling.
    /// </summary>
    private static readonly string[] LabelsByLengthDescending = new[]
    {
        "Text before the caret:",
        "Text before caret:",
        "Text after the caret:",
        "Text after caret:",
        "User Profile Context:",
        "Your style preferences:",
        "Final instruction:",
        "Screen context:",
        "Screen content:",
        "User's clipboard:",
        "Continuation:",
        "Application:",
        "Task:",
        "App:",
    }.OrderByDescending(label => label.Length).ToArray();

    [GeneratedRegex(@"<think>[\s\S]*?</think>")]
    private static partial Regex CompleteThinkBlock();

    [GeneratedRegex(@"<think>[\s\S]*")]
    private static partial Regex DanglingThinkBlock();

    /// <summary>
    /// Normalizes one raw completion and, when the result is empty, attributes the suppression to a
    /// specific cause.
    /// </summary>
    public static SuggestionNormalizationResult NormalizeDetailed(
        string rawSuggestion, SuggestionNormalizationRequest request) =>
        NormalizeDetailed(rawSuggestion, new SuggestionNormalizationContext(request));

    /// <summary>
    /// <see cref="NormalizeDetailed(string, SuggestionNormalizationRequest)"/> with what the request
    /// gives already derived, for normalizing many partials of one completion.
    /// </summary>
    public static SuggestionNormalizationResult NormalizeDetailed(
        string rawSuggestion, SuggestionNormalizationContext context)
    {
        var request = context.Request;
        bool rawHadContent = !ScalarSets.IsBlank(rawSuggestion);
        // Upstream deletes every CR. Windows hosts such as RichEdit break lines with a lone CR, which
        // reaches the prompt and can come back in the output, so CRLF and a lone CR become LF.
        string normalized = NormalizeLineEndings(rawSuggestion);

        // Opening and role markers are removed in place, and anything from a stop marker onward
        // (a hallucinated new turn) is truncated.
        normalized = ControlTokenMarkers.Sanitize(normalized);
        normalized = StripThinkBlocks(normalized);
        // A line break the model wrote before its continuation still separates two words.
        (normalized, bool removedLeadingNewline) = StripPromptEcho(normalized, context);
        removedLeadingNewline |= StartsWithLineBreak(normalized);
        normalized = ScalarSets.Trim(normalized, IsControlOrNewline);

        // Small models often emit leading newlines before the continuation. They are trimmed before
        // collapsing to one line, so "\ndelicious" is not misread as an empty first line.
        normalized = ScalarSets.Trim(normalized, ScalarSets.IsNewline);

        // Stripping a leading run of known labels also runs before the single-line collapse, so a
        // model that stacks label lines still surfaces the real continuation.
        (normalized, bool brokeBeforeLabel) = StripLeadingScaffoldingLabels(normalized);
        removedLeadingNewline |= brokeBeforeLabel || StartsWithLineBreak(normalized);
        normalized = ScalarSets.Trim(normalized, ScalarSets.IsNewline);
        normalized = PromptPrefaceEchoFilter.Truncated(normalized);

        if (request.IsMultiLineEnabled)
        {
            // Keep content up to the first blank line, which stops runaway paragraph generation.
            int blankLine = normalized.IndexOf("\n\n", StringComparison.Ordinal);
            if (blankLine >= 0) normalized = normalized[..blankLine];
            // A leading space can be the only boundary between the existing word and the next one,
            // so only trailing formatting is trimmed here.
            normalized = ScalarSets.TrimEnd(normalized, ScalarSets.IsWhitespaceOrNewline);
        }
        else
        {
            // Only the immediate continuation line is surfaced. After a removed line break, leading
            // whitespace is formatting too.
            if (removedLeadingNewline) normalized = TrimLeadingWhitespace(normalized);
            int start = 0;
            while (start < normalized.Length && normalized[start] == '\n') start++;
            int end = normalized.IndexOf('\n', start);
            if (start < normalized.Length) normalized = end < 0 ? normalized[start..] : normalized[start..end];
        }

        // A completion that starts by repeating text already after the caret is unusable. Showing
        // only the remainder often produces confusing mid-word ghosts.
        if (TrailingDuplicationFilter.DuplicatesTrailingText(normalized, request.TrailingText))
        {
            return new(string.Empty, CompletionSuppressionReason.DuplicatesTrailingText);
        }

        // Strip leading words that repeat the tail of the preceding text. A full collapse here
        // means the model only re-emitted the preceding text.
        string beforeEchoStrip = normalized;
        normalized = StripEchoPrefix(normalized, context.PrecedingTailWords);
        bool collapsedByEcho = beforeEchoStrip.Length > 0 && normalized.Length == 0;

        // Flattening a leading line break must not glue two words together. It is decided on the text
        // that survived, so an echo, punctuation or a script without spaces gets no unwanted space.
        if (removedLeadingNewline && !request.IsMultiLineEnabled && SeparatesWords(request.PrecedingText, normalized))
        {
            normalized = " " + normalized;
        }

        // Space management runs after echo suppression because stripping echoed words can expose a
        // leading space. When the preceding text already ends with whitespace that space is dropped.
        // Otherwise it passes through as the word boundary the user needs.
        if (ScalarSets.EndsWithWhitespace(request.PrecedingText))
        {
            normalized = TrimLeadingWhitespace(normalized);
        }

        if (!InsertionSafetyGate.IsSafeToInsert(normalized))
        {
            return new(string.Empty, SuppressionForEmptyResult(collapsedByEcho, rawHadContent, normalized));
        }

        if (CompletionContentPolicy.Rejection(normalized, request.PrecedingText, context.CopiedRunTail) is { } rejection)
        {
            return new(string.Empty, rejection);
        }

        if (request.WordRange is { } range && !request.IsMultiLineEnabled)
        {
            normalized = SuggestionLengthPolicy.Trimmed(normalized, range.LowWords, range.HighWords);
        }

        return new(normalized, null);
    }

    /// <summary>
    /// Removes an echoed prompt, then an echoed caret prefix, from the front of the output, and tells
    /// whether a line break was removed right before what is left.
    /// </summary>
    private static (string Text, bool RemovedNewline) StripPromptEcho(string text, SuggestionNormalizationContext context)
    {
        // The output's line endings are already normalized, so the inputs are compared the same way.
        string normalized = text;
        bool removedNewline = false;
        string prompt = context.Prompt;
        string precedingText = context.PrecedingText;
        if (prompt.Length > 0 && normalized.StartsWith(prompt, StringComparison.Ordinal))
        {
            normalized = normalized[prompt.Length..];
            removedNewline = StartsWithLineBreak(normalized);
            normalized = removedNewline && !context.Request.IsMultiLineEnabled
                ? StripFormattingBefore(precedingText, normalized)
                : ScalarSets.Trim(normalized, IsControlOrNewline);
        }
        if (precedingText.Length > 0 && normalized.StartsWith(precedingText, StringComparison.Ordinal))
        {
            normalized = normalized[precedingText.Length..];
            // The break came before the echoed prefix, not between it and what follows.
            removedNewline = false;
        }
        return (normalized, removedNewline);
    }

    /// <summary>
    /// Drops leading formatting but stops where <paramref name="prefix"/> begins, so whitespace that
    /// belongs to an echoed caret prefix is kept for it to match.
    /// </summary>
    private static string StripFormattingBefore(string prefix, string text)
    {
        int start = 0;
        while (start < text.Length && IsFormatting(Rune.GetRuneAt(text, start))
            && (prefix.Length == 0 || !text.AsSpan(start).StartsWith(prefix, StringComparison.Ordinal)))
        {
            start += Rune.GetRuneAt(text, start).Utf16SequenceLength;
        }
        return text[start..];
    }

    /// <summary>Whether a line break sits in the run of whitespace and control characters that starts the text.</summary>
    private static bool StartsWithLineBreak(string text)
    {
        foreach (var scalar in text.EnumerateRunes())
        {
            if (ScalarSets.IsNewline(scalar)) return true;
            if (!IsFormatting(scalar)) return false;
        }
        return false;
    }

    /// <summary>Whether text that followed a removed line break needs a space after the text before the caret.</summary>
    private static bool SeparatesWords(string precedingText, string text)
    {
        if (GraphemeString.FirstOf(text) is not { } first || GraphemeString.LastOf(precedingText) is not { } last) return false;
        if (!StartsNewToken(first) || IsUnspaced(first) || IsUnspaced(last)) return false;
        // GhostSpaceBoundary reads a leading straight quote as closing the word before the caret.
        // After a line break it can only open a quotation.
        string judged = text[0] switch
        {
            '"' => "\u201C" + text[1..],
            '\'' => "\u2018" + text[1..],
            _ => text,
        };
        return GhostSpaceBoundary.NeedsLeadingSpace(judged, precedingText);

        static bool IsUnspaced(Grapheme character)
        {
            foreach (var scalar in character.Span.EnumerateRunes())
            {
                if (CaretWordContext.IsUnspacedScript(scalar)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Whether a character begins a word of its own. Closing and connecting punctuation attaches to
    /// what comes before it, while brackets, quotes and symbols such as "$" or an emoji do not.
    /// </summary>
    private static bool StartsNewToken(Grapheme character) =>
        character.IsLetterOrNumber || character.IsAnyOf("\"'")
        || Rune.GetUnicodeCategory(character.Scalar)
            is UnicodeCategory.OpenPunctuation or UnicodeCategory.InitialQuotePunctuation
            or UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol
            or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol;

    private static string TrimLeadingWhitespace(string text)
    {
        var graphemes = new GraphemeString(text);
        return text[graphemes.Offset(graphemes.PrefixLength(g => g.IsWhitespace))..];
    }

    internal static string NormalizeLineEndings(string text) =>
        text.Contains('\r') ? text.Replace("\r\n", "\n").Replace('\r', '\n') : text;

    /// <summary>
    /// Names the most specific cause of an empty outcome at the safety gate, which rejects empty,
    /// whitespace-only and control-glyph output alike.
    /// </summary>
    private static CompletionSuppressionReason SuppressionForEmptyResult(
        bool collapsedByEcho, bool rawHadContent, string normalized)
    {
        if (collapsedByEcho) return CompletionSuppressionReason.EchoesPrecedingText;
        if (!ScalarSets.IsBlank(normalized)) return CompletionSuppressionReason.UnsafeToInsert;
        return rawHadContent
            ? CompletionSuppressionReason.NormalizedToEmpty
            : CompletionSuppressionReason.EmptyGeneration;
    }

    /// <summary>
    /// Removes the first complete reasoning block, then any dangling open tag left when generation
    /// hit the token limit before the block was closed.
    /// </summary>
    private static string StripThinkBlocks(string text)
    {
        if (!text.Contains("<think>", StringComparison.Ordinal)) return text;
        string result = CompleteThinkBlock().Replace(text, string.Empty, 1);
        return DanglingThinkBlock().Replace(result, string.Empty, 1);
    }

    /// <summary>
    /// Finds the longest run of words ending the preceding text that also starts the suggestion,
    /// then strips that overlap. Returns empty if the entire suggestion is echoed. Every offset in
    /// the preceding tail is tried, so "hi i like" + "i like to eat" finds the two-word overlap.
    /// </summary>
    /// <param name="precedingWords">The last words before the caret, at most <see cref="SuggestionNormalizationContext.EchoSearchWords"/>.</param>
    private static string StripEchoPrefix(string suggestion, List<string> precedingWords)
    {
        var suggestionWords = new GraphemeString(suggestion).Split(g => g.IsWhitespace);
        if (suggestionWords.Count == 0) return suggestion;
        if (precedingWords.Count == 0) return suggestion;

        // If the model echoes 15 or more words the empty-result guard should drop the suggestion.
        int maxSearchDepth = Math.Min(precedingWords.Count, SuggestionNormalizationContext.EchoSearchWords);
        int bestOverlap = 0;
        for (int offset = 1; offset <= Math.Min(maxSearchDepth, suggestionWords.Count); offset++)
        {
            bool matches = true;
            for (int index = 0; index < offset && matches; index++)
            {
                matches = string.Equals(
                    precedingWords[precedingWords.Count - offset + index],
                    suggestion[suggestionWords[index]],
                    StringComparison.OrdinalIgnoreCase);
            }
            if (matches) bestOverlap = offset;
        }

        if (bestOverlap == 0) return suggestion;
        if (bestOverlap >= suggestionWords.Count) return string.Empty;

        // Slice where the last echoed word ends, keeping the whitespace that follows it.
        return suggestion[suggestionWords[bestOverlap - 1].End..];
    }

    /// <summary>
    /// Removes a leading run of known scaffolding labels, whether each sits on its own line or inline
    /// before the continuation, and tells whether a line break went with them. A label appearing later
    /// in the text is left alone.
    /// </summary>
    private static (string Text, bool RemovedNewline) StripLeadingScaffoldingLabels(string text)
    {
        string working = text;
        bool removedNewline = false;
        while (true)
        {
            // Leading whitespace is dropped only when a label actually matches.
            string leading = TrimLeadingWhitespace(working);
            string? label = LabelsByLengthDescending.FirstOrDefault(
                candidate => leading.StartsWith(candidate, StringComparison.OrdinalIgnoreCase));
            if (label is null) return (working, removedNewline);
            removedNewline |= StartsWithLineBreak(working);
            working = leading[label.Length..];
        }
    }

    private static bool IsControlOrNewline(Rune scalar) =>
        ScalarSets.IsControl(scalar) || ScalarSets.IsNewline(scalar);

    private static bool IsFormatting(Rune scalar) =>
        ScalarSets.IsControl(scalar) || ScalarSets.IsWhitespaceOrNewline(scalar);
}

/// <summary>
/// The single predicate for "is this safe to put on screen and insert". It rejects completions that
/// are non-empty but would insert nothing a user wants. Punctuation-only output is not judged here,
/// because a lone ")" or "." is a legitimate inline completion.
/// <para>
/// The ghost is the user's only preview of what the accept key types, so characters that draw nothing
/// or reorder the text around them are refused. Joiners, direction marks and variation selectors stay,
/// because Persian, Indic, right-to-left and emoji text is spelled with them.
/// </para>
/// </summary>
public static class InsertionSafetyGate
{
    public static bool IsSafeToInsert(string completion)
    {
        if (completion.Length == 0) return false;

        bool sawVisibleContent = false;
        var scalars = completion.EnumerateRunes().ToArray();
        for (int index = 0; index < scalars.Length; index++)
        {
            int flagEnd = SubdivisionFlagEnd(scalars, index);
            if (flagEnd > index)
            {
                sawVisibleContent = true;
                index = flagEnd;
                continue;
            }
            var scalar = scalars[index];
            if (IsRefused(scalar.Value)) return false;
            if (!ScalarSets.IsWhitespaceOrNewline(scalar) && !IsPermittedInvisible(scalar.Value)) sawVisibleContent = true;
        }
        return sawVisibleContent;
    }

    private static bool IsRefused(int scalar) => scalar switch
    {
        // A line feed is content in a multi-line completion. Any other control is corruption.
        0x0A => false,
        < 0x20 or (>= 0x7F and <= 0x9F) => true,
        // A soft hyphen shows only where the host breaks a line at it.
        0xAD => true,
        // Embeddings, overrides and isolates reorder the text after them.
        (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069) => true,
        // Line and paragraph separators break lines in some hosts and draw nothing in others.
        0x2028 or 0x2029 => true,
        // Zero-width spaces, word joiners, invisible operators and deprecated format controls.
        0x180E or 0x200B or 0xFEFF or (>= 0x2060 and <= 0x2065) or (>= 0x206A and <= 0x206F) => true,
        // Tags mirror ASCII invisibly. A flag that needs them is stepped over before this.
        >= 0xE0000 and <= 0xE007F => true,
        // A replacement character means the detokenizer produced bytes it could not decode.
        0xFFFD => true,
        _ => false,
    };

    /// <summary>Joiners, direction marks and variation selectors, which draw nothing on their own.</summary>
    private static bool IsPermittedInvisible(int scalar) =>
        scalar is 0x061C or (>= 0x200C and <= 0x200F) or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF);

    /// <summary>
    /// The index of the last scalar of a flag such as Scotland's that starts at <paramref name="start"/>,
    /// or <paramref name="start"/> when there is none. It is a black flag, the region as three to seven
    /// tag letters or digits, and a cancel tag.
    /// </summary>
    private static int SubdivisionFlagEnd(Rune[] scalars, int start)
    {
        if (scalars[start].Value != 0x1F3F4) return start;
        int index = start + 1;
        while (index < scalars.Length
            && scalars[index].Value is (>= 0xE0030 and <= 0xE0039) or (>= 0xE0061 and <= 0xE007A))
        {
            index++;
        }
        return index - start - 1 is >= 3 and <= 7 && index < scalars.Length && scalars[index].Value == 0xE007F
            ? index
            : start;
    }
}
