using Cotabby.Core.Correction;
using Cotabby.Core.Spelling;
using Cotabby.Core.Tests.Spelling;

namespace Cotabby.Core.Tests.Correction;

public class CorrectionAdvisorTests(CorrectionEngineFixture fixture) : IClassFixture<CorrectionEngineFixture>
{
    private static readonly TypoGateSettings Offer = new(true, true, false);
    private static readonly TypoGateSettings Automatic = new(true, true, true);
    private static readonly TypoGateSettings AutoNoOffer = new(true, false, true);

    private static TypoCorrectionAdvisor SymSpell(params (SpellingDictionaryLanguage, string)[] dictionaries)
    {
        var corrector = TestCorrector.Loaded(
            dictionaries.Length == 0
                ? [(SpellingDictionaryLanguage.English, "the 1000\nreceive 900\nhello 900\nworld 800\n")]
                : dictionaries);
        return new TypoCorrectionAdvisor(corrector, new SpellingLanguageResolver());
    }

    [Fact]
    public void NeuralEnglishTypoOffersAndPlansReplacement()
    {
        var advisor = new CorrectionAdvisor(SymSpell(), fixture.Engine, new SpellingLanguageResolver());
        var advice = advisor.Advise(
            "usbortiidnate ", ["en"], Offer, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.OfferCorrection, advice.Decision.Action);
        Assert.Equal("usbortiidnate", advice.Decision.Word);
        Assert.Equal("subordinate", advice.Decision.CorrectedWord);
        Assert.Equal("ml", advice.Decision.Kind);
        Assert.False(string.IsNullOrEmpty(advice.Decision.Reason));
        var replacement = Assert.IsType<TypoCorrectionReplacement>(advice.Replacement);
        Assert.Equal(14, replacement.DeletingUtf16Count);
        Assert.Equal("subordinate ", replacement.ReplacementText);
    }

    [Fact]
    public void NeuralEnglishTypoAppliesAutomaticallyAfterBareSpace()
    {
        var advisor = new CorrectionAdvisor(SymSpell(), fixture.Engine, new SpellingLanguageResolver());
        var advice = advisor.Advise(
            "usbortiidnate ", ["en"], Automatic, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.ApplyCorrection, advice.Decision.Action);
        Assert.Equal("subordinate", advice.Decision.CorrectedWord);
        Assert.Equal("subordinate ", advice.Replacement!.Value.ReplacementText);
    }

    [Fact]
    public void NeuralHebrewTypoIsFixedWhenHebrewIsEnabled()
    {
        var advisor = new CorrectionAdvisor(SymSpell(), fixture.Engine, new SpellingLanguageResolver());
        var advice = advisor.Advise("מחצחיק ", ["he"], Automatic, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.ApplyCorrection, advice.Decision.Action);
        Assert.Equal("מחצחיק", advice.Decision.Word);
        Assert.Equal("מצחיק", advice.Decision.CorrectedWord);
        Assert.Equal("מצחיק ", advice.Replacement!.Value.ReplacementText);
        Assert.Equal("ml", advice.Decision.Kind);
    }

    [Fact]
    public void NeuralEngineIsAuthorityAndKeepsRealWordsWithoutConsultingSymSpell()
    {
        var advisor = new CorrectionAdvisor(SymSpell(), fixture.Engine, new SpellingLanguageResolver());
        // SymSpell's tiny dictionary does not know "subordinate", but once retype is ready its Keep
        // is final and the word is not rewritten.
        var advice = advisor.Advise("subordinate ", ["en"], Offer, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.Proceed, advice.Decision.Action);
        Assert.Null(advice.Replacement);
        var typed = advisor.Advise("hello ", ["en"], Offer, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.Proceed, typed.Decision.Action);
    }

