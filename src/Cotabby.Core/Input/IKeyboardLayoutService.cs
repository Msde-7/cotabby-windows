namespace Cotabby.Core.Input;

/// <summary>
/// Reads and switches the foreground window's keyboard layout. The Win32 implementation lives
/// in Cotabby.Win32; Core tests use a fake. Layout identifiers are <c>"us"</c> and <c>"il"</c>
/// (see <c>Cotabby.Core.Correction.Data.LayoutCodes</c>); anything else is ignored.
/// </summary>
public interface IKeyboardLayoutService
{
    /// <summary>Supported layouts installed on this machine, in enumeration order.</summary>
    IReadOnlyList<string> InstalledLayouts { get; }

    /// <summary>The supported layout of the foreground window's thread, or null if unknown/unsupported.</summary>
    string? CurrentLayout { get; }

    /// <summary>
    /// Switches the foreground window to <paramref name="layout"/>. Waits until the active layout
    /// matches (plus a short settle) or <paramref name="timeout"/> expires. Returns false when the
    /// layout is not installed, there is no foreground window, or the switch did not take effect.
    /// </summary>
    bool SwitchTo(string layout, TimeSpan timeout, CancellationToken ct);
}
