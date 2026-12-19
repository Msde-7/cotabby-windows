using System.Collections.Concurrent;

namespace Cotabby.Core.Correction.Models;

/// <summary>
/// Pure C# port of retype's <c>PurePythonBPE</c> (Metaspace BPE). A word is encoded as
/// <c>"▁" + word</c>; merges are applied in ascending rank order, ties going to the leftmost
/// pair, and unknown symbols map to <see cref="UnkIdx"/>.
/// </summary>
public sealed class BpeTokenizer
{
    public const int PadIdx = 0;
    public const int BosIdx = 1;
    public const int EosIdx = 2;
    public const int UnkIdx = 3;
    private const string WordPrefix = "\u2581";
    private const int CacheLimit = 32768;

    private readonly Dictionary<string, int> _tokenToId;
    private readonly Dictionary<(string A, string B), int> _mergeRanks = new();
    private readonly ConcurrentDictionary<string, int[]> _cache = new(StringComparer.Ordinal);

    private BpeTokenizer(string[] vocab, string[] merges)
    {
        _tokenToId = new Dictionary<string, int>(vocab.Length, StringComparer.Ordinal);
        for (int i = 0; i < vocab.Length; i++) _tokenToId[vocab[i]] = i;
        for (int rank = 0; rank < merges.Length; rank++)
        {
            var parts = merges[rank].Split(' ');
            if (parts.Length == 2) _mergeRanks[(parts[0], parts[1])] = rank;
        }
    }

    public int VocabSize => _tokenToId.Count;

    public int MergeCount => _mergeRanks.Count;

    public static BpeTokenizer Load(CBinReader reader)
    {
        var vocab = reader.ReadStringTable("vocab");
        var merges = reader.ReadStringTable("merges");
        return new BpeTokenizer(vocab, merges);
    }

    public static BpeTokenizer FromTables(string[] vocab, string[] merges) => new(vocab, merges);

    /// <summary>Encodes one word (a single Metaspace piece with the leading ▁).</summary>
    public IReadOnlyList<int> EncodeWord(string word)
    {
        if (string.IsNullOrEmpty(word)) return [];
        string piece = WordPrefix + word;
        if (_cache.TryGetValue(piece, out var cached)) return cached;
        int[] ids = EncodePieceUncached(piece);
        if (_cache.Count >= CacheLimit) _cache.Clear();
        _cache.TryAdd(piece, ids);
        return ids;
    }

    /// <summary>Encodes a sequence of words into one token ID stream.</summary>
    public List<int> EncodeWords(IEnumerable<string> words)
    {
        var ids = new List<int>();
        foreach (string word in words)
        {
            if (string.IsNullOrEmpty(word)) continue;
            ids.AddRange(EncodeWord(word));
        }
        return ids;
    }

    private int[] EncodePieceUncached(string piece)
    {
        if (_tokenToId.TryGetValue(piece, out int whole)) return [whole];

        var symbols = new List<string>();
        foreach (var rune in piece.EnumerateRunes()) symbols.Add(rune.ToString());

        while (symbols.Count > 1)
        {
            int bestRank = int.MaxValue;
            string? bestA = null;
            string? bestB = null;
            for (int i = 0; i < symbols.Count - 1; i++)
            {
                var pair = (symbols[i], symbols[i + 1]);
                if (_mergeRanks.TryGetValue(pair, out int rank) && rank < bestRank)
                {
                    bestRank = rank;
                    bestA = pair.Item1;
                    bestB = pair.Item2;
                }
            }
            if (bestA is null) break;

            var merged = new List<string>(symbols.Count);
            int n = symbols.Count;
            for (int i = 0; i < n;)
            {
                if (i + 1 < n && symbols[i] == bestA && symbols[i + 1] == bestB)
                {
                    merged.Add(bestA + bestB);
                    i += 2;
                }
                else
                {
                    merged.Add(symbols[i]);
                    i++;
                }
            }
            symbols = merged;
        }

        var result = new int[symbols.Count];
        for (int i = 0; i < symbols.Count; i++)
        {
            result[i] = _tokenToId.TryGetValue(symbols[i], out int id) ? id : UnkIdx;
        }
        return result;
    }
}
