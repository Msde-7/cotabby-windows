using System.Windows;
using System.Windows.Controls;
using Cotabby.App.Settings;
using Cotabby.App.UI.Controls;
using Cotabby.Core.Input;

namespace Cotabby.App.UI.Settings.Panes;

internal static class ShortcutsPane
{
    public static SettingsPane Build(Rows r) => new("Shortcuts", "\uE765", "Keys that accept suggestions",
        new SettingsCard("Keys",
            r.Shortcut(GlobalShortcut.AcceptWord, "Insert the next word of the suggestion.")
                .Tagged("tab key keybind binding hotkey next word"),
            r.Shortcut(GlobalShortcut.AcceptAll, "Insert the whole remaining suggestion in one keystroke.")
                .Tagged("accept all full complete whole everything keybind binding hotkey"),
            r.Toggle("Double Tap to Accept Entire Suggestion",
                "Press the Accept Word key twice quickly to insert the whole suggestion. "
                + "A single press still inserts the next word.",
                // It is a double press of Accept Word, so it needs that key.
                s => s.DoubleTapAcceptsAll && s.AcceptWord.IsBound,
                (s, v) => s.DoubleTapAcceptsAll = v && s.AcceptWord.IsBound)
                .Tagged("double-tap twice tab tab press twice accept all"),
            r.Toggle("Tab Moves to Next Field",
                "In one-line fields such as form inputs, Tab moves to the next field instead of accepting. "
                + "Chat apps and editors keep accepting with Tab. Accept Entire Suggestion keeps working on its own key. "
                + "Only applies while Accept Word is Tab and the double tap is off.",
                s => s.TabLeavesSingleLineFields, (s, v) => s.TabLeavesSingleLineFields = v)
                .Tagged("tab form forms next field navigation single line one line input move focus tab order"),
            r.Shortcut(GlobalShortcut.Toggle,
                "Turn Cotabby on or off from anywhere without opening the system tray.")
                .Tagged("global on off hotkey pause enable disable keybind binding")),
        new SettingsCard("Per-App Shortcuts",
            Rows.Note("Give a specific app its own accept key, disable an accept action there, "
                + "or keep inheriting the global shortcut."),
            Rows.Custom(r.List(s => s.ShortcutOverrides, entry => Override(r.Context, entry),
                "No per-app shortcuts. Cotabby uses the global accept keys everywhere.")),
            r.Stacked("Add an App", "Enter the process name of the app, such as notepad.",
                Ui.AddBox(AppsPane.ProcessNameHint, name => AddOverride(r.Context, name)))
                .Tagged("per app override process accept key")));

    private static void AddOverride(SettingsContext context, string name)
    {
        var processName = AppsPane.ProcessName(name);
        if (Find(context.Settings, processName) >= 0) return;
        context.Change(s => s.ShortcutOverrides.Add(new PerAppShortcutOverride { ProcessName = processName }));
    }

    private static int Find(AppSettings settings, string processName) => settings.ShortcutOverrides.FindIndex(
        o => string.Equals(o.ProcessName, processName, StringComparison.OrdinalIgnoreCase));

    private static StackPanel Override(SettingsContext context, PerAppShortcutOverride entry)
    {
        void Replace(PerAppShortcutOverride? updated) => context.Change(s =>
        {
            int index = Find(s, entry.ProcessName);
            if (index < 0) return;
            if (updated is null) s.ShortcutOverrides.RemoveAt(index);
            else s.ShortcutOverrides[index] = updated;
        });

        var name = new TextBlock { Text = entry.ProcessName, FontSize = 13, FontWeight = FontWeights.SemiBold };
        var remove = Ui.Button("Remove", () => Replace(null));
        DockPanel.SetDock(remove, Dock.Right);
        name.VerticalAlignment = VerticalAlignment.Center;

        return new StackPanel
        {
            Margin = new Thickness(0, 10, 0, 10),
            Children =
            {
                new DockPanel { Children = { remove, name } },
                OverrideKey(context, entry, GlobalShortcut.AcceptWord, entry.AcceptWord, key => Replace(entry with { AcceptWord = key })),
                OverrideKey(context, entry, GlobalShortcut.AcceptAll, entry.AcceptAll, key => Replace(entry with { AcceptAll = key })),
            },
        };
    }

    /// <summary>
    /// One action of an override. A null key inherits the global shortcut and an unbound
    /// key turns the action off in that app.
    /// </summary>
    private static DockPanel OverrideKey(
        SettingsContext context, PerAppShortcutOverride entry, GlobalShortcut global, KeyBinding? key,
        Action<KeyBinding?> set)
    {
        var recorder = new KeyRecorder
        {
            Conflict = candidate => global.Conflict(context.Settings, entry.ProcessName, candidate),
        };
        recorder.Recorded += binding => set(binding);
        recorder.Show(key switch
        {
            null => $"Uses global ({global.LabelFor(context.Settings, entry.ProcessName)})",
            { IsBound: false } => "Disabled",
            { } bound => bound.Label,
        });

        var inherit = Ui.Button("Inherit", () => set(null));
        inherit.IsEnabled = key is not null;
        var disable = Ui.Button("Disable", () => set(KeyBinding.Unbound));
        disable.IsEnabled = key is not { IsBound: false };

        var buttons = Ui.Across(recorder, inherit, disable);
        DockPanel.SetDock(buttons, Dock.Right);
        var label = Ui.Text(global.Name, "Caption");
        label.VerticalAlignment = VerticalAlignment.Center;
        return new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { buttons, label } };
    }
}
