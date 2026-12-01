using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace LiveMusicCutter.Core;

internal static class ReferenceAlignment
{
    private const int SearchRadius = 1440;
    private const int ChunkFrames = 24000;
    private const int FftSize = 32768;

    public static int Refine(float[] input, AudioData reference, int offset)
    {
        int first = Math.Max(0, SearchRadius - offset);
        int last = Math.Min(input.Length, reference.Length - offset - SearchRadius);
        if (last - first < ChunkFrames) return offset;

        int referenceStart = offset + first - SearchRadius;
        int referenceLength = last - first + SearchRadius * 2;
        var source = new float[referenceLength];
        for (int i = 0; i < source.Length; i++)
        {
            int index = referenceStart + i;
            source[i] = (reference.Left[index] + reference.Right[index]) * 0.5f;
        }

        double[] target = Filter(input);
        double[] filtered = Filter(source);
        var targetFft = new Complex[FftSize];
        var sourceFft = new Complex[FftSize];
        var candidates = new List<(int Lag, double Score)>();
        var prefix = new double[ChunkFrames + SearchRadius * 2 + 1];

        // 短い区間の相互相関を求め、強い効果音がある区間の影響を中央値で抑える。
        for (int start = first; start + ChunkFrames <= last; start += ChunkFrames)
        {
            Array.Clear(targetFft);
            Array.Clear(sourceFft);
            double targetPower = 0;
            for (int i = 0; i < ChunkFrames; i++)
            {
                double value = target[start + i];
                targetFft[i] = value;
                targetPower += value * value;
            }
            int count = ChunkFrames + SearchRadius * 2;
            for (int i = 0; i < count; i++)
            {
                double value = filtered[start - first + i];
                sourceFft[i] = value;
                prefix[i + 1] = prefix[i] + value * value;
            }
            Fourier.Forward(targetFft, FourierOptions.Matlab);
            Fourier.Forward(sourceFft, FourierOptions.Matlab);
            for (int i = 0; i < FftSize; i++)
                sourceFft[i] *= Complex.Conjugate(targetFft[i]);
            Fourier.Inverse(sourceFft, FourierOptions.Matlab);

            int bestLag = 0;
            double bestScore = 0;
            for (int i = 0; i <= SearchRadius * 2; i++)
            {
                double power = prefix[i + ChunkFrames] - prefix[i];
                double score = Math.Abs(sourceFft[i].Real) / Math.Sqrt(targetPower * power + 1e-12);
                if (score <= bestScore) continue;
                bestScore = score;
                bestLag = i - SearchRadius;
            }
            if (bestScore >= 0.12) candidates.Add((bestLag, bestScore));
        }
        if (candidates.Count == 0) return offset;
        candidates.Sort(CompareScore);
        int keep = Math.Max(1, candidates.Count / 2);
        var lags = new int[keep];
        for (int i = 0; i < keep; i++) lags[i] = candidates[i].Lag;
        Array.Sort(lags);
        return offset + lags[keep / 2];
    }

    private static int CompareScore((int Lag, double Score) a, (int Lag, double Score) b)
    {
        return b.Score.CompareTo(a.Score);
    }

    private static double[] Filter(float[] samples)
    {
        // 低音の周期的な相関ピークを弱め、中高域の時間情報を強調する。
        double lowCoefficient = 1 - Math.Exp(-2 * Math.PI * 180 / AudioData.SampleRate);
        double highCoefficient = 1 - Math.Exp(-2 * Math.PI * 6000 / AudioData.SampleRate);
        var result = new double[samples.Length];
        double low = 0;
        double high = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            low += lowCoefficient * (samples[i] - low);
            high += highCoefficient * (samples[i] - low - high);
            result[i] = high;
        }
        return result;
    }
}
