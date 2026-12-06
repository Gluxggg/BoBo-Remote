using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace DualRemote
{
    /// <summary>
    /// Real OS-socket end-to-end remote desktop verification harness:
    ///   Real BoBoHostServer (BoBoCore.dll MF H.264 + BoBo-BWE v9 + GF(2^8) RS-FEC + AES-128-GCM UDP)
    ///     -> Real tools/bobo-netem OS UDP+TCP chaos proxy (real packet drops, burst loss, jitter, bandwidth cliff)
    ///       -> Real BoBoStreamClient (UDP reassembler + RS-FEC/NACK recovery + OWD feedback).
    /// </summary>
    internal static class BoBoNetemE2E
    {
        internal sealed class ScenarioMetrics
        {
            public string Scenario = "";
            public bool Passed;
            public string FailureReason = "";
            public bool UdpActive;
            public double FirstFrameMs;
            public int AssembledFrames;
            public double DeliveredFps;
            public double FrameIntervalP50Ms;
            public double FrameIntervalP95Ms;
            public double FrameIntervalP99Ms;
            public int FreezeOver250Ms;
            public int FecRecovered;
            public int NackRecovered;
            public int DroppedFrames;
            public double RttMs;
            public int EncoderKbps;
            public int RecvKbps;
            public long NetemVideoForwardedPkts;
            public long NetemVideoRandomDrops;
            public long NetemVideoCongestionDrops;
            public long NetemAckForwardedPkts;
            public double NetemMaxQueueDelayMs;
            public double ElapsedSec;
        }

        internal static int Run(string[] args)
        {
            string netemExe = "";
            string presetsCsv = "lan-clean,wifi-random-5pct,wifi-burst-loss,isp-peak-jitter,asymmetric-uplink-spike";
            int durationSec = 4;
            int streamW = 1280;
            int streamH = 720;
            int streamFps = 60;
            int streamBitrateKbps = 12000;
            string reportMd = "";
            string reportJson = "";

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i] ?? "";
                    if (a.StartsWith("--netem-exe=", StringComparison.OrdinalIgnoreCase))
                        netemExe = a.Substring(12).Trim().Trim('"');
                    else if (a.StartsWith("--presets=", StringComparison.OrdinalIgnoreCase))
                        presetsCsv = a.Substring(10).Trim().Trim('"');
                    else if (a.StartsWith("--duration-sec=", StringComparison.OrdinalIgnoreCase))
                    {
                        int d;
                        if (int.TryParse(a.Substring(15).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out d))
                            durationSec = Math.Max(2, Math.Min(30, d));
                    }
                    else if (a.StartsWith("--width=", StringComparison.OrdinalIgnoreCase))
                    {
                        int v;
                        if (int.TryParse(a.Substring(8).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 320 && v <= 3840)
                            streamW = v;
                    }
                    else if (a.StartsWith("--height=", StringComparison.OrdinalIgnoreCase))
                    {
                        int v;
                        if (int.TryParse(a.Substring(9).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 240 && v <= 2160)
                            streamH = v;
                    }
                    else if (a.StartsWith("--fps=", StringComparison.OrdinalIgnoreCase))
                    {
                        int v;
                        if (int.TryParse(a.Substring(6).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 15 && v <= 144)
                            streamFps = v;
                    }
                    else if (a.StartsWith("--bitrate-kbps=", StringComparison.OrdinalIgnoreCase))
                    {
                        int v;
                        if (int.TryParse(a.Substring(15).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 1000 && v <= 100000)
                            streamBitrateKbps = v;
                    }
                    else if (a.StartsWith("--report-md=", StringComparison.OrdinalIgnoreCase))
                        reportMd = a.Substring(12).Trim().Trim('"');
                    else if (a.StartsWith("--report-json=", StringComparison.OrdinalIgnoreCase))
                        reportJson = a.Substring(14).Trim().Trim('"');
                }
            }

            var logSb = new StringBuilder();
            Action<string> emit = delegate(string line)
            {
                logSb.AppendLine(line);
                try { Console.WriteLine(line); } catch { }
            };

            string logPath = Path.Combine(Path.GetTempPath(), "bobo-netem-e2e.log");
            try
            {
                if (string.IsNullOrWhiteSpace(netemExe) || !File.Exists(netemExe))
                {
                    emit("[FAIL] --netem-exe not found: " + netemExe);
                    File.WriteAllText(logPath, logSb.ToString(), new UTF8Encoding(false));
                    return 2;
                }

                string coreErr;
                if (!BoBoCoreInterop.EnsureLoaded(out coreErr))
                {
                    emit("[FAIL] BoBoCore.dll load failed: " + coreErr);
                    File.WriteAllText(logPath, logSb.ToString(), new UTF8Encoding(false));
                    return 3;
                }

                string[] presets = presetsCsv.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                var results = new List<ScenarioMetrics>();
                int failures = 0;

                emit("=== BoBo Remote " + AppUpdater.CurrentVersion + " Real End-to-End (BoBoHostServer -> bobo-netem -> BoBoStreamClient) ===");
                emit("DateUtc: " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture));
                emit("Machine: " + Environment.MachineName + " (" + Environment.OSVersion.VersionString + ", CPU=" + Environment.ProcessorCount + ")");
                emit("DurationPerScenario: " + durationSec + "s");

                for (int i = 0; i < presets.Length; i++)
                {
                    string preset = presets[i].Trim();
                    if (preset.Length == 0) continue;
                    ScenarioMetrics m = RunSingleScenario(netemExe, preset, durationSec, streamW, streamH, streamFps, streamBitrateKbps, emit);
                    results.Add(m);
                    if (!m.Passed) failures++;
                }

                string md = BuildMarkdownReport(results, durationSec);
                emit("");
                emit(md);
                emit(failures == 0 ? "NETEM_E2E_RESULT=ALL_PASSED" : ("NETEM_E2E_RESULT=FAILED(" + failures + ")"));

                if (!string.IsNullOrWhiteSpace(reportMd))
                {
                    string dir = Path.GetDirectoryName(reportMd);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(reportMd, md, new UTF8Encoding(false));
                }
                if (!string.IsNullOrWhiteSpace(reportJson))
                {
                    string dir = Path.GetDirectoryName(reportJson);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    var ser = new JavaScriptSerializer();
                    File.WriteAllText(reportJson, ser.Serialize(results), new UTF8Encoding(false));
                }
                File.WriteAllText(logPath, logSb.ToString(), new UTF8Encoding(false));
                return failures == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                emit("[CRASH] BoBoNetemE2E: " + ex);
                try { File.WriteAllText(logPath, logSb.ToString(), new UTF8Encoding(false)); } catch { }
                return 9;
            }
        }

        private static ScenarioMetrics RunSingleScenario(
            string netemExe, string preset, int durationSec,
            int streamW, int streamH, int streamFps, int streamBitrateKbps,
            Action<string> emit)
        {
            var m = new ScenarioMetrics { Scenario = preset };
            string tmpRoot = Path.Combine(Path.GetTempPath(), "bobo-netem-e2e-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpRoot);
            Process netemProc = null;

            try
            {
                var hostId = new BoBoIdentityStore(Path.Combine(tmpRoot, "host"));
                var clientId = new BoBoIdentityStore(Path.Combine(tmpRoot, "client"));
                hostId.EnsureLoaded();
                clientId.EnsureLoaded();

                using (var hostSrv = new BoBoHostServer(hostId, 0, false))
                {
                    hostSrv.AllowIncomingControl = true;
                    string hostErr;
                    if (!hostSrv.Start(out hostErr) || hostSrv.ListeningPort <= 0 || hostSrv.ListeningUdpPort <= 0)
                    {
                        m.FailureReason = "BoBoHostServer start failed: " + hostErr;
                        emit("[FAIL] " + preset + ": " + m.FailureReason);
                        return m;
                    }

                    int proxyTcp = PickFreeTcpPort();
                    int proxyUdp = PickFreeUdpPort();
                    int adminPort = PickFreeTcpPort();

                    var psi = new ProcessStartInfo
                    {
                        FileName = netemExe,
                        Arguments = string.Format(CultureInfo.InvariantCulture,
                            "-preset {0} -video-from-upstream -tcp-listen 127.0.0.1:{1} -tcp-target 127.0.0.1:{2} -udp-listen 127.0.0.1:{3} -udp-target 127.0.0.1:{4} -admin 127.0.0.1:{5}",
                            preset, proxyTcp, hostSrv.ListeningPort, proxyUdp, hostSrv.ListeningUdpPort, adminPort),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    netemProc = Process.Start(psi);
                    if (netemProc == null || !WaitForAdminReady(adminPort, 4000))
                    {
                        m.FailureReason = "bobo-netem proxy failed to start on admin port " + adminPort;
                        emit("[FAIL] " + preset + ": " + m.FailureReason);
                        return m;
                    }

                    // Pair through real bobo-netem TCP proxy (real TLS 1.2 + 4-digit HMAC PIN)
                    BoBoLocalPairSession pairSess = hostSrv.BeginPairing(120, true, false);
                    Tuple<bool, string, string> pairRes = pairSess != null
                        ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", proxyTcp, pairSess.Pin, clientId, CancellationToken.None).GetAwaiter().GetResult()
                        : Tuple.Create(false, "", "no pair session");
                    if (!pairRes.Item1)
                    {
                        m.FailureReason = "TLS pairing through bobo-netem failed: " + pairRes.Item3;
                        emit("[FAIL] " + preset + ": " + m.FailureReason);
                        return m;
                    }

                    using (var client = new BoBoStreamClient(clientId))
                    using (var startedEvt = new ManualResetEventSlim(false))
                    {
                        var frameTicks = new List<long>(512);
                        object frameGate = new object();
                        long connectStartTicks = Stopwatch.GetTimestamp();
                        long firstFrameTicks = 0;

                        client.StreamStarted += delegate { startedEvt.Set(); };
                        client.RawVideoFrameReceived += delegate(byte[] data, bool isKey, int w, int h)
                        {
                            long now = Stopwatch.GetTimestamp();
                            lock (frameGate)
                            {
                                if (firstFrameTicks == 0) firstFrameTicks = now;
                                frameTicks.Add(now);
                            }
                        };

                        var opts = new BoBoStreamStartOptions
                        {
                            Host = "127.0.0.1",
                            Port = proxyTcp,
                            IsCustomRelay = true,
                            RelayUdpPort = proxyUdp,
                            StrictUdpProxyOnly = true,
                            Width = streamW,
                            Height = streamH,
                            Fps = streamFps,
                            BitrateKbps = streamBitrateKbps,
                            AutoBitrate = true,
                            PreferHevc = false,
                            SuperDisplay = false,
                            ClipboardSync = false
                        };

                        Tuple<bool, string, string> connRes = client.ConnectAndStartStreamAsync(opts, null, CancellationToken.None).GetAwaiter().GetResult();
                        if (!connRes.Item1 || !startedEvt.Wait(6000))
                        {
                            m.FailureReason = "Stream start through bobo-netem failed: " + connRes.Item3;
                            emit("[FAIL] " + preset + ": " + m.FailureReason);
                            return m;
                        }

                        // Wait up to 4s for software/hardware encoder warmup & first frame before counting durationSec
                        var warmupSw = Stopwatch.StartNew();
                        while (warmupSw.ElapsedMilliseconds < 4000 && client.IsConnected)
                        {
                            long ffCheck;
                            lock (frameGate) ffCheck = firstFrameTicks;
                            if (ffCheck != 0 && client.IsUdpActive) break;
                            client.SendRequestKeyframe();
                            Thread.Sleep(100);
                        }

                        var sw = Stopwatch.StartNew();
                        int iter = 0;
                        int kfIntervalMs = streamW <= 640 ? 120 : 70;
                        while (sw.Elapsed.TotalSeconds < durationSec && client.IsConnected)
                        {
                            // Trigger periodic encoded video keyframes so both interactive and headless CI desktops pump
                            // continuous multi-shard H.264 + GF(2^8) RS-FEC UDP traffic across bobo-netem OS sockets.
                            client.SendRequestKeyframe();
                            if ((iter % 6) == 0)
                                client.SendSetClipboardSync(false);
                            iter++;
                            Thread.Sleep(kfIntervalMs);
                        }
                        sw.Stop();
                        m.ElapsedSec = Math.Round(sw.Elapsed.TotalSeconds, 2);

                        // Capture live client + netem OS-socket telemetry before disconnect
                        m.UdpActive = client.IsUdpActive;
                        m.FecRecovered = client.UdpFecRecoveredPackets;
                        m.NackRecovered = client.UdpNackRecoveredPackets;
                        m.DroppedFrames = client.UdpDroppedFrames;
                        m.RttMs = Math.Round(client.LatestRttMs, 1);
                        m.EncoderKbps = client.EncoderBitrateKbps;
                        m.RecvKbps = client.ClientMeasuredRecvKbps;

                        FetchNetemStats(adminPort, m);

                        List<long> snapTicks;
                        long ffTicks;
                        lock (frameGate)
                        {
                            snapTicks = new List<long>(frameTicks);
                            ffTicks = firstFrameTicks;
                        }

                        m.AssembledFrames = snapTicks.Count;
                        m.FirstFrameMs = ffTicks > connectStartTicks
                            ? Math.Round((ffTicks - connectStartTicks) * 1000.0 / Stopwatch.Frequency, 1)
                            : 0.0;
                        m.DeliveredFps = m.ElapsedSec > 0.1 ? Math.Round(m.AssembledFrames / m.ElapsedSec, 1) : 0.0;

                        if (snapTicks.Count >= 2)
                        {
                            var intervals = new List<double>(snapTicks.Count - 1);
                            for (int k = 1; k < snapTicks.Count; k++)
                            {
                                double dtMs = (snapTicks[k] - snapTicks[k - 1]) * 1000.0 / Stopwatch.Frequency;
                                intervals.Add(dtMs);
                                if (dtMs > 250.0) m.FreezeOver250Ms++;
                            }
                            intervals.Sort();
                            m.FrameIntervalP50Ms = Math.Round(Percentile(intervals, 0.50), 1);
                            m.FrameIntervalP95Ms = Math.Round(Percentile(intervals, 0.95), 1);
                            m.FrameIntervalP99Ms = Math.Round(Percentile(intervals, 0.99), 1);
                        }

                        bool isLossyPreset = preset.IndexOf("loss", StringComparison.OrdinalIgnoreCase) >= 0
                            || preset.IndexOf("5pct", StringComparison.OrdinalIgnoreCase) >= 0;
                        long totalNetemVideoDrops = m.NetemVideoRandomDrops + m.NetemVideoCongestionDrops;
                        int minFrames = Environment.ProcessorCount <= 4 ? 4 : 8;
                        bool ok = client.IsConnected
                            && m.UdpActive
                            && m.NetemVideoForwardedPkts >= 20
                            && m.AssembledFrames >= minFrames
                            && (!isLossyPreset || (totalNetemVideoDrops > 0 && (m.FecRecovered + m.NackRecovered) > 0));

                        m.Passed = ok;
                        if (!ok)
                        {
                            m.FailureReason = string.Format(CultureInfo.InvariantCulture,
                                "conn={0} udp={1} netemVidFwd={2} netemVidDrops={3} frames={4} fec={5} nack={6}",
                                client.IsConnected, m.UdpActive, m.NetemVideoForwardedPkts, totalNetemVideoDrops,
                                m.AssembledFrames, m.FecRecovered, m.NackRecovered);
                        }
                        client.Disconnect();
                    }
                }
            }
            catch (Exception ex)
            {
                m.Passed = false;
                m.FailureReason = ex.Message;
            }
            finally
            {
                if (netemProc != null)
                {
                    try { if (!netemProc.HasExited) netemProc.Kill(); } catch { }
                    try { netemProc.Dispose(); } catch { }
                }
                try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true); } catch { }
            }

            emit(string.Format(CultureInfo.InvariantCulture,
                "[{0}] {1,-24} udp={2} ff={3:F0}ms frames={4} ({5:F1}fps) P95={6:F1}ms netemFwd={7} netemDrop={8} fecRec={9} nackRec={10} rtt={11:F1}ms enc={12}kbps {13}",
                m.Passed ? "PASS" : "FAIL",
                m.Scenario, m.UdpActive, m.FirstFrameMs, m.AssembledFrames, m.DeliveredFps,
                m.FrameIntervalP95Ms, m.NetemVideoForwardedPkts,
                m.NetemVideoRandomDrops + m.NetemVideoCongestionDrops,
                m.FecRecovered, m.NackRecovered, m.RttMs, m.EncoderKbps,
                m.Passed ? "" : ("(" + m.FailureReason + ")")));
            return m;
        }

        private static bool WaitForAdminReady(int port, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/stats");
                    req.Timeout = 400;
                    req.Proxy = null;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        if ((int)resp.StatusCode == 200) return true;
                    }
                }
                catch { }
                Thread.Sleep(50);
            }
            return false;
        }

        private static void FetchNetemStats(int adminPort, ScenarioMetrics m)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + adminPort + "/stats");
                req.Timeout = 1500;
                req.Proxy = null;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string json = sr.ReadToEnd();
                    var ser = new JavaScriptSerializer();
                    var root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root == null) return;
                    // With -video-from-upstream: udpReverse = Host->Client (Video), udpForward = Client->Host (ACK/Feedback)
                    object revObj;
                    if (root.TryGetValue("udpReverse", out revObj))
                    {
                        var d = revObj as Dictionary<string, object>;
                        if (d != null)
                        {
                            m.NetemVideoForwardedPkts = BoBoProtocol.GetLong(d, "forwardedPackets", 0);
                            m.NetemVideoRandomDrops = BoBoProtocol.GetLong(d, "randomDrops", 0);
                            m.NetemVideoCongestionDrops = BoBoProtocol.GetLong(d, "congestionDrops", 0);
                            object mq;
                            if (d.TryGetValue("maxQueueDelayMs", out mq) && mq != null)
                                m.NetemMaxQueueDelayMs = Math.Round(Convert.ToDouble(mq, CultureInfo.InvariantCulture), 1);
                        }
                    }
                    object fwdObj;
                    if (root.TryGetValue("udpForward", out fwdObj))
                    {
                        var d = fwdObj as Dictionary<string, object>;
                        if (d != null)
                            m.NetemAckForwardedPkts = BoBoProtocol.GetLong(d, "forwardedPackets", 0);
                    }
                }
            }
            catch { }
        }

        private static double Percentile(List<double> sorted, double p)
        {
            if (sorted == null || sorted.Count == 0) return 0.0;
            int idx = (int)Math.Ceiling(p * sorted.Count) - 1;
            if (idx < 0) idx = 0;
            if (idx >= sorted.Count) idx = sorted.Count - 1;
            return sorted[idx];
        }

        private static int PickFreeTcpPort()
        {
            var ln = new TcpListener(IPAddress.Loopback, 0);
            ln.Start();
            int p = ((IPEndPoint)ln.LocalEndpoint).Port;
            ln.Stop();
            return p;
        }

        private static int PickFreeUdpPort()
        {
            using (var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                return ((IPEndPoint)u.Client.LocalEndPoint).Port;
            }
        }

        private static string BuildMarkdownReport(List<ScenarioMetrics> results, int durationSec)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# BoBo Remote Real OS-Socket End-to-End Network Verification (`" + AppUpdater.CurrentVersion + "`)");
            sb.AppendLine();
            sb.AppendLine("- **Pipeline**: Real `BoBoHostServer` (`BoBoCore.dll` MF H.264 + `BoBo-BWE v9` + `GF(2^8)` RS-FEC + AES-128-GCM UDP) → Real `tools/bobo-netem` OS UDP/TCP Chaos Proxy → Real `BoBoStreamClient`");
            sb.AppendLine("- **Measured At (UTC)**: `" + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) + "`");
            sb.AppendLine("- **Host Machine**: `" + Environment.MachineName + "` (" + Environment.OSVersion.VersionString + ", " + Environment.ProcessorCount + " vCPU)");
            sb.AppendLine("- **Duration per Scenario**: `" + durationSec + "s` (real encrypted UDP media + real OS packet drops + real RS-FEC/NACK recovery)");
            sb.AppendLine();
            sb.AppendLine("| Scenario | Result | UDP Active | First Frame | Assembled Frames | Frame P95 | Netem Video Pkts (Fwd / Drop) | RS-FEC Recovered | NACK Recovered | Live RTT | Max Queue |");
            sb.AppendLine("| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |");
            for (int i = 0; i < results.Count; i++)
            {
                ScenarioMetrics r = results[i];
                long drops = r.NetemVideoRandomDrops + r.NetemVideoCongestionDrops;
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "| `{0}` | {1} | {2} | {3:F0} ms | {4} ({5:F1} fps) | {6:F1} ms | {7} / {8} | {9} | {10} | {11:F1} ms | {12:F1} ms |\r\n",
                    r.Scenario, r.Passed ? "PASS" : "FAIL", r.UdpActive ? "Yes" : "No",
                    r.FirstFrameMs, r.AssembledFrames, r.DeliveredFps, r.FrameIntervalP95Ms,
                    r.NetemVideoForwardedPkts, drops, r.FecRecovered, r.NackRecovered,
                    r.RttMs, r.NetemMaxQueueDelayMs);
            }
            sb.AppendLine();
            sb.AppendLine("> Note: This harness verifies the **complete Windows Host → OS UDP/TCP impairment proxy (`bobo-netem`) → Windows Client** pipeline end-to-end on real sockets, closing the gap between deterministic simulation (`BoBoBweSimulator`) and real-socket verification. Cross-ISP physical two-machine WAN tests remain complementary field validation.");
            return sb.ToString();
        }
    }
}
