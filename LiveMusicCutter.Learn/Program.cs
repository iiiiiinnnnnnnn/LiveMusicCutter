using LiveMusicCutter.Core;

string root = ModelStore.FindRoot();
string music = Path.Combine(root, "Music");
string models = Path.Combine(root, "Models");
string effectsFolder = Path.Combine(root, "Effects");
if (args.Length > 0 && args[0] == "--separator")
{
    string? existing = args.Length > 1 ? args[1] : null;
    if (string.IsNullOrWhiteSpace(existing))
    {
        Console.Write("既存モデル名: ");
        existing = Console.ReadLine();
    }
    if (string.IsNullOrWhiteSpace(existing)) return 1;
    string folder = Path.IsPathRooted(existing) ? existing : Path.Combine(models, existing);
    try
    {
        var registered = ModelStore.Load(folder);
        TrainSeparator(folder, registered, effectsFolder);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

Directory.CreateDirectory(music);
Directory.CreateDirectory(models);
string[] files = Directory.GetFiles(music).Where(AudioFiles.IsMusic).OrderBy(Path.GetFileName).ToArray();
Console.WriteLine("LiveMusicCutter Learn");
Console.WriteLine($"Music: {music}");
if (files.Length == 0)
{
    Console.WriteLine("Music に WAV / MP3 / OGG を入れてから起動してください。");
    return 1;
}
for (int i = 0; i < files.Length; i++) Console.WriteLine($"{i + 1,3}. {Path.GetFileName(files[i])}");
Console.WriteLine($"全 {files.Length} 曲を登録・学習します。");
Console.Write("モデル名: ");
string name = Console.ReadLine()?.Trim() ?? "";
if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name.EndsWith(' '))
{
    Console.WriteLine("モデル名が無効です。");
    return 1;
}
string destination = Path.Combine(models, name);
if (Directory.Exists(destination))
{
    Console.WriteLine("同じ名前のモデルが存在します。別の名前を使用してください。");
    return 1;
}
string temporary = destination + ".tmp-" + Guid.NewGuid().ToString("N");
try
{
    var tracks = new List<ReferenceTrack>();
    foreach (string file in files)
    {
        Console.WriteLine($"読み込み: {Path.GetFileName(file)}");
        AudioData audio = AudioFiles.Read(file);
        if (audio.Length < AudioData.SampleRate * 2)
            throw new InvalidDataException($"2秒以上の音源が必要です: {file}");
        tracks.Add(new ReferenceTrack(Path.GetFileName(file), audio));
    }
    ModelStore.Save(temporary, tracks);
    using var model = new MatchModel();
    model.Train(tracks);
    model.Save(Path.Combine(temporary, ModelStore.WeightsFile));
    TrainSeparator(temporary, tracks, effectsFolder);
    Directory.Move(temporary, destination);
    Console.WriteLine($"学習・保存完了: {destination}");
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}
finally
{
    if (Directory.Exists(temporary)) Directory.Delete(temporary, true);
}

static void TrainSeparator(string folder, IReadOnlyList<ReferenceTrack> tracks, string effectsFolder)
{
    Directory.CreateDirectory(effectsFolder);
    var effects = new List<AudioData>();
    foreach (string file in Directory.GetFiles(effectsFolder).Where(AudioFiles.IsMusic))
    {
        AudioData audio = AudioFiles.Read(file);
        if (audio.Length < AudioData.SampleRate * 2) continue;
        effects.Add(audio);
        Console.WriteLine($"保持音源: {Path.GetFileName(file)}");
    }
    Console.WriteLine($"分離学習: 登録曲 {tracks.Count} / 保持音源 {effects.Count}");
    using var separator = new SeparatorModel();
    separator.Train(tracks, effects);
    string destination = Path.Combine(folder, ModelStore.SeparatorFile);
    string temporary = destination + ".tmp";
    try
    {
        separator.Save(temporary);
        File.Move(temporary, destination, true);
        Console.WriteLine($"分離モデル保存: {destination}");
    }
    finally
    {
        if (File.Exists(temporary)) File.Delete(temporary);
    }
}
