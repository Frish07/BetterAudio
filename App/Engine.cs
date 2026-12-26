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

    // Separate the upper band with a forward/backward low pass. Only the
    // residual is ducked, leaving voicing underneath a click intact.
    static void SuppressBursts(float[] x, float strength, int rate)
    {
        if (x.Length == 0) return;
        int step = Math.Max(1, rate / 500);
        var bass = new float[x.Length];
        float a = 1 - MathF.Exp(-2 * MathF.PI * 1150 / rate);
        float state = x[0];
        for (int i = 0; i < x.Length; i++) bass[i] = state += a * (x[i] - state);
        for (int i = x.Length - 1; i >= 0; i--) bass[i] = state += a * (bass[i] - state);
        var energy = new float[(x.Length + step - 1) / step];
        for (int i = 0; i < x.Length; i++)
        {
            float high = x[i] - bass[i];
            energy[i / step] += high * high / step;
        }
        var duck = new float[energy.Length];
        for (int b = 0; b < energy.Length; b++)
        {
            float before = 0, after = 0;
            // A consonant that continues into the next 14–32 ms is less
            // likely to be an isolated mechanical transient.
            for (int j = 7; j <= 16; j++)
            {
                before += energy[Math.Max(0, b - j)];
                after += energy[Math.Min(energy.Length - 1, b + j)];
            }
            float local = Math.Max(before, after) * .1f + 1e-7f;
            float amount = 1 - MathF.Sqrt(5 * local / (energy[b] + 1e-12f));
            if (amount <= 0) continue;
            for (int j = -1; j <= 4; j++)
            {
                int index = b + j;
                if ((uint)index >= duck.Length) continue;
                float weight = j < 0 ? .65f : 1 - .18f * j;
                duck[index] = Math.Max(duck[index], weight * amount);
            }
        }
        float depth = strength * (1.55f - .55f * strength);
        for (int i = 0; i < x.Length; i++)
        {
            int b = i / step;
            float offset = (i % step) / (float)step - .5f;
            float adjacent = duck[Math.Clamp(b + Math.Sign(offset), 0, duck.Length - 1)];
            float amount = duck[b] + Math.Abs(offset) * (adjacent - duck[b]);
            x[i] -= depth * amount * (x[i] - bass[i]);
        }
    }

    // Dynamic low shelf for air blasts and high shelf for sharp frication.
    // Avoid following tiny fluctuations in quiet passages.
    static (float pop, float hiss) DetectBands(float[] m, float[] previous, float[] next, int rate)
    {
        float low = 0, mid = 0, high = 0, left = 0, right = 0;
        for (int k = 0; k < Bands; k++)
        {
            float hz = k * (float)rate / N, power = m[k] * m[k];
            if (hz < 85)
            {
                low += power;
                left += previous[k] * previous[k];
                right += next[k] * next[k];
            }
            else if (hz < 3700) mid += power;
            else if (hz < 11000) high += power;
        }
        float pop = Math.Clamp((low / (mid + high + .000015f) - .8f) * .65f, 0, 1);
        // A sustained low fundamental should not trigger the pop filter.
        pop *= Math.Clamp(1 - 2 * Math.Max(left, right) / (low + 1e-10f), 0, 1);
        float hiss = Math.Clamp((high / (mid + low + .00008f) - .55f) * .6f, 0, 1);
        return (pop, hiss);
    }

    public static float[] Clean(float[] input, float strength, int rate = Rate)
    {
        SuppressBursts(input, strength, rate);
        float memory = MathF.Exp(-Hop / (.096f * rate));
        int delay = Math.Max(1, (int)Math.Round(.04 * rate / Hop));
        int near = Math.Max(1, (int)Math.Round(.016 * rate / Hop));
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
        float pop = 0, hiss = 0;
        float release = 1 - MathF.Exp(-Hop / (rate * .022f));
        Span<float> f = stackalloc float[7];
        for (int t = 0; t < count; t++)
        {
            var frame = spectra[t];
            var m = mag[t];
            float mean = m.Average();
            int context = delay * 2;
            var detected = DetectBands(m, mag[Math.Max(0, t - context)], mag[Math.Min(count - 1, t + context)], rate);
            pop += (detected.pop - pop) * (detected.pop > pop ? .85f : release);
            hiss += (detected.hiss - hiss) * (detected.hiss > hiss ? .75f : release);

            for (int k = 0; k < Bands; k++)
            {
                float x = m[k];
                tail[k] = memory * tail[k] + (1 - memory) * mag[Math.Max(0, t - delay)][k];
                f[0] = Ratio(x, floor[k]);
                f[1] = Ratio(x, tail[k]);
                f[2] = Ratio(x, mag[Math.Max(0, t - near)][k]);
                f[3] = Ratio(x, mag[Math.Min(count - 1, t + near)][k]);
                f[4] = Ratio(x, (m[Math.Max(k - 1, 0)] + m[Math.Min(k + 1, 512)]) * .5f);
                f[5] = Ratio(x, mean);
                f[6] = Math.Min(1, k * (float)rate / (N * 16000));
                float speech = Predict(f);
                // Require evidence of noise across adjacent bins. A strong harmonic
                // also protects its weaker neighbours from isolated spectral holes.
                float energy = 0, noise = 0;
                for (int j = Math.Max(0, k - 2); j <= Math.Min(Bands - 1, k + 2); j++)
                {
                    energy += m[j] * m[j];
                    noise += floor[j] * floor[j];
                }
                // The 20th percentile of Rayleigh magnitude squared is ~0.223 of mean power.
                float fraction = Math.Clamp(4.48f * noise / (energy + 1e-20f), 0, 1);
                float attenuation = fraction * (.88f - .46f * speech);
                for (int peak = Math.Max(2, k - 1); peak <= Math.Min(Bands - 3, k + 1); peak++)
                    if (m[peak] > 3 * (m[peak - 2] + m[peak + 2]))
                    {
                        attenuation *= .1f;
                        break;
                    }
                float decay = Math.Clamp(1 - 2 * x / (tail[k] + 1e-10f), 0, 1);
                float target = Math.Max(attenuation, strength * .57f * decay);
                // Open quickly on speech onset. Close more slowly to avoid flutter.
                float alpha = target < smooth[k] ? .92f : .32f;
                smooth[k] = t == 0 ? target : smooth[k] + alpha * (target - smooth[k]);
                float gain = 1 - strength * smooth[k];
                float hz = k * (float)rate / N;
                float lowShelf = Math.Clamp((160 - hz) / 90, 0, 1);
                float highShelf = Math.Clamp((hz - 2800) / 1700, 0, 1);
                gain *= 1 - strength * (.94f * pop * lowShelf + .46f * hiss * highShelf);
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

}
