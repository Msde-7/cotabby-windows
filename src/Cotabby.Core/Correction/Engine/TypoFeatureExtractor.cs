using Cotabby.Core.Correction.Models;

namespace Cotabby.Core.Correction.Engine;

/// <summary>
/// Pure C# port of retype's <c>typo_model.py</c> feature builders: missing-space split,
/// productive-morphology guard, US/UK spelling-twin guard, and the 32-dimensional feature vector
/// consumed by the typo MLP.
/// </summary>
public static class TypoFeatureExtractor
{
    public const int FeatureDim = 32;

    private static readonly string[] EnMorphPrefixes =
    [
        "un", "re", "pre", "non", "sub", "anti", "auto", "semi", "over", "under",
        "out", "mis", "dis", "inter", "super", "trans", "hyper", "micro", "macro",
        "multi", "meta", "auto", "cyber", "tele", "pseudo", "proto", "counter",
    ];

    private static readonly string[] EnMorphSuffixes =
    [
        "ness", "less", "able", "ible", "ment", "tion", "sion", "ship", "hood",
        "like", "wise", "ward", "fold", "full", "ish", "ify", "ize", "ise",
        "ing", "ers", "est", "ist", "ism", "ity", "ous", "ive", "ful", "ly", "ed", "er", "es",
    ];

    private static readonly string[] HeProclitics =
    [
        "וה", "וב", "ול", "וכ", "ומ", "וש", "שב", "של", "שמ", "שכ", "שה", "כש", "לכ",
        "ו", "ה", "ב", "ל", "כ", "מ", "ש",
    ];

    private static readonly string[] EnTechSuffixes =
        ["db", "js", "ts", "py", "sql", "api", "cli", "sdk", "gpu", "cpu", "llm", "mcp", "ui", "os", "io"];

    private const string EnCodeLeadPrefixes = "acdfgkmpqrsvxeijuz";

    private static readonly (string Us, string Uk)[] UsUkSuffixTwins =
    [
        ("ization", "isation"), ("izations", "isations"), ("ize", "ise"),
        ("ized", "ised"), ("izes", "ises"), ("izing", "ising"), ("izer", "iser"),
        ("izers", "isers"), ("izable", "isable"), ("yze", "yse"), ("yzed", "ysed"),
        ("yzes", "yses"), ("yzing", "ysing"),
    ];

    public static bool IsUsUkSpellingTwin(string a, string b)
    {
        if (a.Length != b.Length) return false;
        foreach (var (usSuffix, ukSuffix) in UsUkSuffixTwins)
        {
            int len = usSuffix.Length;
            if (a.Length >= len + 4 && a[..^len] == b[..^len])
            {
                bool aUs = a.EndsWith(usSuffix, StringComparison.Ordinal);
                bool aUk = a.EndsWith(ukSuffix, StringComparison.Ordinal);
                bool bUs = b.EndsWith(usSuffix, StringComparison.Ordinal);
                bool bUk = b.EndsWith(ukSuffix, StringComparison.Ordinal);
                if ((aUs && bUk) || (aUk && bUs)) return true;
            }
        }
        return false;
    }

    /// <summary>Best two-word missing-space split as (min Zipf, left, right), or (0, "", "").</summary>
    public static (double Zipf, string Left, string Right) BestMissingSpaceSplit(
        string word, IReadOnlyDictionary<string, double> wordToZipf)
    {
        int n = word.Length;
        if (n < 4) return (0.0, "", "");
        double bestZ = 0.0;
        string bestA = "", bestB = "";
        for (int k = 2; k < n - 1; k++)
        {
            wordToZipf.TryGetValue(word[..k], out double za);
            if (za <= bestZ || (k == 2 && za < 4.6)) continue;
            wordToZipf.TryGetValue(word[k..], out double zb);
            if ((n - k) == 2 && zb < 4.6) continue;
            double m = za < zb ? za : zb;
            if (m > bestZ)
            {
                bestZ = m;
                bestA = word[..k];
                bestB = word[k..];
            }
        }
        return (bestZ, bestA, bestB);
    }

    public static double BestMissingSpaceSplitZipf(string word, IReadOnlyDictionary<string, double> wordToZipf) =>
        BestMissingSpaceSplit(word, wordToZipf).Zipf;

