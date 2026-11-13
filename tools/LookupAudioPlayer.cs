using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class LookupClip
{
    public readonly int Lower;
    public readonly int Upper;
    public readonly string[] Files;
    public static readonly string[] ChannelIds = { "handle_left", "handle_right", "seat" };
    public readonly bool EstimatedSpeed;

    public LookupClip(string[] fields, string directory)
    {
        Lower = int.Parse(fields[0], CultureInfo.InvariantCulture);
        Upper = int.Parse(fields[1], CultureInfo.InvariantCulture);
        if (Lower < 0 || Upper <= Lower || fields[2] != Path.GetFileName(fields[2]))
            throw new InvalidDataException("오디오 목록 형식이 올바르지 않습니다.");
        Files = Array.ConvertAll(ChannelIds, id => Path.Combine(directory, id + "_" + fields[2] + ".wav"));
        if (fields[8] != "strict" && fields[8] != "estimated_speed")
            throw new InvalidDataException("속도 판독 표시가 올바르지 않습니다.");
        EstimatedSpeed = fields[8] == "estimated_speed";
    }

    public string Range { get { return string.Format("{0} 이상 {1} 미만 km/h", Lower, Upper); } }
}

internal sealed class LookupAudioPlayer : Form
{
    private readonly List<LookupClip> clips;
    private readonly NumericUpDown speed = new NumericUpDown();
    private readonly Label status = new Label();
    private const uint PlayFlags = 0x00020003; // Filename, no system fallback, asynchronous.
    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool PlaySound(string path, IntPtr module, uint flags);

    private static List<LookupClip> ReadClips()
    {
        string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "clips");
        var result = new List<LookupClip>();
        int previousUpper = 0;
        foreach (string line in File.ReadAllLines(Path.Combine(directory, "clips.tsv")))
        {
            string[] fields = line.Split('\t');
            if (fields.Length != 9)
                throw new InvalidDataException("오디오 목록 형식이 올바르지 않습니다.");
            var clip = new LookupClip(fields, directory);
            if (clip.Lower < previousUpper || Array.Exists(clip.Files, path => !File.Exists(path)))
                throw new InvalidDataException("오디오 목록과 WAV 파일을 확인하세요.");
            result.Add(clip);
            previousUpper = clip.Upper;
        }
        if (result.Count == 0) throw new InvalidDataException("재생할 WAV가 없습니다.");
        return result;
    }

    private static LookupClip SelectClip(List<LookupClip> bank, decimal speedKmh)
    {
        return bank.Find(clip => clip.Lower <= speedKmh && speedKmh < clip.Upper);
    }

    private LookupAudioPlayer(List<LookupClip> bank)
    {
        clips = bank;
        Text = "속도별 진동 재생";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(640, 255);
        MinimumSize = new Size(656, 294);
        Font = new Font("Malgun Gothic", 10);
        BackColor = Color.FromArgb(242, 246, 250);
        ForeColor = Color.FromArgb(25, 43, 62);
        AutoScaleMode = AutoScaleMode.Dpi;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20, 14, 20, 14), RowCount = 4, ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var heading = new Label { Text = "속도별 진동 재생", Font = new Font(Font.FontFamily, 19, FontStyle.Bold), AutoSize = true };
        layout.Controls.Add(heading, 0, 0);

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
        var stop = new Button { Text = "정지", Width = 60, Height = 36 };
        stop.Click += delegate { StopPlayback(); };
        controls.Controls.Add(stop);
        layout.Controls.Add(controls, 0, 1);

        var channels = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 1, ColumnCount = 3, Margin = new Padding(0, 0, 0, 8) };
        string[] locations = { "핸들 왼쪽", "핸들 오른쪽", "시트 뒤" };
        for (int i = 0; i < locations.Length; i++)
        {
            int sensor = i;
            channels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / locations.Length));
            var channel = new TableLayoutPanel {
                Dock = DockStyle.Fill, BackColor = Color.White, RowCount = 2, ColumnCount = 1,
                Margin = new Padding(3, 0, 3, 0), Padding = new Padding(10, 6, 10, 6)
            };
            channel.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
            channel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            channel.Controls.Add(new Label { Text = locations[i], Font = new Font(Font, FontStyle.Bold), AutoSize = true }, 0, 0);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            var play = new Button { Text = "재생", Width = 57, Height = 31, BackColor = Color.FromArgb(21, 74, 115), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            var save = new Button { Text = "WAV 저장", Width = 88, Height = 31 };
            play.AccessibleName = locations[i] + " 재생";
            save.AccessibleName = locations[i] + " WAV 저장";
            play.Click += delegate { Perform(sensor, locations[sensor], true); };
            save.Click += delegate { Perform(sensor, locations[sensor], false); };
            actions.Controls.Add(play);
            actions.Controls.Add(save);
            channel.Controls.Add(actions, 0, 1);
            channels.Controls.Add(channel, i, 0);
        }
        layout.Controls.Add(channels, 0, 2);
        status.Dock = DockStyle.Fill;
        status.Padding = new Padding(4, 4, 0, 0);
        layout.Controls.Add(status, 0, 3);
        Controls.Add(layout);
        Shown += delegate { speed.Focus(); speed.Select(0, speed.Text.Length); };
        FormClosed += delegate { PlaySound(null, IntPtr.Zero, 0); };
    }

    private void StopPlayback()
    {
        try
        {
            PlaySound(null, IntPtr.Zero, 0);
            status.Text = "재생을 정지했습니다.";
        }
        catch (Exception error)
        {
            status.Text = error.Message;
        }
    }

    private void Perform(int sensor, string location, bool play)
    {
        try
        {
            decimal entered;
            if (!decimal.TryParse(speed.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out entered)
                || entered < 0 || entered > speed.Maximum)
            {
                status.Text = "0 이상의 속도를 숫자로 입력하세요.";
                return;
            }
            LookupClip clip = SelectClip(clips, entered);
            if (clip == null)
            {
                status.Text = "이 속도 구간에 재생할 실측 샘플이 없습니다.";
                return;
            }
            string path = clip.Files[sensor];
            string description = location + " · " + clip.Range + (clip.EstimatedSpeed ? " (추정)" : "");
            if (play)
            {
                if (!PlaySound(path, IntPtr.Zero, PlayFlags))
                    throw new InvalidOperationException("Windows에서 오디오 재생을 시작하지 못했습니다. 출력 장치를 확인하세요.");
                status.Text = description + " · 1초 재생";
                return;
            }
            using (var dialog = new SaveFileDialog())
            {
                dialog.Filter = "WAV 파일 (*.wav)|*.wav";
                dialog.FileName = Path.GetFileName(path);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (!string.Equals(Path.GetFullPath(dialog.FileName), path, StringComparison.OrdinalIgnoreCase))
                    File.Copy(path, dialog.FileName, true);
                status.Text = description + " · WAV 저장 완료";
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
            List<LookupClip> bank = ReadClips();
            if ((args.Length == 3 || args.Length == 4) && args[0] == "--export")
            {
                decimal value;
                if (!decimal.TryParse(args[1], NumberStyles.Number, CultureInfo.InvariantCulture, out value) || value < 0)
                    return 2;
                LookupClip clip = SelectClip(bank, value);
                if (clip == null) return 3;
                int sensor = args.Length == 4 ? Array.IndexOf(LookupClip.ChannelIds, args[3]) : 2;
                if (sensor < 0) return 2;
                File.Copy(clip.Files[sensor], args[2]);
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
