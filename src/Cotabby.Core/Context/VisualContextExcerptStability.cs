using System.Text;
using Cotabby.Core.Text;

namespace Cotabby.Core.Context;

/// <summary>
/// Decides whether a refreshed screen excerpt carries new content or is the same screen read again.
/// </summary>
/// <remarks>
/// Recognition does not read a still window the same way twice: a cut-off title moves by a letter,
/// one line splits in two, short labels come and go, and timers tick. Each such change used to drop
/// the suggestion and evaluate the whole prompt again. Lines are compared without case, digits and
/// one-letter fragments. Exact matches cancel out, and a remaining line may pair with an old one that
/// is evidently the same line read twice. The change counts when a real line of text stays unpaired,
/// or when the small differences add up. A change of digits alone, or a new line of one or two words,
/// goes unnoticed until something larger changes.
/// </remarks>
public static class VisualContextExcerptStability
{
    /// <summary>With more unmatched lines than this on either side the excerpt is new without pairing.</summary>
    private const int MaximumUnmatchedLines = 40;

    /// <summary>
    /// Edit-table cells one comparison may fill. Real refreshes need a small fraction of it; a screen
    /// of many similar lines can need far more, and then counts as changed.
    /// </summary>
    public const int DefaultComparisonBudget = 200_000;

    /// <summary>One line's key words, and those words joined into the scalars distances are counted in.</summary>
    private sealed record Line(string[] Words, Rune[] Scalars);

    /// <summary>True when <paramref name="candidate"/> should replace <paramref name="current"/>.</summary>
    public static bool IsMaterialChange(string current, string candidate, int comparisonBudget = DefaultComparisonBudget)
    {
        if (current == candidate) return false;
        var currentLines = Lines(current);
        var candidateLines = Lines(candidate);
        if (currentLines.Count == 0) return candidateLines.Count > 0;

        var unmatchedCurrent = new List<Line>(currentLines);
        var unmatchedCandidate = new List<Line>();
        foreach (var line in candidateLines)
        {
            int match = unmatchedCurrent.FindIndex(other => other.Words.SequenceEqual(line.Words));
            if (match >= 0) unmatchedCurrent.RemoveAt(match);
            else unmatchedCandidate.Add(line);
        }
        if (unmatchedCurrent.Count > MaximumUnmatchedLines || unmatchedCandidate.Count > MaximumUnmatchedLines) return true;

        var changedCurrent = unmatchedCurrent.ToList();
        int budget = comparisonBudget;
        int difference = 0;
        var leftover = new List<Line>();
        foreach (var line in unmatchedCandidate)
        {
            // The cheapest pairing wins. A comparison only has to beat the best so far, which ends it sooner.
            int best = -1;
            int bestCost = int.MaxValue;
            for (int index = 0; index < unmatchedCurrent.Count; index++)
            {
                if (RereadCost(line, unmatchedCurrent[index], bestCost, ref budget) is { } cost) (best, bestCost) = (index, cost);
                if (budget < 0) return true;
            }
            if (best < 0)
            {
                leftover.Add(line);
                continue;
            }
            if (GrewIntoRealLine(line, unmatchedCurrent[best], changedCurrent, candidateLines)) return true;
            unmatchedCurrent.RemoveAt(best);
            difference += bestCost;
        }
        leftover.AddRange(unmatchedCurrent);
        return leftover.Any(line => IsRealLine(line.Words))
            || difference + leftover.Sum(line => line.Scalars.Length) > Math.Max(40, current.Length / 20);
    }

    /// <summary>Lowercase words without digits, keeping those that still have two letters. A line with none is left out.</summary>
    private static List<Line> Lines(string text)
    {
        var lines = new List<Line>();
        foreach (string line in text.Split('\n'))
        {
            string[] words = line.ToLowerInvariant()
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(word => string.Concat(word.EnumerateRunes().Where(scalar => !Rune.IsDigit(scalar))))
                .Where(word => word.EnumerateRunes().Count(Rune.IsLetter) >= 2)
                .ToArray();
            if (words.Length > 0) lines.Add(new Line(words, string.Join(' ', words).EnumerateRunes().ToArray()));
        }
        return lines;
    }

    /// <summary>
    /// Whether a line is content rather than a label: three words and twelve characters. Chinese and
    /// Japanese have no spaces, so each of their characters counts as a word and as two characters.
    /// </summary>
    private static bool IsRealLine(string[] words)
    {
        int wordCount = 0;
        int width = words.Length - 1;
        foreach (string word in words)
        {
            int spaceless = word.EnumerateRunes().Count(IsSpacelessScript);
            wordCount += Math.Max(1, spaceless);
            width += GraphemeString.CountOf(word) + spaceless;
        }
        return wordCount >= 3 && width >= 12;
    }

