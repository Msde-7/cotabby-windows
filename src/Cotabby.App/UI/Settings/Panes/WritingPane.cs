using System.Windows;
using System.Windows.Controls;
using Cotabby.App.Settings;
using Cotabby.App.UI.Controls;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;

namespace Cotabby.App.UI.Settings.Panes;

internal static class WritingPane
{
    /// <summary>The Length option that turns on the custom word range. No preset uses this id.</summary>
    private const string CustomLength = "";

    /// <summary>The same cap the macOS app puts on extended context.</summary>
    private const int MaxExtendedContextLength = 1200;

    private static readonly (string Value, string Label)[] Lengths =
    [
        .. WordCountPreset.All.Select(preset => (preset.Id, $"{preset.Title} · {preset.Label}")),
        (CustomLength, "Custom range"),
    ];

    public static SettingsPane Build(Rows r)
    {
        var context = r.Context;
        var languages = new LanguageEditor(context.Host);
        context.OnRefresh(languages.Refresh);

        return new SettingsPane("Writing", "\uE70F", "Typo correction, full autocomplete, length, and profile",
            new SettingsCard(null,
                Rows.Custom(ModeSummary(context))),
            new SettingsCard("1. Typo correction",
                r.Toggle("Typo correction",
                    "Runs first on each word you finish. Keeps working on its own when Full autocomplete is off, "
                    + "and pauses ghost text on a typo when Full autocomplete is on.",
                    s => s.SuppressCompletionsOnTypo, (s, v) => s.SuppressCompletionsOnTypo = v)
                    .Tagged("misspell spelling suppress error mistake typo fix step 1"),
                r.Toggle("Neural typo models",
                    "Uses the built-in offline English and Hebrew neural models instead of dictionaries. "
                    + "Other enabled languages still use spelling dictionaries. Off uses spelling dictionaries for every language.",
                    s => s.NeuralCorrections, (s, v) => s.NeuralCorrections = v)
                    .Tagged("neural ml model ai retype typo correction english hebrew")
                    .EnabledWhen(s => s.SuppressCompletionsOnTypo),
                r.Toggle("Offer corrections",
                    "Shows a green fix you apply with your accept key.",
                    s => s.OfferTypoCorrections, (s, v) => s.OfferTypoCorrections = v)
                    .Tagged("correct fix spelling autocorrect spell check mistake rewrite")
                    .EnabledWhen(s => s.SuppressCompletionsOnTypo),
                r.Toggle("Auto-fix after Space",
                    "Replaces misspelled words automatically when you press Space.",
                    s => s.AutoFixTypos, (s, v) => s.AutoFixTypos = v)
                    .Tagged("automatic autocorrect spelling replace instant")
                    .EnabledWhen(s => s.SuppressCompletionsOnTypo && s.OfferTypoCorrections),
                r.Stacked("Spelling dictionaries",
                    "Languages Cotabby checks. With more than one selected, it picks from surrounding text.",
                    DictionaryChips(context))
                    .Tagged("dictionary language multilingual english german spanish french hebrew italian russian")
                    .EnabledWhen(s => s.SuppressCompletionsOnTypo)),
            new SettingsCard("2. Full autocomplete",
                r.Toggle("Full autocomplete",
                    "Runs after typo correction passes. Predicts words and sentences as ghost text using your "
                    + "local LLM or endpoint. Off unloads the local model and disables Length, Acceptance, Profile, and Context below.",
                    s => s.CompletionsEnabled, (s, v) => s.CompletionsEnabled = v)
                    .Tagged("autocomplete ghost text writing completions suggestions extended llm step 2 disable off typo only neural only retype")),
            new SettingsCard("Length",
                r.Radios("Length",
                    "How many words Cotabby aims for per suggestion. Shorter is snappier; "
                    + "longer covers more thoughts but takes longer to generate.",
                    Lengths,
                    s => s.UseCustomWordRange ? CustomLength : s.CompletionLengthPreset,
                    (s, v) =>
                    {
                        s.UseCustomWordRange = v == CustomLength;
                        if (!s.UseCustomWordRange) s.CompletionLengthPreset = v;
                    })
                    .Tagged("words short long count verbose brief size concise min max range custom")
                    .EnabledWhen(s => s.CompletionsEnabled),
                r.Number("Minimum", "The fewest words in a suggestion.",
                    WordCountPreset.MinimumWords, WordCountPreset.MaximumWords,
                    s => s.CustomLowWords, (s, v) => SetCustomRange(s, v, s.CustomHighWords))
                    .VisibleWhen(s => s.UseCustomWordRange)
                    .EnabledWhen(s => s.CompletionsEnabled),
                r.Number("Maximum", "The most words in a suggestion.",
                    WordCountPreset.MinimumWords, WordCountPreset.MaximumWords,
                    s => s.CustomHighWords, (s, v) => SetCustomRange(s, Math.Min(s.CustomLowWords, v), v))
                    .VisibleWhen(s => s.UseCustomWordRange)
                    .EnabledWhen(s => s.CompletionsEnabled),
                r.Toggle("Allow Multi-line Suggestions",
                    "Allow continuations that span more than one line. Off keeps suggestions to a single line.",
                    s => s.AllowMultiLine, (s, v) => s.AllowMultiLine = v)
                    .Tagged("multiline newline wrap paragraph line break")
                    .EnabledWhen(s => s.CompletionsEnabled),
                r.Toggle("Suggest Within Words",
                    "Offer a suggestion while a word is still being typed. Off waits until the word is finished.",
                    s => s.SuggestWithinWords, (s, v) => s.SuggestWithinWords = v)
                    .Tagged("mid word partial unfinished typing boundary")
                    .EnabledWhen(s => s.CompletionsEnabled),
                r.Toggle("Predict Ahead While Typing",
                    "Keep the local model's prediction going as you type the words it predicted, then show "
                    + "the rest when you pause. May use more power.",
                    s => s.PredictAheadWhileTyping, (s, v) => s.PredictAheadWhileTyping = v)
                    .Tagged("faster speed latency lookahead speculative background prefetch")
                    .EnabledWhen(s => s.CompletionsEnabled),
                r.Toggle("Show Following Words",
                    "Preview the phrase after the current word. Turn off to see one word at a time. "
                    + "The next words stay ready as you finish typing or accept each word.",
                    s => s.ShowFollowingWords, (s, v) => s.ShowFollowingWords = v)
                    .Tagged("one word at a time preview phrase next words reveal single")
                    .EnabledWhen(s => s.CompletionsEnabled)),
            new SettingsCard("Acceptance",
                r.Segmented("Acceptance Mode",
                    "What the Accept Word key takes per press. Word inserts one word at a time; "
                    + "Phrase inserts up to the next sentence break.",
                    [(AcceptanceGranularity.Word, "Word"), (AcceptanceGranularity.Phrase, "Phrase")],
                    s => s.AcceptanceMode, (s, v) => s.AcceptanceMode = v)
                    .Tagged("tap behavior how to accept")
                    .EnabledWhen(s => s.CompletionsEnabled),
                r.Toggle("Accept Punctuation With Word",
                    "When you accept a word, also accept the punctuation that follows it "
                    + "(commas, periods) so you don't have to type it.",
                    s => s.AcceptPunctuationWithWord, (s, v) => s.AcceptPunctuationWithWord = v)
                    .Tagged("comma period trailing")
                    .EnabledWhen(s => s.CompletionsEnabled),
                r.Toggle("Add Space After Accepting",
                    "When accepting a suggestion finishes a word, also add a space so you can keep typing. "
                    + "Skipped when it already ends in punctuation or a space.",
                    s => s.AddSpaceAfterAccept, (s, v) => s.AddSpaceAfterAccept = v)
                    .Tagged("spacebar trailing whitespace gap separator")
                    .EnabledWhen(s => s.CompletionsEnabled)),
            new SettingsCard("Profile",
                r.Text("Name", "Your name and languages are passed to the AI to help personalize your completions.",
                    "What should Cotabby call you?", s => s.UserName, (s, v) => s.UserName = v.Trim())
                    .Tagged("persona profile you user first name identity")
                    .EnabledWhen(s => s.CompletionsEnabled),
                r.Stacked("Languages",
                    "Languages suggestions should be written in. Support depends on your selected model, "
                    + "so some languages may not work.",
                    languages)
                    .Tagged("locale translate multilingual english spanish french german japanese chinese bilingual")
                    .EnabledWhen(s => s.CompletionsEnabled),
                Rows.Planned("Sign-Off", "How you end an email, offered after a closing line.",
                    Rows.PlannedButtons("Edit"))),
            new SettingsCard("Context",
                r.Toggle("Include Clipboard Context",
                    "Let suggestions reference whatever you most recently copied.",
                    s => s.ClipboardContext, (s, v) => s.ClipboardContext = v)
                    .Tagged("paste copy")
                    .EnabledWhen(s => s.CompletionsEnabled),
                r.Toggle("Include App Context",
                    "Include the app and window name in suggestions. With an endpoint selected, "
                    + "this context is sent to that server.",
                    s => s.IncludeAppContext, (s, v) => s.IncludeAppContext = v)
                    .Tagged("application window title surface")
                    .EnabledWhen(s => s.CompletionsEnabled),
                r.Toggle("Include Screen Context",
                    "Read the text on screen around the field, such as the conversation or document you are "
                    + "replying to. It is read on this PC and never saved. With an endpoint selected, a short "
                    + "excerpt from just above the field is sent to that server.",
                    s => s.ScreenContext, (s, v) => s.ScreenContext = v)
                    .Tagged("ocr screenshot visible window conversation nearby text vision read screen")
                    .EnabledWhen(s => s.CompletionsEnabled && context.Host.ScreenContextAvailable),
                Rows.Planned("Use What I Worked On Recently",
                    "Text from windows you looked at in the last few minutes, kept in memory only.",
                    Rows.PlannedToggle()),
                Rows.Planned("Match the Person I Write To",
                    "Copy how you wrote to the same person before, found from the chat name or greeting.",
                    Rows.PlannedToggle()),
                r.Stacked("Extended Context",
                    "Notes about you that the model keeps in mind, such as a glossary, names or style notes. "
                    + "They are sent with every suggestion, so long notes slow completions down.",
                    ExtendedContext(r))
                    .Tagged("glossary reference notes jargon instructions memory background vocabulary")
                    .EnabledWhen(s => s.CompletionsEnabled)),
            TypingHistorySection.Build(r));
    }

