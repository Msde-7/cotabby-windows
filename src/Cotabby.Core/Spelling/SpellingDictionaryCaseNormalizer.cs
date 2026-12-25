using System.Globalization;

namespace Cotabby.Core.Spelling;

/// <summary>
/// Lowercases a frequency dictionary in its own language before it is indexed. Lookups lowercase
/// the typed word, so an entry stored as <c>İstanbul</c> could never be reached. Only the Turkish
/// file holds such entries, and it is fixed here so that it still matches the hash in its notice.
/// </summary>
internal static class SpellingDictionaryCaseNormalizer
{
    /// <summary>
    /// Returns <paramref name="contents"/> with lowercase words, most frequent first. Entries that
    /// become the same word add up their counts.
    /// </summary>
    public static string Lowercased(string contents, CultureInfo culture)
    {
        if (!contents.Any(char.IsUpper)) return contents;

        var merged = FrequencyDictionaryFormat.Entries(contents)
            .GroupBy(entry => entry.Word.ToLower(culture), entry => entry.Count)
            .Select(group => (Word: group.Key, Count: group.Sum()))
            .OrderByDescending(entry => entry.Count);
        return string.Join('\n', merged.Select(entry => $"{entry.Word} {entry.Count}"));
    }
}
