using System.Globalization;
using System.Text.Json;
using Cotabby.Core.Correction;
using Cotabby.Core.Correction.Engine;

namespace Cotabby.Core.Tests.Correction;

public sealed class CorrectionEngineFixture : IDisposable
{
    public RetypeCorrectionEngine Engine { get; }

    public CorrectionEngineFixture()
    {
        Engine = new RetypeCorrectionEngine(Fixtures.ResourcesDirectory);
        Engine.Start();
        Engine.StartAsync().GetAwaiter().GetResult();
        Assert.True(Engine.IsReady("us"), "us engine failed: " + Engine.GetFailure("us"));
        Assert.True(Engine.IsReady("il"), "il engine failed: " + Engine.GetFailure("il"));
    }

    public void Dispose()
    {
    }
}

public class EngineParityTests(CorrectionEngineFixture fixture) : IClassFixture<CorrectionEngineFixture>
{
    private readonly RetypeCorrectionEngine _engine = fixture.Engine;

    private static void AssertAlign(AlignResult expected, AlignResult actual)
    {
        Fixtures.AssertClose(expected.Cost, actual.Cost, 1e-9, 1e-9);
        Assert.Equal(expected.DlOps, actual.DlOps);
        Assert.Equal(expected.SubAdj, actual.SubAdj);
        Assert.Equal(expected.SubFar, actual.SubFar);
        Assert.Equal(expected.InsDblAdj, actual.InsDblAdj);
        Assert.Equal(expected.InsAdj, actual.InsAdj);
        Assert.Equal(expected.InsEcho, actual.InsEcho);
        Assert.Equal(expected.InsFar, actual.InsFar);
        Assert.Equal(expected.DelCnt, actual.DelCnt);
        Assert.Equal(expected.DelDbl, actual.DelDbl);
        Assert.Equal(expected.SwapXhand, actual.SwapXhand);
        Assert.Equal(expected.SwapShand, actual.SwapShand);
        Assert.Equal(expected.Rot3Cnt, actual.Rot3Cnt);
        Assert.Equal(expected.SofitCnt, actual.SofitCnt);
    }

    private static AlignResult ReadAlign(JsonElement e) => new(
        e.GetProperty("cost").GetDouble(),
        e.GetProperty("dl_ops").GetInt32(),
        e.GetProperty("sub_adj").GetInt32(),
        e.GetProperty("sub_far").GetInt32(),
        e.GetProperty("ins_dbl_adj").GetInt32(),
        e.GetProperty("ins_adj").GetInt32(),
        e.GetProperty("ins_echo").GetInt32(),
        e.GetProperty("ins_far").GetInt32(),
        e.GetProperty("del_cnt").GetInt32(),
        e.GetProperty("del_dbl").GetInt32(),
        e.GetProperty("swap_xhand").GetInt32(),
        e.GetProperty("swap_shand").GetInt32(),
        e.GetProperty("rot3_cnt").GetInt32(),
        e.GetProperty("sofit_cnt").GetInt32());

    [Fact]
    public void KeyboardAlignerMatchesPythonGoldenVectors()
    {
        var vectors = Fixtures.Load("aligner_vectors.json");
        int count = 0;
        foreach (var entry in vectors.EnumerateArray())
        {
            string typed = entry.GetProperty("typed").GetString()!;
            string target = entry.GetProperty("target").GetString()!;
            string layout = entry.GetProperty("layout").GetString()!;
            AssertAlign(ReadAlign(entry.GetProperty("result")), KeyboardAligner.Align(typed, target, layout));
            count++;
        }
        Assert.True(count >= 40);
    }

