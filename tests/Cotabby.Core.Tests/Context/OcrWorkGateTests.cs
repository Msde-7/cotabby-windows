using Cotabby.Core.Context;

namespace Cotabby.Core.Tests.Context;

public sealed class OcrWorkGateTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private static Task<string?> Text(string text) => Task.FromResult<string?>(text);

    [Fact]
    public async Task APassThatNeverReturns_ReleasesItsCallerAndRefusesTheNextUntilItDoes()
    {
        var gate = new OcrWorkGate(TimeSpan.FromMilliseconds(100));
        var stuck = new TaskCompletionSource<string?>();
        bool refusedRan = false;

        Assert.Null(await gate.RunAsync(() => stuck.Task, CancellationToken.None).WaitAsync(Long));
        Assert.Null(await gate.RunAsync(() =>
        {
            refusedRan = true;
            return Text("late");
        }, CancellationToken.None).WaitAsync(Long));

        stuck.SetResult("done");
        Assert.Equal("next", await gate.RunAsync(() => Text("next"), CancellationToken.None));
        Assert.False(refusedRan);
    }

    [Fact]
    public async Task PassesNeverOverlap_AlsoWhenACallerStopsWaiting()
    {
        var gate = new OcrWorkGate(Long);
        var first = new TaskCompletionSource<string?>();
        using var cts = new CancellationTokenSource();
        var abandoned = gate.RunAsync(() => first.Task, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);

        bool started = false;
        var second = gate.RunAsync(() =>
        {
            started = true;
            return Text("second");
        }, CancellationToken.None);
        Assert.False(started);

        first.SetResult("first");
        Assert.Equal("second", await second.WaitAsync(Long));
    }

    [Fact]
    public async Task APassThatFails_LetsTheNextOneRun()
    {
        var gate = new OcrWorkGate(Long);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => gate.RunAsync<string>(() => throw new InvalidOperationException(), CancellationToken.None));

        Assert.Equal("next", await gate.RunAsync(() => Text("next"), CancellationToken.None).WaitAsync(Long));
    }
}
