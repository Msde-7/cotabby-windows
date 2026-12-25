using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Cotabby.App.UI;

/// <summary>Keeps the Theme.xaml brushes and the title bar of a window in step with the Windows app theme.</summary>
public static class WindowTheme
{
    private static readonly (string Key, string Light, string Dark)[] Palette =
    [
        // Warm paper in light mode, warm charcoal in dark mode.
        ("WindowBg", "#FAF7F2", "#252220"),
        ("SidebarBg", "#F1EBE3", "#1E1B19"),
        ("CardBg", "#FFFFFF", "#2F2B28"),
        ("CardBorder", "#E2DBD1", "#3A3532"),
        ("TextPrimary", "#1C1814", "#EFE9E1"),
        ("TextSecondary", "#5F574F", "#A89F95"),
        ("InputBg", "#FFFFFF", "#2F2B28"),
        ("KeycapBg", "#EEE8E0", "#2F2B28"),
        ("TrackOff", "#D9D1C6", "#4A443F"),
        ("HoverBg", "#0D000000", "#12FFFFFF"),
        ("SegmentSel", "#FFFFFF", "#4A443F"),
        ("NavSel", "#E3DCD3", "#34302C"),
        ("ToggleOff", "#6B635B", "#8F867C"),
        ("BarFill", "#96908A", "#6E6862"),
    ];

    /// <summary>Applies the current theme and reapplies it whenever Windows switches theme.</summary>
    public static void Follow(Window window)
    {
        void Apply()
        {
            ApplyPalette(window.Resources, SystemTheme.IsDark);
            SystemTheme.ApplyTitleBar(window);
        }

        void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) => window.Dispatcher.BeginInvoke(Apply);

        Apply();
        // The title bar can only be tinted once the window has a handle.
        window.SourceInitialized += (_, _) => SystemTheme.ApplyTitleBar(window);
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        window.Closed += (_, _) => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
    }

    public static void ApplyPalette(ResourceDictionary resources, bool dark)
    {
        foreach (var (key, light, darkValue) in Palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? darkValue : light));
            brush.Freeze();
            resources[key] = brush;
        }
    }
}
