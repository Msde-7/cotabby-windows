namespace Cotabby.Core.Correction.Engine;

/// <summary>Breakdown of the cheapest physical-keyboard alignment of typed to target.</summary>
public readonly record struct AlignResult(
    double Cost,
    int DlOps,
    int SubAdj,
    int SubFar,
    int InsDblAdj,
    int InsAdj,
    int InsEcho,
    int InsFar,
    int DelCnt,
    int DelDbl,
    int SwapXhand,
    int SwapShand,
    int Rot3Cnt,
    int SofitCnt);

/// <summary>
/// Pure C# port of retype's <c>keyboard_align.py</c>: an exact keyboard-aware weighted
/// Damerau-Levenshtein alignment with physical key distances, same-hand transposition costs,
/// Hebrew final-form substitution costs, and 3-character cyclic rollover.
/// </summary>
public static class KeyboardAligner
{
    private const int OpMatch = 0;
    private const int OpSubAdj = 1;
    private const int OpSubFar = 2;
    private const int OpSofit = 3;
    private const int OpInsDbl = 4;
    private const int OpInsEcho = 5;
    private const int OpInsAdj = 6;
    private const int OpInsFar = 7;
    private const int OpDelDbl = 8;
    private const int OpDel = 9;
    private const int OpSwapXh = 10;
    private const int OpSwapSh = 11;
    private const int OpRot3 = 12;

    private static readonly Dictionary<string, Dictionary<char, (int R, double C)>> KeyPos = new()
    {
        ["us"] = BuildPos("qwertyuiop", "asdfghjkl;", "zxcvbnm,./"),
        ["il"] = BuildPos("/'קראטוןםפ", "שדגכעיחלךף", "זסבהנמצתץ."),
    };

    private static readonly Dictionary<string, Dictionary<char, int>> KeyHand = new()
    {
        ["us"] = BuildHand("qwertasdfgzxcvb", "yuiophjkl;nm,./"),
        ["il"] = BuildHand("/'קראשדגכעזסבהנ", "טוןםפיחלךףמצתץ."),
    };

    private static readonly Dictionary<string, Dictionary<(char, char), double>> DistTables = new()
    {
        ["us"] = BuildDistTable("us"),
        ["il"] = BuildDistTable("il"),
    };

    private static readonly HashSet<(char, char)> HeSofitPairs =
    [
        ('מ', 'ם'), ('ם', 'מ'), ('נ', 'ן'), ('ן', 'נ'), ('צ', 'ץ'), ('ץ', 'צ'),
        ('פ', 'ף'), ('ף', 'פ'), ('כ', 'ך'), ('ך', 'כ'),
    ];

    /// <summary>Curated modern English tech vocabulary that predates wordfreq snapshots.</summary>
    public static IReadOnlyDictionary<string, double> ModernEnSupplement { get; } = new Dictionary<string, double>
    {
        ["anthropic"] = 3.8, ["chatgpt"] = 3.8, ["chromadb"] = 3.8, ["clickhouse"] = 3.8,
        ["deepseek"] = 3.8, ["dependabot"] = 3.8, ["elevenlabs"] = 3.8, ["excalidraw"] = 3.8,
        ["fastapi"] = 3.8, ["huggingface"] = 3.8, ["langchain"] = 3.8, ["langgraph"] = 3.8,
        ["llamaindex"] = 3.8, ["midjourney"] = 3.8, ["nextjs"] = 3.8, ["notebooklm"] = 3.8,
        ["ollama"] = 3.8, ["openai"] = 3.8, ["openrouter"] = 3.8, ["posthog"] = 3.8,
        ["supabase"] = 3.8, ["sveltekit"] = 3.8, ["tailwindcss"] = 3.8, ["turborepo"] = 3.8,
        ["vercel"] = 3.8,
    };

    private static Dictionary<char, (int R, double C)> BuildPos(string row0, string row1, string row2)
    {
        var result = new Dictionary<char, (int, double)>();
        string[] rows = [row0, row1, row2];
        for (int r = 0; r < rows.Length; r++)
        {
            for (int c = 0; c < rows[r].Length; c++) result[rows[r][c]] = (r, c + r * 0.5);
        }
        return result;
    }

    private static Dictionary<char, int> BuildHand(string left, string right)
    {
        var result = new Dictionary<char, int>();
        foreach (char ch in left) result[ch] = 0;
        foreach (char ch in right) result[ch] = 1;
        return result;
    }

    private static Dictionary<(char, char), double> BuildDistTable(string layout)
    {
        var pos = KeyPos[layout];
        var table = new Dictionary<(char, char), double>();
        foreach (var (a, pa) in pos)
        {
            foreach (var (b, pb) in pos)
            {
                double dr = pa.R - pb.R;
                double dc = pa.C - pb.C;
                table[(a, b)] = Math.Sqrt(dr * dr + dc * dc);
            }
        }
        return table;
    }

