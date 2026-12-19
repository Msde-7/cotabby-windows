using Cotabby.Core.Correction.Models;

namespace Cotabby.Core.Correction.Data;

/// <summary>
/// Word frequency data exported from Python wordfreq. Two views are kept because retype uses two:
/// the index vocabulary with its unrounded Zipf scores (the skip-bigram index and the typo feature
/// lookups use exactly this map), and the full rounded wordfreq Zipf table used for single-word
/// scoring and guard checks. The full table is stored sorted and searched by binary search to
/// keep the memory footprint small.
/// </summary>
public sealed class FrequencyLexicon
{
    private readonly string[] _wordfreqWords;
    private readonly double[] _wordfreqZipfs;
    private readonly Dictionary<string, double> _indexWordToZipf;
    private readonly string[] _indexWords;
    private readonly double[] _indexZipfs;
    private readonly HashSet<string> _prefixes;
    private readonly HashSet<string> _commonPrefixes;

    private FrequencyLexicon(
        string[] indexWords, double[] indexZipfs, string[] wordfreqWords, double[] wordfreqZipfs,
        string[] prefixes, string[] commonPrefixes)
    {
        _indexWords = indexWords;
        _indexZipfs = indexZipfs;
        _wordfreqWords = wordfreqWords;
        _wordfreqZipfs = wordfreqZipfs;
        _prefixes = new HashSet<string>(prefixes, StringComparer.Ordinal);
        _commonPrefixes = new HashSet<string>(commonPrefixes, StringComparer.Ordinal);
        _indexWordToZipf = new Dictionary<string, double>(indexWords.Length, StringComparer.Ordinal);
        for (int i = 0; i < indexWords.Length; i++) _indexWordToZipf[indexWords[i]] = indexZipfs[i];
    }

    public static FrequencyLexicon Load(CBinReader reader)
    {
        var indexWords = reader.ReadStringTable("index_words");
        var indexZipfs = reader.ReadFloat64("index_zipfs", indexWords.Length);
        var wordfreqWords = reader.ReadStringTable("wordfreq_words");
        var wordfreqZipfs = reader.ReadFloat64("wordfreq_zipfs", wordfreqWords.Length);
        var prefixes = reader.ReadStringTable("prefixes");
        var commonPrefixes = reader.ReadStringTable("common_prefixes");
        return new FrequencyLexicon(
            indexWords, indexZipfs, wordfreqWords, wordfreqZipfs, prefixes, commonPrefixes);
    }

    /// <summary>The skip-bigram vocabulary in retype's insertion order.</summary>
    public IReadOnlyList<string> IndexWords => _indexWords;

    /// <summary>Unrounded Zipf scores aligned with <see cref="IndexWords"/>.</summary>
    public IReadOnlyList<double> IndexZipfs => _indexZipfs;

    /// <summary>Word-to-Zipf map over the index vocabulary, matching retype's index.word_to_zipf.</summary>
    public IReadOnlyDictionary<string, double> IndexWordToZipf => _indexWordToZipf;

    /// <summary>Zipf score of a word in the index vocabulary, or 0 when absent.</summary>
    public double IndexZipf(string word) => _indexWordToZipf.TryGetValue(word, out double z) ? z : 0.0;

    /// <summary>Rounded wordfreq Zipf score (with the modern English supplement folded in), or 0.</summary>
    public double SingleTokenZipf(string word)
    {
        if (string.IsNullOrEmpty(word)) return 0.0;
        int index = Array.BinarySearch(_wordfreqWords, word, StringComparer.Ordinal);
        return index >= 0 ? _wordfreqZipfs[index] : 0.0;
    }

    public bool ContainsWordfreqWord(string word) =>
        Array.BinarySearch(_wordfreqWords, word, StringComparer.Ordinal) >= 0;

    public int WordfreqCount => _wordfreqWords.Length;

    /// <summary>Prefixes of the top corpus words (used by layout-switch guards).</summary>
    public IReadOnlySet<string> Prefixes => _prefixes;

    /// <summary>Prefixes of common top corpus words (used by proper-prefix / idle guards).</summary>
    public IReadOnlySet<string> CommonPrefixes => _commonPrefixes;

    public bool IsCommonPrefix(string word) => _commonPrefixes.Contains(word);
}
