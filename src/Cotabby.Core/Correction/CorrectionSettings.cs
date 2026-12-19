using Cotabby.Core.Spelling;

namespace Cotabby.Core.Correction;

/// <summary>Immutable snapshot of the correction preferences the advice pipeline reads.</summary>
public sealed record CorrectionSettings
{
    public static CorrectionSettings Default { get; } = new();

    /// <summary>Use the bundled neural typo models for English and Hebrew (opt-out).</summary>
    public bool NeuralCorrections { get; init; } = true;

    /// <summary>Automatically fix whole words typed in the other layout at a word boundary.</summary>
    public bool AutomaticLayoutSwitching { get; init; } = true;

    /// <summary>Offer a layout switch for a completed wrong-layout word.</summary>
    public bool OfferLayoutSwitches { get; init; } = true;
}

public enum CorrectionAction
{
    /// <summary>No correction; continue with normal completion generation.</summary>
    Proceed,

    /// <summary>The committed word looks wrong and no correction can be shown; hide completions.</summary>
    Suppress,

    /// <summary>Offer a replacement as the correction overlay card; accepting applies it.</summary>
    OfferCorrection,

    /// <summary>Apply a replacement automatically at the word-commit point.</summary>
    ApplyCorrection,

    /// <summary>Offer a layout switch for a word typed in the other layout (later phase).</summary>
    OfferLayoutSwitch,

    /// <summary>Apply a layout switch and replace the word automatically (later phase).</summary>
    ApplyLayoutSwitch,
}

/// <summary>The correction outcome for the word committed at the caret.</summary>
public readonly record struct CorrectionDecision(
    CorrectionAction Action,
    string? Word = null,
    string? CorrectedWord = null,
    string? TargetLayout = null,
    string? Kind = null,
    string? Reason = null)
{
    public static CorrectionDecision Proceed => new(CorrectionAction.Proceed);

    public static CorrectionDecision Suppress => new(CorrectionAction.Suppress);
}

/// <summary>
/// What the coordinator should do about the word committed before the caret.
/// <see cref="Replacement"/> is the planned edit for the correction actions and null otherwise.
/// It replaces the last <see cref="TypoCorrectionReplacement.DeletingUtf16Count"/> UTF-16 units
/// before the caret, which are the word and its delimiter.
/// </summary>
public readonly record struct CorrectionAdvice(CorrectionDecision Decision, TypoCorrectionReplacement? Replacement = null);

/// <summary>Decides the correction action for the committed word at the end of the text.</summary>
public interface ICorrectionAdvisor
{
    CorrectionAdvice Advise(
        string precedingText, IEnumerable<string> enabledDictionaryCodes, TypoGateSettings settings,
        CorrectionSettings correctionSettings);
}