    [Fact]
    public void KeyboardAlignerKnownCostsMatchRetypeTests()
    {
        var xh = KeyboardAligner.Align("pxiel", "pixel", "us");
        Assert.Equal(1, xh.SwapXhand);
        Fixtures.AssertClose(0.42, xh.Cost, 1e-9, 1e-9);

        var he = KeyboardAligner.Align("מחצחיק", "מצחיק", "il");
        Assert.Equal(1, he.InsDblAdj);
        Fixtures.AssertClose(0.38, he.Cost, 1e-9, 1e-9);

        var rot = KeyboardAligner.Align("emila", "email", "us");
        Assert.Equal(1, rot.Rot3Cnt);
        Fixtures.AssertClose(0.92, rot.Cost, 1e-9, 1e-9);

        var swap = KeyboardAligner.Align("עכישדו", "עכשיו", "il");
        Assert.Equal(2, swap.DlOps);
        Assert.Equal(1, swap.SwapXhand);
        Assert.Equal(1, swap.InsAdj);
        Assert.Equal(0, swap.InsFar);
        Assert.True(swap.Cost <= 1.05);

        var echo = KeyboardAligner.Align("מבאמת", "באמת", "il");
        Assert.Equal(1, echo.DlOps);
        Assert.Equal(1, echo.InsEcho);
        Fixtures.AssertClose(0.68, echo.Cost, 1e-9, 1e-9);

        var doubleEcho = KeyboardAligner.Align("nelines", "lines", "us");
        Assert.True(doubleEcho.InsFar > 0);
    }

    [Fact]
    public void SkipBigramIndexMatchesPythonGoldenVectors()
    {
        var vectors = Fixtures.Load("skip_bigram_vectors.json");
        int count = 0;
        foreach (var entry in vectors.EnumerateArray())
        {
            string layout = entry.GetProperty("layout").GetString()!;
            string typed = entry.GetProperty("typed").GetString()!;
            int topK = entry.GetProperty("top_k").GetInt32();
            var expected = entry.GetProperty("candidates").EnumerateArray()
                .Select(c => (Word: c[0].GetString()!, Zipf: c[1].GetDouble(), Score: c[2].GetDouble())).ToList();
            var pool = new Dictionary<string, (double Zipf, double Score)>(StringComparer.Ordinal);
            foreach (var c in entry.GetProperty("pool").EnumerateArray())
            {
                pool[c[0].GetString()!] = (c[1].GetDouble(), c[2].GetDouble());
            }
            var actual = _engine.TryGetEngine(layout)!.Index.Retrieve(typed, topK);
            Assert.Equal(expected.Count, actual.Count);
            if (expected.Count > 0) Assert.Equal(expected[0].Word, actual[0].Word);
            // Python's argpartition does not define an order among candidates with identical
            // float32 scores, so a differing candidate is accepted only when its rank score ties.
            for (int i = 0; i < expected.Count; i++)
            {
                string actualWord = actual[i].Word;
                Assert.True(pool.TryGetValue(actualWord, out var actualInfo), $"unexpected candidate {actualWord}");
                Fixtures.AssertClose(pool[expected[i].Word].Zipf, actualInfo.Zipf, 1e-12, 1e-12);
                if (expected[i].Word != actualWord)
                {
                    Fixtures.AssertClose(pool[expected[i].Word].Score, actualInfo.Score, 1e-6, 1e-6);
                }
            }
            count++;
        }
        Assert.True(count >= 40);
        var vene = _engine.TryGetEngine("us")!.Index.Retrieve("vene", 14).Select(x => x.Word);
        Assert.Contains("even", vene);
    }

