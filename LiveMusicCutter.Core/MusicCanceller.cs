namespace LiveMusicCutter.Core;

public sealed record RemovalResult(AudioData Audio, MusicMatch? Match, int RemovedFrames);

public sealed class MusicCanceller : IDisposable
{
    private const int Window = AudioData.SampleRate / 4;
    private const int Fade = AudioData.SampleRate / 100;
    private readonly MusicMatcher matcher;
    private readonly SpectralMatcher spectralMatcher;
    private readonly MatchModel? model;
    private readonly SeparatorModel? separator;
    private readonly bool strongSuppression;
    private MusicMatch? previousAdaptive;
    private int previousLength;
    private int missingAdaptiveFrames;
    private int confirmationFrames;
    private bool adaptiveConfirmed;
    private MusicMatch? previousWaveform;
    private int previousWaveformAdvance;

    public MusicCanceller(string modelFolder, bool useAi = true, bool strongSuppression = false, bool neural = false)
        : this(ModelStore.Load(modelFolder), useAi ? Path.Combine(modelFolder, ModelStore.WeightsFile) : null,
            strongSuppression, neural ? Path.Combine(modelFolder, ModelStore.SeparatorFile) : null) { }

    public MusicCanceller(IReadOnlyList<ReferenceTrack> tracks, string? weights = null, bool strongSuppression = false, string? separatorWeights = null)
    {
        this.strongSuppression = strongSuppression;
        if (separatorWeights != null)
        {
            if (!File.Exists(separatorWeights))
                throw new FileNotFoundException("分離モデルがありません。Learn --separator で学習してください。", separatorWeights);
            separator = new SeparatorModel();
            separator.Load(separatorWeights);
        }
        matcher = new MusicMatcher(tracks);
        spectralMatcher = new SpectralMatcher(tracks);
        if (weights != null)
        {
            model = new MatchModel();
            model.Load(weights);
        }
    }

    // 実際の窓間隔を通知する。検索中と追跡中で間隔が異なっても予測位置を合わせる。
    internal void PrepareBufferedWindow(int advance)
    {
        previousLength = advance;
        previousWaveformAdvance = advance;
        if (previousAdaptive != null)
            spectralMatcher.Accept(previousAdaptive, advance + missingAdaptiveFrames);
    }

