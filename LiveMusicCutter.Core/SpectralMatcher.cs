using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace LiveMusicCutter.Core;

// 実機のEQ、モノラル化、位相変化に強い時間方向の帯域特徴量で照合する。
internal sealed class SpectralMatcher
{
    private const int FftSize = 1024;
    private const int Hop = 480;
    private const int Radius = 15;
    private const int Trim = 16;
    private const double SearchThreshold = 0.22;
    private const double TrackingThreshold = 0.09;
    private static readonly int[] Bands = { 100, 180, 260, 360, 500, 700, 950, 1300, 1800, 2500, 3500, 4800, 6500, 8500, 11000 };
    private static readonly int BandCount = Bands.Length - 1;
    private static readonly double[] Hann = MakeHann();
    private readonly List<TrackIndex> tracks = new();
    private TrackIndex? previous;
    private int nextOffset;

    private sealed record TrackIndex(ReferenceTrack Track, float[][] Features, Complex[][] Spectra, int Size);

    public SpectralMatcher(IReadOnlyList<ReferenceTrack> references)
    {
        foreach (ReferenceTrack reference in references)
        {
            float[][] features = Extract(reference.Audio);
            int size = 1;
            while (size < features[0].Length + MusicMatcher.BlockFrames / Hop + 1) size *= 2;
            var spectra = new Complex[BandCount][];
            for (int band = 0; band < BandCount; band++)
            {
                var values = new Complex[size];
                for (int i = 0; i < features[band].Length; i++) values[i] = features[band][i];
                Fourier.Forward(values, FourierOptions.Matlab);
                spectra[band] = values;
            }
            tracks.Add(new TrackIndex(reference, features, spectra, size));
        }
    }

    public MusicMatch? Find(AudioData input)
    {
        float[][] features = Extract(input);
        int length = features[0].Length - Trim * 2;
        if (length < 100) return null;

        // 一度特定した曲は、次の解析窓の近傍だけを先に検索する。
        if (previous != null)
        {
            int expected = nextOffset / Hop + Trim;
            int first = Math.Max(0, expected - 5);
            int last = Math.Min(previous.Features[0].Length - length, expected + 5);
            int position = first;
            double best = 0;
            for (int start = first; start <= last; start++)
            {
                double score = 0;
                for (int band = 0; band < BandCount; band++)
                    for (int i = 0; i < length; i++)
                        score += features[band][i + Trim] * previous.Features[band][start + i];
                score /= length;
                if (score > best)
                {
                    position = start;
                    best = score;
                }
            }
            if (best >= TrackingThreshold)
                return new MusicMatch(previous.Track, (position - Trim) * Hop, best, "adaptive");
            Reset();
        }

        // 全帯域の相互相関を周波数領域で合算し、逆FFTは曲ごとに1回だけ行う。
        var inputSpectra = new Dictionary<int, Complex[][]>();
        MusicMatch? match = null;
        foreach (TrackIndex track in tracks)
        {
            if (!inputSpectra.TryGetValue(track.Size, out Complex[][]? spectra))
            {
                spectra = new Complex[BandCount][];
                for (int band = 0; band < BandCount; band++)
                {
                    var values = new Complex[track.Size];
                    for (int i = 0; i < length; i++) values[i] = features[band][i + Trim];
                    Fourier.Forward(values, FourierOptions.Matlab);
                    spectra[band] = values;
                }
                inputSpectra.Add(track.Size, spectra);
            }
            var correlation = new Complex[track.Size];
            for (int band = 0; band < BandCount; band++)
                for (int i = 0; i < correlation.Length; i++)
                    correlation[i] += track.Spectra[band][i] * Complex.Conjugate(spectra[band][i]);
            Fourier.Inverse(correlation, FourierOptions.Matlab);
            int limit = track.Features[0].Length - length;
            for (int i = 0; i <= limit; i++)
            {
                double score = correlation[i].Real / length;
                if (score >= SearchThreshold && (match == null || score > match.Confidence))
                    match = new MusicMatch(track.Track, (i - Trim) * Hop, score, "adaptive");
            }
        }
        return match;
    }

    public MusicMatch? FindNear(AudioData input, ReferenceTrack reference, int expectedOffset)
    {
        TrackIndex? track = FindTrack(reference);
        if (track == null) return null;
        float[][] features = Extract(input);
        int length = features[0].Length - Trim * 2;
        if (length < 100) return null;
        int expected = expectedOffset / Hop;
        double best = 0;
        int offset = expected;
        for (int lag = expected - 10; lag <= expected + 10; lag++)
        {
            double score = ScoreRange(features, track.Features, lag, Trim, length);
            if (score > best)
            {
                best = score;
                offset = lag;
            }
        }
        if (best < 0.12) return null;
        return new MusicMatch(reference, offset * Hop, best, "adaptive");
    }

