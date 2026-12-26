using NAudio.Wave;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new Studio());
    }
}

sealed class Studio : Form
{
    static readonly Color Mint = Color.FromArgb(106, 235, 195), Ink = Color.FromArgb(17, 22, 32),
        PanelColor = Color.FromArgb(36, 45, 61), Muted = Color.FromArgb(180, 195, 216);
    readonly Button pick, run, before, after, stop;
    readonly Label file, status, amount;
    readonly TrackBar slider = new() { Minimum = 0, Maximum = 100, Value = 60, TickStyle = TickStyle.None };
    readonly ProgressBar bar = new();
    string input = "", output = "";
    CancellationTokenSource? job;
    WaveOutEvent? player;
    AudioFileReader? reader;

    public Studio()
    {
        Text = "BetterAudio";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = Ink;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(650, 490);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;
        Label Caption(string text, int x, int y, int w, int h, float size, Color color, bool bold = false)
        {
            var label = new Label
            {
                Text = text,
                ForeColor = color,
                AutoEllipsis = true,
                UseMnemonic = false,
                Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
                TextAlign = ContentAlignment.MiddleLeft
            };
            label.SetBounds(x, y, w, h);
            Controls.Add(label);
            return label;
        }
        Button ActionButton(string text, int x, int y, int w, bool primary = false)
        {
            var b = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Mint : PanelColor,
                ForeColor = primary ? Ink : Color.White,
                Cursor = Cursors.Hand,
                Font = new Font("Segoe UI", 10, FontStyle.Bold)
            };
            b.FlatAppearance.BorderSize = 0;
            b.SetBounds(x, y, w, 44);
            Controls.Add(b);
            return b;
        }
        Caption("BetterAudio", 30, 18, 370, 52, 24, Color.White, true);
        Caption("●   Локальная обработка", 421, 27, 210, 34, 10, Mint);
        Caption("Очистка речи от шума, щелчков и комнатного эха", 32, 70, 586, 28, 11, Muted);
        pick = ActionButton("Выбрать файл", 32, 122, 165);
        file = Caption("Перетащите аудиофайл в окно", 213, 121, 405, 46, 11, Color.White);
        Caption("WAV  /  MP3  /  M4A  /  FLAC", 32, 171, 580, 26, 9, Muted);
        Caption("Интенсивность очистки", 32, 215, 390, 30, 11, Color.White, true);
        amount = Caption("60 %", 560, 215, 70, 30, 11, Mint, true);
        slider.SetBounds(23, 254, 606, 38);
        Controls.Add(slider);
        slider.ValueChanged += (_, _) => amount.Text = slider.Value + " %";
        run = ActionButton("Очистить и сохранить WAV", 32, 301, 315, true);
        Caption("WAV   •   24 бита", 370, 303, 250, 40, 10, Muted);
        bar.SetBounds(32, 364, 586, 6);
        Controls.Add(bar);
        status = Caption("Выберите запись голоса", 32, 374, 588, 33, 10, Muted);
        before = ActionButton("▶   Оригинал", 32, 419, 188);
        after = ActionButton("▶   Результат", 231, 419, 188);
        stop = ActionButton("■   Стоп", 430, 419, 188);
        run.Enabled = before.Enabled = after.Enabled = false;
        pick.Click += (_, _) =>
        {
            using var d = new OpenFileDialog { Filter = "Аудио|*.wav;*.mp3;*.m4a;*.flac;*.aac;*.wma|Все файлы|*.*" };
            if (d.ShowDialog() == DialogResult.OK) SelectAudio(d.FileName);
        };
        DragEnter += (_, e) => e.Effect = job == null && e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) => { if (job == null && e.Data?.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0) SelectAudio(paths[0]); };
        run.Click += async (_, _) => await Export();
        before.Click += (_, _) => Play(input);
        after.Click += (_, _) => Play(output);
        stop.Click += (_, _) => { StopAudio(); job?.Cancel(); };
        FormClosing += (_, e) => { StopAudio(); if (job != null) { job.Cancel(); e.Cancel = true; } };
    }

    void SelectAudio(string path)
    {
        StopAudio();
        try
        {
            using var audio = new AudioFileReader(path);
            status.Text = $"{audio.TotalTime:hh\\:mm\\:ss}   •   {audio.WaveFormat.SampleRate} Гц   •   Готово к обработке";
            file.Text = Path.GetFileName(path);
            input = path;
            bar.Value = 0;
            after.Enabled = false;
            before.Enabled = run.Enabled = true;
        }
        catch (Exception ex) { MessageBox.Show("Не удалось открыть аудио. Попробуйте PCM WAV.\n" + ex.Message); }
    }

    void StopAudio()
    {
        player?.Dispose();
        reader?.Dispose();
        player = null;
        reader = null;
    }

    void Play(string path)
    {
        StopAudio();
        try
        {
            reader = new AudioFileReader(path);
            player = new WaveOutEvent();
            player.Init(reader);
            player.Play();
        }
        catch (Exception ex) { StopAudio(); MessageBox.Show(ex.Message); }
    }

    async Task Export()
    {
        using var d = new SaveFileDialog { Filter = "WAV|*.wav", FileName = Path.GetFileNameWithoutExtension(input) + "-clean.wav" };
        if (d.ShowDialog() != DialogResult.OK) return;
        string dest = d.FileName;
        if (string.Equals(dest, input, StringComparison.OrdinalIgnoreCase)) { MessageBox.Show("Выберите другое имя, чтобы сохранить оригинал."); return; }
        StopAudio();
        string temp = dest + "." + Guid.NewGuid() + ".tmp";
        job = new();
        var token = job.Token;
        float strength = slider.Value / 100f;
        pick.Enabled = run.Enabled = before.Enabled = after.Enabled = slider.Enabled = false;
        stop.Text = "Отменить";
        status.Text = "Очистка голоса…";
        bar.Value = 0;
        IProgress<int> progress = new Progress<int>(p => bar.Value = p);
        try
        {
            await Task.Run(() =>
            {
                using var audio = new AudioFileReader(input);
                double samples = Math.Max(1, audio.TotalTime.TotalSeconds * audio.WaveFormat.SampleRate);
                Render.Write(audio, temp, strength, n => progress.Report((int)Math.Min(99, 100 * n / samples)), token);
            });
            token.ThrowIfCancellationRequested();
            File.Move(temp, dest, true);
            output = dest;
            bar.Value = 100;
            status.Text = "Сохранено   •   " + dest;
            after.Enabled = true;
        }
        catch (OperationCanceledException) { status.Text = "Обработка отменена"; }
        catch (Exception ex) { status.Text = "Ошибка обработки"; MessageBox.Show(ex.Message); }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            job.Dispose();
            job = null;
            pick.Enabled = run.Enabled = before.Enabled = slider.Enabled = true;
            stop.Text = "■   Стоп";
        }
    }
}
