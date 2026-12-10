using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

internal static class Fh5CsvRecorder
{
    private const int PacketSize = 324;
    private const int DefaultPort = 5300;
    private const float MaxSpeedMps = 250f;

    private static readonly string CsvHeader = string.Join(",", new[]
    {
        "pc_rx_us", "sender_ip",
        "is_race_on", "timestamp_ms", "engine_max_rpm", "engine_idle_rpm", "rpm",
        "speed_mps", "speed_kmh",
        "accel_x", "accel_y", "accel_z",
        "vel_x", "vel_y", "vel_z",
        "ang_vel_x", "ang_vel_y", "ang_vel_z",
        "yaw", "pitch", "roll",
        "norm_susp_fl", "norm_susp_fr", "norm_susp_rl", "norm_susp_rr",
        "tire_slip_ratio_fl", "tire_slip_ratio_fr", "tire_slip_ratio_rl", "tire_slip_ratio_rr",
        "wheel_rot_fl", "wheel_rot_fr", "wheel_rot_rl", "wheel_rot_rr",
        "rumble_strip_fl", "rumble_strip_fr", "rumble_strip_rl", "rumble_strip_rr",
        "puddle_fl", "puddle_fr", "puddle_rl", "puddle_rr",
        "surface_rumble_fl", "surface_rumble_fr", "surface_rumble_rl", "surface_rumble_rr",
        "tire_slip_angle_fl", "tire_slip_angle_fr", "tire_slip_angle_rl", "tire_slip_angle_rr",
        "tire_combined_slip_fl", "tire_combined_slip_fr", "tire_combined_slip_rl", "tire_combined_slip_rr",
        "susp_m_fl", "susp_m_fr", "susp_m_rl", "susp_m_rr",
        "car_ordinal", "car_class", "car_pi", "drivetrain_type", "num_cylinders",
        "pos_x", "pos_y", "pos_z",
        "power", "torque", "boost",
        "throttle", "brake", "clutch", "handbrake", "gear", "steer"
    });

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.Title = "FH5 UDP CSV Recorder (Port 5300)";

