using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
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

internal sealed class DeviceChoice
{
    public readonly int Id; // -1 = disabled
    public readonly string Label;

    public DeviceChoice(int id, string label)
    {
        Id = id;
        Label = label;
    }

    public override string ToString() { return Label; }
}

internal sealed class LookupAudioPlayer : Form
{
    private static readonly string[] Locations = { "핸들 왼쪽", "핸들 오른쪽", "시트 뒤" };
    private readonly List<LookupClip> clips;
    private readonly NumericUpDown speed = new NumericUpDown();
    private readonly Label status = new Label();
    private readonly Label f1Status = new Label();
    private readonly Label liveMetrics = new Label();
    private readonly ComboBox modeCombo = new ComboBox();
    private readonly ComboBox handleDeviceCombo = new ComboBox();
    private readonly ComboBox seatDeviceCombo = new ComboBox();
    private readonly NumericUpDown handleGainBox = new NumericUpDown();
    private readonly NumericUpDown seatGainBox = new NumericUpDown();
    private readonly Button handleTestBtn = new Button();
    private readonly Button seatTestBtn = new Button();
    private readonly Button refreshDevicesBtn = new Button();
    private readonly Button pauseScopeBtn = new Button();
    private readonly CheckBox noAudioCheck = new CheckBox();
    private readonly CheckBox clampCheck = new CheckBox();
    private readonly CheckBox recordCheck = new CheckBox();
    private readonly Button f1Toggle = new Button();
    private string recordedCsvPath;
    private readonly LiveWavePanel wavePanel = new LiveWavePanel();
    private readonly List<Button> manualPlayButtons = new List<Button>();
    private readonly System.Windows.Forms.Timer f1Timer = new System.Windows.Forms.Timer { Interval = 80 };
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
            if (string.IsNullOrWhiteSpace(line)) continue;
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
        Text = "속도별 진동 재생 (FH5 실시간 2+1 햅틱 출력)";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(920, 720);
        MinimumSize = new Size(920, 720);
        Font = new Font("Malgun Gothic", 9.5f);
        BackColor = Color.FromArgb(242, 246, 250);
        ForeColor = Color.FromArgb(25, 43, 62);
        AutoScaleMode = AutoScaleMode.Dpi;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18, 12, 18, 12), RowCount = 5, ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var heading = new Label { Text = "속도별 진동 재생", Font = new Font(Font.FontFamily, 18, FontStyle.Bold), AutoSize = true };
        layout.Controls.Add(heading, 0, 0);

        var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        controls.Controls.Add(new Label { Text = "속도", AutoSize = true, Margin = new Padding(3, 10, 4, 0) });
        speed.Width = 86;
        speed.Maximum = 999;
        speed.DecimalPlaces = 2;
        speed.Value = 32;
        speed.Margin = new Padding(4, 6, 4, 0);
        speed.AccessibleName = "속도 km/h";
        controls.Controls.Add(speed);
        controls.Controls.Add(new Label { Text = "km/h", AutoSize = true, Margin = new Padding(3, 10, 12, 0) });
        var stop = new Button { Text = "정지", Width = 60, Height = 32 };
        stop.Click += delegate { StopPlayback(); };
        controls.Controls.Add(stop);
        layout.Controls.Add(controls, 0, 1);

        var channels = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 1, ColumnCount = 3, Margin = new Padding(0, 0, 0, 6) };
        for (int i = 0; i < Locations.Length; i++)
        {
            int sensor = i;
            channels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / Locations.Length));
            var channel = new TableLayoutPanel {
                Dock = DockStyle.Fill, BackColor = Color.White, RowCount = 2, ColumnCount = 1,
                Margin = new Padding(3, 0, 3, 0), Padding = new Padding(10, 6, 10, 6)
            };
            channel.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            channel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            channel.Controls.Add(new Label { Text = Locations[i], Font = new Font(Font, FontStyle.Bold), AutoSize = true }, 0, 0);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            var play = new Button { Text = "재생", Width = 57, Height = 30, BackColor = Color.FromArgb(21, 74, 115), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            var save = new Button { Text = "WAV 저장", Width = 88, Height = 30 };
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
        Shown += delegate { RefreshDevices(); speed.Focus(); speed.Select(0, speed.Text.Length); };
        FormClosing += delegate { CloseBridge(); };
        FormClosed += delegate { PlaySound(null, IntPtr.Zero, 0); f1Timer.Dispose(); };
    }

    private Control CreateF1Panel()
    {
        var panel = new TableLayoutPanel {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6,
            BackColor = Color.White, Padding = new Padding(10, 8, 10, 8), Margin = new Padding(3, 0, 3, 0)
        };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Row 0: Mode + Start/Stop + Checkboxes
        var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        controls.Controls.Add(new Label { Text = "FH5 UDP", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(2, 8, 6, 0) });
        modeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        modeCombo.Items.AddRange(new object[] {
            "2+1 동시 출력 (핸들 L/R + 시트)",
            "단일: 핸들 왼쪽",
            "단일: 핸들 오른쪽",
            "단일: 시트 뒤"
        });
        modeCombo.SelectedIndex = 0;
        modeCombo.Width = 228;
        modeCombo.Margin = new Padding(0, 4, 8, 0);
        f1Toggle.Text = "FH5 연결 시작";
        f1Toggle.Width = 114;
        f1Toggle.Height = 30;
        f1Toggle.BackColor = Color.FromArgb(21, 74, 115);
        f1Toggle.ForeColor = Color.White;
        f1Toggle.FlatStyle = FlatStyle.Flat;
        f1Toggle.Click += delegate {
            if (bridge == null) StartBridge();
            else RequestBridgeStop();
        };
        noAudioCheck.Text = "진동기 없음(파형만)";
        noAudioCheck.AutoSize = true;
        noAudioCheck.Checked = false;
        noAudioCheck.Margin = new Padding(10, 8, 4, 0);
        clampCheck.Text = "65km/h+ ISO 8608 확장";
        clampCheck.AutoSize = true;
        clampCheck.Checked = true;
        clampCheck.Margin = new Padding(4, 8, 4, 0);
        recordCheck.Text = "CSV+BIN 저장";
        recordCheck.AutoSize = true;
        recordCheck.Checked = true;
        recordCheck.Margin = new Padding(4, 8, 0, 0);
        controls.Controls.Add(modeCombo);
        controls.Controls.Add(f1Toggle);
        controls.Controls.Add(noAudioCheck);
        controls.Controls.Add(clampCheck);
        controls.Controls.Add(recordCheck);

        // Row 1: Handle L/R device + gain + L/R test + Refresh
        var handleRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        handleRow.Controls.Add(new Label { Text = "핸들 L/R 장치", Width = 96, Margin = new Padding(2, 8, 4, 0) });
        handleDeviceCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        handleDeviceCombo.Width = 340;
        handleDeviceCombo.Margin = new Padding(0, 4, 8, 0);
        handleRow.Controls.Add(handleDeviceCombo);
        handleRow.Controls.Add(new Label { Text = "게인", AutoSize = true, Margin = new Padding(0, 8, 4, 0) });
        ConfigureGainBox(handleGainBox, 0.80m);
        handleRow.Controls.Add(handleGainBox);
        handleTestBtn.Text = "L/R 테스트";
        handleTestBtn.Width = 90;
        handleTestBtn.Height = 28;
        handleTestBtn.Margin = new Padding(8, 3, 6, 0);
        handleTestBtn.Click += delegate { RunTestClip(handleDeviceCombo, "handle", (double)handleGainBox.Value); };
        handleRow.Controls.Add(handleTestBtn);
        refreshDevicesBtn.Text = "장치 새로고침";
        refreshDevicesBtn.Width = 104;
        refreshDevicesBtn.Height = 28;
        refreshDevicesBtn.Margin = new Padding(4, 3, 0, 0);
        refreshDevicesBtn.Click += delegate { RefreshDevices(); };
        handleRow.Controls.Add(refreshDevicesBtn);

        // Row 2: Seat device + gain + Seat test
        var seatRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        seatRow.Controls.Add(new Label { Text = "시트 뒤 장치", Width = 96, Margin = new Padding(2, 8, 4, 0) });
        seatDeviceCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        seatDeviceCombo.Width = 340;
        seatDeviceCombo.Margin = new Padding(0, 4, 8, 0);
        seatRow.Controls.Add(seatDeviceCombo);
        seatRow.Controls.Add(new Label { Text = "게인", AutoSize = true, Margin = new Padding(0, 8, 4, 0) });
        ConfigureGainBox(seatGainBox, 1.00m);
        seatRow.Controls.Add(seatGainBox);
        seatTestBtn.Text = "시트 테스트";
        seatTestBtn.Width = 90;
        seatTestBtn.Height = 28;
        seatTestBtn.Margin = new Padding(8, 3, 6, 0);
        seatTestBtn.Click += delegate { RunTestClip(seatDeviceCombo, "seat", (double)seatGainBox.Value); };
        seatRow.Controls.Add(seatTestBtn);
        pauseScopeBtn.Text = "파형 일시정지";
        pauseScopeBtn.Width = 104;
        pauseScopeBtn.Height = 28;
        pauseScopeBtn.Margin = new Padding(4, 3, 0, 0);
        pauseScopeBtn.Click += delegate {
            wavePanel.Paused = !wavePanel.Paused;
            pauseScopeBtn.Text = wavePanel.Paused ? "파형 재개" : "파형 일시정지";
        };
        seatRow.Controls.Add(pauseScopeBtn);

        f1Status.Dock = DockStyle.Fill;
        f1Status.Text = "Forza Horizon 5 Data Out (IP: 127.0.0.1, Port: 5300) 켜고 연결 시작을 누르세요.";
        f1Status.Margin = new Padding(2, 2, 0, 0);

        liveMetrics.Dock = DockStyle.Fill;
        liveMetrics.ForeColor = Color.FromArgb(21, 74, 115);
        liveMetrics.Text = "실시간 출력 대기 중 · 핸들L: - | 핸들R: - | 시트: - | 배율: - | SuspFL: - | Rumble: -";
        liveMetrics.Margin = new Padding(2, 0, 0, 0);

        wavePanel.Dock = DockStyle.Fill;
        wavePanel.Margin = new Padding(2, 4, 2, 0);

        panel.Controls.Add(controls, 0, 0);
        panel.Controls.Add(handleRow, 0, 1);
        panel.Controls.Add(seatRow, 0, 2);
        panel.Controls.Add(f1Status, 0, 3);
        panel.Controls.Add(liveMetrics, 0, 4);
        panel.Controls.Add(wavePanel, 0, 5);
        f1Timer.Tick += delegate { RefreshBridge(); };
        return panel;
    }

    private static void ConfigureGainBox(NumericUpDown box, decimal initial)
    {
        box.Width = 64;
        box.DecimalPlaces = 2;
        box.Increment = 0.10m;
        box.Minimum = 0.10m;
        box.Maximum = 2.00m;
        box.Value = initial;
        box.Margin = new Padding(0, 4, 0, 0);
    }

    private void RefreshDevices()
    {
        string executable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SpeedHapticsBridge.exe");
        var devices = new List<DeviceChoice>();
        if (File.Exists(executable))
        {
            try
            {
                var proc = Process.Start(new ProcessStartInfo {
                    FileName = executable,
                    Arguments = "--list-devices",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.UTF8
                });
                string output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(2000);
                foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!line.StartsWith("DEV ", StringComparison.Ordinal)) continue;
                    string[] parts = line.Substring(4).Split('\t');
                    if (parts.Length >= 3)
                    {
                        int id;
                        if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                            devices.Add(new DeviceChoice(id, string.Format("[{0}] {1} ({2}ch)", id, parts[2], parts[1])));
                    }
                }
            }
            catch (Exception error)
            {
                f1Status.Text = "오디오 장치 조회 실패: " + error.Message;
            }
        }

        handleDeviceCombo.Items.Clear();
        seatDeviceCombo.Items.Clear();
        handleDeviceCombo.Items.Add(new DeviceChoice(-1, "(사용 안 함)"));
        seatDeviceCombo.Items.Add(new DeviceChoice(-1, "(사용 안 함)"));
        foreach (DeviceChoice d in devices)
        {
            handleDeviceCombo.Items.Add(d);
            seatDeviceCombo.Items.Add(d);
        }

        int handleIdx = FindPreferredDeviceIndex(handleDeviceCombo, new[] { "headphone", "헤드폰" }, -1);
        if (handleIdx < 0 && devices.Count > 0) handleIdx = 1;
        handleDeviceCombo.SelectedIndex = handleIdx >= 0 ? handleIdx : 0;

        int chosenHandleId = ((DeviceChoice)handleDeviceCombo.SelectedItem).Id;
        int seatIdx = FindPreferredDeviceIndex(seatDeviceCombo, new[] { "스피커", "speaker" }, chosenHandleId);
        if (seatIdx < 0)
        {
            for (int i = 1; i < seatDeviceCombo.Items.Count; i++)
            {
                if (((DeviceChoice)seatDeviceCombo.Items[i]).Id != chosenHandleId) { seatIdx = i; break; }
            }
        }
        if (seatIdx < 0 && devices.Count > 0) seatIdx = 1;
        seatDeviceCombo.SelectedIndex = seatIdx >= 0 ? seatIdx : 0;
    }

    private static int FindPreferredDeviceIndex(ComboBox combo, string[] keywords, int avoidId)
    {
        for (int i = 1; i < combo.Items.Count; i++)
        {
            DeviceChoice item = (DeviceChoice)combo.Items[i];
            if (item.Id == avoidId) continue;
            string lower = item.Label.ToLowerInvariant();
            foreach (string kw in keywords)
            {
                if (lower.Contains(kw)) return i;
            }
        }
        return -1;
    }

    private void RunTestClip(ComboBox combo, string kind, double gain)
    {
        if (bridge != null) return;
        DeviceChoice choice = combo.SelectedItem as DeviceChoice;
        if (choice == null || choice.Id < 0)
        {
            f1Status.Text = "테스트할 출력 장치를 먼저 선택하세요.";
            return;
        }
        string directory = AppDomain.CurrentDomain.BaseDirectory;
        string executable = Path.Combine(directory, "SpeedHapticsBridge.exe");
        if (!File.Exists(executable)) return;

        handleTestBtn.Enabled = false;
        seatTestBtn.Enabled = false;
        f1Status.Text = string.Format(CultureInfo.InvariantCulture, "{0} 테스트 출력 중 ({1})...", kind == "handle" ? "핸들 L→R" : "시트 뒤", choice.Label);
        string args = string.Format(
            CultureInfo.InvariantCulture,
            "--clips \"{0}\" --test-device {1} --test-kind {2} --gain {3:0.00}",
            Path.Combine(directory, "clips"), choice.Id, kind, gain);

        ThreadPool.QueueUserWorkItem(delegate
        {
            string msg;
            try
            {
                var proc = Process.Start(new ProcessStartInfo {
                    FileName = executable,
                    Arguments = args,
                    WorkingDirectory = directory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.UTF8
                });
                string outText = proc.StandardOutput.ReadToEnd().Trim();
                proc.WaitForExit(4000);
                msg = proc.ExitCode == 0
                    ? (kind == "handle" ? "핸들 L→R 테스트 완료 (왼쪽 0.5초 → 오른쪽 0.5초)" : "시트 뒤 테스트 완료 (1.0초)")
                    : "테스트 실패 · " + outText;
            }
            catch (Exception error)
            {
                msg = "테스트 오류 · " + error.Message;
            }
            try
            {
                BeginInvoke(new Action(delegate {
                    if (bridge == null) { handleTestBtn.Enabled = true; seatTestBtn.Enabled = true; }
                    f1Status.Text = msg;
                }));
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        });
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

        DeviceChoice hDev = handleDeviceCombo.SelectedItem as DeviceChoice;
        DeviceChoice sDev = seatDeviceCombo.SelectedItem as DeviceChoice;
        int hId = hDev != null ? hDev.Id : -1;
        int sId = sDev != null ? sDev.Id : -1;

        if (!noAudioCheck.Checked && modeCombo.SelectedIndex == 0 && hId < 0 && sId < 0)
        {
            f1Status.Text = "핸들 또는 시트 출력 장치를 최소 1개 선택하세요 (또는 파형만 체크).";
            return;
        }

        var argSb = new StringBuilder();
        argSb.Append("--clips \"").Append(Path.Combine(directory, "clips")).Append("\"");
        if (modeCombo.SelectedIndex == 0)
        {
            argSb.AppendFormat(
                CultureInfo.InvariantCulture,
                " --mode dual --handle-device {0} --seat-device {1} --handle-gain {2:0.00} --seat-gain {3:0.00}",
                hId, sId, (double)handleGainBox.Value, (double)seatGainBox.Value);
        }
        else
        {
            string sensorId = LookupClip.ChannelIds[modeCombo.SelectedIndex - 1];
            argSb.Append(" --mode single --sensor ").Append(sensorId);
            argSb.AppendFormat(CultureInfo.InvariantCulture, " --handle-device {0} --seat-device {1}", hId, sId);
        }
        if (noAudioCheck.Checked) argSb.Append(" --no-audio");
        if (clampCheck.Checked) argSb.Append(" --clamp");
        if (recordCheck.Checked) argSb.Append(" --record-dir \"").Append(Path.Combine(directory, "captures")).Append("\"");
        recordedCsvPath = null;

        var messages = new ConcurrentQueue<string>();
        var child = new Process {
            StartInfo = new ProcessStartInfo {
                FileName = executable,
                Arguments = argSb.ToString(),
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
            SetBridgeControlsEnabled(false);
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

    private void SetBridgeControlsEnabled(bool enabled)
    {
        modeCombo.Enabled = enabled;
        handleDeviceCombo.Enabled = enabled;
        seatDeviceCombo.Enabled = enabled;
        handleGainBox.Enabled = enabled;
        seatGainBox.Enabled = enabled;
        handleTestBtn.Enabled = enabled;
        seatTestBtn.Enabled = enabled;
        refreshDevicesBtn.Enabled = enabled;
        noAudioCheck.Enabled = enabled;
        clampCheck.Enabled = enabled;
        recordCheck.Enabled = enabled;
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
        if (exited) bridge.WaitForExit();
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
            f1Status.Text = "FH5 텔레메트리 대기 중 (127.0.0.1:5300 · 주행 시작 시 실시간 2+1 진동 출력)";
            liveMetrics.Text = "실시간 출력 대기 중 · 핸들L: 0.000 | 핸들R: 0.000 | 시트: 0.000 | 배율: -";
            wavePanel.PushZero();
        }
        else if (message.StartsWith("LIVE21 ", StringComparison.Ordinal))
        {
            string[] parts = message.Split(' ');
            if (parts.Length >= 14)
            {
                string spd = parts[1];
                string bin = parts[2];
                string hlPeak = parts.Length >= 18 ? parts[14] : "-";
                string stPeak = parts.Length >= 18 ? parts[15] : "-";
                string hlHz = parts.Length >= 18 ? parts[16] : "-";
                string stHz = parts.Length >= 18 ? parts[17] : "-";
                f1Status.Text = bin == "RANGE"
                    ? "FH5 수신 중 · " + spd + " km/h · 재생 범위 밖 · 패킷 " + parts[11] + "개"
                    : "FH5 실시간 2+1 출력 중 · " + spd + " km/h (" + bin + " 구간) · 패킷 " + parts[11] + "개";
                liveMetrics.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "핸들L RMS {0} / Peak {8} ({10} Hz, {3}x) | 시트 RMS {2} / Peak {9} ({11} Hz, {5}x) | SuspFL {6} m",
                    parts[3], parts[4], parts[5], parts[6], parts[7], parts[8], parts[9], parts[10],
                    hlPeak, stPeak, hlHz, stHz);
                wavePanel.UpdateHud(spd, bin, parts[3], hlPeak, hlHz, parts[6], parts[5], stPeak, stHz, parts[8]);
                wavePanel.PushDualSamples(parts[12], parts[13]);
            }
        }
        else if (message.StartsWith("SPEC21 ", StringComparison.Ordinal))
        {
            string[] parts = message.Split(' ');
            if (parts.Length >= 3)
                wavePanel.PushSpectrogram(parts[1], parts[2]);
        }
        else if (message.StartsWith("SPEC1 ", StringComparison.Ordinal))
        {
            string[] parts = message.Split(' ');
            if (parts.Length >= 2)
                wavePanel.PushSpectrogram(parts[1], null);
        }
        else if (message.StartsWith("LIVE ", StringComparison.Ordinal))
        {
            string[] parts = message.Split(' ');
            if (parts.Length >= 10)
            {
                string spd = parts[1];
                string bin = parts[2];
                string pkHz = parts.Length >= 11 ? parts[10] : "-";
                f1Status.Text = bin == "RANGE"
                    ? "FH5 수신 중 · " + spd + " km/h · 재생 범위 밖 · 패킷 " + parts[8] + "개"
                    : "FH5 실시간 출력 중 · " + spd + " km/h (" + bin + " 구간) · 패킷 " + parts[8] + "개";
                liveMetrics.Text = "변환 RMS: " + parts[3] + " FS | Peak: " + parts[4] + " FS | 피크주파수: " + pkHz + " Hz | 총배율: " + parts[5] + "x";
                wavePanel.UpdateHud(spd, bin, parts[3], parts[4], pkHz, parts[5], "0.0000", "0.000", "0.0", "-");
            }
        }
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
        SetBridgeControlsEnabled(true);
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
    private const int Cols = 160;   // 160 columns @ 10 Hz = 16.0 seconds scrolling history
    private const int Bins = 65;    // 0 .. 300 Hz (4.6875 Hz/bin)
    private const float MaxHz = 300f;
    private readonly byte[,] specA = new byte[Cols, Bins];
    private readonly byte[,] specB = new byte[Cols, Bins];
    private readonly Bitmap bmpA = new Bitmap(Cols, Bins);
    private readonly Bitmap bmpB = new Bitmap(Cols, Bins);
    private static readonly Color[] Palette = BuildPalette();
    private int writeCol = 0;
    public bool Paused = false;

    private string hudSpeed = "0", hudBin = "-";
    private string hudHlRms = "0.0000", hudHlPeak = "0.000", hudHlHz = "0.0", hudHlMult = "1.00";
    private string hudStRms = "0.0000", hudStPeak = "0.000", hudStHz = "0.0", hudStMult = "1.00";

    private static Color[] BuildPalette()
    {
        // 100-step perceptually vivid spectrogram palette (-65 dB dark navy -> blue -> cyan -> yellow -> red)
        Color[] stops = {
            Color.FromArgb(10, 14, 28),
            Color.FromArgb(24, 52, 130),
            Color.FromArgb(14, 150, 215),
            Color.FromArgb(64, 224, 145),
            Color.FromArgb(250, 224, 65),
            Color.FromArgb(235, 58, 46)
        };
        var pal = new Color[100];
        for (int i = 0; i < 100; i++)
        {
            double t = i / 99.0 * (stops.Length - 1);
            int idx = Math.Min(stops.Length - 2, (int)t);
            double f = t - idx;
            Color c0 = stops[idx], c1 = stops[idx + 1];
            pal[i] = Color.FromArgb(
                (int)Math.Round(c0.R + (c1.R - c0.R) * f),
                (int)Math.Round(c0.G + (c1.G - c0.G) * f),
                (int)Math.Round(c0.B + (c1.B - c0.B) * f));
        }
        return pal;
    }

    public LiveWavePanel()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(14, 20, 30);
        Clear();
    }

    public void Clear()
    {
        Array.Clear(specA, 0, specA.Length);
        Array.Clear(specB, 0, specB.Length);
        writeCol = 0;
        RefreshBitmaps();
        Invalidate();
    }

    public void UpdateHud(string spd, string bin, string hlRms, string hlPeak, string hlHz, string hlMult,
        string stRms, string stPeak, string stHz, string stMult)
    {
        if (Paused) return;
        hudSpeed = spd; hudBin = bin;
        hudHlRms = hlRms; hudHlPeak = hlPeak; hudHlHz = hlHz; hudHlMult = hlMult;
        hudStRms = stRms; hudStPeak = stPeak; hudStHz = stHz; hudStMult = stMult;
    }

    public void PushZero()
    {
        if (Paused) return;
        for (int b = 0; b < Bins; b++)
        {
            specA[writeCol, b] = 0;
            specB[writeCol, b] = 0;
        }
        writeCol = (writeCol + 1) % Cols;
        RefreshBitmaps();
        Invalidate();
    }

    public void PushSamples(string csv) { }
    public void PushDualSamples(string csvHandle, string csvSeat) { }

    public void PushSpectrogram(string csvA, string csvB)
    {
        if (Paused) return;
        string[] tokA = !string.IsNullOrEmpty(csvA) ? csvA.Split(',') : null;
        string[] tokB = !string.IsNullOrEmpty(csvB) ? csvB.Split(',') : null;
        for (int b = 0; b < Bins; b++)
        {
            int vA = 0, vB = 0;
            if (tokA != null && b < tokA.Length) int.TryParse(tokA[b], NumberStyles.Integer, CultureInfo.InvariantCulture, out vA);
            if (tokB != null && b < tokB.Length) int.TryParse(tokB[b], NumberStyles.Integer, CultureInfo.InvariantCulture, out vB);
            specA[writeCol, b] = (byte)Math.Max(0, Math.Min(99, vA));
            specB[writeCol, b] = (byte)Math.Max(0, Math.Min(99, vB));
        }
        writeCol = (writeCol + 1) % Cols;
        RefreshBitmaps();
        Invalidate();
    }

    private void RefreshBitmaps()
    {
        for (int x = 0; x < Cols; x++)
        {
            int srcCol = (writeCol + x) % Cols;
            for (int b = 0; b < Bins; b++)
            {
                int y = (Bins - 1) - b; // 0 Hz at bottom, 300 Hz at top
                bmpA.SetPixel(x, y, Palette[specA[srcCol, b]]);
                bmpB.SetPixel(x, y, Palette[specB[srcCol, b]]);
            }
        }
    }

    private void DrawSpecLane(Graphics g, Rectangle plot, Bitmap bmp, string title,
        string peakText, float refCutHz, Color accentColor, bool drawXAxis)
    {
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        g.DrawImage(bmp, plot);

        using (var border = new Pen(Color.FromArgb(72, 96, 124), 1))
            g.DrawRectangle(border, plot);

        using (var axisFont = new Font("Malgun Gothic", 7.8f))
        using (var titleFont = new Font("Malgun Gothic", 8.2f, FontStyle.Bold))
        using (var labelBrush = new SolidBrush(Color.FromArgb(182, 204, 224)))
        using (var gridPen = new Pen(Color.FromArgb(85, 255, 255, 255), 1))
        using (var cutPen = new Pen(Color.FromArgb(215, 255, 255, 255), 1.2f))
        {
            gridPen.DashStyle = System.Drawing.Drawing2D.DashStyle.Dot;
            cutPen.DashStyle = System.Drawing.Drawing2D.DashStyle.Dash;

            // Y-axis ticks: 0, 50, 100, 150, 200, 250, 300 Hz
            int[] yHz = { 0, 50, 100, 150, 200, 250, 300 };
            foreach (int hz in yHz)
            {
                float y = plot.Bottom - (hz / MaxHz) * plot.Height;
                if (hz > 0 && hz < 300)
                    g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                string lbl = hz + " Hz";
                g.DrawString(lbl, axisFont, labelBrush, 4, y - 7);
            }

            // LPF reference cutoff line (100 Hz handle / 80 Hz seat)
            float cutY = plot.Bottom - (refCutHz / MaxHz) * plot.Height;
            g.DrawLine(cutPen, plot.Left, cutY, plot.Right, cutY);
            using (var cutBg = new SolidBrush(Color.FromArgb(150, 14, 20, 30)))
            using (var white = new SolidBrush(Color.White))
            {
                string cutLbl = string.Format(CultureInfo.InvariantCulture, "LPF {0:0} Hz", refCutHz);
                g.FillRectangle(cutBg, plot.Right - 66, cutY - 14, 62, 13);
                g.DrawString(cutLbl, axisFont, white, plot.Right - 64, cutY - 14);
            }

            // X-axis ticks: -16 s .. 0 s (4 s intervals)
            int[] xSec = { -16, -12, -8, -4, 0 };
            for (int k = 0; k < xSec.Length; k++)
            {
                float x = plot.Left + (float)k * plot.Width / (xSec.Length - 1);
                if (k > 0 && k < xSec.Length - 1)
                    g.DrawLine(gridPen, x, plot.Top, x, plot.Bottom);
                if (drawXAxis)
                {
                    string xLbl = xSec[k] == 0 ? "0 s (현재)" : (xSec[k] + " s");
                    float lx = k == xSec.Length - 1 ? x - 54 : (k == 0 ? x : x - 14);
                    g.DrawString(xLbl, axisFont, labelBrush, lx, plot.Bottom + 3);
                }
            }

            // Title bar overlay
            using (var titleBg = new SolidBrush(Color.FromArgb(175, 12, 18, 28)))
            using (var titleBrush = new SolidBrush(accentColor))
            {
                g.FillRectangle(titleBg, plot.Left + 2, plot.Top + 2, Math.Min(plot.Width - 82, 540), 17);
                g.DrawString(title, titleFont, titleBrush, plot.Left + 6, plot.Top + 3);
            }

            double pkVal;
            if (double.TryParse(peakText, NumberStyles.Float, CultureInfo.InvariantCulture, out pkVal) && pkVal >= 0.80)
            {
                using (var clipBg = new SolidBrush(Color.FromArgb(215, 48, 48)))
                using (var white = new SolidBrush(Color.White))
                {
                    g.FillRectangle(clipBg, plot.Right - 72, plot.Top + 2, 68, 17);
                    g.DrawString("CLIP ≥0.80", axisFont, white, plot.Right - 70, plot.Top + 3);
                }
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        int w = ClientSize.Width;
        int h = ClientSize.Height;
        if (w < 160 || h < 120) return;

        int leftPad = 52;
        int rightPad = 58; // room for dB colorbar
        int topPad = 24;
        int bottomPad = 32;
        int gap = 12;
        int laneH = Math.Max(60, (h - topPad - bottomPad - gap) / 2);

        using (var hdrFont = new Font("Malgun Gothic", 8.2f, FontStyle.Bold))
        using (var subFont = new Font("Malgun Gothic", 7.6f))
        using (var hdrBrush = new SolidBrush(Color.FromArgb(220, 236, 250)))
        using (var mutedBrush = new SolidBrush(Color.FromArgb(160, 184, 208)))
        {
            string header = string.Format(
                CultureInfo.InvariantCulture,
                "실시간 스펙트로그램 {0}· 속도: {1} km/h ({2}) · 세로축: 주파수 (0–300 Hz) · 가로축: 시간 (s) · 색: 세기 (dB)",
                Paused ? "[일시정지] " : "", hudSpeed, hudBin);
            g.DrawString(header, hdrFont, hdrBrush, 6, 4);

            var topPlot = new Rectangle(leftPad, topPad, w - leftPad - rightPad, laneH);
            var botPlot = new Rectangle(leftPad, topPad + laneH + gap, w - leftPad - rightPad, laneH);

            string hlTitle = string.Format(
                CultureInfo.InvariantCulture,
                "핸들 L (Drake MF) · 피크: {2} Hz | RMS: {0} FS | Peak: {1} FS | 배율: {3}x",
                hudHlRms, hudHlPeak, hudHlHz, hudHlMult);
            string stTitle = string.Format(
                CultureInfo.InvariantCulture,
                "시트 뒤 (Dayton BST) · 피크: {2} Hz | RMS: {0} FS | Peak: {1} FS | 배율: {3}x",
                hudStRms, hudStPeak, hudStHz, hudStMult);

            DrawSpecLane(g, topPlot, bmpA, hlTitle, hudHlPeak, 135f, Color.FromArgb(80, 235, 175), false);
            DrawSpecLane(g, botPlot, bmpB, stTitle, hudStPeak, 80f, Color.FromArgb(255, 190, 88), true);

            // Colorbar (-65 dB .. -5 dB) on right
            int cbX = topPlot.Right + 10;
            int cbW = 12;
            int cbTop = topPlot.Top;
            int cbH = botPlot.Bottom - topPlot.Top;
            for (int y = 0; y < cbH; y++)
            {
                int pi = (int)Math.Round((1.0 - (double)y / Math.Max(1, cbH - 1)) * 99.0);
                using (var p = new Pen(Palette[Math.Max(0, Math.Min(99, pi))], 1))
                    g.DrawLine(p, cbX, cbTop + y, cbX + cbW, cbTop + y);
            }
            using (var border = new Pen(Color.FromArgb(80, 102, 128), 1))
                g.DrawRectangle(border, cbX, cbTop, cbW, cbH);
            g.DrawString("-5 dB", subFont, mutedBrush, cbX + cbW + 3, cbTop - 2);
            g.DrawString("-35", subFont, mutedBrush, cbX + cbW + 3, cbTop + cbH / 2 - 6);
            g.DrawString("-65 dB", subFont, mutedBrush, cbX + cbW + 3, cbTop + cbH - 12);

            g.DrawString("시간 (s, 최근 16초 실시간 FFT 0–300 Hz)", subFont, mutedBrush, leftPad + (topPlot.Width / 2) - 105, botPlot.Bottom + 15);
        }
    }
}