    [Fact]
    public void TypoEngineMatchesPythonGoldenVectors()
    {
        var vectors = Fixtures.Load("typo_engine_vectors.json");
        int positives = 0, negatives = 0;
        foreach (var entry in vectors.EnumerateArray())
        {
            string layout = entry.GetProperty("layout").GetString()!;
            string typed = entry.GetProperty("typed").GetString()!;
            bool isProperPrefix = entry.GetProperty("is_proper_prefix").GetBoolean();
            double otherZipf = entry.GetProperty("other_layout_zipf").GetDouble();
            var engine = _engine.TryGetEngine(layout)!;
            var expected = entry.GetProperty("expected");
            var actual = engine.Suggest(typed, null, isProperPrefix, otherZipf);
            if (expected.ValueKind == JsonValueKind.Null)
            {
                Assert.True(actual is null, $"{layout} {typed} should abstain but fixed to {actual?.Target}");
                negatives++;
                continue;
            }
            Assert.True(actual is not null, $"{layout} {typed} expected {expected.GetProperty("target").GetString()} but abstained");
            Assert.Equal(expected.GetProperty("target").GetString(), actual!.Target);
            Fixtures.AssertClose(expected.GetProperty("target_zipf").GetDouble(), actual.TargetZipf, 1e-9, 1e-9);
            Fixtures.AssertClose(expected.GetProperty("prob").GetDouble(), actual.Prob, 1e-4, 1e-4);
            Assert.Equal(expected.GetProperty("runner_up").GetString(), actual.RunnerUp);
            Fixtures.AssertClose(expected.GetProperty("runner_up_zipf").GetDouble(), actual.RunnerUpZipf, 1e-9, 1e-9);
            AssertAlign(ReadAlign(expected.GetProperty("align")), actual.Align);
            var expectedCands = expected.GetProperty("candidates").EnumerateArray().ToList();
            Assert.Equal(expectedCands.Count, actual.Candidates.Count);
            for (int i = 0; i < expectedCands.Count; i++)
            {
                Assert.Equal(expectedCands[i][0].GetString(), actual.Candidates[i].Word);
                Fixtures.AssertClose(expectedCands[i][1].GetDouble(), actual.Candidates[i].Zipf, 1e-9, 1e-9);
            }
            positives++;
        }
        Assert.True(positives >= 20);
        Assert.True(negatives >= 80);
    }

    [Fact]
    public void EngineFixesKnownEnglishAndHebrewTypos()
    {
        var en = _engine.TryGetEngine("us")!;
        var he = _engine.TryGetEngine("il")!;
        foreach (var (typed, expected) in new[]
        {
            ("usbortiidnate", "subordinate"), ("unfortuante", "unfortunate"),
            ("comprehesnive", "comprehensive"), ("enconmiscs", "economics"),
            ("epxerienmt", "experiment"), ("menaingulf", "meaningful"),
            ("usnderstsand", "understand"), ("retnetion", "retention"),
        })
        {
            Assert.Equal(expected, en.Suggest(typed)?.Target);
        }
        foreach (var (typed, expected) in new[]
        {
            ("מחצחיק", "מצחיק"), ("אופטעימיזציה", "אופטימיזציה"),
        })
        {
            Assert.Equal(expected, he.Suggest(typed)?.Target);
        }
        foreach (string safe in new[]
        {
            "subordinate", "economics", "wrier", "ctime", "fstat", "fclose", "fgets",
            "epoll", "ebook", "iphone", "justadded", "untested", "duckdb", "instantdb",
            "dmoe", "tewx", "emila",
        })
        {
            Assert.Null(en.Suggest(safe));
        }
        foreach (string safe in new[] { "מצחיק", "אופטימיזציה", "כוחלכם", "והתפקיד", "שלומך" })
        {
            Assert.Null(he.Suggest(safe));
        }
    }

    [Fact]
    public void WordDecisionsMatchRetypeDecisionCorpus()
    {
        var vectors = Fixtures.Load("decision_vectors.json");
        int fixes = 0, keeps = 0;
        foreach (var entry in vectors.EnumerateArray())
        {
            string layout = entry.GetProperty("layout").GetString()!;
            string word = entry.GetProperty("word").GetString()!;
            var expected = entry.GetProperty("expected");
            var decision = _engine.Decisions.DecideWord(layout, word);
            if (expected.ValueKind == JsonValueKind.Null)
            {
                Assert.True(decision is WordDecision.Keep,
                    $"{layout} {word} expected Keep but got {decision}");
                keeps++;
            }
            else
            {
                var fix = Assert.IsType<WordDecision.TypoFix>(decision);
                Assert.Equal(expected.GetProperty("to_text").GetString(), fix.ToText);
                Assert.Equal(word, fix.FromText);
                Assert.Equal(layout, fix.Layout);
                Assert.False(string.IsNullOrEmpty(fix.Reason));
                Fixtures.AssertClose(expected.GetProperty("to_zipf").GetDouble(), fix.Zipf, 1e-4, 1e-4);
                fixes++;
            }
        }
        Assert.True(fixes >= 10, $"expected at least 10 decisions, got {fixes}");
        Assert.True(keeps >= 50);
    }

