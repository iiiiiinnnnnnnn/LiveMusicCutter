using System.Collections.Concurrent;
using System.Diagnostics;
using LiveMusicCutter.Core;

namespace LiveMusicCutter.Plugin;

public sealed class LiveEngine : IDisposable
{
    private sealed record Work(long Index, AudioData Audio);
    private readonly MusicCanceller cutter;
    private readonly BlockingCollection<Work> pending;
    private readonly CutterSettings settings;
    private readonly ConcurrentDictionary<long, AudioData> completed = new();
    private readonly Thread worker;
    private readonly int delayBlocks;
    private readonly int blockFrames;
    private AudioData capture;
    private AudioData? playback;
    private int position;
    private long blockIndex;
    private long lastOutputStarted = -1;
    private long missedBlocks;
    private long droppedBlocks;
    private string status = "Starting";
    private long publishedBlocks;
    private long workerErrors;
    private long lateResults;
    private long resyncs;
    private string lastWorkerError = "none";

    public string GetDiagnostics()
    {
        return $"published={Interlocked.Read(ref publishedBlocks)} / ready={completed.Count} / " +
            $"pending={pending.Count} / missed={MissedBlocks} / dropped={DroppedBlocks} / " +
            $"workerErrors={Interlocked.Read(ref workerErrors)} / late={Interlocked.Read(ref lateResults)} / " +
            $"resync={Interlocked.Read(ref resyncs)} / status={Status} / " +
            $"lastError={Volatile.Read(ref lastWorkerError)}";
    }
    public long MissedBlocks => Interlocked.Read(ref missedBlocks);
    public long DroppedBlocks => Interlocked.Read(ref droppedBlocks);
    public string Status => Volatile.Read(ref status);

    public LiveEngine(string modelFolder, int delaySeconds, bool useAi, bool strong = false, bool neural = false)
    {
        if (delaySeconds is < 10 or > 60 || delaySeconds % MusicMatcher.BlockSeconds != 0)
            throw new ArgumentException("Delay must be 10-60 seconds in five-second increments.");
        settings = CutterSettings.Load(modelFolder);
        // 15秒分を保留する場合は、処理時間も考慮して20秒の固定遅延を推奨する。
        int delayFrames = delaySeconds * AudioData.SampleRate;
        if (delayFrames < (settings.LookaheadBlocks * settings.StepFrames) + AudioData.SampleRate)
            throw new ArgumentException("音声遅延は5秒の解析窓＋BacktrackSeconds＋1秒以上にしてください。");
        blockFrames = settings.StepFrames;
        delayBlocks = delayFrames / blockFrames;
        capture = AudioData.Silence(blockFrames);
        pending = new BlockingCollection<Work>(60 * AudioData.SampleRate / blockFrames);
        cutter = new MusicCanceller(modelFolder, useAi, strong, neural);
        worker = new Thread(ProcessWorker) { IsBackground = true, Name = "LiveMusicCutter DSP" };
        worker.Start();
    }

    // 呼び出し元は単一の音声入力スレッド。FFTやAI推論をこのスレッドで実行しない。
    public void Process(Span<float> left, Span<float> right)
    {
        if (left.Length != right.Length) throw new ArgumentException("Channel size mismatch.");
        int consumed = 0;
        while (consumed < left.Length)
        {
            if (position == 0)
            {
                long outputIndex = blockIndex - delayBlocks;
                playback = null;
                if (outputIndex >= 0)
                {
                    Interlocked.Exchange(ref lastOutputStarted, outputIndex);
                    if (!completed.TryRemove(outputIndex, out playback))
                        Interlocked.Increment(ref missedBlocks);
                }
            }
            int count = Math.Min(blockFrames - position, left.Length - consumed);
            Span<float> leftChunk = left.Slice(consumed, count);
            Span<float> rightChunk = right.Slice(consumed, count);
            leftChunk.CopyTo(capture.Left.AsSpan(position, count));
            rightChunk.CopyTo(capture.Right.AsSpan(position, count));
            if (playback != null)
            {
                playback.Left.AsSpan(position, count).CopyTo(leftChunk);
                playback.Right.AsSpan(position, count).CopyTo(rightChunk);
            }
            else
            {
                // 期限切れの未処理音声は流さず、固定遅延を保つ。
                leftChunk.Clear();
                rightChunk.Clear();
            }
            position += count;
            consumed += count;
            if (position == blockFrames)
            {
                if (!pending.TryAdd(new Work(blockIndex, capture)))
                    Interlocked.Increment(ref droppedBlocks);
                capture = AudioData.Silence(blockFrames);
                position = 0;
                blockIndex++;
            }
        }
    }

    private void ProcessWorker()
    {
        var buffered = new BufferedMusicCutter(cutter, settings, realtime: true);
        long baseIndex = 0;
        long expectedIndex = 0;
        foreach (Work work in pending.GetConsumingEnumerable())
        {
            if (work.Index <= Interlocked.Read(ref lastOutputStarted)) continue;
            try
            {
                // 欠落時は別々の音声を一続きとして解析しない。
                if (work.Index != expectedIndex)
                {
                    // 欠落した時点で旧バッファを破棄し、期限切れの窓を追加解析しない。
                    Interlocked.Increment(ref resyncs);
                    cutter.ResetTracking();
                    buffered = new BufferedMusicCutter(cutter, settings, realtime: true);
                    baseIndex = work.Index;
                }
                expectedIndex = work.Index + 1;
                var watch = Stopwatch.StartNew();
                BufferedBlock? block = buffered.Push(work.Audio);
                Volatile.Write(ref status, $"{buffered.LatestMatch?.Track.Name ?? "No match"} / {watch.Elapsed.TotalSeconds:F2}s / interval={buffered.AnalysisIntervalMs}ms / recovered={buffered.RecoveredWindows}");
                if (block != null) Publish(baseIndex, block);
            }
            catch (Exception error)
            {
                Volatile.Write(ref status, error.Message);
                Volatile.Write(ref lastWorkerError, error.ToString());
                Interlocked.Increment(ref workerErrors);
                cutter.ResetTracking();
                buffered = new BufferedMusicCutter(cutter, settings, realtime: true);
                baseIndex = work.Index + 1;
                expectedIndex = baseIndex;
            }
        }
    }

    private void Publish(long baseIndex, BufferedBlock block)
    {
        long index = baseIndex + block.Index;
        if (index <= Interlocked.Read(ref lastOutputStarted))
        {
            Interlocked.Increment(ref lateResults);
            return;
        }
        completed[index] = block.Result.Audio;
        Interlocked.Increment(ref publishedBlocks);
        if (index <= Interlocked.Read(ref lastOutputStarted))
            completed.TryRemove(index, out _);
    }

    public void Dispose()
    {
        pending.CompleteAdding();
        while (pending.TryTake(out _)) { }
        worker.Join();
        pending.Dispose();
        cutter.Dispose();
    }
}
