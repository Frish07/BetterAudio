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
    if (Math.Abs(wave.TotalTime.TotalSeconds - 9) > .002 || wave.WaveFormat.Channels != 1 || wave.WaveFormat.SampleRate != r) throw new Exception("render");
}
finally { File.Delete(tmp); }
