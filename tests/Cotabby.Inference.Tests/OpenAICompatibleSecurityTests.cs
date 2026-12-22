using System.Net;
using System.Text;
using Cotabby.Core.Models;
using Cotabby.Core.Suggestions;
using Cotabby.Inference.OpenAICompatible;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotabby.Inference.Tests;

// The downloader test points the models folder elsewhere, which every test in this collection shares.
[Collection(ModelDirectoryCollection.Name)]
public sealed class OpenAICompatibleSecurityTests
{
    private sealed class RecordingCredentialStore(string? apiKey = "secret-token", string? approvedRecord = null)
        : IOpenAICompatibleCredentialStore
    {
        public int ApiKeyReads { get; private set; }
        public string? ApprovedRecord { get; private set; } = approvedRecord;

        public string? ReadApiKey()
        {
            ApiKeyReads++;
            return apiKey;
        }

        public void SaveApiKey(string? value) { }
        public void DeleteApiKey() { }
        public string? ReadApprovedOriginRecord() => ApprovedRecord;
        public void SaveApprovedOriginRecord(string record) => ApprovedRecord = record;
    }

    [Fact]
    public async Task UnapprovedServer_RefusesBeforeReadingApiKeyOrSendingRequest()
    {
        var server = new StubHttpMessageHandler();
        using var client = new OpenAICompatibleApiClient(server);
        var creds = new RecordingCredentialStore("secret-token");
        var settings = new OpenAICompatibleEndpointSettings(
            "http://127.0.0.1:11434/v1", "local-model", OpenAICompatibleApiMode.Completions);
        var engine = new OpenAICompatibleSuggestionEngine(
            client, creds, settings, NullLogger<OpenAICompatibleSuggestionEngine>.Instance,
            requireApprovedOrigin: true);

        Assert.False(engine.IsReady);
        var ex = await Assert.ThrowsAsync<OpenAICompatibleEndpointException>(() =>
            engine.GenerateAsync(new SuggestionRequest
            {
                RequestId = "r1",
                Prefix = "Hello",
                Suffix = "",
                SingleLine = false,
                MaxTokens = 8,
            }, CancellationToken.None));

        Assert.Equal(OpenAICompatibleEndpointError.UnapprovedServer, ex.Error);
        Assert.Equal(0, creds.ApiKeyReads);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public void RedirectPolicy_AllowsSameOriginAndBlocksDifferentHostOrPort()
    {
        Assert.True(OpenAICompatibleRedirectPolicy.AllowsRedirect(
            new Uri("http://127.0.0.1:11434/v1/completions"),
            new Uri("http://127.0.0.1:11434/v2/completions")));
        Assert.False(OpenAICompatibleRedirectPolicy.AllowsRedirect(
            new Uri("http://127.0.0.1:11434/v1/completions"),
            new Uri("http://127.0.0.1:9999/v1/completions")));
        Assert.False(OpenAICompatibleRedirectPolicy.AllowsRedirect(
            new Uri("https://api.example.com/v1/completions"),
            new Uri("https://evil.example.com/v1/completions")));
    }

    [Fact]
    public async Task ApiClient_RefusesCrossOriginRedirect()
    {
        var server = new StubHttpMessageHandler();
        server.Respond(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
            resp.Headers.Location = new Uri("https://evil.example.com/v1/models");
            return resp;
        });
        using var client = new OpenAICompatibleApiClient(server);
        var config = new OpenAICompatibleEndpointConfiguration(
            "http://127.0.0.1:11434/v1", "m", OpenAICompatibleApiMode.Completions);

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(() =>
            client.FetchModelsAsync(config, "secret"));
        Assert.Contains("redirected to a different server", ex.Message);
    }

    [Fact]
    public void SseLineSplitter_EnforcesLineAndResponseByteCaps()
    {
        var lineLimited = new OpenAICompatibleSseLineSplitter(maxLineBytes: 4, maxResponseBytes: 100);
        foreach (byte b in Encoding.UTF8.GetBytes("abcd")) Assert.Null(lineLimited.Append(b));
        var lineEx = Assert.Throws<OpenAICompatibleStreamLimitException>(() => lineLimited.Append((byte)'e'));
        Assert.Equal(OpenAICompatibleStreamLimitKind.LineTooLong, lineEx.Kind);

        var totalLimited = new OpenAICompatibleSseLineSplitter(maxLineBytes: 10, maxResponseBytes: 5);
        foreach (byte b in Encoding.UTF8.GetBytes("a\nb\nc")) totalLimited.Append(b);
        var totalEx = Assert.Throws<OpenAICompatibleStreamLimitException>(() => totalLimited.Append((byte)'\n'));
        Assert.Equal(OpenAICompatibleStreamLimitKind.ResponseTooLarge, totalEx.Kind);
    }

    [Fact]
    public async Task ModelDownloader_RejectsMissingOrMismatchedSha256()
    {
        using var dir = new ModelDirectory();
        byte[] gguf = [.. "GGUF"u8, 1, 2, 3, 4];
        var handler = new StubHttpMessageHandler();
        handler.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(gguf) });
        var downloader = new ModelDownloader(new HttpClient(handler), NullLogger<ModelDownloader>.Instance)
        {
            RetryDelay = TimeSpan.Zero,
        };

        var missing = new CotabbyModel
        {
            Id = "no-hash",
            DisplayName = "no-hash",
            DownloadUrl = "https://example.test/no-hash.gguf",
            ApproxSizeBytes = gguf.Length,
            Sha256 = null,
            ContextLength = 4096,
        };
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            downloader.DownloadAsync(missing, progress: null, CancellationToken.None));
        Assert.False(ModelDownloader.IsCached(missing));

        var wrong = missing with { Id = "bad-hash", DownloadUrl = "https://example.test/bad-hash.gguf", Sha256 = new string('0', 64) };
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            downloader.DownloadAsync(wrong, progress: null, CancellationToken.None));
        Assert.False(ModelDownloader.IsCached(wrong));
    }
}
