using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace LiveMusicCutter.Core;

public sealed record MusicMatch(ReferenceTrack Track, int Offset, double Confidence, string Method = "waveform");

public sealed class MusicMatcher
{
    public const int BlockSeconds = 5;
    public const int BlockFrames = AudioData.SampleRate * BlockSeconds;
    private const int Factor = 12;
    private const int MinimumOverlap = AudioData.SampleRate / Factor * 2;
    private readonly List<IndexedTrack> tracks = new();

    private sealed record IndexedTrack(ReferenceTrack Track, float[] Low, double[] Power, Complex[] Spectrum);

    public MusicMatcher(IReadOnlyList<ReferenceTrack> references)
    {
        foreach (ReferenceTrack reference in references)
        {
            float[] low = reference.Audio.Downsample(Factor);
            int fftLength = 1;
            while (fftLength < low.Length + BlockFrames / Factor) fftLength *= 2;
            var spectrum = new Complex[fftLength];
            for (int i = 0; i < low.Length; i++) spectrum[i] = low[i];
            Fourier.Forward(spectrum, FourierOptions.Matlab);
            tracks.Add(new IndexedTrack(reference, low, PrefixPower(low), spectrum));
        }
    }

    public MusicMatch? Find(AudioData input)
    {
        if (input.Length > BlockFrames) throw new ArgumentException("Input exceeds five seconds.");
        float[] low = input.Downsample(Factor);
        if (low.Length < MinimumOverlap) return null;
        double[] inputPower = PrefixPower(low);
        if (inputPower[^1] / low.Length < 1e-9) return null;
        MusicMatch? best = null;
        var inputSpectra = new Dictionary<int, Complex[]>();
        foreach (IndexedTrack track in tracks)
        {
            int size = track.Spectrum.Length;
            if (!inputSpectra.TryGetValue(size, out Complex[]? spectrum))
            {
                spectrum = new Complex[size];
                for (int i = 0; i < low.Length; i++) spectrum[i] = low[i];
                Fourier.Forward(spectrum, FourierOptions.Matlab);
                inputSpectra.Add(size, spectrum);
            }
            var correlation = new Complex[size];
            for (int i = 0; i < size; i++) correlation[i] = track.Spectrum[i] * Complex.Conjugate(spectrum[i]);
            Fourier.Inverse(correlation, FourierOptions.Matlab);

            // FFTによる全再生位置の相互相関を、重なった区間の音量で正規化する。
            double bestScore = 0;
            int bestLag = 0;
            for (int lag = -low.Length + MinimumOverlap; lag <= track.Low.Length - MinimumOverlap; lag++)
            {
                int start = Math.Max(0, -lag);
                int end = Math.Min(low.Length, track.Low.Length - lag);
                double xPower = inputPower[end] - inputPower[start];
                double rPower = track.Power[end + lag] - track.Power[start + lag];
                if (xPower < 1e-7 || rPower < 1e-7) continue;
                int index = lag >= 0 ? lag : size + lag;
                double score = Math.Abs(correlation[index].Real) / Math.Sqrt(xPower * rPower);
                score *= Math.Sqrt((double)(end - start) / low.Length);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestLag = lag;
                }
            }
            if (bestScore < 0.30) continue;

            // 4 kHzで候補を特定した後、48 kHzの波形でサンプル単位に同期する。
            int approximate = bestLag * Factor;
            int refined = approximate;
            double confidence = 0;
            for (int lag = approximate - Factor * 2; lag <= approximate + Factor * 2; lag++)
            {
                var left = SignalStats.Measure(input.Left, track.Track.Audio.Left, lag, 0, input.Length, 12);
                var right = SignalStats.Measure(input.Right, track.Track.Audio.Right, lag, 0, input.Length, 12);
                double score = (left.Correlation + right.Correlation) * 0.5;
                score *= Math.Sqrt((double)left.Count * 12 / input.Length);
                if (score > confidence)
                {
                    confidence = score;
                    refined = lag;
                }
            }
            if (confidence >= 0.35 && (best == null || confidence > best.Confidence))
                best = new MusicMatch(track.Track, refined, confidence);
        }
        return best;
    }

    internal MusicMatch? FindNear(AudioData input, MusicMatch previous, int advance)
    {
        int expected = previous.Offset + advance;
        if (input.Length < AudioData.SampleRate * 2) return null;
        AudioData reference = previous.Track.Audio;
        int bestLag = expected;
        double bestScore = 0;
        for (int lag = expected - 24; lag <= expected + 24; lag++)
        {
            SignalStats left = SignalStats.Measure(input.Left, reference.Left, lag, 0, input.Length, 12);
            SignalStats right = SignalStats.Measure(input.Right, reference.Right, lag, 0, input.Length, 12);
            double score = (left.Correlation + right.Correlation) * 0.5;
            score *= Math.Sqrt(Math.Min(1, (double)left.Count * 12 / input.Length));
            if (score > bestScore)
            {
                bestScore = score;
                bestLag = lag;
            }
        }
        return bestScore >= 0.55 ? new MusicMatch(previous.Track, bestLag, bestScore) : null;
    }

    private static double[] PrefixPower(float[] data)
    {
        var result = new double[data.Length + 1];
        for (int i = 0; i < data.Length; i++) result[i + 1] = result[i] + (double)data[i] * data[i];
        return result;
    }
}
