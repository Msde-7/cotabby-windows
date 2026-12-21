using Cotabby.Core.Correction.Engine;

namespace Cotabby.Core.Tests.Correction;

/// <summary>
/// The deterministic stages of retype's <c>suggest_minor_typo</c> (curated misspellings,
/// repetition, transposition and omission) run before the neural gate and fix the ordinary
/// typos the gate abstains on without touching real words.
/// </summary>
public class DeterministicTypoStageTests(CorrectionEngineFixture fixture) : IClassFixture<CorrectionEngineFixture>
{
    [Theory]
    [InlineData("wrold", "world", "swap")]
    [InlineData("teh", "the", "swap")]
    [InlineData("adn", "and", "swap")]
    [InlineData("helllo", "hello", "repeat")]
    [InlineData("thsi", "this", "swap")]
    [InlineData("tihs", "this", "swap")]
    [InlineData("wrod", "word", "swap")]
    [InlineData("wrods", "words", "swap")]
    [InlineData("recieve", "receive", "spell")]
    [InlineData("definately", "definitely", "spell")]
    [InlineData("becuase", "because", "spell")]
    [InlineData("tomorow", "tomorrow", "spell")]
    [InlineData("seperate", "separate", "spell")]
    [InlineData("thier", "their", "spell")]
    [InlineData("wierd", "weird", "spell")]
    public void FixesOrdinaryEnglishTypos(string word, string expected, string kind)
    {
        var fix = Assert.IsType<WordDecision.TypoFix>(fixture.Engine.Decisions.DecideWord("us", word));
        Assert.Equal(word, fix.FromText);
        Assert.Equal(expected, fix.ToText);
        Assert.Equal(kind, fix.Kind);
        Assert.False(string.IsNullOrEmpty(fix.Reason));
        Assert.NotEmpty(fix.Keys);
    }

    [Fact]
    public void FixesTitleCaseThroughTheDeterministicStage()
    {
        var fix = Assert.IsType<WordDecision.TypoFix>(fixture.Engine.Decisions.DecideWord("us", "Wrold"));
        Assert.Equal("World", fix.ToText);
    }

    [Theory]
    [InlineData("world")]
    [InlineData("hello")]
    [InlineData("code")]
    [InlineData("github")]
    [InlineData("typescript")]
    [InlineData("subordinate")]
    [InlineData("The")]
    [InlineData("SPRING")]
    [InlineData("nonesuchword")]
    public void LeavesRealWordsAndOpaqueTokensAlone(string word)
    {
        Assert.IsType<WordDecision.Keep>(fixture.Engine.Decisions.DecideWord("us", word));
    }
}
