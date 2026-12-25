namespace Cotabby.Core.History;

/// <summary>
/// Apps typing history never records, whatever the user's own exclusion list holds.
/// <para>
/// A password manager's password fields are secure and already skipped, but its notes, recovery
/// codes, card details and logins are ordinary text fields, and recording them would copy the
/// vault into history. The list is a fixed rule like the terminal check, so it reaches existing
/// users and leaves the list they edited alone. Only process names confirmed for the Windows app
/// belong here, since a guessed one would only look like protection.
/// </para>
/// </summary>
public static class TypingHistoryDefaultExclusions
{
    private static readonly HashSet<string> PasswordManagerProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "1Password", "Bitwarden", "KeePass", "KeePassXC", "KeeWeb", "NordPass", "ProtonPass", "Enpass", "Buttercup",
    };

    public static bool IsExcluded(string processName) => PasswordManagerProcessNames.Contains(processName);
}
