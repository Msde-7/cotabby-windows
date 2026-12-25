using Cotabby.Core.Context;

namespace Cotabby.Core.Tests.Context;

/// <summary>Tells recognition noise from new screen content. The noise is from captures of a still window.</summary>
public sealed class VisualContextExcerptStabilityTests
{
    private static readonly string Screen = string.Join('\n',
        "Investigate screen context session restarting per field v",
        "New",
        "Q Search",
        "Artifacts",
        "Customize",
        "Claude Desktop priming 88",
        "Investigate screen context sessi",
        "Stop screen refreshes resetting",
        "OpenAI t 1 Chromium",
        "The switch is currently set to an empty value which means the model is on so normal behavior",
        "Running a command 2m 36s",
        "Opus 5.5 Extra Auto");

    private static bool IsMaterial(string current, string candidate) =>
        VisualContextExcerptStability.IsMaterialChange(current, candidate);

    [Fact]
    public void ReadingTheSameScreenAgain_IsNoChange()
    {
        string reread = string.Join('\n',
            "Investigate screen context session restarting per field v",
            "New",
            "Q Search",
            "Artifacts",
            "Ô Customize",
            "Claude Desktop priming 8",
            "Investigate screen context sessic",
            "Stop screen refreshes resetting t",
            "OpenAI tEN Chromium",
            "The switch is currently set to an empty value which means the model is on so normal behavior",
            "Running a command 2m 40s",
            "981 00 3126 2156497",
            "Opus 5.5 Extra",
            "Auto");
        Assert.False(IsMaterial(Screen, reread));
        Assert.False(IsMaterial(reread, Screen));
        Assert.False(IsMaterial(Screen, string.Join('\n', Screen.Split('\n').Reverse())));
        // Without enough budget to pair the lines read differently, the refresh counts as a change.
        Assert.True(VisualContextExcerptStability.IsMaterialChange(Screen, reread, comparisonBudget: 1));
    }

    [Theory]
    [InlineData("Can you send me the final budget numbers by Friday", true)]
    // Nine ideographs with no spaces are a sentence, two are a label.
    [InlineData("请把最终预算发给我", true)]
    [InlineData("设置", false)]
    [InlineData("Draft saved", false)]
    public void ANewLine_CountsWhenItIsContent(string line, bool expected)
    {
        Assert.Equal(expected, IsMaterial(Screen, Screen + "\n" + line));
    }

    [Theory]
    [InlineData("Error saving", "Error saving draft", true)]
    [InlineData("Error saving\nDraft note", "Error saving draft\nDraft saved", true)]
    [InlineData("Error saving", "Error savng", false)]
    // The split inside one line moved by a word.
    [InlineData("Error saving\nDraft note", "Error saving draft\nnote", false)]
    [InlineData("Review the notes now", "Review the notes now please", false)]
    public void ALineThatGrew_CountsWhenItBecameContent(string before, string after, bool expected)
    {
        Assert.Equal(expected, IsMaterial(Screen + "\n" + before, Screen + "\n" + after));
    }

    [Fact]
    public void ManySmallEdits_AddUp()
    {
        string[] words = ["roadmap", "invoice", "schedule", "contract", "hiring", "launch", "travel", "pricing", "support", "security"];
        string[] others = ["budget", "receipt", "calendar", "proposal", "staffing", "release", "lodging", "billing", "helpdesk", "privacy"];
        string Lines(IEnumerable<string> topics) => string.Join('\n', topics.Select(t => $"Review the quarterly {t} draft today"));

        Assert.True(IsMaterial(Lines(words), Lines(others)));
        Assert.False(IsMaterial(Lines(words), Lines(words.Skip(1).Prepend(others[0]))));
    }

    [Fact]
    public void AFirstExcerpt_IsAChange()
    {
        Assert.True(IsMaterial("", Screen));
        Assert.False(IsMaterial("", ""));
    }
}
