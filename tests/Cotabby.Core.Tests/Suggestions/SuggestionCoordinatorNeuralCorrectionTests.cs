using Cotabby.Core.Correction;
using Cotabby.Core.Input;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Tests.Correction;
using Cotabby.Core.Tests.Spelling;

namespace Cotabby.Core.Tests.Suggestions;

/// <summary>The coordinator with the real retype engine, wired as the app wires it.</summary>
public sealed class SuggestionCoordinatorNeuralCorrectionTests : CoordinatorHarness, IClassFixture<NativeRetypeFixture>
{
    private readonly RecordingLayouts _layouts;

    // A dictionary that knows only these words, so anything it still corrected would show.
    private static TypoCorrectionAdvisor CompletionSpelling() => new(
        TestCorrector.Loaded((SpellingDictionaryLanguage.English, "the 1000\nhello 900\nworld 800\nagain 700\nchair 600\n")),
        TestCorrector.Languages);

    public SuggestionCoordinatorNeuralCorrectionTests(NativeRetypeFixture fixture) : this(fixture, new RecordingLayouts())
    {
    }

    private SuggestionCoordinatorNeuralCorrectionTests(NativeRetypeFixture fixture, RecordingLayouts layouts)
        : base(CompletionSpelling(), retype: new RetypeCorrectionAdvisor(fixture.Engine, layouts), keyboardLayout: layouts)
    {
        _layouts = layouts;
        Coordinator.Settings = Automatic;
    }

    private static readonly SuggestionSettings Automatic = SuggestionSettings.Default with
    {
        Typos = new TypoGateSettings(SuppressCompletionsOnTypo: true, OfferTypoCorrections: true, AutomaticallyFixTypos: true),
    };

    private static readonly SuggestionSettings Offering = SuggestionSettings.Default with
    {
        Typos = new TypoGateSettings(SuppressCompletionsOnTypo: true, OfferTypoCorrections: true, AutomaticallyFixTypos: false),
    };

    private sealed class RecordingLayouts : IKeyboardLayoutService
    {
        public List<string> Switches { get; } = [];
        public string? GetActiveLayoutCode() => null;
        public IReadOnlyList<string> GetInstalledLayoutCodes() => ["us", "il"];

        public bool SwitchLayout(string targetLayoutCode)
        {
            Switches.Add(targetLayoutCode);
            return true;
        }
    }

    [Fact]
    public async Task NeuralTypo_IsOfferedAndAcceptedAsOneReplacement()
    {
        Coordinator.Settings = Offering;
        Type("the nueral ");
        await Shown("neural");
        Assert.True(Overlay.ShowsCorrection);
        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Current!.Text == "the neural ", "the neural typo is replaced");
    }

    [Fact]
    public async Task TwoWordFix_IsOfferedAndAcceptedWithoutTheKeyReachingTheApp()
    {
        Coordinator.Settings = Offering;
        Type("where ware you ");
        await Shown("are you");
        Assert.True(Overlay.ShowsCorrection);
        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Current!.Text == "where are you ", "both words are replaced");
        await Settled();
        await HoldEnded();
        Assert.Equal("where are you ", Focus.Current!.Text);
    }

    [Fact]
    public async Task NeuralTypo_IsFixedAutomaticallyAfterASpace()
    {
        Type("the nueral ");
        await Eventually(() => Focus.Current!.Text == "the neural ", "the neural typo is fixed in place");
        await Shown("world again");
        await Settled();
        Assert.Equal("the neural ", Focus.Current!.Text);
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
        Coordinator.Settings = Automatic with { UsesEndpoint = true, DebounceMs = 10_000 };

        Type("I thik ");
        await Eventually(() => Focus.Current!.Text == "I think ", "the local fix precedes the endpoint delay");
        Type("the nueral ");
        await Eventually(() => Focus.Current!.Text == "I think the neural ", "the next word is corrected too");
        await KeysHandled();
        Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("I think this is wrold ", "I think this is world ")]
    [InlineData("did you recieve ", "did you receive ")]
    [InlineData("Definately ", "Definitely ")]
    public async Task OrdinaryEnglishTypo_IsFixedAutomaticallyAfterASpace(string typed, string expected)
    {
        Type(typed);
        await Eventually(() => Focus.Current!.Text == expected, "the ordinary typo is fixed in place");
        await Settled();
    }

    [Theory]
    [InlineData("hello ")]
    [InlineData("can you ask chaim ")]
    [InlineData("we should call Rubinit ")]
    [InlineData("you need to check dhcp ")]
    [InlineData("je vous remercie pour votre ")]
    [InlineData("אני צריך לדבר על ")]
    public async Task CorrectWord_IsNotChangedAndCompletionsContinue(string typed)
    {
        Type(typed);
        await Shown("world again");
        await Settled();
        Assert.Equal(typed, Focus.Current!.Text);
        Assert.False(Overlay.ShowsCorrection);
    }

    [Fact]
    public async Task WrongLayout_IsReplacedAndTheKeyboardFollows()
    {
        Coordinator.Settings = Automatic with { AutoSwitchKeyboardLayout = true };
        Type("akuo ");
        await Eventually(() => Focus.Current!.Text == "שלום ", "the word is replaced");
        await Settled();
        Assert.Equal(["il"], _layouts.Switches);
    }

    [Fact]
    public async Task WrongLayout_LeavesTheKeyboardAloneWhenTheEditIsRejected()
    {
        Coordinator.Settings = Automatic with { AutoSwitchKeyboardLayout = true };
        Focus.RejectsReplacements = true;
        Type("akuo ");
        await Settled();
        Assert.Equal("akuo ", Focus.Current!.Text);
        Assert.Empty(_layouts.Switches);
    }

    [Fact]
    public async Task CompletionsDisabled_StillAutoFixesWithoutGenerating()
    {
        Coordinator.Settings = Automatic with { CompletionsEnabled = false };

        Type("the nueral ");
        await Eventually(() => Focus.Current!.Text == "the neural ", "the typo is fixed in place");
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task CompletionsDisabled_OffersCorrectionWithoutPrefetchingOrOwningNextTab()
    {
        Coordinator.Settings = Offering with { CompletionsEnabled = false };

        Type("the nueral ");
        await Shown("neural");
        Assert.True(Overlay.ShowsCorrection);
        await Settled();
        Assert.Empty(Engine.Requests);

        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Current!.Text == "the neural ", "the offered typo is replaced");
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
        Coordinator.Settings = Automatic with { CompletionsEnabled = false };

        Focus.Focus(Fields.Text("hello ", pid: 200) with { FieldId = "other" });
        await Settled();
        Type("world ");
        await StaysHidden();
        Assert.Equal(0, prewarms);
        Assert.Empty(Engine.Requests);
    }
}
