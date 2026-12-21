using System.Globalization;
using Cotabby.Core.Correction.Models;

namespace Cotabby.Core.Correction.Engine;

/// <summary>
/// The deterministic stages of retype's <c>suggest_minor_typo</c>, which run before the neural
/// noisy-channel gate: a curated English misspelling table, single-character repetition,
/// adjacent-character transposition and single-character omission candidates. Each stage keeps
/// retype's Zipf and character-LM thresholds and its competitor-gap checks, so the
/// zero-false-positive posture is preserved.
/// </summary>
public static class DeterministicTypoStages
{
    private const string EnAlphabet = "abcdefghijklmnopqrstuvwxyz";
    private const string HeAlphabet = "אבגדהוזחטיכךלמםנןסעפףצץקרשת";
    private const string HebrewProcliticDoubles = "בהלמוש";

    private static readonly Dictionary<string, string> EnglishMisspellings = new(StringComparer.Ordinal)
    {
        ["aafaik"] = "afaik",
        ["aasap"] = "asap",
        ["accomodate"] = "accommodate",
        ["achievment"] = "achievement",
        ["adress"] = "address",
        ["afaikk"] = "afaik",
        ["agressive"] = "aggressive",
        ["apparantly"] = "apparently",
        ["arguement"] = "argument",
        ["becuase"] = "because",
        ["begining"] = "beginning",
        ["buisness"] = "business",
        ["bussiness"] = "business",
        ["clouflare"] = "cloudflare",
        ["comming"] = "coming",
        ["commited"] = "committed",
        ["commitee"] = "committee",
        ["concious"] = "conscious",
        ["definately"] = "definitely",
        ["definitly"] = "definitely",
        ["developement"] = "development",
        ["dilema"] = "dilemma",
        ["dillema"] = "dilemma",
        ["disapoint"] = "disappoint",
        ["disapointed"] = "disappointed",
        ["dissapeared"] = "disappeared",
        ["dissappear"] = "disappear",
        ["embarass"] = "embarrass",
        ["embarassing"] = "embarrassing",
        ["enviroment"] = "environment",
        ["exagerate"] = "exaggerate",
        ["existance"] = "existence",
        ["ffwiw"] = "fwiw",
        ["foriegn"] = "foreign",
        ["freind"] = "friend",
        ["gaurantee"] = "guarantee",
        ["goverment"] = "government",
        ["guarentee"] = "guarantee",
        ["harrass"] = "harass",
        ["harrassment"] = "harassment",
        ["iiirc"] = "iirc",
        ["iiiuc"] = "iiuc",
        ["iimho"] = "imho",
        ["immediatly"] = "immediately",
        ["independant"] = "independent",
        ["knowledgable"] = "knowledgeable",
        ["llmao"] = "lmao",
        ["maintainance"] = "maintenance",
        ["maintenace"] = "maintenance",
        ["maintenence"] = "maintenance",
        ["managment"] = "management",
        ["milennium"] = "millennium",
        ["millenium"] = "millennium",
        ["mispell"] = "misspell",
        ["mispelled"] = "misspelled",
        ["necesary"] = "necessary",
        ["neccessary"] = "necessary",
        ["noticable"] = "noticeable",
        ["occassion"] = "occasion",
        ["occassionally"] = "occasionally",
        ["occured"] = "occurred",
        ["occurence"] = "occurrence",
        ["occuring"] = "occurring",
        ["occurrance"] = "occurrence",
        ["persistant"] = "persistent",
        ["persue"] = "pursue",
        ["posession"] = "possession",
        ["poweful"] = "powerful",
        ["prefered"] = "preferred",
        ["priviledge"] = "privilege",
        ["profesional"] = "professional",
        ["publically"] = "publicly",
        ["realy"] = "really",
        ["reccommend"] = "recommend",
        ["recieve"] = "receive",
        ["recieved"] = "received",
        ["recieving"] = "receiving",
        ["recomend"] = "recommend",
        ["refered"] = "referred",
        ["restaraunt"] = "restaurant",
        ["seperate"] = "separate",
        ["seperated"] = "separated",
        ["seperately"] = "separately",
        ["succeded"] = "succeeded",
        ["succesful"] = "successful",
        ["succinet"] = "succinct",
        ["sucessful"] = "successful",
        ["suprise"] = "surprise",
        ["suprised"] = "surprised",
        ["thier"] = "their",
        ["thse"] = "these",
        ["tommorrow"] = "tomorrow",
        ["tomorow"] = "tomorrow",
        ["trully"] = "truly",
        ["ture"] = "true",
        ["untill"] = "until",
        ["verificable"] = "verifiable",
        ["wierd"] = "weird",
        ["writting"] = "writing",
    };

