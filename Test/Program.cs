using NAudio.Wave;
const int r = Engine.Rate;
var rng = new Random(14);
var x = new float[4 * r];
for (int i = 0; i < x.Length; i++)
{
    int p = i % r;
    float voice = (float)(.2 * Math.Sin(2 * Math.PI * 281 * i / r));
    x[i] = (float)(.012 * (rng.NextDouble() * 2 - 1));
    if (p >= 3200 && p < 14400) x[i] += voice;
    if (p >= 14400 && p < 19200) x[i] += .08f * voice;
    if (p >= 26000 && p < 26500) x[i] += (float)(.7 * (rng.NextDouble() * 2 - 1));
    if (p == 22000) x[i] = .97f;
}
var copy = Engine.Clean((float[])x.Clone(), 0);
if (copy.Zip(x, (a, b) => Math.Abs(a - b)).Max() > .0004) throw new Exception("FFT");
var y = Engine.Clean((float[])x.Clone(), 1);
foreach (var (name, start, end) in new[] { ("voice", 5000, 13000), ("echo", 15100, 18700), ("noise", 28500, 31000), ("click", 21990, 22010), ("clap", 26000, 26500) })
{
    double Power(float[] a) => Enumerable.Range(0, a.Length).Where(i => i % r >= start && i % r < end).Sum(i => a[i] * a[i]);
    double db = 10 * Math.Log10(Power(y) / Power(x));
    Console.WriteLine($"{name} {db:F2} dB");
    if (!double.IsFinite(db) || db < (name == "voice" ? -4 : -120) || (name != "voice" && db > -3)) throw new Exception(name);
}
foreach (int n in new[] { 1, 255, 256, 257, 4131 })
    if (Engine.Clean(new float[n], 1).Any(a => a != 0)) throw new Exception("silence");
var tmp = Path.GetTempFileName();
try
{
    using var raw = new RawSourceWaveStream(new MemoryStream(new byte[44100 * 4 * 9]), new WaveFormat(44100, 16, 2));
    Render.Write(raw.ToSampleProvider(), tmp, 1, _ => { }, default);
    using var wave = new WaveFileReader(tmp);
    Console.WriteLine(wave.TotalTime);
    if (Math.Abs(wave.TotalTime.TotalSeconds - 9) > .002 || wave.WaveFormat.Channels != 2 || wave.WaveFormat.SampleRate != 44100 || wave.WaveFormat.BitsPerSample != 24) throw new Exception("render");
}
finally { File.Delete(tmp); }

// A sustained vowel-like harmonic stack should not become the noise floor.
var held = Enumerable.Range(0, 48000).Select(i => (float)(.22 * Math.Sin(2 * Math.PI * 180 * i / 48000) + .09 * Math.Sin(2 * Math.PI * 360 * i / 48000))).ToArray();
var preserved = Engine.Clean((float[])held.Clone(), .6f, 48000);
double level = 10 * Math.Log10(preserved.Sum(v => v * v) / held.Sum(v => v * v));
Console.WriteLine($"Held tone {level:F2} dB");
if (!double.IsFinite(level) || Math.Abs(level) > 1) throw new Exception("Sustained signal");

foreach (float strength in new[] { 0f, .6f })
{
    var stereo = held.SelectMany(x => new[] { x, -x }).ToArray();
    var bytes = new byte[stereo.Length * 4];
    Buffer.BlockCopy(stereo, 0, bytes, 0, bytes.Length);
    using var raw = new RawSourceWaveStream(new MemoryStream(bytes), WaveFormat.CreateIeeeFloatWaveFormat(48000, 2));
    var file = Path.GetTempFileName();
    try
    {
        Render.Write(raw.ToSampleProvider(), file, strength, _ => { }, default);
        using var wav = new WaveFileReader(file);
        var decoded = new float[stereo.Length];
        if (wav.ToSampleProvider().Read(decoded, 0, decoded.Length) != decoded.Length) throw new Exception("Length");
        for (int i = 0; i < decoded.Length; i += 2)
            if (Math.Abs(decoded[i] + decoded[i + 1]) > 1e-5) throw new Exception("Stereo polarity");
        if (decoded.Max() < .15f) throw new Exception("Lost stereo signal");
        if (strength == 0 && decoded.Zip(stereo, (a, b) => Math.Abs(a - b)).Max() > 1e-6) throw new Exception("Bypass");
    }
    finally { File.Delete(file); }
}

// Compare transient residuals against the same voice processed without the event.
foreach (int rate in new[] { 32000, 48000 })
{
    foreach (string kind in new[] { "pop", "sibilance", "mouse", "keyboard" })
    {
        var voice = new float[rate];
        var mix = new float[rate];
        var random = new Random(31);
        for (int i = 0; i < rate; i++)
        {
            double t = (i - rate / 2) / (double)rate;
            double Tone(double hz) => Math.Sin(2 * Math.PI * hz * t);
            voice[i] = (float)(.055 * Tone(190) + .028 * Tone(380) + .018 * Tone(760));
            double noise = 2 * random.NextDouble() - 1;
            double eventSample = t < 0 ? 0 : kind switch
            {
                "pop" when t < .09 => .36 * Tone(47) * Math.Sin(Math.PI * t / .09),
                "sibilance" when t < .065 => .10 * (Tone(5800) + Tone(7300) + Tone(4600)) * Math.Sin(Math.PI * t / .065),
                "mouse" => .24 * noise * Math.Exp(-t / .0013),
                "keyboard" => (.12 * Tone(2400) + .07 * Tone(4100) + .07 * noise) * Math.Exp(-t / .007),
                _ => 0
            };
            mix[i] = voice[i] + (float)eventSample;
        }
        var reference = Engine.Clean((float[])voice.Clone(), .6f, rate);
        var processed = Engine.Clean((float[])mix.Clone(), .6f, rate);
        double Error(float[] a, float[] b) => a.Zip(b, (v, w) => (v - w) * (v - w)).Sum();
        double change = 10 * Math.Log10(Error(processed, reference) / Error(mix, voice));
        Console.WriteLine($"{rate} {kind} residual {change:F2} dB");
        double limit = kind switch { "pop" => -5, "sibilance" => -1.5, _ => -4 };
        if (!double.IsFinite(change) || change > limit || (kind == "sibilance" && change < -4)) throw new Exception(kind);
    }
}
var deep = Enumerable.Range(0, r).Select(i => (float)(.15 * Math.Sin(2 * Math.PI * 74 * i / r))).ToArray();
var lowVoice = Engine.Clean((float[])deep.Clone(), .6f);
var lowLevel = 10 * Math.Log10(lowVoice.Sum(x => x * x) / deep.Sum(x => x * x));
Console.WriteLine($"Low voice {lowLevel:F2} dB");
if (!double.IsFinite(lowLevel) || lowLevel < -1.5) throw new Exception("Low voice");
