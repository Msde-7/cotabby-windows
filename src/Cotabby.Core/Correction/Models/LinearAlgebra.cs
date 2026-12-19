using System.Numerics;
using System.Runtime.InteropServices;

namespace Cotabby.Core.Correction.Models;

/// <summary>Tiny deterministic float helpers used by the pure C# model runtime.</summary>
internal static class LinearAlgebra
{
    /// <summary>Dot product of two equal-length vectors.</summary>
    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length) throw new ArgumentException("Vector lengths differ.", nameof(b));
        float sum = 0f;
        int i = 0;
        if (Vector.IsHardwareAccelerated && a.Length >= Vector<float>.Count)
        {
            int width = Vector<float>.Count;
            var acc = Vector<float>.Zero;
            for (; i <= a.Length - width; i += width)
            {
                acc += new Vector<float>(a.Slice(i, width)) * new Vector<float>(b.Slice(i, width));
            }
            for (int lane = 0; lane < width; lane++) sum += acc[lane];
        }
        for (; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    /// <summary>
    /// result[i] = dot(matrix row i, x) + bias[i] for a row-major matrix. Four rows are
    /// accumulated together so the input vector is loaded once per block and short rows avoid
    /// per-row vector setup overhead.
    /// </summary>
    public static void MatVec(
        ReadOnlySpan<float> matrix, int rows, int cols, ReadOnlySpan<float> x,
        ReadOnlySpan<float> bias, Span<float> result)
    {
        if (x.Length != cols || matrix.Length != rows * cols || bias.Length < rows || result.Length < rows)
        {
            throw new ArgumentException("Matrix/vector dimensions do not match.");
        }
        int i = 0;
        int width = Vector<float>.Count;
        if (Vector.IsHardwareAccelerated && cols >= width && cols % width == 0)
        {
            int vecCols = cols / width;
            var mv = MemoryMarshal.Cast<float, Vector<float>>(matrix);
            var xv = MemoryMarshal.Cast<float, Vector<float>>(x);
            for (; i <= rows - 4; i += 4)
            {
                int r0 = i * vecCols;
                int r1 = r0 + vecCols;
                int r2 = r1 + vecCols;
                int r3 = r2 + vecCols;
                var a0 = Vector<float>.Zero;
                var a1 = Vector<float>.Zero;
                var a2 = Vector<float>.Zero;
                var a3 = Vector<float>.Zero;
                for (int k = 0; k < vecCols; k++)
                {
                    var vx = xv[k];
                    a0 += mv[r0 + k] * vx;
                    a1 += mv[r1 + k] * vx;
                    a2 += mv[r2 + k] * vx;
                    a3 += mv[r3 + k] * vx;
                }
                result[i] = HorizontalSum(a0) + bias[i];
                result[i + 1] = HorizontalSum(a1) + bias[i + 1];
                result[i + 2] = HorizontalSum(a2) + bias[i + 2];
                result[i + 3] = HorizontalSum(a3) + bias[i + 3];
            }
        }
        for (; i < rows; i++)
        {
            int offset = i * cols;
            float sum = 0f;
            int k = 0;
            if (Vector.IsHardwareAccelerated && cols >= width)
            {
                var acc = Vector<float>.Zero;
                for (; k <= cols - width; k += width)
                {
                    acc += new Vector<float>(matrix.Slice(offset + k, width)) * new Vector<float>(x.Slice(k, width));
                }
                sum = HorizontalSum(acc);
            }
            for (; k < cols; k++) sum += matrix[offset + k] * x[k];
            result[i] = sum + bias[i];
        }
    }

    private static float HorizontalSum(Vector<float> v)
    {
        float sum = 0f;
        for (int lane = 0; lane < Vector<float>.Count; lane++) sum += v[lane];
        return sum;
    }

    /// <summary>Adds <paramref name="scale"/> * <paramref name="row"/> into <paramref name="target"/>.</summary>
    public static void Axpy(ReadOnlySpan<float> row, float scale, Span<float> target)
    {
        if (row.Length != target.Length) throw new ArgumentException("Vector lengths differ.", nameof(target));
        int i = 0;
        if (Vector.IsHardwareAccelerated && row.Length >= Vector<float>.Count)
        {
            int width = Vector<float>.Count;
            var s = new Vector<float>(scale);
            for (; i <= row.Length - width; i += width)
            {
                var t = new Vector<float>(target.Slice(i, width)) + new Vector<float>(row.Slice(i, width)) * s;
                t.CopyTo(target.Slice(i, width));
            }
        }
        for (; i < row.Length; i++) target[i] += row[i] * scale;
    }

    public static float Sigmoid(float x)
    {
        if (x >= 0f)
        {
            float z = MathF.Exp(-MathF.Min(x, 40f));
            return 1f / (1f + z);
        }
        else
        {
            float z = MathF.Exp(MathF.Max(x, -40f));
            return z / (1f + z);
        }
    }

    public static float SigmoidClipped(float x) => 1f / (1f + MathF.Exp(-Math.Clamp(x, -30f, 30f)));

    public static float Gelu(float x) => 0.5f * x * (1f + MathF.Tanh(0.7978845608f * (x + 0.044715f * x * x * x)));
}
