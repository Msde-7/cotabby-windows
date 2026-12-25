namespace Cotabby.Core.Focus;

/// <summary>
/// Recognizes the search boxes of web pages and web apps ("Search", "Look for people", "Find"),
/// where Cotabby stands down: a query of a word or two is no prose to continue, and the page shows
/// results of its own under it.
/// </summary>
/// <remarks>
/// A browser's address bar searches too and stays supported. A label that names an address or URL
/// is therefore never a search box, and neither is any field outside a web page, since an address
/// bar in another language may only say "search". Blocking costs the writer their completions, so
/// a doubtful field counts as an ordinary one.
/// </remarks>
public static class SearchFieldDetector
{
    public const string BlockedReason = "Search fields are left to the app.";

    /// <summary>Name a search anywhere in a label. "ara" and "arama" are Turkish, which puts the verb last.</summary>
    private static readonly string[] LabelKeywords = ["search", "arama", "ara"];

    /// <summary>Name a search only as the label's first words. "How did you find us?" is a question.</summary>
    private static readonly string[] LeadingLabelKeywords = ["look for", "find", "filter", "jump to"];

    /// <summary>Mark a browser's address bar. "adres" is Turkish, as in "Adres ve arama çubuğu".</summary>
    private static readonly string[] AddressLabelKeywords = ["address", "url", "website", "adres"];

    /// <summary>
    /// Mark a message box. Accessibility reports an empty chat composer as the same one-line edit
    /// as a search box, and its label can hold a search word, as in "Message #search".
    /// </summary>
    private static readonly string[] ComposerLabelKeywords = ["message", "ask", "reply", "comment"];

    /// <param name="controlTypeName">The localized control type, which Chromium gives as "search box" for a search input.</param>
    /// <param name="isInWebPage">Climbs the accessibility tree, so it is asked only for a field that already names a search.</param>
    public static bool IsSearchField(FocusedField field, string? controlTypeName, Func<bool> isInWebPage) =>
        field.IsTextFieldRole && NamesSearch(field, controlTypeName) && isInWebPage();

    private static bool NamesSearch(FocusedField field, string? controlTypeName)
    {
        string[] labels = [field.Label.ToLowerInvariant(), field.HelpText.ToLowerInvariant()];
        if (labels.Any(label => ContainsAny(label, AddressLabelKeywords) || ContainsAny(label, ComposerLabelKeywords)))
        {
            return false;
        }
        return labels.Any(label => ContainsAny(label, LabelKeywords) || LeadingLabelKeywords.Any(k => StartsWithWord(k, label)))
            || ContainsAny((controlTypeName ?? "").ToLowerInvariant(), LabelKeywords)
            || IdentifierNamesSearch(field.AutomationId);
    }

    private static bool ContainsAny(string label, string[] keywords) =>
        keywords.Any(k => CredentialFieldDetector.ContainsWord(k, label));

    /// <summary>True when <paramref name="keyword"/> opens the label, after any spaces or symbols such as a magnifier.</summary>
    private static bool StartsWithWord(string keyword, string label)
    {
        int start = 0;
        while (start < label.Length && !char.IsLetterOrDigit(label[start])) start++;
        int end = start + keyword.Length;
        return string.CompareOrdinal(label, start, keyword, 0, keyword.Length) == 0
            && (end == label.Length || !char.IsLetterOrDigit(label[end]));
    }

    /// <summary>
    /// True when a word of the id starts with "search". Words split at punctuation and at camel
    /// case, so "searchInput" and "ms-searchux-input" match and "research-notes" does not.
    /// </summary>
    private static bool IdentifierNamesSearch(string identifier)
    {
        const string word = "search";
        for (int at = identifier.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = identifier.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (at == 0 || !char.IsLetterOrDigit(identifier[at - 1])
                || (char.IsUpper(identifier[at]) && char.IsLower(identifier[at - 1])))
            {
                return true;
            }
        }
        return false;
    }
}
