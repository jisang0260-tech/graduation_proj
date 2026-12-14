using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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
    private static readonly string[] Locations = { "핸들 왼쪽", "핸들 오른쪽", "시트 뒤" };
    private readonly List<LookupClip> clips;
    private readonly NumericUpDown speed = new NumericUpDown();
    private readonly Label status = new Label();
    private readonly Label f1Status = new Label();
    private readonly Label liveMetrics = new Label();
    private readonly ComboBox f1Sensor = new ComboBox();
    private readonly CheckBox noAudioCheck = new CheckBox();
    private readonly CheckBox clampCheck = new CheckBox();
    private readonly CheckBox recordCheck = new CheckBox();
    private readonly Button f1Toggle = new Button();
    private string recordedCsvPath;
    private readonly LiveWavePanel wavePanel = new LiveWavePanel();
    private readonly List<Button> manualPlayButtons = new List<Button>();
    private readonly Timer f1Timer = new Timer { Interval = 80 };
    private Process bridge;
    private ConcurrentQueue<string> bridgeMessages;
    private Stopwatch bridgeStopping;
    private string bridgeError;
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
        Text = "속도별 진동 재생 (FH5 실시간 변환 모니터)";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 500);
        MinimumSize = new Size(776, 540);
        Font = new Font("Malgun Gothic", 10);
        BackColor = Color.FromArgb(242, 246, 250);
        ForeColor = Color.FromArgb(25, 43, 62);
        AutoScaleMode = AutoScaleMode.Dpi;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20, 14, 20, 14), RowCount = 5, ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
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
        for (int i = 0; i < Locations.Length; i++)
        {
            int sensor = i;
            channels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / Locations.Length));
            var channel = new TableLayoutPanel {
                Dock = DockStyle.Fill, BackColor = Color.White, RowCount = 2, ColumnCount = 1,
                Margin = new Padding(3, 0, 3, 0), Padding = new Padding(10, 6, 10, 6)
            };
            channel.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
            channel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            channel.Controls.Add(new Label { Text = Locations[i], Font = new Font(Font, FontStyle.Bold), AutoSize = true }, 0, 0);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            var play = new Button { Text = "재생", Width = 57, Height = 31, BackColor = Color.FromArgb(21, 74, 115), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            var save = new Button { Text = "WAV 저장", Width = 88, Height = 31 };
            play.AccessibleName = Locations[i] + " 재생";
            save.AccessibleName = Locations[i] + " WAV 저장";
            play.Click += delegate { Perform(sensor, Locations[sensor], true); };
            save.Click += delegate { Perform(sensor, Locations[sensor], false); };
            manualPlayButtons.Add(play);
            actions.Controls.Add(play);
            actions.Controls.Add(save);
            channel.Controls.Add(actions, 0, 1);
            channels.Controls.Add(channel, i, 0);
        }
        layout.Controls.Add(channels, 0, 2);
        status.Dock = DockStyle.Fill;
        status.Padding = new Padding(4, 4, 0, 0);
        layout.Controls.Add(status, 0, 3);
        layout.Controls.Add(CreateF1Panel(), 0, 4);
        Controls.Add(layout);
        Shown += delegate { speed.Focus(); speed.Select(0, speed.Text.Length); };
        FormClosing += delegate { CloseBridge(); };
        FormClosed += delegate { PlaySound(null, IntPtr.Zero, 0); f1Timer.Dispose(); };
    }

    private Control CreateF1Panel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
            BackColor = Color.White, Padding = new Padding(8, 6, 8, 8), Margin = new Padding(3, 0, 3, 0) };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        controls.Controls.Add(new Label { Text = "FH5 UDP", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 9, 8, 0) });
        f1Sensor.DropDownStyle = ComboBoxStyle.DropDownList;
        f1Sensor.Items.AddRange(Locations);
        f1Sensor.SelectedIndex = 2;
        f1Sensor.Width = 128;
        f1Sensor.Margin = new Padding(0, 6, 6, 0);
        f1Sensor.AccessibleName = "FH5 재생 센서";
        f1Toggle.Text = "FH5 연결 시작";
        f1Toggle.Width = 114;
        f1Toggle.Height = 31;
        f1Toggle.Click += delegate {
            if (bridge == null) StartBridge();
            else RequestBridgeStop();
        };
        noAudioCheck.Text = "진동기 없음(파형만)";
        noAudioCheck.AutoSize = true;
        noAudioCheck.Checked = true;
        noAudioCheck.Margin = new Padding(8, 9, 4, 0);
        clampCheck.Text = "50km/h+ 유지";
        clampCheck.AutoSize = true;
        clampCheck.Checked = true;
        clampCheck.Margin = new Padding(4, 9, 4, 0);
        recordCheck.Text = "CSV+BIN 저장";
        recordCheck.AutoSize = true;
        recordCheck.Checked = true;
        recordCheck.Margin = new Padding(4, 9, 0, 0);
        controls.Controls.Add(f1Sensor);
        controls.Controls.Add(f1Toggle);
        controls.Controls.Add(noAudioCheck);
        controls.Controls.Add(clampCheck);
        controls.Controls.Add(recordCheck);

        f1Status.Dock = DockStyle.Fill;
        f1Status.Text = "Forza Horizon 5 Data Out (IP: 127.0.0.1, Port: 5300) 켜고 연결 시작을 누르세요.";
        f1Status.Margin = new Padding(3, 2, 0, 0);

        liveMetrics.Dock = DockStyle.Fill;
        liveMetrics.ForeColor = Color.FromArgb(21, 74, 115);
        liveMetrics.Text = "실시간 변환 대기 중 · RMS: - | Peak: - | 노면배율: - | SuspFL: - | Rumble: -";
        liveMetrics.Margin = new Padding(3, 0, 0, 0);

        wavePanel.Dock = DockStyle.Fill;
        wavePanel.Margin = new Padding(3, 4, 3, 0);

        panel.Controls.Add(controls, 0, 0);
        panel.Controls.Add(f1Status, 0, 1);
        panel.Controls.Add(liveMetrics, 0, 2);
        panel.Controls.Add(wavePanel, 0, 3);
        f1Timer.Tick += delegate { RefreshBridge(); };
        return panel;
    }

    private void StartBridge()
    {
        string directory = AppDomain.CurrentDomain.BaseDirectory;
        string executable = Path.Combine(directory, "SpeedHapticsBridge.exe");
        if (!File.Exists(executable))
        {
            f1Status.Text = "FH5 연결 파일 SpeedHapticsBridge.exe를 찾을 수 없습니다.";
            return;
        }

        string bridgeArgs = "--clips \"" + Path.Combine(directory, "clips") + "\" --sensor " + LookupClip.ChannelIds[f1Sensor.SelectedIndex];
        if (noAudioCheck.Checked) bridgeArgs += " --no-audio";
        if (clampCheck.Checked) bridgeArgs += " --clamp";
        if (recordCheck.Checked) bridgeArgs += " --record-dir \"" + Path.Combine(directory, "captures") + "\"";
        recordedCsvPath = null;

        var messages = new ConcurrentQueue<string>();
        var child = new Process {
            StartInfo = new ProcessStartInfo {
                FileName = executable,
                Arguments = bridgeArgs,
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };
        child.OutputDataReceived += delegate(object sender, DataReceivedEventArgs args) {
            if (args.Data != null) messages.Enqueue(args.Data);
        };
        child.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs args) {
            if (!string.IsNullOrWhiteSpace(args.Data)) messages.Enqueue("ERROR " + args.Data);
        };
        try
        {
            PlaySound(null, IntPtr.Zero, 0);
            child.Start();
            bridge = child;
            bridgeMessages = messages;
            bridgeError = null;
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
            f1Toggle.Text = "FH5 연결 종료";
            f1Sensor.Enabled = false;
            noAudioCheck.Enabled = false;
            clampCheck.Enabled = false;
            recordCheck.Enabled = false;
            SetManualPlaybackEnabled(false);
            wavePanel.Clear();
            f1Status.Text = "FH5 UDP 연결을 시작하는 중입니다.";
            f1Timer.Start();
        }
        catch (Exception error)
        {
            if (bridge == child) CloseBridge();
            else child.Dispose();
            f1Status.Text = "FH5 연결 실패 · " + error.Message;
        }
    }

    private void SetManualPlaybackEnabled(bool enabled)
    {
        foreach (Button button in manualPlayButtons) button.Enabled = enabled;
    }

    private void RequestBridgeStop()
    {
        if (bridgeStopping != null) return;
        bridgeStopping = Stopwatch.StartNew();
        f1Toggle.Enabled = false;
        f1Status.Text = "FH5 연결을 종료하는 중입니다.";
        try
        {
            if (!bridge.HasExited)
            {
                bridge.StandardInput.WriteLine("stop");
                bridge.StandardInput.Close();
            }
        }
        catch (IOException) { }
        catch (InvalidOperationException) { }
    }

    private void RefreshBridge()
    {
        if (bridge == null) return;
        bool exited = bridge.HasExited;
        if (exited) bridge.WaitForExit(); // Drain redirected output from the exited process.
        string message;
        while (bridgeMessages.TryDequeue(out message))
        {
            if (message.StartsWith("ERROR ", StringComparison.Ordinal)) bridgeError = message.Substring(6);
            if (bridgeStopping == null) ShowBridgeMessage(message);
        }
        if (exited)
        {
            bool requested = bridgeStopping != null;
            int exitCode = bridge.ExitCode;
            FinishBridge();
            string savedNote = recordedCsvPath != null ? " · 저장: captures\\" + Path.GetFileName(recordedCsvPath) : "";
            f1Status.Text = requested ? "FH5 연결을 종료했습니다." + savedNote :
                "FH5 연결이 종료됐습니다." + savedNote + (bridgeError != null ? " · " + bridgeError : exitCode == 0 ? "" : " · 오류 코드 " + exitCode);
        }
        else if (bridgeStopping != null && bridgeStopping.ElapsedMilliseconds > 800)
        {
            try { bridge.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception error) { f1Status.Text = error.Message; }
        }
    }

    private void ShowBridgeMessage(string message)
    {
        if (message.StartsWith("RECORDING ", StringComparison.Ordinal))
        {
            recordedCsvPath = message.Substring(10).Trim();
        }
        else if (message.StartsWith("READY", StringComparison.Ordinal) || message == "WAIT")
        {
            f1Status.Text = "FH5 텔레메트리 대기 중 (127.0.0.1:5300 · 주행 시작 시 실시간 변환)";
            liveMetrics.Text = "실시간 변환 대기 중 · RMS: 0.0000 | Peak: 0.0000 | 노면배율: -";
            wavePanel.PushZero();
        }
        else if (message.StartsWith("LIVE ", StringComparison.Ordinal))
        {
            string[] parts = message.Split(' ');
            if (parts.Length >= 10)
            {
                string spd = parts[1];
                string bin = parts[2];
                string rms = parts[3];
                string peak = parts[4];
                string sGain = parts[5];
                string susp = parts[6];
                string rumble = parts[7];
                string cnt = parts[8];
                f1Status.Text = bin == "RANGE"
                    ? "FH5 수신 중 · " + spd + " km/h · 재생 범위 밖 · 패킷 " + cnt + "개"
                    : "FH5 실시간 변환 중 · " + spd + " km/h (" + bin + " 구간) · 패킷 " + cnt + "개";
                liveMetrics.Text = "변환 RMS: " + rms + " | Peak: " + peak + " | 노면배율: " + sGain + "x | SuspFL: " + susp + "m | Rumble: " + rumble;
                wavePanel.PushSamples(parts[9]);
            }
        }
        else if (message.StartsWith("SPEED ", StringComparison.Ordinal))
            f1Status.Text = "FH5 수신 중 · " + message.Substring(6) + " km/h";
        else if (message.StartsWith("RANGE ", StringComparison.Ordinal))
            f1Status.Text = "FH5 수신 중 · " + message.Substring(6) + " km/h · 재생 범위 밖";
        else if (message.StartsWith("ERROR ", StringComparison.Ordinal))
            f1Status.Text = "FH5 연결 오류 · " + message.Substring(6);
    }

    private void FinishBridge()
    {
        f1Timer.Stop();
        bridge.Dispose();
        bridge = null;
        bridgeMessages = null;
        bridgeStopping = null;
        f1Toggle.Text = "FH5 연결 시작";
        f1Toggle.Enabled = true;
        f1Sensor.Enabled = true;
        noAudioCheck.Enabled = true;
        clampCheck.Enabled = true;
        recordCheck.Enabled = true;
        SetManualPlaybackEnabled(true);
    }

    private void CloseBridge()
    {
        if (bridge == null) return;
        RequestBridgeStop();
        try
        {
            if (!bridge.WaitForExit(800)) bridge.Kill();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception error) { f1Status.Text = error.Message; }
        finally { FinishBridge(); }
    }

    private void StopPlayback()
    {
        try
        {
            if (bridge != null)
            {
                RequestBridgeStop();
                return;
            }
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

internal sealed class LiveWavePanel : Panel
{
    private const int Capacity = 256;
    private readonly float[] ring = new float[Capacity];
    private int writeIndex = 0;

    public LiveWavePanel()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(18, 26, 36);
    }

    public void Clear()
    {
        Array.Clear(ring, 0, ring.Length);
        writeIndex = 0;
        Invalidate();
    }

    public void PushZero()
    {
        for (int i = 0; i < 16; i++)
        {
            ring[writeIndex] = 0f;
            writeIndex = (writeIndex + 1) % Capacity;
        }
        Invalidate();
    }

    public void PushSamples(string csv)
    {
        string[] tokens = csv.Split(',');
        for (int i = 0; i < tokens.Length; i++)
        {
            short v;
            if (short.TryParse(tokens[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
            {
                ring[writeIndex] = v / (0.25f * 32767f);
                writeIndex = (writeIndex + 1) % Capacity;
            }
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        int w = ClientSize.Width;
        int h = ClientSize.Height;
        if (w < 4 || h < 4) return;
        float mid = h * 0.5f;

        using (var grid = new Pen(Color.FromArgb(45, 62, 80), 1))
        {
            g.DrawLine(grid, 0, mid, w, mid);
            g.DrawLine(grid, 0, h * 0.25f, w, h * 0.25f);
            g.DrawLine(grid, 0, h * 0.75f, w, h * 0.75f);
        }

        var pts = new PointF[Capacity];
        for (int i = 0; i < Capacity; i++)
        {
            int idx = (writeIndex + i) % Capacity;
            float val = Math.Max(-1f, Math.Min(1f, ring[idx]));
            pts[i] = new PointF((float)i * (w - 1) / (Capacity - 1), mid - val * (h * 0.44f));
        }

        using (var wavePen = new Pen(Color.FromArgb(64, 224, 160), 1.8f))
            g.DrawLines(wavePen, pts);

        using (var brush = new SolidBrush(Color.FromArgb(160, 185, 205)))
            g.DrawString("실시간 변환 햅틱 파형 (48 kHz 출력 미리보기, ±0.25 Peak)", Font, brush, 6, 4);
    }
}
