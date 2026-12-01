using System.Numerics;
using TorchSharp;
using TorchSharp.Modules;
using static TorchSharp.torch;

namespace LiveMusicCutter.Core;

// 混合音の各時間・周波数成分について、残すべき振幅の割合を学習する。
public sealed class SeparatorModel : IDisposable
{
    private const int SamplesPerClip = 10000;
    private const int ClipCount = 28;
    private const int BatchSize = 4096;
    private const int Epochs = 15;
    private readonly Sequential network = nn.Sequential(
        ("input", nn.Linear(SeparationFeatures.Count, 24)),
        ("relu1", nn.ReLU()),
        ("hidden", nn.Linear(24, 12)),
        ("relu2", nn.ReLU()),
        ("output", nn.Linear(12, 1)),
        ("mask", nn.Sigmoid()));

    public void Train(IReadOnlyList<ReferenceTrack> tracks, IReadOnlyList<AudioData> effects)
    {
        var random = new Random(27);
        int count = ClipCount * SamplesPerClip;
        var features = new float[count * SeparationFeatures.Count];
        var targets = new float[count];
        for (int clip = 0; clip < ClipCount; clip++)
        {
            AudioData source = tracks[clip % tracks.Count].Audio;
            AudioData distractor;
            if (effects.Count > 0 && clip % 3 != 0)
                distractor = effects[random.Next(effects.Count)];
            else
                distractor = tracks[random.Next(tracks.Count)].Audio;
            int length = Math.Min(MusicMatcher.BlockFrames, Math.Min(source.Length, distractor.Length));
            int start = random.Next(source.Length - length + 1);
            int otherStart = random.Next(distractor.Length - length + 1);
            BuildTrainingClip(source, distractor, start, otherStart, length, random, features, targets, clip);
            Console.WriteLine($"分離学習データ: {clip + 1}/{ClipCount}");
        }

        var order = new int[count];
        for (int i = 0; i < count; i++) order[i] = i;
        var batchFeatures = new float[BatchSize * SeparationFeatures.Count];
        var batchTargets = new float[BatchSize];
        network.train();
        using var optimizer = optim.Adam(network.parameters(), lr: 0.003);
        for (int epoch = 1; epoch <= Epochs; epoch++)
        {
            // 各エポックで学習データの順序を入れ替える。
            random.Shuffle(order.AsSpan());
            double total = 0;
            int batches = 0;
            for (int first = 0; first + BatchSize <= count; first += BatchSize)
            {
                for (int row = 0; row < BatchSize; row++)
                {
                    int index = order[first + row];
                    Array.Copy(features, index * SeparationFeatures.Count, batchFeatures,
                        row * SeparationFeatures.Count, SeparationFeatures.Count);
                    batchTargets[row] = targets[index];
                }
                using var scope = NewDisposeScope();
                using var input = tensor(batchFeatures).reshape(BatchSize, SeparationFeatures.Count);
                using var target = tensor(batchTargets).reshape(BatchSize, 1);
                optimizer.zero_grad();
                using var prediction = network.forward(input);
                using var loss = nn.functional.mse_loss(prediction, target);
                loss.backward();
                optimizer.step();
                total += loss.item<float>();
                batches++;
            }
            Console.WriteLine($"分離学習 Epoch {epoch}/{Epochs} Loss: {total / batches:F5}");
        }
        network.eval();
    }

