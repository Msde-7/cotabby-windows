namespace Cotabby.App.UI.Settings.Panes;

/// <summary>
/// Remembering facts across suggestions is planned. The pane shows the intended controls greyed so
/// the sidebar matches the design, and none of them are wired to anything.
/// </summary>
internal static class MemoryPane
{
    public static SettingsPane Build() => new("Memory", "\uE81C", "Facts Cotabby remembers (planned)",
        new SettingsCard(null,
            Rows.Note("Cotabby doesn't remember facts between suggestions yet. Typing History, under Writing, "
                + "is the closest feature today. These controls are planned and do nothing."),
            Rows.Planned("Remember Facts I Type",
                "Addresses, links and names you type often, kept encrypted on this PC.", Rows.PlannedToggle()),
            Rows.Planned("What Cotabby Remembers", "See, edit or delete each item.", Rows.PlannedButtons("Open")),
            Rows.Planned("Export or Clear", "Save a copy, or forget everything.", Rows.PlannedButtons("Export", "Clear"))));
}
