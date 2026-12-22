namespace Cotabby.Core.History;

/// <summary>
/// Apps whose fields typing history never records, whatever the user's own exclusion list holds.
/// Ported from <c>FuJacob/cotabby #930</c> (<c>TypingHistoryDefaultExclusions</c>).
/// </summary>
public static class TypingHistoryDefaultExclusions
{
    public static IReadOnlySet<string> PasswordManagerProcesses { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "1password",
            "bitwarden",
            "keepass",
            "keepassxc",
            "nordpass",
            "protonpass",
            "proton pass",
            "dashlane",
            "enpass",
            "roboform",
            "keeperpasswordmanager",
        };

    public static bool IsExcluded(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        string name = processName.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return PasswordManagerProcesses.Contains(name);
    }
}
