using System.Text;

namespace Cotabby.Inference.OpenAICompatible;

/// <summary>
/// How much of a generation Cotabby accepts. A broken or hostile server could otherwise stream
/// without end into memory.
/// </summary>
public static class OpenAICompatibleStreamLimits
{
    public const int MaxLineBytes = 256 * 1024;
    public const int MaxResponseBytes = 4 * 1024 * 1024;

    /// <summary>Longest whole generation, however steadily the server keeps sending.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(180);

    /// <summary>
    /// Far more text than the requested tokens normally hold, so only a server that ignores the
    /// token limit reaches it.
    /// </summary>
    public static int MaxTextCharacters(int maxPredictionTokens) => Math.Max(4096, maxPredictionTokens * 64);
}

/// <summary>
/// Follows redirects only within the server the request was sent to. A redirect elsewhere would
/// hand typed text to a server the user never approved.
/// </summary>
internal sealed class SameServerRedirectHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private const int MaxRedirects = 5;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string server = OpenAICompatibleEndpointConfiguration.ServerOf(request.RequestUri!);
        for (int redirects = 0; ; redirects++)
        {
            var response = await base.SendAsync(request, ct).ConfigureAwait(false);
            int statusCode = (int)response.StatusCode;
            if (statusCode is not (301 or 302 or 303 or 307 or 308)
                || response.Headers.Location is not { } location
                || redirects == MaxRedirects)
            {
                return response;
            }

            response.Dispose();
            var target = new Uri(request.RequestUri!, location);
            if (OpenAICompatibleEndpointConfiguration.ServerOf(target) != server)
            {
                throw OpenAICompatibleClientException.RedirectRefused(statusCode);
            }
            request.RequestUri = target;
            // As browsers do, 307 and 308 repeat the request and the others turn it into a GET.
            if (statusCode is 301 or 302 or 303)
            {
                request.Method = HttpMethod.Get;
                request.Content = null;
            }
        }
    }
}

/// <summary>
/// Reads lines ending in LF, CRLF or CR, and gives up on a line or a response that grows past its
/// limit instead of buffering it.
/// </summary>
public sealed class BoundedLineReader(Stream stream, int maxLineBytes, int maxResponseBytes)
{
    private readonly byte[] _buffer = new byte[4096];
    private readonly List<byte> _line = [];
    private int _position;
    private int _length;
    private int _received;
    private bool _afterCarriageReturn;

    /// <summary>The next line without its line break, or null at the end of the stream.</summary>
    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        while (true)
        {
            if (_position == _length)
            {
                _length = await stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
                _position = 0;
                if (_length == 0) return _line.Count > 0 ? TakeLine() : null;
                _received += _length;
                if (_received > maxResponseBytes) throw OpenAICompatibleClientException.ResponseTooLarge();
            }
            // The LF of a CRLF belongs to the line its CR already ended.
            if (_afterCarriageReturn && _buffer[_position] == '\n') _position++;
            _afterCarriageReturn = false;

            var rest = _buffer.AsSpan(_position, _length - _position);
            int end = rest.IndexOfAny((byte)'\n', (byte)'\r');
            _line.AddRange(end < 0 ? rest : rest[..end]);
            if (_line.Count > maxLineBytes) throw OpenAICompatibleClientException.LineTooLong();
            if (end < 0)
            {
                _position = _length;
                continue;
            }
            _afterCarriageReturn = rest[end] == '\r';
            _position += end + 1;
            return TakeLine();
        }
    }

    private string TakeLine()
    {
        string line = Encoding.UTF8.GetString([.. _line]);
        _line.Clear();
        return line;
    }
}
