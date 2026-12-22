using Cotabby.Core.Correction;
using Cotabby.Core.Input;
using Cotabby.Core.Spelling;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Correction;

/// <summary>What the advisor does with the real engine's answers, and with the words it leaves alone.</summary>
public sealed class RetypeCorrectionAdvisorTests(NativeRetypeFixture fixture) : IClassFixture<NativeRetypeFixture>
{
    private sealed class Installed(params string[] codes) : IKeyboardLayoutService
    {
        public string? GetActiveLayoutCode() => null;
        public IReadOnlyList<string> GetInstalledLayoutCodes() => codes;
        public bool SwitchLayout(string targetLayoutCode) => true;
    }

    private static SuggestionSettings With(bool offer = true, bool autoFix = true) => SuggestionSettings.Default with
    {
        AutoSwitchKeyboardLayout = true,
        Typos = new TypoGateSettings(SuppressCompletionsOnTypo: true, offer, autoFix),
    };

    private RetypeAdvice Advise(string text, SuggestionSettings? settings = null) =>
        new RetypeCorrectionAdvisor(fixture.Engine, new Installed("us", "il")).Advise(text, settings ?? With());

    [Theory]
    [InlineData("recieve", "receive")]
    [InlineData("definately", "definitely")]
    [InlineData("becuase", "because")]
    [InlineData("tomorow", "tomorrow")]
    [InlineData("seperate", "separate")]
    [InlineData("thier", "their")]
    [InlineData("Wierd", "Weird")]
    public void CommonMisspelling_IsFixed(string typed, string expected)
    {
        var advice = Advise($"i think that {typed} ");
        Assert.Equal(TypoGateAction.ApplyCorrection, advice.Decision.Action);
        Assert.Equal(expected + " ", advice.Replacement!.Value.ReplacementText);
    }

    [Theory]
    [InlineData("RECIEVE")]
    [InlineData("reCieve")]
    [InlineData("Ture")]
    public void CommonMisspelling_IsLeftAloneInOtherCasing(string typed) =>
        Assert.Equal(TypoGateAction.Proceed, Advise($"i think that {typed} ").Decision.Action);

    /// <summary>Words the dictionary corrector rewrote in the first 0.9.0 build: "Rubinit" became "Subunit", "dhcp" "shop".</summary>
    [Theory]
    [InlineData("can you ask", "chaim yossi rivka shmuel motti eyal tzvi thierry soren mateusz")]
    [InlineData("I just spoke with", "Itai Eyal Tzvi Dov Siobhan Nguyen Krzysztof")]
    [InlineData("we should install", "Rubinit Anydesk Syncro Proxmox Wireguard Backblaze Qnap Zoho Tailscale")]
    [InlineData("you need to check", "dhcp sqlite redis systemd chmod onedrive bitlocker winget yaml enum oauth nslookup")]
    [InlineData("yes i am", "yall ngl lmk tysm bc rn nvm smh tbh")]
    [InlineData("please check the", "sdk otp tbh")]
    public void NamesBrandsAndJargon_AreLeftAlone(string before, string words)
    {
        foreach (string word in words.Split(' '))
        {
            var advice = Advise($"{before} {word} ");
            Assert.True(advice.Decision.Action == TypoGateAction.Proceed, $"{word} became {advice.Decision.CorrectedWord}");
        }
    }

    [Theory]
    [InlineData("Bonjour, je vous remercie pour votre message. Nous avons bien reçu votre demande et nous allons vous répondre cette semaine avec notre équipe")]
    [InlineData("Hola, muchas gracias por su mensaje. Hemos recibido su solicitud y vamos a responder cuando nuestro equipo tenga tiempo esta semana")]
    [InlineData("Guten Tag, vielen Dank für Ihre Nachricht. Wir haben Ihre Anfrage erhalten und werden uns diese Woche bei Ihnen melden")]
    [InlineData("שלום רב תודה על ההודעה שלך קיבלנו את הפנייה ונחזור אליך בהקדם אפשר לתאם שיחה עם הצוות השבוע או אם זה מתאים לך")]
    public void OtherLanguages_AreLeftAlone(string text)
    {
        for (int end = text.IndexOf(' '); end > 0; end = text.IndexOf(' ', end + 1))
        {
            var advice = Advise(text[..(end + 1)]);
            Assert.True(
                advice.Decision.Action == TypoGateAction.Proceed,
                $"{advice.Decision.Word} became {advice.Decision.CorrectedWord}");
        }
    }

    [Fact]
    public void Punctuation_OffersInsteadOfFixing()
    {
        var advice = Advise("did you recieve, ");
        Assert.Equal(TypoGateAction.OfferCorrection, advice.Decision.Action);
        Assert.Equal("receive, ", advice.Replacement!.Value.ReplacementText);
    }

    [Theory]
    [InlineData("did you recieve ")]
    [InlineData("the nueral ")]
    public void Typo_HidesTheSuggestionWhenFixesAreNotOffered(string text)
    {
        var advice = Advise(text, With(offer: false, autoFix: false));
        Assert.Equal(TypoGateAction.Suppress, advice.Decision.Action);
        Assert.Null(advice.Replacement);
    }

    [Fact]
    public void NothingIsFixed_WhenTypoDetectionOrRetypeIsOffOrTheWordIsUnfinished()
    {
        Assert.Equal(TypoGateAction.Proceed, Advise("did you recieve", With()).Decision.Action);
        Assert.Equal(TypoGateAction.Proceed, Advise("did you recieve ", With() with { RetypeEnabled = false }).Decision.Action);
        Assert.Equal(
            TypoGateAction.Proceed,
            Advise("did you recieve ", With() with { Typos = new TypoGateSettings(false, true, true) }).Decision.Action);
    }

    [Fact]
    public void NothingIsFixed_UntilTheEngineHasLoaded()
    {
        using var cold = new NativeRetypeEngine();
        var advice = new RetypeCorrectionAdvisor(cold, new Installed("us")).Advise("did you recieve ", With());
        Assert.Equal(TypoGateAction.Proceed, advice.Decision.Action);
    }
}
