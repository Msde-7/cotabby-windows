using System.Text.Json;

namespace Cotabby.Core.Tests.Correction;

internal static class Fixtures
{
    public static string Directory => Path.Combine(AppContext.BaseDirectory, "Correction", "Fixtures");

    public static string ResourcesDirectory => Path.Combine(AppContext.BaseDirectory, "Resources", "Correction");

    public static JsonElement Load(string name)
    {
        string path = Path.Combine(Directory, name);
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.Clone();
    }

    public static void AssertClose(double expected, double actual, double relativeTolerance = 1e-4, double absoluteTolerance = 1e-4)
    {
        double allowed = Math.Max(absoluteTolerance, Math.Abs(expected) * relativeTolerance);
        double diff = Math.Abs(expected - actual);
        Assert.True(diff <= allowed, $"expected {expected:R} but got {actual:R} (diff {diff:R}, allowed {allowed:R})");
    }
}
