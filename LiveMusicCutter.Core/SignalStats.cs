namespace LiveMusicCutter.Core;

public readonly record struct SignalStats(double Cross, double InputPower, double ReferencePower, int Count)
{
    public double Correlation => Math.Abs(Cross) / Math.Sqrt(Math.Max(1e-20, InputPower * ReferencePower));
    public double Gain => Cross / Math.Max(1e-20, ReferencePower);
    public double Ratio => Math.Sqrt(InputPower / Math.Max(1e-20, ReferencePower));

    public static SignalStats Measure(float[] input, float[] reference, int lag, int start, int count, int stride = 1)
    {
        double cross = 0, inputPower = 0, referencePower = 0;
        int end = Math.Min(input.Length, start + count);
        int valid = 0;
        for (int i = Math.Max(start, -lag); i < end && i + lag < reference.Length; i += stride)
        {
            double x = input[i];
            double r = reference[i + lag];
            cross += x * r;
            inputPower += x * x;
            referencePower += r * r;
            valid++;
        }
        return new SignalStats(cross, inputPower, referencePower, valid);
    }

    public static float[] Features(SignalStats stats)
    {
        return new[] {
            (float)Math.Clamp(stats.Correlation, 0, 1),
            (float)Math.Clamp(Math.Log10(Math.Max(0.001, stats.Ratio)), -3, 3),
            (float)Math.Clamp(Math.Log10(Math.Max(0.001, Math.Abs(stats.Gain))), -3, 3)
        };
    }
}
