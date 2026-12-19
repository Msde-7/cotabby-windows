using System.Diagnostics;
using System.Globalization;
using Cotabby.Core.Correction;
using Cotabby.Core.Correction.Engine;

namespace Cotabby.Tools.CorrectionBench;

/// <summary>
/// Measures the pure-C# retype correction runtime against the architecture latency budgets:
/// CharGRU ≤ 0.5 ms, typo gate ≤ 4 ms, total typical ≤ 5 ms, ContextGRU pass ≤ 5 ms.
/// Exit code is non-zero when a budget is exceeded and --enforce is passed.
/// </summary>
internal static class Program
{
    private static readonly string[] EnglishWords =
    [
        "subordinate", "unfortunate", "comprehensive", "economics", "experiment",
        "meaningful", "understand", "retention", "implementation", "configuration",
        "infrastructure", "application", "keyboard", "window", "correction", "neural",
    ];

    private static readonly string[] EnglishTypos =
    [
        "usbortiidnate", "unfortuante", "comprehesnive", "enconmiscs", "epxerienmt",
        "menaingulf", "usnderstsand", "retnetion", "subordinate", "economics", "wrier",
        "configuration", "implmentation", "definately", "recieve", "teh",
    ];

    private static readonly string[] HebrewWords = ["שלום", "מצחיק", "אופטימיזציה", "מקלדת", "תוכנה", "מחשב", "מילים"];
    private static readonly string[] HebrewTypos = ["מחצחיק", "אופטעימיזציה", "מצחיק", "שלום", "תודה", "מילים"];

    private static int Main(string[] args)
    {
        bool enforce = args.Contains("--enforce", StringComparer.Ordinal);
        string? resources = null;
        int idx = Array.IndexOf(args, "--resources");
        if (idx >= 0 && idx + 1 < args.Length) resources = args[idx + 1];

        var engine = new RetypeCorrectionEngine(resources);
        var total = Stopwatch.StartNew();
        engine.Start();
        engine.StartAsync().GetAwaiter().GetResult();
        total.Stop();
        if (!engine.IsReady("us") || !engine.IsReady("il"))
        {
            Console.Error.WriteLine($"Failed to load correction models: us={engine.GetFailure("us")} il={engine.GetFailure("il")}");
            return 2;
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Cold model+index build (both layouts): {total.Elapsed.TotalMilliseconds:F0} ms"));
        var us = engine.TryGetEngine("us")!;
        var il = engine.TryGetEngine("il")!;
        var decisions = engine.Decisions;

        // Warm up caches, JIT, and the skip-bigram index.
        foreach (string w in EnglishWords) decisions.DecideWord("us", w);
        foreach (string w in EnglishTypos) decisions.DecideWord("us", w);
        foreach (string w in HebrewWords) decisions.DecideWord("il", w);
        foreach (string w in HebrewTypos) decisions.DecideWord("il", w);
        us.CharLm.MeanLogProb("warmup");
        il.CharLm.MeanLogProb("שלום");

        var failures = new List<string>();
        void Budget(string name, double ms, double budgetMs, bool enforceBudget = true)
        {
            bool ok = ms <= budgetMs;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{name,-38} {ms,8:F3} ms  (budget {(enforceBudget ? "≤ " : "")}{budgetMs:F2} ms){(enforceBudget ? (ok ? "  PASS" : "  FAIL") : "")}"));
            if (enforceBudget && !ok) failures.Add($"{name}: {ms:F3} ms > {budgetMs:F2} ms");
        }

        double charEn = MeasureMs(500, i => us.CharLm.MeanLogProb(EnglishWords[i % EnglishWords.Length] + (char)('a' + (i / EnglishWords.Length) % 26) + (char)('a' + (i / (EnglishWords.Length * 26)) % 26)));
        double charHe = MeasureMs(500, i => il.CharLm.MeanLogProb(HebrewWords[i % HebrewWords.Length] + (char)('א' + (i / HebrewWords.Length) % 22) + (char)('א' + (i / (HebrewWords.Length * 22)) % 22)));
        Budget("CharGRU mean_log_prob (en)", charEn, 0.5);
        Budget("CharGRU mean_log_prob (he)", charHe, 0.5);

        double typoGateEn = MeasureMs(500, i => decisions.DecideWord("us", EnglishTypos[i % EnglishTypos.Length]));
        double typoGateHe = MeasureMs(500, i => decisions.DecideWord("il", HebrewTypos[i % HebrewTypos.Length]));
        Budget("Typo gate decision (en)", typoGateEn, 4.0);
        Budget("Typo gate decision (he)", typoGateHe, 4.0);
        Budget("Total typical word decision (max)", Math.Max(typoGateEn, typoGateHe), 5.0);

        var usContext = engine.Models.TryGet("us")!.ContextLm;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        double contextMs = MeasureMs(50, _ =>
        {
            usContext.ScoreCandidates(["the", "quick", "brown"], ["fox", "jumps", "over", "lazy", "dog"], ["now"]);
        }, warmup: 5);
        Budget("ContextGRU 5-candidate pass (en)", contextMs, 5.0);

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Working set: {Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0):F1} MB, managed heap: {GC.GetTotalMemory(false) / (1024.0 * 1024.0):F1} MB"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Samples: en mean={us.CharLm.MeanLogProb("subordinate"):F3}, il mean={il.CharLm.MeanLogProb("שלום"):F3}, decision={decisions.DecideWord("us", "usbortiidnate")}"));

        if (enforce && failures.Count > 0)
        {
            Console.Error.WriteLine("Budget failures: " + string.Join("; ", failures));
            return 1;
        }
        return 0;
    }

    private static double MeasureMs(int iterations, Action<int> action, int warmup = 50)
    {
        for (int i = 0; i < warmup; i++) action(i);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++) action(i);
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds / iterations;
    }

    private static double MeasureMs<T>(int iterations, Func<int, T> action, int warmup = 50)
    {
        for (int i = 0; i < warmup; i++) action(i);
        var sw = Stopwatch.StartNew();
        T last = default!;
        for (int i = 0; i < iterations; i++) last = action(i);
        sw.Stop();
        GC.KeepAlive(last);
        return sw.Elapsed.TotalMilliseconds / iterations;
    }
}