    /// <summary>One deterministic fix: the corrected core (cased like the input) and its evidence.</summary>
    public readonly record struct Fix(string CorrectedCore, string Kind, string Reason, double Zipf);

    /// <summary>
    /// Runs retype's deterministic stages for a committed word core. Returns null when no stage
    /// fires, leaving the word to the neural gate.
    /// </summary>
    /// <param name="core">The word with outer punctuation removed, in its typed case.</param>
    /// <param name="low">The core for scoring: lowercase for US, unchanged for Hebrew.</param>
    public static Fix? TryFix(
        string layout, string core, string low, bool isTitle, double curZipf, TypoEngine engine)
    {
        if (layout is not ("us" or "il") || low.Length < 3 || low.Length > 48) return null;

        double Zipf(string word) => engine.Lexicon.SingleTokenZipf(word);
        var charLm = engine.CharLm;

        // A curated list of classic misspellings is unambiguous and needs no candidate scoring.
        if (layout == "us" && EnglishMisspellings.TryGetValue(low, out string? spelled)
            && spelled != low && !(isTitle && low == "ture"))
        {
            double zipf = Zipf(spelled);
            double deltaLm = charLm.MeanLogProb(spelled) - charLm.MeanLogProb(low);
            return new Fix(ApplyCase(spelled, isTitle), "spell", Reason("spell", curZipf, zipf, deltaLm), zipf);
        }

        // Ultra-conservative 3-character missing-double-letter recovery ('lok' -> 'look').
        if (layout == "us" && low.Length == 3 && curZipf <= 3.35)
        {
            var doubles = new List<(double Zipf, string Word)>(3);
            for (int i = 0; i < 3; i++)
            {
                string candidate = low[..i] + low[i] + low[i..];
                double zipf = Zipf(candidate);
                if (zipf >= 5.3) doubles.Add((zipf, candidate));
            }
            if (doubles.Count > 0)
            {
                doubles.Sort((a, b) => b.Zipf.CompareTo(a.Zipf));
                var best = doubles[0];
                if ((doubles.Count == 1 || best.Zipf - doubles[1].Zipf >= 1.3)
                    && best.Zipf - curZipf >= 2.65)
                {
                    double deltaLm = charLm.MeanLogProb(best.Word) - charLm.MeanLogProb(low);
                    if (deltaLm >= 0.95)
                    {
                        return new Fix(
                            ApplyCase(best.Word, isTitle), "omit",
                            Reason("omit", curZipf, best.Zipf, deltaLm), best.Zipf);
                    }
                }
            }
        }

        // Candidate sets: one repeated character removed, one adjacent pair swapped.
        var repeated = new HashSet<string>(StringComparer.Ordinal);
        var swapped = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < low.Length - 1; i++)
        {
            if (low[i] == low[i + 1])
            {
                // Two-letter Hebrew proclitics legitimately double the first letter.
                if (layout == "il" && i == 0 && HebrewProcliticDoubles.Contains(low[0])
                    && (low.Length < 3 || low[2] != low[0]))
                {
                    continue;
                }
                repeated.Add(low[..i] + low[(i + 1)..]);
            }
            else
            {
                swapped.Add(low[..i] + low[i + 1] + low[i] + low[(i + 2)..]);
            }
        }
        repeated.Remove(low);
        swapped.Remove(low);

        // Candidate set: one letter inserted anywhere, for rare or unattested words.
        var omitted = new HashSet<string>(StringComparer.Ordinal);
        string alphabet = layout == "us" ? EnAlphabet : HeAlphabet;
        if (low.Length >= 4 && curZipf <= 2.2)
        {
            for (int i = 0; i <= low.Length; i++)
            {
                string before = low[..i];
                string after = low[i..];
                foreach (char letter in alphabet) omitted.Add(before + letter + after);
            }
            omitted.Remove(low);
        }

        bool hasTriple = false;
        for (int i = 0; i < low.Length - 2; i++)
        {
            if (low[i] == low[i + 1] && low[i + 1] == low[i + 2])
            {
                hasTriple = true;
                break;
            }
        }
        bool tripleOk = hasTriple && curZipf <= 1.6;