    // 窓全体が一致していても、その前後に別の音が含まれることがある。
    // 出力ブロックごとに確認する。短い区間は0.5秒の文脈を使い、特徴量不足を防ぐ。
    public double[] LocalScores(AudioData input, MusicMatch match, int blockFrames)
    {
        int count = (input.Length + blockFrames - 1) / blockFrames;
        var scores = new double[count];
        TrackIndex? track = FindTrack(match.Track);
        if (track == null) return scores;
        float[][] features = Extract(input);
        int expected = (int)Math.Round((double)match.Offset / Hop);
        for (int block = 0; block < count; block++)
        {
            int first = block * blockFrames / Hop;
            int last = Math.Min(features[0].Length, (block + 1) * blockFrames / Hop);
            if (blockFrames < AudioData.SampleRate / 2)
            {
                int context = AudioData.SampleRate / (2 * Hop);
                int center = (first + last) / 2;
                first = center - context / 2;
                last = first + context;
                if (first < Trim)
                {
                    first = Trim;
                    last = first + context;
                }
                int end = features[0].Length - Trim;
                if (last > end)
                {
                    last = end;
                    first = last - context;
                }
            }
            first = Math.Max(Trim, first);
            last = Math.Min(features[0].Length - Trim, last);
            for (int lag = expected - 5; lag <= expected + 5; lag++)
            {
                double score = ScoreRange(features, track.Features, lag, first, last - first);
                scores[block] = Math.Max(scores[block], score);
            }
        }
        return scores;
    }

    private TrackIndex? FindTrack(ReferenceTrack reference)
    {
        foreach (TrackIndex track in tracks)
            if (ReferenceEquals(track.Track, reference)) return track;
        return null;
    }

    private static double ScoreRange(float[][] input, float[][] reference, int lag, int first, int length)
    {
        int start = Math.Max(first, -lag);
        int end = Math.Min(first + length, reference[0].Length - lag);
        if (end - start < 20 || length <= 0) return 0;
        double sum = 0;
        for (int band = 0; band < BandCount; band++)
            for (int i = start; i < end; i++)
                sum += input[band][i] * reference[band][i + lag];
        return sum / length;
    }

    public void Accept(MusicMatch match, int length)
    {
        foreach (TrackIndex track in tracks)
        {
            if (ReferenceEquals(track.Track, match.Track))
            {
                previous = track;
                nextOffset = match.Offset + length;
                return;
            }
        }
    }

    public void Reset()
    {
        previous = null;
    }

    private static float[][] Extract(AudioData audio)
    {
        // 24kHzに間引いたモノラル音声を、10ms単位の対数帯域エネルギーに変換する。
        float[] mono = audio.Downsample(2);
        int frames = mono.Length / (Hop / 2) + 1;
        var result = new float[BandCount][];
        for (int band = 0; band < BandCount; band++) result[band] = new float[frames];
        var fft = new Complex[FftSize];
        for (int frame = 0; frame < frames; frame++)
        {
            int start = frame * (Hop / 2) - FftSize / 2;
            for (int i = 0; i < FftSize; i++)
            {
                int index = start + i;
                fft[i] = index >= 0 && index < mono.Length ? mono[index] * Hann[i] : 0;
            }
            Fourier.Forward(fft, FourierOptions.Matlab);
            for (int band = 0; band < BandCount; band++)
            {
                int lo = Bands[band] * FftSize / 24000;
                int hi = Math.Max(lo + 1, Bands[band + 1] * FftSize / 24000);
                double power = 0;
                for (int i = lo; i < hi; i++) power += fft[i].Real * fft[i].Real + fft[i].Imaginary * fft[i].Imaginary;
                result[band][frame] = (float)Math.Log(power / (hi - lo) + 0.001);
            }
        }

        // ゆっくりした音量・EQの差を除き、時間的な変化だけを比較する。
        for (int band = 0; band < BandCount; band++)
        {
            float[] values = result[band];
            var prefix = new double[frames + 1];
            for (int i = 0; i < frames; i++) prefix[i + 1] = prefix[i] + values[i];
            float first = values[0];
            float last = values[^1];
            for (int i = 0; i < frames; i++)
            {
                int lo = Math.Max(0, i - Radius);
                int hi = Math.Min(frames, i + Radius + 1);
                double sum = prefix[hi] - prefix[lo];
                sum += Math.Max(0, Radius - i) * first;
                sum += Math.Max(0, i + Radius + 1 - frames) * last;
                values[i] = (float)Math.Clamp(values[i] - sum / (Radius * 2 + 1), -3, 3);
            }
        }
        for (int i = 0; i < frames; i++)
        {
            double power = 0;
            for (int band = 0; band < BandCount; band++) power += result[band][i] * result[band][i];
            double norm = Math.Sqrt(power) + 0.15;
            for (int band = 0; band < BandCount; band++) result[band][i] /= (float)norm;
        }
        return result;
    }

    private static double[] MakeHann()
    {
        var window = new double[FftSize];
        for (int i = 0; i < window.Length; i++) window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (window.Length - 1));
        return window;
    }
}
