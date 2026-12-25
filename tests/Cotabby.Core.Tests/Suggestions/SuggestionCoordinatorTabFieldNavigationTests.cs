using Cotabby.Core.Input;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

/// <summary>
/// With the setting on, a plain Tab bound to Accept Word goes to the host in a one-line field, so a
/// form can still be tabbed through while a suggestion shows. Everything else keeps accepting.
/// </summary>
public sealed class SuggestionCoordinatorTabFieldNavigationTests : CoordinatorHarness
{
    private static readonly SuggestionSettings TabNavigates =
        SuggestionSettings.Default with { TabLeavesSingleLineFields = true };

    private async Task ShowIn(SuggestionSettings settings, string process = "chrome", bool singleLine = true)
    {
        Coordinator.Settings = settings;
        Focus.Focus(Fields.Text("", process, singleLine: singleLine));
        Type("hello");
        await Shown(" world again");
    }

    [Fact]
    public async Task Tab_GoesToTheHostAndDismissesTheSuggestion()
    {
        await ShowIn(TabNavigates);

        Assert.False(Hook.Press(Keys.Tab()));

        await Eventually(() => Overlay.Text == "", "the suggestion is dismissed");
        Assert.Empty(Focus.Insertions);
    }

    [Theory]
    [InlineData(false, "chrome", true)]
    [InlineData(true, "chrome", false)]
    [InlineData(true, "Signal", true)]
    [InlineData(true, "Obsidian", true)]
    [InlineData(true, "claude", true)]
    public async Task Tab_KeepsAcceptingEverywhereElse(bool enabled, string process, bool singleLine)
    {
        await ShowIn(SuggestionSettings.Default with { TabLeavesSingleLineFields = enabled }, process, singleLine);

        Assert.True(Hook.Press(Keys.Tab()));

        await Eventually(() => Focus.Insertions.Count == 1, "the word is inserted");
    }

    [Fact]
    public async Task DoubleTap_KeepsTab()
    {
        await ShowIn(TabNavigates with { DoubleTapAcceptsAll = true });

        Assert.True(Hook.Press(Keys.Tab()));
        Assert.True(Hook.Press(Keys.Tab()));

        await Eventually(() => string.Concat(Focus.Insertions) == " world again", "everything is inserted");
    }

    [Fact]
    public async Task DoubleTap_LeavesTabToTheHostWhereTheAppHasItsOwnAcceptAllKey()
    {
        await ShowIn(TabNavigates with
        {
            DoubleTapAcceptsAll = true,
            ShortcutOverrides = [new PerAppShortcutOverride { ProcessName = "chrome", AcceptAll = KeyBinding.Backtick }],
        });

        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public async Task AcceptAll_KeepsItsKeyAndTheNextTabIsNotOwned()
    {
        await ShowIn(TabNavigates);

        Assert.True(Hook.Press(Backtick));
        Hook.Hit(Keys.Tab());
        await HoldEnded();

        Assert.Equal([" world again"], Focus.Insertions);
        Assert.Contains(Hook.HostKeys, key => key.Kind == KeyKind.Tab);
    }

    [Fact]
    public async Task AModifiedTabBinding_KeepsAccepting()
    {
        await ShowIn(TabNavigates with { AcceptWord = new KeyBinding(KeyBinding.VkTab, KeyModifiers.Alt, "Alt+Tab") });

        Assert.True(Hook.Press(Keys.Tab() with { Modifiers = KeyModifiers.Alt }));
    }
}