        // Retype's thresholds for the repetition/transposition stage.
        double minZipf = low.Length switch
        {
            3 => 4.6,
            >= 8 when curZipf == 0 => 2.4,
            7 when curZipf == 0 => 2.95,
            4 when layout == "us" && curZipf == 0 => 5.0,
            5 when layout == "us" && curZipf == 0 => 4.7,
            _ => 3.5,
        };
        double minZipfOverCurrent = low.Length == 3 ? 3.2 : 2.6;
        double minDeltaLm;
        if (curZipf == 0 || tripleOk)
        {
            if (layout == "us" && curZipf == 0 && !hasTriple && low.Length == 4) minDeltaLm = 1.00;
            else if (layout == "us" && curZipf == 0 && !hasTriple && low.Length == 5) minDeltaLm = 0.48;
            else minDeltaLm = Math.Max(0.08, 0.70 / low.Length);
        }
        else
        {
            minDeltaLm = 0.45;
        }
        // An attested word needs a top-tier target and a clear LM gain to be overwritten.
        if (layout == "us" && curZipf > 0 && !tripleOk)
        {
            if (low.Length <= 6)
            {
                minZipf = Math.Max(minZipf, 6.0);
                minZipfOverCurrent = Math.Max(minZipfOverCurrent, 4.0);
                minDeltaLm = Math.Max(minDeltaLm, 1.35);
            }
            else
            {
                minZipf = Math.Max(minZipf, 4.7);
                minZipfOverCurrent = Math.Max(minZipfOverCurrent, 3.5);
                minDeltaLm = Math.Max(minDeltaLm, 0.50);
            }
        }
        if (layout == "il")
        {
            minZipf = Math.Max(minZipf, 3.7);
            minDeltaLm = Math.Max(minDeltaLm, curZipf == 0 ? 0.38 : 0.50);
        }

        var pick = Pick(
            repeated.Concat(swapped), minZipf, 1.0, minZipfOverCurrent, minDeltaLm,
            low, curZipf, charLm, Zipf);
        string kind = "";
        if (pick is { } repetitionOrSwap)
        {
            kind = repeated.Contains(repetitionOrSwap.Word) ? "repeat" : "swap";

            // An ambiguous 4-character rollover saves the guess for context.
            if (layout == "us" && low.Length == 4 && curZipf == 0
                && swapped.Contains(repetitionOrSwap.Word) && HasPlausibleDoubleSwap(low, repetitionOrSwap.Zipf, Zipf))
            {
                return null;
            }

            // A clean omission candidate at least as frequent as the swap means the intent is
            // ambiguous ('neded' -> 'ended' vs 'needed'), so abstain.
            if (kind == "swap" && layout == "us" && omitted.Count > 0)
            {
                foreach (string candidate in omitted)
                {
                    if (Zipf(candidate) >= repetitionOrSwap.Zipf
                        && charLm.MeanLogProb(candidate) >= -2.35)
                    {
                        return null;
                    }
                }
            }

            return new Fix(
                ApplyCase(repetitionOrSwap.Word, isTitle), kind,
                Reason(kind, curZipf, repetitionOrSwap.Zipf, repetitionOrSwap.DeltaLm),
                repetitionOrSwap.Zipf);
        }

