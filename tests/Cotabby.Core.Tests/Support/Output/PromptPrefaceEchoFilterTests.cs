using Cotabby.Core.Context;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Support;

namespace Cotabby.Core.Tests;

public class PromptPrefaceEchoFilterTests
{
    private const string Prefix = "Best regards,\n";

    /// <summary>The writing surfaces that get a surface line.</summary>
    private static readonly AppSurfaceClass[] Surfaces =
        [AppSurfaceClass.Email, AppSurfaceClass.Chat, AppSurfaceClass.Browser, AppSurfaceClass.Other];

    [Theory]
    [InlineData("4 5.6 Sol\nThe user usually writes in", "4 5.6 Sol")]
    [InlineData(" the agenda. Nearby on screen: Inbox", " the agenda.")]
    [InlineData("Notes the writer keeps in mind: Contoso", "")]
    [InlineData(" thanks,\nWritten by Robin.", " thanks,")]
    [InlineData(" soon.\nFormat: chat; App: Slack.", " soon.")]
    // Ordinary text that shares words with the preface.
    [InlineData(" a book written by her", " a book written by her")]
    [InlineData(" a book Written by her", " a book Written by her")]
    [InlineData("\nFormat: PDF, two pages", "\nFormat: PDF, two pages")]
    [InlineData(" meeting\nnext line ", " meeting\nnext line ")]
    public void CutsOnlyPrefaceEchoes(string text, string expected)
    {
        Assert.Equal(expected, PromptPrefaceEchoFilter.Truncated(text));
    }

    [Fact]
    public void EveryPhraseIsWordingThePromptUses()
    {
        var prompts = Surfaces.Select(FullPrompt).ToList();
        foreach (string phrase in PromptPrefaceEchoFilter.AnywherePhrases.Append(PromptPrefaceEchoFilter.LineStartPhrase))
        {
            Assert.Contains(prompts, prompt => prompt.Contains(phrase));
        }
    }

    [Fact]
    public void EveryPrefaceLineIsCut()
    {
        foreach (string prompt in Surfaces.Select(FullPrompt))
        {
            Assert.EndsWith("\n\n" + Prefix, prompt);
            // Lines opening with a quote are the user's own text.
            var lines = prompt[..^(Prefix.Length + 2)].Split('\n').Where(line => !line.StartsWith('“')).ToList();

            // Surface, persona, language, notes, history, clipboard, screen and following.
            Assert.Equal(8, lines.Count);
            Assert.All(lines, line => Assert.Equal("4 5.6 Sol", PromptPrefaceEchoFilter.Truncated("4 5.6 Sol\n" + line)));
        }
    }

    private static string FullPrompt(AppSurfaceClass surface) => BaseCompletionPromptRenderer.Prompt(
        Prefix,
        userName: "Robin",
        trailingText: "rest of the passage",
        extendedContext: "Contoso builds a SOC platform.",
        languageInstruction: LanguageCatalog.PromptInstruction(["English", "Turkish"]),
        clipboardContext: "copied text",
        surfaceLines: SurfaceContextComposer.PrefaceLines(new SurfaceContext(surface, "Mail", "Re: Q3", "Message")),
        historyExamples: ["See you at the offsite."],
        screenContext: "screen text");
}
