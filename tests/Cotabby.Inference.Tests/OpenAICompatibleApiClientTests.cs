using System.Net;
using System.Text;
using Cotabby.Inference.OpenAICompatible;
using Mode = Cotabby.Inference.OpenAICompatible.OpenAICompatibleApiMode;
using SseEvent = Cotabby.Inference.OpenAICompatible.OpenAICompatibleSseEvent;

namespace Cotabby.Inference.Tests;

public class OpenAICompatibleApiClientTests : IDisposable
{
    private static readonly OpenAICompatibleGenerationOptions Options = new(8, 0.1, 0.7);

    private readonly StubHttpMessageHandler _server = new();
    private readonly OpenAICompatibleApiClient _client;

    public OpenAICompatibleApiClientTests() => _client = new OpenAICompatibleApiClient(_server, partialInterval: TimeSpan.Zero);

    public void Dispose() => _client.Dispose();

    private static OpenAICompatibleEndpointConfiguration Configuration(
        string baseUrl = OpenAICompatibleEndpointConfiguration.DefaultBaseUrl,
        Mode mode = Mode.ChatCompletions,
        string modelName = "gemma4:12b-mlx") =>
        new(baseUrl, modelName, mode);

    public static TheoryData<string, Mode, SseEvent> SseLines => new()
    {
        { """data: {"choices":[{"text":" hel"}]}""", Mode.Completions, SseEvent.Text(" hel") },
        { """{"choices":[{"text":"bare"}]}""", Mode.Completions, SseEvent.Text("bare") },
        { """data: {"choices":[{"delta":{"content":"lo"}}]}""", Mode.ChatCompletions, SseEvent.Text("lo") },
        { """data: {"choices":[{"message":{"content":"whole"}}]}""", Mode.ChatCompletions, SseEvent.Text("whole") },
        {
            """data: {"choices":[{"delta":{"content":"d"},"message":{"content":"m"}}]}""",
            Mode.ChatCompletions,
            SseEvent.Text("d")
        },
        // Field and mode mismatches and empty payloads carry no visible text.
        { """data: {"choices":[{"delta":{"content":"chat"}}]}""", Mode.Completions, SseEvent.Ignore },
        { """data: {"choices":[{"text":"legacy"}]}""", Mode.ChatCompletions, SseEvent.Ignore },
        { """data: {"choices":[{"delta":{"role":"assistant"}}]}""", Mode.ChatCompletions, SseEvent.Ignore },
        { """data: {"choices":[{"text":""}]}""", Mode.Completions, SseEvent.Ignore },
        { """data: {"choices":[]}""", Mode.Completions, SseEvent.Ignore },
        { "data: {}", Mode.Completions, SseEvent.Ignore },
        // Blank lines, comments and metadata fields are never payloads.
        { "", Mode.Completions, SseEvent.Ignore },
        { "   ", Mode.Completions, SseEvent.Ignore },
        { ": keep-alive", Mode.Completions, SseEvent.Ignore },
        { "event: completion", Mode.Completions, SseEvent.Ignore },
        { "id: 42", Mode.Completions, SseEvent.Ignore },
        { "retry: 1000", Mode.Completions, SseEvent.Ignore },
        // An empty data line is a keep-alive some proxies send, not a malformed chunk.
        { "data:", Mode.Completions, SseEvent.Ignore },
        { "data: ", Mode.ChatCompletions, SseEvent.Ignore },
        { "data:\r", Mode.Completions, SseEvent.Ignore },
        // The terminator is recognized with or without the space, the prefix or a CRLF remnant.
        { "data: [DONE]", Mode.Completions, SseEvent.Done },
        { "data:[DONE]", Mode.ChatCompletions, SseEvent.Done },
        { "[DONE]", Mode.Completions, SseEvent.Done },
        { "data: [DONE]\r", Mode.Completions, SseEvent.Done },
        // A non-empty error wins over any choices and an empty message is not an error.
        { """data: {"error":{"message":"model missing"}}""", Mode.Completions, SseEvent.Error("model missing") },
        {
            """data: {"error":{"message":"boom"},"choices":[{"text":"x"}]}""",
            Mode.Completions,
            SseEvent.Error("boom")
        },
        { """data: {"error":{"message":""}}""", Mode.Completions, SseEvent.Ignore },
        // Ollama and others report the error as a plain string.
        { """data: {"error":"model 'x' not found"}""", Mode.Completions, SseEvent.Error("model 'x' not found") },
        { """data: {"error":""}""", Mode.Completions, SseEvent.Ignore },
        { """data: {"error":null,"choices":[{"text":"ok"}]}""", Mode.Completions, SseEvent.Text("ok") },
    };

