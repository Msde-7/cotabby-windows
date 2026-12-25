using Cotabby.Core.Text;

namespace Cotabby.Core.Support;

/// <summary>
/// Renders the prompt for the base-model completion pipeline.
/// <para>
/// A base model has no instruction-following channel and will continue a bare "Task:" line as if
/// it were the document. This renderer treats the model as a pure text continuer. Persona,
/// language and supporting context are folded into a short conditioning preface, and the exact
/// caret prefix is the last thing in the prompt. Spaces, line breaks and indentation remain part of
/// the text the model continues.
/// </para>
/// Sections are budgeted through <see cref="PromptSectionBudget"/> so a large glossary or clipboard
/// can never crowd out the caret text.
/// </summary>
public static class BaseCompletionPromptRenderer
{
    /// <summary>Total character budget for the preface plus caret prefix.</summary>
    public const int DefaultContextBudget = 6400;

    /// <summary>Bound on the quoted text after the caret.</summary>
    private const int MaxFollowingCharacters = 192;

    /// <param name="prefixText">The windowed text before the caret, rendered last and verbatim.</param>
    /// <param name="userName">The writer's name, stated only at a sign-off.</param>
    /// <param name="trailingText">Text after the caret, quoted as reference material.</param>
    /// <param name="extendedContext">Free-form notes from the user.</param>
    /// <param name="languageInstruction">Language conditioning sentence.</param>
    /// <param name="clipboardContext">Distilled clipboard text.</param>
    /// <param name="surfaceLines">Composed description of the writing surface, one fact group per line.</param>
    /// <param name="historyExamples">Passages of the user's own earlier writing.</param>
    /// <param name="screenContext">Recognized text near the field on screen.</param>
    /// <param name="maxScreenCharacters">Cap on the screen section, smaller for the endpoint.</param>
    /// <param name="screenPriority">Budget priority of the screen section, lower for the endpoint.</param>
    /// <param name="contextBudget">Character budget, used when no token budget is given.</param>
    /// <param name="tokenBudget">When given, sections fill against estimated tokens instead of characters.</param>
    public static string Prompt(
        string prefixText,
        string? userName = null,
        string trailingText = "",
        string? extendedContext = null,
        string? languageInstruction = null,
        string? clipboardContext = null,
        IReadOnlyList<string>? surfaceLines = null,
        IReadOnlyList<string>? historyExamples = null,
        string? screenContext = null,
        int maxScreenCharacters = 4000,
        int screenPriority = 45,
        int contextBudget = DefaultContextBudget,
        int? tokenBudget = null)
    {
        var sections = new List<PromptSection>();
        // The surface description leads the preface. Knowing the writing surface is the strongest
        // situational cue a base model gets.
        if (surfaceLines is { Count: > 0 })
        {
            sections.Add(ContextSection("surface", string.Join(' ', surfaceLines), priority: 70, maxChars: 240));
        }
        if (PersonaLine(userName, prefixText) is { } persona)
        {
            sections.Add(ContextSection("persona", persona, priority: 60, maxChars: 200));
        }
        if (NonEmpty(languageInstruction) is { } language)
        {
            sections.Add(ContextSection("language", language, priority: 50, maxChars: 300));
        }
        if (NonEmpty(extendedContext) is { } notes)
        {
            // The cap must stay at or above the settings limit for extended context plus this
            // label, so the full user-entered text survives.
            sections.Add(ContextSection(
                "notes", $"Notes the writer keeps in mind: {notes}", priority: 40, maxChars: 1300));
        }
        // The sections go from least to most changeable, because everything after the first changed
        // character is evaluated again. The examples change every few words, more often than the
        // clipboard or the screen text.
        if (NonEmpty(clipboardContext) is { } clip)
        {
            sections.Add(ContextSection("clipboard", $"On the clipboard: {clip}", priority: 35, maxChars: 400));
        }
        if (NonEmpty(screenContext) is { } screen)
        {
            sections.Add(ContextSection(
                "screen", $"Nearby on screen: {screen}", priority: screenPriority, maxChars: maxScreenCharacters));
        }
        if (HistorySection(historyExamples) is { } history)
        {
            sections.Add(history);
        }
        string followingText = new GraphemeString(trailingText).Prefix(MaxFollowingCharacters);
        if (!ScalarSets.IsBlank(followingText))
        {
            // Base models share no universal fill-in-the-middle format. The existing ending is
            // described as quoted reference material and the caret prefix stays last. The section
            // is all or nothing, so a tight budget cannot leave an unfinished label or quote.
            sections.Add(WholeSection("following", $"Later in the same passage:\n“{followingText}”", priority: 80)
                with { PreservesWhitespace = true });
        }
        // The caret prefix has top priority so it is never starved, is kept by its end (the text
        // nearest the caret), and is rendered last with no label.
        sections.Add(new PromptSection(
            "prefix",
            prefixText,
            Priority: 100,
            MinChars: 1,
            MaxChars: Math.Max(1, GraphemeString.CountOf(prefixText)),
            SectionTruncation.PreserveEnd,
            PreservesWhitespace: true,
            LiveText: true));

        var kept = tokenBudget is { } tokens
            ? PromptSectionBudget.Allocate(sections, tokens, TokenCountEstimator.Estimate)
            : PromptSectionBudget.Allocate(sections, contextBudget);
        string prefix = kept.FirstOrDefault(s => s.Name == "prefix")?.Content ?? string.Empty;
        var preface = kept.Where(s => s.Name != "prefix").Select(s => s.Content).ToList();

        // With no context to condition on the model gets the bare text. Otherwise a blank line
        // separates the preface from the live text without a label the model could copy.
        return preface.Count == 0 ? prefix : string.Join('\n', preface) + "\n\n" + prefix;
    }

