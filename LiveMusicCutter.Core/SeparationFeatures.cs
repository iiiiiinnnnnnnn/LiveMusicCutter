using System.Numerics;

namespace LiveMusicCutter.Core;

// 周波数ごとの音量差と、参照曲の倍音・発音タイミングを比較する。
internal static class SeparationFeatures
{
    public const int Count = 8;

    public static float[] Build(Complex[][] left, Complex[][] right, Complex[][] residual)
    {
        int frames = residual.Length;
        int bins = residual[0].Length;
        var raw = new double[frames][];
        var reference = new double[frames][];
        var observedNarrow = new double[frames][];
        var referenceNarrow = new double[frames][];
        var observedWide = new double[frames][];
        var referenceWide = new double[frames][];
        for (int frame = 0; frame < frames; frame++)
        {
            raw[frame] = new double[bins];
            reference[frame] = new double[bins];
            for (int bin = 0; bin < bins; bin++)
            {
                raw[frame][bin] = Power(residual[frame][bin]);
                reference[frame][bin] = (Power(left[frame][bin]) + Power(right[frame][bin])) * 0.5;
            }
            observedNarrow[frame] = Smooth(raw[frame], 1);
            referenceNarrow[frame] = Smooth(reference[frame], 1);
            observedWide[frame] = Smooth(observedNarrow[frame], 4);
            referenceWide[frame] = Smooth(referenceNarrow[frame], 4);
        }

        // 参照曲が十分に鳴っている区間のみから音量比を推定する。
        // 一時的な効果音が推定値を大きく変えないよう中央値を使用する。
        var scales = new double[bins];
        var samples = new double[frames];
        for (int bin = 0; bin < bins; bin++)
        {
            for (int frame = 0; frame < frames; frame++)
                samples[frame] = referenceNarrow[frame][bin];
            Array.Sort(samples);
            double threshold = Math.Max(Median(samples, frames), 1e-6);
            int count = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                double q = referenceNarrow[frame][bin];
                if (q < threshold) continue;
                samples[count++] = observedNarrow[frame][bin] / (q + 1e-6);
            }
            if (count == 0) continue;
            Array.Sort(samples, 0, count);
            scales[bin] = Median(samples, count);
        }
        scales = Smooth(scales, 3);

        var result = new float[frames * bins * Count];
        for (int frame = 0; frame < frames; frame++)
        {
            int previous = Math.Max(0, frame - 1);
            for (int bin = 0; bin < bins; bin++)
            {
                double p = observedNarrow[frame][bin];
                double q = referenceNarrow[frame][bin];
                double pb = observedWide[frame][bin];
                double qb = referenceWide[frame][bin];
                double expected = q * scales[bin];
                int index = (frame * bins + bin) * Count;
                result[index] = LogRatio(expected, p);
                result[index + 1] = LogRatio(qb * scales[bin], pb);
                result[index + 2] = LogRatio(reference[frame][bin], qb);
                result[index + 3] = LogRatio(raw[frame][bin], pb);
                result[index + 4] = LogRatio(p, observedNarrow[previous][bin]);
                result[index + 5] = LogRatio(q, referenceNarrow[previous][bin]);
                result[index + 6] = LogRatio(raw[frame][bin], expected);
                result[index + 7] = LogRatio(p, pb);
            }
        }
        return result;
    }

    private static float LogRatio(double a, double b)
    {
        return (float)(Math.Clamp(Math.Log((a + 1e-6) / (b + 1e-6)), -8, 8) / 4);
    }

    private static double Median(double[] values, int count)
    {
        int middle = count / 2;
        return count % 2 == 0 ? (values[middle - 1] + values[middle]) * 0.5 : values[middle];
    }

    internal static double Power(Complex value)
    {
        return value.Real * value.Real + value.Imaginary * value.Imaginary;
    }

    private static double[] Smooth(double[] values, int radius)
    {
        var result = new double[values.Length];
        double sum = 0;
        for (int i = -radius; i <= radius; i++) sum += values[Math.Clamp(i, 0, values.Length - 1)];
        for (int i = 0; i < values.Length; i++)
        {
            result[i] = Math.Max(0, sum / (radius * 2 + 1));
            sum -= values[Math.Clamp(i - radius, 0, values.Length - 1)];
            sum += values[Math.Clamp(i + radius + 1, 0, values.Length - 1)];
        }
        return result;
    }
}
