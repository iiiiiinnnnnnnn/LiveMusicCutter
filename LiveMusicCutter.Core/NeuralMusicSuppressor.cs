using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace LiveMusicCutter.Core;

internal static class NeuralMusicSuppressor
{
    public static double[] Estimate(Complex[][] left, Complex[][] right, Complex[][] mixed,
        Complex[][] prediction, double[] coherentGain, int length, int fftSize, int hop,
        double[] window, bool strong, SeparatorModel model)
    {
        int frames = mixed.Length;
        int bins = fftSize / 2 + 1;
        var residual = new Complex[frames][];
        for (int frame = 0; frame < frames; frame++)
        {
            residual[frame] = new Complex[bins];
            for (int bin = 0; bin < bins; bin++)
                residual[frame][bin] = mixed[frame][bin] - prediction[frame][bin] * coherentGain[bin];
        }
        float[] features = SeparationFeatures.Build(left, right, residual);
        float[] masks = model.Predict(features);
        double exponent = strong ? 4.0 : 1.0;
        for (int i = 0; i < masks.Length; i++)
            masks[i] = (float)Math.Pow(Math.Clamp(masks[i], 0.035, 1), exponent);

        var estimate = new double[length];
        var weights = new double[length];
        var spectrum = new Complex[fftSize];
        for (int frame = 0; frame < frames; frame++)
        {
            int before = Math.Max(0, frame - 1);
            int after = Math.Min(frames - 1, frame + 1);
            for (int bin = 0; bin < bins; bin++)
            {
                // 時間方向だけを平滑化し、隣接周波数の効果音まで一律に抑えない。
                double gain = (masks[before * bins + bin] + masks[frame * bins + bin]
                    + masks[after * bins + bin]) / 3;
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
}
