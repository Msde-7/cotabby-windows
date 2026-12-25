using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Cotabby.App.Settings;
using Cotabby.App.UI.Controls;
using Cotabby.Core.Macros;
using Cotabby.Core.Suggestions;

namespace Cotabby.App.UI.Settings.Panes;

internal static class HomePane
{
    /// <summary>The shape of the placeholder history chart. History isn't kept yet.</summary>
    private static readonly double[] PlaceholderDays =
        [0.04, 0.04, 0.12, 0.6, 0.95, 0.04, 0.28, 0.55, 0.8, 0.45, 0.22, 1.0, 0.65, 0.35];

    public static SettingsPane Build(Rows r, IReadOnlyList<SettingsPane> otherPanes)
    {
        var context = r.Context;
        var shortcuts = otherPanes.FirstOrDefault(pane => pane.Title == "Shortcuts");

        return new SettingsPane("Home", "\uE80F", "Overview and status",
            new SettingsCard(null,
                Power(context)
                    .Tagged("enable disable on off toggle active status power cotabby is on"),
                Pause(r)
                    .Tagged("pause snooze break 15 minutes hour tomorrow resume stop for a while"),
                Rows.Planned("Suggest in the Last App",
                    "Switch suggestions for the app you were just typing in. For now, add it under Apps.",
                    Rows.PlannedToggle())),
            new SettingsCard("Activity",
                new SettingsRow("Words Completed",
                    "Words accepted all time, and suggestions kept and shown since Cotabby started.",
                    Stats(context))
                    .Tagged("stats words completed suggestions kept shown acceptance rate counters today")),
            new SettingsCard(null,
                Rows.Planned("Last 14 Days", "Words added per day. Cotabby doesn't keep daily history yet."),
                Rows.Custom(PlaceholderChart())),
            new SettingsCard("Shortcuts", Rows.Custom(ShortcutStrip(context, shortcuts))),
            new SettingsCard("Macros", Rows.Custom(MacroReference())));
    }

    /// <summary>The page heading doubles as the on/off status, with the switch beside it.</summary>
    private static SettingsRow Power(SettingsContext context)
    {
        var heading = Ui.Text("", "PageTitle");
        var status = Ui.Text("", "Caption");
        status.FontSize = 17;
        status.Margin = new Thickness(0, 6, 0, 18);
        var enabled = new CheckBox { ToolTip = "Turn Cotabby on or off everywhere" }.Styled("Toggle");
        enabled.Click += (_, _) => context.Change(s => s.Enabled = enabled.IsChecked == true);
        Grid.SetColumn(enabled, 1);
        context.OnRefresh(() =>
        {
            var settings = context.Settings;
            bool paused = settings.Pause?.IsActive(DateTimeOffset.Now) == true;
            heading.Text = !settings.Enabled ? "Cotabby is off" : paused ? "Cotabby is paused" : "Cotabby is on";
            status.Text = context.Host.Status().Text;
            enabled.IsChecked = settings.Enabled;
        });

        var grid = new Grid { Children = { new StackPanel { Children = { heading, status } }, enabled } };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return new SettingsRow("Cotabby", "Turn suggestions on or off everywhere.", grid);
    }

    /// <summary>Pause buttons, or Resume while a pause is running. The tray menu offers the same choices.</summary>
    private static SettingsRow Pause(Rows r)
    {
        var context = r.Context;
        void PauseFor(PauseDuration duration) =>
            context.Change(s => s.Pause = PauseState.For(duration, DateTimeOffset.Now));

        var choices = Ui.Across(
            Ui.Button("15 min", () => PauseFor(PauseDuration.FifteenMinutes)),
            Ui.Button("1 hour", () => PauseFor(PauseDuration.OneHour)),
            Ui.Button("Until tomorrow", () => PauseFor(PauseDuration.UntilTomorrow)));
        var resume = Ui.Button("Resume", () => context.Change(s => s.Pause = null));
        var controls = new Grid { Children = { choices, resume } };

        var row = r.Labeled("Pause", "Stop suggesting for a while.", controls);
        var subtitle = ((StackPanel)((Grid)row.View).Children[0]).Children.OfType<TextBlock>().Last();
        context.OnRefresh(() =>
        {
            var settings = context.Settings;
            bool paused = settings.Pause?.IsActive(DateTimeOffset.Now) == true;
            choices.Visibility = Ui.Shown(!paused);
            resume.Visibility = Ui.Shown(paused);
            subtitle.Text = paused && settings.Pause?.StatusText(DateTimeOffset.Now) is { } text
                ? text
                : "Stop suggesting for a while.";
        });
        return row.EnabledWhen(s => s.Enabled);
    }

