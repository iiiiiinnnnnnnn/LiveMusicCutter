using System.Diagnostics;

namespace LiveMusicCutter.Core;

public sealed record BufferedBlock(long Index, RemovalResult Result);

// 未検出時は短い間隔で検索し、確定後は間隔を広げて処理負荷を抑える。
// インスタンスは1つの処理スレッドで使用する。
public sealed class BufferedMusicCutter
{
    private readonly CutterSettings settings;
    private readonly bool realtime;
    private double analysisBudgetSeconds;
    public int AnalysisIntervalMs { get; private set; }
    private int StepFrames => settings.StepFrames;
    private int LookaheadBlocks => settings.LookaheadBlocks;
    private int WindowBlocks => settings.WindowBlocks;
    private long lastAnalyzed = -1;
    private long nextAnalysis;
    private bool lastConfirmed;
    private readonly MusicCanceller cutter;
    private readonly List<PendingBlock> pending = new();
    private readonly List<Window> history = new();
    private long nextIndex;
    private bool finished;
    private MusicMatch? lastOutputMatch;
    private int lastOutputLength;

    public MusicMatch? LatestMatch { get; private set; }
    public int RecoveredWindows { get; private set; }
    public int AnalyzedWindows { get; private set; }

    private sealed record Window(long Index, AudioData Audio, RemovalResult Result);

    private sealed class PendingBlock
    {
        public long Index { get; }
        public AudioData Raw { get; }
        public AudioData? Correction { get; set; }
        public float[]? Weights { get; set; }
        public MusicMatch? Match { get; set; }
        public int Removed { get; set; }
        public double Quality { get; set; } = -1;

        public PendingBlock(long index, AudioData raw)
        {
            Index = index;
            Raw = raw;
        }
    }

    public BufferedMusicCutter(MusicCanceller cutter, CutterSettings settings, bool realtime = false)
    {
        this.cutter = cutter;
        settings.Validate();
        this.settings = settings;
        this.realtime = realtime;
        AnalysisIntervalMs = settings.DetectionIntervalMs;
    }

    public BufferedBlock? Push(AudioData audio)
    {
        if (finished) throw new InvalidOperationException("Stream is finished.");
        if (audio.Length == 0 || audio.Length > StepFrames)
            throw new ArgumentException("Input exceeds configured detection interval.");
        pending.Add(new PendingBlock(nextIndex++, audio));
        if (pending.Count >= WindowBlocks)
        {
            int first = pending.Count - WindowBlocks;
            if (pending[first].Index >= nextAnalysis) Analyze(first);
        }
        if (pending.Count >= LookaheadBlocks) return TakeFirst();
        return null;
    }

    public IReadOnlyList<BufferedBlock> Finish()
    {
        if (finished) return Array.Empty<BufferedBlock>();
        finished = true;
        if (pending.Count > 0)
        {
            int first = Math.Max(0, pending.Count - WindowBlocks);
            if (pending[first].Index > lastAnalyzed) Analyze(first);
        }
        var result = new List<BufferedBlock>();
        while (pending.Count > 0) result.Add(TakeFirst());
        return result;
    }

