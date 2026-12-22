using System.Globalization;
using System.Text.Json;

namespace Cotabby.Core.History;

/// <summary>The file could not be imported as a Cotypist user_inputs export.</summary>
public sealed class CotypistImportException(
    string message = "This file isn't a Cotypist user_inputs export (a JSON list of typing-history rows).")
    : Exception(message);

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

    private const int GroupingPrefixLength = 40;

    /// <summary>Share of a shorter text's words that must appear in a longer one for it to be an earlier snapshot.</summary>
    private const double SnapshotWordShare = 0.8;

    /// <summary>Largest export file accepted before decoding in memory (50 MB).</summary>
    public const int MaximumExportBytes = 50 * 1_048_576;

    /// <summary>Most rows imported at once.</summary>
    public const int MaximumRows = 250_000;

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

    /// <summary>
    /// Reads a Cotypist export file while refusing anything larger than <paramref name="maximumBytes"/>
    /// before loading it into memory.
    /// </summary>
    public static byte[] ReadExport(string path, int maximumBytes = MaximumExportBytes)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.Directory))
        {
            throw new CotypistImportException();
        }
        if (info.Length > maximumBytes)
        {
            throw new CotypistImportException(
                $"This file is larger than {MaximumExportBytes / 1_048_576} MB, too large to be a Cotypist user_inputs export.");
        }
        byte[] data = File.ReadAllBytes(path);
        if (data.Length > maximumBytes)
        {
            throw new CotypistImportException(
                $"This file is larger than {MaximumExportBytes / 1_048_576} MB, too large to be a Cotypist user_inputs export.");
        }
        return data;
    }

    public static List<TypingHistoryRecord> RecordsFromExport(byte[] data, int rowLimit = MaximumRows)
    {
        var rows = ParseRows(data);
        if (rows.Count > rowLimit)
        {
            throw new CotypistImportException(
                $"This export has more than {MaximumRows:N0} rows, more than Cotabby imports at once.");
        }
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
    private static List<Row> ParseRows(byte[] data)
    {
        try
        {
            // Windows editors often save JSON with a byte order mark, which the parser rejects.
            int start = data.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0;
            using var document = JsonDocument.Parse(data.AsMemory(start));
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw new CotypistImportException();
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
        var keptTextsByWord = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var record in group.OrderByDescending(record => record.Text.Length))
        {
            var words = TypingHistoryIndex.Terms(record.Text).ToHashSet();
            bool isEarlierSnapshot;
            if (kept.Count == 0)
            {
                isEarlierSnapshot = false;
            }
            else if (words.Count == 0)
            {
                // A text with no informative words beyond the shared opening says nothing new.
                isEarlierSnapshot = true;
            }
            else
            {
                isEarlierSnapshot = SnapshotCandidates(words, keptTextsByWord).Any(keptIndex =>
                    (double)words.Count(kept[keptIndex].Words.Contains) / words.Count >= SnapshotWordShare);
            }
            if (isEarlierSnapshot) continue;
            int idx = kept.Count;
            foreach (var word in words)
            {
                if (!keptTextsByWord.TryGetValue(word, out var list)) keptTextsByWord[word] = list = [];
                list.Add(idx);
            }
            kept.Add((record, words));
        }
        return kept.Select(entry => entry.Record);
    }

    private static HashSet<int> SnapshotCandidates(
        HashSet<string> words, Dictionary<string, List<int>> keptTextsByWord)
    {
        int required = words.Count;
        for (int n = 0; n <= words.Count; n++)
        {
            if ((double)n / words.Count >= SnapshotWordShare)
            {
                required = n;
                break;
            }
        }
        int probes = words.Count - required + 1;
        var candidates = new HashSet<int>();
        foreach (var postings in words
                     .Select(w => keptTextsByWord.TryGetValue(w, out var list) ? list : (IReadOnlyList<int>)[])
                     .OrderBy(list => list.Count)
                     .Take(probes))
        {
            foreach (int idx in postings) candidates.Add(idx);
        }
        return candidates;
    }

    /// <summary>
    /// Early snapshots can be shorter than the grouping prefix and land in their own group. Within
    /// each app, a text that is the start of a longer kept text is the same writing caught early.
    /// </summary>
    private static List<TypingHistoryRecord> DroppingEarlierSnapshots(List<TypingHistoryRecord> records)
    {
        var kept = new List<TypingHistoryRecord>();
        foreach (var app in records.GroupBy(record => record.BundleIdentifier))
        {
            var ordered = app.OrderBy(record => record.Text, StringComparer.Ordinal).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                if (i + 1 < ordered.Count
                    && ordered[i + 1].Text.StartsWith(ordered[i].Text, StringComparison.Ordinal))
                {
                    continue;
                }
                kept.Add(ordered[i]);
            }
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