    [Fact]
    public void GuardsKeepTitleCaseAndDottedTokensUntouched()
    {
        var advisor = new CorrectionAdvisor(SymSpell(), fixture.Engine, new SpellingLanguageResolver());
        foreach (string text in new[] { "Usbortiidnate ", "USBORTIIDNATE ", "usbortiidnate.py ", "Enconmiscs " })
        {
            var advice = advisor.Advise(text, ["en"], Offer, CorrectionSettings.Default);
            Assert.Equal(CorrectionAction.Proceed, advice.Decision.Action);
        }
    }

    [Fact]
    public void NeuralDisabledFallsBackToSymSpell()
    {
        var advisor = new CorrectionAdvisor(SymSpell(), fixture.Engine, new SpellingLanguageResolver());
        var settings = CorrectionSettings.Default with { NeuralCorrections = false };
        var advice = advisor.Advise("teh ", ["en"], Offer, settings);
        Assert.Equal(CorrectionAction.OfferCorrection, advice.Decision.Action);
        Assert.Equal("the", advice.Decision.CorrectedWord);
        Assert.Equal("symspell", advice.Decision.Kind);
    }

    [Fact]
    public void ColdNeuralModelsFallBackToSymSpell()
    {
        var cold = new RetypeCorrectionEngine(Fixtures.ResourcesDirectory);
        var advisor = new CorrectionAdvisor(SymSpell(), cold, new SpellingLanguageResolver());
        var advice = advisor.Advise("teh ", ["en"], Offer, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.OfferCorrection, advice.Decision.Action);
        Assert.Equal("the", advice.Decision.CorrectedWord);
        Assert.Equal("symspell", advice.Decision.Kind);
    }

    [Fact]
    public void OtherLanguagesUseSymSpell()
    {
        var sym = SymSpell((SpellingDictionaryLanguage.German, "das 1000\nhaus 900\n"));
        var advisor = new CorrectionAdvisor(sym, fixture.Engine, new SpellingLanguageResolver());
        var advice = advisor.Advise("dass ", ["de"], Offer, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.OfferCorrection, advice.Decision.Action);
        Assert.Equal("das", advice.Decision.CorrectedWord);
        Assert.Equal("symspell", advice.Decision.Kind);
    }

    [Fact]
    public void PunctuationDelimiterOffersInsteadOfAutoFixingAndSuppressesWhenOffersAreOff()
    {
        var advisor = new CorrectionAdvisor(SymSpell(), fixture.Engine, new SpellingLanguageResolver());
        var offer = advisor.Advise("usbortiidnate, ", ["en"], Automatic, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.OfferCorrection, offer.Decision.Action);
        Assert.Equal("subordinate, ", offer.Replacement!.Value.ReplacementText);

        var suppressed = advisor.Advise("usbortiidnate, ", ["en"], AutoNoOffer, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.Suppress, suppressed.Decision.Action);
        Assert.Null(suppressed.Replacement);
    }

    [Fact]
    public void GateSwitchesOffWhenSuppressCompletionsIsOff()
    {
        var advisor = new CorrectionAdvisor(SymSpell(), fixture.Engine, new SpellingLanguageResolver());
        var settings = new TypoGateSettings(
            SuppressCompletionsOnTypo: false, OfferTypoCorrections: true, AutomaticallyFixTypos: true);
        var advice = advisor.Advise("usbortiidnate ", ["en"], settings, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.Proceed, advice.Decision.Action);
    }

    [Fact]
    public void NoCommittedWordOrNoLanguagesProceeds()
    {
        var advisor = new CorrectionAdvisor(SymSpell(), fixture.Engine, new SpellingLanguageResolver());
        Assert.Equal(CorrectionAction.Proceed,
            advisor.Advise("usbortiidnate", ["en"], Offer, CorrectionSettings.Default).Decision.Action);
        Assert.Equal(CorrectionAction.Proceed,
            advisor.Advise("usbortiidnate ", [], Offer, CorrectionSettings.Default).Decision.Action);
        Assert.Equal(CorrectionAction.Proceed,
            advisor.Advise("", ["en"], Offer, CorrectionSettings.Default).Decision.Action);
    }
}