    private static void BuildTrainingClip(AudioData source, AudioData distractor, int start,
        int otherStart, int length, Random random, float[] features, float[] targets, int clip)
    {
        int fftSize = AdaptiveCanceller.FftSize;
        int hop = AdaptiveCanceller.Hop;
        int frames = length / hop + 1;
        int bins = fftSize / 2 + 1;
        var left = new Complex[frames][];
        var right = new Complex[frames][];
        var clean = new Complex[frames][];
        var mixed = new Complex[frames][];
        var mono = new float[length];
        for (int i = 0; i < length; i++)
            mono[i] = (distractor.Left[otherStart + i] + distractor.Right[otherStart + i]) * 0.5f;
        for (int frame = 0; frame < frames; frame++)
        {
            int position = frame * hop - fftSize / 2;
            left[frame] = AdaptiveCanceller.Transform(source.Left, start, length, position);
            right[frame] = AdaptiveCanceller.Transform(source.Right, start, length, position);
            clean[frame] = AdaptiveCanceller.Transform(mono, 0, length, position);
        }

        // 筐体でのモノラル化、音量、EQ、位相、粗い同期ずれを模擬する。
        // 正解は別音源なので、楽曲の歌声を含めた参照音全体を除去対象にできる。
        double leftGain = 0.1 + random.NextDouble() * 0.8;
        double rightGain = 0.1 + random.NextDouble() * 0.8;
        double musicGain = 0.1 + random.NextDouble() * 0.9;
        double cleanGain = 0.15 + random.NextDouble() * 0.75;
        int shift = random.Next(-1, 2);
        var equalizer = new double[9];
        var transfer = new Complex[bins];
        for (int i = 0; i < equalizer.Length; i++) equalizer[i] = random.NextDouble() * 3 - 1.5;
        for (int bin = 0; bin < bins; bin++)
        {
            double index = bin * (equalizer.Length - 1.0) / (bins - 1);
            int low = (int)index;
            int high = Math.Min(low + 1, equalizer.Length - 1);
            double gain = Math.Exp(equalizer[low] + (equalizer[high] - equalizer[low]) * (index - low));
            double phase = random.NextDouble() * 2 * Math.PI - Math.PI;
            transfer[bin] = Complex.FromPolarCoordinates(gain * musicGain, phase);
        }
        var active = new List<int>();
        for (int frame = 0; frame < frames; frame++)
        {
            mixed[frame] = new Complex[bins];
            int referenceFrame = Math.Clamp(frame - shift, 0, frames - 1);
            for (int bin = 0; bin < bins; bin++)
            {
                Complex music = (left[referenceFrame][bin] * leftGain
                    + right[referenceFrame][bin] * rightGain) * transfer[bin];
                clean[frame][bin] *= cleanGain;
                Complex value = music + clean[frame][bin];
                mixed[frame][bin] = value;
                if (SeparationFeatures.Power(value) > 1e-5) active.Add(frame * bins + bin);
            }
        }
        if (active.Count == 0) throw new InvalidDataException("学習用音源が無音です。");
        float[] clipFeatures = SeparationFeatures.Build(left, right, mixed);
        for (int row = 0; row < SamplesPerClip; row++)
        {
            int sample = active[random.Next(active.Count)];
            int frame = sample / bins;
            int bin = sample % bins;
            int destination = clip * SamplesPerClip + row;
            Complex y = mixed[frame][bin];
            Complex target = clean[frame][bin];
            // 混合音の位相を維持して正解音に最も近づく実数マスクを教師データとする。
            double ideal = (Complex.Conjugate(y) * target).Real / (SeparationFeatures.Power(y) + 1e-6);
            targets[destination] = (float)Math.Clamp(ideal, 0, 1);
            Array.Copy(clipFeatures, sample * SeparationFeatures.Count, features,
                destination * SeparationFeatures.Count, SeparationFeatures.Count);
        }
    }

    internal float[] Predict(float[] features)
    {
        int count = features.Length / SeparationFeatures.Count;
        var result = new float[count];
        using var noGrad = no_grad();
        for (int first = 0; first < count; first += BatchSize)
        {
            int size = Math.Min(BatchSize, count - first);
            var batch = new float[size * SeparationFeatures.Count];
            Array.Copy(features, first * SeparationFeatures.Count, batch, 0, batch.Length);
            using var scope = NewDisposeScope();
            using var input = tensor(batch).reshape(size, SeparationFeatures.Count);
            using var output = network.forward(input);
            using var flat = output.reshape(size);
            float[] values = flat.data<float>().ToArray();
            Array.Copy(values, 0, result, first, size);
        }
        return result;
    }

    public void Save(string path) => network.save(path);
    public void Load(string path)
    {
        network.load(path);
        network.eval();
    }
    public void Dispose() => network.Dispose();
}
