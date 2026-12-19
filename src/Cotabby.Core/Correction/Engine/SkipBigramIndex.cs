using Cotabby.Core.Correction.Data;

namespace Cotabby.Core.Correction.Engine;

/// <summary>
/// Pure C# port of retype's <c>SkipBigramIndex</c>: a length-bucketed skip-bigram candidate
/// retriever over the exported wordfreq vocabulary. Recovers DL=1..4 typo candidates including
/// leading swaps, grazes, echoes and 3-character rollovers.
/// </summary>
public sealed class SkipBigramIndex
{
    private const string EnAlphabet = "abcdefghijklmnopqrstuvwxyz";
    private const string HeAlphabet = "אבגדהוזחטיכךלמםנןסעפףצץקרשת";

    private readonly string _layout;
    private readonly string _lang;
    private readonly string[] _words;
    private readonly double[] _zipfs;
    private readonly float[] _wordLens;
    private readonly float[] _wordZipfs;
    private readonly IReadOnlyDictionary<string, double> _wordToZipf;
    private readonly Dictionary<ulong, int[]> _postings;
    private readonly int _numWords;

    public SkipBigramIndex(FrequencyLexicon lexicon, string layout)
    {
        if (layout is not ("us" or "il")) throw new ArgumentException($"Unsupported layout '{layout}'.", nameof(layout));
        _layout = layout;
        _lang = layout == "us" ? "en" : "he";
        _words = [.. lexicon.IndexWords];
        _zipfs = [.. lexicon.IndexZipfs];
        _wordToZipf = lexicon.IndexWordToZipf;
        _wordLens = new float[_words.Length];
        _wordZipfs = new float[_words.Length];
        for (int i = 0; i < _words.Length; i++)
        {
            _wordLens[i] = _words[i].Length;
            _wordZipfs[i] = (float)_zipfs[i];
        }
        _numWords = _words.Length;

        var raw = new Dictionary<ulong, List<int>>();
        for (int idx = 0; idx < _words.Length; idx++)
        {
            string w = _words[idx];
            int wlen = w.Length;
            foreach (ulong g in WordSkipGrams(w))
            {
                ulong key = Key(wlen, g);
                if (!raw.TryGetValue(key, out var list))
                {
                    list = new List<int>(4);
                    raw[key] = list;
                }
                list.Add(idx);
            }
        }
        _postings = new Dictionary<ulong, int[]>(raw.Count);
        foreach (var (key, list) in raw) _postings[key] = list.ToArray();
    }

    public string Layout => _layout;

    public string Language => _lang;

    public IReadOnlyList<string> Words => _words;

    public IReadOnlyDictionary<string, double> WordToZipf => _wordToZipf;

    public double ZipfOf(string word) => _wordToZipf.TryGetValue(word, out double z) ? z : 0.0;

    private static ulong Gram(char a, char b) => ((ulong)(ushort)a << 16) | (ushort)b;

    private static ulong Key(int length, ulong gram) => ((ulong)(uint)length << 32) | gram;

    private static HashSet<ulong> WordSkipGrams(string w)
    {
        int n = w.Length;
        var grams = new HashSet<ulong>();
        if (n >= 1)
        {
            grams.Add(Gram('^', w[0]));
            grams.Add(Gram(w[n - 1], '$'));
        }
        if (n >= 2)
        {
            grams.Add(Gram('^', w[1]));
            grams.Add(Gram(w[n - 2], '$'));
            for (int k = 0; k < n - 1; k++) grams.Add(Gram(w[k], w[k + 1]));
        }
        if (n >= 3)
        {
            for (int k = 0; k < n - 2; k++) grams.Add(Gram(w[k], w[k + 2]));
        }
        return grams;
    }