    private static PromptSection ContextSection(string name, string content, int priority, int maxChars) =>
        new(name, content, priority, MinChars: 0, maxChars, SectionTruncation.PreserveStart);

    /// <summary>A section that is included in full or not at all.</summary>
    private static PromptSection WholeSection(string name, string content, int priority)
    {
        int count = GraphemeString.CountOf(content);
        return new(name, content, priority, MinChars: count, MaxChars: count, SectionTruncation.PreserveStart);
    }

    private const int HistoryMaxCharacters = 760;

    /// <summary>
    /// The user's own earlier sentences, quoted. A base model conditions strongly on nearby text in
    /// the same voice, so a couple of real examples pull its word choice toward how this person
    /// writes.
    /// <para>
    /// All or nothing, like the following section: a trimmed history section could end on an
    /// unclosed quote, and the model would read the caret text as part of it. Examples are dropped
    /// whole until the section fits its cap.
    /// </para>
    /// </summary>
    private static PromptSection? HistorySection(IReadOnlyList<string>? examples)
    {
        const string heading = "Earlier writing by the same author:";
        string content = heading;
        foreach (var example in examples ?? [])
        {
            string trimmed = ScalarSets.TrimWhitespaceAndNewlines(example);
            if (trimmed.Length == 0) continue;
            string line = $"\n“{trimmed}”";
            if (GraphemeString.CountOf(content) + GraphemeString.CountOf(line) > HistoryMaxCharacters) continue;
            content += line;
        }
        return content.Length == heading.Length ? null : WholeSection("history", content, priority: 38);
    }

    /// <summary>
    /// "Written by name." when the caret follows a valediction, null otherwise. At a sign-off the
    /// name is the one token wanted, and the closing line anchors the model so nothing else leaks.
    /// </summary>
    private static string? PersonaLine(string? userName, string prefix) =>
        NonEmpty(userName) is { } name && SignOffCue.PrecedesSignature(prefix) ? $"Written by {name}." : null;

    private static string? NonEmpty(string? text)
    {
        string trimmed = ScalarSets.TrimWhitespaceAndNewlines(text ?? string.Empty);
        return trimmed.Length == 0 ? null : trimmed;
    }
}
