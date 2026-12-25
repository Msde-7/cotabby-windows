namespace Cotabby.Core.Support;

/// <summary>
/// Cuts a completion where it starts writing out the prompt's own preface. A base model continues
/// text, and where an earlier preface line could follow (an empty chat composer, a finished line) it
/// sometimes writes one, such as "The user usually writes in".
/// </summary>
public static class PromptPrefaceEchoFilter
{
    /// <summary>
    /// Wording distinctive enough to cut anywhere. "Format:" alone is ordinary prose, so the surface
    /// line only counts with the app that follows it in the prompt.
    /// </summary>
    public static IReadOnlyList<string> AnywherePhrases { get; } =
    [
        "The user usually writes in",
        "Match the language of the text before the caret",
        "Notes the writer keeps in mind:",
        "Nearby on screen:",
        "On the clipboard:",
        "Later in the same passage:",
        "Earlier writing by the same author:",
        "Format: email; App: ",
        "Format: chat; App: ",
        "Format: web text; App: ",
        "Format: text; App: ",
    ];

    /// <summary>The persona line's opening. Prose has it mid-sentence, so it only counts where a line starts.</summary>
    public const string LineStartPhrase = "Written by ";

    /// <summary>The text up to the first echo, without trailing whitespace, or unchanged when there is none.</summary>
    public static string Truncated(string text)
    {
        int cut = text.Length;
        foreach (string phrase in AnywherePhrases)
        {
            int at = text.IndexOf(phrase, StringComparison.Ordinal);
            if (at >= 0) cut = Math.Min(cut, at);
        }
        for (int line = 0; line < cut;)
        {
            if (text.AsSpan(line).TrimStart(" \t").StartsWith(LineStartPhrase, StringComparison.Ordinal))
            {
                cut = line;
                break;
            }
            int newline = text.IndexOf('\n', line);
            if (newline < 0) break;
            line = newline + 1;
        }
        return cut < text.Length ? text[..cut].TrimEnd() : text;
    }
}
