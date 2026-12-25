using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class FirstTextLatencyTests
{
    [Fact]
    public void OneSlowRequestDoesNotChangeTheTypicalLatency()
    {
        var latency = new FirstTextLatency();
        Assert.Null(latency.Typical);

        latency.Record(40);
        latency.Record(900);
        latency.Record(45);
        Assert.Equal(45, latency.Typical);

        // Only the last three count.
        latency.Record(700);
        Assert.Equal(700, latency.Typical);

        latency.Clear();
        Assert.Null(latency.Typical);
    }
}
