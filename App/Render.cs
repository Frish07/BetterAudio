using NAudio.Wave;


static class Render
{
    public static void Write(ISampleProvider source, string path, float strength, Action<long> progress, CancellationToken cancel)
    {
        int channels = source.WaveFormat.Channels, rate = source.WaveFormat.SampleRate;
        if (channels is not (1 or 2)) throw new Exception("Поддерживаются только моно и стерео.");
        int size = rate * 8 * channels, fade = Math.Min(8192, rate / 4) * channels;
        using var writer = new WaveFileWriter(path, new WaveFormat(rate, 24, channels));
        var buffer = new float[size];
        var previous = new float[fade];
        long written = 0;
        int n = 0;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            while (n < size)
            {
                int read = source.Read(buffer, n, size - n);
                if (read == 0) break;
                n += read;
            }
            if (n == 0) throw new Exception("В файле нет звука.");
            var clean = new float[n];
            for (int c = 0; c < channels; c++)
            {
                cancel.ThrowIfCancellationRequested();
                var samples = new float[n / channels];
                for (int i = 0; i < samples.Length; i++)
                {
                    float sample = buffer[i * channels + c];
                    samples[i] = float.IsFinite(sample) ? sample : 0;
                }
                if (strength > 0) samples = Engine.Clean(samples, strength, rate);
                for (int i = 0; i < samples.Length; i++) clean[i * channels + c] = samples[i];
            }
            if (written > 0)
                for (int i = 0; i < fade; i++) clean[i] = previous[i] + (clean[i] - previous[i]) * i / fade;
            int emit = n == size ? n - fade : n;
            for (int i = 0; i < emit; i++) clean[i] = Math.Clamp(clean[i], -1f, 1f);
            writer.WriteSamples(clean, 0, emit);
            written += emit / channels;
            progress(written);
            if (n < size) break;
            Array.Copy(clean, emit, previous, 0, fade);
            Array.Copy(buffer, emit, buffer, 0, fade);
            n = fade;
        }
    }
}
