using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Media;
using System.Windows.Forms;

internal sealed class SeatClip
{
    public readonly int Lower;
    public readonly int Upper;
    public readonly string FilePath;
    public readonly string Recording;
    public readonly string Window;
    public readonly string Start;
    public readonly string End;
    public readonly string Count;

    public SeatClip(string[] fields, string directory)
    {
        Lower = int.Parse(fields[0], CultureInfo.InvariantCulture);
        Upper = int.Parse(fields[1], CultureInfo.InvariantCulture);
        if (Lower < 0 || Upper <= Lower || fields[2] != Path.GetFileName(fields[2]))
            throw new InvalidDataException("오디오 목록 형식이 올바르지 않습니다.");
        FilePath = Path.Combine(directory, fields[2]);
        Recording = fields[3];
        Window = fields[4];
        Start = fields[5];
        End = fields[6];
        Count = fields[7];
    }

    public string Range { get { return string.Format("{0} 이상 {1} 미만 km/h", Lower, Upper); } }
}

internal sealed class LookupAudioPlayer : Form
{
    private readonly List<SeatClip> clips;
    private readonly NumericUpDown speed = new NumericUpDown();
    private readonly Label status = new Label();
    private SoundPlayer playback;

    private static List<SeatClip> ReadClips()
    {
        string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "clips");
        var result = new List<SeatClip>();
        int previousUpper = 0;
        foreach (string line in File.ReadAllLines(Path.Combine(directory, "clips.tsv")))
        {
            string[] fields = line.Split('\t');
            if (fields.Length != 8) throw new InvalidDataException("오디오 목록 형식이 올바르지 않습니다.");
            var clip = new SeatClip(fields, directory);
            if (clip.Lower < previousUpper || !File.Exists(clip.FilePath))
                throw new InvalidDataException("오디오 목록과 WAV 파일을 확인하세요.");
            result.Add(clip);
            previousUpper = clip.Upper;
        }
        if (result.Count == 0) throw new InvalidDataException("재생할 WAV가 없습니다.");
        return result;
    }

    private static SeatClip SelectClip(List<SeatClip> bank, decimal speedKmh)
    {
        return bank.Find(clip => clip.Lower <= speedKmh && speedKmh < clip.Upper);
    }

    private LookupAudioPlayer(List<SeatClip> bank)
    {
        clips = bank;
        Text = "속도별 진동 재생";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(568, 324);
        MinimumSize = new Size(584, 363);
        Font = new Font("Malgun Gothic", 10);
        BackColor = Color.FromArgb(242, 246, 250);
        ForeColor = Color.FromArgb(25, 43, 62);
        AutoScaleMode = AutoScaleMode.Dpi;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24, 18, 24, 18), RowCount = 5, ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 65));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var heading = new Label { Text = "속도별 진동 재생", Font = new Font(Font.FontFamily, 19, FontStyle.Bold), AutoSize = true };
        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(new Label { Text = "11월 12일 실측 · 시트 뒤 센서 · 1초 WAV", AutoSize = true }, 0, 1);

        var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        controls.Controls.Add(new Label { Text = "속도", AutoSize = true, Margin = new Padding(3, 12, 4, 0) });
        speed.Width = 86;
        speed.Maximum = 999;
        speed.DecimalPlaces = 2;
        speed.Value = 32;
        speed.Margin = new Padding(4, 8, 4, 0);
        speed.AccessibleName = "속도 km/h";
        controls.Controls.Add(speed);
        controls.Controls.Add(new Label { Text = "km/h", AutoSize = true, Margin = new Padding(3, 12, 12, 0) });
        var play = new Button { Text = "재생", Width = 86, Height = 36, BackColor = Color.FromArgb(21, 74, 115), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        var stop = new Button { Text = "정지", Width = 78, Height = 36 };
        var save = new Button { Text = "WAV 저장", Width = 104, Height = 36 };
        play.Click += delegate { Perform(true); };
        stop.Click += delegate { StopPlayback(); };
        save.Click += delegate { Perform(false); };
        controls.Controls.Add(play);
        controls.Controls.Add(stop);
        controls.Controls.Add(save);
        layout.Controls.Add(controls, 0, 2);
        AcceptButton = play;

        var ranges = new Label { AutoSize = false, Dock = DockStyle.Fill, Padding = new Padding(3, 5, 0, 0) };
        ranges.Text = "재생 가능 구간 (km/h, 오른쪽 값 제외)\n" +
            string.Join("   ", clips.ConvertAll(clip => string.Format("{0}–{1}", clip.Lower, clip.Upper)).ToArray());
        layout.Controls.Add(ranges, 0, 3);
        status.Text = "속도를 입력한 뒤 재생 또는 WAV 저장을 누르세요.";
        status.Dock = DockStyle.Fill;
        status.Padding = new Padding(10, 8, 8, 4);
        status.BackColor = Color.White;
        layout.Controls.Add(status, 0, 4);
        Controls.Add(layout);
        Shown += delegate { speed.Focus(); speed.Select(0, speed.Text.Length); };
        FormClosed += delegate { StopPlayback(); };
    }

    private void StopPlayback()
    {
        if (playback == null) return;
        playback.Stop();
        playback.Dispose();
        playback = null;
    }

    private void Perform(bool play)
    {
        try
        {
            StopPlayback();
            decimal entered;
            if (!decimal.TryParse(speed.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out entered)
                || entered < 0 || entered > speed.Maximum)
            {
                status.Text = "0 이상의 속도를 숫자로 입력하세요.";
                return;
            }
            SeatClip clip = SelectClip(clips, entered);
            if (clip == null)
            {
                status.Text = "이 속도 구간에 재생할 실측 샘플이 없습니다.";
                return;
            }
            status.Text = string.Format("{0} · 표본 {1}개 중 대표 구간\n기록 {2} · {3}–{4}초", clip.Range, clip.Count, clip.Recording, clip.Start, clip.End);
            if (play)
            {
                playback = new SoundPlayer(clip.FilePath);
                playback.Load();
                playback.Play();
                return;
            }
            using (var dialog = new SaveFileDialog())
            {
                dialog.Filter = "WAV 파일 (*.wav)|*.wav";
                dialog.FileName = Path.GetFileName(clip.FilePath);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (!string.Equals(Path.GetFullPath(dialog.FileName), clip.FilePath, StringComparison.OrdinalIgnoreCase))
                    File.Copy(clip.FilePath, dialog.FileName, true);
                status.Text += "\nWAV 저장 완료";
            }
        }
        catch (Exception error)
        {
            status.Text = error.Message;
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            List<SeatClip> bank = ReadClips();
            if (args.Length == 3 && args[0] == "--export")
            {
                decimal value;
                if (!decimal.TryParse(args[1], NumberStyles.Number, CultureInfo.InvariantCulture, out value) || value < 0)
                    return 2;
                SeatClip clip = SelectClip(bank, value);
                if (clip == null) return 3;
                File.Copy(clip.FilePath, args[2]);
                return 0;
            }
            if (args.Length != 0) return 2;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new LookupAudioPlayer(bank));
            return 0;
        }
        catch (Exception error)
        {
            if (args.Length == 0) MessageBox.Show(error.Message, "속도별 진동 재생", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
