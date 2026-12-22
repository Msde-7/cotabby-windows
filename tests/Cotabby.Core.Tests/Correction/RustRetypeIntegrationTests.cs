using Cotabby.Core.Correction;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Tests.Suggestions;

namespace Cotabby.Core.Tests.Correction;

public sealed class NativeRetypeFixture : IDisposable
{
    public NativeRetypeEngine Engine { get; }

    public NativeRetypeFixture()
    {
        Engine = new NativeRetypeEngine();
        Engine.StartAsync().GetAwaiter().GetResult();
        if (!Engine.IsReady)
        {
            throw new InvalidOperationException($"Native Rust retype engine failed to load: {Engine.LoadError}");
        }
    }

    public void Dispose() => Engine.Dispose();
}

public sealed class RustRetypeIntegrationTests : IClassFixture<NativeRetypeFixture>
{
    private readonly NativeRetypeEngine _engine;

    public RustRetypeIntegrationTests(NativeRetypeFixture fixture) => _engine = fixture.Engine;

    private sealed class FakeLayoutService(string active = "us", params string[] installed) : IKeyboardLayoutService
    {
        public string Active { get; set; } = active;
        public List<string> Switches { get; } = [];
        private readonly IReadOnlyList<string> _installed = installed.Length > 0 ? installed : ["us", "il"];

        public string? GetActiveLayoutCode() => Active;
        public IReadOnlyList<string> GetInstalledLayoutCodes() => _installed;

        public bool SwitchLayout(string targetLayoutCode)
        {
            Switches.Add(targetLayoutCode);
            Active = targetLayoutCode;
            return true;
        }
    }

    [Theory]
    [InlineData("I teh ", "the ")]
    [InlineData("this wroks ", "works ")]
    [InlineData("I thik ", "think ")]
    [InlineData("the nueral ", "neural ")]
    [InlineData("running dialy ", "daily ")]
    [InlineData("I am updateing ", "updating ")]
    [InlineData("I am useing ", "using ")]
    [InlineData("I am createing ", "creating ")]
    public void NativeRustEngine_FixesTyposWithAutoFixEnabled(string preceding, string expectedReplacement)
    {
        var advisor = new RetypeCorrectionAdvisor(_engine, new FakeLayoutService("us", "us"));
        var settings = SuggestionSettings.Default with
        {
            RetypeEnabled = true,
            Typos = new TypoGateSettings(true, true, true),
        };

        var advice = advisor.Advise(preceding, settings);

        Assert.Equal(TypoGateAction.ApplyCorrection, advice.Decision.Action);
        Assert.NotNull(advice.Replacement);
        Assert.Equal(expectedReplacement, advice.Replacement!.Value.ReplacementText);
    }

    [Fact]
    public void NativeRustEngine_FixesContextualAndSpaceShiftTyposAcrossTwoWords()
    {
        var advisor = new RetypeCorrectionAdvisor(_engine, new FakeLayoutService("us", "us"));
        var settings = SuggestionSettings.Default with
        {
            RetypeEnabled = true,
            Typos = new TypoGateSettings(true, true, true),
        };

        var ctx = advisor.Advise("where ware you ", settings);
        Assert.Equal(TypoGateAction.ApplyCorrection, ctx.Decision.Action);
        Assert.Equal("are you ", ctx.Replacement!.Value.ReplacementText);
        Assert.Equal("ware you ".Length, ctx.Replacement.Value.DeletingUtf16Count);

        var shift = advisor.Advise("also ptal o nthe ", settings);
        Assert.Equal(TypoGateAction.ApplyCorrection, shift.Decision.Action);
        Assert.Equal("on the ", shift.Replacement!.Value.ReplacementText);
        Assert.Equal("o nthe ".Length, shift.Replacement.Value.DeletingUtf16Count);
    }

