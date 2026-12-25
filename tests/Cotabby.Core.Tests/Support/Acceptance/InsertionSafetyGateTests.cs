using Cotabby.Core.Support;

namespace Cotabby.Core.Tests;

public class InsertionSafetyGateTests
{
    private const string EnglandTags = "\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067";
    private const string England = "\U0001F3F4" + EnglandTags + "\U000E007F";

    [Theory]
    [InlineData("hello there")]
    // Closing a bracket or ending a sentence is a legitimate inline completion.
    [InlineData(")")]
    [InlineData(".")]
    [InlineData("first line\nsecond line")]
    [InlineData("  indented")]
    [InlineData("🎉 café")]
    // Emoji sequences, including the tag sequences of subdivision flags.
    [InlineData("\U0001F468\u200D\U0001F469\u200D\U0001F467")]
    [InlineData("\u2764\uFE0F")]
    [InlineData("\U0001F3F4\u200D\u2620\uFE0F")]
    [InlineData("go " + England + England + "!")]
    // Joiners and marks that Persian, Devanagari, Hebrew, Arabic and Han variants are written with.
    [InlineData("می\u200Cخواهم")]
    [InlineData("क्\u200Dष")]
    [InlineData("שלום\u200F!")]
    [InlineData("سعر\u061C 5")]
    [InlineData("\u845B\U000E0100")]
    public void LegitimateCompletionsAreSafe(string completion)
    {
        Assert.True(InsertionSafetyGate.IsSafeToInsert(completion));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\n")]
    [InlineData("\u00A0")]
    [InlineData("ab\uFFFDcd")]
    [InlineData("a\tb")]
    [InlineData("a\u001Bb")]
    [InlineData("a\u007Fb")]
    // Only the line feed is exempt, so a carriage return is refused.
    [InlineData("a\rb")]
    [InlineData("a\u0085b")]
    // Characters that reorder text or draw nothing.
    [InlineData("abc\u202Edef")]
    [InlineData("abc\u2066def")]
    [InlineData("first\u2028second")]
    [InlineData("pass\u200Bword")]
    [InlineData("pass\u2060word")]
    [InlineData("pass\u00ADword")]
    [InlineData("a\u206Ab")]
    [InlineData("a\uFEFFb")]
    [InlineData("a\u180Eb")]
    // Tags outside a flag carry hidden text.
    [InlineData("hi\U000E0068\U000E0069\U000E007F")]
    [InlineData("\U0001F600" + EnglandTags + "\U000E007F")]
    [InlineData("\U0001F3F4" + EnglandTags)]
    [InlineData("\U0001F3F4\U000E0067\U000E0062\U000E007F")]
    [InlineData("\U0001F3F4" + EnglandTags + "\U000E0078\U000E0078\U000E0078\U000E007F")]
    [InlineData(England + "\U000E007F")]
    // Allowed joiners and marks are not content on their own.
    [InlineData("\u200D")]
    [InlineData(" \uFE0F")]
    public void JunkCompletionsAreUnsafe(string completion)
    {
        Assert.False(InsertionSafetyGate.IsSafeToInsert(completion));
    }
}
