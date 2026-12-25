using Cotabby.Core.Focus;
using Cotabby.Core.Tests.Suggestions;

namespace Cotabby.Core.Tests.Focus;

public sealed class FocusedFieldTests
{
    private static readonly FocusedField Ann = Fields.Text("hello") with { FieldId = "composer", WindowTitle = "Chat with Ann" };

    [Fact]
    public void WithKnownTitle_AnUnreadableTitleKeepsTheLastOneOfTheSameField() =>
        Assert.Equal("Chat with Ann", (Ann with { WindowTitle = "" }).WithKnownTitle(Ann).WindowTitle);

    [Fact]
    public void WithKnownTitle_AnotherTitleOrAnotherFieldTakesNothingOver()
    {
        Assert.Equal("Chat with Bob", (Ann with { WindowTitle = "Chat with Bob" }).WithKnownTitle(Ann).WindowTitle);
        Assert.Equal("", (Ann with { WindowTitle = "", FieldId = "other" }).WithKnownTitle(Ann).WindowTitle);
        Assert.Equal("", (Ann with { WindowTitle = "" }).WithKnownTitle(null).WindowTitle);
    }
}
