using System.Text.RegularExpressions;

namespace Cotabby.Core.Correction.Models;

/// <summary>
/// Pure C# port of retype's <c>ContextGRULM</c>: a 2-layer int8-quantized BPE subword GRU with
/// weight-tied output head and LayerNorm. Used by the later context resolver phase; exposed now
/// with golden-vector parity so the runtime is complete.
/// </summary>
public sealed class ContextGruLanguageModel
{
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex Nikud = new("[\u0591-\u05c7\u200b-\u200f\ufeff]", RegexOptions.Compiled);

    private readonly int _vocab;
    private readonly int _dim;
    private readonly int _h1;
    private readonly int _h2;
    private readonly float[] _emb;      // V x D
    private readonly float[] _w1Ih;     // 3H1 x D
    private readonly float[] _w1Hh;     // 3H1 x H1
    private readonly float[] _b1Ih;
    private readonly float[] _b1Hh;
    private readonly float[] _w2Ih;     // 3H2 x H1
    private readonly float[] _w2Hh;     // 3H2 x H2
    private readonly float[] _b2Ih;
    private readonly float[] _b2Hh;
    private readonly float[] _lnW;
    private readonly float[] _lnB;
    private readonly float[] _headB;
    private readonly BpeTokenizer _bpe;

    private ContextGruLanguageModel(
        string lang, int vocab, int dim, int h1, int h2,
        float[] emb, float[] w1Ih, float[] w1Hh, float[] b1Ih, float[] b1Hh,
        float[] w2Ih, float[] w2Hh, float[] b2Ih, float[] b2Hh,
        float[] lnW, float[] lnB, float[] headB, BpeTokenizer bpe)
    {
        Lang = lang;
        _vocab = vocab;
        _dim = dim;
        _h1 = h1;
        _h2 = h2;
        _emb = emb;
        _w1Ih = w1Ih;
        _w1Hh = w1Hh;
        _b1Ih = b1Ih;
        _b1Hh = b1Hh;
        _w2Ih = w2Ih;
        _w2Hh = w2Hh;
        _b2Ih = b2Ih;
        _b2Hh = b2Hh;
        _lnW = lnW;
        _lnB = lnB;
        _headB = headB;
        _bpe = bpe;
    }

    public string Lang { get; }

    public BpeTokenizer Tokenizer => _bpe;

    public static ContextGruLanguageModel Load(CBinReader reader, string lang)
    {
        var bpe = BpeTokenizer.Load(reader);
        int vocab = bpe.VocabSize;
        var embQ = reader.ReadInt8("emb_q");
        var embS = reader.ReadFloat32("emb_s");
        if (embS.Length != vocab || embQ.Length % vocab != 0) throw new InvalidDataException("ctx_lm emb shape is invalid.");
        int dim = embQ.Length / vocab;
        var w1IhQ = reader.ReadInt8("g1_ih_q");
        var w1IhS = reader.ReadFloat32("g1_ih_s");
        var w1HhQ = reader.ReadInt8("g1_hh_q");
        var w1HhS = reader.ReadFloat32("g1_hh_s");
        if (w1IhS.Length % dim != 0 || w1IhS.Length == 0) throw new InvalidDataException("ctx_lm g1_ih shape is invalid.");
        int gates1 = w1IhS.Length;
        if (w1HhS.Length != gates1 || gates1 % 3 != 0) throw new InvalidDataException("ctx_lm g1_hh shape is invalid.");
        if (w1IhQ.Length != gates1 * dim) throw new InvalidDataException("ctx_lm g1_ih data is invalid.");
        int h1 = gates1 / 3;
        if (w1HhQ.Length != gates1 * h1) throw new InvalidDataException("ctx_lm g1_hh data is invalid.");

        var w2IhQ = reader.ReadInt8("g2_ih_q");
        var w2IhS = reader.ReadFloat32("g2_ih_s");
        var w2HhQ = reader.ReadInt8("g2_hh_q");
        var w2HhS = reader.ReadFloat32("g2_hh_s");
        int gates2 = w2IhS.Length;
        if (gates2 == 0 || gates2 % 3 != 0 || w2HhS.Length != gates2) throw new InvalidDataException("ctx_lm g2 shape is invalid.");
        int h2 = gates2 / 3;
        if (w2IhQ.Length != gates2 * h1) throw new InvalidDataException("ctx_lm g2_ih data is invalid.");
        if (w2HhQ.Length != gates2 * h2) throw new InvalidDataException("ctx_lm g2_hh data is invalid.");

        var b1Ih = reader.ReadFloat32("g1_bih", gates1);
        var b1Hh = reader.ReadFloat32("g1_bhh", gates1);
        var b2Ih = reader.ReadFloat32("g2_bih", gates2);
        var b2Hh = reader.ReadFloat32("g2_bhh", gates2);
        var lnW = reader.ReadFloat32("ln_w", h2);
        var lnB = reader.ReadFloat32("ln_b", h2);
        var headB = reader.ReadFloat32("head_b", vocab);

        var model = new ContextGruLanguageModel(
            lang, vocab, dim, h1, h2,
            Dequantize(embQ, embS, vocab, dim),
            Dequantize(w1IhQ, w1IhS, gates1, dim),
            Dequantize(w1HhQ, w1HhS, gates1, h1),
            b1Ih, b1Hh,
            Dequantize(w2IhQ, w2IhS, gates2, h1),
            Dequantize(w2HhQ, w2HhS, gates2, h2),
            b2Ih, b2Hh, lnW, lnB, headB, bpe);
        return model;
    }

