namespace Cotabby.Core.Input;

/// <summary>
/// Queries and switches the active Windows keyboard layout for the foreground window.
/// Layout codes follow retype's conventions (<c>"us"</c> for English, <c>"il"</c> for Hebrew).
/// </summary>
public interface IKeyboardLayoutService
{
    /// <summary>The active foreground window's layout code, or null when unrecognized.</summary>
    string? GetActiveLayoutCode();

    /// <summary>Distinct supported layout codes installed on this machine (e.g. <c>["us", "il"]</c>).</summary>
    IReadOnlyList<string> GetInstalledLayoutCodes();

    /// <summary>
    /// Requests the foreground window to switch to <paramref name="targetLayoutCode"/> directly via
    /// its OS keyboard layout handle (without synthetic Alt+Shift / Win+Space hotkeys).
    /// </summary>
    bool SwitchLayout(string targetLayoutCode);
}
