namespace Cotabby.Core.Correction.Models;

/// <summary>
/// Pure C# port of retype's <c>NeuralTypoScorer</c>: a 32 -> 64 -> 32 -> 1 GELU MLP with a
/// calibrated abstention threshold. Features are standardized with the exported mean and std.
/// </summary>
public sealed class TypoMlpModel
{
    public const int FeatureDim = 32;

    private readonly float[] _mean;
    private readonly float[] _std;
    private readonly float[] _w1;
    private readonly float[] _b1;
    private readonly float[] _w2;
    private readonly float[] _b2;
    private readonly float[] _w3;
    private readonly float _b3;
    private readonly float _threshold;

    private TypoMlpModel(
        float[] mean, float[] std, float[] w1, float[] b1, float[] w2, float[] b2,
        float[] w3, float b3, float threshold)
    {
        _mean = mean;
        _std = std;
        _w1 = w1;
        _b1 = b1;
        _w2 = w2;
        _b2 = b2;
        _w3 = w3;
        _b3 = b3;
        _threshold = threshold;
    }

    /// <summary>Minimum probability the gate requires before suggesting a correction.</summary>
    public float Threshold => _threshold;

    public static TypoMlpModel Load(CBinReader reader)
    {
        var mean = reader.ReadFloat32("feat_mean", FeatureDim);
        var std = reader.ReadFloat32("feat_std", FeatureDim);
        for (int i = 0; i < std.Length; i++) std[i] = Math.Max(std[i], 1e-6f);
        var w1 = reader.ReadFloat32("w1", 64, FeatureDim);
        var b1 = reader.ReadFloat32("b1", 64);
        var w2 = reader.ReadFloat32("w2", 32, 64);
        var b2 = reader.ReadFloat32("b2", 32);
        var w3 = reader.ReadFloat32("w3", 1, FeatureDim);
        var b3 = reader.ReadFloat32("b3", 1);
        float threshold = reader.ReadScalar("threshold");
        return new TypoMlpModel(mean, std, w1, b1, w2, b2, w3, b3[0], threshold);
    }

    /// <summary>Pre-sigmoid score for a 32-dimensional feature vector.</summary>
    public float PredictLogit(ReadOnlySpan<float> features)
    {
        if (features.Length != FeatureDim) throw new ArgumentException("Expected 32 features.", nameof(features));
        Span<float> x = stackalloc float[FeatureDim];
        for (int i = 0; i < FeatureDim; i++) x[i] = (features[i] - _mean[i]) / _std[i];
        Span<float> h1 = stackalloc float[64];
        for (int j = 0; j < 64; j++)
        {
            h1[j] = LinearAlgebra.Gelu(LinearAlgebra.Dot(_w1.AsSpan(j * FeatureDim, FeatureDim), x) + _b1[j]);
        }
        Span<float> h2 = stackalloc float[32];
        for (int j = 0; j < 32; j++)
        {
            h2[j] = LinearAlgebra.Gelu(LinearAlgebra.Dot(_w2.AsSpan(j * 64, 64), h1) + _b2[j]);
        }
        return LinearAlgebra.Dot(_w3.AsSpan(0, FeatureDim), h2) + _b3;
    }

    /// <summary>Calibrated probability that the correction is safe (sigmoid of <see cref="PredictLogit"/>).</summary>
    public float PredictProbability(ReadOnlySpan<float> features) => LinearAlgebra.Sigmoid(PredictLogit(features));
}
