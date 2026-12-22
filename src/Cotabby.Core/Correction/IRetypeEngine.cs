namespace Cotabby.Core.Correction;

public enum RetypeAction
{
    None,
    Typo,
    Switch,
}

public sealed record RetypeAmbigWord(string Text, string Layout);

public sealed record RetypeEvaluationRequest
{
    public string Mode { get; init; } = "committed";
    public required string Word { get; init; }
    public string? PrevWord { get; init; }
    public IReadOnlyList<string> PrevContext { get; init; } = [];
    public string? Layout { get; init; }
    public IReadOnlyList<string> EnabledLayouts { get; init; } = ["us", "il"];
    public bool AllowTypoCorrection { get; init; } = true;
    public bool AllowContextAndSpaceFixes { get; init; } = true;
    public bool AllowLayoutSwitch { get; init; }
    public IReadOnlyList<RetypeAmbigWord> PrevAmbigWords { get; init; } = [];
}

public sealed record RetypeDecision
{
    public static RetypeDecision None { get; } = new();

    public RetypeAction Action { get; init; } = RetypeAction.None;
    public string Kind { get; init; } = "";
    public string FromText { get; init; } = "";
    public string ToText { get; init; } = "";
    public bool ReplacesPrevWord { get; init; }
    public IReadOnlyList<string> BackCorrectWords { get; init; } = [];
    public string FromLayout { get; init; } = "us";
    public string ToLayout { get; init; } = "us";
    public string Reason { get; init; } = "";
}

/// <summary>
/// Offline Rust <c>retype</c> language-detection and neural typo-correction engine.
/// </summary>
public interface IRetypeEngine : IDisposable
{
    bool IsReady { get; }

    RetypeDecision Evaluate(RetypeEvaluationRequest request);
}
