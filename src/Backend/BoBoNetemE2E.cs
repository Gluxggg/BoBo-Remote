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
            public string PathMode = "UDP";
            public bool Passed;
            public string FailureReason = "";
            public bool UdpActive;
            public double ConnectMs;
            public double FirstFrameMs;
            public double FailoverMs;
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
            public double RttP50Ms;
            public double RttP95Ms;
            public double RttP99Ms;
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
            string relayExe = "";
            string presetsCsv = "lan-clean,wifi-random-5pct,wifi-burst-loss,isp-peak-jitter,asymmetric-uplink-spike";
            bool includeRelayMatrix = false;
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
                    else if (a.StartsWith("--relay-exe=", StringComparison.OrdinalIgnoreCase))
                    {
                        relayExe = a.Substring(12).Trim().Trim('"');
                        includeRelayMatrix = true;
                    }
                    else if (string.Equals(a, "--include-relay-matrix", StringComparison.OrdinalIgnoreCase))
                        includeRelayMatrix = true;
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

                // Always include UDP-blocked TCP+TLS fallback verification & Happy Eyeballs race when relay matrix is enabled
                if (includeRelayMatrix)
                {
                    ScenarioMetrics udpBlk = RunUdpBlockedTcpFallbackScenario(durationSec, streamW, streamH, streamFps, streamBitrateKbps, emit);
                    results.Add(udpBlk);
                    if (!udpBlk.Passed) failures++;

                    ScenarioMetrics raceM = RunHappyEyeballsRaceScenario(emit);
                    results.Add(raceM);
                    if (!raceM.Passed) failures++;

                    if (!string.IsNullOrWhiteSpace(relayExe) && File.Exists(relayExe))
                    {
                        ScenarioMetrics v8Room = RunV8RelayRoomScenario(relayExe, durationSec, streamW, streamH, streamFps, streamBitrateKbps, emit);
                        results.Add(v8Room);
                        if (!v8Room.Passed) failures++;

                        ScenarioMetrics failoverM = RunRelayFailoverMigrationScenario(relayExe, Math.Max(2, durationSec - 1), streamW, streamH, streamFps, streamBitrateKbps, emit);
                        results.Add(failoverM);
                        if (!failoverM.Passed) failures++;
                    }
                    else
                    {
                        emit("[WARN] --relay-exe not provided or not found; skipped real bobo-relay V8 & failover scenarios.");
                    }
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
                        m.ConnectMs = Math.Round((Stopwatch.GetTimestamp() - connectStartTicks) * 1000.0 / Stopwatch.Frequency, 1);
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
                        double r50, r95, r99;
                        client.GetRttPercentiles(out r50, out r95, out r99);
                        m.RttP50Ms = r50;
                        m.RttP95Ms = r95;
                        m.RttP99Ms = r99;
                        m.PathMode = m.UdpActive ? "P2P/Netem-UDP" : "TCP+TLS";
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

        private static ScenarioMetrics RunUdpBlockedTcpFallbackScenario(
            int durationSec, int streamW, int streamH, int streamFps, int streamBitrateKbps, Action<string> emit)
        {
            var m = new ScenarioMetrics { Scenario = "udp-blocked-tcp-fallback", PathMode = "TCP+TLS" };
            string tmpRoot = Path.Combine(Path.GetTempPath(), "bobo-udpblk-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpRoot);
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
                    if (!hostSrv.Start(out hostErr)) { m.FailureReason = "host start failed: " + hostErr; return m; }
                    BoBoLocalPairSession ps = hostSrv.BeginPairing(120, true, false);
                    Tuple<bool, string, string> pr = BoBoStreamClient.PairWithPinAsync("127.0.0.1", hostSrv.ListeningPort, ps.Pin, clientId, CancellationToken.None).GetAwaiter().GetResult();
                    if (!pr.Item1) { m.FailureReason = "pair failed: " + pr.Item3; return m; }

                    // Point StrictUdpProxyOnly to a blackhole closed UDP port to simulate strict enterprise firewall blocking all UDP
                    int blackholeUdp = PickFreeUdpPort();
                    using (var client = new BoBoStreamClient(clientId))
                    using (var startedEvt = new ManualResetEventSlim(false))
                    {
                        var frameTicks = new List<long>(256);
                        object fg = new object();
                        long tStart = Stopwatch.GetTimestamp();
                        long tFirst = 0;
                        client.StreamStarted += delegate { startedEvt.Set(); };
                        client.RawVideoFrameReceived += delegate(byte[] data, bool isKey, int w, int h)
                        {
                            long now = Stopwatch.GetTimestamp();
                            lock (fg) { if (tFirst == 0) tFirst = now; frameTicks.Add(now); }
                        };
                        var opts = new BoBoStreamStartOptions
                        {
                            Host = "127.0.0.1",
                            Port = hostSrv.ListeningPort,
                            IsCustomRelay = true,
                            RelayUdpPort = blackholeUdp,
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
                        Tuple<bool, string, string> cr = client.ConnectAndStartStreamAsync(opts, null, CancellationToken.None).GetAwaiter().GetResult();
                        m.ConnectMs = Math.Round((Stopwatch.GetTimestamp() - tStart) * 1000.0 / Stopwatch.Frequency, 1);
                        if (!cr.Item1 || !startedEvt.Wait(5000)) { m.FailureReason = "connect failed: " + cr.Item3; emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")"); return m; }

                        var warmBlk = Stopwatch.StartNew();
                        while (warmBlk.ElapsedMilliseconds < 3500 && client.IsConnected)
                        {
                            long ffCheck;
                            lock (fg) ffCheck = tFirst;
                            if (ffCheck != 0) break;
                            client.SendRequestKeyframe();
                            Thread.Sleep(100);
                        }

                        var sw = Stopwatch.StartNew();
                        int runSec = Math.Max(3, durationSec);
                        while (sw.Elapsed.TotalSeconds < runSec && client.IsConnected)
                        {
                            client.SendRequestKeyframe();
                            Thread.Sleep(110);
                        }
                        sw.Stop();
                        m.ElapsedSec = Math.Round(sw.Elapsed.TotalSeconds, 2);
                        m.UdpActive = client.IsUdpActive;
                        m.RttMs = Math.Round(client.LatestRttMs, 1);
                        double r50, r95, r99;
                        client.GetRttPercentiles(out r50, out r95, out r99);
                        m.RttP50Ms = r50; m.RttP95Ms = r95; m.RttP99Ms = r99;

                        List<long> snaps;
                        long ff;
                        lock (fg) { snaps = new List<long>(frameTicks); ff = tFirst; }
                        m.AssembledFrames = snaps.Count;
                        m.FirstFrameMs = ff > tStart ? Math.Round((ff - tStart) * 1000.0 / Stopwatch.Frequency, 1) : 0.0;
                        m.DeliveredFps = m.ElapsedSec > 0.1 ? Math.Round(m.AssembledFrames / m.ElapsedSec, 1) : 0.0;
                        ComputeFrameIntervals(snaps, m);

                        bool ok = client.IsConnected && !client.IsUdpActive && client.IsUdpBlocked && m.AssembledFrames >= 4;
                        m.Passed = ok;
                        if (!ok) m.FailureReason = "conn=" + client.IsConnected + " udp=" + client.IsUdpActive + " blocked=" + client.IsUdpBlocked + " frames=" + m.AssembledFrames;
                        client.Disconnect();
                    }
                }
            }
            catch (Exception ex) { m.FailureReason = ex.Message; }
            finally { try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true); } catch { } }
            emit(string.Format(CultureInfo.InvariantCulture,
                "[{0}] {1,-24} mode={2} conn={3:F0}ms ff={4:F0}ms frames={5} rttP50/95={6:F1}/{7:F1}ms {8}",
                m.Passed ? "PASS" : "FAIL", m.Scenario, m.PathMode, m.ConnectMs, m.FirstFrameMs, m.AssembledFrames, m.RttP50Ms, m.RttP95Ms,
                m.Passed ? "" : ("(" + m.FailureReason + ")")));
            return m;
        }

        private static ScenarioMetrics RunHappyEyeballsRaceScenario(Action<string> emit)
        {
            var m = new ScenarioMetrics { Scenario = "happy-eyeballs-race", PathMode = "Parallel-Race" };
            string tmpRoot = Path.Combine(Path.GetTempPath(), "bobo-race-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpRoot);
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
                    if (!hostSrv.Start(out hostErr)) { m.FailureReason = "host start failed: " + hostErr; return m; }

                    // Candidate 0: unresponsive TCP listener (simulates blackholed primary IP)
                    // Candidate 1: healthy BoBoHostServer (staggered 80ms behind dead primary)
                    var blackhole = new TcpListener(IPAddress.Loopback, 0);
                    blackhole.Start();
                    try
                    {
                        int deadPort = ((IPEndPoint)blackhole.LocalEndpoint).Port;
                        var cands = new List<BoBoEndpointCandidate>
                        {
                            new BoBoEndpointCandidate { Host = "127.0.0.1", Port = deadPort, Category = BoBoEndpointCategory.DirectIPv4, StaggerDelayMs = 0, ProbeTimeoutMs = 3000 },
                            new BoBoEndpointCandidate { Host = "127.0.0.1", Port = hostSrv.ListeningPort, Category = BoBoEndpointCategory.Lan, StaggerDelayMs = 80, ProbeTimeoutMs = 3000 }
                        };
                        BoBoEndpointRaceResult rr = BoBoNetworkIntelligence.RaceEndpointsAsync(
                            cands,
                            async delegate(BoBoEndpointCandidate c, CancellationToken rct)
                            {
                                return await BoBoStreamClient.ProbeHostAsync(c.Host, c.Port, clientId, c.ProbeTimeoutMs, rct).ConfigureAwait(false);
                            },
                            CancellationToken.None).GetAwaiter().GetResult();

                        m.ConnectMs = rr.ElapsedMs;
                        m.FirstFrameMs = rr.ElapsedMs;
                        m.RttMs = rr.Probe != null ? Math.Round(rr.Probe.HandshakeRttMs, 1) : 0.0;
                        m.RttP50Ms = m.RttMs; m.RttP95Ms = m.RttMs; m.RttP99Ms = m.RttMs;
                        bool ok = rr.Winner != null && rr.Winner.Port == hostSrv.ListeningPort && rr.ElapsedMs < 1500.0;
                        m.Passed = ok;
                        if (!ok) m.FailureReason = "winnerPort=" + (rr.Winner != null ? rr.Winner.Port : 0) + " elapsedMs=" + rr.ElapsedMs;
                    }
                    finally { try { blackhole.Stop(); } catch { } }
                }
            }
            catch (Exception ex) { m.FailureReason = ex.Message; }
            finally { try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true); } catch { } }
            emit(string.Format(CultureInfo.InvariantCulture,
                "[{0}] {1,-24} mode={2} raceMs={3:F1}ms (vs 3000ms blackhole) {4}",
                m.Passed ? "PASS" : "FAIL", m.Scenario, m.PathMode, m.ConnectMs, m.Passed ? "" : ("(" + m.FailureReason + ")")));
            return m;
        }

        private static Process StartRealRelayProcess(string relayExe, string region, string isp, out int tcpPort, out int udpPort, out int healthPort, out int stunPort)
        {
            tcpPort = PickFreeTcpPort();
            udpPort = PickFreeUdpPort();
            healthPort = PickFreeTcpPort();
            stunPort = PickFreeUdpPort();
            var psi = new ProcessStartInfo
            {
                FileName = relayExe,
                Arguments = string.Format(CultureInfo.InvariantCulture,
                    "-listen 127.0.0.1:{0} -udp-listen 127.0.0.1:{1} -health-listen 127.0.0.1:{2} -stun-listen 127.0.0.1:{3} -region {4} -isp {5}",
                    tcpPort, udpPort, healthPort, stunPort, region, isp),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            Process p = Process.Start(psi);
            if (p == null || !WaitForRelayHealthReady(healthPort, 4000))
            {
                try { if (p != null && !p.HasExited) p.Kill(); } catch { }
                return null;
            }
            return p;
        }

        private static bool WaitForRelayHealthReady(int healthPort, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + healthPort + "/bobo-relay/health");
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

        private static ScenarioMetrics RunV8RelayRoomScenario(
            string relayExe, int durationSec, int streamW, int streamH, int streamFps, int streamBitrateKbps, Action<string> emit)
        {
            var m = new ScenarioMetrics { Scenario = "v8-relay-room-e2e", PathMode = "V8-Relay-BOP8" };
            string tmpRoot = Path.Combine(Path.GetTempPath(), "bobo-v8relay-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpRoot);
            Process relayProc = null;
            try
            {
                int rTcp, rUdp, rHealth, rStun;
                relayProc = StartRealRelayProcess(relayExe, "cn-east", "bgp", out rTcp, out rUdp, out rHealth, out rStun);
                if (relayProc == null) { m.FailureReason = "bobo-relay start failed"; emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")"); return m; }

                string relayBaseUrl = "http://127.0.0.1:" + rHealth;
                var relayNode = new BoBoCustomRelay
                {
                    Id = "r_e2e_1",
                    Name = "Relay-East",
                    Host = "127.0.0.1",
                    Port = rTcp,
                    HealthUrl = relayBaseUrl + "/bobo-relay/health",
                    Weight = 100
                };

                // Verify real BOPQ UDP probe + health via BoBoRelayScheduler
                BoBoRelayProbeSnapshot snap = BoBoRelayScheduler.ProbeRelayWithTelemetryAsync(
                    relayNode, 2000, 800, BoBoRelaySelectionMode.DynamicLoadBalanced, CancellationToken.None).GetAwaiter().GetResult();
                if (!snap.Reachable || !snap.UdpProbed || !snap.UdpReachable)
                {
                    m.FailureReason = "BOPQ relay probe failed: reach=" + snap.Reachable + " udpProbed=" + snap.UdpProbed + " udpReach=" + snap.UdpReachable;
                    emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")");
                    return m;
                }

                var hostId = new BoBoIdentityStore(Path.Combine(tmpRoot, "host"));
                var clientId = new BoBoIdentityStore(Path.Combine(tmpRoot, "client"));
                hostId.EnsureLoaded();
                clientId.EnsureLoaded();
                BoBoSignalingClient.ResetCircuitBreakerForTest();

                using (var hostSrv = new BoBoHostServer(hostId, 0, false))
                {
                    hostSrv.AllowIncomingControl = true;
                    hostSrv.SetV8SignalingRelays(new List<BoBoCustomRelay> { relayNode });
                    string hostErr;
                    if (!hostSrv.Start(out hostErr)) { m.FailureReason = "host start failed: " + hostErr; emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")"); return m; }

                    // Wait for concurrent Host V8 registration (pace polls at 220ms so anti-enum never triggers)
                    BoBoV8ResolvedPeer resolved = null;
                    var regSw = Stopwatch.StartNew();
                    Thread.Sleep(120);
                    while (regSw.ElapsedMilliseconds < 4000)
                    {
                        var rTuple = BoBoSignalingClient.ResolveByCodeWithFailoverAsync(
                            new List<BoBoCustomRelay> { relayNode }, hostId.DeviceCode, CancellationToken.None).GetAwaiter().GetResult();
                        if (rTuple.Item3 != null && rTuple.Item3.Ok) { resolved = rTuple.Item3; break; }
                        Thread.Sleep(220);
                    }
                    if (resolved == null || !resolved.Ok) { m.FailureReason = "host did not register on V8 relay"; emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")"); return m; }

                    BoBoLocalPairSession ps = hostSrv.BeginPairing(120, true, false);
                    Tuple<bool, string, string> pr = BoBoStreamClient.PairWithPinAsync(
                        "127.0.0.1", rTcp, ps.Pin, clientId, CancellationToken.None, "", "", relayBaseUrl, hostId.DeviceCode).GetAwaiter().GetResult();
                    if (!pr.Item1) { m.FailureReason = "V8 relay TLS pair failed: " + pr.Item3; emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")"); return m; }

                    using (var client = new BoBoStreamClient(clientId))
                    using (var startedEvt = new ManualResetEventSlim(false))
                    {
                        var frameTicks = new List<long>(256);
                        object fg = new object();
                        long tStart = Stopwatch.GetTimestamp();
                        long tFirst = 0;
                        client.StreamStarted += delegate { startedEvt.Set(); };
                        client.RawVideoFrameReceived += delegate(byte[] data, bool isKey, int w, int h)
                        {
                            long now = Stopwatch.GetTimestamp();
                            lock (fg) { if (tFirst == 0) tFirst = now; frameTicks.Add(now); }
                        };
                        var opts = new BoBoStreamStartOptions
                        {
                            Host = "127.0.0.1",
                            Port = rTcp,
                            IsCustomRelay = true,
                            RelayUdpPort = rUdp,
                            StrictUdpProxyOnly = true,
                            V8RelayBaseUrl = relayBaseUrl,
                            V8TargetDeviceCode = hostId.DeviceCode,
                            ExpectedHostNodeId = hostId.NodeId,
                            ExpectedHostThumbprint = hostId.CertThumbprint,
                            Width = streamW,
                            Height = streamH,
                            Fps = streamFps,
                            BitrateKbps = streamBitrateKbps,
                            AutoBitrate = true,
                            PreferHevc = false,
                            SuperDisplay = false,
                            ClipboardSync = false
                        };
                        Tuple<bool, string, string> cr = client.ConnectAndStartStreamAsync(opts, null, CancellationToken.None).GetAwaiter().GetResult();
                        m.ConnectMs = Math.Round((Stopwatch.GetTimestamp() - tStart) * 1000.0 / Stopwatch.Frequency, 1);
                        if (!cr.Item1 || !startedEvt.Wait(6000)) { m.FailureReason = "V8 stream start failed: " + cr.Item3; emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")"); return m; }

                        var warm = Stopwatch.StartNew();
                        while (warm.ElapsedMilliseconds < 3500 && client.IsConnected)
                        {
                            long ffCheck;
                            lock (fg) ffCheck = tFirst;
                            if (ffCheck != 0 && client.IsUdpActive) break;
                            client.SendRequestKeyframe();
                            Thread.Sleep(100);
                        }
                        var sw = Stopwatch.StartNew();
                        while (sw.Elapsed.TotalSeconds < Math.Max(2, durationSec) && client.IsConnected)
                        {
                            client.SendRequestKeyframe();
                            Thread.Sleep(90);
                        }
                        sw.Stop();
                        m.ElapsedSec = Math.Round(sw.Elapsed.TotalSeconds, 2);
                        m.UdpActive = client.IsUdpActive;
                        m.RttMs = Math.Round(client.LatestRttMs, 1);
                        double r50, r95, r99;
                        client.GetRttPercentiles(out r50, out r95, out r99);
                        m.RttP50Ms = r50; m.RttP95Ms = r95; m.RttP99Ms = r99;

                        // Confirm V8 UDP room capacity accounting was truthfully >0 while active
                        BoBoRelayProbeSnapshot midSnap = BoBoRelayScheduler.ProbeRelayWithTelemetryAsync(
                            relayNode, 1500, 600, BoBoRelaySelectionMode.DynamicLoadBalanced, CancellationToken.None).GetAwaiter().GetResult();

                        List<long> snaps;
                        long ff;
                        lock (fg) { snaps = new List<long>(frameTicks); ff = tFirst; }
                        m.AssembledFrames = snaps.Count;
                        m.FirstFrameMs = ff > tStart ? Math.Round((ff - tStart) * 1000.0 / Stopwatch.Frequency, 1) : 0.0;
                        m.DeliveredFps = m.ElapsedSec > 0.1 ? Math.Round(m.AssembledFrames / m.ElapsedSec, 1) : 0.0;
                        ComputeFrameIntervals(snaps, m);

                        bool ok = client.IsConnected && m.UdpActive && m.AssembledFrames >= 4 && midSnap.ActiveUdpSessions >= 1;
                        m.Passed = ok;
                        if (!ok) m.FailureReason = "conn=" + client.IsConnected + " udp=" + m.UdpActive + " frames=" + m.AssembledFrames + " relayUdpSess=" + midSnap.ActiveUdpSessions;
                        client.Disconnect();
                    }
                }
            }
            catch (Exception ex) { m.FailureReason = ex.Message; }
            finally
            {
                if (relayProc != null) { try { if (!relayProc.HasExited) relayProc.Kill(); } catch { } try { relayProc.Dispose(); } catch { } }
                try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true); } catch { }
            }
            emit(string.Format(CultureInfo.InvariantCulture,
                "[{0}] {1,-24} mode={2} conn={3:F0}ms ff={4:F0}ms frames={5} udp={6} rttP50/95={7:F1}/{8:F1}ms {9}",
                m.Passed ? "PASS" : "FAIL", m.Scenario, m.PathMode, m.ConnectMs, m.FirstFrameMs, m.AssembledFrames, m.UdpActive, m.RttP50Ms, m.RttP95Ms,
                m.Passed ? "" : ("(" + m.FailureReason + ")")));
            return m;
        }

        private static ScenarioMetrics RunRelayFailoverMigrationScenario(
            string relayExe, int durationSec, int streamW, int streamH, int streamFps, int streamBitrateKbps, Action<string> emit)
        {
            var m = new ScenarioMetrics { Scenario = "relay-failover-migration", PathMode = "V8-Failover" };
            string tmpRoot = Path.Combine(Path.GetTempPath(), "bobo-failover-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpRoot);
            Process relayA = null;
            Process relayB = null;
            try
            {
                int aTcp, aUdp, aHealth, aStun;
                int bTcp, bUdp, bHealth, bStun;
                relayA = StartRealRelayProcess(relayExe, "cn-north", "ct", out aTcp, out aUdp, out aHealth, out aStun);
                relayB = StartRealRelayProcess(relayExe, "cn-south", "bgp", out bTcp, out bUdp, out bHealth, out bStun);
                if (relayA == null || relayB == null) { m.FailureReason = "failed to start dual bobo-relay instances"; return m; }

                string urlA = "http://127.0.0.1:" + aHealth;
                string urlB = "http://127.0.0.1:" + bHealth;
                var nodeA = new BoBoCustomRelay { Id = "rel_a", Name = "Relay-A", Host = "127.0.0.1", Port = aTcp, HealthUrl = urlA + "/bobo-relay/health", Weight = 100 };
                var nodeB = new BoBoCustomRelay { Id = "rel_b", Name = "Relay-B", Host = "127.0.0.1", Port = bTcp, HealthUrl = urlB + "/bobo-relay/health", Weight = 100 };

                var hostId = new BoBoIdentityStore(Path.Combine(tmpRoot, "host"));
                var clientId = new BoBoIdentityStore(Path.Combine(tmpRoot, "client"));
                hostId.EnsureLoaded();
                clientId.EnsureLoaded();
                BoBoSignalingClient.ResetCircuitBreakerForTest();

                using (var hostSrv = new BoBoHostServer(hostId, 0, false))
                {
                    hostSrv.AllowIncomingControl = true;
                    hostSrv.SetV8SignalingRelays(new List<BoBoCustomRelay> { nodeA, nodeB });
                    string hostErr;
                    if (!hostSrv.Start(out hostErr)) { m.FailureReason = "host start failed: " + hostErr; emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")"); return m; }

                    // Wait for Host concurrent workers to register on BOTH Relay A and Relay B
                    var regSw = Stopwatch.StartNew();
                    bool bothReady = false;
                    Thread.Sleep(120);
                    while (regSw.ElapsedMilliseconds < 4000)
                    {
                        var rA = BoBoSignalingClient.ResolveByCodeAsync(urlA, hostId.DeviceCode, CancellationToken.None).GetAwaiter().GetResult();
                        var rB = BoBoSignalingClient.ResolveByCodeAsync(urlB, hostId.DeviceCode, CancellationToken.None).GetAwaiter().GetResult();
                        if (rA.Ok && rB.Ok) { bothReady = true; break; }
                        Thread.Sleep(220);
                    }
                    if (!bothReady) { m.FailureReason = "host did not register on both Relay A and Relay B"; emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")"); return m; }

                    BoBoLocalPairSession ps = hostSrv.BeginPairing(120, true, false);
                    Tuple<bool, string, string> pr = BoBoStreamClient.PairWithPinAsync(
                        "127.0.0.1", aTcp, ps.Pin, clientId, CancellationToken.None, "", "", urlA, hostId.DeviceCode).GetAwaiter().GetResult();
                    if (!pr.Item1) { m.FailureReason = "pair on Relay A failed: " + pr.Item3; emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")"); return m; }

                    // Phase 1: Establish active stream on Relay A
                    int framesOnA = 0;
                    using (var clientA = new BoBoStreamClient(clientId))
                    using (var startedA = new ManualResetEventSlim(false))
                    {
                        clientA.StreamStarted += delegate { startedA.Set(); };
                        clientA.RawVideoFrameReceived += delegate { Interlocked.Increment(ref framesOnA); };
                        var optsA = new BoBoStreamStartOptions
                        {
                            Host = "127.0.0.1", Port = aTcp, IsCustomRelay = true, RelayUdpPort = aUdp, StrictUdpProxyOnly = true,
                            V8RelayBaseUrl = urlA, V8TargetDeviceCode = hostId.DeviceCode,
                            ExpectedHostNodeId = hostId.NodeId, ExpectedHostThumbprint = hostId.CertThumbprint,
                            Width = streamW, Height = streamH, Fps = streamFps, BitrateKbps = streamBitrateKbps, AutoBitrate = true,
                            PreferHevc = false, SuperDisplay = false, ClipboardSync = false
                        };
                        var crA = clientA.ConnectAndStartStreamAsync(optsA, null, CancellationToken.None).GetAwaiter().GetResult();
                        if (!crA.Item1 || !startedA.Wait(5000)) { m.FailureReason = "Relay A start failed: " + crA.Item3; emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")"); return m; }
                        var wA = Stopwatch.StartNew();
                        while (wA.ElapsedMilliseconds < 4000 && Volatile.Read(ref framesOnA) < 2) { clientA.SendRequestKeyframe(); Thread.Sleep(90); }

                        // Kill Relay A hard to simulate mid-session VPS outage!
                        long failoverStartTicks = Stopwatch.GetTimestamp();
                        try { relayA.Kill(); relayA.WaitForExit(1500); } catch { }
                        clientA.Disconnect();

                        // Scheduler ranks store -> detects Relay A unreachable -> picks Relay B -> establishes V8 room on Relay B!
                        var store = new BoBoRelayStore();
                        store.Relays.Add(nodeA);
                        store.Relays.Add(nodeB);
                        var ranked = BoBoRelayScheduler.ProbeAndRankAllAsync(store, 1200, CancellationToken.None).GetAwaiter().GetResult();
                        BoBoRelayProbeSnapshot snapA = null, snapB = null;
                        for (int i = 0; i < ranked.Count; i++)
                        {
                            if (ranked[i].Relay.Id == "rel_a") snapA = ranked[i];
                            if (ranked[i].Relay.Id == "rel_b") snapB = ranked[i];
                        }
                        bool schedMigrate = BoBoRelayScheduler.ShouldMigrateActiveRelay(snapA, snapB, BoBoRelaySelectionMode.DynamicLoadBalanced);
                        if (!schedMigrate || snapB == null || !snapB.Reachable)
                        {
                            m.FailureReason = "scheduler failed to pick Relay B after Relay A crash";
                            return m;
                        }

                        // Re-establish encrypted stream on Relay B with identity pinning
                        using (var clientB = new BoBoStreamClient(clientId))
                        using (var startedB = new ManualResetEventSlim(false))
                        {
                            var bTicks = new List<long>(128);
                            object bg = new object();
                            long bFirst = 0;
                            clientB.StreamStarted += delegate { startedB.Set(); };
                            clientB.RawVideoFrameReceived += delegate
                            {
                                long now = Stopwatch.GetTimestamp();
                                lock (bg) { if (bFirst == 0) bFirst = now; bTicks.Add(now); }
                            };
                            var optsB = new BoBoStreamStartOptions
                            {
                                Host = "127.0.0.1", Port = bTcp, IsCustomRelay = true, RelayUdpPort = bUdp, StrictUdpProxyOnly = true,
                                V8RelayBaseUrl = urlB, V8TargetDeviceCode = hostId.DeviceCode,
                                ExpectedHostNodeId = hostId.NodeId, ExpectedHostThumbprint = hostId.CertThumbprint,
                                Width = streamW, Height = streamH, Fps = streamFps, BitrateKbps = streamBitrateKbps, AutoBitrate = true,
                                PreferHevc = false, SuperDisplay = false, ClipboardSync = false
                            };
                            var crB = clientB.ConnectAndStartStreamAsync(optsB, null, CancellationToken.None).GetAwaiter().GetResult();
                            m.ConnectMs = Math.Round((Stopwatch.GetTimestamp() - failoverStartTicks) * 1000.0 / Stopwatch.Frequency, 1);
                            if (!crB.Item1 || !startedB.Wait(5000)) { m.FailureReason = "Relay B failover start failed: " + crB.Item3; emit("[FAIL] " + m.Scenario + " (" + m.FailureReason + ")"); return m; }

                            var warmB = Stopwatch.StartNew();
                            while (warmB.ElapsedMilliseconds < 3500 && clientB.IsConnected)
                            {
                                long ffCheck;
                                lock (bg) ffCheck = bFirst;
                                if (ffCheck != 0 && clientB.IsUdpActive) break;
                                clientB.SendRequestKeyframe();
                                Thread.Sleep(100);
                            }

                            var swB = Stopwatch.StartNew();
                            while (swB.Elapsed.TotalSeconds < Math.Max(2, durationSec) && clientB.IsConnected)
                            {
                                clientB.SendRequestKeyframe();
                                Thread.Sleep(90);
                            }
                            swB.Stop();
                            m.ElapsedSec = Math.Round(swB.Elapsed.TotalSeconds, 2);
                            m.UdpActive = clientB.IsUdpActive;
                            m.RttMs = Math.Round(clientB.LatestRttMs, 1);
                            double r50, r95, r99;
                            clientB.GetRttPercentiles(out r50, out r95, out r99);
                            m.RttP50Ms = r50; m.RttP95Ms = r95; m.RttP99Ms = r99;

                            List<long> snaps;
                            long ffB;
                            lock (bg) { snaps = new List<long>(bTicks); ffB = bFirst; }
                            m.AssembledFrames = snaps.Count;
                            m.FailoverMs = ffB > failoverStartTicks ? Math.Round((ffB - failoverStartTicks) * 1000.0 / Stopwatch.Frequency, 1) : 0.0;
                            m.FirstFrameMs = m.FailoverMs;
                            m.DeliveredFps = m.ElapsedSec > 0.1 ? Math.Round(m.AssembledFrames / m.ElapsedSec, 1) : 0.0;
                            ComputeFrameIntervals(snaps, m);

                            bool ok = framesOnA >= 1 && clientB.IsConnected && m.UdpActive && m.AssembledFrames >= 3 && m.FailoverMs > 0.0;
                            m.Passed = ok;
                            if (!ok) m.FailureReason = "framesA=" + framesOnA + " framesB=" + m.AssembledFrames + " udpB=" + m.UdpActive + " failoverMs=" + m.FailoverMs;
                            clientB.Disconnect();
                        }
                    }
                }
            }
            catch (Exception ex) { m.FailureReason = ex.Message; }
            finally
            {
                if (relayA != null) { try { if (!relayA.HasExited) relayA.Kill(); } catch { } try { relayA.Dispose(); } catch { } }
                if (relayB != null) { try { if (!relayB.HasExited) relayB.Kill(); } catch { } try { relayB.Dispose(); } catch { } }
                try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true); } catch { }
            }
            emit(string.Format(CultureInfo.InvariantCulture,
                "[{0}] {1,-24} mode={2} failoverMs={3:F0}ms framesB={4} udp={5} rttP50/95={6:F1}/{7:F1}ms {8}",
                m.Passed ? "PASS" : "FAIL", m.Scenario, m.PathMode, m.FailoverMs, m.AssembledFrames, m.UdpActive, m.RttP50Ms, m.RttP95Ms,
                m.Passed ? "" : ("(" + m.FailureReason + ")")));
            return m;
        }

        private static void ComputeFrameIntervals(List<long> snapTicks, ScenarioMetrics m)
        {
            if (snapTicks == null || snapTicks.Count < 2) return;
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

        private static string BuildMarkdownReport(List<ScenarioMetrics> results, int durationSec)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# BoBo Remote Real OS-Socket End-to-End Network Verification (`" + AppUpdater.CurrentVersion + "`)");
            sb.AppendLine();
            sb.AppendLine("- **Pipeline**: Real `BoBoHostServer` (`BoBoCore.dll` MF H.264 + `BoBo-BWE v9` + `GF(2^8)` RS-FEC + AES-128-GCM UDP) → Real `tools/bobo-netem` / `tools/bobo-relay` OS UDP+TCP Sockets → Real `BoBoStreamClient` (`BoBoNetworkIntelligence`)");
            sb.AppendLine("- **Measured At (UTC)**: `" + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) + "`");
            sb.AppendLine("- **Host Machine**: `" + Environment.MachineName + "` (" + Environment.OSVersion.VersionString + ", " + Environment.ProcessorCount + " vCPU)");
            sb.AppendLine("- **Duration per Scenario**: `" + durationSec + "s` (real encrypted UDP/TCP media + real OS drops + real V8 relay & failover)");
            sb.AppendLine();
            sb.AppendLine("| Scenario | Path Mode | Result | Connect / First Frame | Assembled Frames | Frame P95 | Netem Video (Fwd / Drop) | RS-FEC / NACK | RTT P50 / P95 / P99 | Failover / MaxQ |");
            sb.AppendLine("| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |");
            for (int i = 0; i < results.Count; i++)
            {
                ScenarioMetrics r = results[i];
                long drops = r.NetemVideoRandomDrops + r.NetemVideoCongestionDrops;
                string extraCol = r.FailoverMs > 0.1
                    ? string.Format(CultureInfo.InvariantCulture, "Failover {0:F0} ms", r.FailoverMs)
                    : string.Format(CultureInfo.InvariantCulture, "Q {0:F1} ms", r.NetemMaxQueueDelayMs);
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "| `{0}` | {1} | {2} | {3:F0} / {4:F0} ms | {5} ({6:F1} fps) | {7:F1} ms | {8} / {9} | {10} / {11} | {12:F1} / {13:F1} / {14:F1} ms | {15} |\r\n",
                    r.Scenario, r.PathMode, r.Passed ? "PASS" : "FAIL",
                    r.ConnectMs, r.FirstFrameMs, r.AssembledFrames, r.DeliveredFps, r.FrameIntervalP95Ms,
                    r.NetemVideoForwardedPkts, drops, r.FecRecovered, r.NackRecovered,
                    r.RttP50Ms, r.RttP95Ms, r.RttP99Ms, extraCol);
            }
            sb.AppendLine();
            sb.AppendLine("> Note: This harness verifies the **complete Windows Host → OS UDP/TCP impairment proxy (`bobo-netem`) / multi-tenant Go relay (`bobo-relay`) → Windows Client** pipeline end-to-end on real sockets (including P50/P95/P99 RTT, connect-to-first-frame, UDP-blocked TCP+TLS fallback, Happy Eyeballs racing, and live V8 relay failover). Cross-ISP physical two-machine WAN tests remain complementary field validation.");
            return sb.ToString();
        }
    }
}
