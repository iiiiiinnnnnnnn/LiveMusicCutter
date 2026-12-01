namespace LiveMusicCutter.Core;

public sealed record ReferenceTrack(string Name, AudioData Audio);

public static class ModelStore
{
    public const string ReferenceFile = "reference.lmc";
    public const string WeightsFile = "model_weights.dat";
    public const string SeparatorFile = "separator_weights.dat";
    private const string Format = "LMC-REFERENCE-1";

    public static string FindRoot()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            // OBSなどのネイティブホストではBaseDirectoryが空になる場合がある。
            if (string.IsNullOrWhiteSpace(start)) continue;

            DirectoryInfo? directory = new(start);
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "LiveMusicCutter.sln")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }
        return Directory.GetCurrentDirectory();
    }

    public static void Save(string folder, IReadOnlyList<ReferenceTrack> tracks)
    {
        Directory.CreateDirectory(folder);
        using var writer = new BinaryWriter(File.Create(Path.Combine(folder, ReferenceFile)));
        writer.Write(Format);
        writer.Write(AudioData.SampleRate);
        writer.Write(tracks.Count);
        foreach (ReferenceTrack track in tracks)
        {
            writer.Write(track.Name);
            writer.Write(track.Audio.Length);
            WriteSamples(writer, track.Audio.Left);
            WriteSamples(writer, track.Audio.Right);
        }
    }

    public static List<ReferenceTrack> Load(string folder)
    {
        using var reader = new BinaryReader(File.OpenRead(Path.Combine(folder, ReferenceFile)));
        if (reader.ReadString() != Format || reader.ReadInt32() != AudioData.SampleRate)
            throw new InvalidDataException("Unsupported reference format.");
        int count = reader.ReadInt32();
        if (count < 1 || count > 1000)
            throw new InvalidDataException("Invalid reference count.");
        var tracks = new List<ReferenceTrack>();
        for (int i = 0; i < count; i++)
        {
            string name = reader.ReadString();
            int length = reader.ReadInt32();
            if (length < AudioData.SampleRate * 2 || (long)length * 8 > reader.BaseStream.Length - reader.BaseStream.Position)
                throw new InvalidDataException("Invalid audio length.");
            var left = new float[length];
            var right = new float[length];
            ReadSamples(reader, left);
            ReadSamples(reader, right);
            tracks.Add(new ReferenceTrack(name, new AudioData(left, right)));
        }
        return tracks;
    }

    private static void WriteSamples(BinaryWriter writer, float[] samples)
    {
        foreach (float sample in samples) writer.Write(sample);
    }

    private static void ReadSamples(BinaryReader reader, float[] samples)
    {
        for (int i = 0; i < samples.Length; i++) samples[i] = reader.ReadSingle();
    }
}