    /// <summary>
    /// Three large counters that update live while Home is on screen. The word count is saved
    /// between runs, and the suggestion counters start over with the app.
    /// </summary>
    private static Grid Stats(SettingsContext context)
    {
        var metrics = context.Host.Coordinator.Metrics;
        var words = Stat("Words, all time");
        var kept = Stat("Kept this session");
        var shown = Stat("Shown this session");

        var grid = new Grid { Margin = new Thickness(0, 22, 0, 22) };
        foreach (var width in new[] { 1.0, 0, 1, 0, 1 })
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = width > 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
            });
        }
        Place(grid, words.Panel, 0);
        Place(grid, Divider(), 1);
        Place(grid, kept.Panel, 2);
        Place(grid, Divider(), 3);
        Place(grid, shown.Panel, 4);

        void Update()
        {
            long shownCount = metrics.SuggestionsShown;
            words.Value.Text = $"{metrics.WordsAccepted:N0}";
            kept.Value.Text = shownCount == 0 ? "—" : $"{metrics.SuggestionsAccepted * 100 / shownCount}%";
            shown.Value.Text = $"{shownCount:N0}";
        }

        var refresh = context.OnRefreshWhileVisible(grid, Update);
        // Metrics change off the UI thread as suggestions are shown and accepted.
        void OnMetricsChanged() => grid.Dispatcher.BeginInvoke(refresh);
        metrics.Changed += OnMetricsChanged;
        context.Closed += () => metrics.Changed -= OnMetricsChanged;
        return grid;
    }

    private static (StackPanel Panel, TextBlock Value) Stat(string label)
    {
        var value = Ui.Text("—", "StatNumber");
        var caption = Ui.Text(label, "Caption");
        caption.FontSize = 15;
        return (new StackPanel { Children = { value, caption } }, value);
    }

    private static Border Divider() =>
        new Border { Width = 1, Margin = new Thickness(0, 0, 32, 0) }.Themed(Border.BackgroundProperty, "CardBorder");

    private static void Place(Grid grid, UIElement child, int column)
    {
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }

    /// <summary>A greyed, fixed shape that only shows where daily history will live.</summary>
    private static StackPanel PlaceholderChart()
    {
        var bars = new UniformGrid { Rows = 1, Height = 96, Margin = new Thickness(0, 4, 0, 0) };
        for (int i = 0; i < PlaceholderDays.Length; i++)
        {
            var bar = new Border
            {
                Height = Math.Max(3, 96 * PlaceholderDays[i]),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 6, 0),
            }.Themed(Border.BackgroundProperty, i == PlaceholderDays.Length - 1 ? "TextPrimary" : "BarFill");
            bars.Children.Add(bar);
        }
        var today = Ui.Text("Today", "Caption");
        today.HorizontalAlignment = HorizontalAlignment.Right;
        var axis = new Grid { Margin = new Thickness(0, 10, 0, 12), Children = { Ui.Text("14 days ago", "Caption"), today } };
        return new StackPanel { Opacity = 0.45, IsEnabled = false, Children = { bars, axis } };
    }

    /// <summary>The keys that act on a suggestion, read from the current bindings.</summary>
    private static StackPanel ShortcutStrip(SettingsContext context, SettingsPane? shortcutsPane)
    {
        var keys = new WrapPanel { Margin = new Thickness(0, 18, 0, 12) };
        context.OnRefresh(() =>
        {
            var settings = context.Settings;
            keys.Children.Clear();
            if (settings.AcceptWord.IsBound)
            {
                keys.Children.Add(KeyGroup(settings.AcceptWord.Label,
                    settings.AcceptanceMode == AcceptanceGranularity.Phrase ? "keeps a phrase" : "keeps a word"));
            }
            if (settings.DoubleTapAcceptsAll && settings.AcceptWord.IsBound)
            {
                keys.Children.Add(KeyGroup($"{settings.AcceptWord.Label} ×2", "keeps all of it"));
            }
            else if (settings.AcceptAll.IsBound)
            {
                keys.Children.Add(KeyGroup(settings.AcceptAll.Label, "keeps all of it"));
            }
            keys.Children.Add(KeyGroup("Esc", "hides it"));
        });

        var strip = new DockPanel();
        if (shortcutsPane is not null)
        {
            var change = Ui.Button("Change", () => context.Navigate(shortcutsPane), "LinkBtn");
            change.VerticalAlignment = VerticalAlignment.Top;
            change.Margin = new Thickness(16, 20, 0, 0);
            DockPanel.SetDock(change, Dock.Right);
            strip.Children.Add(change);
        }
        strip.Children.Add(keys);
        return new StackPanel { Children = { strip } };
    }

    private static StackPanel KeyGroup(string key, string meaning)
    {
        var cap = new Border { Child = Ui.Text(key, "KeycapText"), HorizontalAlignment = HorizontalAlignment.Left }
            .Styled("Keycap");
        var label = Ui.Text(meaning, "Caption");
        label.FontSize = 15;
        label.Margin = new Thickness(0, 12, 0, 0);
        return new StackPanel { Margin = new Thickness(0, 0, 48, 10), Children = { cap, label } };
    }

    /// <summary>A collapsed list of every macro family. It is built the first time it is opened.</summary>
    private static StackPanel MacroReference()
    {
        var chevron = Ui.Icon("\uE76C", 10);
        var header = new DockPanel
        {
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            MinHeight = 44,
            Children = { chevron, Ui.Text("All macros") },
        };
        chevron.Margin = new Thickness(2, 0, 10, 0);
        var body = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 10) };

        header.MouseLeftButtonUp += (_, _) =>
        {
            bool open = body.Visibility != Visibility.Visible;
            if (open && body.Children.Count == 0) FillMacroReference(body);
            body.Visibility = Ui.Shown(open);
            chevron.Text = open ? "\uE70D" : "\uE76C";
        };
        return new StackPanel { Children = { header, body } };
    }

    private static void FillMacroReference(StackPanel body)
    {
        foreach (var group in MacroReferenceCatalog.Build(MacroEngine.Standard()))
        {
            var title = new TextBlock { Text = group.Title, FontSize = 13, FontWeight = FontWeights.SemiBold };
            title.Margin = new Thickness(0, 10, 0, 2);
            body.Children.Add(title);
            body.Children.Add(Ui.Text(group.Summary, "Caption"));
            foreach (var example in group.Examples)
            {
                var input = Ui.Text("/" + example.Input, "Mono");
                input.Width = 190;
                var line = Ui.Across(input, Ui.Text(example.Result, "Mono").Themed(TextBlock.ForegroundProperty, "TextSecondary"));
                line.Margin = new Thickness(0, 5, 0, 0);
                body.Children.Add(line);
            }
        }
    }
}
