using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace LiveMusicCutter.Core;

// ステレオの参照曲から、モノラル化された実機のBGM成分を推定する。
internal static class AdaptiveCanceller
{
    internal const int FftSize = 8192;
    internal const int Hop = 2048;
    private const int Bins = FftSize / 2 + 1;
    private const int FoldFrames = 12;
    private static readonly double[] Window = MakeWindow();

    public static bool IsDualMono(AudioData audio)
    {
        double difference = 0;
        double power = 0;
        for (int i = 0; i < audio.Length; i += 8)
        {
            double left = audio.Left[i];
            double right = audio.Right[i];
            difference += (left - right) * (left - right);
            power += left * left + right * right;
        }
        return difference <= 0.01 * power;
    }

    public static RemovalResult Process(AudioData input, MusicMatch match, bool suppressResidual, bool strong, SeparatorModel? separator = null)
    {
        var fullMono = new float[input.Length];
        for (int i = 0; i < input.Length; i++)
            fullMono[i] = (input.Left[i] + input.Right[i]) * 0.5f;
        int refinedOffset = ReferenceAlignment.Refine(fullMono, match.Track.Audio, match.Offset);
        match = match with { Offset = refinedOffset };
        int first = Math.Max(0, -match.Offset);
        int last = Math.Min(input.Length, match.Track.Audio.Length - match.Offset);
        int length = last - first;
        if (length < AudioData.SampleRate * 2) return new RemovalResult(input, null, 0);

        int frames = length / Hop + 1;
        var left = new Complex[frames][];
        var right = new Complex[frames][];
        var mixed = new Complex[frames][];
        var mono = new float[length];
        Array.Copy(fullMono, first, mono, 0, length);
        AudioData reference = match.Track.Audio;
        for (int frame = 0; frame < frames; frame++)
        {
            int start = frame * Hop - FftSize / 2;
            left[frame] = Transform(reference.Left, first + match.Offset, length, start);
            right[frame] = Transform(reference.Right, first + match.Offset, length, start);
            mixed[frame] = Transform(mono, 0, length, start);
        }

        var prediction = new Complex[frames][];
        for (int frame = 0; frame < frames; frame++) prediction[frame] = new Complex[Bins];
        // 片方の時間区間で伝達関数を推定し、別の時間区間を予測する。
        // 同じ音声で推定と評価を行うと、無関係な効果音まで過学習してしまう。
        for (int fold = 0; fold < 2; fold++)
        {
            for (int bin = 0; bin < Bins; bin++)
            {
                double aa = 0;
                double bb = 0;
                Complex ab = 0;
                Complex ay = 0;
                Complex by = 0;
                for (int frame = 0; frame < frames; frame++)
                {
                    if (frame / FoldFrames % 2 == fold) continue;
                    Complex a = left[frame][bin];
                    Complex b = right[frame][bin];
                    Complex y = mixed[frame][bin];
                    aa += Power(a);
                    bb += Power(b);
                    ab += Complex.Conjugate(a) * b;
                    ay += Complex.Conjugate(a) * y;
                    by += Complex.Conjugate(b) * y;
                }
                double ridge = 0.015 * (aa + bb) + 1e-5;
                aa += ridge;
                bb += ridge;
                double determinant = aa * bb - Power(ab);
                Complex h1 = (bb * ay - ab * by) / determinant;
                Complex h2 = (aa * by - Complex.Conjugate(ab) * ay) / determinant;
                for (int frame = 0; frame < frames; frame++)
                {
                    if (frame / FoldFrames % 2 != fold) continue;
                    prediction[frame][bin] = left[frame][bin] * h1 + right[frame][bin] * h2;
                }
            }
        }

        // 未使用区間でも相関が認められた周波数成分だけを減算する。
        var cross = new double[Bins];
        var predictedPower = new double[Bins];
        var inputPower = new double[Bins];
        for (int bin = 0; bin < Bins; bin++)
            for (int frame = 0; frame < frames; frame++)
            {
                Complex p = prediction[frame][bin];
                Complex y = mixed[frame][bin];
                cross[bin] += (Complex.Conjugate(y) * p).Real;
                predictedPower[bin] += Power(p);
                inputPower[bin] += Power(y);
            }
        var gain = new double[Bins];
        for (int bin = 0; bin < Bins; bin++)
        {
            double c = 0;
            double p = 0;
            double q = 0;
            for (int i = -4; i <= 4; i++)
            {
                int k = Math.Clamp(bin + i, 0, Bins - 1);
                c += cross[k];
                p += predictedPower[k];
                q += inputPower[k];
            }
            double coherence = c / Math.Sqrt(p * q + 1e-9);
            gain[bin] = Math.Clamp(c / (p + 1e-9), 0, 1.3) * Math.Clamp((coherence - 0.07) / 0.20, 0, 1);
        }

        var estimate = new double[length];
        var weight = new double[length];
        var spectrum = new Complex[FftSize];
        for (int frame = 0; frame < frames; frame++)
        {
            for (int bin = 0; bin < Bins; bin++) spectrum[bin] = prediction[frame][bin] * gain[bin];
            spectrum[0] = spectrum[0].Real;
            spectrum[Bins - 1] = spectrum[Bins - 1].Real;
            for (int bin = 1; bin < Bins - 1; bin++) spectrum[FftSize - bin] = Complex.Conjugate(spectrum[bin]);
            Fourier.Inverse(spectrum, FourierOptions.Matlab);
            int start = frame * Hop - FftSize / 2;
            for (int i = 0; i < FftSize; i++)
            {
                int index = start + i;
                if (index < 0 || index >= length) continue;
                estimate[index] += spectrum[i].Real * Window[i];
                weight[index] += Window[i] * Window[i];
            }
        }

        double xy = 0;
        double xx = 0;
        double yy = 0;
        const int fade = AudioData.SampleRate / 50;
        for (int i = 0; i < length; i++)
        {
            double edge = Math.Min(1, Math.Min(i, length - 1 - i) / (double)fade);
            estimate[i] *= edge / Math.Max(weight[i], 1e-9);
            xy += estimate[i] * mono[i];
            xx += mono[i] * mono[i];
            yy += estimate[i] * estimate[i];
        }
        // 特徴量の偶然一致を、波形予測の成功率でも確認する。
        double confidence = xy / Math.Sqrt(xx * yy + 1e-12);
        double improvement = (2 * xy - yy) / Math.Max(xx, 1e-12);
        if (confidence < 0.22 || improvement < 0.015)
            return new RemovalResult(input, null, 0);

        // 照合が確認できた場合だけ、位相が合わず減算できなかった楽曲を抑制する。
        if (suppressResidual && improvement < 0.85)
        {
            estimate = separator == null
                ? ResidualMusicSuppressor.Estimate(left, right, mixed, prediction, gain,
                    length, FftSize, Hop, Window, strong)
                : NeuralMusicSuppressor.Estimate(left, right, mixed, prediction, gain,
                    length, FftSize, Hop, Window, strong, separator);
            for (int i = 0; i < length; i++)
            {
                double edge = Math.Min(1, Math.Min(i, length - 1 - i) / (double)fade);
                estimate[i] *= edge;
            }
            string method = separator != null ? (strong ? "neural-strong" : "neural")
                : (strong ? "adaptive-strong" : "adaptive-mask");
            match = match with { Method = method };
        }

        AudioData output = input.Slice(0, input.Length);
        for (int i = 0; i < length; i++)
        {
            // 左右に共通するBGMだけを引くので、元音声の左右差は維持される。
            output.Left[first + i] -= (float)estimate[i];
            output.Right[first + i] -= (float)estimate[i];
        }
        return new RemovalResult(output, match, length);
    }

    internal static Complex[] Transform(float[] audio, int origin, int length, int start)
    {
        var spectrum = new Complex[FftSize];
        for (int i = 0; i < FftSize; i++)
        {
            int index = start + i;
            if (index >= 0 && index < length) spectrum[i] = audio[origin + index] * Window[i];
        }
        Fourier.Forward(spectrum, FourierOptions.Matlab);
        var half = new Complex[Bins];
        Array.Copy(spectrum, half, Bins);
        return half;
    }

    private static double Power(Complex value)
    {
        return value.Real * value.Real + value.Imaginary * value.Imaginary;
    }

    private static double[] MakeWindow()
    {
        var result = new double[FftSize];
        for (int i = 0; i < result.Length; i++)
            result[i] = Math.Sqrt(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (result.Length - 1)));
        return result;
    }
}
