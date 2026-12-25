using Cotabby.Core.History;

namespace Cotabby.Core.Context;

/// <summary>Keeps secrets the user copied out of prompts.</summary>
public static class ClipboardSecretRedactor
{
    /// <summary>
    /// The text with its secrets replaced, or null when nothing else is left. A bare redaction
    /// marker says nothing useful, and a small model could copy it into a suggestion.
    /// </summary>
    public static string? PromptSafeText(string text)
    {
        string redacted = TypingHistoryScrubber.RedactSecrets(text);
        string remainder = redacted.Replace(TypingHistoryScrubber.Redaction, " ", StringComparison.Ordinal);
        return remainder.Any(char.IsLetterOrDigit) ? redacted : null;
    }
}
