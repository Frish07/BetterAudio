using NAudio.Wave;
using NAudio.Wave.SampleProviders;

static class Render
{
    public static void Write(ISampleProvider source, string path, float strength, Action<long> progress, CancellationToken cancel)
    {
        if (source.WaveFormat.Channels == 2) source = new StereoToMonoSampleProvider(source);
        if (source.WaveFormat.Channels != 1) throw new Exception("Поддерживаются только моно и стерео.");
        const int rate = Engine.Rate, size = rate * 8, fade = 8192;
        if (source.WaveFormat.SampleRate != rate) source = new WdlResamplingSampleProvider(source, rate);
        using var writer = new WaveFileWriter(path, new WaveFormat(rate, 16, 1));
        var compressor = new Engine.Compressor();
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
            var samples = buffer[..n];
            for (int i = 0; i < n; i++)
                if (!float.IsFinite(samples[i])) samples[i] = 0;
            var clean = Engine.Clean(samples, strength);
            if (written > 0)
                for (int i = 0; i < fade; i++) clean[i] = previous[i] + (clean[i] - previous[i]) * i / fade;
            int emit = n == size ? n - fade : n;
            for (int i = 0; i < emit; i++) clean[i] = compressor.Process(clean[i]);
            writer.WriteSamples(clean, 0, emit);
            written += emit;
            progress(written);
            if (n < size) break;
            Array.Copy(clean, emit, previous, 0, fade);
            Array.Copy(buffer, emit, buffer, 0, fade);
            n = fade;
        }
    }
}
