using Cotabby.Core.Focus;
using Cotabby.Core.Tests.Suggestions;

namespace Cotabby.Core.Tests.Focus;

public sealed class SearchFieldDetectorTests
{
    private static bool IsSearch(
        string label = "", string helpText = "", string id = "", string controlType = "edit", bool inWebPage = true,
        bool singleLine = true) =>
        SearchFieldDetector.IsSearchField(
            Fields.Text("", singleLine: singleLine) with { Label = label, HelpText = helpText, AutomationId = id },
            controlType, () => inWebPage);

    [Theory]
    [InlineData("Look for people, messages, files, and more.")]
    [InlineData("Search (Ctrl+E)")]
    [InlineData("Type to search")]
    [InlineData("Find in page")]
    [InlineData("Filter results")]
    [InlineData("Jump to\u2026")]
    [InlineData("\U0001F50D Find people")]
    [InlineData("Ki\u015Fi ara")]
    [InlineData("Arama")]
    public void LabelOrPlaceholderNamingASearch(string label)
    {
        Assert.True(IsSearch(label));
        Assert.True(IsSearch(helpText: label));
    }

    [Theory]
    [InlineData("searchInput")]
    [InlineData("ms-searchux-input")]
    [InlineData("search_box")]
    [InlineData("emailSearch")]
    public void IdNamingASearch(string id) => Assert.True(IsSearch(id: id));

    [Fact]
    public void SearchInputWithoutALabel() => Assert.True(IsSearch(controlType: "search box"));

    [Theory]
    [InlineData("Type a message")]
    [InlineData("Research notes")]
    [InlineData("Para birimi")]
    [InlineData("How did you find us?")]
    [InlineData("Coffee filter size")]
    [InlineData("Finder tag")]
    [InlineData("")]
    public void OrdinaryLabelsAreNotASearch(string label) => Assert.False(IsSearch(label));

    [Theory]
    [InlineData("research-notes")]
    [InlineData("q")]
    public void OrdinaryIdsAreNotASearch(string id) => Assert.False(IsSearch(id: id));

    [Theory]
    [InlineData("Message #search")]
    [InlineData("Search the web or ask anything")]
    public void AOneLineHighComposerIsNotASearch(string label) => Assert.False(IsSearch(label));

    [Fact]
    public void AMultiLineFieldIsNeverASearch() => Assert.False(IsSearch("Search", singleLine: false));

    [Theory]
    [InlineData("Address and search bar")]
    [InlineData("Search or type a URL")]
    [InlineData("Search with Google or enter address")]
    [InlineData("Adres ve arama \u00E7ubu\u011Fu")]
    public void AnAddressBarStaysSupportedEvenWhenDrawnAsAPage(string label) => Assert.False(IsSearch(label));

    [Fact]
    public void AFieldOutsideAPageIsNotJudgedByItsLabel()
    {
        Assert.False(IsSearch("Search", inWebPage: false));
        Assert.False(IsSearch(id: "searchInput", inWebPage: false));
    }

    [Fact]
    public void TheTreeIsNotClimbedForAFieldThatNamesNoSearch()
    {
        var field = Fields.Text("", singleLine: true) with { Label = "First name" };
        Assert.False(SearchFieldDetector.IsSearchField(field, "edit", () => throw new InvalidOperationException()));
    }
}
