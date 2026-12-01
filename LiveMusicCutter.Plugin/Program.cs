using System.Buffers.Binary;
using LiveMusicCutter.Core;
using LiveMusicCutter.Plugin;
using NAudio.Wave;

// OBSネイティブフィルターをビルドする前に、コンソールから生入力を試すための経路。
if (args.Length < 3)
{
    Console.WriteLine("Usage: LiveMusicCutter.Plugin <model name/path> <input index> <output index> [delay seconds] [--no-ai] [--neural] [--strong]");
    Console.WriteLine("Input devices:");
    for (int i = 0; i < WaveInEvent.DeviceCount; i++)
        Console.WriteLine($"  {i}: {WaveInEvent.GetCapabilities(i).ProductName}");
    Console.WriteLine("Output devices:");
    for (int i = 0; i < WaveOut.DeviceCount; i++)
        Console.WriteLine($"  {i}: {WaveOut.GetCapabilities(i).ProductName}");
    return 0;
}
try
{
    string folder = Path.IsPathRooted(args[0]) ? args[0] : Path.Combine(ModelStore.FindRoot(), "Models", args[0]);
    int inputIndex = int.Parse(args[1]);
    int outputIndex = int.Parse(args[2]);
    CutterSettings settings = CutterSettings.Load(folder);
    int delay = args.Length > 3 && int.TryParse(args[3], out int parsed) ? parsed : settings.LiveDelaySeconds;
    using var engine = new LiveEngine(folder, delay, !args.Contains("--no-ai"),
        args.Contains("--strong"), args.Contains("--neural"));
    var buffer = new BufferedWaveProvider(new WaveFormat(AudioData.SampleRate, 16, 2));
    buffer.BufferDuration = TimeSpan.FromSeconds(2);
    buffer.DiscardOnBufferOverflow = true;
    using var output = new WaveOutEvent { DeviceNumber = outputIndex, DesiredLatency = 100 };
    output.Init(buffer);
    using var input = new WaveInEvent { DeviceNumber = inputIndex, WaveFormat = buffer.WaveFormat, BufferMilliseconds = 50 };
    input.DataAvailable += OnAudio;
    using var stop = new ManualResetEventSlim(false);
    Console.CancelKeyPress += OnCancel;
    input.StartRecording();
    output.Play();
    Console.WriteLine($"Live audio: delay {delay}s. Ctrl+C to stop.");
    while (!stop.Wait(1000))
        Console.WriteLine($"{engine.Status} / missed={engine.MissedBlocks} / dropped={engine.DroppedBlocks}");
    input.StopRecording();
    output.Stop();
    Console.CancelKeyPress -= OnCancel;
    return 0;

    void OnCancel(object? sender, ConsoleCancelEventArgs e)
    {
        e.Cancel = true;
        stop.Set();
    }

    void OnAudio(object? sender, WaveInEventArgs e)
    {
        int frames = e.BytesRecorded / 4;
        var left = new float[frames];
        var right = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            left[i] = BinaryPrimitives.ReadInt16LittleEndian(e.Buffer.AsSpan(i * 4, 2)) / 32768f;
            right[i] = BinaryPrimitives.ReadInt16LittleEndian(e.Buffer.AsSpan(i * 4 + 2, 2)) / 32768f;
        }
        engine.Process(left, right);
        for (int i = 0; i < frames; i++)
        {
            short l = (short)Math.Clamp(left[i] * 32768f, short.MinValue, short.MaxValue);
            short r = (short)Math.Clamp(right[i] * 32768f, short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(e.Buffer.AsSpan(i * 4, 2), l);
            BinaryPrimitives.WriteInt16LittleEndian(e.Buffer.AsSpan(i * 4 + 2, 2), r);
        }
        buffer.AddSamples(e.Buffer, 0, frames * 4);
    }
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}
