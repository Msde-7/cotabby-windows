using System.Windows;
using System.Windows.Controls;
using Cotabby.App.UI.Controls;

namespace Cotabby.App.UI.Settings;

/// <summary>
/// Renders a pane as a scrolling column: a serif page title, then each card as a section with
/// a bold heading over a hairline rule, and its rows separated by hairlines.
/// </summary>
internal sealed class PaneView : ScrollViewer
{
    public PaneView(SettingsPane pane, SettingsContext context)
    {
        Pane = pane;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

        var column = new StackPanel { Margin = new Thickness(56, 44, 56, 32), MaxWidth = 860 };
        // Home writes its own heading.
        if (pane.Title != "Home")
        {
            var title = Ui.Text(pane.Title, "PageTitle");
            title.Margin = new Thickness(0, 0, 0, 6);
            column.Children.Add(title);
        }
        foreach (var card in pane.Cards) column.Children.Add(CardView(card, context));
        Content = column;
    }

    public SettingsPane Pane { get; }

    private static StackPanel CardView(SettingsCard card, SettingsContext context)
    {
        var rows = new StackPanel();
        var separators = new List<Border>();
        foreach (var row in card.Rows)
        {
            separators.Add(Ui.Separator());
            rows.Children.Add(separators[^1]);
            rows.Children.Add(row.View);
        }

        var view = new StackPanel { Margin = new Thickness(0, 26, 0, 0) };
        if (card.Header is { } header)
        {
            var heading = Ui.Text(header, "CardHeader");
            heading.Margin = new Thickness(0, 0, 0, 12);
            view.Children.Add(heading);
        }
        view.Children.Add(rows);

        context.OnRefresh(() =>
        {
            var settings = context.Settings;
            view.Visibility = Ui.Shown(card.Visible?.Invoke(settings) != false);
            bool anyAbove = false;
            for (int i = 0; i < card.Rows.Length; i++)
            {
                var row = card.Rows[i];
                bool visible = row.Visible?.Invoke(settings) != false;
                bool enabled = row.Enabled?.Invoke(settings) != false;
                row.View.Visibility = Ui.Shown(visible);
                row.View.IsEnabled = enabled;
                row.View.Opacity = enabled ? 1.0 : 0.45;
                // Under a heading the first row gets a rule too, which underlines the heading.
                separators[i].Visibility = Ui.Shown(visible && (anyAbove || card.Header is not null));
                anyAbove |= visible;
            }
        });
        return view;
    }
}
