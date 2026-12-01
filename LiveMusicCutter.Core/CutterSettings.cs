using System.Text.Json;

namespace LiveMusicCutter.Core;

public sealed class CutterSettings
{
    public int DetectionIntervalMs { get; set; } = 250;
    public int TrackingIntervalMs { get; set; } = 1000;
    public int BacktrackSeconds { get; set; } = 10;
    public double TrackingHoldSeconds { get; set; } = 1.0;
    public int LiveDelaySeconds { get; set; } = 20;
    public double LocalMatchThreshold { get; set; } = 0.075;
    public double SupportMatchThreshold { get; set; } = 0.12;

    public int StepFrames => AudioData.SampleRate * DetectionIntervalMs / 1000;
    public int TrackingBlocks => TrackingIntervalMs / DetectionIntervalMs;
    public int WindowBlocks => MusicMatcher.BlockFrames / StepFrames;
    public int BacktrackBlocks => BacktrackSeconds * AudioData.SampleRate / StepFrames;
    public int LookaheadBlocks => WindowBlocks + BacktrackBlocks;
    public int HoldFrames => (int)(TrackingHoldSeconds * AudioData.SampleRate);

    public static CutterSettings Load(string modelFolder)
    {
        foreach (string path in FindSettingsPaths(modelFolder))
        {
            if (!File.Exists(path)) continue;
            var settings = JsonSerializer.Deserialize<CutterSettings>(File.ReadAllText(path), new JsonSerializerOptions
            {
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                PropertyNameCaseInsensitive = true
            }) ?? throw new InvalidDataException("設定ファイルが空です: " + path);
            settings.Validate();
            Console.WriteLine("設定: " + Path.GetFullPath(path));
            return settings;
        }
        var defaults = new CutterSettings();
        defaults.Validate();
        return defaults;
    }

    private static IEnumerable<string> FindSettingsPaths(string modelFolder)
    {
        // モデルの絶対パスを基準に検索し、設定が見つからない場合だけルートを探索する。
        string fullFolder = Path.GetFullPath(modelFolder);
        yield return Path.Combine(fullFolder, "settings.json");

        string? modelsDirectory = Path.GetDirectoryName(fullFolder);
        string? modelRoot = modelsDirectory == null ? null : Path.GetDirectoryName(modelsDirectory);
        if (modelRoot != null)
        {
            yield return Path.Combine(modelRoot, "settings.json");
        }

        yield return Path.Combine(ModelStore.FindRoot(), "settings.json");
    }

    public void Validate()
    {
        if (DetectionIntervalMs is not (250 or 500 or 1000))
            throw new ArgumentException("DetectionIntervalMs は 250、500、1000 のいずれかです。");
        if (TrackingIntervalMs < DetectionIntervalMs || TrackingIntervalMs > 1000 || TrackingIntervalMs % DetectionIntervalMs != 0)
            throw new ArgumentException("TrackingIntervalMs は検出間隔の整数倍、1000ms以下にしてください。");
        if (BacktrackSeconds is < 0 or > 20 || TrackingHoldSeconds is < 0 or > 5 || !double.IsFinite(TrackingHoldSeconds))
            throw new ArgumentException("BacktrackSeconds は0～20、TrackingHoldSeconds は0～5です。");
        if (LiveDelaySeconds is < 10 or > 60 || LiveDelaySeconds % 5 != 0)
            throw new ArgumentException("LiveDelaySeconds は10～60秒、5秒刻みです。");
        if (!double.IsFinite(LocalMatchThreshold) || !double.IsFinite(SupportMatchThreshold)
            || LocalMatchThreshold < 0.03 || SupportMatchThreshold < LocalMatchThreshold || SupportMatchThreshold > 0.5)
            throw new ArgumentException("一致閾値は 0.03 <= LocalMatchThreshold <= SupportMatchThreshold <= 0.5 にしてください。");
    }
}
