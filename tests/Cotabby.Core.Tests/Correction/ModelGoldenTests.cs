using System.Security.Cryptography;
using System.Text.Json;
using Cotabby.Core.Correction.Models;

namespace Cotabby.Core.Tests.Correction;

public class ModelGoldenTests
{
    private static CharacterGruModel LoadCharLm(string lang) =>
        CharacterGruModel.Load(CBinReader.Open(Path.Combine(Fixtures.ResourcesDirectory, lang, "char_lm.cbin")));

    private static TypoMlpModel LoadMlp(string lang) =>
        TypoMlpModel.Load(CBinReader.Open(Path.Combine(Fixtures.ResourcesDirectory, lang, "typo_mlp.cbin")));

    private static ContextGruLanguageModel LoadContext(string lang) =>
        ContextGruLanguageModel.Load(
            CBinReader.Open(Path.Combine(Fixtures.ResourcesDirectory, lang, "ctx_lm.cbin")), lang);

    [Fact]
    public void ResourcesManifestMatchesFilesAndNoticeExists()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures.ResourcesDirectory, "manifest.json")));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("CBin v1", root.GetProperty("format").GetString());
        Assert.Equal("5f7fb01f5a3bfd71617de9431a0086f942007765", root.GetProperty("retypeCommit").GetString());
        var files = root.GetProperty("files").EnumerateArray().ToList();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            string relative = file.GetProperty("path").GetString()!;
            string path = Path.Combine(Fixtures.ResourcesDirectory, relative);
            Assert.True(File.Exists(path), $"Missing correction resource {relative}");
            var info = new FileInfo(path);
            Assert.Equal(file.GetProperty("bytes").GetInt64(), info.Length);
            using var stream = File.OpenRead(path);
            string hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            Assert.Equal(file.GetProperty("sha256").GetString(), hash);
        }
        var notice = File.ReadAllText(Path.Combine(Fixtures.ResourcesDirectory, "NOTICE.md"));
        Assert.Contains("MIT License", notice);
        Assert.Contains("wordfreq", notice, StringComparison.OrdinalIgnoreCase);
        foreach (string lang in new[] { "en", "he" })
        {
            foreach (string name in new[] { "char_lm.cbin", "typo_mlp.cbin", "ctx_lm.cbin", "wordfreq.cbin.gz" })
            {
                Assert.True(File.Exists(Path.Combine(Fixtures.ResourcesDirectory, lang, name)), $"{lang}/{name} missing");
            }
        }
    }

    [Fact]
    public void CharacterGruMatchesPythonGoldenVectors()
    {
        var models = new Dictionary<string, CharacterGruModel>
        {
            ["en"] = LoadCharLm("en"),
            ["he"] = LoadCharLm("he"),
        };
        var vectors = Fixtures.Load("char_gru_vectors.json");
        int checkedCount = 0;
        foreach (var entry in vectors.EnumerateArray())
        {
            string lang = entry.GetProperty("lang").GetString()!;
            string text = entry.GetProperty("text").GetString()!;
            var lm = models[lang];
            Fixtures.AssertClose(entry.GetProperty("mean").GetDouble(), lm.MeanLogProb(text), 1e-4, 2e-4);
            Fixtures.AssertClose(entry.GetProperty("prefix").GetDouble(), lm.PrefixMeanLogProb(text), 1e-4, 2e-4);
            checkedCount++;
        }
        Assert.True(checkedCount >= 80);
        // A second call must hit the cache and return the identical value.
        Assert.Equal(models["en"].MeanLogProb("hello"), models["en"].MeanLogProb("hello"));
    }

    [Fact]
    public void BpeTokenizerMatchesPythonGoldenVectors()
    {
        var vectors = Fixtures.Load("bpe_vectors.json");
        var tokenizers = new Dictionary<string, BpeTokenizer>();
        foreach (string lang in new[] { "en", "he" })
        {
            tokenizers[lang] = BpeTokenizer.Load(
                CBinReader.Open(Path.Combine(Fixtures.ResourcesDirectory, lang, "ctx_lm.cbin")));
        }
        foreach (var entry in vectors.EnumerateArray())
        {
            string lang = entry.GetProperty("lang").GetString()!;
            var words = entry.GetProperty("words").EnumerateArray().Select(e => e.GetString()!).ToList();
            var ids = entry.GetProperty("ids").EnumerateArray().Select(e => e.GetInt32()).ToList();
            var bpe = tokenizers[lang];
            Assert.Equal(ids, bpe.EncodeWords(words).ToList());
            var perWord = entry.GetProperty("per_word").EnumerateArray().ToList();
            for (int i = 0; i < words.Count; i++)
            {
                var expected = perWord[i].EnumerateArray().Select(e => e.GetInt32()).ToList();
                Assert.Equal(expected, bpe.EncodeWord(words[i]).ToList());
            }
        }
    }

    [Fact]
    public void ContextGruMatchesPythonGoldenVectors()
    {
        var models = new Dictionary<string, ContextGruLanguageModel>
        {
            ["en"] = LoadContext("en"),
            ["he"] = LoadContext("he"),
        };
        var vectors = Fixtures.Load("context_gru_vectors.json");
        int cases = 0;
        foreach (var entry in vectors.EnumerateArray())
        {
            string lang = entry.GetProperty("lang").GetString()!;
            var prev = entry.GetProperty("prev_words").EnumerateArray().Select(e => e.GetString()!).ToList();
            var cands = entry.GetProperty("candidates").EnumerateArray().Select(e => e.GetString()!).ToList();
            var next = entry.GetProperty("next_words").EnumerateArray().Select(e => e.GetString()!).ToList();
            var expected = entry.GetProperty("scores").EnumerateArray().Select(e => e.GetDouble()).ToList();
            var actual = models[lang].ScoreCandidates(prev, cands, next);
            Assert.Equal(expected.Count, actual.Length);
            for (int i = 0; i < expected.Count; i++)
            {
                Fixtures.AssertClose(expected[i], actual[i], 2e-4, 2e-3);
            }
            cases++;
        }
        Assert.True(cases >= 20);
    }

    [Fact]
    public void TypoMlpMatchesPythonGoldenVectors()
    {
        var models = new Dictionary<string, TypoMlpModel>
        {
            ["en"] = LoadMlp("en"),
            ["he"] = LoadMlp("he"),
        };
        var vectors = Fixtures.Load("typo_mlp_vectors.json");
        foreach (var entry in vectors.EnumerateArray())
        {
            string lang = entry.GetProperty("lang").GetString()!;
            float[] features = entry.GetProperty("features").EnumerateArray().Select(e => e.GetSingle()).ToArray();
            Assert.Equal(TypoMlpModel.FeatureDim, features.Length);
            var mlp = models[lang];
            Fixtures.AssertClose(entry.GetProperty("logit").GetDouble(), mlp.PredictLogit(features), 1e-4, 1e-4);
            Fixtures.AssertClose(entry.GetProperty("prob").GetDouble(), mlp.PredictProbability(features), 1e-4, 1e-4);
        }
    }

    [Fact]
    public async Task ModelSetLoadsLanguagesLazilyInBackground()
    {
        var set = new CorrectionModelSet(Fixtures.ResourcesDirectory);
        Assert.False(set.IsReady("us"));
        Assert.Null(set.TryGet("us"));
        set.Start();
        await set.StartAsync();
        Assert.True(set.IsReady("us"));
        Assert.True(set.IsReady("il"));
        var us = set.TryGet("us");
        Assert.NotNull(us);
        Assert.Equal("en", us!.Language);
        Assert.Equal(125, us.CharLm.VocabSize);
        Assert.Equal("he", set.TryGet("il")!.Language);
        Assert.True(us.TypoMlp.Threshold > 0.9f);
        Assert.Null(set.GetFailure("us"));
    }

    [Fact]
    public void CbinReaderRejectsCorruptFiles()
    {
        string path = Path.Combine(Fixtures.ResourcesDirectory, "en", "char_lm.cbin");
        byte[] bytes = File.ReadAllBytes(path);
        bytes[0] = (byte)'X';
        Assert.Throws<InvalidDataException>(() => CBinReader.Open(bytes));
        using var reader = CBinReader.Open(path);
        Assert.Throws<InvalidDataException>(() => reader.ReadFloat32("emb", 999, 999));
        Assert.Throws<InvalidDataException>(() => reader.ReadFloat32("missing"));
        Assert.True(reader.HasSection("vocab"));
    }
}
