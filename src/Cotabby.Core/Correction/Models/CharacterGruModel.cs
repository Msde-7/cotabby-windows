using System.Collections.Concurrent;
using System.Text;

namespace Cotabby.Core.Correction.Models;

/// <summary>
/// Pure C# port of retype's <c>NeuralCharLM</c>: a character-level GRU language model over a
/// fixed 125-entry vocabulary. <see cref="MeanLogProb"/> scores a complete word including EOS;
/// <see cref="PrefixMeanLogProb"/> scores a partial word without EOS. Higher (closer to zero)
/// is more natural in the language. Results are cached with a bounded size.
/// </summary>
public sealed class CharacterGruModel
{
    public const int PadIdx = 0;
    public const int BosIdx = 1;
    public const int EosIdx = 2;
    public const int UnkIdx = 3;

    private const int CacheLimit = 8192;

    private readonly Dictionary<int, int> _charToIdx = new();
    private readonly int _vocab;
    private readonly int _dim;
    private readonly int _hidden;
    private readonly float[] _emb;
    private readonly float[] _wIh;
    private readonly float[] _wHh;
    private readonly float[] _bIh;
    private readonly float[] _bHh;
    private readonly float[] _headW;
    private readonly float[] _headB;
    private readonly ConcurrentDictionary<string, float> _scoreCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, float> _prefixCache = new(StringComparer.Ordinal);

    private CharacterGruModel(
        int vocab, int dim, int hidden, float[] emb, float[] wIh, float[] wHh,
        float[] bIh, float[] bHh, float[] headW, float[] headB, string[] vocabEntries)
    {
        _vocab = vocab;
        _dim = dim;
        _hidden = hidden;
        _emb = emb;
        _wIh = wIh;
        _wHh = wHh;
        _bIh = bIh;
        _bHh = bHh;
        _headW = headW;
        _headB = headB;
        for (int i = 0; i < vocabEntries.Length; i++)
        {
            var runes = vocabEntries[i].EnumerateRunes();
            if (!runes.MoveNext()) continue;
            int codepoint = runes.Current.Value;
            if (!runes.MoveNext()) _charToIdx[codepoint] = i;
        }
    }

    public int VocabSize => _vocab;

    public int HiddenDim => _hidden;

    public static CharacterGruModel Load(CBinReader reader)
    {
        var vocabEntries = reader.ReadStringTable("vocab");
        int vocab = vocabEntries.Length;
        var emb = reader.ReadFloat32("emb");
        if (emb.Length == 0 || emb.Length % vocab != 0) throw new InvalidDataException("char_lm emb shape is invalid.");
        int dim = emb.Length / vocab;
        var wIh = reader.ReadFloat32("w_ih");
        if (wIh.Length == 0 || wIh.Length % dim != 0) throw new InvalidDataException("char_lm w_ih shape is invalid.");
        int gates = wIh.Length / dim;
        if (gates % 3 != 0) throw new InvalidDataException("char_lm w_ih gates are invalid.");
        var wHh = reader.ReadFloat32("w_hh");
        var bIh = reader.ReadFloat32("b_ih", gates);
        var bHh = reader.ReadFloat32("b_hh", gates);
        if (wHh.Length == 0 || wHh.Length % gates != 0) throw new InvalidDataException("char_lm w_hh shape is invalid.");
        int hidden = wHh.Length / gates;
        var headW = reader.ReadFloat32("head_w");
        var headB = reader.ReadFloat32("head_b", vocab);
        if (headW.Length != vocab * hidden) throw new InvalidDataException("char_lm head_w shape is invalid.");
        var model = new CharacterGruModel(
            vocab, dim, hidden, emb, wIh, wHh, bIh, bHh, headW, headB, vocabEntries);
        return model;
    }

    /// <summary>Average log-probability per character including EOS under this model.</summary>
    public float MeanLogProb(string text)
    {
        if (string.IsNullOrEmpty(text)) return -20f;
        if (_scoreCache.TryGetValue(text, out float cached)) return cached;
        float value = ScoreUncached(text, includeEos: true);
        if (_scoreCache.Count >= CacheLimit) _scoreCache.Clear();
        _scoreCache.TryAdd(text, value);
        return value;
    }

    /// <summary>Average autoregressive prefix log-probability (no EOS) for the start of a word.</summary>
    public float PrefixMeanLogProb(string text)
    {
        if (string.IsNullOrEmpty(text)) return -20f;
        if (_prefixCache.TryGetValue(text, out float cached)) return cached;
        float value = ScoreUncached(text, includeEos: false);
        if (_prefixCache.Count >= CacheLimit) _prefixCache.Clear();
        _prefixCache.TryAdd(text, value);
        return value;
    }

    private float ScoreUncached(string text, bool includeEos)
    {
        var ids = new List<int> { BosIdx };
        foreach (var rune in text.EnumerateRunes())
        {
            ids.Add(_charToIdx.TryGetValue(rune.Value, out int id) ? id : UnkIdx);
        }
        if (includeEos) ids.Add(EosIdx);
        int targetCount = ids.Count - 1;
        if (targetCount <= 0) return -20f;

        var h = new float[_hidden];
        var nextH = new float[_hidden];
        var gi = new float[3 * _hidden];
        var gh = new float[3 * _hidden];
        var logits = new float[_vocab];
        double totalLogProb = 0.0;

        for (int t = 0; t < targetCount; t++)
        {
            int inputId = ids[t];
            int targetId = ids[t + 1];
            var x = _emb.AsSpan(inputId * _dim, _dim);

            LinearAlgebra.MatVec(_wIh, 3 * _hidden, _dim, x, _bIh, gi);
            LinearAlgebra.MatVec(_wHh, 3 * _hidden, _hidden, h, _bHh, gh);
            int twoH = 2 * _hidden;
            for (int j = 0; j < _hidden; j++)
            {
                float r = LinearAlgebra.SigmoidClipped(gi[j] + gh[j]);
                float z = LinearAlgebra.SigmoidClipped(gi[_hidden + j] + gh[_hidden + j]);
                float n = MathF.Tanh(gi[twoH + j] + r * gh[twoH + j]);
                nextH[j] = (1f - z) * n + z * h[j];
            }
            (h, nextH) = (nextH, h);

            LinearAlgebra.MatVec(_headW, _vocab, _hidden, h, _headB, logits);
            float max = float.NegativeInfinity;
            for (int v = 0; v < _vocab; v++)
            {
                if (logits[v] > max) max = logits[v];
            }
            float sumExp = 0f;
            for (int v = 0; v < _vocab; v++) sumExp += MathF.Exp(logits[v] - max);
            float logZ = max + MathF.Log(sumExp);
            totalLogProb += (double)logits[targetId] - logZ;
        }
        return (float)(totalLogProb / targetCount);
    }
}
