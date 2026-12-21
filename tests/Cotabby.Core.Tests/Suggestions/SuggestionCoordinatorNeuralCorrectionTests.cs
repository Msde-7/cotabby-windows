using Cotabby.Core.Correction;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Tests.Correction;
using Cotabby.Core.Tests.Spelling;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorNeuralCorrectionTests : CoordinatorHarness, IClassFixture<CorrectionEngineFixture>
{
    private static TypoCorrectionAdvisor SymSpell()
    {
        var corrector = TestCorrector.Loaded(
            (SpellingDictionaryLanguage.English, "the 1000\nhello 900\nworld 800\nagain 700\n"));
        return new TypoCorrectionAdvisor(corrector, new SpellingLanguageResolver());
    }

    public SuggestionCoordinatorNeuralCorrectionTests(CorrectionEngineFixture fixture)
        : base(SymSpell(), corrections: new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver()))
    {
    }

    [Fact]
    public async Task NeuralTypo_IsOfferedAndAcceptedAsOneReplacement()
    {
        Coordinator.Settings = SuggestionSettings.Default with
        {
            Typos = new TypoGateSettings(true, true, false),
        };
        Type("usbortiidnate ");
        await Shown("subordinate");
        Assert.True(Overlay.ShowsCorrection);
        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Current!.Text == "subordinate ", "the neural typo is replaced");
    }

    [Fact]
    public async Task NeuralTypo_IsFixedAutomaticallyAfterASpaceByDefault()
    {
        Type("usbortiidnate ");
        await Eventually(() => Focus.Current!.Text == "subordinate ", "the neural typo is fixed in place");
        await Shown("world again");
        await Settled();
        Assert.Equal("subordinate ", Focus.Current!.Text);
    }

    [Fact]
    public async Task AutoFix_PreservesKeysTypedDuringReplacement()
    {
        Focus.BeforeReplace = () => Type("th");
        Type("I thik ");
        await Settled();
        await HoldEnded();
        Assert.Equal("I think th", Focus.Current!.Text);
    }

    [Fact]
    public async Task AutoFixOnSpace_DoesNotWaitForEndpointDebounce()
    {
        Coordinator.Settings = SuggestionSettings.Default with { UsesEndpoint = true, DebounceMs = 10_000 };

        Type("I thik ");
        await Eventually(() => Focus.Current!.Text == "I think ", "the local fix precedes the endpoint delay");
        Type("the nueral ");
        await Eventually(() => Focus.Current!.Text == "I think the neural ", "the next word is corrected too");
        await KeysHandled();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task OrdinaryEnglishTypo_IsFixedAutomaticallyAfterASpace()
    {
        Type("I think this is wrold ");
        await Eventually(
            () => Focus.Current!.Text == "I think this is world ",
            "the deterministic typo is fixed in place");
        await Settled();
    }

    [Fact]
    public async Task NeuralHebrewTypo_IsFixedAutomaticallyByDefault()
    {
        Type("מחצחיק ");
        await Eventually(() => Focus.Current!.Text == "מצחיק ", "the Hebrew neural typo is fixed in place");
        await Settled();
        Assert.Equal("מצחיק ", Focus.Current!.Text);
    }

    [Fact]
    public async Task RealWord_IsNotChangedAndCompletionsContinue()
    {
        Type("hello ");
        await Shown("world again");
        await Settled();
        Assert.Equal("hello ", Focus.Current!.Text);
        Assert.False(Overlay.ShowsCorrection);
    }

    [Fact]
    public async Task CompletionsDisabled_StillAutoFixesEnglishAndHebrewNeuralTyposWithoutGenerating()
    {
        Coordinator.Settings = SuggestionSettings.Default with { CompletionsEnabled = false };

        Type("usbortiidnate ");
        await Eventually(() => Focus.Current!.Text == "subordinate ", "the English neural typo is fixed in place");
        await StaysHidden();
        Assert.Empty(Engine.Requests);

        Focus.Focus(Fields.Text(""));
        Type("מחצחיק ");
        await Eventually(() => Focus.Current!.Text == "מצחיק ", "the Hebrew neural typo is fixed in place");
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task CompletionsDisabled_OffersCorrectionWithoutPrefetchingOrOwningNextTab()
    {
        Coordinator.Settings = SuggestionSettings.Default with
        {
            CompletionsEnabled = false,
            Typos = new TypoGateSettings(true, true, false),
        };

        Type("usbortiidnate ");
        await Shown("subordinate");
        Assert.True(Overlay.ShowsCorrection);
        await Settled();
        Assert.Empty(Engine.Requests);

        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Current!.Text == "subordinate ", "the offered neural typo is replaced");
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public async Task CompletionsDisabled_DoesNotPrewarmOrGenerateForNormalText()
    {
        int prewarms = 0;
        Coordinator.Prewarm = (_, _) =>
        {
            Interlocked.Increment(ref prewarms);
            return Task.CompletedTask;
        };
        Coordinator.Settings = SuggestionSettings.Default with { CompletionsEnabled = false };

        Focus.Focus(Fields.Text("hello ", pid: 200) with { FieldId = "other" });
        await Settled();
        Type("world ");
        await StaysHidden();
        Assert.Equal(0, prewarms);
        Assert.Empty(Engine.Requests);
    }
}