    /// <summary>
    /// True when a label became a real line by gaining a word at its end ("Error saving", then "Error
    /// saving draft"), which pairing alone would take for the same line. The word does not count when
    /// it only moved across a split the recognizer made inside one line: it began another changed line
    /// whose rest is accounted for.
    /// </summary>
    private static bool GrewIntoRealLine(Line candidate, Line current, List<Line> changedCurrent, List<Line> candidateLines)
    {
        if (candidate.Words.Length != current.Words.Length + 1
            || !candidate.Words.AsSpan().StartsWith(current.Words)
            || !IsRealLine(candidate.Words) || IsRealLine(current.Words))
        {
            return false;
        }
        string added = candidate.Words[^1];
        return !changedCurrent.Any(source =>
            !source.Words.SequenceEqual(current.Words) && source.Words[0] == added
            && (source.Words.Length == 1 || candidateLines.Any(line => line.Words.SequenceEqual(source.Words.Skip(1)))));
    }

    // Han ideographs, then Hiragana and Katakana. Korean is written with spaces.
    private static bool IsSpacelessScript(Rune scalar) => scalar.Value
        is (>= 0x3040 and <= 0x30FF) or (>= 0x3400 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF)
        or (>= 0x20000 and <= 0x3134F);

    /// <summary>
    /// The character difference between two lines when they are the same line read twice and it is
    /// below <paramref name="ceiling"/>, otherwise null.
    /// </summary>
    private static int? RereadCost(Line lhs, Line rhs, int ceiling, ref int budget)
    {
        ReadOnlySpan<Rune> left = lhs.Scalars, right = rhs.Scalars;
        int longer = Math.Max(left.Length, right.Length), shorter = Math.Min(left.Length, right.Length);
        // A cut-off title whose cut moved by a few characters.
        if ((left.StartsWith(right) || right.StartsWith(left)) && longer - shorter <= Math.Max(3, shorter / 4))
        {
            return longer - shorter < ceiling ? longer - shorter : null;
        }
        int characterLimit = Math.Min(Math.Max(2, longer / 5), ceiling - 1);
        if (EditDistance(left, right, characterLimit, ref budget) is { } distance) return distance;
        // One word misread, added or dropped.
        int wordLimit = Math.Min(longer, ceiling - 1);
        return wordLimit > characterLimit && Math.Min(lhs.Words.Length, rhs.Words.Length) >= 2
            && EditDistance<string>(lhs.Words, rhs.Words, 1, ref budget) is not null
            ? EditDistance(left, right, wordLimit, ref budget)
            : null;
    }

    /// <summary>
    /// Levenshtein distance, or null when it exceeds <paramref name="limit"/>. Only cells within the
    /// limit of the diagonal can lie on such a path, so no others are filled.
    /// </summary>
    private static int? EditDistance<T>(ReadOnlySpan<T> lhs, ReadOnlySpan<T> rhs, int limit, ref int budget)
        where T : IEquatable<T>
    {
        if (limit < 0 || Math.Abs(lhs.Length - rhs.Length) > limit) return null;
        int unreachable = limit + 1;
        var previous = new int[rhs.Length + 1];
        var current = new int[rhs.Length + 1];
        for (int column = 0; column <= rhs.Length; column++) previous[column] = Math.Min(column, unreachable);
        for (int row = 1; row <= lhs.Length; row++)
        {
            int first = Math.Max(1, row - limit), last = Math.Min(rhs.Length, row + limit);
            current[first - 1] = first == 1 ? Math.Min(row, unreachable) : unreachable;
            int rowMinimum = current[first - 1];
            budget -= Math.Max(0, last - first + 1);
            for (int column = first; column <= last; column++)
            {
                int change = previous[column - 1] + (lhs[row - 1].Equals(rhs[column - 1]) ? 0 : 1);
                int cell = Math.Min(Math.Min(change, unreachable), Math.Min(previous[column], current[column - 1]) + 1);
                current[column] = cell;
                rowMinimum = Math.Min(rowMinimum, cell);
            }
            // The next row reads one cell past this row's band.
            if (last < rhs.Length) current[last + 1] = unreachable;
            if (rowMinimum > limit || budget < 0) return null;
            (previous, current) = (current, previous);
        }
        return previous[rhs.Length] <= limit ? previous[rhs.Length] : null;
    }
}
