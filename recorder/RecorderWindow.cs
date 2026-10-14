using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Windows.Forms;

namespace SensorRecorder
{
    public sealed class RecorderWindow : Form
    {
        private readonly ComboBox ports = new ComboBox();
        private readonly ComboBox rates = new ComboBox();
        private readonly NumericUpDown seconds = new NumericUpDown();
        private readonly TextBox output = new TextBox();
        private readonly Button refresh = new Button(), browse = new Button(), start = new Button(), stop = new Button(), folder = new Button();
        private readonly Label status = new Label(), details = new Label();
        private readonly ProgressBar progress = new ProgressBar();
        private readonly BackgroundWorker worker = new BackgroundWorker();
        private string lastOutput;
        private bool closing, automaticName = true;

        private sealed class RateChoice
        {
            public int Rate;
            public string Name;
            public override string ToString() { return Name; }
        }

        public RecorderWindow()
        {
            Text = "센서 CSV 저장";
            Font = new Font("Malgun Gothic", 10F);
            ClientSize = new Size(720, 535);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            Label title = LabelAt("GY-61 센서 3개 CSV 기록", 20, 16, 680, 32);
            title.Font = new Font(Font.FontFamily, 14F, FontStyle.Bold);
            LabelAt("센서 3개의 XYZ를 한 파일에 저장합니다.\nArduino 시리얼 모니터와 플로터를 먼저 닫아 주세요.", 20, 54, 680, 48);

            LabelAt("연결 포트", 20, 115, 110, 28);
            ports.SetBounds(140, 110, 190, 32);
            ports.DropDownStyle = ComboBoxStyle.DropDownList;
            Controls.Add(ports);
            ButtonAt(refresh, "새로고침", 340, 108, 115, 34);
            refresh.Click += delegate { RefreshPorts(); };
            LabelAt("목표 속도", 20, 162, 110, 28);
            rates.SetBounds(140, 157, 190, 32);
            rates.DropDownStyle = ComboBoxStyle.DropDownList;
            rates.Items.Add(new RateChoice { Rate = 500, Name = "500 Hz" });
            rates.Items.Add(new RateChoice { Rate = 1000, Name = "1000 Hz" });
            rates.Items.Add(new RateChoice { Rate = 0, Name = "최대 속도 (제한 없음)" });
            rates.SelectedIndex = 1;
            Controls.Add(rates);
            LabelAt("기록 시간", 360, 162, 100, 28);
            seconds.SetBounds(470, 157, 90, 32);
            seconds.Minimum = 1;
            seconds.Maximum = 3600;
            seconds.Value = 10;
            Controls.Add(seconds);
            LabelAt("초", 570, 162, 50, 28);

            LabelAt("저장 파일", 20, 211, 110, 28);
            output.SetBounds(140, 206, 425, 32);
            output.ReadOnly = true;
            Controls.Add(output);
            string repository = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
            output.Text = NewOutput(Path.Combine(repository, "captures"));
            ButtonAt(browse, "파일 선택", 580, 204, 120, 34);
            browse.Click += ChooseOutput;

            ButtonAt(start, "저장 시작", 20, 262, 210, 46);
            start.BackColor = Color.FromArgb(30, 100, 175);
            start.ForeColor = Color.White;
            start.FlatStyle = FlatStyle.Flat;
            start.Click += StartCapture;
            ButtonAt(stop, "중지", 245, 262, 130, 46);
            stop.Enabled = false;
            stop.Click += delegate { worker.CancelAsync(); stop.Enabled = false; status.Text = "중지 중입니다. 받은 데이터를 저장하고 포트를 닫습니다."; };
            ButtonAt(folder, "저장 폴더 열기", 500, 262, 200, 46);
            folder.Enabled = false;
            folder.Click += delegate
            {
                try { Process.Start(Path.GetDirectoryName(lastOutput)); }
                catch (Exception error) { MessageBox.Show(this, error.Message, "폴더 열기 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            status.SetBounds(20, 327, 680, 44);
            status.Text = "준비되었습니다.";
            Controls.Add(status);
            details.SetBounds(20, 374, 680, 72);
            details.Text = "수신 행 수와 보드 시각 기준 평균 Hz를 표시합니다.";
            Controls.Add(details);
            progress.SetBounds(20, 455, 680, 16);
            progress.Maximum = 1000;
            Controls.Add(progress);
            LabelAt("한 행 = 센서 3개 · 9개 축. 축 값은 보정 전 ADC 원시값입니다.\n기록 시간은 PC 수신 기준이므로 정확히 10,000행을 강제하지 않습니다.", 20, 483, 680, 42);

            worker.WorkerSupportsCancellation = true;
            worker.WorkerReportsProgress = true;
            worker.DoWork += delegate(object sender, DoWorkEventArgs e)
            {
                CaptureOptions options = (CaptureOptions)e.Argument;
                e.Result = new CaptureEngine().Run(options, new SerialConnection(options.Port), new CaptureClock(),
                    () => worker.CancellationPending, p => worker.ReportProgress(0, p));
            };
            worker.ProgressChanged += delegate(object sender, ProgressChangedEventArgs e)
            {
                CaptureProgress report = (CaptureProgress)e.UserState;
                progress.Style = ProgressBarStyle.Blocks;
                progress.Value = Math.Min(1000, (int)(report.ElapsedSeconds / (double)seconds.Value * 1000));
                status.Text = "CSV에 기록 중입니다.";
                details.Text = String.Format("수신 {0:N0}행 · 경과 {1:F1}초\n수신 순번 누락 {2:N0} · 잘못된 행 {3:N0}",
                    report.Rows, report.ElapsedSeconds, report.ReceiveGaps, report.InvalidRows);
            };
            worker.RunWorkerCompleted += CaptureCompleted;
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (worker.IsBusy)
                {
                    closing = true;
                    e.Cancel = true;
                    worker.CancelAsync();
                    stop.Enabled = false;
                    status.Text = "받은 데이터를 저장한 뒤 창을 닫습니다.";
                }
            };
            RefreshPorts();
        }

        private Label LabelAt(string text, int x, int y, int width, int height)
        {
            Label label = new Label { Text = text };
            label.SetBounds(x, y, width, height);
            Controls.Add(label);
            return label;
        }

        private void ButtonAt(Button button, string text, int x, int y, int width, int height)
        {
            button.Text = text;
            button.SetBounds(x, y, width, height);
            Controls.Add(button);
        }

        private string NewOutput(string directory)
        {
            int rate = ((RateChoice)rates.SelectedItem).Rate;
            string label = rate == 0 ? "max" : rate.ToString(CultureInfo.InvariantCulture) + "hz";
            return Path.Combine(directory, "manual_" + label + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".csv");
        }

        private void RefreshPorts()
        {
            string previous = ports.SelectedItem as string;
            ports.Items.Clear();
            string[] names = SerialPort.GetPortNames();
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            ports.Items.AddRange(names);
            if (previous != null && ports.Items.Contains(previous)) ports.SelectedItem = previous;
            else if (ports.Items.Contains("COM7")) ports.SelectedItem = "COM7";
            else if (ports.Items.Count > 0) ports.SelectedIndex = 0;
            start.Enabled = ports.Items.Count > 0;
            if (ports.Items.Count == 0) status.Text = "연결된 COM 포트가 없습니다. USB를 연결한 뒤 새로고침을 누르세요.";
            else status.Text = "준비되었습니다. ESP32의 포트를 선택하고 저장 시작을 누르세요.";
        }

        private void ChooseOutput(object sender, EventArgs e)
        {
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Filter = "CSV 파일 (*.csv)|*.csv";
                dialog.DefaultExt = "csv";
                dialog.AddExtension = true;
                dialog.FileName = Path.GetFileName(output.Text);
                string directory = Path.GetDirectoryName(output.Text);
                if (Directory.Exists(directory)) dialog.InitialDirectory = directory;
                dialog.OverwritePrompt = false;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    if (File.Exists(dialog.FileName))
                        MessageBox.Show(this, "기존 측정 파일은 덮어쓰지 않습니다. 다른 파일 이름을 선택해 주세요.", "파일 선택", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    else { output.Text = dialog.FileName; automaticName = false; }
                }
            }
        }

        private void StartCapture(object sender, EventArgs e)
        {
            if (automaticName) output.Text = NewOutput(Path.GetDirectoryName(output.Text));
            CaptureOptions options = new CaptureOptions { Port = ports.SelectedItem as string,
                Rate = ((RateChoice)rates.SelectedItem).Rate, Seconds = (int)seconds.Value, OutputPath = output.Text };
            try { options.Validate(); }
            catch (Exception error) { MessageBox.Show(this, error.Message, "설정 확인", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            lastOutput = options.OutputPath;
            SetBusy(true);
            status.Text = "보드에 연결하고 센서 데이터 수신을 기다립니다.";
            details.Text = "수신 0행";
            progress.Value = 0;
            progress.Style = ProgressBarStyle.Marquee;
            worker.RunWorkerAsync(options);
        }

        private void SetBusy(bool busy)
        {
            ports.Enabled = rates.Enabled = seconds.Enabled = browse.Enabled = refresh.Enabled = !busy;
            start.Enabled = !busy && ports.Items.Count > 0;
            stop.Enabled = busy;
            folder.Enabled = !busy && lastOutput != null && File.Exists(lastOutput);
        }

        private void CaptureCompleted(object sender, RunWorkerCompletedEventArgs e)
        {
            SetBusy(false);
            progress.Style = ProgressBarStyle.Blocks;
            if (e.Error != null)
            {
                status.Text = "기록을 완료하지 못했습니다.";
                details.Text = File.Exists(lastOutput) ? "받은 데이터가 있으면 선택한 CSV 파일에 보존됩니다." : "CSV 파일이 생성되지 않았습니다.";
                if (!closing) MessageBox.Show(this, e.Error.Message + "\n\nArduino 시리얼 모니터·플로터와 다른 기록기를 닫고, 포트와 USB 연결을 확인해 주세요.",
                    "CSV 기록 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                CaptureResult result = (CaptureResult)e.Result;
                progress.Value = result.Canceled ? progress.Value : 1000;
                status.Text = (result.Canceled ? "중지됨: " : "저장 완료: ") + Path.GetFileName(result.OutputPath);
                string hz = result.ReceivedHz.HasValue ? result.ReceivedHz.Value.ToString("F2", CultureInfo.CurrentCulture) + " Hz" : "계산할 수 없음";
                details.Text = String.Format("수신 {0:N0}행 · 평균 {1}\n수신 누락 {2:N0} · 목표 주기 건너뜀 {3:N0} · 잘못된 행 {4:N0}",
                    result.Rows, hz, result.ReceiveGaps, result.MissedTicks, result.InvalidRows);
                if (result.SequenceErrors != 0 || result.TimeErrors != 0 || result.ShortWrites != 0)
                    details.Text += "\n순번·시각·전송 오류가 있습니다. CSV 분석 결과를 확인해 주세요.";
            }
            if (closing) Close();
        }

        public void SavePreview(string path)
        {
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            ShowInTaskbar = false;
            Show();
            Application.DoEvents();
            using (Bitmap bitmap = new Bitmap(Width, Height))
            {
                DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            Hide();
        }

        [STAThread]
        public static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (RecorderWindow window = new RecorderWindow())
            {
                if (args.Length == 2 && args[0] == "--preview") { window.SavePreview(args[1]); return 0; }
                Application.Run(window);
            }
            return 0;
        }
    }
}
