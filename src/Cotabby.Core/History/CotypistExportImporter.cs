using System.Globalization;
using System.Text.Json;

namespace Cotabby.Core.History;

/// <summary>The file is not a Cotypist user_inputs export, or is too large to import. The message is user-facing.</summary>
public sealed class CotypistImportException(string? message = null)
    : Exception(message ?? "This file isn't a Cotypist user_inputs export (a JSON list of typing-history rows).");

/// <summary>
/// Converts a Cotypist typing history export into history records.
/// <para>
/// The user's decrypted Cotypist copy is a JSON array of user_inputs rows (textUpToCursor,
/// textAfterCursor, appBundleIdentifier, domain, createdAt and more). Cotypist stores a new row
/// each time it snapshots a field, so one email can appear dozens of times as it grows. Only the
/// most complete version of each piece of writing is kept. Rows that share an app and an opening
/// are candidates for being the same writing, but a shorter one is only dropped when nearly all of
/// its words appear in a longer one, so two messages that open the same way both stay.
/// </para>
/// </summary>
public static class CotypistExportImporter
{
    private sealed record Row(
        string? CreatedAt, string? UpdatedAt, string? AppBundleIdentifier,
        string? TextUpToCursor, string? TextAfterCursor, string? Domain);

    /// <summary>
    /// Far beyond any real export. The whole file is read and parsed in memory, so a wrong pick
    /// must not take gigabytes.
    /// </summary>
    public const int MaximumExportBytes = 50 * 1024 * 1024;
    public const int MaximumRows = 250_000;

    private const int GroupingPrefixLength = 40;

    /// <summary>Share of a shorter text's words that must appear in a longer one for it to be an earlier snapshot.</summary>
    private const double SnapshotWordShare = 0.8;

    /// <summary>Placeholder for rows Cotypist could not attribute to an app.</summary>
    public const string UnknownBundleIdentifier = "unknown";

