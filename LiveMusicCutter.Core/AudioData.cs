using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NVorbis;

namespace LiveMusicCutter.Core;

public sealed record AudioData(float[] Left, float[] Right)
{
    public const int SampleRate = 48000;
    public int Length => Left.Length;

    public static AudioData Silence(int length)
    {
        return new AudioData(new float[length], new float[length]);
    }

    public AudioData Slice(int start, int length)
    {
        return new AudioData(Left.AsSpan(start, length).ToArray(), Right.AsSpan(start, length).ToArray());
    }

    public float[] Downsample(int factor)
    {
        var result = new float[Length / factor];
        for (int i = 0; i < result.Length; i++)
        {
            double sum = 0;
            for (int j = 0; j < factor; j++)
            {
                int index = i * factor + j;
                sum += (Left[index] + Right[index]) * 0.5;
            }
            result[i] = (float)(sum / factor);
        }
        return result;
    }
}

public static class AudioFiles
{
    public static bool IsMusic(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        return extension is ".wav" or ".mp3" or ".ogg";
    }

    public static AudioData Read(string path)
    {
        if (Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new VorbisReader(path);
            return ReadProvider(new VorbisProvider(reader));
        }
        using var file = new AudioFileReader(path);
        return ReadProvider(file);
    }

    private static AudioData ReadProvider(ISampleProvider provider)
    {
        if (provider.WaveFormat.Channels == 1)
            provider = new MonoToStereoSampleProvider(provider);
        if (provider.WaveFormat.Channels != 2)
            throw new NotSupportedException("Mono / stereo audio only.");
        if (provider.WaveFormat.SampleRate != AudioData.SampleRate)
            provider = new WdlResamplingSampleProvider(provider, AudioData.SampleRate);

        var left = new List<float>();
        var right = new List<float>();
        var buffer = new float[8192];
        int count;
        while ((count = provider.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (int i = 0; i + 1 < count; i += 2)
            {
                left.Add(buffer[i]);
                right.Add(buffer[i + 1]);
            }
        }
        return new AudioData(left.ToArray(), right.ToArray());
    }

    public static void Write(string path, AudioData audio)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(AudioData.SampleRate, 2));
        var buffer = new float[8192];
        for (int start = 0; start < audio.Length; start += buffer.Length / 2)
        {
            int count = Math.Min(buffer.Length / 2, audio.Length - start);
            for (int i = 0; i < count; i++)
            {
                buffer[i * 2] = audio.Left[start + i];
                buffer[i * 2 + 1] = audio.Right[start + i];
            }
            writer.WriteSamples(buffer, 0, count * 2);
        }
    }

    private sealed class VorbisProvider : ISampleProvider
    {
        private readonly VorbisReader reader;
        public WaveFormat WaveFormat { get; }
        public VorbisProvider(VorbisReader reader)
        {
            this.reader = reader;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(reader.SampleRate, reader.Channels);
        }
        public int Read(float[] buffer, int offset, int count)
        {
            return reader.ReadSamples(buffer, offset, count);
        }
    }
}