    /// <summary>Returns up to <paramref name="topK"/> candidate (word, zipf) pairs for typed.</summary>
    public List<(string Word, double Zipf)> Retrieve(string typed, int topK = 20, int? maxLenDiff = null)
    {
        int n = typed.Length;
        var result = new List<(string Word, double Zipf)>();
        if (n < 2) return result;
        int diff = maxLenDiff ?? (n <= 4 ? 1 : (n <= 7 ? 2 : 3));

        var counts = new int[_numWords];
        var grams = WordSkipGrams(typed);
        int loLen = Math.Max(2, n - diff);
        int hiLen = Math.Min(22, n + diff);
        for (int wl = loLen; wl <= hiLen; wl++)
        {
            foreach (ulong g in grams)
            {
                if (_postings.TryGetValue(Key(wl, g), out var arr))
                {
                    foreach (int idx in arr) counts[idx]++;
                }
            }
        }

        // Guarantee 100% recall on exact DL=1 edits for short/medium words.
        var exactDl1 = new HashSet<string>(StringComparer.Ordinal);
        if (n <= 7)
        {
            string alpha = _layout == "us" ? EnAlphabet : HeAlphabet;
            for (int i = 0; i < n; i++)
            {
                string c = string.Concat(typed.AsSpan(0, i), typed.AsSpan(i + 1));
                if (_wordToZipf.ContainsKey(c)) exactDl1.Add(c);
            }
            for (int i = 0; i < n - 1; i++)
            {
                if (typed[i] != typed[i + 1])
                {
                    string c = string.Concat(typed.AsSpan(0, i), typed.AsSpan(i + 1, 1), typed.AsSpan(i, 1), typed.AsSpan(i + 2));
                    if (_wordToZipf.ContainsKey(c)) exactDl1.Add(c);
                }
            }
            for (int i = 0; i < n; i++)
            {
                string pre = typed[..i];
                string post = typed[(i + 1)..];
                foreach (char ch in alpha)
                {
                    if (ch != typed[i])
                    {
                        string c = pre + ch + post;
                        if (_wordToZipf.ContainsKey(c)) exactDl1.Add(c);
                    }
                }
            }
            for (int i = 0; i <= n; i++)
            {
                string pre = typed[..i];
                string post = typed[i..];
                foreach (char ch in alpha)
                {
                    string c = pre + ch + post;
                    if (_wordToZipf.ContainsKey(c)) exactDl1.Add(c);
                }
            }
        }

        var exactRot3 = new HashSet<string>(StringComparer.Ordinal);
        if (n >= 4 && n <= 10)
        {
            for (int i = 0; i < n - 2; i++)
            {
                char a = typed[i], b = typed[i + 1], c = typed[i + 2];
                string rest = typed[(i + 3)..];
                string prefix = typed[..i];
                string cand1 = prefix + b + c + a + rest;
                string cand2 = prefix + c + a + b + rest;
                foreach (string cand in new[] { cand1, cand2 })
                {
                    if (cand != typed && _wordToZipf.ContainsKey(cand) && !exactDl1.Contains(cand)) exactRot3.Add(cand);
                }
            }
        }

        int minHits = n <= 5 ? 2 : (n <= 8 ? 3 : 4);
        var hitIdxs = new List<int>();
        for (int idx = 0; idx < _numWords; idx++)
        {
            if (counts[idx] >= minHits) hitIdxs.Add(idx);
        }

        // Reserve slots for top skip-bigram hits (DL>=2) so short words with many low-zipf DL=1
        // neighbors never starve a high-frequency DL=2 target.
        var dl1Ranked = new List<(string Word, double Zipf)>();
        foreach (string c in exactDl1)
        {
            if (c != typed) dl1Ranked.Add((c, _wordToZipf[c]));
        }
        dl1Ranked.Sort((a, b) =>
        {
            int cmp = b.Zipf.CompareTo(a.Zipf);
            return cmp != 0 ? cmp : string.CompareOrdinal(b.Word, a.Word);
        });
        int dl1Cap = topK >= 8 ? Math.Max(topK - 6, (topK * 3) / 4) : topK;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Math.Min(dl1Ranked.Count, dl1Cap); i++)
        {
            result.Add(dl1Ranked[i]);
            seen.Add(dl1Ranked[i].Word);
        }

        if (exactRot3.Count > 0)
        {
            var rot3Ranked = new List<(string Word, double Zipf)>();
            foreach (string c in exactRot3)
            {
                if (!seen.Contains(c)) rot3Ranked.Add((c, _wordToZipf[c]));
            }
            rot3Ranked.Sort((a, b) =>
            {
                int cmp = b.Zipf.CompareTo(a.Zipf);
                return cmp != 0 ? cmp : string.CompareOrdinal(b.Word, a.Word);
            });
            for (int i = 0; i < Math.Min(4, rot3Ranked.Count) && result.Count < topK; i++)
            {
                result.Add(rot3Ranked[i]);
                seen.Add(rot3Ranked[i].Word);
            }
        }

        var sbScored = new List<(float Score, int Index)>();
        if (hitIdxs.Count > 0)
        {
            foreach (int idx in hitIdxs)
            {
                string w = _words[idx];
                if (w == typed || seen.Contains(w)) continue;
                float score = (counts[idx] * 2.0f) / (n + _wordLens[idx]) + _wordZipfs[idx] * 0.08f;
                sbScored.Add((score, idx));
            }
        }
        sbScored.Sort((a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
        });
        foreach (var (_, idx) in sbScored)
        {
            if (result.Count >= topK) break;
            string w = _words[idx];
            if (w == typed || !seen.Add(w)) continue;
            result.Add((w, _zipfs[idx]));
        }

        // Backfill any remaining slots with overflow DL=1 neighbors if skip-bigram hits were sparse.
        for (int i = dl1Cap; i < dl1Ranked.Count && result.Count < topK; i++)
        {
            if (seen.Add(dl1Ranked[i].Word)) result.Add(dl1Ranked[i]);
        }
        return result;
    }
}
