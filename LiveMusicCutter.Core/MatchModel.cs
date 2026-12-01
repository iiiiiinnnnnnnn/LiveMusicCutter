using TorchSharp;
using TorchSharp.Modules;
using static TorchSharp.torch;

namespace LiveMusicCutter.Core;

// 学習の対象は、同期済み参照音源が本当に混合音に含まれているかの判定。
// 波形の減算そのものは MusicCanceller が担当する。
public sealed class MatchModel : IDisposable
{
    private readonly Sequential network = nn.Sequential(
        ("input", nn.Linear(3, 16)),
        ("relu", nn.ReLU()),
        ("output", nn.Linear(16, 1)),
        ("probability", nn.Sigmoid()));

    public void Train(IReadOnlyList<ReferenceTrack> tracks)
    {
        const int count = 2048;
        const int window = 12000;
        var random = new Random(1234);
        var features = new float[count * 3];
        var labels = new float[count];
        var mixed = new float[window];
        var reference = new float[window];
        for (int i = 0; i < count; i++)
        {
            ReferenceTrack track = tracks[random.Next(tracks.Count)];
            ReferenceTrack other = tracks[random.Next(tracks.Count)];
            int start = random.Next(track.Audio.Length - window + 1);
            int otherStart = random.Next(other.Audio.Length - window + 1);
            bool positive = i % 2 == 0;
            double gain = 0.15 + random.NextDouble() * 1.35;
            double noise = random.NextDouble() * 0.7;
            for (int j = 0; j < window; j++)
            {
                reference[j] = track.Audio.Left[start + j];
                double distractor = other.Audio.Left[otherStart + j] * noise;
                distractor += (random.NextDouble() * 2 - 1) * 0.03;
                mixed[j] = (float)(distractor + (positive ? reference[j] * gain : 0));
            }
            float[] row = SignalStats.Features(SignalStats.Measure(mixed, reference, 0, 0, window, 4));
            Array.Copy(row, 0, features, i * 3, 3);
            labels[i] = positive ? 1 : 0;
        }
        network.train();
        using var flatFeatures = tensor(features);
        using var flatLabels = tensor(labels);
        using var featureTensor = flatFeatures.reshape(count, 3);
        using var labelTensor = flatLabels.reshape(count, 1);
        using var optimizer = optim.Adam(network.parameters(), lr: 0.01);
        for (int epoch = 1; epoch <= 100; epoch++)
        {
            using var scope = NewDisposeScope();
            optimizer.zero_grad();
            using var prediction = network.forward(featureTensor);
            using var loss = nn.functional.binary_cross_entropy(prediction, labelTensor);
            loss.backward();
            optimizer.step();
            if (epoch % 10 == 0)
                Console.WriteLine($"Epoch {epoch,3}/100  Loss: {loss.item<float>():F5}");
        }
        network.eval();
    }

    public void Save(string path) => network.save(path);
    public void Load(string path)
    {
        network.load(path);
        network.eval();
    }

    public float Probability(SignalStats stats)
    {
        using var scope = NewDisposeScope();
        using var noGrad = no_grad();
        using var input = tensor(SignalStats.Features(stats)).reshape(1, 3);
        using var output = network.forward(input);
        return output.item<float>();
    }

    public void Dispose() => network.Dispose();
}
