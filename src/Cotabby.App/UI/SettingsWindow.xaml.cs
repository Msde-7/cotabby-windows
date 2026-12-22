using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Cotabby.App.Hosting;
using Cotabby.App.UI.Controls;
using Cotabby.App.UI.Settings;
using Cotabby.App.UI.Settings.Panes;

namespace Cotabby.App.UI;

/// <summary>
/// The settings window. A sidebar picks a pane and the pane shows sections of rows. There is
/// no Save button. Every control applies and saves its change at once, and the window
/// refreshes whenever settings change elsewhere, such as from the tray menu.
/// </summary>
public partial class SettingsWindow : Window
{
    private static SettingsWindow? _instance;

    private readonly AppHost _host;
    private readonly SettingsContext _context;
    private readonly List<PaneView> _panes = [];
    private readonly ScrollViewer _results = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private PaneView? _lastSelectedPane;

    public SettingsWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        WindowTheme.Follow(this);

        _context = new SettingsContext(host, Navigate);
        var groups = SettingsPanes.Build(_context);
        for (int g = 0; g < groups.Count; g++)
        {
            // Home stands alone. A divider and a Settings heading introduce everything after it.
            if (g == 1) NavList.Items.Add(SettingsHeading());
            for (int i = 0; i < groups[g].Count; i++)
            {
                var view = new PaneView(groups[g][i], _context);
                _panes.Add(view);
                Detail.Children.Add(view);
                NavList.Items.Add(NavItem(view, startsGroup: g > 1 && i == 0));
            }
        }
        Detail.Children.Add(_results);

        try { Brand.Children.Insert(0, Ui.Logo(34, round: true)); }
        catch { /* the logo is a resource; the name alone still identifies the window */ }
        FooterVersion.Content = $"Cotabby {Branding.Version}";

        host.SettingsApplied += _context.Refresh;
        host.SetupDownloadChanged += _context.Refresh;
        // A model can finish loading from the tray while the window is in the background.
        Activated += (_, _) => _context.Refresh();
        NavList.SelectedIndex = 0;
    }

    private void OnFooterVersionClick(object sender, RoutedEventArgs e)
    {
        if (_panes.Find(view => view.Pane.Title == "About") is { } about) Navigate(about.Pane);
    }

    public static void ShowOrFocus(AppHost host)
    {
        if (_instance is null)
        {
            _instance = new SettingsWindow(host);
            _instance.Show();
        }
        // Activating a minimized window leaves it minimized.
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Activate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) SearchBox.Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        // A text box that still has focus commits its edit when focus leaves it.
        Keyboard.ClearFocus();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _host.SettingsApplied -= _context.Refresh;
        _host.SetupDownloadChanged -= _context.Refresh;
        _context.Close();
        _instance = null;
    }

    private static ListBoxItem NavItem(PaneView view, bool startsGroup)
    {
        var icon = Ui.Icon(view.Pane.Glyph, 16);
        icon.Width = 24;
        var label = Ui.Text(view.Pane.Title);
        label.Margin = new Thickness(12, 0, 0, 0);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, label } };
        // A pane with nothing in it yet reads as greyed in the sidebar too.
        if (view.Pane.Planned) content.Opacity = 0.5;
        return new ListBoxItem
        {
            Content = content,
            Tag = view,
            // Extra space above the first item of a group is what separates the groups.
            Margin = new Thickness(0, startsGroup ? 10 : 0, 0, 0),
        };
    }

    private ListBoxItem SettingsHeading()
    {
        var rule = new Border { Height = 1, Margin = new Thickness(20, 8, 20, 0) }
            .Themed(Border.BackgroundProperty, "CardBorder");
        var heading = Ui.Text("Settings", "Caption");
        heading.FontSize = 14;
        heading.Margin = new Thickness(28, 16, 0, 6);
        return new ListBoxItem { Content = new StackPanel { Children = { rule, heading } } }.Styled("NavStatic");
    }

    private void Navigate(SettingsPane pane) =>
        NavList.SelectedItem = NavList.Items.OfType<ListBoxItem>()
            .FirstOrDefault(item => (item.Tag as PaneView)?.Pane == pane);

    private void OnNavChanged(object sender, SelectionChangedEventArgs e) => ShowDetail();

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ShowDetail();

    /// <summary>Shows the search results while there is a query, and the selected pane otherwise.</summary>
    private void ShowDetail()
    {
        var query = SearchBox.Text.Trim();
        bool searching = query.Length > 0;
        if (searching)
        {
            _results.Content = Results(query);
            _results.ScrollToTop();
        }
        _results.Visibility = Ui.Shown(searching);
        var selected = (NavList.SelectedItem as ListBoxItem)?.Tag as PaneView;
        foreach (var view in _panes) view.Visibility = Ui.Shown(!searching && view == selected);
        if (!searching && selected is not null && selected != _lastSelectedPane)
        {
            selected.ScrollToTop();
            _lastSelectedPane = selected;
        }
        Title = selected is null || selected.Pane.Title == "Home" ? "Cotabby" : $"Cotabby \u2014 {selected.Pane.Title}";
    }

    private StackPanel Results(string query)
    {
        var list = new StackPanel { Margin = new Thickness(56, 44, 56, 28), MaxWidth = 860 };
        var matches = _panes
            .SelectMany(view => view.Pane.Cards.SelectMany(card => card.Rows).Select(row => (view.Pane, Row: row)))
            // Planned features are shown greyed in their panes, but search only finds what works.
            .Where(match => !match.Row.Planned)
            .Where(match => match.Row.Matches(query))
            // Title matches read as more relevant than a hit in the description or keywords.
            .OrderByDescending(match => match.Row.Title.Contains(query, StringComparison.OrdinalIgnoreCase));
        foreach (var (pane, row) in matches) list.Children.Add(Result(pane, row));
        if (list.Children.Count == 0) list.Children.Add(Ui.Text($"No settings match \u201C{query}\u201D.", "Caption"));
        return list;
    }

    private Border Result(SettingsPane pane, SettingsRow row)
    {
        var paneName = Ui.Text(pane.Title, "Caption");
        paneName.VerticalAlignment = VerticalAlignment.Center;
        paneName.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(paneName, Dock.Right);

        var result = new Border
        {
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand,
            Child = new DockPanel
            {
                Children = { paneName, new StackPanel { Children = { Ui.Text(row.Title), Ui.Text(row.Subtitle, "Caption") } } },
            },
        }.Styled("Card");
        result.MouseLeftButtonUp += (_, _) =>
        {
            SearchBox.Text = "";
            Navigate(pane);
            // The row can only scroll into view once its pane has been laid out.
            Dispatcher.BeginInvoke(() => row.View.BringIntoView(), DispatcherPriority.Loaded);
        };
        return result;
    }
}
