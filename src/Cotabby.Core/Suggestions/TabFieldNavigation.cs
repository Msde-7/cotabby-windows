using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;

namespace Cotabby.Core.Suggestions;

/// <summary>
/// Decides when Tab belongs to a form instead of the suggestion, for the setting that lets Tab move
/// to the next field.
/// </summary>
public static class TabFieldNavigation
{
    /// <summary>
    /// True when <paramref name="acceptWord"/> is a plain Tab that should move focus out of
    /// <paramref name="field"/>. Composers of chat apps and Electron editors keep it, because one line
    /// of text makes them look like a form input and Tab has nowhere useful to go there. So does an
    /// app where a double tap accepts everything, since passing on the first press leaves no second.
    /// </summary>
    public static bool LeavesField(FocusedField field, KeyBinding acceptWord, SuggestionSettings settings)
    {
        if (!settings.TabLeavesSingleLineFields || !field.IsTextFieldRole) return false;
        if (acceptWord is not { VirtualKey: KeyBinding.VkTab, Modifiers: KeyModifiers.None }) return false;

        string process = field.ProcessName;
        if (settings.DoubleTapAcceptsAll && !ShortcutResolver.OverridesAcceptAll(process, settings.ShortcutOverrides))
        {
            return false;
        }
        return AppSurfaceClassifier.Classify(process) != AppSurfaceClass.Chat
            && !BrowserAppDetector.IsElectronEditor(process);
    }
}
