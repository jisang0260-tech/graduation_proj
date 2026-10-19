using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Windows.Forms;

namespace SensorRecorder
{
    public sealed class RecorderWindow : Form
    {
        private readonly ComboBox ports = new ComboBox(), rates = new ComboBox(), windowSize = new ComboBox();
        private readonly ComboBox ports2 = new ComboBox();
        private readonly CheckBox demo = new CheckBox(), autoRange = new CheckBox(), split = new CheckBox();
        private readonly TextBox output = new TextBox();
        private readonly Button refresh = new Button(), connect = new Button(), record = new Button(), finish = new Button(), browse = new Button(), folder = new Button();
        private readonly Label banner = new Label(), stats = new Label(), saved = new Label();
        private readonly WaveformPanel[] plots = new WaveformPanel[3];
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private BoardGroup session;
        private string lastSavedPath, shownError;
        private bool closing, disconnecting, stopPending, selfTest, automaticName = true;

        public RecorderWindow()
        {
            Text = "Sensor Wave · 실시간 파형과 CSV 기록";
            Font = new Font("Malgun Gothic", 10F);
            BackColor = Color.FromArgb(239, 243, 248);
            ClientSize = new Size(1140, 850);
            MinimumSize = new Size(1020, 740);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            Label title = LabelAt("Sensor Wave", 20, 18, 600, 36);
            title.Font = new Font(Font.FontFamily, 20F, FontStyle.Bold);
            split.SetBounds(22, 59, 340, 28); split.Text = "보드 2대: 센서 2개 + 1개"; split.Checked = true;
            split.CheckedChanged += delegate { RefreshControls(); }; Controls.Add(split);
            LabelAt("해제하면 기존 보드 1대 · 센서 3개 구성", 380, 62, 700, 28);
            LabelAt("보드 1", 22, 108, 65, 28);
            ports.SetBounds(90, 102, 100, 32); ports.DropDownStyle = ComboBoxStyle.DropDownList; Controls.Add(ports);
            LabelAt("보드 2", 205, 108, 65, 28);
            ports2.SetBounds(275, 102, 100, 32); ports2.DropDownStyle = ComboBoxStyle.DropDownList; Controls.Add(ports2);
            ports.SelectedIndexChanged += delegate { RefreshControls(); }; ports2.SelectedIndexChanged += delegate { RefreshControls(); };
            ButtonAt(refresh, "새로고침", 385, 100, 100, 36);
            refresh.Click += delegate { RefreshPorts(); };
            ButtonAt(connect, "연결", 495, 100, 120, 36); connect.Click += ToggleConnection;
            LabelAt("보드별 목표", 630, 108, 100, 28);
            rates.SetBounds(735, 102, 100, 32); rates.DropDownStyle = ComboBoxStyle.DropDownList;
            rates.Items.AddRange(new object[] { "500 Hz", "1000 Hz", "2000 Hz", "최대 속도" }); rates.SelectedIndex = 1; Controls.Add(rates);
            demo.SetBounds(855, 104, 270, 30); demo.Text = "데모 모드 (가상 센서)";
            demo.CheckedChanged += delegate
            {
                if (automaticName && !String.IsNullOrEmpty(output.Text)) output.Text = NewOutput(Path.GetDirectoryName(output.Text));
                RefreshControls();
            }; Controls.Add(demo);
            LabelAt("CSV 경로", 22, 155, 90, 28);
            output.SetBounds(120, 149, 845, 32); output.ReadOnly = true;
            output.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; Controls.Add(output);
            output.Text = NewOutput(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "captures"));
            ButtonAt(browse, "경로 선택", 980, 147, 140, 36); browse.Anchor = AnchorStyles.Top | AnchorStyles.Right; browse.Click += ChooseOutput;
            ButtonAt(record, "● Record", 22, 199, 170, 43);
            record.BackColor = Color.FromArgb(199, 55, 64); record.ForeColor = Color.White; record.FlatStyle = FlatStyle.Flat; record.Click += BeginRecording;
            ButtonAt(finish, "■ 기록 종료 / 저장", 205, 199, 180, 43);
            finish.Click += delegate { session.StopRecording(); stopPending = true; finish.Enabled = false; };
            ButtonAt(folder, "저장 폴더 열기", 398, 199, 175, 43);
            folder.Click += delegate { try { Process.Start(Path.GetDirectoryName(lastSavedPath)); } catch (Exception error) { ShowError(error.Message); } };
            LabelAt("표시 구간", 602, 210, 85, 28);
            windowSize.SetBounds(695, 204, 95, 32); windowSize.DropDownStyle = ComboBoxStyle.DropDownList;
            windowSize.Items.AddRange(new object[] { "2초", "5초", "10초", "20초" }); windowSize.SelectedIndex = 1; Controls.Add(windowSize);
            autoRange.SetBounds(830, 207, 260, 30); autoRange.Text = "Y축 자동 범위"; autoRange.Checked = true; Controls.Add(autoRange);
            banner.SetBounds(22, 252, 1098, 28); banner.Font = new Font(Font.FontFamily, 10F, FontStyle.Bold);
            banner.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; Controls.Add(banner);
            TableLayoutPanel grid = new TableLayoutPanel(); grid.SetBounds(20, 290, 1100, 440);
            grid.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            grid.ColumnCount = 1; grid.RowCount = 3;
            for (int i = 0; i < 3; i++)
            {
                grid.RowStyles.Add(new RowStyle(SizeType.Percent, 33.333F));
                plots[i] = new WaveformPanel { SensorIndex = i, Dock = DockStyle.Fill }; grid.Controls.Add(plots[i], 0, i);
            }
            Controls.Add(grid);
            stats.SetBounds(22, 742, 1098, 36); stats.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right; Controls.Add(stats);
            saved.SetBounds(22, 780, 1098, 28); saved.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            saved.AutoEllipsis = true; saved.Text = "저장된 CSV가 없습니다."; Controls.Add(saved);
            Label hint = LabelAt("2+1 구성: 보드별 CSV 2개 저장 · PC 수신 시간 공통 · 보드 간 측정 시각은 동기화되지 않습니다.", 22, 817, 1098, 25);
            hint.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right; hint.ForeColor = Color.FromArgb(91, 106, 124);
            timer.Interval = 50; timer.Tick += delegate { RefreshControls(); }; timer.Start();
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (session != null && session.Snapshot(false).Running)
                {
                    closing = true; disconnecting = true; e.Cancel = true; session.Disconnect(); banner.Text = "CSV 저장을 마친 뒤 창을 닫습니다.";
                }
            };
            FormClosed += delegate { timer.Dispose(); if (session != null) session.Dispose(); };
            RefreshPorts();
        }

        private Label LabelAt(string text, int x, int y, int width, int height)
        {
            Label label = new Label { Text = text }; label.SetBounds(x, y, width, height); Controls.Add(label); return label;
        }
        private void ButtonAt(Button button, string text, int x, int y, int width, int height)
        {
            button.Text = text; button.SetBounds(x, y, width, height); Controls.Add(button);
        }
        private int SelectedRate { get { return rates.SelectedIndex == 0 ? 500 : rates.SelectedIndex == 1 ? 1000 : rates.SelectedIndex == 2 ? 2000 : 0; } }
        private string NewOutput(string directory)
        {
            return Path.Combine(directory, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".csv");
        }
        private void RefreshPorts()
        {
            string previous = ports.SelectedItem as string, previous2 = ports2.SelectedItem as string;
            ports.Items.Clear(); ports2.Items.Clear();
            string[] names = SerialPort.GetPortNames(); Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            ports.Items.AddRange(names); ports2.Items.AddRange(names);
            if (previous != null && ports.Items.Contains(previous)) ports.SelectedItem = previous;
            else if (ports.Items.Contains("COM7")) ports.SelectedItem = "COM7";
            else if (ports.Items.Count > 0) ports.SelectedIndex = 0;
            if (previous2 != null && ports2.Items.Contains(previous2) && previous2 != ports.SelectedItem as string) ports2.SelectedItem = previous2;
            else foreach (string name in names) if (name != ports.SelectedItem as string) { ports2.SelectedItem = name; break; }
            RefreshControls();
        }
        private void ToggleConnection(object sender, EventArgs e)
        {
            if (session != null && session.Snapshot(false).Running)
            {
                disconnecting = true; session.Disconnect(); RefreshControls(); return;
            }
            if (session != null) session.Dispose();
            try
            {
                ISerialConnection source = demo.Checked ? (ISerialConnection)new DemoConnection() : new SerialConnection((string)ports.SelectedItem);
                ISerialConnection source2 = !split.Checked ? null : demo.Checked ? (ISerialConnection)new DemoConnection() : new SerialConnection((string)ports2.SelectedItem);
                session = new BoardGroup(SelectedRate, demo.Checked, split.Checked, (string)ports.SelectedItem, (string)ports2.SelectedItem, source, source2, new CaptureClock());
                lastSavedPath = null; saved.Text = "저장된 CSV가 없습니다.";
                shownError = null; disconnecting = false; stopPending = false;
                session.Start(); RefreshControls();
            }
            catch (Exception error) { ShowError(error.Message); }
        }
        private void BeginRecording(object sender, EventArgs e)
        {
            try
            {
                if (automaticName || lastSavedPath == output.Text || (split.Checked && lastSavedPath != null &&
                    (lastSavedPath == BoardGroup.BoardPath(output.Text, 0) || lastSavedPath == BoardGroup.BoardPath(output.Text, 1))))
                    output.Text = NewOutput(Path.GetDirectoryName(output.Text));
                session.StartRecording(output.Text); stopPending = false; RefreshControls();
            }
            catch (Exception error) { ShowError(error.Message); }
        }
        private void ChooseOutput(object sender, EventArgs e)
        {
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Filter = "CSV 파일 (*.csv)|*.csv"; dialog.DefaultExt = "csv"; dialog.AddExtension = true;
                dialog.FileName = Path.GetFileName(output.Text); dialog.OverwritePrompt = false;
                if (Directory.Exists(Path.GetDirectoryName(output.Text))) dialog.InitialDirectory = Path.GetDirectoryName(output.Text);
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    if (File.Exists(dialog.FileName) || File.Exists(dialog.FileName + ".partial")) ShowError("이미 있는 CSV 또는 임시 기록입니다. 다른 파일 이름을 선택해 주세요.");
                    else { output.Text = dialog.FileName; automaticName = false; }
                }
            }
        }
        private void ShowError(string message)
        {
            if (!selfTest && !closing) MessageBox.Show(this, message, "센서 기록 확인", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        private void RefreshControls()
        {
            GroupSnapshot group = session == null ? null : session.Snapshot(true);
            LiveSnapshot s = group == null ? null : group.Boards[0];
            bool running = group != null && group.Running, recording = group != null && group.Recording;
            ports.Enabled = refresh.Enabled = rates.Enabled = demo.Enabled = split.Enabled = !running;
            ports2.Enabled = !running && split.Checked;
            bool validPorts = ports.SelectedItem != null && (!split.Checked || (ports2.SelectedItem != null && (string)ports.SelectedItem != (string)ports2.SelectedItem));
            connect.Enabled = !disconnecting && (running || demo.Checked || validPorts);
            connect.Text = running ? "연결 해제" : demo.Checked ? "데모 연결" : "연결";
            record.Enabled = running && group.Connected && group.Error == null && !recording && !disconnecting;
            finish.Enabled = running && recording && !group.Finalizing && !stopPending && !disconnecting;
            browse.Enabled = !recording && !disconnecting;
            string source = s != null ? (s.Demo ? "DEMO · 가상 센서" : "실제 센서") : (demo.Checked ? "DEMO · 가상 센서" : "실제 센서");
            banner.ForeColor = (s != null ? s.Demo : demo.Checked) ? Color.FromArgb(159, 99, 0) : Color.FromArgb(34, 74, 116);
            banner.Text = source + (split.Checked ? " · 보드 2대 / 2+1 센서" : " · 보드 1대 / 3센서") + "  |  " +
                (s == null ? "서로 다른 COM 포트를 선택하고 연결하세요." : group.Error != null ? group.Error : group.Finalizing ? "DFT321 계산 중 · CSV 저장을 마칠 때까지 기다려 주세요." : recording ? "● 기록 중 · 종료하면 보드별 CSV 저장을 마칩니다." : group.Connected ? "파형 미리보기 중 · Record로 기록 시작" : s.Message);
            if (s != null)
            {
                stats.Text = ""; string savedText = "";
                for (int b = 0; b < group.Boards.Length; b++)
                {
                    LiveSnapshot board = group.Boards[b];
                    string hz = board.ReceivedHz.HasValue ? board.ReceivedHz.Value.ToString("F2") + " Hz" : "계산 중";
                    stats.Text += (b == 0 ? "" : "     |     ") + String.Format("보드 {0}: {1} · 수신 {2:N0} · 누락 {3:N0} · 오류행 {4:N0} · 기록 {5:N0}", b + 1, hz, board.ReceivedRows, board.MissingFrames, board.InvalidRows, board.RecordedRows);
                    if (!String.IsNullOrEmpty(board.LastSavedPath))
                    {
                        lastSavedPath = board.LastSavedPath;
                        savedText += (savedText.Length == 0 ? "CSV 저장: " : "  +  ") + Path.GetFileName(board.LastSavedPath);
                    }
                    if (!String.IsNullOrEmpty(board.RecoveryPath)) savedText += "  복구 파일: " + board.RecoveryPath;
                }
                if (savedText.Length > 0) saved.Text = savedText;
                if (!String.IsNullOrEmpty(group.Error) && group.Error != shownError)
                {
                    shownError = group.Error; ShowError(group.Error + "\n\n두 USB와 최신 펌웨어를 확인하고 시리얼 모니터·플로터를 닫아 주세요.");
                }
                int[] windows = { 2, 5, 10, 20 };
                for (int i = 0; i < plots.Length; i++)
                {
                    WaveformPanel plot = plots[i]; int boardIndex = group.Boards.Length == 2 && i == 2 ? 1 : 0;
                    plot.SensorIndex = boardIndex == 1 ? 0 : i;
                    plot.SensorLabel = "센서 " + (i + 1) + " · 보드 " + (boardIndex + 1);
                    plot.Demo = s.Demo; plot.AutoRange = autoRange.Checked;
                    plot.WindowSeconds = windows[windowSize.SelectedIndex]; plot.SetFrames(group.Boards[boardIndex].Frames);
                }
            }
            folder.Enabled = lastSavedPath != null && File.Exists(lastSavedPath);
            if (s != null && !running) { disconnecting = false; if (closing) Close(); }
        }
        private void RenderImage(string path)
        {
            StartPosition = FormStartPosition.Manual; Location = new Point(-32000, -32000); ShowInTaskbar = false;
            Show(); Application.DoEvents();
            using (Bitmap bitmap = new Bitmap(Width, Height))
            {
                DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height)); bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        public void SavePreview(string path)
        {
            selfTest = true; demo.Checked = true; timer.Stop();
            SensorFrame[] frames = new SensorFrame[5000];
            for (int i = 0; i < frames.Length; i++)
            {
                string line = i + "," + i + "," + (i * 1000) + ",100,0,0,1000";
                for (int a = 0; a < 9; a++) line += "," + (int)(1900 + (a % 3) * 120 + 350 * Math.Sin(i / 1000.0 * (2 + a % 3 * 0.6) + a));
                SensorFrame.TryParse(line, out frames[i]);
            }
            for (int i = 0; i < plots.Length; i++)
            {
                plots[i].SensorLabel = "센서 " + (i + 1) + " · 보드 " + (i == 2 ? 2 : 1);
                plots[i].Demo = true; plots[i].SetFrames(frames);
            }
            banner.Text = "DEMO · 가상 센서  |  화면 예시이며 실제 센서 측정이 아닙니다.";
            banner.ForeColor = Color.FromArgb(159, 99, 0); RenderImage(path); Hide();
        }
        private void WaitUntil(Func<bool> condition)
        {
            Stopwatch deadline = Stopwatch.StartNew();
            while (!condition())
            {
                if (deadline.Elapsed.TotalSeconds > 8) throw new Exception("Window smoke test timed out.");
                Application.DoEvents(); Thread.Sleep(5);
            }
            RefreshControls();
        }
        public void RunSmokeTest(string path, bool splitMode)
        {
            selfTest = true; demo.Checked = true; automaticName = false; output.Text = Path.GetFullPath(path);
            split.Checked = splitMode;
            string firstPath = splitMode ? BoardGroup.BoardPath(path, 0) : path;
            string secondBoardPath = splitMode ? BoardGroup.BoardPath(path, 1) : path;
            StartPosition = FormStartPosition.Manual; Location = new Point(-32000, -32000); ShowInTaskbar = false; Show();
            RefreshControls(); connect.PerformClick();
            WaitUntil(() => session != null && session.Snapshot(false).Connected);
            if (splitMode && (plots[2].SensorIndex != 0 || !plots[2].SensorLabel.Contains("보드 2")))
                throw new Exception("Third plot must display board two's first local sensor.");
            if (File.Exists(path) || File.Exists(path + ".partial")) throw new Exception("Preview must not create a CSV.");
            record.PerformClick(); WaitUntil(() => session.Snapshot(false).Boards[0].RecordedRows >= 300);
            finish.PerformClick(); WaitUntil(() => !session.Snapshot(false).Recording && File.Exists(firstPath) && File.Exists(secondBoardPath));
            string[] lines = File.ReadAllLines(firstPath);
            if (lines.Length < 301 || !lines[0].StartsWith(CaptureEngine.Header + ",s1_dft321") || lines[1].Split(',').Length != (splitMode ? 20 : 21) || !lines[1].StartsWith("demo_"))
                throw new Exception("Manual recording CSV failed.");
            if (splitMode)
            {
                string[] b2 = File.ReadAllLines(secondBoardPath);
                if (b2.Length < 100 || b2[1].Split(',')[12] != "0" || lines[1].Split(',')[15] != "0")
                    throw new Exception("Split-board CSV must contain only active sensor slots.");
            }
            long before = session.Snapshot(false).Boards[0].ReceivedRows;
            WaitUntil(() => session.Snapshot(false).Boards[0].ReceivedRows > before + 50);
            if (File.ReadAllLines(firstPath).Length != lines.Length) throw new Exception("Stopped recording must not append more rows.");
            output.Text = Path.ChangeExtension(path, ".second.csv"); record.PerformClick();
            WaitUntil(() => {
                GroupSnapshot state = session.Snapshot(false);
                foreach (LiveSnapshot board in state.Boards) if (!board.Recording || board.RecordedRows < 50) return false;
                return true;
            });
            connect.PerformClick(); WaitUntil(() => !session.Snapshot(false).Running);
            string repeated = splitMode ? BoardGroup.BoardPath(output.Text, 0) : output.Text;
            if (!File.Exists(repeated) || File.Exists(repeated + ".partial")) throw new Exception("Disconnect must finalize recording.");
            if (splitMode && !File.Exists(BoardGroup.BoardPath(output.Text, 1))) throw new Exception("Finalize both boards.");
            Close();
        }
        [STAThread]
        public static int Main(string[] args)
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                using (RecorderWindow window = new RecorderWindow())
                {
                    if (args.Length == 2 && args[0] == "--preview") window.SavePreview(args[1]);
                    else if (args.Length == 2 && (args[0] == "--self-test" || args[0] == "--self-test-single")) window.RunSmokeTest(args[1], args[0] == "--self-test");
                    else Application.Run(window);
                }
                return 0;
            }
            catch (Exception error)
            {
                if (args.Length == 2 && args[0].StartsWith("--self-test")) File.WriteAllText(args[1] + ".error.txt", error.ToString());
                else MessageBox.Show(error.Message, "센서 프로그램 오류");
                return 1;
            }
        }
    }
}