    public RemovalResult Process(AudioData input, int? advanceFrames = null, int trackingHoldFrames = 0)
    {
        int advance = advanceFrames ?? input.Length;
        if (AdaptiveCanceller.IsDualMono(input))
        {
            previousWaveform = null;
            MusicMatch? candidate = spectralMatcher.Find(input);
            if (candidate != null)
            {
                bool continuous = previousAdaptive != null
                    && ReferenceEquals(previousAdaptive.Track, candidate.Track)
                    && Math.Abs(candidate.Offset - previousAdaptive.Offset - previousLength - missingAdaptiveFrames) <= AudioData.SampleRate / 10;
                // 一度だけの低い一致スコアで強いマスクを適用しない。
                // 0.25秒ずらしただけの窓を独立した確証にしない。
                int evidence = continuous ? confirmationFrames + previousLength : 0;
                bool suppressResidual = candidate.Confidence >= 0.38 || (continuous
                    && (adaptiveConfirmed || evidence >= AudioData.SampleRate));
                RemovalResult adaptive = AdaptiveCanceller.Process(input, candidate, suppressResidual, strongSuppression, separator);
                if (adaptive.Match != null)
                {
                    spectralMatcher.Accept(candidate, advance);
                    previousAdaptive = candidate;
                    previousLength = advance;
                    missingAdaptiveFrames = 0;
                    confirmationFrames = evidence;
                    adaptiveConfirmed = suppressResidual;
                    // 分離モードでは、孤立した弱い候補の音声を変更しない。
                    if (separator != null && !suppressResidual)
                        return new RemovalResult(input, adaptive.Match with { Method = "candidate-only" }, 0);
                    return adaptive;
                }
            }
            // 短い検出失敗でも、確定済みの曲の予測位置は保持する。
            // 音声は未検証のまま変更せず、後続窓で一致が復活したら遡及処理する。
            if (adaptiveConfirmed && previousAdaptive != null
                && missingAdaptiveFrames + previousLength <= trackingHoldFrames)
            {
                missingAdaptiveFrames += previousLength;
                spectralMatcher.Accept(previousAdaptive, missingAdaptiveFrames + advance);
            }
            else ResetAdaptive();
            return new RemovalResult(input, null, 0);
        }
        ResetAdaptive();
        MusicMatch? match = null;
        if (advanceFrames.HasValue && previousWaveform != null)
            match = matcher.FindNear(input, previousWaveform, previousWaveformAdvance);
        match ??= matcher.Find(input);
        if (match == null)
        {
            previousWaveform = null;
            return new RemovalResult(input, null, 0);
        }
        AudioData output = input.Slice(0, input.Length);
        AudioData reference = match.Track.Audio;
        int first = Math.Max(0, -match.Offset);
        int last = Math.Min(input.Length, reference.Length - match.Offset);
        int count = (last - first + Window - 1) / Window;
        var leftGains = new double[count];
        var rightGains = new double[count];
        int removed = 0;

        // 区間ごとに音量を最小二乗で推定。参照と無関係な区間では減算しない。
        for (int block = 0; block < count; block++)
        {
            int start = first + block * Window;
            int length = Math.Min(Window, last - start);
            if (length < Fade * 2) continue;
            var left = SignalStats.Measure(input.Left, reference.Left, match.Offset, start, length);
            var right = SignalStats.Measure(input.Right, reference.Right, match.Offset, start, length);
            if (CanRemove(left)) leftGains[block] = Math.Clamp(left.Gain, -4, 4);
            if (CanRemove(right)) rightGains[block] = Math.Clamp(right.Gain, -4, 4);
            if (leftGains[block] != 0 || rightGains[block] != 0) removed += length;
        }

        for (int i = first; i < last; i++)
        {
            int relative = i - first;
            int block = relative / Window;
            int local = relative % Window;
            int length = Math.Min(Window, last - first - block * Window);
            double leftGain = SmoothGain(leftGains, block, local, length);
            double rightGain = SmoothGain(rightGains, block, local, length);
            int r = i + match.Offset;
            output.Left[i] -= (float)(reference.Left[r] * leftGain);
            output.Right[i] -= (float)(reference.Right[r] * rightGain);
        }
        previousWaveform = removed > 0 ? match : null;
        previousWaveformAdvance = advance;
        return new RemovalResult(output, match, removed);
    }

    // 後続の窓で確定した曲を、まだ出力していない前の窓で再検証する。
    internal RemovalResult Recover(AudioData input, MusicMatch confirmed, int framesBack)
    {
        if (confirmed.Method == "waveform" || !AdaptiveCanceller.IsDualMono(input))
            return new RemovalResult(input, null, 0);
        MusicMatch? candidate = spectralMatcher.FindNear(input, confirmed.Track, confirmed.Offset - framesBack);
        if (candidate == null) return new RemovalResult(input, null, 0);
        return AdaptiveCanceller.Process(input, candidate, true, strongSuppression, separator);
    }

    internal double[] LocalScores(AudioData input, MusicMatch match, int blockFrames)
    {
        return spectralMatcher.LocalScores(input, match, blockFrames);
    }

    private static double SmoothGain(double[] gains, int block, int local, int length)
    {
        // 隣接区間のゲインを短く補間し、連続して検出中なら無音の隙間を作らない。
        double current = gains[block];
        if (local < Fade)
        {
            double previous = block == 0 ? 0 : (gains[block - 1] + current) * 0.5;
            return previous + (current - previous) * local / Fade;
        }
        if (length - 1 - local < Fade)
        {
            double next = block == gains.Length - 1 ? 0 : (gains[block + 1] + current) * 0.5;
            return next + (current - next) * (length - 1 - local) / Fade;
        }
        return current;
    }

    private bool CanRemove(SignalStats stats)
    {
        if (stats.Correlation < 0.35 || Math.Abs(stats.Gain) < 0.01 || stats.ReferencePower < 1e-7)
            return false;
        return model == null || model.Probability(stats) >= 0.5f;
    }

    private void ResetAdaptive()
    {
        spectralMatcher.Reset();
        previousAdaptive = null;
        previousLength = 0;
        missingAdaptiveFrames = 0;
        confirmationFrames = 0;
        adaptiveConfirmed = false;
    }

    public void ResetTracking()
    {
        ResetAdaptive();
        previousWaveform = null;
        previousWaveformAdvance = 0;
    }

    public void Dispose()
    {
        separator?.Dispose();
        model?.Dispose();
    }
}
