using Cotabby.Core.Correction.Data;

namespace Cotabby.Core.Correction.Engine;

/// <summary>
/// The immutable decision the retype-derived engine makes for one committed word. One authority
/// per language: <see cref="Keep"/> means leave the word alone (including proceeding with normal
/// completions) rather than letting another corrector disagree.
/// </summary>
public abstract record WordDecision
{
    public static WordDecision KeepDecision { get; } = new Keep();

    /// <summary>No correction: the word is valid, protected by a guard, or the engine abstained.</summary>
    public sealed record Keep : WordDecision;

    /// <summary>Fix a typo within the same layout, replacing FromText with ToText.</summary>
    public sealed record TypoFix(
        string Layout,
        string FromText,
        string ToText,
        string Kind,
        string Reason,
        double Zipf,
        IReadOnlyList<KeySample> Keys) : WordDecision;

    /// <summary>Switch the keyboard layout and replace a whole word typed in the wrong layout.</summary>
    public sealed record SwitchLayout(
        string FromLayout,
        string ToLayout,
        string FromText,
        string ToText,
        string Reason,
        double Margin,
        double ToZipf) : WordDecision;

    /// <summary>Replace the previous word(s) together with the current one (later phase).</summary>
    public sealed record BackCorrect(
        string FromText,
        string ToText,
        string Reason) : WordDecision;
}
