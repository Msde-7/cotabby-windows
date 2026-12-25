using System.Collections.Concurrent;
using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Tests.Suggestions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotabby.Core.Tests.Context;

/// <summary>
/// How <see cref="ScreenContextSource"/> keeps one excerpt per field. Captures run on real timers
/// with no settle delay, while freshness is read from a manual clock so expiry is exact.
/// </summary>
public sealed class ScreenContextSourceTests : IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly ManualClock _clock = new();
    private readonly FakeReader _reader = new();
    private readonly ConcurrentQueue<FocusedField> _firstExcerpts = new();
    private readonly ConcurrentQueue<FocusedField> _changes = new();
    private readonly List<ScreenContextSource> _sources = [];
    private FocusedField? _current;

    private sealed class FakeReader : IScreenTextReader
    {
        public ConcurrentQueue<FocusedField> Reads { get; } = new();

        /// <summary>What the screen says, ahead of the window title.</summary>
        public volatile string Topic = "budget spreadsheet";

        /// <summary>Nothing can be captured, as for a protected window.</summary>
        public volatile bool Blank;

        /// <summary>What the field shows, when anything.</summary>
        public volatile string? Draft;

        public volatile Action? OnRead;

        public Task<ScreenCapture?> ReadAsync(FocusedField field, VisualContextConfiguration configuration, CancellationToken ct)
        {
            Reads.Enqueue(field);
            if (Blank) return Task.FromResult<ScreenCapture?>(null);
            OnRead?.Invoke();
            List<OcrLine> lines = [new($"Please review the {Topic} in {field.WindowTitle}", 0.95f)];
            if (Draft is { } draft) lines.Add(new OcrLine(draft, 0.95f));
            return Task.FromResult<ScreenCapture?>(new ScreenCapture(lines, null, field.WindowTitle));
        }
    }

    private static FocusedField Field(int processId = 100, string fieldId = "composer", string windowTitle = "Inbox", bool secure = false) => new()
    {
        ProcessId = processId,
        ProcessName = "mail",
        Text = "",
        CaretOffset = 0,
        CaretRect = new ScreenRect(10, 10, 1, 20),
        FieldRect = new ScreenRect(0, 0, 400, 200),
        IsSingleLine = false,
        IsSecure = secure,
        FieldId = fieldId,
        WindowTitle = windowTitle,
    };

    private static readonly TimeSpan ActiveWindow = TimeSpan.FromSeconds(30);

    private ScreenContextSource Source(TimeSpan? refreshInterval = null, TimeSpan? idleRefreshInterval = null)
    {
        var source = new ScreenContextSource(
            _reader, () => _current, NullLogger.Instance, _clock,
            settle: TimeSpan.Zero, refreshInterval: refreshInterval ?? TimeSpan.FromHours(1), lifetime: Lifetime,
            idleRefreshInterval: idleRefreshInterval ?? TimeSpan.FromHours(1), activeWindow: ActiveWindow);
        source.FirstExcerptReady += _firstExcerpts.Enqueue;
        source.ExcerptChanged += _changes.Enqueue;
        _sources.Add(source);
        return source;
    }

    public void Dispose()
    {
        foreach (var source in _sources) source.Dispose();
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the screen context.");
            await Task.Delay(5);
        }
    }

    private async Task<string> TrackUntilReady(ScreenContextSource source, FocusedField field)
    {
        _current = field;
        source.Track(field, usesEndpoint: false);
        await WaitUntil(() => source.For(field) is not null);
        return source.For(field)!;
    }

    [Fact]
    public async Task ExcerptIsOnlyReturnedForTheTrackedField()
    {
        var source = Source();
        var field = Field();

        string excerpt = await TrackUntilReady(source, field);

        Assert.Contains("budget spreadsheet", excerpt);
        Assert.Equal(excerpt, source.For(field with { Text = "typed since", CaretOffset = 11 }));
        Assert.Null(source.For(Field(fieldId: "search")));
        Assert.Null(source.For(Field(processId: 200)));
        Assert.Null(source.For(Field(windowTitle: "Archive")));
    }

    [Fact]
    public async Task ExcerptExpiresAfterItsLifetime()
    {
        var source = Source();
        var field = Field();
        await TrackUntilReady(source, field);

        _clock.Advance(Lifetime - TimeSpan.FromMilliseconds(1));
        Assert.NotNull(source.For(field));

        _clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Null(source.For(field));
    }

    [Fact]
    public async Task StopClearsTheExcerpt()
    {
        var source = Source();
        var field = Field();
        await TrackUntilReady(source, field);

        source.Stop();

        Assert.Null(source.For(field));
    }

    [Fact]
    public async Task SecureFieldNeverCaptures()
    {
        var source = Source(refreshInterval: TimeSpan.FromMilliseconds(5));
        var field = Field(secure: true);
        _current = field;

        source.Track(field, usesEndpoint: false);
        await Task.Delay(100);

        Assert.Empty(_reader.Reads);
        Assert.Null(source.For(field));
    }

    [Fact]
    public async Task TrackingASecureFieldStopsTheCurrentSession()
    {
        var source = Source();
        var field = Field();
        await TrackUntilReady(source, field);

        var secure = Field(fieldId: "password", secure: true);
        _current = secure;
        source.Track(secure, usesEndpoint: false);

        Assert.Null(source.For(field));
        Assert.Null(source.For(secure));
    }

    [Fact]
    public async Task AFirstReadThatFindsNothing_StillCountsAsRead()
    {
        var source = Source(refreshInterval: TimeSpan.FromMilliseconds(5));
        var finished = new ConcurrentQueue<FocusedField>();
        source.FirstReadFinished += finished.Enqueue;
        var field = Field();
        _reader.Blank = true;
        _current = field;
        Assert.False(source.HasRead(field));

        source.Track(field, usesEndpoint: false);
        await WaitUntil(() => source.HasRead(field));
        await WaitUntil(() => _reader.Reads.Count >= 3);

        Assert.Null(source.For(field));
        Assert.Equal([field], finished);
        Assert.False(source.HasRead(Field(fieldId: "search")));
    }

    [Fact]
    public async Task FirstExcerptReadyFiresOncePerSession()
    {
        var source = Source(refreshInterval: TimeSpan.FromMilliseconds(5));
        var field = Field();

        await TrackUntilReady(source, field);
        await WaitUntil(() => _reader.Reads.Count >= 3);

        Assert.Equal([field], _firstExcerpts);

        // Tracking the same field again keeps the session rather than starting over.
        source.Track(field, usesEndpoint: false);
        int reads = _reader.Reads.Count;
        await WaitUntil(() => _reader.Reads.Count >= reads + 2);
        Assert.Single(_firstExcerpts);
    }

    [Fact]
    public async Task ADifferentWindowTitleStartsANewSession()
    {
        var source = Source();
        var inbox = Field(windowTitle: "Inbox");
        await TrackUntilReady(source, inbox);

        // A chat app can keep its composer while the conversation changes.
        var archive = Field(windowTitle: "Archive");
        _current = archive;
        source.Track(archive, usesEndpoint: false);
        Assert.Null(source.For(inbox));

        string excerpt = await TrackUntilReady(source, archive);

        Assert.Contains("Archive", excerpt);
        Assert.Equal(["Inbox", "Archive"], _reader.Reads.Select(f => f.WindowTitle));
        Assert.Equal([inbox, archive], _firstExcerpts);
    }

    [Fact]
    public async Task ExcerptChangedFiresOnlyWhenTheTextChanges()
    {
        var source = Source(refreshInterval: TimeSpan.FromMilliseconds(5));
        var field = Field();

        await TrackUntilReady(source, field);
        await WaitUntil(() => _reader.Reads.Count >= 4);
        Assert.Single(_changes);

        _reader.Topic = "quarterly travel plans";
        await WaitUntil(() => _changes.Count == 2);
        int reads = _reader.Reads.Count;
        await WaitUntil(() => _reader.Reads.Count >= reads + 3);
        Assert.Equal(2, _changes.Count);
        Assert.Contains("quarterly travel plans", source.For(field));
    }

    [Fact]
    public async Task ARereadOfTheSameScreenKeepsTheExcerptInUse()
    {
        var source = Source(refreshInterval: TimeSpan.FromMilliseconds(5));
        var field = Field();
        string before = await TrackUntilReady(source, field);

        // One word is read differently.
        _reader.Topic = "budqet spreadsheet";
        int reads = _reader.Reads.Count;
        await WaitUntil(() => _reader.Reads.Count >= reads + 3);

        Assert.Equal(before, source.For(field));
        Assert.Single(_changes);
    }

    [Fact]
    public async Task TheUsersOwnWordsLandingOnScreenAreNoChange()
    {
        var source = Source(refreshInterval: TimeSpan.FromMilliseconds(5));
        var field = Field();
        await TrackUntilReady(source, field);

        // The words are accepted after the field was read and before the pixels were.
        const string accepted = "The vendor call moved to Thursday afternoon";
        _reader.OnRead = () => _current = field with { Text = accepted };
        _reader.Draft = accepted;
        int reads = _reader.Reads.Count;
        await WaitUntil(() => _reader.Reads.Count >= reads + 3);

        Assert.Single(_changes);
    }

    /// <summary>Reads finish within this on real timers, so a count that holds this long has stopped.</summary>
    private static async Task AssertNoReadsFor(TimeSpan quiet, ConcurrentQueue<FocusedField> reads)
    {
        // A read already past its wait when the clock moved may still land.
        await Task.Delay(50);
        int before = reads.Count;
        await Task.Delay(quiet);
        Assert.Equal(before, reads.Count);
    }

    [Fact]
    public async Task RefreshBacksOffOnceTheUserStopsTyping()
    {
        var source = Source(refreshInterval: TimeSpan.FromMilliseconds(5));
        var field = Field();
        await TrackUntilReady(source, field);
        await WaitUntil(() => _reader.Reads.Count >= 3);

        _clock.Advance(ActiveWindow);

        await AssertNoReadsFor(TimeSpan.FromMilliseconds(200), _reader.Reads);
    }

    [Fact]
    public async Task TypingAfterABreakRefreshesAtOnceAndKeepsRefreshing()
    {
        var source = Source(refreshInterval: TimeSpan.FromMilliseconds(5));
        var field = Field();
        await TrackUntilReady(source, field);
        _clock.Advance(ActiveWindow);
        await AssertNoReadsFor(TimeSpan.FromMilliseconds(100), _reader.Reads);

        // A request after a screen change reads the same text and is not typing.
        source.Track(field, usesEndpoint: false);
        await AssertNoReadsFor(TimeSpan.FromMilliseconds(100), _reader.Reads);

        var typed = field with { Text = "h", CaretOffset = 1 };
        _current = typed;
        int reads = _reader.Reads.Count;
        source.Track(typed, usesEndpoint: false);

        await WaitUntil(() => _reader.Reads.Count >= reads + 3);
    }

    [Fact]
    public async Task TypingSeenByARefreshKeepsTheFastPace()
    {
        var source = Source(refreshInterval: TimeSpan.FromMilliseconds(5));
        var field = Field();
        await TrackUntilReady(source, field);

        // The refresh reads the field itself, so typing counts even when no request tracks it.
        _clock.Advance(ActiveWindow - TimeSpan.FromSeconds(1));
        _current = field with { Text = "h", CaretOffset = 1 };
        int reads = _reader.Reads.Count;
        await WaitUntil(() => _reader.Reads.Count >= reads + 2);
        _clock.Advance(TimeSpan.FromSeconds(2));

        reads = _reader.Reads.Count;
        await WaitUntil(() => _reader.Reads.Count >= reads + 3);
    }

    [Fact]
    public async Task AnExcerptReadWhileIdleLastsUntilTheNextIdleRefresh()
    {
        var idle = TimeSpan.FromSeconds(10);
        var source = Source(refreshInterval: TimeSpan.FromMilliseconds(5), idleRefreshInterval: idle);
        var field = Field();
        await TrackUntilReady(source, field);
        _clock.Advance(ActiveWindow);
        await AssertNoReadsFor(TimeSpan.FromMilliseconds(100), _reader.Reads);

        // The excerpt is replaced every idle refresh, so it is as current as upstream's.
        _clock.Advance(idle);
        Assert.NotNull(source.For(field));
        _clock.Advance(Lifetime);
        Assert.Null(source.For(field));
    }
}