    private static float[] Dequantize(sbyte[] q, float[] scales, int rows, int cols)
    {
        if (q.Length != rows * cols) throw new InvalidDataException("quantized matrix shape is invalid.");
        var result = new float[q.Length];
        for (int r = 0; r < rows; r++)
        {
            float scale = scales[r];
            int offset = r * cols;
            for (int c = 0; c < cols; c++)
            {
                result[offset + c] = (float)((sbyte)q[offset + c] * scale);
            }
        }
        return result;
    }

    /// <summary>Normalizes text the same way retype's training preprocessing does.</summary>
    public static string NormalizeTextForLm(string text, string lang)
    {
        string t = lang == "he" ? Nikud.Replace(text, "") : text.ToLowerInvariant();
        return Whitespace.Replace(t, " ").Trim();
    }

    /// <summary>
    /// Total log-probability log P(candidate, nextWords | prevWords) for each candidate.
    /// Higher (less negative) is more natural in the given context.
    /// </summary>
    public double[] ScoreCandidates(
        IReadOnlyList<string> prevWords, IReadOnlyList<string> candidates, IReadOnlyList<string>? nextWords = null)
    {
        if (candidates.Count == 0) return [];
        var normNext = new List<string>();
        if (nextWords is not null)
        {
            foreach (string w in nextWords)
            {
                string n = NormalizeTextForLm(w, Lang);
                if (n.Length > 0) normNext.Add(n);
            }
        }
        var nextIds = normNext.Count > 0 ? _bpe.EncodeWords(normNext) : [];
        var candSeqs = new List<int[]>(candidates.Count);
        foreach (string c in candidates)
        {
            string nc = NormalizeTextForLm(c, Lang);
            var cIds = nc.Length > 0 ? new List<int>(_bpe.EncodeWord(nc)) : [BpeTokenizer.UnkIdx];
            if (cIds.Count == 0) cIds.Add(BpeTokenizer.UnkIdx);
            cIds.AddRange(nextIds);
            candSeqs.Add(cIds.ToArray());
        }

        RunPrefix(prevWords, out var h1Prefix, out var h2Prefix, out var prefixLogProbs);
        var scores = new double[candidates.Count];
        for (int b = 0; b < candSeqs.Count; b++)
        {
            var seq = candSeqs[b];
            double score = prefixLogProbs[seq[0]];
            var h1 = (float[])h1Prefix.Clone();
            var h2 = (float[])h2Prefix.Clone();
            var next1 = new float[_h1];
            var next2 = new float[_h2];
            for (int step = 0; step < seq.Length - 1; step++)
            {
                Step(seq[step], h1, h2, next1, next2, computeLogits: true, logits: out var logits);
                (h1, next1) = (next1, h1);
                (h2, next2) = (next2, h2);
                score += LogSoftMaxAt(logits, seq[step + 1]);
            }
            scores[b] = score;
        }
        return scores;
    }

