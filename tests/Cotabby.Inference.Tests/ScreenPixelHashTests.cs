using Cotabby.Core.Context;
using Cotabby.Win32.Visual;

namespace Cotabby.Inference.Tests;

public class ScreenPixelHashTests
{
    private const int Width = 40;
    private const int Height = 30;

    private static readonly OcrBounds Field = new(0.25, 0.5, 0.5, 0.2);

    /// <summary>A gray image with one block of a few pixels painted, enough that the sampling meets it.</summary>
    private static ulong HashWithBlockAt(int x, int y, OcrBounds? ignored)
    {
        var pixels = new byte[Width * Height * 4];
        Array.Fill(pixels, (byte)128);
        for (int row = y; row < y + 3; row++) pixels.AsSpan((row * Width + x) * 4, 8 * 4).Clear();
        return WindowsScreenTextReader.PixelHash(pixels, Width, Height, ignored);
    }

    [Fact]
    public void TypingInTheFieldLeavesTheHashAlone()
    {
        Assert.Equal(HashWithBlockAt(12, 16, Field), HashWithBlockAt(20, 17, Field));
        Assert.NotEqual(HashWithBlockAt(12, 16, null), HashWithBlockAt(20, 17, null));
    }

    [Theory]
    [InlineData(12, 5)]
    [InlineData(12, 24)]
    [InlineData(1, 16)]
    [InlineData(31, 16)]
    public void AChangeOutsideTheFieldMovesTheHash(int x, int y)
    {
        Assert.NotEqual(HashWithBlockAt(12, 16, Field), HashWithBlockAt(x, y, Field));
    }
}