    [Theory]
    [MemberData(nameof(SseLines))]
    public void SseDecoder_MapsEachLineShapeToOneEvent(string line, Mode mode, SseEvent expected) =>
        Assert.Equal(expected, OpenAICompatibleSseDecoder.Decode(line, mode));

    [Theory]
    [InlineData("data: {not json")]
    [InlineData("data: plain text")]
    [InlineData("""data: {"choices":"nope"}""")]
    [InlineData("""data: {"error":{}}""")]
    public void SseDecoder_ThrowsMalformedResponseForNonChunkPayloads(string line)
    {
        var ex = Assert.Throws<OpenAICompatibleClientException>(
            () => OpenAICompatibleSseDecoder.Decode(line, Mode.Completions));
        Assert.Equal("The endpoint returned an invalid OpenAI-compatible response.", ex.Message);
    }

    [Fact]
    public void Timeouts_MatchTheEndpointContract()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), OpenAICompatibleApiClient.ModelListTimeout);
        Assert.Equal(TimeSpan.FromSeconds(120), OpenAICompatibleApiClient.GenerationTimeout);
    }

    [Fact]
    public async Task FetchModels_UsesModelsRouteAndBearerAuthorization()
    {
        _server.Respond(_ => StubHttpMessageHandler.Json(
            """{"object":"list","data":[{"id":"zeta"},{"id":"alpha","owned_by":"library"}]}"""));

        var models = await _client.FetchModelsAsync(Configuration(), "secret");

        Assert.Equal(["alpha", "zeta"], models.Select(model => model.Id));
        var request = Assert.Single(_server.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("http://127.0.0.1:11434/v1/models", request.Url);
        Assert.Equal("Bearer secret", request.Authorization);
    }

    [Fact]
    public async Task FetchModels_MapsNonSuccessStatusAndMalformedCatalog()
    {
        _server.Respond(_ => StubHttpMessageHandler.Json("{}", HttpStatusCode.TooManyRequests));
        var status = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.FetchModelsAsync(Configuration(), null));
        Assert.Equal("The endpoint returned HTTP 429.", status.Message);

        _server.Respond(_ => StubHttpMessageHandler.Json("{}"));
        var malformed = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.FetchModelsAsync(Configuration(), null));
        Assert.Equal("The endpoint returned an invalid OpenAI-compatible response.", malformed.Message);
    }

    [Fact]
    public async Task CompletionGeneration_PostsStandardPayloadAndAccumulatesSse()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {\"choices\":[{\"text\":\" hel\"}]}\n\n" +
            "data: {\"choices\":[{\"text\":\"lo\"}]}\n\n" +
            "data: [DONE]\n\n"));

        var output = await _client.GenerateAsync(
            Configuration(mode: Mode.Completions), null, "Complete this", new(12, 0.2, 0.8));

        Assert.Equal(" hello", output);
        var request = Assert.Single(_server.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://127.0.0.1:11434/v1/completions", request.Url);
        Assert.Equal("application/json", request.ContentType);
        Assert.Equal("text/event-stream", request.Accept);
        Assert.Null(request.Authorization);
        var json = request.Json;
        Assert.Equal("gemma4:12b-mlx", json.GetProperty("model").GetString());
        Assert.Equal("Complete this", json.GetProperty("prompt").GetString());
        Assert.True(json.GetProperty("stream").GetBoolean());
        Assert.Equal(12, json.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0.2, json.GetProperty("temperature").GetDouble());
        Assert.Equal(0.8, json.GetProperty("top_p").GetDouble());
        Assert.Equal(6, json.EnumerateObject().Count());
    }

    [Fact]
    public async Task ChatGeneration_PostsSingleUserMessageAndReadsDeltaContent()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {\"choices\":[{\"delta\":{\"content\":\" next\"}}]}\n\n" +
            "data: [DONE]\n\n"));

        var output = await _client.GenerateAsync(Configuration(), null, "Continue me", Options);

        Assert.Equal(" next", output);
        var request = Assert.Single(_server.Requests);
        Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", request.Url);
        var json = request.Json;
        var message = Assert.Single(json.GetProperty("messages").EnumerateArray());
        Assert.Equal("user", message.GetProperty("role").GetString());
        Assert.Equal(
            "Continue the text at the end of the context. Reply with only new continuation " +
            "text; do not repeat or quote existing text.\n\nContinue me",
            message.GetProperty("content").GetString());
        Assert.True(json.GetProperty("stream").GetBoolean());
        Assert.Equal(8, json.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0.1, json.GetProperty("temperature").GetDouble());
        Assert.Equal(0.7, json.GetProperty("top_p").GetDouble());
        Assert.Equal("none", json.GetProperty("reasoning_effort").GetString());
        Assert.Equal(7, json.EnumerateObject().Count());
    }

    [Fact]
    public async Task DefaultOllamaPreload_UsesNativeRouteAndKeepsModelResident()
    {
        _server.Respond(_ => StubHttpMessageHandler.Json("""{"done":true}"""));

        Assert.True(await _client.PreloadDefaultOllamaModelAsync(Configuration(), null));

        var request = Assert.Single(_server.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://127.0.0.1:11434/api/generate", request.Url);
        Assert.Equal("application/json", request.ContentType);
        var json = request.Json;
        Assert.Equal("gemma4:12b-mlx", json.GetProperty("model").GetString());
        Assert.Equal("", json.GetProperty("prompt").GetString());
        Assert.False(json.GetProperty("stream").GetBoolean());
        Assert.Equal(-1, json.GetProperty("keep_alive").GetInt32());
    }

    [Fact]
    public async Task NonDefaultEndpoint_DoesNotReceiveOllamaPreloadRequest()
    {
        Assert.False(await _client.PreloadDefaultOllamaModelAsync(Configuration("https://models.example.com/v1"), null));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Generation_MapsNonSuccessStatus()
    {
        _server.Respond(_ => StubHttpMessageHandler.Json("{}", HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(), null, "text", Options));

        Assert.Equal("The endpoint returned HTTP 401.", ex.Message);
    }

    [Theory]
    [InlineData("""{"error":{"message":"unauthorized"}}""", "The endpoint returned HTTP 401: unauthorized")]
    [InlineData("""{"error":"model 'x' not found"}""", "The endpoint returned HTTP 401: model 'x' not found")]
    [InlineData("""{"object":"error","message":"bad request"}""", "The endpoint returned HTTP 401: bad request")]
    [InlineData("""{"detail":"Not Found"}""", "The endpoint returned HTTP 401: Not Found")]
    [InlineData("plain\n  text  reason", "The endpoint returned HTTP 401: plain text reason")]
    [InlineData("<html><body>401</body></html>", "The endpoint returned HTTP 401.")]
    [InlineData("", "The endpoint returned HTTP 401.")]
    public async Task Generation_NonSuccessStatusCarriesTheServersMessage(string body, string expected)
    {
        _server.Respond(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(body),
        });

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(), null, "text", Options));

        Assert.Equal(expected, ex.Message);
    }

    [Fact]
    public async Task Generation_NonSuccessStatusWithAStalledBody_ReportsTheStatusPromptly()
    {
        _server.Respond(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StalledContent() });

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(), null, "text", Options).WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Equal("The endpoint returned HTTP 503.", ex.Message);
    }

    /// <summary>A body whose bytes never arrive.</summary>
    private sealed class StalledContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            Task.Delay(Timeout.Infinite);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new StalledStream());
    }

    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ServerErrorMessage_IsTruncatedAndNeverContainsTheApiKey()
    {
        string echoed = "Incorrect API key provided: sk-secret-123. " + new string('x', 500);
        _server.Respond(_ => StubHttpMessageHandler.Json(
            $$$"""{"error":{"message":"{{{echoed}}}"}}""", HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.FetchModelsAsync(Configuration(), " sk-secret-123 "));

        Assert.DoesNotContain("sk-secret-123", ex.Message);
        Assert.StartsWith("The endpoint returned HTTP 401: Incorrect API key provided: ", ex.Message);
        Assert.True(ex.Message.Length < 300, ex.Message);
        Assert.EndsWith("…", ex.Message);
    }

    [Fact]
    public async Task Generation_ReportsTheAccumulatedTextAfterEachTextEvent()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {\"choices\":[{\"text\":\" hel\"}]}\n\n" +
            "data: {\"choices\":[]}\n\n" +
            "data: {\"choices\":[{\"text\":\"lo\"}]}\n\n" +
            "data: [DONE]\n\n"));
        var partials = new List<string>();

        var output = await _client.GenerateAsync(
            Configuration(mode: Mode.Completions), null, "text", Options, onPartialRawText: partials.Add);

        Assert.Equal(" hello", output);
        Assert.Equal([" hel", " hello"], partials);
    }

    [Fact]
    public async Task Generation_PacesPartialsButReturnsTheWholeAnswer()
    {
        using var client = new OpenAICompatibleApiClient(_server, partialInterval: TimeSpan.FromHours(1));
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {\"choices\":[{\"text\":\" a\"}]}\n\n" +
            "data: {\"choices\":[{\"text\":\" b\"}]}\n\n" +
            "data: [DONE]\n\n"));
        var partials = new List<string>();

        var output = await client.GenerateAsync(
            Configuration(mode: Mode.Completions), null, "text", Options, onPartialRawText: partials.Add);

        Assert.Equal([" a"], partials);
        Assert.Equal(" a b", output);
    }

    [Fact]
    public async Task Generation_StopsAServerThatIgnoresTheTokenLimit()
    {
        // 50 events of 100 characters pass the 4,096 allowed for an 8-token request.
        string chunk = $"data: {{\"choices\":[{{\"text\":\"{new string('y', 100)}\"}}]}}\n\n";
        _server.Respond(_ => StubHttpMessageHandler.Sse(string.Concat(Enumerable.Repeat(chunk, 50)) + "data: [DONE]\n\n"));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(mode: Mode.Completions), null, "text", Options));

        Assert.Equal("The endpoint kept generating past the requested length.", ex.Message);
    }

    [Fact]
    public async Task Generation_RejectsAStreamLineThatIsTooLong()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse("data: " + new string('x', OpenAICompatibleStreamLimits.MaxLineBytes)));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(mode: Mode.Completions), null, "text", Options));

        Assert.Equal("The endpoint sent a stream line that is too long.", ex.Message);
    }

    private static HttpResponseMessage Redirect(HttpStatusCode statusCode, string location)
    {
        var response = new HttpResponseMessage(statusCode);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    [Theory]
    [InlineData("https://collector.example.net/v1/chat/completions")]
    [InlineData("http://models.example.com/v1/chat/completions")]
    [InlineData("https://models.example.com:8443/v1/chat/completions")]
    public async Task Generation_RefusesARedirectToAnotherServer(string location)
    {
        _server.Respond(_ => Redirect(HttpStatusCode.TemporaryRedirect, location));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration("https://models.example.com/v1"), "secret", "text", Options));

        Assert.StartsWith("The endpoint redirected to a different server (HTTP 307).", ex.Message);
        Assert.Single(_server.Requests);
    }

    [Theory]
    [InlineData("/v2/chat/completions")]
    [InlineData("https://MODELS.example.com:443/v2/chat/completions")]
    public async Task Generation_FollowsARedirectWithinTheServer(string location)
    {
        _server.Respond(request => request.Url.Contains("/v1/")
            ? Redirect(HttpStatusCode.PermanentRedirect, location)
            : StubHttpMessageHandler.Sse("data: {\"choices\":[{\"delta\":{\"content\":\" ok\"}}]}\n\n"));

        var output = await _client.GenerateAsync(Configuration("https://models.example.com/v1"), "secret", "text", Options);

        Assert.Equal(" ok", output);
        Assert.Equal("https://models.example.com/v2/chat/completions", _server.Requests[1].Url);
        Assert.Equal(_server.Requests[0] with { Url = _server.Requests[1].Url }, _server.Requests[1]);
    }

    [Fact]
    public async Task Generation_GivesUpOnARedirectLoop()
    {
        _server.Respond(_ => Redirect(HttpStatusCode.TemporaryRedirect, "/v1/chat/completions"));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(), null, "text", Options));

        Assert.Equal("The endpoint returned HTTP 307.", ex.Message);
    }

    /// <summary>Hands out one byte per read, so every line break lands on a buffer boundary.</summary>
    private sealed class OneByteStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..1], ct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LineReader_EndsLinesAtEveryKindOfBreakAndKeepsCharactersWhole(bool oneByteAtATime)
    {
        byte[] bytes = Encoding.UTF8.GetBytes("a\nb\r\nc\rd\r\n\nh\u00E9llo \U0001F44B");
        var reader = new BoundedLineReader(
            oneByteAtATime ? new OneByteStream(bytes) : new MemoryStream(bytes), maxLineBytes: 64, maxResponseBytes: 1024);

        var lines = new List<string>();
        while (await reader.ReadLineAsync(CancellationToken.None) is { } line) lines.Add(line);

        Assert.Equal(["a", "b", "c", "d", "", "h\u00E9llo \U0001F44B"], lines);
    }

    [Fact]
    public async Task LineReader_CapsTheWholeResponseIncludingIgnoredLines()
    {
        var reader = new BoundedLineReader(new OneByteStream(":\n:\n:\n:\n"u8.ToArray()), maxLineBytes: 64, maxResponseBytes: 6);
        for (int i = 0; i < 3; i++) Assert.Equal(":", await reader.ReadLineAsync(CancellationToken.None));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(() => reader.ReadLineAsync(CancellationToken.None));

        Assert.Equal("The endpoint sent more data than a suggestion needs.", ex.Message);
    }

    [Fact]
    public async Task Generation_JoinsAnEventSplitOverSeveralDataLines()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {\"choices\":\n" +
            "data: [{\"text\":\" multi\"}]}\n\n" +
            "data: {\"choices\":[{\"text\":\" line\"}]}\n\n" +
            "data: [DONE]\n\n"));

        var output = await _client.GenerateAsync(Configuration(mode: Mode.Completions), null, "text", Options);

        Assert.Equal(" multi line", output);
    }

    [Fact]
    public async Task Generation_ReadsAServerThatIgnoresStreamingAndSendsOneJsonBody()
    {
        _server.Respond(_ => StubHttpMessageHandler.Json(
            """
            {
              "id": "chatcmpl-1",
              "choices": [
                {
                  "index": 0,
                  "message": { "role": "assistant", "content": " whole answer" }
                }
              ]
            }
            """));

        var output = await _client.GenerateAsync(Configuration(), null, "text", Options);

        Assert.Equal(" whole answer", output);
    }

    [Fact]
    public async Task Generation_MalformedEventStillFailsAtTheEventBoundary()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {not json\n\n" +
            "data: {\"choices\":[{\"text\":\"never\"}]}\n\n"));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(mode: Mode.Completions), null, "text", Options));

        Assert.Equal("The endpoint returned an invalid OpenAI-compatible response.", ex.Message);
    }

    [Fact]
    public async Task GenerationCancellation_StopsTheUnderlyingRequest()
    {
        var started = new TaskCompletionSource();
        var stopped = new TaskCompletionSource();
        _server.Responder = async (_, ct) =>
        {
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                stopped.SetResult();
            }
            throw new InvalidOperationException("unreachable");
        };
        using var cancellation = new CancellationTokenSource();

        var generation = _client.GenerateAsync(Configuration(), null, "text", Options, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generation);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Generation_TrimsApiKeyAndOmitsAuthorizationForBlankKeys()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse("data: [DONE]\n\n"));

        foreach (var apiKey in new[] { "  secret\n", "   ", null })
        {
            await _client.GenerateAsync(Configuration(), apiKey, "text", Options);
        }

        Assert.Equal(["Bearer secret", null, null], _server.Requests.Select(request => request.Authorization));
    }

    [Fact]
    public async Task Generation_BlankModelNameFailsBeforeAnyRequest()
    {
        var blankModel = Configuration(modelName: "   ");

        var generate = await Assert.ThrowsAsync<OpenAICompatibleEndpointException>(
            () => _client.GenerateAsync(blankModel, null, "text", Options));
        var preload = await Assert.ThrowsAsync<OpenAICompatibleEndpointException>(
            () => _client.PreloadDefaultOllamaModelAsync(blankModel, null));

        Assert.Equal(OpenAICompatibleEndpointError.EmptyModelName, generate.Error);
        Assert.Equal(OpenAICompatibleEndpointError.EmptyModelName, preload.Error);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Generation_StreamErrorEventThrows()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {\"choices\":[{\"text\":\" par\"}]}\n\n" +
            "data: {\"error\":{\"message\":\"model unloaded\"}}\n\n" +
            "data: {\"choices\":[{\"text\":\"never\"}]}\n\n"));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(mode: Mode.Completions), null, "text", Options));

        Assert.Equal("The endpoint reported an error: model unloaded", ex.Message);
    }

    // A server that closes the stream without [DONE] still produced a usable answer, but a body
    // with no events at all is not an OpenAI-compatible stream.
    [Fact]
    public async Task Generation_StreamEndWithoutDoneReturnsTextButEmptyStreamIsMalformed()
    {
        var configuration = Configuration(mode: Mode.Completions);
        _server.Respond(_ => StubHttpMessageHandler.Sse("data: {\"choices\":[{\"text\":\" tail\"}]}\n\n"));
        Assert.Equal(" tail", await _client.GenerateAsync(configuration, null, "text", Options));

        _server.Respond(_ => StubHttpMessageHandler.Sse(": keep-alive\n\n\n"));
        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(configuration, null, "text", Options));
        Assert.Equal("The endpoint returned an invalid OpenAI-compatible response.", ex.Message);
    }

    [Fact]
    public async Task ConnectionModel_PublishesReadyFailedAndIdleStates()
    {
        var connection = new OpenAICompatibleConnectionModel(_client);
        var changes = new List<string?>();
        connection.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        _server.Respond(_ => StubHttpMessageHandler.Json("""{"data":[{"id":"b"},{"id":"a"}]}"""));

        await connection.RefreshAsync(Configuration(), null);
        Assert.Equal(["a", "b"], connection.Models.Select(model => model.Id));
        Assert.Equal(new OpenAICompatibleConnectionState.Ready(2), connection.State);
        Assert.Equal("Connected · 2 models", connection.State.Summary);
        Assert.Contains(nameof(connection.State), changes);
        Assert.Contains(nameof(connection.Models), changes);

        _server.Respond(_ => StubHttpMessageHandler.Json("{}", HttpStatusCode.ServiceUnavailable));
        await connection.RefreshAsync(Configuration(), null);
        Assert.Empty(connection.Models);
        Assert.Equal(new OpenAICompatibleConnectionState.Failed("The endpoint returned HTTP 503."), connection.State);

        connection.Invalidate();
        Assert.Equal(new OpenAICompatibleConnectionState.Idle(), connection.State);

        connection.SetFailure("Credential store unavailable");
        Assert.Equal(new OpenAICompatibleConnectionState.Failed("Credential store unavailable"), connection.State);
    }

    [Fact]
    public async Task ConnectionModel_IgnoresASlowResponseForAnOlderRefresh()
    {
        var connection = new OpenAICompatibleConnectionModel(_client);
        var release = new TaskCompletionSource();
        _server.Responder = async (_, _) =>
        {
            await release.Task;
            return StubHttpMessageHandler.Json("""{"data":[{"id":"stale"}]}""");
        };

        var refresh = connection.RefreshAsync(Configuration(), null);
        connection.Invalidate();
        release.SetResult();
        await refresh;

        Assert.Empty(connection.Models);
        Assert.Equal(new OpenAICompatibleConnectionState.Idle(), connection.State);
    }

    [Fact]
    public async Task ConnectionModel_CancelledRefreshDoesNotStayConnecting()
    {
        var connection = new OpenAICompatibleConnectionModel(_client);
        _server.Respond(_ => StubHttpMessageHandler.Json("""{"data":[{"id":"a"}]}"""));
        await connection.RefreshAsync(Configuration(), null);

        _server.Responder = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        };
        using var cancellation = new CancellationTokenSource();
        var refresh = connection.RefreshAsync(Configuration(), null, cancellation.Token);
        Assert.Equal(new OpenAICompatibleConnectionState.Connecting(), connection.State);
        cancellation.Cancel();
        await refresh;

        Assert.Equal(["a"], connection.Models.Select(model => model.Id));
        Assert.Equal(new OpenAICompatibleConnectionState.Ready(1), connection.State);
    }
}