    private void Analyze(int first)
    {
        var watch = Stopwatch.StartNew();
        long index = pending[first].Index;
        int length = 0;
        for (int i = first; i < pending.Count; i++) length += pending[i].Raw.Length;
        AudioData audio = AudioData.Silence(length);
        int offset = 0;
        for (int i = first; i < pending.Count; i++)
        {
            AudioData block = pending[i].Raw;
            Array.Copy(block.Left, 0, audio.Left, offset, block.Length);
            Array.Copy(block.Right, 0, audio.Right, offset, block.Length);
            offset += block.Length;
        }

        int advance = lastAnalyzed < 0 ? StepFrames : checked((int)(index - lastAnalyzed) * StepFrames);
        cutter.PrepareBufferedWindow(advance);
        RemovalResult result = cutter.Process(audio, advance, settings.HoldFrames);
        lastAnalyzed = index;
        AnalyzedWindows++;
        LatestMatch = result.Match;
        bool confirmed = result.RemovedFrames > 0 && result.Match != null;
        if (confirmed && (!lastConfirmed || !IsSameSong(history.LastOrDefault()?.Result.Match, result.Match)))
        {
            // 検出が確定したときだけ過去の窓を逆向きに再検証する。
            // すべての0.25秒窓で分離をやり直さず、追跡間隔ごとに重なる窓を処理する。
            long nextRecovery = index - 1;
            for (int i = history.Count - 1; i >= 0; i--)
            {
                Window earlier = history[i];
                if (index - earlier.Index > settings.BacktrackBlocks) break;
                if (earlier.Result.RemovedFrames > 0) break;
                if (earlier.Index > nextRecovery) continue;
                nextRecovery = earlier.Index - settings.TrackingBlocks;
                int framesBack = checked((int)(index - earlier.Index) * StepFrames);
                RemovalResult recovered = cutter.Recover(earlier.Audio, result.Match!, framesBack);
                if (recovered.RemovedFrames == 0) continue;
                if (Offer(earlier.Index, earlier.Audio, recovered))
                {
                    RecoveredWindows++;
                    history[i] = earlier with { Result = recovered };
                }
            }
        }
        bool offered = Offer(index, audio, result);
        lastConfirmed = confirmed && offered;
        history.Add(new Window(index, audio, offered ? result : new RemovalResult(audio, result.Match, 0)));
        // 設定した遡り範囲から外れた窓は解放する。
        while (history.Count > 0 && index - history[0].Index >= settings.BacktrackBlocks)
            history.RemoveAt(0);

        int intervalBlocks = lastConfirmed ? settings.TrackingBlocks : 1;
        if (realtime)
        {
            // 解析時間に25%の余裕を持たせ、未処理音声が増え続けないようにする。
            // 急な負荷増加には即座に対応し、負荷が下がったら徐々に間隔を戻す。
            double elapsed = watch.Elapsed.TotalSeconds;
            analysisBudgetSeconds = Math.Max(elapsed, analysisBudgetSeconds * 0.85);
            double stepSeconds = StepFrames / (double)AudioData.SampleRate;
            int budgetBlocks = (int)Math.Ceiling(analysisBudgetSeconds * 1.25 / stepSeconds);
            // 5秒窓が最低1秒は重なるようにし、検出できない空白区間を作らない。
            int maxBlocks = 4 * AudioData.SampleRate / StepFrames;
            intervalBlocks = Math.Clamp(budgetBlocks, intervalBlocks, maxBlocks);
        }
        AnalysisIntervalMs = intervalBlocks * settings.DetectionIntervalMs;
        nextAnalysis = index + intervalBlocks;
    }

    private static bool IsSameSong(MusicMatch? first, MusicMatch? second)
    {
        return first != null && second != null && ReferenceEquals(first.Track, second.Track);
    }

