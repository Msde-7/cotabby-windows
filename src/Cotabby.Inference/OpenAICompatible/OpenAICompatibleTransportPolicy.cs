using System.Text;

namespace Cotabby.Inference.OpenAICompatible;

/// <summary>
/// Same-server redirect policy for endpoint requests (ported from <c>FuJacob/cotabby #929</c>).
/// A redirect may only stay on the exact origin the request was originally addressed to.
/// </summary>
public static class OpenAICompatibleRedirectPolicy
{
    public static bool AllowsRedirect(Uri? originalUrl, Uri? redirectUrl)
    {
        var original = OpenAICompatibleEndpointOrigin.TryCreate(originalUrl);
        var destination = OpenAICompatibleEndpointOrigin.TryCreate(redirectUrl);
        return original is not null && destination is not null && original == destination;
    }
}

/// <summary>Upper bounds for one streamed generation (#929).</summary>
public readonly record struct OpenAICompatibleStreamLimits(
    int MaxLineBytes,
    int MaxResponseBytes,
    int MaxTextCharacters,
    TimeSpan MaxDuration)
{
    public static readonly TimeSpan DefaultMaximumDuration = TimeSpan.FromSeconds(180);
    public const int DefaultMaximumLineBytes = 256 * 1024;
    public const int DefaultMaximumResponseBytes = 4 * 1024 * 1024;

    public static OpenAICompatibleStreamLimits ForRequest(int maxPredictionTokens) => new(
        DefaultMaximumLineBytes,
        DefaultMaximumResponseBytes,
        Math.Max(4096, maxPredictionTokens * 64),
        DefaultMaximumDuration);
}

public enum OpenAICompatibleStreamLimitKind
{
    LineTooLong,
    ResponseTooLarge,
    TooMuchText,
    TookTooLong,
}

public sealed class OpenAICompatibleStreamLimitException(OpenAICompatibleStreamLimitKind kind)
    : Exception(Describe(kind))
{
    public OpenAICompatibleStreamLimitKind Kind { get; } = kind;

    private static string Describe(OpenAICompatibleStreamLimitKind kind) => kind switch
    {
        OpenAICompatibleStreamLimitKind.LineTooLong => "The endpoint sent a stream line that is too long.",
        OpenAICompatibleStreamLimitKind.ResponseTooLarge => "The endpoint sent more data than a suggestion needs.",
        OpenAICompatibleStreamLimitKind.TooMuchText => "The endpoint kept generating past the requested length.",
        _ => "The endpoint took too long to finish the suggestion.",
    };
}

/// <summary>
/// Byte-level SSE line splitter enforcing per-line and total response byte caps without splitting
/// multi-byte UTF-8 characters.
/// </summary>
public sealed class OpenAICompatibleSseLineSplitter(int maxLineBytes, int maxResponseBytes)
{
    private readonly List<byte> _line = new(256);
    private int _responseBytes;
    private bool _lastWasCr;

    public string? Append(byte b)
    {
        _responseBytes++;
        if (_responseBytes > maxResponseBytes)
        {
            throw new OpenAICompatibleStreamLimitException(OpenAICompatibleStreamLimitKind.ResponseTooLarge);
        }

        if (b == (byte)'\n')
        {
            if (_lastWasCr)
            {
                _lastWasCr = false;
                return null;
            }
            return TakeLine();
        }
        if (b == (byte)'\r')
        {
            _lastWasCr = true;
            return TakeLine();
        }
        _lastWasCr = false;
        if (_line.Count >= maxLineBytes)
        {
            throw new OpenAICompatibleStreamLimitException(OpenAICompatibleStreamLimitKind.LineTooLong);
        }
        _line.Add(b);
        return null;
    }

    public string? Finish() => _line.Count == 0 ? null : TakeLine();

    private string TakeLine()
    {
        string text = Encoding.UTF8.GetString(_line.ToArray());
        _line.Clear();
        return text;
    }
}

/// <summary>Tracks emitted character count and total elapsed duration for one SSE stream.</summary>
public sealed class OpenAICompatibleStreamBudget(OpenAICompatibleStreamLimits limits)
{
    private int _chars;

    public void CheckElapsed(TimeSpan elapsed)
    {
        if (elapsed > limits.MaxDuration)
        {
            throw new OpenAICompatibleStreamLimitException(OpenAICompatibleStreamLimitKind.TookTooLong);
        }
    }

    public void Spend(string text)
    {
        _chars += text.Length;
        if (_chars > limits.MaxTextCharacters)
        {
            throw new OpenAICompatibleStreamLimitException(OpenAICompatibleStreamLimitKind.TooMuchText);
        }
    }
}

/// <summary>Paces partial normalization callbacks so tiny server chunks do not multiply main-thread work.</summary>
public sealed class OpenAICompatiblePartialThrottle(TimeSpan minimumInterval)
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(50);

    private TimeSpan? _lastEmitted;

    public bool ShouldEmit(TimeSpan now)
    {
        if (minimumInterval <= TimeSpan.Zero) return true;
        if (_lastEmitted is { } last && now - last < minimumInterval) return false;
        _lastEmitted = now;
        return true;
    }
}
