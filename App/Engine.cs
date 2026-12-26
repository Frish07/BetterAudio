using NAudio.Dsp;

static class Engine
{
    public const int Rate = 32000;
    const int N = 1024, Hop = 256, Bands = 513;
    static readonly float[] Window = Enumerable.Range(0, N).Select(i => MathF.Sin(MathF.PI * i / N)).ToArray();

    static float Ratio(float x, float y) => Math.Clamp(MathF.Log(x / y), -5, 5);

    static float Predict(ReadOnlySpan<float> features)
    {
        float sum = Model.Offset;
        for (int j = 0; j < Model.Output.Length; j++)
        {
            float h = Model.Bias[j];
            for (int i = 0; i < 7; i++) h += Model.Hidden[j * 7 + i] * features[i];
            sum += Math.Max(0, h) * Model.Output[j];
        }
        return Math.Clamp(sum, 0, 1);
    }

    // Compare 4 ms bursts with the local level on both sides.
    static void SuppressBursts(float[] x, float strength)
    {
        const int step = 128;
        var level = new float[(x.Length + step - 1) / step];
        for (int i = 0; i < x.Length; i++) level[i / step] += x[i] * x[i];
        var gains = new float[level.Length];
        for (int i = 0; i < level.Length; i++)
        {
            float left = 0, right = 0;
            for (int j = 4; j <= 14; j++)
            {
                left += level[Math.Max(0, i - j)];
                right += level[Math.Min(level.Length - 1, i + j)];
            }
            float local = Math.Max(left, right) / 11 + .0001f;
            gains[i] = 1 - strength * (1 - Math.Clamp(MathF.Sqrt(5 * local / (level[i] + 1e-10f)), .04f, 1));
        }
        for (int i = 0; i < x.Length; i++)
        {
            int b = i / step;
            float edge = gains[Math.Clamp(b + (i % step < 64 ? -1 : 1), 0, gains.Length - 1)];
            x[i] *= gains[b] + Math.Min(0, edge - gains[b]) * Math.Abs(i % step - 64) / 64;
        }
    }

    public static float[] Clean(float[] input, float strength)
    {
        SuppressBursts(input, strength);
        int count = (input.Length + Hop - 1) / Hop + 3;
        var spectra = new Complex[count][];
        var mag = new float[count][];
        var result = new float[input.Length];
        for (int t = 0; t < count; t++)
        {
            var frame = spectra[t] = new Complex[N];
            var m = mag[t] = new float[Bands];
            int start = (t - 3) * Hop;
            for (int j = 0; j < N; j++)
                if ((uint)(start + j) < input.Length) frame[j].X = input[start + j] * Window[j];
            FastFourierTransform.FFT(true, 10, frame);
            for (int k = 0; k < Bands; k++)
                m[k] = MathF.Sqrt(frame[k].X * frame[k].X + frame[k].Y * frame[k].Y) + 1e-11f;
        }
        var floor = new float[Bands];
        var column = new float[count];
        for (int k = 0; k < Bands; k++)
        {
            for (int t = 0; t < count; t++) column[t] = mag[t][k];
            Array.Sort(column);
            floor[k] = column[count / 5];
        }
        var tail = new float[Bands];
        var smooth = new float[Bands];
        Span<float> f = stackalloc float[7];
        for (int t = 0; t < count; t++)
        {
            var frame = spectra[t];
            var m = mag[t];
            float mean = m.Average();
            for (int k = 0; k < Bands; k++)
            {
                float x = m[k];
                tail[k] = .92f * tail[k] + .08f * mag[Math.Max(0, t - 5)][k];
                f[0] = Ratio(x, floor[k]);
                f[1] = Ratio(x, tail[k]);
                f[2] = Ratio(x, mag[Math.Max(0, t - 2)][k]);
                f[3] = Ratio(x, mag[Math.Min(count - 1, t + 2)][k]);
                f[4] = Ratio(x, (m[Math.Max(k - 1, 0)] + m[Math.Min(k + 1, 512)]) * .5f);
                f[5] = Ratio(x, mean);
                f[6] = k / 512f;
                float speech = Predict(f);
                // Keep persistent voiced harmonics even if the noise estimate is high.
                if (k > 2 && k < 510 && x > 4 * (m[k - 2] + m[k + 2])) speech = Math.Max(.85f, speech);
                float decay = Math.Clamp(x / (tail[k] + 1e-10f), .42f, 1);
                float target = (.09f + .91f * speech) * MathF.Sqrt(decay);
                smooth[k] = t == 0 ? target : .55f * target + .45f * smooth[k];
                float hz = k * 31.25f;
                float eq = hz * hz / (hz * hz + 65 * 65) * (1 + .14f * MathF.Exp(-MathF.Pow((hz - 3100) / 1550, 2)));
                float gain = 1 + strength * (eq * smooth[k] - 1);
                frame[k].X *= gain;
                frame[k].Y *= gain;
                if (k > 0 && k < N / 2) frame[N - k] = new Complex { X = frame[k].X, Y = -frame[k].Y };
            }
            FastFourierTransform.FFT(false, 10, frame);
            // Four overlapping squared sine windows sum to two.
            int start = (t - 3) * Hop;
            for (int j = 0; j < N; j++)
                if ((uint)(start + j) < input.Length) result[start + j] += frame[j].X * Window[j] * .5f;
        }
        return result;
    }

    public sealed class Compressor
    {
        float envelope;
        public float Process(float sample)
        {
            float a = Math.Abs(sample);
            envelope += (a - envelope) * (a > envelope ? .008f : .00025f);
            float gain = 1.65f * MathF.Pow(.12f / Math.Max(.12f, envelope), .55f);
            return .97f * MathF.Tanh(sample * gain);
        }
    }
}