    /// <summary>True if word decomposes cleanly into a productive affix + real stem (or tech compound).</summary>
    public static bool IsValidMorphForm(
        string word, string layout, IReadOnlyDictionary<string, double> wordToZipf, bool skipCodeLeadPrefix = false)
    {
        int n = word.Length;
        if (layout == "us")
        {
            if (!skipCodeLeadPrefix && n >= 5 && n <= 8 && EnCodeLeadPrefixes.Contains(word[0])
                && Lookup(wordToZipf, word[1..]) >= 3.8)
            {
                return true;
            }
            foreach (string pre in EnMorphPrefixes)
            {
                int lp = pre.Length;
                if (n - lp >= 4 && word.StartsWith(pre, StringComparison.Ordinal)
                    && Lookup(wordToZipf, word[lp..]) >= 2.6)
                {
                    return true;
                }
            }
            foreach (string suf in EnMorphSuffixes)
            {
                int ls = suf.Length;
                if (n - ls >= 4 && word.EndsWith(suf, StringComparison.Ordinal))
                {
                    string stem = word[..^ls];
                    if (suf == "ing" && n >= 7 && stem.EndsWith('e') && stem.Length >= 4
                        && !"aeiouy".Contains(stem[^2])
                        && Lookup(wordToZipf, word) == 0.0
                        && Lookup(wordToZipf, stem) >= 3.5
                        && Lookup(wordToZipf, stem[..^1] + "ing") >= 3.8)
                    {
                        continue;
                    }
                    if (Lookup(wordToZipf, stem) >= 2.6 || Lookup(wordToZipf, stem + "e") >= 2.8) return true;
                }
            }
            foreach (string ts in EnTechSuffixes)
            {
                int lt = ts.Length;
                if (n - lt >= 3 && word.EndsWith(ts, StringComparison.Ordinal)
                    && Lookup(wordToZipf, word[..^lt]) >= 2.4)
                {
                    return true;
                }
            }
        }
        else if (layout == "il")
        {
            foreach (string pre in HeProclitics)
            {
                int lp = pre.Length;
                if (n - lp >= 3 && word.StartsWith(pre, StringComparison.Ordinal))
                {
                    if (pre == "מ" && n >= 5 && word[1] == 'ב'
                        && Lookup(wordToZipf, word[1..]) >= 5.0
                        && Lookup(wordToZipf, word[2..]) >= 4.5)
                    {
                        continue;
                    }
                    if (Lookup(wordToZipf, word[lp..]) >= 2.6) return true;
                }
            }
        }
        return false;
    }

    private static double Lookup(IReadOnlyDictionary<string, double> map, string key) =>
        map.TryGetValue(key, out double value) ? value : 0.0;

    /// <summary>Computes the 32-dimensional feature vector for typed -> c1.</summary>
    public static float[] Extract(
        string typed, string layout, string c1, double z1, in AlignResult al1,
        string? c2, double z2, in AlignResult? al2, int closeCands, double curZipf,
        CharacterGruModel charLm, IReadOnlyDictionary<string, double> wordToZipf)
    {
        double curLm = charLm.MeanLogProb(typed);
        double candLm = charLm.MeanLogProb(c1);
        double deltaLm = candLm - curLm;
        double lenT = typed.Length;
        double lenC = c1.Length;
        double costPerChar = al1.Cost / Math.Max(1.0, lenC);
        double dlPerChar = al1.DlOps / Math.Max(1.0, lenC);
        double rs1 = KeyboardAligner.RankScore(z1, al1);
        double costMargin, jointMargin, secondZ;
        if (al2 is { } secondAlign && c2 is not null)
        {
            double rs2 = KeyboardAligner.RankScore(z2, secondAlign);
            costMargin = Math.Min(6.0, secondAlign.Cost - al1.Cost);
            jointMargin = Math.Min(8.0, rs1 - rs2);
            secondZ = z2;
        }
        else
        {
            costMargin = 6.0;
            jointMargin = 8.0;
            secondZ = 0.0;
        }

        double splitZ = BestMissingSpaceSplitZipf(typed, wordToZipf);
        double morph = IsValidMorphForm(typed, layout, wordToZipf) ? 1.0 : 0.0;
        double firstMatch = typed.Length > 0 && c1.Length > 0 && typed[0] == c1[0] ? 1.0 : 0.0;
        double lastMatch = typed.Length > 0 && c1.Length > 0 && typed[^1] == c1[^1] ? 1.0 : 0.0;

        return
        [
            (float)lenT,
            (float)lenC,
            (float)(lenT - lenC),
            (float)curZipf,
            (float)z1,
            (float)curLm,
            (float)candLm,
            (float)deltaLm,
            (float)al1.Cost,
            (float)costPerChar,
            al1.DlOps,
            (float)dlPerChar,
            al1.SubAdj,
            al1.SubFar,
            al1.InsDblAdj,
            al1.InsAdj,
            al1.InsEcho,
            al1.InsFar,
            al1.DelCnt,
            al1.DelDbl,
            al1.SwapXhand,
            al1.SwapShand,
            al1.Rot3Cnt,
            al1.SofitCnt,
            (float)firstMatch,
            (float)lastMatch,
            (float)costMargin,
            (float)jointMargin,
            (float)secondZ,
            (float)Math.Min(closeCands, 10),
            (float)splitZ,
            (float)morph,
        ];
    }
}