    private static void SetCustomRange(AppSettings settings, int low, int high) =>
        (settings.CustomLowWords, settings.CustomHighWords) = WordCountPreset.Clamp(low, high);

    private static FrameworkElement ModeSummary(SettingsContext context)
    {
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 9,
            Height = 9,
            Margin = new Thickness(0, 5, 9, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        var text = Ui.Text("").Themed(TextBlock.ForegroundProperty, "TextPrimary");
        text.TextWrapping = TextWrapping.Wrap;
        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 12), Children = { dot, text } };
        DockPanel.SetDock(dot, Dock.Left);

        context.OnRefresh(() =>
        {
            var s = context.Settings;
            bool paused = s.Pause?.IsActive(DateTimeOffset.Now) == true;
            if (!s.Enabled)
            {
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "OrangeBrush");
                text.Text = "Cotabby is off.";
                return;
            }
            if (paused)
            {
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "OrangeBrush");
                text.Text = s.Pause?.StatusText(DateTimeOffset.Now) ?? "Cotabby is paused.";
                return;
            }

            bool typo = s.SuppressCompletionsOnTypo;
            bool full = s.CompletionsEnabled;
            string typoEngine = s.NeuralCorrections ? "neural models" : "spelling dictionaries";
            string model = s.Engine == EngineKind.Endpoint
                ? (s.EndpointModel.Length > 0 ? s.EndpointModel : "no endpoint model selected")
                : (context.Host.Runtime.ActiveModel?.DisplayName ?? "no local model loaded");

            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, typo || full ? "GreenBrush" : "OrangeBrush");
            text.Text = (typo, full) switch
            {
                (true, true) => $"Running: Typo correction first ({typoEngine}), then full autocomplete ({model}).",
                (true, false) => $"Running: Typo correction only ({typoEngine}). Full autocomplete is off and the local model is unloaded.",
                (false, true) => $"Running: Full autocomplete only ({model}). Typo correction is off.",
                (false, false) => "Both Typo correction and Full autocomplete are off.",
            };
        });
        return row;
    }

    private static WrapPanel DictionaryChips(SettingsContext context)
    {
        var panel = new WrapPanel();
        context.OnRefresh(() =>
        {
            panel.Children.Clear();
            var enabled = context.Settings.SpellingDictionaries;
            foreach (var language in SpellingDictionaryCatalog.AllLanguages)
            {
                string code = language.Code();
                string label = language.DisplayName();
                panel.Children.Add(Chips.Checkable(label, enabled.Contains(code), () => context.Change(s =>
                {
                    // Corrections need a dictionary, so the last one stays on.
                    if (!s.SpellingDictionaries.Remove(code)) s.SpellingDictionaries.Add(code);
                    else if (s.SpellingDictionaries.Count == 0) s.SpellingDictionaries.Add(code);
                })));
            }
        });
        return panel;
    }

    private static StackPanel ExtendedContext(Rows r)
    {
        var box = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 120,
            MaxLength = MaxExtendedContextLength,
        }.Styled("Input");
        var count = Ui.Text("", "Caption");
        box.TextChanged += (_, _) => count.Text = $"{box.Text.Length} / {MaxExtendedContextLength} characters";
        r.Bind(box, s => s.ExtendedContext, (s, v) => s.ExtendedContext = v);

        var clear = Ui.Button("Clear", () => r.Context.Change(s => s.ExtendedContext = ""));
        DockPanel.SetDock(clear, Dock.Right);
        count.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel
        {
            Children = { box, new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { clear, count } } },
        };
    }
}
