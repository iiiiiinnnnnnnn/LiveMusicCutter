using System.Diagnostics;
using LiveMusicCutter.Core;

string root = ModelStore.FindRoot();
string? name = args.Length > 0 ? args[0] : null;
if (string.IsNullOrWhiteSpace(name))
{
    string modelRoot = Path.Combine(root, "Models");
    Directory.CreateDirectory(modelRoot);
    foreach (string directory in Directory.GetDirectories(modelRoot))
        if (File.Exists(Path.Combine(directory, ModelStore.ReferenceFile))) Console.WriteLine(Path.GetFileName(directory));
    Console.Write("モデル名: ");
    name = Console.ReadLine();
}
if (string.IsNullOrWhiteSpace(name)) return 1;
string folder = Path.IsPathRooted(name) ? name : Path.Combine(root, "Models", name);
bool useAi = !args.Contains("--no-ai");
bool strong = args.Contains("--strong");
bool neural = args.Contains("--neural");
bool monoTest = args.Contains("--mono");
bool legacyBlocks = args.Contains("--legacy-blocks");
string? inputPath = args.Skip(1).FirstOrDefault(arg => !arg.StartsWith("--"));
string output = Path.Combine(root, "artifacts", "benchmark");
Directory.CreateDirectory(output);
try
{
    CutterSettings settings = CutterSettings.Load(folder);
    var tracks = ModelStore.Load(folder);
    var watch = Stopwatch.StartNew();
    using var cutter = new MusicCanceller(tracks, useAi ? Path.Combine(folder, ModelStore.WeightsFile) : null, strong,
        neural ? Path.Combine(folder, ModelStore.SeparatorFile) : null);
    Console.WriteLine($"初期化: {watch.Elapsed.TotalSeconds:F2}s / AI (従来波形方式): {useAi} / 抑制: {(neural ? "Neural" : "Legacy")} / {(strong ? "Strong" : "Normal")}");
    if (inputPath != null)
    {
        AudioData audio = AudioFiles.Read(inputPath);
        AudioData result = AudioData.Silence(audio.Length);
        double total = 0, worst = 0;
        if (legacyBlocks)
        {
            for (int start = 0; start < audio.Length; start += MusicMatcher.BlockFrames)
            {
                int size = Math.Min(MusicMatcher.BlockFrames, audio.Length - start);
                watch.Restart();
                RemovalResult block = cutter.Process(audio.Slice(start, size));
                RecordTime();
                WriteBlock(start, block);
            }
        }
        else
        {
            Console.WriteLine($"解析: 5秒窓 / 未検出 {settings.DetectionIntervalMs}ms / 追跡 {settings.TrackingIntervalMs}ms / 遡り {settings.BacktrackSeconds}秒");
            var buffered = new BufferedMusicCutter(cutter, settings);
            for (int start = 0; start < audio.Length; start += settings.StepFrames)
            {
                int size = Math.Min(settings.StepFrames, audio.Length - start);
                watch.Restart();
                BufferedBlock? block = buffered.Push(audio.Slice(start, size));
                RecordTime();
                if (block != null) WriteBlock(checked((int)block.Index * settings.StepFrames), block.Result);
            }
            watch.Restart();
            IReadOnlyList<BufferedBlock> tail = buffered.Finish();
            RecordTime();
            foreach (BufferedBlock block in tail)
                WriteBlock(checked((int)block.Index * settings.StepFrames), block.Result);
            Console.WriteLine($"解析窓: {buffered.AnalyzedWindows} / 遡及処理で再検証に成功した窓: {buffered.RecoveredWindows}");
        }

        void RecordTime()
        {
            double time = watch.Elapsed.TotalSeconds;
            total += time;
            worst = Math.Max(worst, time);
        }

        void WriteBlock(int start, RemovalResult block)
        {
            Array.Copy(block.Audio.Left, 0, result.Left, start, block.Audio.Length);
            Array.Copy(block.Audio.Right, 0, result.Right, start, block.Audio.Length);
            Console.WriteLine($"{start / 48000.0:F2}s: {block.Match?.Track.Name ?? "未検出"} / method={block.Match?.Method} / offset={block.Match?.Offset} / score={block.Match?.Confidence:F3} / removed={block.RemovedFrames}");
        }
        AudioFiles.Write(Path.Combine(output, "processed.wav"), result);
        AudioData removed = AudioData.Silence(audio.Length);
        for (int i = 0; i < audio.Length; i++)
        {
            removed.Left[i] = audio.Left[i] - result.Left[i];
            removed.Right[i] = audio.Right[i] - result.Right[i];
        }
        AudioFiles.Write(Path.Combine(output, "removed.wav"), removed);
        double rtf = total / (audio.Length / 48000.0);
        Console.WriteLine($"RTF: {rtf:F3} / 最長処理呼び出し: {worst:F3}s");
        if (rtf >= 1) Console.WriteLine("警告: 連続配信には処理速度の改善が必要です。");
        return 0;
    }
    var random = new Random(97);
    double totalSeconds = 0, totalAudio = 0;
    int correct = 0, tests = 0;
    foreach (ReferenceTrack track in tracks)
    {
        int size = Math.Min(MusicMatcher.BlockFrames, track.Audio.Length);
        int offset = random.Next(track.Audio.Length - size + 1);
        AudioData music = track.Audio.Slice(offset, size);
        AudioData effects = AudioData.Silence(size);
        AudioData mixed = AudioData.Silence(size);
        double low = 0;
        double high = 0;
        double lowCoefficient = 1 - Math.Exp(-2 * Math.PI * 160 / AudioData.SampleRate);
        double highCoefficient = 1 - Math.Exp(-2 * Math.PI * 6500 / AudioData.SampleRate);
        for (int i = 0; i < size; i++)
        {
            double t = i / 48000.0;
            // 音声の代用品として、周期的な短いトーンとノイズを重ねる。
            double envelope = Math.Max(0, Math.Sin(t * 7));
            float effect = (float)(envelope * (Math.Sin(2 * Math.PI * 347 * t) * 0.07 + (random.NextDouble() - 0.5) * 0.03));
            effects.Left[i] = effect;
            effects.Right[i] = effect;
            mixed.Left[i] = music.Left[i] * 0.7f + effect;
            mixed.Right[i] = music.Right[i] * 0.7f + effect;
            if (monoTest)
            {
                // 実機に近づけるため、参照曲をモノラル化して帯域を変える。
                double value = (music.Left[i] + music.Right[i]) * 0.5;
                low += lowCoefficient * (value - low);
                high += highCoefficient * (value - low - high);
                mixed.Left[i] = (float)(high * 0.7 + effect);
                mixed.Right[i] = mixed.Left[i];
            }
        }
        watch.Restart();
        RemovalResult result = cutter.Process(mixed);
        double time = watch.Elapsed.TotalSeconds;
        totalSeconds += time;
        totalAudio += size / 48000.0;
        tests++;
        if (result.Match?.Track.Name == track.Name && Math.Abs(result.Match.Offset - offset) <= (monoTest ? 1440 : 2)) correct++;
        double before = ErrorPower(mixed, effects);
        double after = ErrorPower(result.Audio, effects);
        double reduction = 10 * Math.Log10(Math.Max(before, 1e-20) / Math.Max(after, 1e-20));
        Console.WriteLine($"{track.Name}: 検出={result.Match?.Track.Name ?? "なし"}, offset={result.Match?.Offset}, 正解={offset}, method={result.Match?.Method}, 誤差低減={reduction:F2}dB, {time:F3}s");
        string prefix = $"{tests:D3}";
        AudioFiles.Write(Path.Combine(output, prefix + "-mixed.wav"), mixed);
        AudioFiles.Write(Path.Combine(output, prefix + "-target.wav"), effects);
        AudioFiles.Write(Path.Combine(output, prefix + "-processed.wav"), result.Audio);
        RemovalResult negative = cutter.Process(effects);
        Console.WriteLine($"  未登録音源テスト: {negative.RemovedFrames} frames removed (期待値 0)");
    }
    Console.WriteLine($"検出・同期成功: {correct}/{tests} / RTF: {totalSeconds / totalAudio:F3} (1未満が必要)");
    Console.WriteLine($"出力: {output}");
    return correct == tests ? 0 : 2;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}

static double ErrorPower(AudioData actual, AudioData target)
{
    double sum = 0;
    for (int i = 0; i < actual.Length; i++)
    {
        double l = actual.Left[i] - target.Left[i];
        double r = actual.Right[i] - target.Right[i];
        sum += l * l + r * r;
    }
    return sum / (actual.Length * 2);
}