    private bool Offer(long index, AudioData input, RemovalResult result)
    {
        MusicMatch? match = result.Match;
        if (match == null || result.RemovedFrames == 0) return false;
        bool adaptive = match.Method != "waveform";
        double[] scores = adaptive ? cutter.LocalScores(input, match, StepFrames) : Array.Empty<double>();
        if (adaptive)
        {
            // 短い出力ブロックが隣接していても、独立した証拠とはみなさない。
            // 1秒単位で2区間以上の一致を要求する点はv0.5と同じ。
            double[] evidence = StepFrames == AudioData.SampleRate ? scores
                : cutter.LocalScores(input, match, AudioData.SampleRate);
            int supported = 0;
            foreach (double score in evidence)
                if (score >= settings.SupportMatchThreshold) supported++;
            if (supported < 2) return false;
        }
        bool offered = false;
        foreach (PendingBlock block in pending)
        {
            long relative = block.Index - index;
            if (relative < 0 || relative >= WindowBlocks) continue;
            int start = (int)relative * StepFrames;
            if (start + block.Raw.Length > input.Length) continue;
            int referenceStart = match.Offset + start;
            int overlapStart = Math.Max(0, -referenceStart);
            int overlapEnd = Math.Min(block.Raw.Length, match.Track.Audio.Length - referenceStart);
            if (overlapEnd <= overlapStart) continue;

            double local = adaptive ? scores[(int)relative] : match.Confidence;
            if (adaptive && local < settings.LocalMatchThreshold)
            {
                // 曲の途中で一瞬だけ特徴量が弱くなる場合は前後の一致を使う。
                int part = (int)relative;
                int radius = Math.Max(1, AudioData.SampleRate / (2 * StepFrames));
                bool before = false;
                bool after = false;
                double bridgeThreshold = Math.Max(0.15, settings.SupportMatchThreshold);
                for (int distance = 1; distance <= radius; distance++)
                {
                    if (part - distance >= 0 && scores[part - distance] >= bridgeThreshold) before = true;
                    if (part + distance < scores.Length && scores[part + distance] >= bridgeThreshold) after = true;
                }
                bool surrounded = before && after;
                if (!surrounded) continue;
            }

            double center = Math.Min(start, input.Length - start - block.Raw.Length) / (double)AudioData.SampleRate;
            double quality = local + Math.Min(2, center) * 0.08;
            MusicMatch shifted = match with { Offset = referenceStart };
            bool same = block.Match != null && ReferenceEquals(block.Match.Track, shifted.Track)
                && Math.Abs(block.Match.Offset - shifted.Offset) <= AudioData.SampleRate / 10;
            if (!same)
            {
                if (quality <= block.Quality) continue;
                block.Correction = AudioData.Silence(block.Raw.Length);
                block.Weights = new float[block.Raw.Length];
                block.Quality = -1;
            }
            if (quality > block.Quality)
            {
                block.Match = shifted;
                block.Quality = quality;
                block.Removed = overlapEnd - overlapStart;
            }

            // 同一曲・同一位置の重なった推定結果を、窓の端ほど小さい重みで合成する。
            // 毎秒元音声へ戻す方式と違い、継続中のBGMが境界から漏れるのを抑える。
            offered = true;
            AudioData correction = block.Correction!;
            float[] weights = block.Weights!;
            for (int i = 0; i < block.Raw.Length; i++)
            {
                int sample = start + i;
                int edge = Math.Min(sample, input.Length - 1 - sample);
                float weight = (float)(0.05 + 0.95 * Math.Clamp(edge / (double)AudioData.SampleRate, 0, 1));
                correction.Left[i] += (input.Left[sample] - result.Audio.Left[sample]) * weight;
                correction.Right[i] += (input.Right[sample] - result.Audio.Right[sample]) * weight;
                weights[i] += weight;
            }
        }
        return offered;
    }

    private BufferedBlock TakeFirst()
    {
        PendingBlock block = pending[0];
        pending.RemoveAt(0);
        AudioData output = block.Raw;
        if (block.Correction != null && block.Weights != null)
        {
            output = block.Raw.Slice(0, block.Raw.Length);
            bool continuousBefore = IsContinuous(lastOutputMatch, lastOutputLength, block.Match);
            MusicMatch? next = pending.Count > 0 ? pending[0].Match : null;
            bool continuousAfter = IsContinuous(block.Match, output.Length, next);
            int fade = Math.Min(AudioData.SampleRate / 100, output.Length / 2);
            for (int i = 0; i < output.Length; i++)
            {
                float weight = block.Weights[i];
                if (weight <= 0) continue;
                float gain = 1;
                if (!continuousBefore && i < fade) gain = (float)i / fade;
                if (!continuousAfter && output.Length - 1 - i < fade)
                    gain = Math.Min(gain, (float)(output.Length - 1 - i) / fade);
                output.Left[i] -= block.Correction.Left[i] * gain / weight;
                output.Right[i] -= block.Correction.Right[i] * gain / weight;
            }
        }
        lastOutputMatch = block.Match;
        lastOutputLength = block.Raw.Length;
        return new BufferedBlock(block.Index, new RemovalResult(output, block.Match, block.Removed));
    }

    private static bool IsContinuous(MusicMatch? first, int length, MusicMatch? second)
    {
        return first != null && second != null && ReferenceEquals(first.Track, second.Track)
            && Math.Abs(first.Offset + length - second.Offset) <= AudioData.SampleRate / 10;
    }
}
