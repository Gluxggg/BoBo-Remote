using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DualRemote
{
    internal sealed class SessionQoESummary
    {
        internal string SessionId = "";
        internal string HostTarget = "";
        internal string WinningPath = "unknown";
        internal string Codec = "";
        internal string TerminationReason = "USER_EXIT";
        internal double SignalingMs { get; set; }
        internal double ConnectMs { get; set; }
        internal double FirstFrameMs;
        internal double DurationSec;
        internal int Width;
        internal int Height;
        internal int TargetFps;
        internal double DisplayedFps;
        internal double FrameP50Ms;
        internal double FrameP95Ms;
        internal double FrameP99Ms;
        internal double FrameMaxMs;
        internal int StutterOver50Ms;
        internal int FreezeOver250Ms;
        internal int FecRecovered;
        internal int NackRecovered;
        internal int NetDroppedFrames;
        internal int DecodeDroppedFrames;
        internal double AvgRttMs;
        internal double RttP50Ms;
        internal double RttP95Ms;
        internal double RttP99Ms;
        internal double AvgLossPct;
        internal bool P2pDirect;
        internal int RelaySwitchCount;
        internal double RelaySwitchTotalMs;
        internal int TransportFallbackCount;
        internal bool Chroma444Active;
        internal bool AutoBitrate;
    }

    internal struct FlightEvent
    {
        internal long UtcTicks;
        internal string Category;
        internal string Detail;
    }

    /// <summary>
    /// 隐私友好型本地遥测、Session QoE v2、60 秒环形飞行记录仪与崩溃 MiniDump 捕获：
    /// - 所有数据严格保存在本地 %LOCALAPPDATA%\双端远程，永不静默上传；
    /// - 导出诊断包时自动对 IP 地址与主机名做不可逆短哈希脱敏，便于用户安全反馈排障。
    /// </summary>
    internal static class ConnectionTelemetry
    {
        private const int RingCapacity = 256;
        private const int MaxCrashDumps = 5;
        private static readonly object RingGate = new object();
        private static readonly FlightEvent[] Ring = new FlightEvent[RingCapacity];
        private static int ringHead;
        private static int ringCount;
        private static int crashDumpWritten;
        private static readonly Regex Ipv4Regex = new Regex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.Compiled);
        private static readonly Regex Ipv6Regex = new Regex(@"\b(?:[0-9a-fA-F]{1,4}:){2,7}[0-9a-fA-F]{1,4}\b", RegexOptions.Compiled);

        [DllImport("dbghelp.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MiniDumpWriteDump(
            IntPtr hProcess,
            uint processId,
            IntPtr hFile,
            uint dumpType,
            IntPtr exceptionParam,
            IntPtr userStreamParam,
            IntPtr callbackParam);

        internal static string LogPath
        {
            get { return Path.Combine(RecentStore.DirPath, "sessions.jsonl"); }
        }

        internal static string CrashDirPath
        {
            get { return Path.Combine(RecentStore.DirPath, "crashes"); }
        }

        internal static void RecordFlightEvent(string category, string detail)
        {
            string cat = string.IsNullOrWhiteSpace(category) ? "event" : category.Trim();
            string msg = detail ?? "";
            if (msg.Length > 240) msg = msg.Substring(0, 240);
            lock (RingGate)
            {
                Ring[ringHead] = new FlightEvent
                {
                    UtcTicks = DateTime.UtcNow.Ticks,
                    Category = cat,
                    Detail = msg
                };
                ringHead = (ringHead + 1) % RingCapacity;
                if (ringCount < RingCapacity) ringCount++;
            }
        }

        internal static List<FlightEvent> SnapshotFlightEvents(int maxWindowSec = 60)
        {
            long cutoff = maxWindowSec > 0 ? DateTime.UtcNow.AddSeconds(-maxWindowSec).Ticks : 0L;
            var list = new List<FlightEvent>(RingCapacity);
            lock (RingGate)
            {
                int start = (ringHead - ringCount + RingCapacity) % RingCapacity;
                for (int i = 0; i < ringCount; i++)
                {
                    FlightEvent ev = Ring[(start + i) % RingCapacity];
                    if (cutoff <= 0 || ev.UtcTicks >= cutoff)
                        list.Add(ev);
                }
            }
            return list;
        }

        internal static void RecordSubmitted(string engine, string host, int width, int height,
            int fps, int bitrateKbps, bool hevc, bool abr, string message)
        {
            RecordFlightEvent("submit", (engine ?? "bobo") + " " + width + "x" + height + "@" + fps + " " + bitrateKbps + "k");
            AppendLegacy("submitted", engine, host, width, height, fps, bitrateKbps, hevc, abr, message);
        }

        internal static void RecordFailed(string engine, string host, int width, int height,
            int fps, int bitrateKbps, bool hevc, bool abr, string message)
        {
            RecordFlightEvent("connect_failed", message ?? "");
            AppendLegacy("failed", engine, host, width, height, fps, bitrateKbps, hevc, abr, message);
        }

        internal static void RecordSessionSummary(SessionQoESummary s)
        {
            if (s == null) return;
            RecordFlightEvent("session_end",
                (s.TerminationReason ?? "USER_EXIT") + " dur=" + s.DurationSec.ToString("F1", CultureInfo.InvariantCulture)
                + "s path=" + (s.WinningPath ?? "") + " p99=" + s.FrameP99Ms.ToString("F1", CultureInfo.InvariantCulture) + "ms");
            try
            {
                Directory.CreateDirectory(RecentStore.DirPath);
                string sid = string.IsNullOrEmpty(s.SessionId) ? Guid.NewGuid().ToString("N") : s.SessionId;
                var sb = new StringBuilder(512);
                sb.Append("{");
                sb.Append("\"schema_version\":2,");
                sb.Append("\"state\":\"session_summary\",");
                sb.Append("\"session_id\":\"").Append(Escape(sid)).Append("\",");
                sb.Append("\"target_kind\":\"").Append(TargetKind(s.HostTarget)).Append("\",");
                sb.Append("\"target_hash\":\"").Append(ShortAnonymizeHash(s.HostTarget)).Append("\",");
                sb.Append("\"winning_path\":\"").Append(Escape(s.WinningPath)).Append("\",");
                sb.Append("\"codec\":\"").Append(Escape(s.Codec)).Append("\",");
                sb.Append("\"termination_reason\":\"").Append(Escape(s.TerminationReason)).Append("\",");
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"signaling_ms\":{0:F1},\"connect_ms\":{1:F1},\"first_frame_ms\":{2:F1},\"duration_sec\":{3:F1},",
                    s.SignalingMs, s.ConnectMs, s.FirstFrameMs, s.DurationSec);
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"width\":{0},\"height\":{1},\"target_fps\":{2},\"displayed_fps\":{3:F1},",
                    s.Width, s.Height, s.TargetFps, s.DisplayedFps);
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"frame_p50_ms\":{0:F2},\"frame_p95_ms\":{1:F2},\"frame_p99_ms\":{2:F2},\"frame_max_ms\":{3:F2},",
                    s.FrameP50Ms, s.FrameP95Ms, s.FrameP99Ms, s.FrameMaxMs);
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"stutter_50ms\":{0},\"freeze_250ms\":{1},\"fec_recovered\":{2},\"nack_recovered\":{3},\"net_drops\":{4},\"dec_drops\":{5},",
                    s.StutterOver50Ms, s.FreezeOver250Ms, s.FecRecovered, s.NackRecovered, s.NetDroppedFrames, s.DecodeDroppedFrames);
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"avg_rtt_ms\":{0:F1},\"rtt_p50_ms\":{1:F1},\"rtt_p95_ms\":{2:F1},\"rtt_p99_ms\":{3:F1},\"avg_loss_pct\":{4:F2},\"p2p_direct\":{5},\"relay_switches\":{6},\"relay_switch_ms\":{7:F1},\"transport_fallbacks\":{8},\"chroma444\":{9},\"abr\":{10},",
                    s.AvgRttMs, s.RttP50Ms, s.RttP95Ms, s.RttP99Ms, s.AvgLossPct,
                    s.P2pDirect ? "true" : "false", s.RelaySwitchCount, s.RelaySwitchTotalMs, s.TransportFallbackCount,
                    s.Chroma444Active ? "true" : "false", s.AutoBitrate ? "true" : "false");
                sb.Append("\"app_version\":\"").Append(Escape(AppUpdater.CurrentVersion)).Append("\",");
                sb.Append("\"created_at_utc\":\"").Append(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)).Append("\"");
                sb.Append("}").Append(Environment.NewLine);
                File.AppendAllText(LogPath, sb.ToString(), Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>
        /// 捕获未处理异常并写入轻量 MiniDump + 60 秒飞行记录仪快照（同进程最多写一次，自动保留最近 5 份防止占满磁盘）。
        /// </summary>
        internal static string WriteCrashSnapshot(Exception ex, string sourceTag, bool writeMiniDump = true)
        {
            if (System.Threading.Interlocked.Exchange(ref crashDumpWritten, 1) != 0)
                return "";
            try
            {
                Directory.CreateDirectory(CrashDirPath);
                string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                string reportPath = Path.Combine(CrashDirPath, "crash-" + stamp + ".json");
                RecordFlightEvent("crash", (sourceTag ?? "unhandled") + ": " + (ex != null ? (ex.GetType().Name + " " + ex.Message) : "unknown"));

                var sb = new StringBuilder(2048);
                sb.AppendLine("{");
                sb.AppendLine("  \"schema_version\": 2,");
                sb.AppendLine("  \"app_version\": \"" + Escape(AppUpdater.CurrentVersion) + "\",");
                sb.AppendLine("  \"source\": \"" + Escape(sourceTag) + "\",");
                sb.AppendLine("  \"utc\": \"" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\",");
                sb.AppendLine("  \"exception\": \"" + Escape(SanitizeText(ex != null ? ex.ToString() : "unknown")) + "\",");
                sb.AppendLine("  \"flight_events\": " + SerializeFlightEventsJson(SnapshotFlightEvents(120), true));
                sb.AppendLine("}");
                File.WriteAllText(reportPath, sb.ToString(), new UTF8Encoding(false));

                if (writeMiniDump)
                {
                    string dmpPath = Path.Combine(CrashDirPath, "crash-" + stamp + ".dmp");
                    try
                    {
                        using (var proc = Process.GetCurrentProcess())
                        using (var fs = new FileStream(dmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            // MiniDumpNormal (0x0) + MiniDumpWithThreadInfo (0x1000): compact (<2MB) and actionable
                            MiniDumpWriteDump(proc.Handle, (uint)proc.Id, fs.SafeFileHandle.DangerousGetHandle(), 0x00001000u, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                        }
                    }
                    catch { }
                }

                PruneOldCrashFiles();
                return reportPath;
            }
            catch
            {
                return "";
            }
        }

        internal static void ResetCrashGuardForTest()
        {
            System.Threading.Interlocked.Exchange(ref crashDumpWritten, 0);
        }

        /// <summary>一键导出脱敏诊断包（.zip）：含脱敏会话 QoE、60 秒飞行记录仪、12 场景拥塞仿真基线与系统摘要。</summary>
        internal static string ExportAnonymizedDiagnosticBundle(string outputDirectory = null)
        {
            string outDir = !string.IsNullOrWhiteSpace(outputDirectory)
                ? outputDirectory
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "BoBoDiagnostics");
            Directory.CreateDirectory(outDir);
            string zipPath = Path.Combine(outDir, "bobo-diagnostics-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip");

            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, false))
            {
                WriteZipText(zip, "system-summary.json", BuildSystemSummaryJson());
                WriteZipText(zip, "flight-recorder.json", SerializeFlightEventsJson(SnapshotFlightEvents(300), true));

                List<BweSimResult> simLegacy = BoBoBweSimulator.RunAll12Scenarios();
                List<BweSimResult> simV9 = BoBoBweSimulator.RunAll12ScenariosV9();
                WriteZipText(zip, "bwe-baseline-12.txt",
                    "=== BoBo-BWE v9 vs Legacy v8.2 (12 Canonical Scenarios) ===\r\n"
                    + BoBoBweSimulator.FormatComparisonScorecard(simLegacy, simV9)
                    + "\r\n=== BoBo-BWE v9 Detailed Metrics ===\r\n"
                    + BoBoBweSimulator.FormatScorecard(simV9));

                if (File.Exists(LogPath))
                {
                    string[] lines = File.ReadAllLines(LogPath, Encoding.UTF8);
                    int start = Math.Max(0, lines.Length - 200);
                    var sb = new StringBuilder();
                    for (int i = start; i < lines.Length; i++)
                        sb.AppendLine(SanitizeText(lines[i]));
                    WriteZipText(zip, "sessions-anonymized.jsonl", sb.ToString());
                }

                if (Directory.Exists(CrashDirPath))
                {
                    string[] reports = Directory.GetFiles(CrashDirPath, "crash-*.json");
                    Array.Sort(reports, StringComparer.OrdinalIgnoreCase);
                    int start = Math.Max(0, reports.Length - 3);
                    for (int i = start; i < reports.Length; i++)
                    {
                        try
                        {
                            WriteZipText(zip, "crashes/" + Path.GetFileName(reports[i]), SanitizeText(File.ReadAllText(reports[i], Encoding.UTF8)));
                        }
                        catch { }
                    }
                }
            }
            return zipPath;
        }

        internal static string SanitizeText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = Ipv4Regex.Replace(raw, delegate(Match m) { return "ip4_" + ShortAnonymizeHash(m.Value); });
            s = Ipv6Regex.Replace(s, delegate(Match m) { return "ip6_" + ShortAnonymizeHash(m.Value); });
            return s;
        }

        internal static string ShortAnonymizeHash(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "none";
            try
            {
                using (var sha = SHA256.Create())
                {
                    byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes("bobo-anon-v2:" + value.Trim()));
                    return BitConverter.ToString(h, 0, 4).Replace("-", "").ToLowerInvariant();
                }
            }
            catch { return "anon"; }
        }

        private static string BuildSystemSummaryJson()
        {
            var sb = new StringBuilder(512);
            sb.AppendLine("{");
            sb.AppendLine("  \"schema_version\": 2,");
            sb.AppendLine("  \"app_version\": \"" + Escape(AppUpdater.CurrentVersion) + "\",");
            sb.AppendLine("  \"os_version\": \"" + Escape(Environment.OSVersion.VersionString) + "\",");
            sb.AppendLine("  \"is_64bit\": " + (Environment.Is64BitProcess ? "true" : "false") + ",");
            sb.AppendLine("  \"cpu_count\": " + Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"native_core_loaded\": " + (BoBoCoreInterop.IsLoaded ? "true" : "false") + ",");
            sb.AppendLine("  \"exported_at_utc\": \"" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\"");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string SerializeFlightEventsJson(List<FlightEvent> events, bool sanitize)
        {
            var sb = new StringBuilder(1024);
            sb.Append("[\n");
            for (int i = 0; i < events.Count; i++)
            {
                FlightEvent ev = events[i];
                string detail = sanitize ? SanitizeText(ev.Detail) : (ev.Detail ?? "");
                sb.Append("  {\"utc\":\"")
                  .Append(new DateTime(ev.UtcTicks, DateTimeKind.Utc).ToString("o", CultureInfo.InvariantCulture))
                  .Append("\",\"cat\":\"")
                  .Append(Escape(ev.Category))
                  .Append("\",\"detail\":\"")
                  .Append(Escape(detail))
                  .Append("\"}");
                if (i + 1 < events.Count) sb.Append(",");
                sb.Append("\n");
            }
            sb.Append("]");
            return sb.ToString();
        }

        private static void WriteZipText(ZipArchive zip, string entryName, string content)
        {
            ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
            {
                sw.Write(content ?? "");
            }
        }

        private static void PruneOldCrashFiles()
        {
            try
            {
                string[] files = Directory.GetFiles(CrashDirPath, "crash-*.*");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                int excess = files.Length - (MaxCrashDumps * 2);
                for (int i = 0; i < excess; i++)
                {
                    try { File.Delete(files[i]); } catch { }
                }
            }
            catch { }
        }

        private static void AppendLegacy(string state, string engine, string host, int width, int height,
            int fps, int bitrateKbps, bool hevc, bool abr, string message)
        {
            try
            {
                Directory.CreateDirectory(RecentStore.DirPath);
                string line = "{"
                    + "\"schema_version\":2,"
                    + "\"session_id\":\"" + Guid.NewGuid().ToString("N") + "\","
                    + "\"state\":\"" + Escape(state) + "\","
                    + "\"engine\":\"" + Escape(engine) + "\","
                    + "\"target_kind\":\"" + TargetKind(host) + "\","
                    + "\"target_hash\":\"" + ShortAnonymizeHash(host) + "\","
                    + "\"width\":" + width.ToString(CultureInfo.InvariantCulture) + ","
                    + "\"height\":" + height.ToString(CultureInfo.InvariantCulture) + ","
                    + "\"fps\":" + fps.ToString(CultureInfo.InvariantCulture) + ","
                    + "\"bitrate_kbps\":" + bitrateKbps.ToString(CultureInfo.InvariantCulture) + ","
                    + "\"hevc\":" + (hevc ? "true" : "false") + ","
                    + "\"abr\":" + (abr ? "true" : "false") + ","
                    + "\"message\":\"" + Escape(message) + "\","
                    + "\"created_at_utc\":\"" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\""
                    + "}" + Environment.NewLine;
                File.AppendAllText(LogPath, line, Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string TargetKind(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return "unknown";
            if (host.IndexOf(':') >= 0) return "ipv6_or_hostname";
            if (host.StartsWith("192.168.", StringComparison.OrdinalIgnoreCase)
                || host.StartsWith("10.", StringComparison.OrdinalIgnoreCase)
                || IsRfc1918_172(host))
                return "private_ipv4";
            if (host.StartsWith("100.", StringComparison.OrdinalIgnoreCase)) return "overlay_ipv4";
            return "ipv4_or_hostname";
        }

        private static bool IsRfc1918_172(string host)
        {
            if (string.IsNullOrEmpty(host) || !host.StartsWith("172.", StringComparison.Ordinal)) return false;
            int dot = host.IndexOf('.', 4);
            if (dot <= 4) return false;
            int second;
            return int.TryParse(host.Substring(4, dot - 4), NumberStyles.None, CultureInfo.InvariantCulture, out second)
                && second >= 16 && second <= 31;
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            StringBuilder sb = new StringBuilder(value.Length + 8);
            foreach (char c in value)
            {
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 0x20) sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)c);
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