    [Fact]
    public void ZeroFalsePositiveSweepsStayUntouched()
    {
        var words = Fixtures.Load("zero_fp_words.json");
        int checkedCount = 0;
        foreach (var category in words.EnumerateObject())
        {
            string layout = category.Name.StartsWith("he_", StringComparison.Ordinal) ? "il" : "us";
            var engine = _engine.TryGetEngine(layout)!;
            foreach (var item in category.Value.EnumerateArray())
            {
                string word = item.GetString()!;
                // The sweeps are generated from the neural Suggest gate, which must abstain on
                // every attested word and identifier. The deterministic typo stages are validated
                // separately by their own tests and by the decision corpus.
                var prediction = engine.Suggest(word, isProperPrefix: engine.Lexicon.IsCommonPrefix(word));
                Assert.True(prediction is null,
                    $"Zero-FP sweep [{category.Name}] changed {word}: {prediction?.Target}");
                checkedCount++;
            }
        }
        Assert.True(checkedCount >= 1000, $"checked only {checkedCount} words");
    }

    [Fact]
    public void DeterministicStagesLeaveAttestedWordsAlone()
    {
        var words = Fixtures.Load("zero_fp_words.json");
        int checkedCount = 0;
        foreach (var category in words.EnumerateObject())
        {
            // The identifier list deliberately holds typo-shaped tokens such as "tset".
            if (category.Name == "identifiers") continue;
            string layout = category.Name.StartsWith("he_", StringComparison.Ordinal) ? "il" : "us";
            foreach (var item in category.Value.EnumerateArray())
            {
                string word = item.GetString()!;
                var decision = _engine.Decisions.DecideWord(layout, word);
                Assert.True(decision is WordDecision.Keep,
                    $"Deterministic sweep [{category.Name}] changed {word}: {decision}");
                checkedCount++;
            }
        }
        Assert.True(checkedCount >= 800, $"checked only {checkedCount} words");
    }

    [Fact]
    public void WordDecisionPreservesOuterPunctuationAndGuards()
    {
        // Guarded shapes never change.
        foreach (string safe in new[]
        {
            "Usbortiidnate", "USBORTIIDNATE", "usbortiidnate.py", "Enconmiscs",
            "getElementById", "user@example.com", "https://example.com/usbortiidnate",
            "1234", "v2", "foo_bar", "https://x.y", "e", "i", "a", "the",
        })
        {
            Assert.IsType<WordDecision.Keep>(_engine.Decisions.DecideWord("us", safe));
        }
        var fix = Assert.IsType<WordDecision.TypoFix>(
            _engine.Decisions.DecideWord("us", "(usbortiidnate)"));
        Assert.Equal("(subordinate)", fix.ToText);
        Assert.NotEmpty(fix.Keys);
        var fixBang = Assert.IsType<WordDecision.TypoFix>(
            _engine.Decisions.DecideWord("us", "usbortiidnate!"));
        Assert.Equal("subordinate!", fixBang.ToText);
    }

    [Fact]
    public void WordDecisionEngineIsColdSafeBeforeModelsLoad()
    {
        var cold = new WordDecisionEngine(_ => null, _ => null);
        Assert.IsType<WordDecision.Keep>(cold.DecideWord("us", "usbortiidnate"));
        var engine = new RetypeCorrectionEngine(Fixtures.ResourcesDirectory);
        Assert.False(engine.IsReady("us"));
        Assert.False(engine.IsReady("il"));
        Assert.Null(engine.TryGetEngine("us"));
    }
}