    /// <summary>Euclidean physical key distance on the given layout, or 9.9 for unknown keys.</summary>
    public static double KeyDistance(char a, char b, string layout)
    {
        if (a == b) return 0.0;
        if (!KeyPos.TryGetValue(layout, out var pos)) return 9.9;
        if (!pos.TryGetValue(a, out var pa) || !pos.TryGetValue(b, out var pb)) return 9.9;
        double dr = pa.R - pb.R;
        double dc = pa.C - pb.C;
        return Math.Sqrt(dr * dr + dc * dc);
    }

    private static double Distance(
        Dictionary<(char, char), double> table, Dictionary<char, int> hand, char a, char b, double fallback = 9.9) =>
        table.TryGetValue((a, b), out double d) ? d : fallback;

    /// <summary>
    /// Exact keyboard-aware weighted Damerau-Levenshtein DP. Returns the minimum physical
    /// keystroke error cost and the exact edit breakdown transforming target into typed.
    /// </summary>
    public static AlignResult Align(string typed, string target, string layout)
    {
        int n = typed.Length;
        int m = target.Length;
        var distTbl = DistTables.TryGetValue(layout, out var dt) ? dt : [];
        var handTbl = KeyHand.TryGetValue(layout, out var ht) ? ht : [];
        bool isIl = layout == "il";

        var dp = new double[n + 1, m + 1];
        var bp = new byte[n + 1, m + 1];
        dp[0, 0] = 0.0;

        // Base cases: leading omissions (target chars missing from typed).
        for (int j = 1; j <= m; j++)
        {
            bool isDbl = (j >= 2 && target[j - 1] == target[j - 2]) || (j < m && target[j - 1] == target[j]);
            double c = isDbl ? 0.48 : 1.12;
            dp[0, j] = dp[0, j - 1] + c;
            bp[0, j] = (byte)(isDbl ? OpDelDbl : OpDel);
        }

        // Base cases: leading insertions (extra typed chars before target[0]).
        for (int i = 1; i <= n; i++)
        {
            char ch = typed[i - 1];
            double c;
            int op;
            if (i >= 2 && ch == typed[i - 2]) { c = 0.45; op = OpInsEcho; }
            else if (m > 0 && Distance(distTbl, handTbl, ch, target[0], 9.9) <= 1.45) { c = 0.58; op = OpInsAdj; }
            else if (i == 1 && m >= 2 && target[1..Math.Min(m, 4)].Contains(ch)) { c = 0.68; op = OpInsEcho; }
            else { c = 1.55; op = OpInsFar; }
            dp[i, 0] = dp[i - 1, 0] + c;
            bp[i, 0] = (byte)op;
        }

        for (int i = 1; i <= n; i++)
        {
            char tc = typed[i - 1];
            for (int j = 1; j <= m; j++)
            {
                char wc = target[j - 1];
                double best;
                int bestOp;

                // 1) Match / substitution.
                if (tc == wc)
                {
                    best = dp[i - 1, j - 1];
                    bestOp = OpMatch;
                }
                else
                {
                    double subC;
                    int subOp;
                    if (isIl && HeSofitPairs.Contains((tc, wc)))
                    {
                        subC = 0.35;
                        subOp = OpSofit;
                    }
                    else
                    {
                        double d = Distance(distTbl, handTbl, tc, wc, 9.9);
                        if (d <= 1.05) { subC = 0.55; subOp = OpSubAdj; }
                        else if (d <= 1.45) { subC = 0.78; subOp = OpSubAdj; }
                        else if (d <= 2.15) { subC = 1.40; subOp = OpSubFar; }
                        else { subC = 2.15; subOp = OpSubFar; }
                    }
                    best = dp[i - 1, j - 1] + subC;
                    bestOp = subOp;
                }

                // 2) Insertion (extra typed char between target[j-1] and target[j]).
                char prevPhys = i >= 2 && (bp[i - 1, j] == OpSwapXh || bp[i - 1, j] == OpSwapSh)
                    ? typed[i - 2]
                    : target[j - 1];
                double dPrev = Distance(distTbl, handTbl, tc, prevPhys, 9.9);
                double dNext = j < m ? Distance(distTbl, handTbl, tc, target[j], 9.9) : 9.9;
                double insC;
                int insOp;
                if (j < m && prevPhys != target[j] && dPrev <= 1.45 && dNext <= 1.45
                    && tc != prevPhys && tc != target[j])
                {
                    insC = 0.38; insOp = OpInsDbl;
                }
                else if ((i >= 2 && tc == typed[i - 2]) || tc == target[j - 1])
                {
                    insC = 0.45; insOp = OpInsEcho;
                }
                else if (dPrev <= 1.45 || dNext <= 1.45)
                {
                    insC = 0.58; insOp = OpInsAdj;
                }
                else if ((i >= 3 && tc == typed[i - 3])
                    || (j >= 2 && tc == target[j - 2])
                    || (j + 1 < m && tc == target[j + 1])
                    || (j + 2 < m && tc == target[j + 2]))
                {
                    insC = 0.68; insOp = OpInsEcho;
                }
                else
                {
                    insC = 1.55; insOp = OpInsFar;
                }
                double candIns = dp[i - 1, j] + insC;
                if (candIns < best) { best = candIns; bestOp = insOp; }

                // 3) Deletion / omission (missing target[j-1]).
                bool isDbl = (j >= 2 && wc == target[j - 2]) || (j < m && wc == target[j]);
                double delC;
                int delOp;
                if (isDbl) { delC = 0.48; delOp = OpDelDbl; }
                else if (1 < j && j < m) { delC = 0.85; delOp = OpDel; }
                else { delC = 1.12; delOp = OpDel; }
                double candDel = dp[i, j - 1] + delC;
                if (candDel < best) { best = candDel; bestOp = delOp; }

                // 4) Adjacent transposition / rollover (ab -> ba).
                if (i >= 2 && j >= 2 && tc == target[j - 2] && typed[i - 2] == wc && tc != wc)
                {
                    int h1 = handTbl.TryGetValue(tc, out int ha) ? ha : -1;
                    int h2 = handTbl.TryGetValue(wc, out int hb) ? hb : -2;
                    bool xh = h1 != h2;
                    double swC = xh ? 0.42 : 0.58;
                    double candSw = dp[i - 2, j - 2] + swC;
                    if (candSw < best) { best = candSw; bestOp = xh ? OpSwapXh : OpSwapSh; }
                }

                // 5) 3-char cyclic rollover (abc -> bca or cab).
                if (i >= 3 && j >= 3)
                {
                    char t0 = typed[i - 3], t1 = typed[i - 2], t2 = tc;
                    char w0 = target[j - 3], w1 = target[j - 2], w2 = wc;
                    if ((t0 == w1 && t1 == w2 && t2 == w0) || (t0 == w2 && t1 == w0 && t2 == w1))
                    {
                        double candR3 = dp[i - 3, j - 3] + 0.92;
                        if (candR3 < best) { best = candR3; bestOp = OpRot3; }
                    }
                }

                dp[i, j] = best;
                bp[i, j] = (byte)bestOp;
            }
        }

        // Backtrack optimal alignment to extract exact operation counts.
        int pi = n, pj = m;
        int dlOps = 0, subAdj = 0, subFar = 0, sofitCnt = 0;
        int insDblAdj = 0, insAdj = 0, insEcho = 0, insFar = 0;
        int delCnt = 0, delDbl = 0;
        int swapXhand = 0, swapShand = 0, rot3Cnt = 0;
        while (pi > 0 || pj > 0)
        {
            int op = bp[pi, pj];
            switch (op)
            {
                case OpMatch: pi--; pj--; break;
                case OpSubAdj: subAdj++; dlOps++; pi--; pj--; break;
                case OpSubFar: subFar++; dlOps++; pi--; pj--; break;
                case OpSofit: sofitCnt++; dlOps++; pi--; pj--; break;
                case OpInsDbl: insDblAdj++; dlOps++; pi--; break;
                case OpInsEcho: insEcho++; dlOps++; pi--; break;
                case OpInsAdj: insAdj++; dlOps++; pi--; break;
                case OpInsFar: insFar++; dlOps++; pi--; break;
                case OpDelDbl: delDbl++; delCnt++; dlOps++; pj--; break;
                case OpDel: delCnt++; dlOps++; pj--; break;
                case OpSwapXh: swapXhand++; dlOps++; pi -= 2; pj -= 2; break;
                case OpSwapSh: swapShand++; dlOps++; pi -= 2; pj -= 2; break;
                case OpRot3: rot3Cnt++; dlOps += 2; pi -= 3; pj -= 3; break;
                default: pi = 0; pj = 0; break;
            }
        }

        return new AlignResult(
            Cost: Math.Round(dp[n, m], 4, MidpointRounding.ToEven),
            DlOps: dlOps,
            SubAdj: subAdj,
            SubFar: subFar,
            InsDblAdj: insDblAdj,
            InsAdj: insAdj,
            InsEcho: insEcho,
            InsFar: insFar,
            DelCnt: delCnt,
            DelDbl: delDbl,
            SwapXhand: swapXhand,
            SwapShand: swapShand,
            Rot3Cnt: rot3Cnt,
            SofitCnt: sofitCnt);
    }

    /// <summary>Combined Zipf and alignment-quality rank score used to order candidates.</summary>
    public static double RankScore(double candZipf, in AlignResult alignment) =>
        candZipf * 0.60 - alignment.Cost * 1.55;
}
