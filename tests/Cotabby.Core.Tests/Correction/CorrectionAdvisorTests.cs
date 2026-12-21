using Cotabby.Core.Correction;
using Cotabby.Core.Spelling;

namespace Cotabby.Core.Tests.Correction;

public class CorrectionAdvisorTests(CorrectionEngineFixture fixture) : IClassFixture<CorrectionEngineFixture>
{
    private static readonly TypoGateSettings Offer = new(true, true, false);
    private static readonly TypoGateSettings Automatic = new(true, true, true);
    private static readonly TypoGateSettings AutoNoOffer = new(true, false, true);

    [Fact]
    public void NeuralEnglishTypoOffersAndPlansReplacement()
    {
        var advisor = new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver());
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
        var advisor = new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver());
        var advice = advisor.Advise(
            "usbortiidnate ", ["en"], Automatic, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.ApplyCorrection, advice.Decision.Action);
        Assert.Equal("subordinate", advice.Decision.CorrectedWord);
        Assert.Equal("subordinate ", advice.Replacement!.Value.ReplacementText);
    }

    [Fact]
    public void NeuralHebrewTypoIsFixedEvenWhenNotInDictionaryList()
    {
        var advisor = new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver());
        var advice = advisor.Advise("מחצחיק ", [], Automatic, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.ApplyCorrection, advice.Decision.Action);
        Assert.Equal("מחצחיק", advice.Decision.Word);
        Assert.Equal("מצחיק", advice.Decision.CorrectedWord);
        Assert.Equal("מצחיק ", advice.Replacement!.Value.ReplacementText);
        Assert.Equal("ml", advice.Decision.Kind);
    }

    [Fact]
    public void DeterministicEnglishTypoAppliesWithNeuralEngine()
    {
        var advisor = new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver());
        var advice = advisor.Advise(
            "I think this is wrold ", ["en", "he"], Automatic, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.ApplyCorrection, advice.Decision.Action);
        Assert.Equal("wrold", advice.Decision.Word);
        Assert.Equal("world", advice.Decision.CorrectedWord);
        Assert.Equal("world ", advice.Replacement!.Value.ReplacementText);
    }

    [Fact]
    public void NeuralEngineIsSoleAuthorityAndKeepsRealWords()
    {
        var advisor = new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver());
        var advice = advisor.Advise("subordinate ", ["en"], Offer, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.Proceed, advice.Decision.Action);
        Assert.Null(advice.Replacement);
        var typed = advisor.Advise("hello ", ["en"], Offer, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.Proceed, typed.Decision.Action);
    }

    [Fact]
    public void GuardsKeepTitleCaseAndDottedTokensUntouched()
    {
        var advisor = new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver());
        foreach (string text in new[] { "Usbortiidnate ", "USBORTIIDNATE ", "usbortiidnate.py ", "Enconmiscs " })
        {
            var advice = advisor.Advise(text, ["en"], Offer, CorrectionSettings.Default);
            Assert.Equal(CorrectionAction.Proceed, advice.Decision.Action);
        }
    }

    [Fact]
    public void NeuralDisabledFlagStillUsesNeuralEngineWithoutSymSpellFallback()
    {
        var advisor = new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver());
        var settings = CorrectionSettings.Default with { NeuralCorrections = false };
        var advice = advisor.Advise("usbortiidnate ", ["en"], Offer, settings);
        Assert.Equal(CorrectionAction.OfferCorrection, advice.Decision.Action);
        Assert.Equal("subordinate", advice.Decision.CorrectedWord);
        Assert.Equal("ml", advice.Decision.Kind);
    }

    [Fact]
    public void ColdNeuralModelsProceedWithoutSymSpellFallback()
    {
        var cold = new RetypeCorrectionEngine(Fixtures.ResourcesDirectory);
        var advisor = new CorrectionAdvisor(cold, new SpellingLanguageResolver());
        var advice = advisor.Advise("teh ", ["en"], Offer, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.Proceed, advice.Decision.Action);
        Assert.Null(advice.Replacement);
    }

    [Fact]
    public void OtherLanguagesProceedWithoutSymSpellFallback()
    {
        var advisor = new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver());
        var advice = advisor.Advise("dass ", ["de"], Offer, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.Proceed, advice.Decision.Action);
        Assert.Null(advice.Replacement);
    }

    [Fact]
    public void PunctuationDelimiterOffersInsteadOfAutoFixingAndSuppressesWhenOffersAreOff()
    {
        var advisor = new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver());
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
        var advisor = new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver());
        var settings = new TypoGateSettings(
            SuppressCompletionsOnTypo: false, OfferTypoCorrections: true, AutomaticallyFixTypos: true);
        var advice = advisor.Advise("usbortiidnate ", ["en"], settings, CorrectionSettings.Default);
        Assert.Equal(CorrectionAction.Proceed, advice.Decision.Action);
    }

    [Fact]
    public void NoCommittedWordProceeds()
    {
        var advisor = new CorrectionAdvisor(fixture.Engine, new SpellingLanguageResolver());
        Assert.Equal(CorrectionAction.Proceed,
            advisor.Advise("usbortiidnate", ["en"], Offer, CorrectionSettings.Default).Decision.Action);
        Assert.Equal(CorrectionAction.Proceed,
            advisor.Advise("", ["en"], Offer, CorrectionSettings.Default).Decision.Action);
    }
}