    [Fact]
    public void NativeRustEngine_DetectsEnglishToHebrewLayoutSwitch()
    {
        var layouts = new FakeLayoutService("us", "us", "il");
        var advisor = new RetypeCorrectionAdvisor(_engine, layouts);
        var settings = SuggestionSettings.Default with
        {
            RetypeEnabled = true,
            AutoSwitchKeyboardLayout = true,
            Typos = new TypoGateSettings(true, true, true),
        };

        var advice = advisor.Advise("akuo ", settings);

        Assert.Equal(TypoGateAction.ApplyCorrection, advice.Decision.Action);
        Assert.Equal("il", advice.SwitchToLayout);
        Assert.Equal("שלום ", advice.Replacement!.Value.ReplacementText);
        Assert.Equal("akuo ".Length, advice.Replacement.Value.DeletingUtf16Count);
    }

    [Theory]
    [InlineData("I am working ")]
    [InlineData("visit https://example.com ")]
    [InlineData("check user_id ")]
    [InlineData("call camelCase ")]
    public void NativeRustEngine_HasZeroFalsePositivesOnRealWordsAndCode(string preceding)
    {
        var advisor = new RetypeCorrectionAdvisor(_engine, new FakeLayoutService("us", "us"));
        var settings = SuggestionSettings.Default with
        {
            RetypeEnabled = true,
            Typos = new TypoGateSettings(true, true, true),
        };

        var advice = advisor.Advise(preceding, settings);

        Assert.Equal(TypoGateAction.Proceed, advice.Decision.Action);
    }

    [Fact]
    public async Task Coordinator_AutoFixesTyposAndPreservesFastTypingWithoutInvokingLlmWhenCompletionsOff()
    {
        var layouts = new FakeLayoutService("us", "us", "il");
        await using var harness = new RetypeCoordinatorHarness(_engine, layouts);
        harness.Coordinator.Settings = SuggestionSettings.Default with
        {
            CompletionsEnabled = false,
            RetypeEnabled = true,
            AutoSwitchKeyboardLayout = true,
            DebounceMs = 500, // Large completion debounce must not delay local auto-fix.
            Typos = new TypoGateSettings(true, true, true),
        };

        harness.TypeText("I thik ");
        await harness.WaitUntil(() => harness.CurrentText == "I think ", "auto-fix runs immediately");
        Assert.Equal(0, harness.RequestCount);

        harness.SetField(Fields.Text("akuo"));
        harness.TypeText(" ");
        await harness.WaitUntil(() => harness.CurrentText == "שלום ", "layout switch replaces word");
        Assert.Contains("il", layouts.Switches);
    }

    [Fact]
    public async Task Coordinator_NeverFixesInCredentialFields()
    {
        var layouts = new FakeLayoutService("us", "us", "il");
        await using var harness = new RetypeCoordinatorHarness(_engine, layouts);
        harness.Coordinator.Settings = SuggestionSettings.Default with
        {
            RetypeEnabled = true,
            AutoSwitchKeyboardLayout = true,
            Typos = new TypoGateSettings(true, true, true),
        };

        harness.FocusField(Fields.Text("I thik") with { IsSecure = true });
        harness.TypeText(" ");
        await Task.Delay(120);

        Assert.Equal("I thik ", harness.CurrentText);
        Assert.Empty(layouts.Switches);
    }

    private sealed class RetypeCoordinatorHarness(NativeRetypeEngine engine, IKeyboardLayoutService layouts)
        : CoordinatorHarness(retype: new RetypeCorrectionAdvisor(engine, layouts), keyboardLayout: layouts)
    {
        public new SuggestionCoordinator Coordinator => base.Coordinator;
        public string CurrentText => Focus.Current!.Text;
        public int RequestCount => Engine.Requests.Count;
        public void TypeText(string text) => Type(text);
        public void SetField(FocusedField field) => Focus.Replace(field);
        public void FocusField(FocusedField field) => Focus.Focus(field);
        public Task WaitUntil(Func<bool> condition, string because) => Eventually(condition, because);
    }
}
