using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SensorRecorder
{
    public sealed class WaveformPanel : Control
    {
        private static readonly Color[] Colors = { Color.FromArgb(247, 169, 68), Color.FromArgb(89, 174, 255), Color.FromArgb(71, 212, 167) };
        private SensorFrame[] frames = new SensorFrame[0];
        public int SensorIndex;
        public string SensorLabel;
        public int WindowSeconds = 5;
        public bool AutoRange = true, Demo;

        public WaveformPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(20, 29, 43);
            ForeColor = Color.FromArgb(220, 229, 240);
            Font = new Font("Malgun Gothic", 9F);
            Margin = new Padding(0, 0, 0, 8);
        }

        public void SetFrames(SensorFrame[] samples) { frames = samples; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            if (Width < 160 || Height < 80) return;
            Rectangle plot = new Rectangle(62, 32, Math.Max(1, Width - 84), Math.Max(1, Height - 58));
            using (Brush text = new SolidBrush(ForeColor))
            {
                g.DrawString((SensorLabel ?? "센서 " + (SensorIndex + 1)) + (Demo ? " · DEMO" : ""), Font, text, 12, 8);
                string[] axes = { "X", "Y", "Z" };
                for (int axis = 0; axis < 3; axis++)
                {
                    string value = frames.Length == 0 ? "—" : frames[frames.Length - 1].Axes[SensorIndex * 3 + axis].ToString();
                    using (Brush color = new SolidBrush(Colors[axis]))
                        g.DrawString(axes[axis] + " " + value, Font, color, 310 + axis * 110, 8);
                }

                double latest = frames.Length == 0 ? 0 : frames[frames.Length - 1].DeviceUs / 1000000.0;
                double first = latest - WindowSeconds;
                double low = 0, high = 4095;
                if (AutoRange && frames.Length > 0)
                {
                    low = 4095; high = 0;
                    foreach (SensorFrame frame in frames)
                    {
                        if (frame.DeviceUs / 1000000.0 < first) continue;
                        for (int a = 0; a < 3; a++)
                        {
                            int value = frame.Axes[SensorIndex * 3 + a];
                            low = Math.Min(low, value); high = Math.Max(high, value);
                        }
                    }
                    double padding = Math.Max(40, (high - low) * 0.12);
                    low = Math.Max(0, Math.Floor((low - padding) / 20) * 20);
                    high = Math.Min(4095, Math.Ceiling((high + padding) / 20) * 20);
                    if (high <= low) high = low + 1;
                }
                using (Pen grid = new Pen(Color.FromArgb(45, 58, 76)))
                {
                    for (int i = 0; i <= 4; i++)
                    {
                        int x = plot.Left + plot.Width * i / 4;
                        g.DrawLine(grid, x, plot.Top, x, plot.Bottom);
                    }
                    for (int i = 0; i <= 2; i++)
                    {
                        int y = plot.Top + plot.Height * i / 2;
                        g.DrawLine(grid, plot.Left, y, plot.Right, y);
                        g.DrawString((high - (high - low) * i / 2).ToString("F0"), Font, text, 8, y - 8);
                    }
                }
                g.DrawString("−" + WindowSeconds + "초", Font, text, plot.Left, plot.Bottom + 4);
                g.DrawString("−" + (WindowSeconds / 2.0).ToString("0.#") + "초", Font, text, plot.Left + plot.Width / 2 - 16, plot.Bottom + 4);
                g.DrawString("현재", Font, text, plot.Right - 30, plot.Bottom + 4);
                if (frames.Length == 0)
                {
                    g.DrawString("연결하면 실시간 파형이 표시됩니다.", Font, text, plot.Left + 20, plot.Top + plot.Height / 2 - 10);
                    return;
                }

                // Draw each screen column's extrema, preserving narrow spikes at high rates.
                for (int axis = 0; axis < 3; axis++)
                {
                    int[] min = new int[plot.Width + 1], max = new int[plot.Width + 1];
                    for (int i = 0; i < min.Length; i++) { min[i] = 4096; max[i] = -1; }
                    foreach (SensorFrame frame in frames)
                    {
                        double t = frame.DeviceUs / 1000000.0;
                        int x = (int)Math.Floor((t - first) / WindowSeconds * plot.Width);
                        if (t < first || x < 0 || x > plot.Width) continue;
                        int value = frame.Axes[SensorIndex * 3 + axis];
                        min[x] = Math.Min(min[x], value); max[x] = Math.Max(max[x], value);
                    }
                    using (Pen pen = new Pen(Colors[axis], 1.3F))
                    {
                        PointF? previous = null;
                        g.SmoothingMode = SmoothingMode.None;
                        for (int x = 0; x < min.Length; x++)
                        {
                            if (max[x] < 0) continue;
                            float upper = (float)(plot.Bottom - (max[x] - low) / (high - low) * plot.Height);
                            float lower = (float)(plot.Bottom - (min[x] - low) / (high - low) * plot.Height);
                            PointF middle = new PointF(plot.Left + x, (upper + lower) / 2);
                            if (previous.HasValue && middle.X - previous.Value.X <= 3) g.DrawLine(pen, previous.Value, middle);
                            g.DrawLine(pen, plot.Left + x, upper, plot.Left + x, lower);
                            previous = middle;
                        }
                    }
                }
            }
        }
    }
}
