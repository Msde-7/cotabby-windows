using Cotabby.Core.Input;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorTests : CoordinatorHarness
{
    [Fact]
    public async Task Typing_ShowsASuggestionForTheTextIncludingTheLastKey()
    {
        Type("hello");

        await Shown(" world again");
        Assert.Equal("hello", Engine.Requests.Last().Prefix);
    }

    [Fact]
    public async Task Typing_WaitsForTheHostToPublishTheKey()
    {
        Type("hell");
        await Shown(" world again");
        Engine.Requests.Clear();

        Hook.Press(Keys.Char('o'));
        await Task.Delay(80);
        Focus.Append("o");

        await Eventually(() => !Engine.Requests.IsEmpty, "a request is sent");
        Assert.Equal("hello", Engine.Requests.First().Prefix);
    }

    [Fact]
    public async Task AcceptWord_SwallowsTheKeyAndInsertsOneWord()
    {
        Type("hello");
        await Shown(" world again");

        Assert.True(Hook.Press(Keys.Tab()));

        await Shown(" again");
        await Eventually(() => Focus.Current!.Text == "hello world", "the word is inserted");
    }

    [Fact]
    public void AcceptKey_PassesThroughWithoutASuggestion()
    {
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public async Task AcceptAll_InsertsTheWholeSuggestion()
    {
        Type("hello");
        await Shown(" world again");

        Assert.True(Hook.Press(Backtick));

        await Eventually(() => Focus.Insertions.Contains(" world again"), "everything is inserted");
    }

    [Fact]
    public async Task TypingTheSuggestion_AdvancesItWithoutANewRequest()
    {
        Type("hello");
        await Shown(" world again");
        int requests = Engine.Requests.Count;

        Type(" w");

        await Shown("orld again");
        Assert.Equal(requests, Engine.Requests.Count);
    }

    [Fact]
    public async Task TypingSomethingElse_ReplacesTheSuggestion()
    {
        Type("hello");
        await Shown(" world again");
        Engine.Completion = _ => " there";

        Type("x");

        await Shown(" there");
    }

    [Fact]
    public async Task Escape_HidesTheSuggestion()
    {
        Type("hello");
        await Shown(" world again");

        Hook.Press(Keys.Special(KeyKind.Escape, Keys.VkEscape));

        await Shown("");
    }

    [Fact]
    public async Task DismissedSuggestion_IsNotOfferedAgainForTheSameText()
    {
        Type("hello");
        await Shown(" world again");
        Hook.Press(Keys.Special(KeyKind.Escape, Keys.VkEscape));
        await Shown("");
        Engine.Requests.Clear();

        Type(" ");

        await Eventually(() => !Engine.Requests.IsEmpty, "the engine is asked again");
        await StaysHidden();
    }

    [Fact]
    public async Task TypingThroughASuggestion_MovesTheGhostToTheCaret()
    {
        Type("hello");
        await Shown(" world again");
        var moved = Focus.Current!.CaretRect with { X = 99 };

        Hook.Press(Keys.Char(' '));
        Focus.Append(" ");
        Focus.Move(moved);

        await Eventually(() => Overlay.Anchor == moved, "the overlay follows the caret");
        Assert.Equal("world again", Overlay.Text);
    }

    [Fact]
    public async Task DoubleTap_TakesTheRestOnTheSecondPress()
    {
        Coordinator.Settings = SuggestionSettings.Default with { DoubleTapAcceptsAll = true };
        Engine.Completion = _ => " one two three";
        Type("hello");
        await Shown(" one two three");

        Hook.Press(Keys.Tab());
        Hook.Press(Keys.Tab());

        await Eventually(() => Focus.Insertions.SequenceEqual([" one", " two three"]), "the pair takes everything");
    }

    [Fact]
    public async Task DoubleTap_IgnoresAHeldKey()
    {
        Coordinator.Settings = SuggestionSettings.Default with { DoubleTapAcceptsAll = true };
        Engine.Completion = _ => " one two three";
        Type("hello");
        await Shown(" one two three");

        Hook.Press(Keys.Tab());
        Hook.Press(Keys.Tab(repeat: true));

        await Eventually(() => Focus.Insertions.SequenceEqual([" one", " two"]), "the held key accepts word by word");
    }

    [Fact]
    public async Task AddSpaceAfterAccept_TakesTheFollowingSpaceWithEachWord()
    {
        Coordinator.Settings = SuggestionSettings.Default with { AddSpaceAfterAccept = true };
        Engine.Completion = r => r.Prefix.EndsWith("hello") ? " one two" : "";
        Type("hello");
        await Shown(" one two");

        Hook.Press(Keys.Tab());
        await Shown("two");
        Hook.Press(Keys.Tab());

        await Eventually(() => Focus.Insertions.SequenceEqual([" one ", "two "]), "each accept ends with a space");
    }

    [Fact]
    public async Task PhraseMode_AcceptsUpToTheSentenceEnd()
    {
        Coordinator.Settings = SuggestionSettings.Default with { Granularity = AcceptanceGranularity.Phrase };
        Engine.Completion = _ => " is done. Next one";
        Type("hello");
        await Shown(" is done. Next one");

        Hook.Press(Keys.Tab());

        await Eventually(() => Focus.Insertions.SequenceEqual([" is done."]), "the phrase is inserted");
    }

    [Fact]
    public async Task AcceptKeyPressedWhileTheContinuationLoads_IsSwallowed()
    {
        Engine.Completion = r => r.Prefix.EndsWith("hello") ? " world" : " again soon";
        Type("hello");
        await Shown(" world");

        Assert.True(Hook.Press(Keys.Tab()));
        Assert.True(Hook.Press(Keys.Tab()), "the key stays owned while the continuation generates");

        await Shown(" again soon");
        await Settled();
        Assert.Equal("hello world", Focus.Current!.Text);

        // Pressed with the continuation on screen, the key accepts as usual.
        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Insertions.SequenceEqual([" world", " again"]), "the next press accepts");
    }

    [Fact]
    public async Task AcceptAll_StopsAtTheTextThereWasRoomToShow()
    {
        Engine.Completion = r => r.Prefix == "hello" ? " one two three" : "";
        Overlay.Room = " one two".Length;
        Type("hello");
        await Shown(" one two three");

        Hook.Press(Backtick);
        await Shown(" three");
        Hook.Press(Backtick);

        await Eventually(() => Focus.Insertions.SequenceEqual([" one two", " three"]), "each press takes what showed");
    }

    [Fact]
    public async Task AKeyHeldBackBeforeTheSuggestionShowed_DoesNotAcceptIt()
    {
        Type("hello");
        await Shown(" world again");

        Assert.True(Hook.Press(Keys.Tab() with { IsReplay = true }));

        await Settled();
        Assert.Empty(Focus.Insertions);
        Assert.Equal(" world again", Overlay.Text);
    }

    [Fact]
    public async Task PerAppOverride_ReplacesTheAcceptKey()
    {
        var f6 = new KeyBinding(0x75, KeyModifiers.None, "F6");
        Coordinator.Settings = SuggestionSettings.Default with
        {
            ShortcutOverrides = [new PerAppShortcutOverride { ProcessName = "notepad", AcceptWord = f6 }],
        };
        Type("hello");
        await Shown(" world again");

        Assert.True(Hook.Press(Keys.Special(KeyKind.Other, 0x75)));
        await Shown(" again");
        // A key typed while the word is inserted waits for it, whatever the key.
        await HoldEnded();
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public async Task FocusMovingToAnotherFieldOfTheSameApp_HidesTheSuggestion()
    {
        Type("hello");
        await Shown(" world again");

        Focus.Focus(Fields.Text("Search") with { FieldId = "search" });

        await Shown("");
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public async Task CaretMovedByTheMouse_HidesTheSuggestion()
    {
        Type("hello there friend");
        await Shown(" world again");

        Focus.Replace(Focus.Current! with { CaretOffset = 2 });

        await Shown("");
    }

    [Fact]
    public async Task AFailureWhileWatchingTheSuggestion_IsLoggedOnTheWatch()
    {
        Type("hello");
        await Shown(" world again");
        var failure = new InvalidOperationException("the overlay window is gone");
        Overlay.HideFailure = failure;

        Focus.Replace(Focus.Current! with { CaretOffset = 2 });

        await Eventually(() => Log.Entries.Any(e => e.Exception == failure), "the failure is logged");
        Assert.Empty(UiFailures);
    }

    [Fact]
    public async Task AFailureMovingTheSuggestionToTheCaret_IsLogged()
    {
        Type("hello");
        await Shown(" world again");
        var failure = new InvalidOperationException("the host stopped answering");
        Focus.HostTextReadFailure = failure;

        Type(" ");

        await Eventually(() => Log.Entries.Any(e => e.Exception == failure), "the failure is logged");
    }

    [Fact]
    public async Task AcceptAfterTheCaretMoved_InsertsNothing()
    {
        Type("hello");
        await Shown(" world again");

        Focus.Replace(Fields.Text("Search"));
        Hook.Press(Keys.Tab());

        await Shown("");
        await HoldEnded();
        Assert.Empty(Focus.Insertions);
        // Like upstream, the Tab the suggestion no longer had a use for reaches the host.
        Assert.Equal("Search\t", Focus.Current!.Text);
    }

    [Fact]
    public async Task Shortcut_InvalidatesTheSuggestion()
    {
        Type("hello");
        await Shown(" world again");
        Engine.Completion = _ => "";

        Hook.Press(Keys.Special(KeyKind.Shortcut, 'V') with { Modifiers = KeyModifiers.Control });

        await Shown("");
    }

    [Fact]
    public async Task Enter_DismissesWithoutAskingAgain()
    {
        Type("hello");
        await Shown(" world again");
        Engine.Requests.Clear();

        Hook.Press(Keys.Special(KeyKind.Enter, 0x0D));
        Focus.Append("\n");

        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task ShortcutThatDoesNotEdit_ClearsWithoutAskingAgain()
    {
        Type("hello");
        await Shown(" world again");
        Engine.Requests.Clear();

        Hook.Press(Keys.Special(KeyKind.Shortcut, 'S') with { Modifiers = KeyModifiers.Control });

        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData(KeyKind.Delete, KeyModifiers.None)]
    [InlineData(KeyKind.Backspace, KeyModifiers.Control)]
    public async Task Deleting_AsksAgain(KeyKind kind, KeyModifiers held)
    {
        Type("hello there");
        await Shown(" world again");
        Engine.Requests.Clear();

        Hook.Press(Keys.Special(kind) with { Modifiers = held });
        Focus.Replace(Fields.Text("hello "));

        await Eventually(() => !Engine.Requests.IsEmpty, "a request is sent");
    }

    [Fact]
    public async Task FocusMovingToAnotherApp_HidesTheSuggestion()
    {
        Type("hello");
        await Shown(" world again");

        Focus.Focus(Fields.Text("other", process: "word", pid: 200));

        await Shown("");
    }

    [Fact]
    public async Task InlineCapture_HidesTheSuggestionAndBlocksNewOnes()
    {
        Type("hello");
        await Shown(" world again");

        Coordinator.InlineCaptureActive = () => true;
        Type(":");

        await Shown("");
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public async Task Metrics_CountAcceptedWords()
    {
        // Nothing follows the suggestion, so the continuation asked for after it shows nothing.
        Engine.Completion = r => r.Prefix == "hello" ? " world again" : "";
        Type("hello");
        await Shown(" world again");

        Hook.Press(Backtick);

        await Eventually(() => Coordinator.Metrics.WordsAccepted == 2, "both words are counted");
        await Settled();
        Assert.Equal(1, Coordinator.Metrics.SuggestionsShown);
        Assert.Equal(1, Coordinator.Metrics.SuggestionsAccepted);
    }

    [Fact]
    public async Task Disabled_NeverAsksTheEngine()
    {
        Coordinator.Settings = SuggestionSettings.Default with { Enabled = false };

        Type("hello");

        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task Paused_NeverAsksTheEngine()
    {
        Coordinator.Settings = SuggestionSettings.Default with { Pause = new PauseState(Until: null) };

        Type("hello");

        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task BatterySaver_PausesSuggestionsOnlyWhenAskedTo()
    {
        Coordinator.Settings = SuggestionSettings.Default with { PauseOnBatterySaver = true };
        BatterySaver = true;
        Type("hello");
        await StaysHidden();

        Coordinator.Settings = SuggestionSettings.Default;
        Type("x");
        await Shown(" world again");
    }

    [Theory]
    [InlineData("WindowsTerminal", false)]
    [InlineData("slack", true)]
    public async Task FieldRules_BlockTerminalsAndListedApps(string process, bool blockedByList)
    {
        if (blockedByList)
        {
            Coordinator.Settings = SuggestionSettings.Default with
            {
                BlockedApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Slack" },
            };
        }
        Focus.Focus(Fields.Text("", process));

        Type("hello");

        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("WindowsTerminal", false)]
    [InlineData("notepad", true)]
    public async Task AFieldClosedWhateverIsTyped_IsNotReadForEveryKey(string process, bool secure)
    {
        Focus.Focus(Fields.Text("", process) with { FieldId = "closed", IsSecure = secure });
        Type("h");
        await Eventually(() => Focus.Refreshes > 0, "the first key reads the field");
        await Settled();
        int reads = Focus.Refreshes;

        Type("ello there");
        await Settled();

        Assert.Equal(reads, Focus.Refreshes);
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task AClosedField_OpensAgainWhenFocusMoves()
    {
        Focus.Focus(Fields.Text("", "WindowsTerminal") with { FieldId = "shell" });
        Type("ls");
        await Settled();

        Focus.Focus(Fields.Text("") with { FieldId = "notes" });
        Type("hello");

        await Shown(" world again");
    }

    [Fact]
    public async Task AClosedField_OpensAgainWhenTheSettingsChange()
    {
        Coordinator.Settings = SuggestionSettings.Default with
        {
            BlockedApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "slack" },
        };
        Focus.Focus(Fields.Text("", "slack") with { FieldId = "composer" });
        Type("he");
        await Settled();

        Coordinator.Settings = SuggestionSettings.Default;
        Type("llo");

        await Shown(" world again");
    }

    [Fact]
    public async Task AFieldClosedOnlyByWhatIsInIt_IsReadAgainOnTheNextKey()
    {
        Focus.Focus(Fields.Text("hello") with { FieldId = "notes", HasSelection = true });
        Type("x");
        await Settled();

        // The selection was typed over, which raises no focus event.
        Focus.Replace(Fields.Text("hellox") with { FieldId = "notes" });
        Engine.Completion = _ => " marks the spot";
        Type(" ");

        await Shown("marks the spot");
    }

    [Fact]
    public async Task SignInField_IsLeftAlone()
    {
        Focus.Focus(Fields.Text("", singleLine: true) with { Label = "Email or phone" });

        Type("hello");

        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task ASpaceTheHostPublishesAsNonBreaking_StillTypesThroughTheSuggestion()
    {
        Type("hello");
        await Shown(" world again");

        Hook.Press(Keys.Char(' '));
        Focus.Append("\u00A0");
        await Shown("world again");

        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Insertions.Contains("world"), "the word is inserted after the non-breaking space");
    }

    [Fact]
    public async Task AcceptingTheLastChunk_KeepsTheKeyOnlyWhenAContinuationWillFollow()
    {
        Coordinator.Settings = SuggestionSettings.Default with { SuggestWithinWords = false };
        Engine.Completion = _ => "world again";
        Type("hello ");
        await Shown("world again");

        Assert.True(Hook.Press(Backtick));
        await Eventually(() => Focus.Current!.Text == "hello world again", "everything is inserted");
        // The hold ends just after the insertion, and a key pressed before then is held and replayed.
        await HoldEnded();

        // The text ends inside a word and suggestions wait for it to finish, so Tab goes to the host.
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public async Task AcceptingTheLastChunk_OwnsTheKeyWhileTheContinuationLoads()
    {
        Type("hello");
        await Shown(" world again");

        Assert.True(Hook.Press(Backtick));
        Assert.True(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public async Task BatterySaverTurningOn_ClearsAVisibleSuggestion()
    {
        Coordinator.Settings = SuggestionSettings.Default with { PauseOnBatterySaver = true };
        Type("hello");
        await Shown(" world again");

        BatterySaver = true;
        Coordinator.BatterySaverChanged();

        await Eventually(() => Overlay.Text == "", "the suggestion is cleared");
    }

    [Fact]
    public async Task BatterySaverTurningOff_PredictsWithoutAnotherKey()
    {
        Coordinator.Settings = SuggestionSettings.Default with { PauseOnBatterySaver = true };
        BatterySaver = true;
        Type("hello");
        await StaysHidden();

        BatterySaver = false;
        Coordinator.BatterySaverChanged();

        await Shown(" world again");
    }

    [Fact]
    public async Task BatterySaverFlipping_DoesNotPredictWhenItNeverPaused()
    {
        Coordinator.Settings = SuggestionSettings.Default with { PauseOnBatterySaver = false };
        Focus.Focus(Fields.Text("hello"));

        BatterySaver = true;
        Coordinator.BatterySaverChanged();
        BatterySaver = false;
        Coordinator.BatterySaverChanged();

        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task BatterySaverTurningOnDuringGeneration_DropsTheResult()
    {
        Coordinator.Settings = SuggestionSettings.Default with { PauseOnBatterySaver = true };
        Engine.Completion = _ =>
        {
            BatterySaver = true;
            return " world again";
        };

        Type("hello");

        await StaysHidden();
    }
}