    /// <summary>
    /// SQLite-style timestamps in UTC ("2026-06-05 16:23:53.028"), with ISO 8601 forms accepted too.
    /// </summary>
    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy-MM-dd'T'HH:mm:sszzz",
    ];

    /// <summary>Reads the export, refusing a file that is too large before reading any of it.</summary>
    public static byte[] ReadExport(string path, int maximumBytes = MaximumExportBytes)
    {
        // Opened without write sharing, so the file cannot grow past the limit while it is read.
        using var file = File.OpenRead(path);
        if (file.Length > maximumBytes)
        {
            throw new CotypistImportException("This file is larger than 50 MB, too large to be a Cotypist user_inputs export.");
        }
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    public static List<TypingHistoryRecord> RecordsFromExport(byte[] data, int rowLimit = MaximumRows)
    {
        var rows = ParseRows(data, rowLimit);
        if (rows.Count > 0 && !rows.Any(row => row.TextUpToCursor is not null)) throw new CotypistImportException();

        var groups = new Dictionary<string, List<TypingHistoryRecord>>();
        foreach (var row in rows)
        {
            var (text, typedLength) = TypingHistoryScrubber.Scrub(row.TextUpToCursor ?? "", row.TextAfterCursor ?? "");
            if (!TypingHistoryStore.IsWorthKeeping(text)) continue;
            string bundleIdentifier = NormalizedBundleIdentifier(row.AppBundleIdentifier);
            var createdAt = ParseDate(row.CreatedAt) ?? DateTimeOffset.UnixEpoch;
            var record = new TypingHistoryRecord
            {
                Id = Guid.NewGuid(),
                BundleIdentifier = bundleIdentifier,
                Domain = NormalizedDomain(row.Domain),
                CreatedAt = createdAt,
                UpdatedAt = ParseDate(row.UpdatedAt) ?? createdAt,
                Text = text,
                Source = TypingHistorySource.Imported,
                TypedLength = typedLength,
            };
            string key = bundleIdentifier + "\u001F" + text[..Math.Min(GroupingPrefixLength, text.Length)].ToLowerInvariant();
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = [];
            group.Add(record);
        }
        var latest = groups.Values.SelectMany(LatestVersions).ToList();
        return [.. DroppingEarlierSnapshots(latest).OrderBy(record => record.CreatedAt)];
    }

    /// <summary>Reads the export as a list of rows. Anything else is not an export.</summary>
    private static List<Row> ParseRows(byte[] data, int rowLimit)
    {
        try
        {
            // Windows editors often save JSON with a byte order mark, which the parser rejects.
            int start = data.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0;
            using var document = JsonDocument.Parse(data.AsMemory(start));
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw new CotypistImportException();
            if (document.RootElement.GetArrayLength() > rowLimit)
            {
                throw new CotypistImportException("This export has more than 250,000 rows, more than Cotabby imports at once.");
            }
            var rows = new List<Row>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) throw new CotypistImportException();
                rows.Add(new Row(
                    StringField(element, "createdAt"), StringField(element, "updatedAt"),
                    StringField(element, "appBundleIdentifier"), StringField(element, "textUpToCursor"),
                    StringField(element, "textAfterCursor"), StringField(element, "domain")));
            }
            return rows;
        }
        catch (JsonException)
        {
            throw new CotypistImportException();
        }
    }

    /// <summary>A string field, or null when absent. A field of another type means another format.</summary>
    private static string? StringField(JsonElement row, string name)
    {
        if (!row.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => null,
            _ => throw new CotypistImportException(),
        };
    }

    /// <summary>
    /// Within one group (same app, same opening), keeps the most complete version of each piece of
    /// writing. Longest first, a text is dropped when nearly all of its words are in a longer kept text.
    /// </summary>
    private static IEnumerable<TypingHistoryRecord> LatestVersions(List<TypingHistoryRecord> group)
    {
        if (group.Count <= 1) return group;
        var kept = new List<(TypingHistoryRecord Record, HashSet<string> Words)>();
        var keptByWord = new Dictionary<string, List<int>>();
        foreach (var record in group.OrderByDescending(record => record.Text.Length))
        {
            var words = TypingHistoryIndex.Terms(record.Text).ToHashSet();
            // A text with no informative words beyond the shared opening says nothing new.
            bool isEarlierSnapshot = words.Count == 0
                ? kept.Count > 0
                : SnapshotCandidates(words, keptByWord).Any(index => IsSnapshotShare(words.Count(kept[index].Words.Contains), words.Count));
            if (isEarlierSnapshot) continue;
            foreach (var word in words)
            {
                if (!keptByWord.TryGetValue(word, out var holders)) keptByWord[word] = holders = [];
                holders.Add(kept.Count);
            }
            kept.Add((record, words));
        }
        return kept.Select(entry => entry.Record);
    }

    private static bool IsSnapshotShare(int shared, int total) => (double)shared / total >= SnapshotWordShare;

    /// <summary>
    /// The kept texts that could hold enough of <paramref name="words"/>. Such a text lacks at most
    /// (count - required) of them, so it holds at least one of any (count - required + 1). Looking
    /// up only the rarest that many skips texts that merely share the group's opening, which keeps
    /// a group of thousands of different messages fast without missing a match.
    /// </summary>
    private static IEnumerable<int> SnapshotCandidates(HashSet<string> words, Dictionary<string, List<int>> keptByWord)
    {
        int required = Enumerable.Range(0, words.Count + 1).First(shared => IsSnapshotShare(shared, words.Count));
        return words.Select(word => keptByWord.GetValueOrDefault(word) ?? [])
            .OrderBy(holders => holders.Count)
            .Take(words.Count - required + 1)
            .SelectMany(holders => holders)
            .Distinct();
    }

    /// <summary>
    /// Early snapshots can be shorter than the grouping prefix and land in their own group. Within
    /// each app, a text that is the start of a longer text is the same writing caught early. In
    /// ordinal order every text that starts with a given one comes right after it, so comparing
    /// with the next text is enough.
    /// </summary>
    private static List<TypingHistoryRecord> DroppingEarlierSnapshots(List<TypingHistoryRecord> records)
    {
        var kept = new List<TypingHistoryRecord>();
        foreach (var app in records.GroupBy(record => record.BundleIdentifier))
        {
            var ordered = app.OrderBy(record => record.Text, StringComparer.Ordinal).ToList();
            kept.AddRange(ordered.Where((record, index) =>
                index + 1 == ordered.Count || !ordered[index + 1].Text.StartsWith(record.Text, StringComparison.Ordinal)));
        }
        return kept;
    }

    private static string NormalizedBundleIdentifier(string? identifier)
    {
        string trimmed = identifier?.Trim() ?? "";
        return trimmed.Length == 0 || trimmed == "unknown.bundle" ? UnknownBundleIdentifier : trimmed;
    }

    /// <summary>Cotypist uses "-" for fields with no site.</summary>
    private static string? NormalizedDomain(string? domain)
    {
        string trimmed = domain?.Trim() ?? "";
        return trimmed.Length == 0 || trimmed == "-" ? null : trimmed;
    }

    private static DateTimeOffset? ParseDate(string? text) =>
        text is not null && DateTimeOffset.TryParseExact(
            text, DateFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)
            ? date
            : null;
}
