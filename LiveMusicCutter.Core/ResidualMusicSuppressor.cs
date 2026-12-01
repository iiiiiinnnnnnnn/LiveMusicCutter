using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace LiveMusicCutter.Core;

internal static class ResidualMusicSuppressor
{
    public static double[] Estimate(Complex[][] left, Complex[][] right, Complex[][] mixed,
        Complex[][] prediction, double[] coherentGain, int length, int fftSize, int hop,
        double[] window, bool strong)
    {
        int frames = mixed.Length;
        int bins = fftSize / 2 + 1;
        var residual = new Complex[frames][];
        var observedPower = new double[frames][];
        var referencePower = new double[frames][];
        for (int frame = 0; frame < frames; frame++)
        {
            residual[frame] = new Complex[bins];
            var observed = new double[bins];
            var reference = new double[bins];
            for (int bin = 0; bin < bins; bin++)
            {
                Complex remaining = mixed[frame][bin] - prediction[frame][bin] * coherentGain[bin];
                residual[frame][bin] = remaining;
                observed[bin] = Power(remaining);
                reference[bin] = (Power(left[frame][bin]) + Power(right[frame][bin])) * 0.5;
            }
            observedPower[frame] = Smooth(observed, 4);
            referencePower[frame] = Smooth(reference, 4);
        }

        // 観測音と参照曲のパワー比の分位点を使用し、短い効果音の影響をBGMの音量推定で抑える。
        // 強モードでは上側の分位点も使うため、BGMが残りにくい代わりに効果音が劣化しやすい。
        double quantile = strong ? 0.70 : 0.55;
        double subtraction = strong ? 3.0 : 2.0;
        double minimumPowerGain = strong ? 0.004 : 0.01;
        var ratios = new double[bins];
        var samples = new double[frames];
        for (int bin = 0; bin < bins; bin++)
        {
            for (int frame = 0; frame < frames; frame++)
                samples[frame] = observedPower[frame][bin] / (referencePower[frame][bin] + 1e-6);
            Array.Sort(samples);
            double position = (frames - 1) * quantile;
            int low = (int)position;
            int high = Math.Min(frames - 1, low + 1);
            ratios[bin] = samples[low] + (samples[high] - samples[low]) * (position - low);
        }
        ratios = Smooth(ratios, 4);

        var mask = new double[frames][];
        for (int frame = 0; frame < frames; frame++)
        {
            mask[frame] = new double[bins];
            for (int bin = 0; bin < bins; bin++)
            {
                double expectedMusic = referencePower[frame][bin] * ratios[bin];
                double gain = 1 - subtraction * expectedMusic / (observedPower[frame][bin] + 1e-9);
                mask[frame][bin] = Math.Sqrt(Math.Clamp(gain, minimumPowerGain, 1));
            }
            mask[frame] = Smooth(mask[frame], 1);
        }

        var estimate = new double[length];
        var weights = new double[length];
        var spectrum = new Complex[fftSize];
        for (int frame = 0; frame < frames; frame++)
        {
            int before = Math.Max(0, frame - 1);
            int after = Math.Min(frames - 1, frame + 1);
            for (int bin = 0; bin < bins; bin++)
            {
                double gain = (mask[before][bin] + mask[frame][bin] + mask[after][bin]) / 3;
                spectrum[bin] = mixed[frame][bin] - residual[frame][bin] * gain;
            }
            spectrum[0] = spectrum[0].Real;
            spectrum[bins - 1] = spectrum[bins - 1].Real;
            for (int bin = 1; bin < bins - 1; bin++)
                spectrum[fftSize - bin] = Complex.Conjugate(spectrum[bin]);
            Fourier.Inverse(spectrum, FourierOptions.Matlab);
            int start = frame * hop - fftSize / 2;
            for (int i = 0; i < fftSize; i++)
            {
                int index = start + i;
                if (index < 0 || index >= length) continue;
                estimate[index] += spectrum[i].Real * window[i];
                weights[index] += window[i] * window[i];
            }
        }
        for (int i = 0; i < length; i++) estimate[i] /= Math.Max(weights[i], 1e-9);
        return estimate;
    }

    private static double Power(Complex value)
    {
        return value.Real * value.Real + value.Imaginary * value.Imaginary;
    }

    private static double[] Smooth(double[] values, int radius)
    {
        var result = new double[values.Length];
        double sum = 0;
        for (int i = -radius; i <= radius; i++)
            sum += values[Math.Clamp(i, 0, values.Length - 1)];
        for (int i = 0; i < values.Length; i++)
        {
            result[i] = sum / (radius * 2 + 1);
            sum -= values[Math.Clamp(i - radius, 0, values.Length - 1)];
            sum += values[Math.Clamp(i + radius + 1, 0, values.Length - 1)];
        }
        return result;
    }
}
