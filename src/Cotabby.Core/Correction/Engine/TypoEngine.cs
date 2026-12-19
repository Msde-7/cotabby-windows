using Cotabby.Core.Correction.Data;
using Cotabby.Core.Correction.Models;

namespace Cotabby.Core.Correction.Engine;

/// <summary>One ranked typo candidate with its frequency and alignment breakdown.</summary>
public readonly record struct TypoCandidate(string Word, double Zipf, AlignResult Align);

/// <summary>The top candidate for a typo word and the calibrated probability that fixing it is safe.</summary>
public sealed record TypoPrediction(
    string Target,
    double TargetZipf,
    double Prob,
    AlignResult Align,
    string? RunnerUp,
    double RunnerUpZipf,
    AlignResult? RunnerUpAlign,
    IReadOnlyList<TypoCandidate> Candidates);

/// <summary>
/// Pure C# port of retype's <c>NoisyChannelTypoEngine</c>: skip-bigram retrieval, physical
/// keyboard alignment, CharGRU + wordfreq lexical features, and the calibrated typo MLP with
/// retype's zero-false-positive abstention gates.
/// </summary>
public sealed class TypoEngine
{
    private readonly string _layout;
    private readonly string _lang;
    private readonly CharacterGruModel _charLm;
    private readonly TypoMlpModel? _scorer;
    private readonly FrequencyLexicon _lexicon;
    private SkipBigramIndex? _index;

    public TypoEngine(
        string layout, CharacterGruModel charLm, TypoMlpModel? scorer, FrequencyLexicon lexicon,
        SkipBigramIndex? index = null)
    {
        if (layout is not ("us" or "il")) throw new ArgumentException($"Unsupported layout '{layout}'.", nameof(layout));
        _layout = layout;
        _lang = layout == "us" ? "en" : "he";
        _charLm = charLm;
        _scorer = scorer;
        _lexicon = lexicon;
        _index = index;
    }

    public string Layout => _layout;

    public string Language => _lang;

    public CharacterGruModel CharLm => _charLm;

    public TypoMlpModel? Scorer => _scorer;

    public FrequencyLexicon Lexicon => _lexicon;

    public SkipBigramIndex Index => _index ??= new SkipBigramIndex(_lexicon, _layout);

    /// <summary>Retrieves and keyboard-aligns the top candidates for typed, ranked by zipf/cost score.</summary>
    public List<TypoCandidate> RetrieveAndAlign(string typed, int topK = 16)
    {
        var cands = Index.Retrieve(typed, topK);
        if (cands.Count == 0) return [];
        var aligned = new List<(double Score, int Order, TypoCandidate Candidate)>(cands.Count);
        for (int i = 0; i < cands.Count; i++)
        {
            var (word, zipf) = cands[i];
            var align = KeyboardAligner.Align(typed, word, _layout);
            aligned.Add((KeyboardAligner.RankScore(zipf, align), i, new TypoCandidate(word, zipf, align)));
        }
        return aligned
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Order)
            .Select(x => x.Candidate)
            .ToList();
    }

    /// <summary>Evaluates typed and returns the top candidate with its calibrated probability.</summary>
    public TypoPrediction? Predict(string typed, double? curZipf = null, int topK = 16)
    {
        if (_scorer is null || typed.Length < 4) return null;
        double currentZipf = curZipf ?? _lexicon.SingleTokenZipf(typed);
        var ranked = RetrieveAndAlign(typed, topK);
        if (ranked.Count == 0) return null;
        var top = ranked[0];
        string c1 = top.Word;
        double z1 = top.Zipf;
        var al1 = top.Align;

        var competitors = new List<TypoCandidate>(ranked.Count - 1);
        for (int i = 1; i < ranked.Count; i++)
        {
            var cand = ranked[i];
            if (_layout == "us" && al1.Cost < cand.Align.Cost
                && TypoFeatureExtractor.IsUsUkSpellingTwin(c1, cand.Word))
            {
                continue;
            }
            competitors.Add(cand);
        }
        TypoCandidate? second = competitors.Count > 0 ? competitors[0] : null;
        string? c2 = second?.Word;
        double z2 = second?.Zipf ?? 0.0;
        AlignResult? al2 = second?.Align;
        int closeCands = 0;
        foreach (var cand in competitors)
        {
            if (cand.Align.Cost <= al1.Cost + 0.75) closeCands++;
        }

        float[] feats = TypoFeatureExtractor.Extract(
            typed, _layout, c1, z1, al1, c2, z2, al2, closeCands, currentZipf, _charLm, Index.WordToZipf);
        double prob = _scorer.PredictProbability(feats);
        var candidates = new List<TypoCandidate>(Math.Min(6, ranked.Count));
        for (int i = 0; i < Math.Min(6, ranked.Count); i++) candidates.Add(ranked[i]);
        return new TypoPrediction(c1, z1, prob, al1, c2, z2, al2, candidates);
    }

    /// <summary>
    /// Zero-false-positive gated suggestion combining retype's deterministic safety invariants
    /// with the calibrated typo MLP. Returns null when the word must be left alone.
    /// </summary>
    public TypoPrediction? Suggest(
        string typed, double? curZipf = null, bool isProperPrefix = false, double otherLayoutZipf = 0.0)
    {
        if (_scorer is null || typed.Length < 4) return null;
        if (isProperPrefix || otherLayoutZipf >= 2.5) return null;
        double currentZipf = curZipf ?? _lexicon.SingleTokenZipf(typed);
        // Never rewrite real words without sentence context.
        if (currentZipf >= 2.2) return null;
        var wordToZipf = Index.WordToZipf;
        if (TypoFeatureExtractor.BestMissingSpaceSplitZipf(typed, wordToZipf) >= 3.3) return null;
        if (TypoFeatureExtractor.IsValidMorphForm(typed, _layout, wordToZipf)) return null;

        var pred = Predict(typed, currentZipf);
        if (pred is null) return null;
        if (_layout == "us" && TypoFeatureExtractor.IsUsUkSpellingTwin(typed, pred.Target)) return null;
        if (currentZipf > 0.0 && (pred.TargetZipf - currentZipf < 2.6 || pred.Align.DlOps > 1)) return null;
        // Never accept far unexplained substitutions/insertions as the sole edit on short words.
        if (typed.Length <= 6 && (pred.Align.SubFar > 0 || pred.Align.InsFar > 0)) return null;
        if (pred.Prob < _scorer.Threshold) return null;
        return pred;
    }
}