        // Omission stage: a single missing letter.
        if (omitted.Count > 0)
        {
            double minZipfOmit;
            if (low.Length >= 7 && curZipf == 0) minZipfOmit = 2.9;
            else if (low.Length == 4) minZipfOmit = layout == "us" ? 5.0 : 4.5;
            else if (low.Length == 5) minZipfOmit = layout == "us" ? 4.8 : 3.8;
            else minZipfOmit = 3.5;
            double minZipfOverOmit = 2.8;
            double minDeltaLmOmit;
            if (layout == "us" && curZipf == 0 && low.Length <= 5)
            {
                minDeltaLmOmit = low.Length == 4 ? 0.45 : 0.40;
            }
            else
            {
                minDeltaLmOmit = curZipf > 0 ? 0.45 : 0.18;
            }
            if (layout == "us" && curZipf > 0)
            {
                if (low.Length <= 5)
                {
                    minZipfOmit = Math.Max(minZipfOmit, low.Length == 5 && !isTitle ? 5.9 : 6.0);
                    minZipfOverOmit = Math.Max(minZipfOverOmit, 3.9);
                    minDeltaLmOmit = Math.Max(minDeltaLmOmit, 0.60);
                }
                else
                {
                    minZipfOmit = Math.Max(minZipfOmit, 5.0);
                    minZipfOverOmit = Math.Max(minZipfOverOmit, 3.5);
                    minDeltaLmOmit = Math.Max(minDeltaLmOmit, 0.50);
                }
            }
            if (layout == "il")
            {
                minZipfOmit = Math.Max(minZipfOmit, 4.6);
                minDeltaLmOmit = Math.Max(minDeltaLmOmit, 0.45);
            }

            var picked = Pick(
                omitted, minZipfOmit, 1.3, minZipfOverOmit, minDeltaLmOmit,
                low, curZipf, charLm, Zipf);
            if (picked is { } omission && (swapped.Count > 0 || repeated.Count > 0))
            {
                double rivalZipf = 0.0;
                foreach (string rival in swapped.Concat(repeated))
                {
                    rivalZipf = Math.Max(rivalZipf, Zipf(rival));
                }
                if (rivalZipf >= Math.Max(3.5, omission.Zipf - 0.5)) picked = null;
            }
            if (picked is { } fix)
            {
                return new Fix(
                    ApplyCase(fix.Word, isTitle), "omit",
                    Reason("omit", curZipf, fix.Zipf, fix.DeltaLm), fix.Zipf);
            }
        }

        return null;
    }

    private readonly record struct Picked(string Word, double Zipf, double DeltaLm);

    /// <summary>
    /// Retype's candidate picker: keeps competitors down to the gap floor, requires a clear win
    /// over both the runner-up and the typed word's own frequency, and a character-LM gain.
    /// </summary>
    private static Picked? Pick(
        IEnumerable<string> candidates, double minZipf, double minGap, double minZipfOverCurrent,
        double minDeltaLm, string low, double curZipf, CharacterGruModel charLm, Func<string, double> zipf)
    {
        double floor = Math.Min(minZipf, Math.Max(2.5, minZipf - minGap));
        var scored = new List<(double Zipf, string Word)>();
        foreach (string candidate in candidates)
        {
            if (candidate.Length == 0) continue;
            double value = zipf(candidate);
            if (value >= floor) scored.Add((value, candidate));
        }
        if (scored.Count == 0) return null;

        scored.Sort((a, b) =>
        {
            int byZipf = b.Zipf.CompareTo(a.Zipf);
            return byZipf != 0 ? byZipf : string.CompareOrdinal(b.Word, a.Word);
        });

        var best = scored[0];
        if (best.Zipf < minZipf) return null;
        if (scored.Count >= 2 && best.Zipf - scored[1].Zipf < minGap) return null;
        if (curZipf > 0 && best.Zipf - curZipf < minZipfOverCurrent) return null;
        double deltaLm = charLm.MeanLogProb(best.Word) - charLm.MeanLogProb(low);
        if (deltaLm < minDeltaLm) return null;
        return new Picked(best.Word, best.Zipf, deltaLm);
    }

    /// <summary>True when a two-swap candidate is at least as plausible as the single-swap one.</summary>
    private static bool HasPlausibleDoubleSwap(string low, double winnerZipf, Func<string, double> zipf)
    {
        double best = 0.0;
        for (int first = 0; first < low.Length - 1; first++)
        {
            if (low[first] == low[first + 1]) continue;
            string once = low[..first] + low[first + 1] + low[first] + low[(first + 2)..];
            for (int second = 0; second < once.Length - 1; second++)
            {
                if (once[second] == once[second + 1]) continue;
                string twice = once[..second] + once[second + 1] + once[second] + once[(second + 2)..];
                if (twice == low) continue;
                double value = zipf(twice);
                if (value > best) best = value;
            }
        }
        return (best >= 5.0 && best >= winnerZipf - 1.0) || best >= winnerZipf;
    }

    private static string ApplyCase(string word, bool isTitle) =>
        isTitle && word.Length > 0 ? char.ToUpperInvariant(word[0]) + word[1..] : word;

    private static string Reason(string kind, double currentZipf, double targetZipf, double deltaLm) =>
        string.Create(CultureInfo.InvariantCulture,
            $"typo:{kind}(z:{currentZipf:0.0}->{targetZipf:0.0}, Δlm:{deltaLm:+0.00;-0.00;0.00})");
}