        int port = DefaultPort;
        string tag = null;
        string outDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "captures");
        double? seconds = null;
        bool includePaused = false;
        bool nonInteractive = false;

        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--port" && i + 1 < args.Length)
                    port = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--tag" && i + 1 < args.Length)
                    tag = args[++i];
                else if (args[i] == "--out-dir" && i + 1 < args.Length)
                    outDir = args[++i];
                else if (args[i] == "--seconds" && i + 1 < args.Length)
                    seconds = double.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--include-paused")
                    includePaused = true;
                else if (args[i] == "--no-pause")
                    nonInteractive = true;
                else
                    throw new ArgumentException("알 수 없는 옵션: " + args[i]);
            }

            if (port < 0 || port > 65535)
                throw new ArgumentException("포트 번호는 0~65535 사이여야 합니다.");
            if (seconds.HasValue && (double.IsNaN(seconds.Value) || seconds.Value <= 0))
                throw new ArgumentException("녹화 시간(--seconds)은 양수여야 합니다.");

            if (tag == null && !nonInteractive && !Console.IsInputRedirected)
            {
                Console.WriteLine("============================================================");
                Console.WriteLine("  Forza Horizon 5 UDP (324B) CSV + BIN 녹화기");
                Console.WriteLine("  FH5 설정: 설정 -> HUD 및 게임플레이 -> Data Out: 켜기");
                Console.WriteLine("            IP: 127.0.0.1 (또는 아래 로컬 IP) / Port: " + port);
                Console.WriteLine("============================================================");
                Console.Write("파일 태그 입력 (예: asphalt_50, dirt_50 / 그냥 Enter=날짜시간): ");
                tag = Console.ReadLine();
            }

            string cleanTag = SanitizeTag(tag);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string baseName = string.IsNullOrEmpty(cleanTag) ? "fh5_" + stamp : "fh5_" + cleanTag + "_" + stamp;
            Directory.CreateDirectory(outDir);
            string csvPath = Path.Combine(outDir, baseName + ".csv");
            string binPath = Path.Combine(outDir, baseName + ".bin");

            RunCapture(port, csvPath, binPath, seconds, includePaused, nonInteractive);
            return 0;
        }
        catch (Exception error)
        {
            Console.WriteLine();
            Console.WriteLine("[오류] " + error.Message);
            if (!nonInteractive && !Console.IsInputRedirected)
            {
                Console.WriteLine("창을 닫으려면 Enter를 누르세요...");
                Console.ReadLine();
            }
            return 1;
        }
    }

    private static string SanitizeTag(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder();
        foreach (char c in raw.Trim())
        {
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-') sb.Append(c);
            else if (char.IsWhiteSpace(c)) sb.Append('_');
        }
        return sb.ToString().Trim('_');
    }

    private static string GetLocalIpsText()
    {
        var list = new List<string>();
        try
        {
            foreach (var ip in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                {
                    string s = ip.ToString();
                    if (!list.Contains(s)) list.Add(s);
                }
            }
        }
        catch { }
        return list.Count > 0 ? string.Join(", ", list.ToArray()) : "(없음 - 127.0.0.1 사용)";
    }

    private static bool IsFinite(float v)
    {
        return !float.IsNaN(v) && !float.IsInfinity(v);
    }

    private static string F(double v)
    {
        return v.ToString("G9", CultureInfo.InvariantCulture);
    }

    private static string F(float v)
    {
        return v.ToString("G7", CultureInfo.InvariantCulture);
    }

    private static void RunCapture(int port, string csvPath, string binPath, double? seconds, bool includePaused, bool nonInteractive)
    {
        using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
        {
            try
            {
                socket.Bind(new IPEndPoint(IPAddress.Any, port));
            }
            catch (SocketException ex)
            {
                throw new IOException("UDP 포트 " + port + "을(를) 열지 못했습니다. 다른 프로그램이 사용 중인지 확인하세요. (" + ex.Message + ")");
            }
            socket.ReceiveTimeout = 100;
            int boundPort = ((IPEndPoint)socket.LocalEndPoint).Port;

            bool stopRequested = false;
            ConsoleCancelEventHandler cancelHandler = delegate(object sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                stopRequested = true;
            };
            Console.CancelKeyPress += cancelHandler;

            long saved = 0;
            long paused = 0;
            long rejected = 0;
            string lastError = null;
            double? lastSpeedKmh = null;
            float? lastRumbleMax = null;
            float? lastSuspFl = null;
            string lastSender = null;
            bool hasActive = false;
            uint lastActiveTs = 0;
            double lastActiveAt = 0;

            var sw = Stopwatch.StartNew();
            double lastStatusAt = -1.0;
            var buffer = new byte[65535];
            EndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);

            try
            {
                using (var csvStream = new FileStream(csvPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                using (var csv = new StreamWriter(csvStream, new UTF8Encoding(false)))
                using (var bin = new FileStream(binPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    csv.WriteLine(CsvHeader);
                    csv.Flush();

                    Console.WriteLine();
                    Console.WriteLine("LISTENING_PORT=" + boundPort);
                    Console.WriteLine("LOCAL_IPS=" + GetLocalIpsText());
                    Console.WriteLine("CSV=" + Path.GetFullPath(csvPath));
                    Console.WriteLine("BIN=" + Path.GetFullPath(binPath));
                    Console.WriteLine("녹화 대기 중... 주행을 시작하면 saved 숫자가 올라갑니다. 종료: [Q] 또는 [Ctrl+C]");
                    Console.WriteLine();

                    while (!stopRequested && (!seconds.HasValue || sw.Elapsed.TotalSeconds < seconds.Value))
                    {
                        if (!nonInteractive && !Console.IsInputRedirected && Console.KeyAvailable)
                        {
                            var key = Console.ReadKey(true);
                            if (key.Key == ConsoleKey.Q || key.Key == ConsoleKey.Escape)
                            {
                                stopRequested = true;
                                break;
                            }
                        }

                        try
                        {
                            int length = socket.ReceiveFrom(buffer, ref remoteEp);
                            double now = sw.Elapsed.TotalSeconds;
                            string senderIp = ((IPEndPoint)remoteEp).Address.ToString();

                            string row;
                            int isRaceOn;
                            uint tsMs;
                            double speedKmh;
                            float rumbleMax;
                            float suspFl;
                            string parseErr;

                            if (!TryParseFh5(buffer, length, (long)Math.Round(now * 1000000.0), senderIp,
                                out row, out isRaceOn, out tsMs, out speedKmh, out rumbleMax, out suspFl, out parseErr))
                            {
                                rejected++;
                                lastError = parseErr;
                            }
                            else if (isRaceOn == 0)
                            {
                                paused++;
                                hasActive = false;
                                lastError = null;
                                if (includePaused)
                                {
                                    csv.WriteLine(row);
                                    bin.Write(buffer, 0, PacketSize);
                                    saved++;
                                    lastSpeedKmh = speedKmh;
                                    lastRumbleMax = rumbleMax;
                                    lastSuspFl = suspFl;
                                    lastSender = senderIp;
                                    if (saved % 60 == 0) { csv.Flush(); bin.Flush(); }
                                }
                            }
                            else if (hasActive && (now - lastActiveAt) <= 0.5 && unchecked((int)(tsMs - lastActiveTs)) <= 0)
                            {
                                rejected++;
                                lastError = "중복 또는 역순 telemetry 프레임입니다.";
                            }
                            else
                            {
                                csv.WriteLine(row);
                                bin.Write(buffer, 0, PacketSize);
                                saved++;
                                hasActive = true;
                                lastActiveTs = tsMs;
                                lastActiveAt = now;
                                lastSpeedKmh = speedKmh;
                                lastRumbleMax = rumbleMax;
                                lastSuspFl = suspFl;
                                lastSender = senderIp;
                                lastError = null;
                                if (saved % 60 == 0) { csv.Flush(); bin.Flush(); }
                            }
                        }
                        catch (SocketException ex)
                        {
                            if (ex.SocketErrorCode != SocketError.TimedOut)
                                break;
                        }

                        double elapsed = sw.Elapsed.TotalSeconds;
                        if (elapsed - lastStatusAt >= 1.0)
                        {
                            Console.WriteLine(string.Format(
                                CultureInfo.InvariantCulture,
                                "[{0:0.0}s] saved={1} | paused={2} | rejected={3} | speed={4} km/h | rumbleMax={5} | suspFL={6}m | from={7}{8}",
                                elapsed,
                                saved,
                                paused,
                                rejected,
                                lastSpeedKmh.HasValue ? lastSpeedKmh.Value.ToString("0.0", CultureInfo.InvariantCulture) : "-",
                                lastRumbleMax.HasValue ? lastRumbleMax.Value.ToString("0.000", CultureInfo.InvariantCulture) : "-",
                                lastSuspFl.HasValue ? lastSuspFl.Value.ToString("0.000", CultureInfo.InvariantCulture) : "-",
                                lastSender ?? "-",
                                lastError != null ? " | err=" + lastError : ""
                            ));
                            lastStatusAt = elapsed;
                        }
                    }

                    csv.Flush();
                    bin.Flush();
                }
            }
            finally
            {
                Console.CancelKeyPress -= cancelHandler;
            }

            Console.WriteLine();
            Console.WriteLine("============================================================");
            Console.WriteLine("녹화 완료! saved=" + saved + ", paused=" + paused + ", rejected=" + rejected);
            Console.WriteLine("CSV: " + Path.GetFullPath(csvPath));
            Console.WriteLine("BIN: " + Path.GetFullPath(binPath));
            Console.WriteLine("============================================================");

            if (!nonInteractive && !Console.IsInputRedirected)
            {
                Console.WriteLine("창을 닫으려면 Enter를 누르세요...");
                Console.ReadLine();
            }
        }
    }

    private static bool TryParseFh5(
        byte[] p, int length, long pcRxUs, string senderIp,
        out string csvRow, out int isRaceOn, out uint timestampMs,
        out double speedKmh, out float rumbleMax, out float suspFl, out string error)
    {
        csvRow = null;
        isRaceOn = 0;
        timestampMs = 0;
        speedKmh = 0;
        rumbleMax = 0;
        suspFl = 0;
        error = null;

        if (length != PacketSize)
        {
            error = "지원하지 않는 UDP 패킷 길이(" + length + "B). FH5 324B 필요";
            return false;
        }

        isRaceOn = BitConverter.ToInt32(p, 0);
        if (isRaceOn != 0 && isRaceOn != 1)
        {
            error = "잘못된 IsRaceOn 값(" + isRaceOn + ")";
            return false;
        }

        timestampMs = BitConverter.ToUInt32(p, 4);
        float maxRpm = BitConverter.ToSingle(p, 8);
        float idleRpm = BitConverter.ToSingle(p, 12);
        float rpm = BitConverter.ToSingle(p, 16);
        float speedMps = BitConverter.ToSingle(p, 256);

        if (!IsFinite(maxRpm) || !IsFinite(idleRpm) || !IsFinite(rpm) || !IsFinite(speedMps) ||
            maxRpm < 0 || idleRpm < 0 || rpm < 0 || Math.Abs(speedMps) > MaxSpeedMps)
        {
            error = "잘못된 차량 telemetry 값";
            return false;
        }

        float accelX = BitConverter.ToSingle(p, 20);
        float accelY = BitConverter.ToSingle(p, 24);
        float accelZ = BitConverter.ToSingle(p, 28);
        float velX = BitConverter.ToSingle(p, 32);
        float velY = BitConverter.ToSingle(p, 36);
        float velZ = BitConverter.ToSingle(p, 40);
        float angVelX = BitConverter.ToSingle(p, 44);
        float angVelY = BitConverter.ToSingle(p, 48);
        float angVelZ = BitConverter.ToSingle(p, 52);
        float yaw = BitConverter.ToSingle(p, 56);
        float pitch = BitConverter.ToSingle(p, 60);
        float roll = BitConverter.ToSingle(p, 64);

        float nsFl = BitConverter.ToSingle(p, 68);
        float nsFr = BitConverter.ToSingle(p, 72);
        float nsRl = BitConverter.ToSingle(p, 76);
        float nsRr = BitConverter.ToSingle(p, 80);

        float srFl = BitConverter.ToSingle(p, 84);
        float srFr = BitConverter.ToSingle(p, 88);
        float srRl = BitConverter.ToSingle(p, 92);
        float srRr = BitConverter.ToSingle(p, 96);

        float wrFl = BitConverter.ToSingle(p, 100);
        float wrFr = BitConverter.ToSingle(p, 104);
        float wrRl = BitConverter.ToSingle(p, 108);
        float wrRr = BitConverter.ToSingle(p, 112);

        int rsFl = BitConverter.ToInt32(p, 116);
        int rsFr = BitConverter.ToInt32(p, 120);
        int rsRl = BitConverter.ToInt32(p, 124);
        int rsRr = BitConverter.ToInt32(p, 128);

        float pdFl = BitConverter.ToSingle(p, 132);
        float pdFr = BitConverter.ToSingle(p, 136);
        float pdRl = BitConverter.ToSingle(p, 140);
        float pdRr = BitConverter.ToSingle(p, 144);

        float rmFl = BitConverter.ToSingle(p, 148);
        float rmFr = BitConverter.ToSingle(p, 152);
        float rmRl = BitConverter.ToSingle(p, 156);
        float rmRr = BitConverter.ToSingle(p, 160);

        float saFl = BitConverter.ToSingle(p, 164);
        float saFr = BitConverter.ToSingle(p, 168);
        float saRl = BitConverter.ToSingle(p, 172);
        float saRr = BitConverter.ToSingle(p, 176);

        float csFl = BitConverter.ToSingle(p, 180);
        float csFr = BitConverter.ToSingle(p, 184);
        float csRl = BitConverter.ToSingle(p, 188);
        float csRr = BitConverter.ToSingle(p, 192);

        float smFl = BitConverter.ToSingle(p, 196);
        float smFr = BitConverter.ToSingle(p, 200);
        float smRl = BitConverter.ToSingle(p, 204);
        float smRr = BitConverter.ToSingle(p, 208);

        if (!IsFinite(accelX) || !IsFinite(accelY) || !IsFinite(accelZ) ||
            !IsFinite(nsFl) || !IsFinite(nsFr) || !IsFinite(nsRl) || !IsFinite(nsRr) ||
            !IsFinite(pdFl) || !IsFinite(pdFr) || !IsFinite(pdRl) || !IsFinite(pdRr) ||
            !IsFinite(rmFl) || !IsFinite(rmFr) || !IsFinite(rmRl) || !IsFinite(rmRr) ||
            !IsFinite(smFl) || !IsFinite(smFr) || !IsFinite(smRl) || !IsFinite(smRr))
        {
            error = "잘못된 노면/서스펜션 값";
            return false;
        }

        int carOrdinal = BitConverter.ToInt32(p, 212);
        int carClass = BitConverter.ToInt32(p, 216);
        int carPi = BitConverter.ToInt32(p, 220);
        int drivetrain = BitConverter.ToInt32(p, 224);
        int cylinders = BitConverter.ToInt32(p, 228);

        float posX = BitConverter.ToSingle(p, 244);
        float posY = BitConverter.ToSingle(p, 248);
        float posZ = BitConverter.ToSingle(p, 252);
        float power = BitConverter.ToSingle(p, 260);
        float torque = BitConverter.ToSingle(p, 264);
        float boost = BitConverter.ToSingle(p, 284);

        double throttle = p[315] / 255.0;
        double brake = p[316] / 255.0;
        double clutch = p[317] / 255.0;
        double handbrake = p[318] / 255.0;
        int gear = p[319];
        double steer = Math.Max(-1.0, Math.Min(1.0, unchecked((sbyte)p[320]) / 127.0));

        speedKmh = Math.Round(Math.Abs((double)speedMps) * 3.6, 4);
        rumbleMax = Math.Max(Math.Max(Math.Abs(rmFl), Math.Abs(rmFr)), Math.Max(Math.Abs(rmRl), Math.Abs(rmRr)));
        suspFl = smFl;

        csvRow = string.Join(",", new[]
        {
            pcRxUs.ToString(CultureInfo.InvariantCulture), senderIp,
            isRaceOn.ToString(CultureInfo.InvariantCulture),
            timestampMs.ToString(CultureInfo.InvariantCulture),
            F(maxRpm), F(idleRpm), F(rpm),
            F(speedMps), F(speedKmh),
            F(accelX), F(accelY), F(accelZ),
            F(velX), F(velY), F(velZ),
            F(angVelX), F(angVelY), F(angVelZ),
            F(yaw), F(pitch), F(roll),
            F(nsFl), F(nsFr), F(nsRl), F(nsRr),
            F(srFl), F(srFr), F(srRl), F(srRr),
            F(wrFl), F(wrFr), F(wrRl), F(wrRr),
            rsFl.ToString(CultureInfo.InvariantCulture), rsFr.ToString(CultureInfo.InvariantCulture),
            rsRl.ToString(CultureInfo.InvariantCulture), rsRr.ToString(CultureInfo.InvariantCulture),
            F(pdFl), F(pdFr), F(pdRl), F(pdRr),
            F(rmFl), F(rmFr), F(rmRl), F(rmRr),
            F(saFl), F(saFr), F(saRl), F(saRr),
            F(csFl), F(csFr), F(csRl), F(csRr),
            F(smFl), F(smFr), F(smRl), F(smRr),
            carOrdinal.ToString(CultureInfo.InvariantCulture),
            carClass.ToString(CultureInfo.InvariantCulture),
            carPi.ToString(CultureInfo.InvariantCulture),
            drivetrain.ToString(CultureInfo.InvariantCulture),
            cylinders.ToString(CultureInfo.InvariantCulture),
            F(posX), F(posY), F(posZ),
            F(power), F(torque), F(boost),
            F(throttle), F(brake), F(clutch), F(handbrake),
            gear.ToString(CultureInfo.InvariantCulture),
            F(steer)
        });
        return true;
    }
}