    private void RunPrefix(IReadOnlyList<string> prevWords, out float[] h1, out float[] h2, out float[] logProbs)
    {
        var normPrev = new List<string>();
        foreach (string w in prevWords)
        {
            string n = NormalizeTextForLm(w, Lang);
            if (n.Length > 0) normPrev.Add(n);
        }
        if (normPrev.Count > 6) normPrev.RemoveRange(0, normPrev.Count - 6);
        var ids = new List<int> { BpeTokenizer.BosIdx };
        ids.AddRange(_bpe.EncodeWords(normPrev));

        h1 = new float[_h1];
        h2 = new float[_h2];
        var next1 = new float[_h1];
        var next2 = new float[_h2];
        logProbs = new float[_vocab];
        for (int i = 0; i < ids.Count; i++)
        {
            bool last = i == ids.Count - 1;
            Step(ids[i], h1, h2, next1, next2, computeLogits: last, logits: out var logits);
            (h1, next1) = (next1, h1);
            (h2, next2) = (next2, h2);
            if (last) LogSoftMax(logits, logProbs);
        }
    }

    private void Step(
        int tokenId, float[] h1, float[] h2, float[] nextH1, float[] nextH2,
        bool computeLogits, out float[] logits)
    {
        int threeH1 = 3 * _h1;
        int threeH2 = 3 * _h2;
        var x = _emb.AsSpan(tokenId * _dim, _dim);
        var gi1 = new float[threeH1];
        var gh1 = new float[threeH1];
        LinearAlgebra.MatVec(_w1Ih, threeH1, _dim, x, _b1Ih, gi1);
        LinearAlgebra.MatVec(_w1Hh, threeH1, _h1, h1, _b1Hh, gh1);
        for (int j = 0; j < _h1; j++)
        {
            float r = LinearAlgebra.SigmoidClipped(gi1[j] + gh1[j]);
            float z = LinearAlgebra.SigmoidClipped(gi1[_h1 + j] + gh1[_h1 + j]);
            float n = MathF.Tanh(gi1[2 * _h1 + j] + r * gh1[2 * _h1 + j]);
            nextH1[j] = (1f - z) * n + z * h1[j];
        }

        var gi2 = new float[threeH2];
        var gh2 = new float[threeH2];
        LinearAlgebra.MatVec(_w2Ih, threeH2, _h1, nextH1, _b2Ih, gi2);
        LinearAlgebra.MatVec(_w2Hh, threeH2, _h2, h2, _b2Hh, gh2);
        for (int j = 0; j < _h2; j++)
        {
            float r = LinearAlgebra.SigmoidClipped(gi2[j] + gh2[j]);
            float z = LinearAlgebra.SigmoidClipped(gi2[_h2 + j] + gh2[_h2 + j]);
            float n = MathF.Tanh(gi2[2 * _h2 + j] + r * gh2[2 * _h2 + j]);
            nextH2[j] = (1f - z) * n + z * h2[j];
        }

        if (!computeLogits)
        {
            logits = [];
            return;
        }

        double sum = 0.0;
        for (int i = 0; i < _h2; i++) sum += nextH2[i];
        double mean = sum / _h2;
        double var = 0.0;
        for (int i = 0; i < _h2; i++)
        {
            double d = nextH2[i] - mean;
            var += d * d;
        }
        var /= _h2;
        double inv = 1.0 / Math.Sqrt(var + 1e-5);
        var normed = new float[_h2];
        for (int i = 0; i < _h2; i++)
        {
            normed[i] = (float)((nextH2[i] - mean) * inv * _lnW[i] + _lnB[i]);
        }

        logits = new float[_vocab];
        LinearAlgebra.MatVec(_emb, _vocab, _dim, normed, _headB, logits);
    }

    private static double LogSoftMaxAt(float[] logits, int target)
    {
        float max = float.NegativeInfinity;
        for (int i = 0; i < logits.Length; i++) if (logits[i] > max) max = logits[i];
        float sum = 0f;
        for (int i = 0; i < logits.Length; i++) sum += MathF.Exp(logits[i] - max);
        return (double)logits[target] - max - MathF.Log(sum);
    }

    private static void LogSoftMax(float[] logits, float[] result)
    {
        float max = float.NegativeInfinity;
        for (int i = 0; i < logits.Length; i++) if (logits[i] > max) max = logits[i];
        float sum = 0f;
        for (int i = 0; i < logits.Length; i++) sum += MathF.Exp(logits[i] - max);
        float logZ = max + MathF.Log(sum);
        for (int i = 0; i < logits.Length; i++) result[i] = logits[i] - logZ;
    }
}
