using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DualRemote
{
    /// <summary>
    /// V7.6 Windows SYSTEM 服务与 Winlogon 安全桌面命名管道桥接：
    /// 1) BoBoRemoteService (--service) 运行在 NT AUTHORITY\SYSTEM，监听 Console 会话切换并拉起同会话 SYSTEM Helper；
    /// 2) --desktop-helper (--session=&lt;sid&gt;) 在活动桌面会话中运行采编引擎与独立无 HWND 输入线程，自动跟随 Default &lt;-&gt; Winlogon &lt;-&gt; UAC 切换并支持 sas.dll!SendSAS(FALSE)；
    /// 3) BoBoSecureDesktopBridge 自动优先连接本地 SYSTEM Helper（可用时全程零切换中断），不可用时无缝回退至进程内直连。
    /// </summary>
    internal static class BoBoSystemService
    {
        internal const string ServiceName = "BoBoRemoteService";
        internal const string ServiceDisplayName = "BoBo 远程桌面安全桌面与锁屏穿透服务";
        internal const string ServiceDescription = "允许在 Windows 锁屏界面 (Winlogon)、Ctrl+Alt+Del 凭证界面及 UAC 提权窗口下持续采集画面、注入键鼠输入并发送安全注意序列 (SAS)。";
        internal const string PipeNamePrefix = "BoBoRemote.DesktopHelper.";

        private const int ConnectTimeoutMs = 950;
        private const int RpcTimeoutMs = 4500;
        private const int MaxFrameBytes = 16 * 1024 * 1024;

        internal static string GetPipeNameForSession(int sessionId)
        {
            return PipeNamePrefix + sessionId;
        }

        internal static bool IsRunningAsSystem()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id != null && id.User != null)
                    {
                        var sys = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                        return id.User.Equals(sys);
                    }
                }
            }
            catch { }
            return false;
        }

        internal static bool IsProcessElevated()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id == null) return false;
                    var principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsServiceInstalled()
        {
            try
            {
                using (var sc = new ServiceController(ServiceName))
                {
                    return (int)sc.Status >= 0;
                }
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsServiceRunning()
        {
            try
            {
                using (var sc = new ServiceController(ServiceName))
                {
                    return sc.Status == ServiceControllerStatus.Running;
                }
            }
            catch
            {
                return false;
            }
        }

        internal static string GetProgramFilesRoot64()
        {
            try
            {
                string pf64 = Environment.GetEnvironmentVariable("ProgramW6432");
                if (!string.IsNullOrWhiteSpace(pf64)) return pf64.Trim();
            }
            catch { }
            return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        }

        internal static string GetProtectedRootDirectory()
        {
            return Path.Combine(GetProgramFilesRoot64(), "BoBoRemote");
        }

        internal static string GetProtectedServiceDirectory()
        {
            return Path.Combine(GetProtectedRootDirectory(), "Service");
        }

        internal static string GetProtectedServiceExePath()
        {
            return Path.Combine(GetProtectedServiceDirectory(), "BoBo远程.exe");
        }

        internal static string GetProtectedServiceCoreDllPath()
        {
            return Path.Combine(GetProtectedServiceDirectory(), "BoBoCore.dll");
        }

        internal static string GetProtectedServiceAuthFilePath()
        {
            return Path.Combine(GetProtectedServiceDirectory(), "service-auth.cfg");
        }

        internal sealed class ServiceAuthGrant
        {
            internal string ClientPath = "";
            internal string ClientSha256 = "";
            internal string GrantId = "";
            internal string GrantSecret = "";
            internal bool Revoked;
            internal long LastWriteUtcTicks;

            internal bool IsValidForAuth()
            {
                return !Revoked
                    && !string.IsNullOrWhiteSpace(GrantId)
                    && !string.IsNullOrWhiteSpace(GrantSecret)
                    && GrantSecret.Length >= 32;
            }
        }

        private static readonly object testGrantsGate = new object();
        private static readonly Dictionary<string, ServiceAuthGrant> inProcessTestGrants =
            new Dictionary<string, ServiceAuthGrant>(StringComparer.OrdinalIgnoreCase);

        private static readonly object imageHashCacheGate = new object();
        private static string cachedHashPath = "";
        private static long cachedHashLen = -1;
        private static long cachedHashWriteTicks = -1;
        private static string cachedHashSha256 = "";

        private static readonly object svcExeHashCacheGate = new object();
        private static long cachedSvcExeLen = -1;
        private static long cachedSvcExeWriteTicks = -1;
        private static string cachedSvcExeSha256 = "";
        private static readonly object clientExeHashCacheGate = new object();
        private static string cachedClientExePath = "";
        private static long cachedClientExeLen = -1;
        private static long cachedClientExeWriteTicks = -1;
        private static string cachedClientExeSha256 = "";

        private static void RegisterInProcessTestGrant(string pipeName, ServiceAuthGrant grant)
        {
            if (string.IsNullOrWhiteSpace(pipeName)) return;
            lock (testGrantsGate)
            {
                if (grant == null) inProcessTestGrants.Remove(pipeName);
                else inProcessTestGrants[pipeName] = grant;
            }
        }

        private static ServiceAuthGrant TryGetInProcessTestGrant(string pipeName)
        {
            if (string.IsNullOrWhiteSpace(pipeName)) return null;
            lock (testGrantsGate)
            {
                ServiceAuthGrant g;
                return inProcessTestGrants.TryGetValue(pipeName, out g) ? g : null;
            }
        }

        internal static string ComputeFileSha256HexSafe(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return "";
            try
            {
                var fi = new FileInfo(filePath);
                if (!fi.Exists) return "";
                long len = fi.Length;
                long writeTicks = fi.LastWriteTimeUtc.Ticks;
                lock (imageHashCacheGate)
                {
                    if (string.Equals(cachedHashPath, filePath, StringComparison.OrdinalIgnoreCase) &&
                        cachedHashLen == len && cachedHashWriteTicks == writeTicks &&
                        !string.IsNullOrEmpty(cachedHashSha256))
                    {
                        return cachedHashSha256;
                    }
                }
                string hex;
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var sha = SHA256.Create())
                {
                    byte[] h = sha.ComputeHash(fs);
                    var sb = new StringBuilder(64);
                    for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
                    hex = sb.ToString();
                }
                lock (imageHashCacheGate)
                {
                    cachedHashPath = filePath;
                    cachedHashLen = len;
                    cachedHashWriteTicks = writeTicks;
                    cachedHashSha256 = hex;
                }
                return hex;
            }
            catch
            {
                return "";
            }
        }

        private static string GetProtectedServiceExeSha256Cached(string protectedSvcExe)
        {
            if (string.IsNullOrWhiteSpace(protectedSvcExe)) return "";
            try
            {
                var fi = new FileInfo(protectedSvcExe);
                if (!fi.Exists) return "";
                long len = fi.Length;
                long writeTicks = fi.LastWriteTimeUtc.Ticks;
                lock (svcExeHashCacheGate)
                {
                    if (cachedSvcExeLen == len && cachedSvcExeWriteTicks == writeTicks && !string.IsNullOrEmpty(cachedSvcExeSha256))
                        return cachedSvcExeSha256;
                }
                string hex = ComputeFileSha256HexSafe(protectedSvcExe);
                if (!string.IsNullOrEmpty(hex))
                {
                    lock (svcExeHashCacheGate)
                    {
                        cachedSvcExeLen = len;
                        cachedSvcExeWriteTicks = writeTicks;
                        cachedSvcExeSha256 = hex;
                    }
                }
                return hex;
            }
            catch
            {
                return "";
            }
        }

        private static string GetClientExeSha256Cached(string clientExePath)
        {
            if (string.IsNullOrWhiteSpace(clientExePath)) return "";
            try
            {
                string norm = NormalizeCanonicalExePath(clientExePath);
                var fi = new FileInfo(norm);
                if (!fi.Exists) return "";
                long len = fi.Length;
                long writeTicks = fi.LastWriteTimeUtc.Ticks;
                lock (clientExeHashCacheGate)
                {
                    if (string.Equals(cachedClientExePath, norm, StringComparison.OrdinalIgnoreCase) &&
                        cachedClientExeLen == len && cachedClientExeWriteTicks == writeTicks &&
                        !string.IsNullOrEmpty(cachedClientExeSha256))
                    {
                        return cachedClientExeSha256;
                    }
                }
                string hex = ComputeFileSha256HexSafe(norm);
                if (!string.IsNullOrEmpty(hex))
                {
                    lock (clientExeHashCacheGate)
                    {
                        cachedClientExePath = norm;
                        cachedClientExeLen = len;
                        cachedClientExeWriteTicks = writeTicks;
                        cachedClientExeSha256 = hex;
                    }
                }
                return hex;
            }
            catch
            {
                return "";
            }
        }

        internal static string NormalizeCanonicalExePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string trimmed = path.Trim().Trim('"');
                if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal))
                    trimmed = trimmed.Substring(4);
                return Path.GetFullPath(trimmed);
            }
            catch
            {
                return (path ?? "").Trim().Trim('"');
            }
        }

        private static string ResolveFinalFilePath(string path)
        {
            string norm = NormalizeCanonicalExePath(path);
            if (string.IsNullOrEmpty(norm)) return "";
            try
            {
                using (SafeFileHandle h = CreateFileW(norm, FileAccessReadAttributes, FileShareAll, IntPtr.Zero, OpenExisting, 0u, IntPtr.Zero))
                {
                    if (h != null && !h.IsInvalid)
                    {
                        var sb = new StringBuilder(1024);
                        uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, VolumeNameDos);
                        if (n > 0 && n < sb.Capacity)
                        {
                            return NormalizeCanonicalExePath(sb.ToString(0, (int)n));
                        }
                    }
                }
            }
            catch { }
            return norm;
        }

        private static FileSecurity BuildProtectedAuthFileSecurity(SecurityIdentifier allowedConsoleSid)
        {
            var fs = new FileSecurity();
            fs.SetAccessRuleProtection(true, false);
            var sys = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            fs.AddAccessRule(new FileSystemAccessRule(sys, FileSystemRights.FullControl, AccessControlType.Allow));
            fs.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
            if (allowedConsoleSid != null)
            {
                fs.AddAccessRule(new FileSystemAccessRule(allowedConsoleSid, FileSystemRights.Read | FileSystemRights.Synchronize, AccessControlType.Allow));
            }
            return fs;
        }

        private static void WriteProtectedServiceAuthGrant(string authFilePath, ServiceAuthGrant grant, SecurityIdentifier allowedConsoleSid)
        {
            if (string.IsNullOrWhiteSpace(authFilePath) || grant == null) return;
            string body = string.Join("\r\n", new string[]
            {
                "version=1",
                "clientPath=" + NormalizeCanonicalExePath(grant.ClientPath),
                "clientSha256=" + (grant.ClientSha256 ?? "").Trim().ToLowerInvariant(),
                "grantId=" + (grant.GrantId ?? "").Trim().ToLowerInvariant(),
                "grantSecret=" + (grant.GrantSecret ?? "").Trim().ToLowerInvariant(),
                "revoked=" + (grant.Revoked ? "1" : "0")
            });
            string tmp = authFilePath + ".tmp";
            File.WriteAllText(tmp, body, new UTF8Encoding(false));
            try { File.SetAccessControl(tmp, BuildProtectedAuthFileSecurity(allowedConsoleSid)); } catch { }
            if (File.Exists(authFilePath)) File.Delete(authFilePath);
            File.Move(tmp, authFilePath);
            try { File.SetAccessControl(authFilePath, BuildProtectedAuthFileSecurity(allowedConsoleSid)); } catch { }
        }

        private static void SyncServiceAuthFileConsoleUserAcl(SecurityIdentifier allowedConsoleSid)
        {
            if (allowedConsoleSid == null) return;
            try
            {
                string authFile = GetProtectedServiceAuthFilePath();
                if (File.Exists(authFile))
                {
                    File.SetAccessControl(authFile, BuildProtectedAuthFileSecurity(allowedConsoleSid));
                }
            }
            catch { }
        }

        internal static ServiceAuthGrant TryLoadServiceAuthGrant(string authFilePath = null)
        {
            string path = string.IsNullOrWhiteSpace(authFilePath) ? GetProtectedServiceAuthFilePath() : authFilePath;
            try
            {
                if (!File.Exists(path)) return null;
                var fi = new FileInfo(path);
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                var grant = new ServiceAuthGrant { LastWriteUtcTicks = fi.LastWriteTimeUtc.Ticks };
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = (lines[i] ?? "").Trim();
                    if (line.Length == 0) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    if (string.Equals(k, "clientPath", StringComparison.OrdinalIgnoreCase)) grant.ClientPath = NormalizeCanonicalExePath(v);
                    else if (string.Equals(k, "clientSha256", StringComparison.OrdinalIgnoreCase)) grant.ClientSha256 = v.ToLowerInvariant();
                    else if (string.Equals(k, "grantId", StringComparison.OrdinalIgnoreCase)) grant.GrantId = v.ToLowerInvariant();
                    else if (string.Equals(k, "grantSecret", StringComparison.OrdinalIgnoreCase)) grant.GrantSecret = v.ToLowerInvariant();
                    else if (string.Equals(k, "revoked", StringComparison.OrdinalIgnoreCase)) grant.Revoked = (v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase));
                }
                return grant;
            }
            catch
            {
                return null;
            }
        }

        internal static byte[] ComputePipeAuthProof(string grantSecret, byte[] nonce, uint clientPid, uint clientSessionId)
        {
            if (string.IsNullOrEmpty(grantSecret) || nonce == null || nonce.Length != 16) return null;
            byte[] key = Encoding.UTF8.GetBytes("BOBO-SVC-AUTH:" + grantSecret.Trim().ToLowerInvariant());
            byte[] msg = new byte[24];
            Buffer.BlockCopy(nonce, 0, msg, 0, 16);
            WriteUInt32LE(msg, 16, clientPid);
            WriteUInt32LE(msg, 20, clientSessionId);
            using (var hmac = new HMACSHA256(key))
            {
                return hmac.ComputeHash(msg);
            }
        }

        private static bool FixedTimeEqualsBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length || a.Length == 0) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static bool IsHex64(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 64) return false;
            for (int i = 0; i < 64; i++)
            {
                char c = value[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        internal static bool IsPathUnderProtectedProgramFiles(string candidatePath)
        {
            if (string.IsNullOrWhiteSpace(candidatePath)) return false;
            try
            {
                string trimmed = candidatePath.Trim().Trim('"');
                if (trimmed.Contains("..")) return false;
                string full = Path.GetFullPath(trimmed).TrimEnd('\\') + "\\";
                string pf = GetProgramFilesRoot64();
                if (string.IsNullOrWhiteSpace(pf)) return false;
                string normPf = Path.GetFullPath(pf).TrimEnd('\\') + "\\";
                return full.StartsWith(normPf, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        internal static DirectorySecurity BuildProtectedDirectorySecurity()
        {
            var ds = new DirectorySecurity();
            ds.SetAccessRuleProtection(true, false);
            var sys = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            ds.AddAccessRule(new FileSystemAccessRule(
                sys,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            ds.AddAccessRule(new FileSystemAccessRule(
                admins,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            ds.AddAccessRule(new FileSystemAccessRule(
                users,
                FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            return ds;
        }

        internal static void EnsureProtectedDirectoryAcl(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return;
            Directory.CreateDirectory(dirPath);
            DirectorySecurity ds = BuildProtectedDirectorySecurity();
            Directory.SetAccessControl(dirPath, ds);
        }

        internal static string ExtractExePathFromCommandLine(string cmdLine)
        {
            if (string.IsNullOrWhiteSpace(cmdLine)) return "";
            string s = cmdLine.Trim();
            string rawPath = s;
            if (s.StartsWith("\"", StringComparison.Ordinal))
            {
                int endQuote = s.IndexOf('"', 1);
                rawPath = endQuote > 1 ? s.Substring(1, endQuote - 1) : s.Trim('"');
            }
            else
            {
                int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exeIdx >= 0)
                {
                    int after = exeIdx + 4;
                    if (after == s.Length || char.IsWhiteSpace(s[after]))
                        rawPath = s.Substring(0, after);
                }
                else
                {
                    int sp = s.IndexOf(' ');
                    if (sp > 0) rawPath = s.Substring(0, sp);
                }
            }
            rawPath = (rawPath ?? "").Trim().Trim('"');
            if (string.IsNullOrEmpty(rawPath)) return "";
            try { return Path.GetFullPath(rawPath); }
            catch { return rawPath; }
        }

        internal static string QueryRegisteredServiceBinaryPath()
        {
            IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return "";
            IntPtr svc = IntPtr.Zero;
            IntPtr buf = IntPtr.Zero;
            try
            {
                svc = OpenServiceW(scm, ServiceName, SERVICE_QUERY_CONFIG);
                if (svc == IntPtr.Zero) return "";
                int needed = 0;
                QueryServiceConfigW(svc, IntPtr.Zero, 0, out needed);
                if (needed <= 0) needed = 4096;
                buf = Marshal.AllocHGlobal(needed);
                if (!QueryServiceConfigW(svc, buf, needed, out needed)) return "";
                var cfg = (QUERY_SERVICE_CONFIG)Marshal.PtrToStructure(buf, typeof(QUERY_SERVICE_CONFIG));
                return ExtractExePathFromCommandLine(cfg.lpBinaryPathName);
            }
            catch
            {
                return "";
            }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                if (svc != IntPtr.Zero) CloseServiceHandle(svc);
                CloseServiceHandle(scm);
            }
        }

        internal static void InspectInstalledService(
            out bool installed,
            out bool running,
            out bool securePath,
            out string exePath,
            out string binaryVersion)
        {
            installed = false;
            running = false;
            securePath = false;
            exePath = "";
            binaryVersion = "";

            try
            {
                using (var sc = new ServiceController(ServiceName))
                {
                    ServiceControllerStatus st = sc.Status;
                    installed = (int)st >= 0;
                    running = (st == ServiceControllerStatus.Running);
                }
            }
            catch
            {
                installed = false;
                running = false;
            }
            if (!installed) return;

            exePath = QueryRegisteredServiceBinaryPath();
            securePath = IsPathUnderProtectedProgramFiles(exePath);
            if (!string.IsNullOrEmpty(exePath))
            {
                try
                {
                    string svcDir = Path.GetDirectoryName(exePath);
                    string verStamp = string.IsNullOrEmpty(svcDir) ? null : Path.Combine(svcDir, "service-version.txt");
                    if (!string.IsNullOrEmpty(verStamp) && File.Exists(verStamp))
                    {
                        string textVer = (File.ReadAllText(verStamp, Encoding.UTF8) ?? "").Trim();
                        if (!string.IsNullOrEmpty(textVer)) binaryVersion = textVer;
                    }
                    if (string.IsNullOrEmpty(binaryVersion) && File.Exists(exePath))
                    {
                        FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(exePath);
                        string raw = !string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.ProductVersion : fvi.FileVersion;
                        if (!string.IsNullOrWhiteSpace(raw) && !raw.StartsWith("0.0.0", StringComparison.Ordinal))
                        {
                            string[] parts = raw.Trim().Split('.');
                            if (parts.Length >= 3) binaryVersion = parts[0] + "." + parts[1] + "." + parts[2];
                            else binaryVersion = raw.Trim();
                        }
                    }
                }
                catch { }
            }
        }

        internal static bool NeedsServiceUpgradeOrMigration(out string reason)
        {
            reason = "";
            bool installed, running, securePath;
            string exePath, binVer;
            InspectInstalledService(out installed, out running, out securePath, out exePath, out binVer);
            if (!installed) return false;
            if (!securePath)
            {
                reason = "当前锁屏服务仍在用户目录运行，需迁移至受保护系统目录。";
                return true;
            }
            if (!File.Exists(GetProtectedServiceCoreDllPath()))
            {
                reason = "受保护服务目录缺少核心模块，需同步修复。";
                return true;
            }
            ServiceAuthGrant authGrant = TryLoadServiceAuthGrant();
            if (authGrant == null || !authGrant.IsValidForAuth() || !IsHex64(authGrant.ClientSha256))
            {
                reason = "锁屏服务缺少可信身份与可撤销操作授权配置，需同步升级修复。";
                return true;
            }
            if (string.IsNullOrEmpty(binVer) || AppUpdater.CompareVersions(binVer, AppUpdater.CurrentVersion) < 0)
            {
                reason = "锁屏服务版本（" + (string.IsNullOrEmpty(binVer) ? "未知" : "v" + binVer) + "）落后于当前主程序 v" + AppUpdater.CurrentVersion + "。";
                return true;
            }
            return false;
        }

        internal static string GetServiceStatusLabel()
        {
            bool installed, running, securePath;
            string exePath, binVer;
            InspectInstalledService(out installed, out running, out securePath, out exePath, out binVer);
            if (!installed)
            {
                return "未安装（登录后锁屏 / UAC 时系统将拦截画面与输入）";
            }
            if (!securePath)
            {
                return "安全边界待迁移（仍在用户目录运行，请点击升级/迁移至 Program Files）";
            }
            if (!running)
            {
                return "已安装但未启动（受保护系统目录，点击修复启动）";
            }
            string upgReason;
            if (NeedsServiceUpgradeOrMigration(out upgReason))
            {
                return "服务运行中（" + (string.IsNullOrEmpty(binVer) ? "旧版" : "v" + binVer) + "，建议同步升级至 v" + AppUpdater.CurrentVersion + "）";
            }
            return "服务运行中 v" + binVer + "（受保护系统目录 | 支持登录后锁屏/UAC，开机未登录前不监听网络）";
        }

        internal static int RunServiceHost()
        {
            if (IsRunningAsSystem())
            {
                try
                {
                    string exe = Process.GetCurrentProcess().MainModule.FileName;
                    if (!IsPathUnderProtectedProgramFiles(exe)) return 5;
                }
                catch
                {
                    return 5;
                }
            }
            try
            {
                ServiceBase.Run(new ServiceBase[] { new BoBoWindowsService() });
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        internal static int RunDesktopHelper(int requestedSessionId)
        {
            try { ImmDisableIME(0xFFFFFFFFu); } catch { }
            if (IsRunningAsSystem())
            {
                try
                {
                    string exe = Process.GetCurrentProcess().MainModule.FileName;
                    if (!IsPathUnderProtectedProgramFiles(exe)) return 5;
                }
                catch
                {
                    return 5;
                }
            }
            int sid = requestedSessionId >= 0 ? requestedSessionId : GetActiveConsoleSessionIdSafe();
            if (sid < 0) sid = Process.GetCurrentProcess().SessionId;
            try
            {
                string err;
                if (!BoBoCoreInterop.EnsureLoaded(out err))
                {
                    return 6;
                }
            }
            catch
            {
                return 6;
            }

            try
            {
                using (var helper = new DesktopHelperServer(GetPipeNameForSession(sid), sid, true))
                {
                    helper.RunBlocking();
                }
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        private static void StopProcessesMatchingPath(string targetExePath, int excludePid)
        {
            if (string.IsNullOrWhiteSpace(targetExePath)) return;
            string fullTarget;
            try { fullTarget = Path.GetFullPath(targetExePath); }
            catch { return; }
            string procName = Path.GetFileNameWithoutExtension(fullTarget);
            Process[] procs = null;
            try { procs = Process.GetProcessesByName(procName); }
            catch { return; }
            foreach (Process p in procs)
            {
                try
                {
                    if (p.Id == excludePid) continue;
                    string pPath = "";
                    try { pPath = Path.GetFullPath(p.MainModule.FileName); } catch { }
                    if (!string.Equals(pPath, fullTarget, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!p.HasExited)
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }

        private static void RollbackProtectedServiceFiles(string targetExe, string targetCoreDll, string targetVerFile, string prevRegisteredExe)
        {
            try
            {
                using (var sc = new ServiceController(ServiceName))
                {
                    if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(6));
                    }
                }
            }
            catch { }

            StopProcessesMatchingPath(targetExe, Process.GetCurrentProcess().Id);

            bool hasBackup = File.Exists(targetExe + ".bak") && File.Exists(targetCoreDll + ".bak");
            if (hasBackup)
            {
                try { File.Copy(targetExe + ".bak", targetExe, true); } catch { }
                try { File.Copy(targetCoreDll + ".bak", targetCoreDll, true); } catch { }
                if (File.Exists(targetVerFile + ".bak"))
                {
                    try { File.Copy(targetVerFile + ".bak", targetVerFile, true); } catch { }
                }
                string targetAuthFile = GetProtectedServiceAuthFilePath();
                if (File.Exists(targetAuthFile + ".bak"))
                {
                    try
                    {
                        File.Copy(targetAuthFile + ".bak", targetAuthFile, true);
                        int curSid = GetActiveConsoleSessionIdSafe();
                        SecurityIdentifier cSid = curSid >= 0 ? TryGetSessionUserSid(curSid) : null;
                        File.SetAccessControl(targetAuthFile, BuildProtectedAuthFileSecurity(cSid));
                    }
                    catch { }
                }
                if (!string.IsNullOrWhiteSpace(prevRegisteredExe) &&
                    IsPathUnderProtectedProgramFiles(prevRegisteredExe) &&
                    File.Exists(prevRegisteredExe))
                {
                    IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_ALL_ACCESS);
                    if (scm != IntPtr.Zero)
                    {
                        IntPtr svc = IntPtr.Zero;
                        try
                        {
                            svc = OpenServiceW(scm, ServiceName, SERVICE_ALL_ACCESS);
                            if (svc != IntPtr.Zero)
                            {
                                ChangeServiceConfigW(svc, SERVICE_NO_CHANGE, SERVICE_AUTO_START, SERVICE_ERROR_NORMAL,
                                    "\"" + prevRegisteredExe + "\" --service", null, IntPtr.Zero, null, null, null, ServiceDisplayName);
                            }
                        }
                        finally
                        {
                            if (svc != IntPtr.Zero) CloseServiceHandle(svc);
                            CloseServiceHandle(scm);
                        }
                    }
                }
                try
                {
                    using (var sc = new ServiceController(ServiceName))
                    {
                        if (sc.Status != ServiceControllerStatus.Running)
                        {
                            if (sc.Status != ServiceControllerStatus.StartPending) sc.Start();
                            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(6));
                        }
                    }
                }
                catch { }
            }
        }

        private static void CleanupBackupFiles(params string[] paths)
        {
            for (int i = 0; i < paths.Length; i++)
            {
                try { if (!string.IsNullOrEmpty(paths[i]) && File.Exists(paths[i])) File.Delete(paths[i]); } catch { }
            }
        }

        internal static bool UpgradeService(out string message, string firewallAppExeOverride = null)
        {
            return InstallAndStartService(out message, firewallAppExeOverride);
        }

        internal static bool InstallAndStartService(out string message, string firewallAppExeOverride = null)
        {
            if (!IsProcessElevated() && !IsRunningAsSystem())
            {
                message = "需要管理员权限才能安装或升级锁屏穿透服务。";
                return false;
            }

            string sourceExe;
            try
            {
                sourceExe = Process.GetCurrentProcess().MainModule.FileName;
            }
            catch (Exception ex)
            {
                message = "无法定位主程序路径：" + ex.Message;
                return false;
            }

            if (string.IsNullOrWhiteSpace(sourceExe) || !File.Exists(sourceExe))
            {
                message = "主程序文件不存在：" + sourceExe;
                return false;
            }

            string coreErr;
            byte[] coreBytes = BoBoCoreInterop.GetEmbeddedCoreDllBytes(out coreErr);
            if (coreBytes == null)
            {
                message = coreErr ?? "无法提取内嵌 BoBoCore.dll。";
                return false;
            }

            string rootDir = GetProtectedRootDirectory();
            string svcDir = GetProtectedServiceDirectory();
            string targetExe = GetProtectedServiceExePath();
            string targetCoreDll = GetProtectedServiceCoreDllPath();
            string targetVerFile = Path.Combine(svcDir, "service-version.txt");
            string targetAuthFile = GetProtectedServiceAuthFilePath();
            string prevRegisteredExe = QueryRegisteredServiceBinaryPath();

            try
            {
                EnsureProtectedDirectoryAcl(rootDir);
                EnsureProtectedDirectoryAcl(svcDir);
            }
            catch (Exception ex)
            {
                message = "创建受保护系统服务目录失败：" + ex.Message;
                return false;
            }

            // Stop active service & helper before replacing files in %ProgramFiles%\BoBoRemote\Service
            try
            {
                using (var sc = new ServiceController(ServiceName))
                {
                    if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
                    }
                    else if (sc.Status == ServiceControllerStatus.StopPending)
                    {
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
                    }
                }
            }
            catch { }

            int curPid = Process.GetCurrentProcess().Id;
            StopProcessesMatchingPath(targetExe, curPid);
            Thread.Sleep(150);

            bool createdBackup = false;
            try
            {
                CleanupBackupFiles(targetExe + ".bak", targetCoreDll + ".bak", targetVerFile + ".bak", targetAuthFile + ".bak");
                if (File.Exists(targetExe))
                {
                    File.Copy(targetExe, targetExe + ".bak", true);
                    createdBackup = true;
                }
                if (File.Exists(targetCoreDll))
                {
                    File.Copy(targetCoreDll, targetCoreDll + ".bak", true);
                    createdBackup = true;
                }
                if (File.Exists(targetVerFile))
                {
                    File.Copy(targetVerFile, targetVerFile + ".bak", true);
                }
                if (File.Exists(targetAuthFile))
                {
                    File.Copy(targetAuthFile, targetAuthFile + ".bak", true);
                }

                bool sameBinary = false;
                try { sameBinary = string.Equals(Path.GetFullPath(sourceExe), Path.GetFullPath(targetExe), StringComparison.OrdinalIgnoreCase); }
                catch { }
                if (!sameBinary)
                {
                    string exeTmp = targetExe + ".tmp";
                    File.Copy(sourceExe, exeTmp, true);
                    if (File.Exists(targetExe)) File.Delete(targetExe);
                    File.Move(exeTmp, targetExe);
                }

                string dllTmp = targetCoreDll + ".tmp";
                File.WriteAllBytes(dllTmp, coreBytes);
                if (File.Exists(targetCoreDll)) File.Delete(targetCoreDll);
                File.Move(dllTmp, targetCoreDll);

                File.WriteAllText(targetVerFile, AppUpdater.CurrentVersion ?? "", new UTF8Encoding(false));
                EnsureProtectedDirectoryAcl(svcDir);

                string approvedClientExe = ResolveFinalFilePath(
                    !string.IsNullOrWhiteSpace(firewallAppExeOverride) ? firewallAppExeOverride : sourceExe);
                string approvedSha = ComputeFileSha256HexSafe(targetExe);
                if (!IsHex64(approvedSha))
                    throw new InvalidOperationException("无法计算受保护服务程序的 SHA-256 校验值。");
                int activeSidForAcl = GetActiveConsoleSessionIdSafe();
                SecurityIdentifier consoleSidForAcl = activeSidForAcl >= 0 ? TryGetSessionUserSid(activeSidForAcl) : null;
                var newGrant = new ServiceAuthGrant
                {
                    ClientPath = approvedClientExe,
                    ClientSha256 = approvedSha,
                    GrantId = BoBoIdentityStore.GenerateRandomNonceHex(16),
                    GrantSecret = BoBoIdentityStore.GenerateRandomNonceHex(32),
                    Revoked = false
                };
                WriteProtectedServiceAuthGrant(targetAuthFile, newGrant, consoleSidForAcl);
            }
            catch (Exception ex)
            {
                if (createdBackup) RollbackProtectedServiceFiles(targetExe, targetCoreDll, targetVerFile, prevRegisteredExe);
                message = "复制服务程序与核心模块至受保护目录失败：" + ex.Message;
                return false;
            }

            string binPath = "\"" + targetExe + "\" --service";
            IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_ALL_ACCESS);
            if (scm == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (createdBackup) RollbackProtectedServiceFiles(targetExe, targetCoreDll, targetVerFile, prevRegisteredExe);
                message = "打开 Windows 服务管理器失败（错误码 " + err + "）。";
                return false;
            }

            IntPtr svc = IntPtr.Zero;
            try
            {
                svc = OpenServiceW(scm, ServiceName, SERVICE_ALL_ACCESS);
                if (svc == IntPtr.Zero)
                {
                    svc = CreateServiceW(
                        scm,
                        ServiceName,
                        ServiceDisplayName,
                        SERVICE_ALL_ACCESS,
                        SERVICE_WIN32_OWN_PROCESS,
                        SERVICE_AUTO_START,
                        SERVICE_ERROR_NORMAL,
                        binPath,
                        null,
                        IntPtr.Zero,
                        null,
                        null,
                        null);
                    if (svc == IntPtr.Zero)
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (createdBackup) RollbackProtectedServiceFiles(targetExe, targetCoreDll, targetVerFile, prevRegisteredExe);
                        message = "创建系统服务失败（错误码 " + err + "）。";
                        return false;
                    }
                }
                else
                {
                    if (!ChangeServiceConfigW(
                        svc,
                        SERVICE_NO_CHANGE,
                        SERVICE_AUTO_START,
                        SERVICE_ERROR_NORMAL,
                        binPath,
                        null,
                        IntPtr.Zero,
                        null,
                        null,
                        null,
                        ServiceDisplayName))
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (createdBackup) RollbackProtectedServiceFiles(targetExe, targetCoreDll, targetVerFile, prevRegisteredExe);
                        message = "更新系统服务配置失败（错误码 " + err + "）。";
                        return false;
                    }
                }

                ConfigureServiceMetadataAndRecovery(svc);
            }
            finally
            {
                if (svc != IntPtr.Zero) CloseServiceHandle(svc);
                CloseServiceHandle(scm);
            }

            EnsureSoftwareSasPolicy();
            try
            {
                string tsnetExe = BoBoEmbeddedTailnet.GetExpectedBinaryPath();
                string fwAppExe = !string.IsNullOrWhiteSpace(firewallAppExeOverride) ? firewallAppExeOverride : sourceExe;
                BoBoNatTraversal.ConfigureFirewallRulesForPaths(fwAppExe, tsnetExe, true);
            }
            catch { }

            try
            {
                using (var sc = new ServiceController(ServiceName))
                {
                    if (sc.Status != ServiceControllerStatus.Running)
                    {
                        if (sc.Status != ServiceControllerStatus.StartPending) sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
                    }
                }

                int sid = GetActiveConsoleSessionIdSafe();
                if (sid >= 0)
                {
                    bool pipeVerified = false;
                    string pipeVer = "";
                    for (int attempt = 0; attempt < 8; attempt++)
                    {
                        using (DesktopHelperClient probe = DesktopHelperClient.TryConnect(GetPipeNameForSession(sid), 400))
                        {
                            if (probe != null)
                            {
                                pipeVer = probe.ServerVersion;
                                pipeVerified = string.IsNullOrEmpty(pipeVer) ||
                                    string.Equals(pipeVer, AppUpdater.CurrentVersion, StringComparison.OrdinalIgnoreCase);
                                if (pipeVerified) break;
                            }
                        }
                        Thread.Sleep(250);
                    }
                    if (!pipeVerified)
                    {
                        if (createdBackup) RollbackProtectedServiceFiles(targetExe, targetCoreDll, targetVerFile, prevRegisteredExe);
                        message = "服务已启动但未能验证会话采编管道（版本：" + (pipeVer ?? "无响应") + "），已自动回滚。";
                        return false;
                    }
                }

                CleanupBackupFiles(targetExe + ".bak", targetCoreDll + ".bak", targetVerFile + ".bak", targetAuthFile + ".bak");
                message = "锁屏穿透服务已部署至受保护目录并启动校验通过（v" + AppUpdater.CurrentVersion + "）。";
                return true;
            }
            catch (Exception ex)
            {
                if (createdBackup) RollbackProtectedServiceFiles(targetExe, targetCoreDll, targetVerFile, prevRegisteredExe);
                message = "服务启动校验失败：" + ex.Message;
                return false;
            }
        }

        internal static bool RevokeServiceAuthorization(out string message)
        {
            if (!IsProcessElevated() && !IsRunningAsSystem())
            {
                message = "需要管理员权限才能撤销锁屏服务授权。";
                return false;
            }
            try
            {
                string authFile = GetProtectedServiceAuthFilePath();
                ServiceAuthGrant cur = TryLoadServiceAuthGrant(authFile);
                if (cur != null)
                {
                    cur.Revoked = true;
                    cur.GrantSecret = "";
                    int sid = GetActiveConsoleSessionIdSafe();
                    SecurityIdentifier cSid = sid >= 0 ? TryGetSessionUserSid(sid) : null;
                    WriteProtectedServiceAuthGrant(authFile, cur, cSid);
                }
                int activeSid = GetActiveConsoleSessionIdSafe();
                if (activeSid >= 0)
                {
                    try
                    {
                        using (DesktopHelperClient client = DesktopHelperClient.TryConnect(GetPipeNameForSession(activeSid), 400))
                        {
                            if (client != null) client.RevokeServerAuthorization();
                        }
                    }
                    catch { }
                }
                message = "锁屏服务操作授权已撤销，所有已连接客户端均已断开。";
                return true;
            }
            catch (Exception ex)
            {
                message = "撤销锁屏服务授权失败：" + ex.Message;
                return false;
            }
        }

        internal static bool UninstallService(out string message)
        {
            if (!IsProcessElevated() && !IsRunningAsSystem())
            {
                message = "需要管理员权限才能卸载系统服务。";
                return false;
            }

            string prevExe = QueryRegisteredServiceBinaryPath();
            try
            {
                using (var sc = new ServiceController(ServiceName))
                {
                    if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
                    }
                }
            }
            catch { }

            int curPid = Process.GetCurrentProcess().Id;
            StopProcessesMatchingPath(GetProtectedServiceExePath(), curPid);
            if (!string.IsNullOrEmpty(prevExe) && IsPathUnderProtectedProgramFiles(prevExe))
            {
                StopProcessesMatchingPath(prevExe, curPid);
            }

            IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_ALL_ACCESS);
            if (scm == IntPtr.Zero)
            {
                message = "无法打开 Windows 服务管理器。";
                return false;
            }
            try
            {
                IntPtr svc = OpenServiceW(scm, ServiceName, SERVICE_ALL_ACCESS);
                if (svc != IntPtr.Zero)
                {
                    try
                    {
                        bool deleted = DeleteService(svc);
                        int err = deleted ? 0 : Marshal.GetLastWin32Error();
                        if (!deleted && err != ERROR_SERVICE_MARKED_FOR_DELETE)
                        {
                            message = "删除服务失败（错误码 " + err + "）。";
                            return false;
                        }
                    }
                    finally
                    {
                        CloseServiceHandle(svc);
                    }
                }
            }
            finally
            {
                CloseServiceHandle(scm);
            }

            try
            {
                BoBoNatTraversal.ConfigureFirewallRulesForPaths(null, null, false);
            }
            catch { }

            string svcDir = GetProtectedServiceDirectory();
            string rootDir = GetProtectedRootDirectory();
            try { if (Directory.Exists(svcDir)) Directory.Delete(svcDir, true); } catch { }
            try { if (Directory.Exists(rootDir) && Directory.GetFileSystemEntries(rootDir).Length == 0) Directory.Delete(rootDir, false); } catch { }

            message = "锁屏穿透服务与受保护服务目录已卸载。";
            return true;
        }

        internal static bool TryInstallOrRepairElevated(out string message)
        {
            if (IsProcessElevated() || IsRunningAsSystem())
            {
                return InstallAndStartService(out message);
            }
            try
            {
                string mainExe = Process.GetCurrentProcess().MainModule.FileName;
                string switchArg = IsServiceInstalled() ? "--upgrade-service" : "--install-service";
                var psi = new ProcessStartInfo(mainExe, switchArg)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process p = Process.Start(psi))
                {
                    if (p == null)
                    {
                        message = "未能启动提权安装进程。";
                        return false;
                    }
                    if (!p.WaitForExit(25000))
                    {
                        message = "提权服务配置超时（25s）。";
                        return false;
                    }
                    string upgReason;
                    bool healthy = IsServiceRunning() && !NeedsServiceUpgradeOrMigration(out upgReason);
                    if (p.ExitCode == 0 && healthy)
                    {
                        message = "锁屏穿透服务已部署至受保护系统目录并校验通过。";
                        return true;
                    }
                    if (p.ExitCode == 0 && IsServiceRunning())
                    {
                        message = "锁屏穿透服务与防火墙规则已就绪。";
                        return true;
                    }
                    message = "服务配置未通过（退出码 " + p.ExitCode + "），详情可在设置页查看服务状态。";
                    return false;
                }
            }
            catch (Win32Exception ex)
            {
                message = ex.NativeErrorCode == 1223
                    ? "已取消管理员授权。"
                    : "提权安装失败：" + ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                message = "提权安装失败：" + ex.Message;
                return false;
            }
        }

        internal static void EnsureSoftwareSasPolicy()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"))
                {
                    if (key == null) return;
                    object curObj = key.GetValue("SoftwareSASGeneration");
                    int cur = 0;
                    if (curObj is int) cur = (int)curObj;
                    // 1 = Services only, 3 = Services and Ease of Access
                    if (cur != 1 && cur != 3)
                    {
                        key.SetValue("SoftwareSASGeneration", cur == 2 ? 3 : 1, RegistryValueKind.DWord);
                    }
                }
            }
            catch { }
        }

        private static void ConfigureServiceMetadataAndRecovery(IntPtr svc)
        {
            IntPtr descStrPtr = IntPtr.Zero;
            IntPtr descStructPtr = IntPtr.Zero;
            IntPtr actionsPtr = IntPtr.Zero;
            IntPtr sfaPtr = IntPtr.Zero;
            try
            {
                var desc = new SERVICE_DESCRIPTION { lpDescription = ServiceDescription };
                descStructPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(SERVICE_DESCRIPTION)));
                Marshal.StructureToPtr(desc, descStructPtr, false);
                ChangeServiceConfig2W(svc, SERVICE_CONFIG_DESCRIPTION, descStructPtr);

                var action = new SC_ACTION { Type = SC_ACTION_RESTART, Delay = 2000 };
                int actionSize = Marshal.SizeOf(typeof(SC_ACTION));
                actionsPtr = Marshal.AllocHGlobal(actionSize * 3);
                for (int i = 0; i < 3; i++)
                {
                    Marshal.StructureToPtr(action, IntPtr.Add(actionsPtr, i * actionSize), false);
                }
                var sfa = new SERVICE_FAILURE_ACTIONS
                {
                    dwResetPeriod = 86400,
                    lpRebootMsg = null,
                    lpCommand = null,
                    cActions = 3,
                    lpsaActions = actionsPtr
                };
                sfaPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(SERVICE_FAILURE_ACTIONS)));
                Marshal.StructureToPtr(sfa, sfaPtr, false);
                ChangeServiceConfig2W(svc, SERVICE_CONFIG_FAILURE_ACTIONS, sfaPtr);
            }
            catch { }
            finally
            {
                if (descStrPtr != IntPtr.Zero) Marshal.FreeHGlobal(descStrPtr);
                if (descStructPtr != IntPtr.Zero) Marshal.FreeHGlobal(descStructPtr);
                if (actionsPtr != IntPtr.Zero) Marshal.FreeHGlobal(actionsPtr);
                if (sfaPtr != IntPtr.Zero) Marshal.FreeHGlobal(sfaPtr);
            }
        }

        // ==================== Windows Service Runtime ====================

        private sealed class BoBoWindowsService : ServiceBase
        {
            private readonly object sync = new object();
            private volatile bool stopping;
            private Thread watchdogThread;
            private Process helperProcess;
            private int helperSessionId = -1;

            internal BoBoWindowsService()
            {
                ServiceName = BoBoSystemService.ServiceName;
                CanStop = true;
                CanShutdown = true;
                CanHandleSessionChangeEvent = true;
                AutoLog = false;
            }

            protected override void OnStart(string[] args)
            {
                stopping = false;
                EnsureSoftwareSasPolicy();
                watchdogThread = new Thread(WatchdogLoop)
                {
                    IsBackground = true,
                    Name = "BoBoServiceWatchdog"
                };
                watchdogThread.Start();
            }

            protected override void OnStop()
            {
                stopping = true;
                KillHelper();
                Thread t = watchdogThread;
                if (t != null)
                {
                    try { t.Join(2000); } catch { }
                }
            }

            protected override void OnShutdown()
            {
                OnStop();
            }

            protected override void OnSessionChange(SessionChangeDescription changeDescription)
            {
                if (!stopping)
                {
                    ThreadPool.QueueUserWorkItem(delegate { EnsureHelperMatchesConsoleSession(); });
                }
            }

            private void WatchdogLoop()
            {
                while (!stopping)
                {
                    EnsureHelperMatchesConsoleSession();
                    for (int i = 0; i < 15 && !stopping; i++) Thread.Sleep(150);
                }
            }

            private void EnsureHelperMatchesConsoleSession()
            {
                int consoleSid = GetActiveConsoleSessionIdSafe();
                if (consoleSid < 0) return;

                lock (sync)
                {
                    if (stopping) return;
                    bool alive = false;
                    if (helperProcess != null)
                    {
                        try { alive = !helperProcess.HasExited; }
                        catch { alive = false; }
                    }
                    if (alive && helperSessionId == consoleSid) return;

                    if (helperProcess != null)
                    {
                        KillHelperLocked();
                    }
                    Process spawned = LaunchSystemHelperInSession(consoleSid);
                    if (spawned != null)
                    {
                        helperProcess = spawned;
                        helperSessionId = consoleSid;
                    }
                }
            }

            private void KillHelper()
            {
                lock (sync) { KillHelperLocked(); }
            }

            private void KillHelperLocked()
            {
                Process p = helperProcess;
                helperProcess = null;
                helperSessionId = -1;
                if (p == null) return;
                try
                {
                    if (!p.HasExited) p.Kill();
                }
                catch { }
                try { p.Dispose(); } catch { }
            }
        }

        private static int GetActiveConsoleSessionIdSafe()
        {
            try
            {
                uint sid = WTSGetActiveConsoleSessionId();
                return sid == 0xFFFFFFFFu ? -1 : unchecked((int)sid);
            }
            catch
            {
                return -1;
            }
        }

        private static Process LaunchSystemHelperInSession(int sessionId)
        {
            string mainExe;
            try
            {
                mainExe = Process.GetCurrentProcess().MainModule.FileName;
            }
            catch
            {
                return null;
            }
            if (string.IsNullOrWhiteSpace(mainExe) || !File.Exists(mainExe)) return null;
            if (!IsPathUnderProtectedProgramFiles(mainExe)) return null;

            IntPtr curToken = IntPtr.Zero;
            IntPtr dupToken = IntPtr.Zero;
            IntPtr envBlock = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ALL_ACCESS, out curToken)) return null;
                if (!DuplicateTokenEx(curToken, TOKEN_ALL_ACCESS, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out dupToken)) return null;
                uint sid = unchecked((uint)sessionId);
                if (!SetTokenInformation(dupToken, TokenSessionId, ref sid, sizeof(uint))) return null;
                uint uiAccess = 1u;
                try { SetTokenInformation(dupToken, TokenUIAccess, ref uiAccess, sizeof(uint)); } catch { }

                CreateEnvironmentBlock(out envBlock, dupToken, false);
                var si = new STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                si.lpDesktop = "winsta0\\default";
                si.dwFlags = STARTF_USESHOWWINDOW;
                si.wShowWindow = SW_HIDE;

                PROCESS_INFORMATION pi;
                string cmdLine = "\"" + mainExe + "\" --desktop-helper --session=" + sessionId;
                uint flags = CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW;
                string workDir = Path.GetDirectoryName(mainExe);
                if (!CreateProcessAsUserW(dupToken, mainExe, cmdLine, IntPtr.Zero, IntPtr.Zero, false, flags, envBlock, workDir, ref si, out pi))
                {
                    return null;
                }
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
                try { return Process.GetProcessById(pi.dwProcessId); }
                catch { return null; }
            }
            catch
            {
                return null;
            }
            finally
            {
                if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
                if (dupToken != IntPtr.Zero) CloseHandle(dupToken);
                if (curToken != IntPtr.Zero) CloseHandle(curToken);
            }
        }

        // ==================== Binary Pipe Framing ====================

        private const byte OpCreateSession = 1;
        private const byte OpDestroySession = 2;
        private const byte OpReconfigure = 3;
        private const byte OpSetBitrate = 4;
        private const byte OpSetFps = 5;
        private const byte OpSetCompositeCursor = 6;
        private const byte OpRequestKeyframe = 7;
        private const byte OpSetMuteHost = 8;
        private const byte OpInjectInput = 9;
        private const byte OpInjectUnicode = 10;
        private const byte OpSendSas = 11;
        private const byte OpPing = 12;
        private const byte OpApplySuperDisplay = 13;
        private const byte OpRestoreSuperDisplay = 14;
        private const byte OpEnumerateMonitors = 15;
        private const byte OpSetRestoreAudioOnStop = 16;
        private const byte OpGetActualBitrate = 17;
        private const byte OpApplySuperDisplayEx = 18;
        private const byte OpGetMonitorRefreshHz = 19;
        private const byte OpGetDisplayScale = 20;
        private const byte OpSetDisplayScale = 21;
        private const byte OpRestoreDisplayScale = 22;
        private const byte OpSetTransportBacklogMs = 23;
        private const byte OpGetChallenge = 24;
        private const byte OpAuthenticate = 25;
        private const byte OpRevokeAuth = 26;
        private const byte OpSetChroma444 = 27;
        private const byte OpGetCursorInfo = 28;

        private const byte OpVideoFrame = 100;
        private const byte OpAudioFrame = 101;
        private const byte OpCreateReply = 102;
        private const byte OpAck = 104;
        private const byte OpPong = 105;
        private const byte OpSuperDisplayReply = 106;
        private const byte OpMonitorsReply = 107;
        private const byte OpBitrateReply = 108;
        private const byte OpRefreshHzReply = 109;
        private const byte OpDisplayScaleReply = 110;
        private const byte OpChallengeReply = 111;
        private const byte OpAuthReply = 112;
        private const byte OpLossless444Frame = 113;
        private const byte OpCursorInfoReply = 114;

        private static bool WritePipeMessage(Stream stream, object writeLock, byte op, byte[] payload)
        {
            if (stream == null) return false;
            int plen = payload != null ? payload.Length : 0;
            byte[] packet = new byte[5 + plen];
            WriteInt32LE(packet, 0, 1 + plen);
            packet[4] = op;
            if (plen > 0) Buffer.BlockCopy(payload, 0, packet, 5, plen);
            lock (writeLock)
            {
                try
                {
                    stream.Write(packet, 0, packet.Length);
                    stream.Flush();
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        private static bool ReadPipeMessage(Stream stream, out byte op, out byte[] payload)
        {
            op = 0;
            payload = null;
            byte[] lenBuf = new byte[4];
            if (!ReadExact(stream, lenBuf, 0, 4)) return false;
            int len = ReadInt32LE(lenBuf, 0);
            if (len < 1 || len > MaxFrameBytes) return false;
            byte[] body = new byte[len];
            if (!ReadExact(stream, body, 0, len)) return false;
            op = body[0];
            int plen = len - 1;
            if (plen > 0)
            {
                payload = new byte[plen];
                Buffer.BlockCopy(body, 1, payload, 0, plen);
            }
            else
            {
                payload = new byte[0];
            }
            return true;
        }

        private static bool ReadExact(Stream stream, byte[] buf, int off, int count)
        {
            int pos = 0;
            while (pos < count)
            {
                int n = stream.Read(buf, off + pos, count - pos);
                if (n <= 0) return false;
                pos += n;
            }
            return true;
        }

        private static void WriteInt32LE(byte[] buf, int off, int v)
        {
            buf[off] = (byte)(v & 0xFF);
            buf[off + 1] = (byte)((v >> 8) & 0xFF);
            buf[off + 2] = (byte)((v >> 16) & 0xFF);
            buf[off + 3] = (byte)((v >> 24) & 0xFF);
        }

        private static int ReadInt32LE(byte[] buf, int off)
        {
            return buf[off]
                | (buf[off + 1] << 8)
                | (buf[off + 2] << 16)
                | (buf[off + 3] << 24);
        }

        private static void WriteUInt32LE(byte[] buf, int off, uint v)
        {
            WriteInt32LE(buf, off, unchecked((int)v));
        }

        private static uint ReadUInt32LE(byte[] buf, int off)
        {
            return unchecked((uint)ReadInt32LE(buf, off));
        }

        private static void WriteInt16LE(byte[] buf, int off, short v)
        {
            buf[off] = (byte)(v & 0xFF);
            buf[off + 1] = (byte)((v >> 8) & 0xFF);
        }

        private static short ReadInt16LE(byte[] buf, int off)
        {
            return unchecked((short)(buf[off] | (buf[off + 1] << 8)));
        }

        // ==================== DesktopHelperServer (SYSTEM / Console Session) ====================

        internal sealed class DesktopHelperServer : IDisposable
        {
            private enum HelperInputKind
            {
                Packet = 0,
                Unicode = 1,
                Sas = 2,
                WakeDisplay = 3
            }

            private struct HelperInputWorkItem
            {
                internal HelperInputKind Kind;
                internal int MonitorIndex;
                internal BoBoInputPacket Packet;
                internal string Text;
            }

            private readonly string pipeName;
            private readonly int targetSessionId;
            private readonly bool restrictToConsoleUser;
            private readonly ManualResetEventSlim stopEvent = new ManualResetEventSlim(false);
            private readonly ManualResetEventSlim listenerReady = new ManualResetEventSlim(false);
            private readonly ManualResetEventSlim handlersDrained = new ManualResetEventSlim(true);
            private readonly object inputQueueLock = new object();
            private readonly LinkedList<HelperInputWorkItem> inputQueue = new LinkedList<HelperInputWorkItem>();
            private readonly AutoResetEvent inputWakeEvent = new AutoResetEvent(false);
            private readonly object queryQueueLock = new object();
            private readonly Queue<Action> queryQueue = new Queue<Action>();
            private readonly AutoResetEvent queryWakeEvent = new AutoResetEvent(false);
            private readonly object hostGate = new object();
            private readonly object clientsGate = new object();
            private readonly object grantGate = new object();
            private readonly List<NamedPipeServerStream> activeClientPipes = new List<NamedPipeServerStream>();
            private readonly NamedPipeServerStream[] activeAcceptPipes = new NamedPipeServerStream[2];
            private Thread inputThread;
            private Thread queryThread;
            private readonly Thread serverThread;
            private Thread auxServerThread;

            private volatile bool disposed;
            private int injectedPackets;
            private int sasCalls;
            private int activeClientHandlers;
            private BoBoCoreInterop.BoBoHostNativeHandle activeHostHandle;
            private long sessionToken;
            private int forceNextInputSync;
            private int lastInputWorkerThreadId;
            private int inputThreadRespawnCount;
            private long lastInputThreadRespawnTicks;
            private long lastQueryThreadRespawnTicks;
            private int pendingCursorQueryCount;
            private ServiceAuthGrant inMemoryGrant;
            private volatile bool runtimeAuthRevoked;

            internal Func<int> SyncInputDesktopStatusOverride;
            internal Action<int, BoBoInputPacket> InjectInputOverride;
            internal Func<bool> SendSasOverride;

            internal int InjectedPacketCount { get { return Volatile.Read(ref injectedPackets); } }
            internal int SasCallCount { get { return Volatile.Read(ref sasCalls); } }
            internal int LastInputWorkerThreadId { get { return Volatile.Read(ref lastInputWorkerThreadId); } }
            internal int InputThreadRespawnCount { get { return Volatile.Read(ref inputThreadRespawnCount); } }

            internal string ActiveGrantId
            {
                get
                {
                    ServiceAuthGrant g = ResolveActiveGrant();
                    return g != null && g.IsValidForAuth() ? g.GrantId : "";
                }
            }

            internal string ActiveGrantSecret
            {
                get
                {
                    ServiceAuthGrant g = ResolveActiveGrant();
                    return g != null && g.IsValidForAuth() ? g.GrantSecret : "";
                }
            }

            internal DesktopHelperServer(string customPipeName, int sessionId, bool restrictAclToSession)
            {
                try { ImmDisableIME(0xFFFFFFFFu); } catch { }
                pipeName = customPipeName;
                targetSessionId = sessionId;
                restrictToConsoleUser = restrictAclToSession;
                if (!restrictAclToSession)
                {
                    inMemoryGrant = new ServiceAuthGrant
                    {
                        GrantId = BoBoIdentityStore.GenerateRandomNonceHex(16),
                        GrantSecret = BoBoIdentityStore.GenerateRandomNonceHex(32),
                        Revoked = false
                    };
                    RegisterInProcessTestGrant(pipeName, inMemoryGrant);
                }
                inputThread = new Thread(new ThreadStart(InputWorkerLoop))
                {
                    IsBackground = true,
                    Name = "BoBoHelperInputThread"
                };
                inputThread.Start();
                queryThread = new Thread(new ThreadStart(delegate { QueryWorkerLoop(null); }))
                {
                    IsBackground = true,
                    Name = "BoBoHelperQueryThread"
                };
                queryThread.Start();
            }

            private ServiceAuthGrant ResolveActiveGrant()
            {
                if (runtimeAuthRevoked) return null;
                if (!restrictToConsoleUser)
                {
                    lock (grantGate)
                    {
                        return (inMemoryGrant != null && inMemoryGrant.IsValidForAuth()) ? inMemoryGrant : null;
                    }
                }
                ServiceAuthGrant loaded = TryLoadServiceAuthGrant();
                if (loaded == null || !loaded.IsValidForAuth()) return null;
                return loaded;
            }

            private bool IsGrantStillActive(string grantId)
            {
                if (string.IsNullOrEmpty(grantId)) return false;
                ServiceAuthGrant active = ResolveActiveGrant();
                if (active == null || !active.IsValidForAuth()) return false;
                return BoBoIdentityStore.FixedTimeEqualsHex(active.GrantId, grantId);
            }

            internal void RevokeAuthorization()
            {
                runtimeAuthRevoked = true;
                if (!restrictToConsoleUser)
                {
                    lock (grantGate)
                    {
                        if (inMemoryGrant != null)
                        {
                            inMemoryGrant.Revoked = true;
                            inMemoryGrant.GrantSecret = "";
                        }
                    }
                    RegisterInProcessTestGrant(pipeName, null);
                }
                DisconnectAllAuthorizedClients();
            }

            internal void RotateAuthorization(out string newGrantId, out string newGrantSecret)
            {
                newGrantId = BoBoIdentityStore.GenerateRandomNonceHex(16);
                newGrantSecret = BoBoIdentityStore.GenerateRandomNonceHex(32);
                var rotated = new ServiceAuthGrant
                {
                    GrantId = newGrantId,
                    GrantSecret = newGrantSecret,
                    Revoked = false
                };
                if (!restrictToConsoleUser)
                {
                    lock (grantGate)
                    {
                        inMemoryGrant = rotated;
                    }
                    runtimeAuthRevoked = false;
                    RegisterInProcessTestGrant(pipeName, rotated);
                }
                DisconnectAllAuthorizedClients();
            }

            private void DisconnectAllAuthorizedClients()
            {
                lock (hostGate)
                {
                    Interlocked.Increment(ref sessionToken);
                    if (activeHostHandle != null)
                    {
                        try { activeHostHandle.Dispose(); } catch { }
                        activeHostHandle = null;
                    }
                }
                List<NamedPipeServerStream> clientsCopy;
                lock (clientsGate)
                {
                    clientsCopy = new List<NamedPipeServerStream>(activeClientPipes);
                }
                for (int i = 0; i < clientsCopy.Count; i++)
                {
                    try { clientsCopy[i].Dispose(); } catch { }
                }
            }

            internal DesktopHelperServer(string customPipeName, int sessionId)
                : this(customPipeName, sessionId, false)
            {
                serverThread = new Thread(RunBlocking)
                {
                    IsBackground = true,
                    Name = "BoBoHelperPipeServer"
                };
                serverThread.Start();
                listenerReady.Wait(1500);
            }

            internal void RunBlocking()
            {
                auxServerThread = new Thread((ThreadStart)delegate { RunAcceptorLoop(1); })
                {
                    IsBackground = true,
                    Name = "BoBoHelperPipeAux"
                };
                auxServerThread.Start();
                try
                {
                    RunAcceptorLoop(0);
                }
                finally
                {
                    Thread aux = auxServerThread;
                    if (aux != null && aux.IsAlive)
                    {
                        try { aux.Join(1200); } catch { }
                    }
                }
            }

            private void RunAcceptorLoop(int slot)
            {
                while (!disposed && !stopEvent.IsSet)
                {
                    NamedPipeServerStream pipe = null;
                    try
                    {
                        SecurityIdentifier grantedUserSid;
                        pipe = CreateSecuredPipeServer(pipeName, targetSessionId, restrictToConsoleUser, out grantedUserSid);
                        if (restrictToConsoleUser && grantedUserSid != null)
                        {
                            SyncServiceAuthFileConsoleUserAcl(grantedUserSid);
                        }
                        activeAcceptPipes[slot] = pipe;
                        IAsyncResult ar = pipe.BeginWaitForConnection(null, null);
                        try { listenerReady.Set(); } catch { }
                        WaitHandle[] waits = new WaitHandle[] { ar.AsyncWaitHandle, stopEvent.WaitHandle };
                        bool recreateForUserLogon = false;
                        while (!disposed && !stopEvent.IsSet)
                        {
                            int idx = WaitHandle.WaitAny(waits, 1500);
                            if (idx == 1)
                            {
                                try { pipe.Dispose(); } catch { }
                                return;
                            }
                            if (idx == 0) break;
                            // WaitTimeout: if DesktopHelper started before user sign-in, recreate pipe ACL once console user SID appears
                            if (restrictToConsoleUser && targetSessionId >= 0)
                            {
                                SecurityIdentifier nowSid = TryGetSessionUserSid(targetSessionId);
                                if (nowSid != null && !nowSid.Equals(grantedUserSid))
                                {
                                    SyncServiceAuthFileConsoleUserAcl(nowSid);
                                    recreateForUserLogon = true;
                                    break;
                                }
                            }
                        }
                        if (recreateForUserLogon || disposed || stopEvent.IsSet)
                        {
                            try { pipe.Dispose(); } catch { }
                            continue;
                        }

                        pipe.EndWaitForConnection(ar);
                        uint clientPid;
                        uint clientSid;
                        if (!VerifyPipeClientProcess(pipe, targetSessionId, restrictToConsoleUser, ResolveActiveGrant(), out clientPid, out clientSid))
                        {
                            try { pipe.Dispose(); } catch { }
                            continue;
                        }

                        NamedPipeServerStream connectedPipe = pipe;
                        pipe = null;
                        activeAcceptPipes[slot] = null;
                        bool queued = false;
                        lock (clientsGate)
                        {
                            if (disposed || stopEvent.IsSet)
                            {
                                try { connectedPipe.Dispose(); } catch { }
                                break;
                            }
                            activeClientPipes.Add(connectedPipe);
                            activeClientHandlers++;
                            try { handlersDrained.Reset(); } catch { }
                            queued = true;
                        }
                        if (queued)
                        {
                            uint capturedPid = clientPid;
                            uint capturedSid = clientSid;
                            ThreadPool.QueueUserWorkItem(delegate { HandleClientConnection(connectedPipe, capturedPid, capturedSid); });
                        }
                    }
                    catch
                    {
                        if (!disposed && !stopEvent.IsSet) Thread.Sleep(120);
                    }
                    finally
                    {
                        activeAcceptPipes[slot] = null;
                        if (pipe != null)
                        {
                            try { pipe.Dispose(); } catch { }
                        }
                    }
                }
            }

            private void HandleClientConnection(NamedPipeServerStream pipe, uint clientPid, uint clientSid)
            {
                var writeLock = new object();
                long connSessionToken = 0;
                bool authenticated = false;
                string authedGrantId = "";
                byte[] authNonce = new byte[16];
                using (var rng = new RNGCryptoServiceProvider())
                {
                    rng.GetBytes(authNonce);
                }

                try
                {
                    while (!disposed && !stopEvent.IsSet && pipe.IsConnected)
                    {
                        byte op;
                        byte[] payload;
                        if (!ReadPipeMessage(pipe, out op, out payload)) break;

                        if (op == OpPing)
                        {
                            byte acc = BoBoCoreInterop.IsInputDesktopAccessible() ? (byte)1 : (byte)0;
                            byte uipi = BoBoCoreInterop.IsForegroundUipiBlocked() ? (byte)1 : (byte)0;
                            byte[] verBytes = Encoding.UTF8.GetBytes(AppUpdater.CurrentVersion ?? "");
                            byte[] rep = new byte[2 + verBytes.Length];
                            rep[0] = acc;
                            rep[1] = uipi;
                            if (verBytes.Length > 0) Buffer.BlockCopy(verBytes, 0, rep, 2, verBytes.Length);
                            WritePipeMessage(pipe, writeLock, OpPong, rep);
                            continue;
                        }
                        if (op == OpGetChallenge)
                        {
                            ServiceAuthGrant activeGrant = ResolveActiveGrant();
                            if (activeGrant == null || !activeGrant.IsValidForAuth())
                            {
                                WritePipeMessage(pipe, writeLock, OpChallengeReply, new byte[0]);
                                break;
                            }
                            byte[] gidBytes = Encoding.UTF8.GetBytes(activeGrant.GrantId);
                            byte[] rep = new byte[16 + gidBytes.Length];
                            Buffer.BlockCopy(authNonce, 0, rep, 0, 16);
                            if (gidBytes.Length > 0) Buffer.BlockCopy(gidBytes, 0, rep, 16, gidBytes.Length);
                            WritePipeMessage(pipe, writeLock, OpChallengeReply, rep);
                            continue;
                        }
                        if (op == OpAuthenticate)
                        {
                            bool ok = false;
                            ServiceAuthGrant activeGrant = ResolveActiveGrant();
                            if (activeGrant != null && activeGrant.IsValidForAuth() && payload != null && payload.Length >= 34)
                            {
                                int gidLen = ReadInt16LE(payload, 0);
                                if (gidLen > 0 && 2 + gidLen + 32 == payload.Length)
                                {
                                    string reqGrantId = Encoding.UTF8.GetString(payload, 2, gidLen);
                                    byte[] reqMac = new byte[32];
                                    Buffer.BlockCopy(payload, 2 + gidLen, reqMac, 0, 32);
                                    byte[] expectedMac = ComputePipeAuthProof(activeGrant.GrantSecret, authNonce, clientPid, clientSid);
                                    if (BoBoIdentityStore.FixedTimeEqualsHex(reqGrantId, activeGrant.GrantId) &&
                                        FixedTimeEqualsBytes(reqMac, expectedMac))
                                    {
                                        ok = true;
                                        authenticated = true;
                                        authedGrantId = activeGrant.GrantId;
                                    }
                                }
                            }
                            WritePipeMessage(pipe, writeLock, OpAuthReply, new byte[] { ok ? (byte)1 : (byte)0 });
                            if (!ok) break;
                            continue;
                        }

                        if (!authenticated || !IsGrantStillActive(authedGrantId))
                        {
                            if (op == OpCreateSession)
                            {
                                SendCreateReply(pipe, writeLock, false, 0, 0, "未通过锁屏服务可撤销授权校验，已拒绝操作。");
                            }
                            else if (op == OpEnumerateMonitors)
                            {
                                WritePipeMessage(pipe, writeLock, OpMonitorsReply, new byte[] { 0, 0, 0, 0 });
                            }
                            else if (op == OpDestroySession || op == OpReconfigure || op == OpRestoreSuperDisplay || op == OpRestoreDisplayScale)
                            {
                                WritePipeMessage(pipe, writeLock, OpAck, new byte[] { 0 });
                            }
                            break;
                        }

                        if (op == OpRevokeAuth)
                        {
                            WritePipeMessage(pipe, writeLock, OpAck, new byte[] { 1 });
                            RevokeAuthorization();
                            break;
                        }
                        else if (op == OpCreateSession)
                        {
                            if (payload == null || payload.Length < 24)
                            {
                                SendCreateReply(pipe, writeLock, false, 0, 0, "请求参数不完整。");
                                continue;
                            }
                            int monIdx = ReadInt32LE(payload, 0);
                            int w = ReadInt32LE(payload, 4);
                            int h = ReadInt32LE(payload, 8);
                            int fps = ReadInt32LE(payload, 12);
                            int bitrate = ReadInt32LE(payload, 16);
                            bool mute = payload[20] != 0;
                            bool compCursor = payload[21] != 0;
                            bool prefAac = payload[22] != 0;
                            bool prefHevc = payload[23] != 0;

                            // Wake idle/DPMS lock-screen display on HWND-free input thread before initializing capture
                            Interlocked.Exchange(ref forceNextInputSync, 1);
                            EnqueueInputItem(new HelperInputWorkItem
                            {
                                Kind = HelperInputKind.WakeDisplay,
                                MonitorIndex = monIdx
                            });

                            BoBoCoreInterop.BoBoHostNativeHandle createdRef = null;
                            string err = "";
                            lock (hostGate)
                            {
                                Interlocked.Increment(ref sessionToken);
                                if (activeHostHandle != null)
                                {
                                    try { activeHostHandle.Dispose(); } catch { }
                                    activeHostHandle = null;
                                }

                                long myToken = Interlocked.Increment(ref sessionToken);
                                connSessionToken = myToken;
                                createdRef = BoBoCoreInterop.CreateHostSession(
                                    monIdx, w, h, fps, bitrate, mute,
                                    delegate(byte[] data, bool isKey, int vw, int vh, uint ts)
                                    {
                                        if (disposed || Volatile.Read(ref sessionToken) != myToken || data == null || data.Length == 0) return;
                                        BoBoCoreInterop.BoBoHostNativeHandle hRef = createdRef;
                                        byte vCodec = hRef != null ? (byte)hRef.VideoCodec : (byte)(prefHevc ? BoBoCoreInterop.VideoCodecHevc : BoBoCoreInterop.VideoCodecH264);
                                        byte[] pkt = new byte[14 + data.Length];
                                        pkt[0] = isKey ? (byte)1 : (byte)0;
                                        WriteInt32LE(pkt, 1, vw);
                                        WriteInt32LE(pkt, 5, vh);
                                        WriteUInt32LE(pkt, 9, ts);
                                        pkt[13] = vCodec;
                                        Buffer.BlockCopy(data, 0, pkt, 14, data.Length);
                                        WritePipeMessage(pipe, writeLock, OpVideoFrame, pkt);
                                    },
                                    delegate(byte[] data, int sr, int ch, int samples)
                                    {
                                        if (disposed || Volatile.Read(ref sessionToken) != myToken || data == null || data.Length == 0) return;
                                        BoBoCoreInterop.BoBoHostNativeHandle hRef = createdRef;
                                        byte aCodec = hRef != null ? (byte)hRef.AudioCodec : (byte)BoBoCoreInterop.AudioCodecAdpcm;
                                        byte[] pkt = new byte[13 + data.Length];
                                        WriteInt32LE(pkt, 0, sr);
                                        WriteInt32LE(pkt, 4, ch);
                                        WriteInt32LE(pkt, 8, samples);
                                        pkt[12] = aCodec;
                                        Buffer.BlockCopy(data, 0, pkt, 13, data.Length);
                                        WritePipeMessage(pipe, writeLock, OpAudioFrame, pkt);
                                    },
                                    out err,
                                    compCursor,
                                    prefAac,
                                    prefHevc);
                                activeHostHandle = createdRef;
                            }
                            if (createdRef != null)
                            {
                                SendCreateReply(pipe, writeLock, true, (byte)createdRef.VideoCodec, (byte)createdRef.AudioCodec, "");
                            }
                            else
                            {
                                connSessionToken = 0;
                                SendCreateReply(pipe, writeLock, false, 0, 0, err ?? "CreateHostSession failed");
                            }
                        }
                        else if (op == OpDestroySession)
                        {
                            lock (hostGate)
                            {
                                if (connSessionToken != 0 && Volatile.Read(ref sessionToken) == connSessionToken)
                                {
                                    Interlocked.Increment(ref sessionToken);
                                    if (activeHostHandle != null)
                                    {
                                        try { activeHostHandle.Dispose(); } catch { }
                                        activeHostHandle = null;
                                    }
                                    connSessionToken = 0;
                                }
                            }
                            WritePipeMessage(pipe, writeLock, OpAck, new byte[] { 1 });
                        }
                        else if (op == OpReconfigure && payload != null && payload.Length >= 20)
                        {
                            int monIdx = ReadInt32LE(payload, 0);
                            int w = ReadInt32LE(payload, 4);
                            int h = ReadInt32LE(payload, 8);
                            int fps = ReadInt32LE(payload, 12);
                            int bitrate = ReadInt32LE(payload, 16);
                            byte hevcMode = payload.Length >= 21 ? payload[20] : (byte)0;
                            bool ok = false;
                            BoBoCoreInterop.BoBoHostNativeHandle hLocal;
                            lock (hostGate) { hLocal = activeHostHandle; }
                            if (hLocal != null)
                            {
                                bool? prefHevc = hevcMode == 0 ? (bool?)null : (hevcMode == 2);
                                ok = hLocal.Reconfigure(monIdx, w, h, fps, bitrate, prefHevc);
                            }
                            byte curVCodec = (byte)(hLocal != null ? hLocal.VideoCodec : BoBoCoreInterop.VideoCodecH264);
                            WritePipeMessage(pipe, writeLock, OpAck, new byte[] { ok ? (byte)1 : (byte)0, curVCodec });
                        }
                        else if (op == OpSetBitrate && payload != null && payload.Length >= 4)
                        {
                            int bitrate = ReadInt32LE(payload, 0);
                            lock (hostGate) { if (activeHostHandle != null) activeHostHandle.SetBitrate(bitrate); }
                        }
                        else if (op == OpSetFps && payload != null && payload.Length >= 4)
                        {
                            int fps = ReadInt32LE(payload, 0);
                            lock (hostGate) { if (activeHostHandle != null) activeHostHandle.SetFps(fps); }
                        }
                        else if (op == OpSetTransportBacklogMs && payload != null && payload.Length >= 4)
                        {
                            int backlogMs = ReadInt32LE(payload, 0);
                            lock (hostGate) { if (activeHostHandle != null) activeHostHandle.SetTransportBacklogMs(backlogMs); }
                        }
                        else if (op == OpSetCompositeCursor && payload != null && payload.Length >= 1)
                        {
                            lock (hostGate) { if (activeHostHandle != null) activeHostHandle.SetCompositeCursor(payload[0] != 0); }
                        }
                        else if (op == OpRequestKeyframe)
                        {
                            lock (hostGate) { if (activeHostHandle != null) activeHostHandle.RequestKeyframe(); }
                        }
                        else if (op == OpSetMuteHost && payload != null && payload.Length >= 1)
                        {
                            lock (hostGate) { if (activeHostHandle != null) activeHostHandle.SetMuteHost(payload[0] != 0); }
                        }
                        else if (op == OpSetRestoreAudioOnStop && payload != null && payload.Length >= 1)
                        {
                            lock (hostGate) { if (activeHostHandle != null) activeHostHandle.SetRestoreAudioOnStop(payload[0] != 0); }
                        }
                        else if (op == OpSetChroma444 && payload != null && payload.Length >= 1)
                        {
                            bool enable444 = payload[0] != 0;
                            long myTok = connSessionToken;
                            lock (hostGate)
                            {
                                if (activeHostHandle != null)
                                {
                                    activeHostHandle.SetChroma444(enable444, enable444
                                        ? (Action<byte[], bool, int, int, uint>)delegate(byte[] data, bool isFull, int vw, int vh, uint ts)
                                        {
                                            if (disposed || myTok == 0 || Volatile.Read(ref sessionToken) != myTok || data == null || data.Length == 0) return;
                                            byte[] pkt = new byte[13 + data.Length];
                                            pkt[0] = isFull ? (byte)1 : (byte)0;
                                            WriteInt32LE(pkt, 1, vw);
                                            WriteInt32LE(pkt, 5, vh);
                                            WriteUInt32LE(pkt, 9, ts);
                                            Buffer.BlockCopy(data, 0, pkt, 13, data.Length);
                                            WritePipeMessage(pipe, writeLock, OpLossless444Frame, pkt);
                                        }
                                        : null);
                                }
                            }
                        }
                        else if (op == OpGetActualBitrate)
                        {
                            int actualKbps = 0;
                            lock (hostGate) { if (activeHostHandle != null) actualKbps = activeHostHandle.ActualBitrateKbps; }
                            byte[] brep = new byte[4];
                            WriteInt32LE(brep, 0, actualKbps);
                            WritePipeMessage(pipe, writeLock, OpBitrateReply, brep);
                        }
                        else if (op == OpInjectInput && payload != null && payload.Length >= 10)
                        {
                            var pkt = new BoBoInputPacket
                            {
                                Kind = payload[0],
                                Flags = payload[1],
                                A = ReadInt16LE(payload, 2),
                                B = ReadInt16LE(payload, 4)
                            };
                            int monIdx = ReadInt32LE(payload, 6);
                            EnqueueInputItem(new HelperInputWorkItem
                            {
                                Kind = HelperInputKind.Packet,
                                MonitorIndex = monIdx,
                                Packet = pkt
                            });
                        }
                        else if (op == OpInjectUnicode)
                        {
                            string text = payload != null && payload.Length > 0 ? Encoding.UTF8.GetString(payload) : "";
                            if (!string.IsNullOrEmpty(text))
                            {
                                EnqueueInputItem(new HelperInputWorkItem
                                {
                                    Kind = HelperInputKind.Unicode,
                                    Text = text
                                });
                            }
                        }
                        else if (op == OpSendSas)
                        {
                            EnqueueInputItem(new HelperInputWorkItem
                            {
                                Kind = HelperInputKind.Sas
                            });
                        }
                        else if (op == OpApplySuperDisplay && payload != null && payload.Length >= 12)
                        {
                            int monIdx = ReadInt32LE(payload, 0);
                            int cw = ReadInt32LE(payload, 4);
                            int ch = ReadInt32LE(payload, 8);
                            int aw, ah;
                            bool ok = BoBoCoreInterop.ApplySuperDisplay(monIdx, cw, ch, out aw, out ah);
                            byte[] rep = new byte[9];
                            rep[0] = ok ? (byte)1 : (byte)0;
                            WriteInt32LE(rep, 1, aw);
                            WriteInt32LE(rep, 5, ah);
                            WritePipeMessage(pipe, writeLock, OpSuperDisplayReply, rep);
                        }
                        else if (op == OpApplySuperDisplayEx && payload != null && payload.Length >= 16)
                        {
                            int monIdx = ReadInt32LE(payload, 0);
                            int cw = ReadInt32LE(payload, 4);
                            int ch = ReadInt32LE(payload, 8);
                            int targetFps = ReadInt32LE(payload, 12);
                            int aw, ah, ahz;
                            bool ok = BoBoCoreInterop.ApplySuperDisplayEx(monIdx, cw, ch, targetFps, out aw, out ah, out ahz);
                            byte[] rep = new byte[13];
                            rep[0] = ok ? (byte)1 : (byte)0;
                            WriteInt32LE(rep, 1, aw);
                            WriteInt32LE(rep, 5, ah);
                            WriteInt32LE(rep, 9, ahz);
                            WritePipeMessage(pipe, writeLock, OpSuperDisplayReply, rep);
                        }
                        else if (op == OpGetMonitorRefreshHz && payload != null && payload.Length >= 4)
                        {
                            int monIdx = ReadInt32LE(payload, 0);
                            int hz = BoBoCoreInterop.GetMonitorRefreshHz(monIdx);
                            byte[] rep = new byte[4];
                            WriteInt32LE(rep, 0, hz);
                            WritePipeMessage(pipe, writeLock, OpRefreshHzReply, rep);
                        }
                        else if (op == OpRestoreSuperDisplay)
                        {
                            BoBoCoreInterop.RestoreSuperDisplay();
                            WritePipeMessage(pipe, writeLock, OpAck, new byte[] { 1 });
                        }
                        else if (op == OpGetDisplayScale && payload != null && payload.Length >= 4)
                        {
                            int monIdx = ReadInt32LE(payload, 0);
                            int scale = BoBoCoreInterop.GetDisplayScale(monIdx);
                            byte[] rep = new byte[4];
                            WriteInt32LE(rep, 0, scale);
                            WritePipeMessage(pipe, writeLock, OpDisplayScaleReply, rep);
                        }
                        else if (op == OpSetDisplayScale && payload != null && payload.Length >= 8)
                        {
                            int monIdx = ReadInt32LE(payload, 0);
                            int scalePct = ReadInt32LE(payload, 4);
                            int appliedScale = BoBoCoreInterop.SetDisplayScale(monIdx, scalePct);
                            byte[] rep = new byte[4];
                            WriteInt32LE(rep, 0, appliedScale);
                            WritePipeMessage(pipe, writeLock, OpDisplayScaleReply, rep);
                        }
                        else if (op == OpRestoreDisplayScale)
                        {
                            BoBoCoreInterop.RestoreDisplayScale();
                            WritePipeMessage(pipe, writeLock, OpAck, new byte[] { 1 });
                        }
                        else if (op == OpEnumerateMonitors)
                        {
                            // Dispatch off pipe reader & off BoBoHelperInputThread so monitor queries never stall input or pollute the input thread.
                            bool enqueued = EnqueueQueryAction(delegate
                            {
                                Action runEnum = delegate
                                {
                                    List<BoBoMonitorDescriptor> mons = BoBoCoreInterop.EnumerateMonitors();
                                    WritePipeMessage(pipe, writeLock, OpMonitorsReply, SerializeMonitorListReply(mons));
                                };
                                if (!EnsureQueryDesktopSyncedForAction(runEnum)) return;
                                runEnum();
                            });
                            if (!enqueued)
                            {
                                WritePipeMessage(pipe, writeLock, OpMonitorsReply, SerializeMonitorListReply(BoBoCoreInterop.EnumerateMonitors()));
                            }
                        }
                        else if (op == OpGetCursorInfo && payload != null && payload.Length >= 4)
                        {
                            int monIdx = ReadInt32LE(payload, 0);
                            // Never block the pipe reader or touch BoBoHelperInputThread for cursor queries; coalesce burst backlog.
                            if (Interlocked.Increment(ref pendingCursorQueryCount) > 2)
                            {
                                Interlocked.Decrement(ref pendingCursorQueryCount);
                                byte[] quickRep = new byte[12];
                                WriteInt32LE(quickRep, 0, 1);
                                WritePipeMessage(pipe, writeLock, OpCursorInfoReply, quickRep);
                            }
                            else
                            {
                                bool enqueued = EnqueueQueryAction(delegate
                                {
                                    Action runCursor = delegate
                                    {
                                        int shape = 1, cw = 0, ch = 0;
                                        try { shape = BoBoCoreInterop.GetHostCursorInfo(monIdx, out cw, out ch); }
                                        catch { shape = 1; cw = 0; ch = 0; }
                                        finally { Interlocked.Decrement(ref pendingCursorQueryCount); }
                                        byte[] rep = new byte[12];
                                        WriteInt32LE(rep, 0, shape);
                                        WriteInt32LE(rep, 4, cw);
                                        WriteInt32LE(rep, 8, ch);
                                        WritePipeMessage(pipe, writeLock, OpCursorInfoReply, rep);
                                    };
                                    if (!EnsureQueryDesktopSyncedForAction(runCursor)) return;
                                    runCursor();
                                });
                                if (!enqueued)
                                {
                                    Interlocked.Decrement(ref pendingCursorQueryCount);
                                    byte[] quickRep = new byte[12];
                                    WriteInt32LE(quickRep, 0, 1);
                                    WritePipeMessage(pipe, writeLock, OpCursorInfoReply, quickRep);
                                }
                            }
                        }
                    }
                }
                finally
                {
                    if (connSessionToken != 0)
                    {
                        lock (hostGate)
                        {
                            if (Volatile.Read(ref sessionToken) == connSessionToken)
                            {
                                Interlocked.Increment(ref sessionToken);
                                if (activeHostHandle != null)
                                {
                                    try { activeHostHandle.Dispose(); } catch { }
                                    activeHostHandle = null;
                                }
                            }
                        }
                    }
                    try { pipe.Dispose(); } catch { }
                    lock (clientsGate)
                    {
                        activeClientPipes.Remove(pipe);
                        activeClientHandlers--;
                        if (activeClientHandlers <= 0)
                        {
                            activeClientHandlers = 0;
                            try { handlersDrained.Set(); } catch { }
                        }
                    }
                }
            }

            private static byte[] SerializeMonitorListReply(List<BoBoMonitorDescriptor> mons)
            {
                if (mons == null || mons.Count == 0) return new byte[] { 0, 0, 0, 0 };
                using (var ms = new MemoryStream())
                {
                    byte[] tmp = new byte[4];
                    WriteInt32LE(tmp, 0, mons.Count);
                    ms.Write(tmp, 0, 4);
                    for (int i = 0; i < mons.Count; i++)
                    {
                        BoBoMonitorDescriptor m = mons[i];
                        WriteInt32LE(tmp, 0, m.Index); ms.Write(tmp, 0, 4);
                        ms.WriteByte(m.IsPrimary ? (byte)1 : (byte)0);
                        WriteInt32LE(tmp, 0, m.Width); ms.Write(tmp, 0, 4);
                        WriteInt32LE(tmp, 0, m.Height); ms.Write(tmp, 0, 4);
                        byte[] nameBytes = Encoding.UTF8.GetBytes(m.Name ?? "");
                        int nLen = Math.Min(1024, nameBytes.Length);
                        WriteInt16LE(tmp, 0, (short)nLen); ms.Write(tmp, 0, 2);
                        if (nLen > 0) ms.Write(nameBytes, 0, nLen);
                    }
                    return ms.ToArray();
                }
            }

            private static void SendCreateReply(NamedPipeServerStream pipe, object writeLock, bool ok, byte vCodec, byte aCodec, string err)
            {
                byte[] errBytes = string.IsNullOrEmpty(err) ? new byte[0] : Encoding.UTF8.GetBytes(err);
                byte[] rep = new byte[3 + errBytes.Length];
                rep[0] = ok ? (byte)1 : (byte)0;
                rep[1] = vCodec;
                rep[2] = aCodec;
                if (errBytes.Length > 0) Buffer.BlockCopy(errBytes, 0, rep, 3, errBytes.Length);
                WritePipeMessage(pipe, writeLock, OpCreateReply, rep);
            }

            private int EvalSyncInputDesktopStatus()
            {
                Func<int> ov = SyncInputDesktopStatusOverride;
                if (ov != null) return ov();
                return BoBoCoreInterop.SyncInputDesktopStatus();
            }

            private void ExecutePacketInjection(int monitorIndex, BoBoInputPacket pkt)
            {
                Action<int, BoBoInputPacket> ov = InjectInputOverride;
                if (ov != null)
                {
                    ov(monitorIndex, pkt);
                    return;
                }
                BoBoCoreInterop.InjectInput(monitorIndex, pkt);
            }

            private void ExecuteSasInjection()
            {
                Func<bool> ov = SendSasOverride;
                if (ov != null)
                {
                    ov();
                    return;
                }
                BoBoCoreInterop.SendSAS();
            }

            private void EnqueueInputItem(HelperInputWorkItem item)
            {
                if (disposed || stopEvent.IsSet) return;
                bool isContinuousMove = item.Kind == HelperInputKind.Packet &&
                    (item.Packet.Kind == 1 || item.Packet.Kind == 2);
                lock (inputQueueLock)
                {
                    if (disposed || stopEvent.IsSet) return;
                    if (inputQueue.Count > 512)
                    {
                        if (isContinuousMove) return;
                        LinkedListNode<HelperInputWorkItem> node = inputQueue.First;
                        while (node != null)
                        {
                            LinkedListNode<HelperInputWorkItem> next = node.Next;
                            bool nodeIsMove = node.Value.Kind == HelperInputKind.Packet &&
                                (node.Value.Packet.Kind == 1 || node.Value.Packet.Kind == 2);
                            if (nodeIsMove)
                            {
                                inputQueue.Remove(node);
                                break;
                            }
                            node = next;
                        }
                        if (inputQueue.Count > 1024) return;
                    }
                    inputQueue.AddLast(item);
                    if (inputThread == null || !inputThread.IsAlive)
                    {
                        lastInputThreadRespawnTicks = Stopwatch.GetTimestamp();
                        var fresh = new Thread(new ThreadStart(InputWorkerLoop))
                        {
                            IsBackground = true,
                            Name = "BoBoHelperInputThread"
                        };
                        inputThread = fresh;
                        fresh.Start();
                    }
                }
                inputWakeEvent.Set();
            }

            private bool EnqueueQueryAction(Action action)
            {
                if (disposed || stopEvent.IsSet || action == null) return false;
                lock (queryQueueLock)
                {
                    if (disposed || stopEvent.IsSet || queryQueue.Count > 64) return false;
                    queryQueue.Enqueue(action);
                    if (queryThread == null || !queryThread.IsAlive)
                    {
                        var fresh = new Thread(new ThreadStart(delegate { QueryWorkerLoop(null); }))
                        {
                            IsBackground = true,
                            Name = "BoBoHelperQueryThread"
                        };
                        queryThread = fresh;
                        fresh.Start();
                    }
                }
                queryWakeEvent.Set();
                return true;
            }

            private bool EnsureQueryDesktopSyncedForAction(Action retryAction)
            {
                int st = BoBoCoreInterop.SyncInputDesktopStatus();
                if (st != -1) return true;
                if (disposed || stopEvent.IsSet) return true;
                long nowTicks = Stopwatch.GetTimestamp();
                Thread replacement = null;
                lock (queryQueueLock)
                {
                    if (!disposed && !stopEvent.IsSet &&
                        object.ReferenceEquals(Thread.CurrentThread, queryThread) &&
                        (lastQueryThreadRespawnTicks == 0 ||
                         ((nowTicks - lastQueryThreadRespawnTicks) * 1000.0 / Stopwatch.Frequency) >= 250.0))
                    {
                        lastQueryThreadRespawnTicks = nowTicks;
                        replacement = new Thread(new ThreadStart(delegate { QueryWorkerLoop(retryAction); }))
                        {
                            IsBackground = true,
                            Name = "BoBoHelperQueryThread"
                        };
                        queryThread = replacement;
                    }
                }
                if (replacement != null)
                {
                    replacement.Start();
                    queryWakeEvent.Set();
                    return false;
                }
                return true;
            }

            private void QueryWorkerLoop(Action initialAction)
            {
                try { ImmDisableIME(0u); } catch { }
                if (!disposed && !stopEvent.IsSet)
                {
                    try { BoBoCoreInterop.SyncInputDesktopStatus(); } catch { }
                }
                if (initialAction != null && !disposed && !stopEvent.IsSet)
                {
                    try
                    {
                        BoBoCoreInterop.SyncInputDesktopStatus();
                        initialAction();
                    }
                    catch { }
                }
                while (!disposed && !stopEvent.IsSet)
                {
                    Action next = null;
                    lock (queryQueueLock)
                    {
                        if (!object.ReferenceEquals(Thread.CurrentThread, queryThread)) return;
                        if (queryQueue.Count > 0) next = queryQueue.Dequeue();
                    }
                    if (next != null)
                    {
                        try { next(); } catch { }
                        continue;
                    }
                    queryWakeEvent.WaitOne(120);
                }
            }

            private void InputWorkerLoop()
            {
                try { ImmDisableIME(0u); } catch { }
                Volatile.Write(ref lastInputWorkerThreadId, Thread.CurrentThread.ManagedThreadId);
                if (!disposed && !stopEvent.IsSet)
                {
                    try { EvalSyncInputDesktopStatus(); } catch { }
                }

                long lastMoveSyncTicks = 0;
                int executedCount = 0;
                int discreteBusyRetries = 0;
                while (!disposed && !stopEvent.IsSet)
                {
                    HelperInputWorkItem item = new HelperInputWorkItem();
                    bool hasItem = false;
                    lock (inputQueueLock)
                    {
                        if (!object.ReferenceEquals(Thread.CurrentThread, inputThread)) return;
                        if (inputQueue.Count > 0)
                        {
                            item = inputQueue.First.Value;
                            inputQueue.RemoveFirst();
                            hasItem = true;
                        }
                    }
                    if (!hasItem)
                    {
                        inputWakeEvent.WaitOne(120);
                        continue;
                    }

                    bool isHighFreqMove = item.Kind == HelperInputKind.Packet &&
                        (item.Packet.Kind == 1 || item.Packet.Kind == 2);
                    bool forceSync = Interlocked.Exchange(ref forceNextInputSync, 0) != 0;
                    long nowTicks = Stopwatch.GetTimestamp();
                    if (forceSync || !isHighFreqMove || lastMoveSyncTicks == 0 ||
                        ((nowTicks - lastMoveSyncTicks) * 1000.0 / Stopwatch.Frequency) >= 35.0)
                    {
                        int st = 0;
                        try { st = EvalSyncInputDesktopStatus(); } catch { st = 0; }
                        if (st == 0 && !isHighFreqMove)
                        {
                            for (int r = 0; r < 3 && !disposed && !stopEvent.IsSet; r++)
                            {
                                Thread.Sleep(15);
                                try { st = EvalSyncInputDesktopStatus(); } catch { st = 0; }
                                if (st != 0) break;
                            }
                        }
                        if (st == -1)
                        {
                            long respawnNow = Stopwatch.GetTimestamp();
                            Thread replacement = null;
                            bool reQueued = false;
                            lock (inputQueueLock)
                            {
                                if (disposed || stopEvent.IsSet || !object.ReferenceEquals(Thread.CurrentThread, inputThread))
                                {
                                    return;
                                }
                                bool canRespawn = (executedCount > 0) ||
                                    lastInputThreadRespawnTicks == 0 ||
                                    ((respawnNow - lastInputThreadRespawnTicks) * 1000.0 / Stopwatch.Frequency) >= 80.0;
                                if (canRespawn)
                                {
                                    inputQueue.AddFirst(item);
                                    lastInputThreadRespawnTicks = respawnNow;
                                    Interlocked.Increment(ref inputThreadRespawnCount);
                                    replacement = new Thread(new ThreadStart(InputWorkerLoop))
                                    {
                                        IsBackground = true,
                                        Name = "BoBoHelperInputThread"
                                    };
                                    inputThread = replacement;
                                }
                                else if (!isHighFreqMove && discreteBusyRetries < 5)
                                {
                                    discreteBusyRetries++;
                                    inputQueue.AddFirst(item);
                                    reQueued = true;
                                }
                            }
                            if (replacement != null)
                            {
                                // Old thread hit SetThreadDesktop ERROR_BUSY; hand off cleanly with item preserved at FIFO head.
                                replacement.Start();
                                inputWakeEvent.Set();
                                return;
                            }
                            if (reQueued)
                            {
                                Thread.Sleep(22);
                                continue;
                            }
                            discreteBusyRetries = 0;
                            continue;
                        }
                        if (st != 1)
                        {
                            discreteBusyRetries = 0;
                            continue;
                        }
                        lastMoveSyncTicks = Stopwatch.GetTimestamp();
                    }

                    discreteBusyRetries = 0;
                    try
                    {
                        if (item.Kind == HelperInputKind.Packet)
                        {
                            ExecutePacketInjection(item.MonitorIndex, item.Packet);
                            Interlocked.Increment(ref injectedPackets);
                        }
                        else if (item.Kind == HelperInputKind.Unicode)
                        {
                            if (!string.IsNullOrEmpty(item.Text))
                            {
                                BoBoCoreInterop.InjectUnicodeText(item.Text);
                                Interlocked.Increment(ref injectedPackets);
                            }
                        }
                        else if (item.Kind == HelperInputKind.Sas)
                        {
                            ExecuteSasInjection();
                            Interlocked.Increment(ref sasCalls);
                        }
                        else if (item.Kind == HelperInputKind.WakeDisplay)
                        {
                            ExecutePacketInjection(item.MonitorIndex, new BoBoInputPacket { Kind = 2, Flags = 0, A = 2, B = 0 });
                            Thread.Sleep(22);
                            if (!disposed && !stopEvent.IsSet && EvalSyncInputDesktopStatus() == 1)
                            {
                                ExecutePacketInjection(item.MonitorIndex, new BoBoInputPacket { Kind = 2, Flags = 0, A = -2, B = 0 });
                            }
                        }
                        executedCount++;
                    }
                    catch { }
                }
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (!restrictToConsoleUser)
                {
                    RegisterInProcessTestGrant(pipeName, null);
                }
                try { stopEvent.Set(); } catch { }
                try { listenerReady.Set(); } catch { }
                try { inputWakeEvent.Set(); } catch { }
                try { queryWakeEvent.Set(); } catch { }
                for (int i = 0; i < activeAcceptPipes.Length; i++)
                {
                    NamedPipeServerStream p = activeAcceptPipes[i];
                    if (p != null)
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
                List<NamedPipeServerStream> clientsCopy;
                lock (clientsGate)
                {
                    clientsCopy = new List<NamedPipeServerStream>(activeClientPipes);
                    activeClientPipes.Clear();
                }
                for (int i = 0; i < clientsCopy.Count; i++)
                {
                    try { clientsCopy[i].Dispose(); } catch { }
                }
                lock (hostGate)
                {
                    Interlocked.Increment(ref sessionToken);
                    if (activeHostHandle != null)
                    {
                        try { activeHostHandle.Dispose(); } catch { }
                        activeHostHandle = null;
                    }
                }
                try { handlersDrained.Wait(1500); } catch { }
                if (serverThread != null && serverThread.IsAlive)
                {
                    try { serverThread.Join(1200); } catch { }
                }
                if (auxServerThread != null && auxServerThread.IsAlive)
                {
                    try { auxServerThread.Join(1200); } catch { }
                }
                Thread activeInputThread;
                lock (inputQueueLock) { activeInputThread = inputThread; }
                if (activeInputThread != null && activeInputThread.IsAlive)
                {
                    try { activeInputThread.Join(1200); } catch { }
                }
                Thread activeQueryThread;
                lock (queryQueueLock) { activeQueryThread = queryThread; }
                if (activeQueryThread != null && activeQueryThread.IsAlive)
                {
                    try { activeQueryThread.Join(1200); } catch { }
                }
                try { stopEvent.Dispose(); } catch { }
                try { listenerReady.Dispose(); } catch { }
                try { handlersDrained.Dispose(); } catch { }
                try { inputWakeEvent.Dispose(); } catch { }
                try { queryWakeEvent.Dispose(); } catch { }
            }
        }

        internal static bool IsAuthorizedHelperClientImage(
            string imgPath,
            uint clientSid,
            int targetSessionId,
            string protectedSvcExe,
            string authorizedClientExe,
            string actualImgSha256,
            string expectedExeSha256)
        {
            if (string.IsNullOrWhiteSpace(imgPath) || string.IsNullOrWhiteSpace(protectedSvcExe)) return false;
            if (!IsHex64(actualImgSha256) || !IsHex64(expectedExeSha256)) return false;
            if (!BoBoIdentityStore.FixedTimeEqualsHex(actualImgSha256, expectedExeSha256)) return false;

            string normImg = NormalizeCanonicalExePath(imgPath);
            string normProtected = NormalizeCanonicalExePath(protectedSvcExe);
            if (string.IsNullOrEmpty(normImg) || string.IsNullOrEmpty(normProtected)) return false;

            if (clientSid == 0)
            {
                return string.Equals(normImg, normProtected, StringComparison.OrdinalIgnoreCase);
            }
            if (targetSessionId < 0 || clientSid != (uint)targetSessionId) return false;
            if (string.Equals(normImg, normProtected, StringComparison.OrdinalIgnoreCase)) return true;

            if (!string.IsNullOrWhiteSpace(authorizedClientExe))
            {
                string normAuthorized = NormalizeCanonicalExePath(authorizedClientExe);
                return !string.IsNullOrEmpty(normAuthorized) &&
                    string.Equals(normImg, normAuthorized, StringComparison.OrdinalIgnoreCase);
            }

            // Fallback when no custom portable path is registered: allow only the protected Program Files install binary.
            string defaultInstalledExe = NormalizeCanonicalExePath(Path.Combine(GetProtectedRootDirectory(), "BoBo远程.exe"));
            return IsPathUnderProtectedProgramFiles(normImg) &&
                string.Equals(normImg, defaultInstalledExe, StringComparison.OrdinalIgnoreCase);
        }

        private static bool VerifyPipeClientProcess(
            NamedPipeServerStream pipe,
            int targetSessionId,
            bool restrictToConsoleUser,
            ServiceAuthGrant activeGrant,
            out uint clientPid,
            out uint clientSid)
        {
            clientPid = 0;
            clientSid = 0;
            if (pipe == null) return false;
            bool addedRef = false;
            try
            {
                pipe.SafePipeHandle.DangerousAddRef(ref addedRef);
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out clientPid) || clientPid == 0)
                    return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (addedRef) { try { pipe.SafePipeHandle.DangerousRelease(); } catch { } }
            }

            if (!ProcessIdToSessionId(clientPid, out clientSid)) return false;

            if (!restrictToConsoleUser)
            {
                return clientPid == unchecked((uint)Process.GetCurrentProcess().Id);
            }

            if (activeGrant == null || !activeGrant.IsValidForAuth() || !IsHex64(activeGrant.ClientSha256))
                return false;

            string protectedSvcExe = ResolveFinalFilePath(GetProtectedServiceExePath());
            string protectedSha = GetProtectedServiceExeSha256Cached(protectedSvcExe);
            if (!IsHex64(protectedSha) || !BoBoIdentityStore.FixedTimeEqualsHex(protectedSha, activeGrant.ClientSha256))
                return false;

            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, clientPid);
            if (hProc == IntPtr.Zero) return false;
            try
            {
                var sb = new StringBuilder(1024);
                uint cap = (uint)sb.Capacity;
                if (!QueryFullProcessImageNameW(hProc, 0, sb, ref cap) || cap == 0) return false;
                string imgPath = ResolveFinalFilePath(sb.ToString());
                if (string.IsNullOrEmpty(imgPath) || !File.Exists(imgPath)) return false;
                string actualSha = GetClientExeSha256Cached(imgPath);
                return IsAuthorizedHelperClientImage(
                    imgPath,
                    clientSid,
                    targetSessionId,
                    protectedSvcExe,
                    activeGrant.ClientPath,
                    actualSha,
                    protectedSha);
            }
            catch
            {
                return false;
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        private static NamedPipeServerStream CreateSecuredPipeServer(
            string pipeName,
            int sessionId,
            bool includeConsoleUser,
            out SecurityIdentifier grantedUserSid)
        {
            grantedUserSid = null;
            var ps = new PipeSecurity();
            ps.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
            ps.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Allow));

            bool addedUser = false;
            if (includeConsoleUser && sessionId >= 0)
            {
                SecurityIdentifier consoleSid = TryGetSessionUserSid(sessionId);
                if (consoleSid != null)
                {
                    grantedUserSid = consoleSid;
                    ps.AddAccessRule(new PipeAccessRule(consoleSid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
                    addedUser = true;
                }
            }
            if (!addedUser)
            {
                try
                {
                    using (WindowsIdentity cur = WindowsIdentity.GetCurrent())
                    {
                        if (cur != null && cur.User != null)
                        {
                            ps.AddAccessRule(new PipeAccessRule(cur.User, PipeAccessRights.ReadWrite, AccessControlType.Allow));
                        }
                    }
                }
                catch { }
            }

            return new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                16,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                65536,
                262144,
                ps);
        }

        private static SecurityIdentifier TryGetSessionUserSid(int sessionId)
        {
            IntPtr hToken = IntPtr.Zero;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                if (!WTSQueryUserToken(unchecked((uint)sessionId), out hToken) || hToken == IntPtr.Zero) return null;
                int len = 0;
                GetTokenInformation(hToken, TokenUser, IntPtr.Zero, 0, out len);
                if (len <= 0) return null;
                buffer = Marshal.AllocHGlobal(len);
                if (!GetTokenInformation(hToken, TokenUser, buffer, len, out len)) return null;
                IntPtr pSid = Marshal.ReadIntPtr(buffer);
                if (pSid == IntPtr.Zero) return null;
                return new SecurityIdentifier(pSid);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                if (hToken != IntPtr.Zero) CloseHandle(hToken);
            }
        }

        // ==================== DesktopHelperClient ====================

        internal sealed class DesktopHelperClient : IDisposable
        {
            private readonly NamedPipeClientStream pipe;
            private readonly object writeLock = new object();
            private readonly object rpcLock = new object();
            private readonly object rpcStateLock = new object();
            private readonly AutoResetEvent rpcEvent = new AutoResetEvent(false);
            private readonly Thread readerThread;

            private volatile bool disposed;
            private volatile bool disconnected;
            private Action<byte[], bool, int, int, uint> videoHandler;
            private Action<byte[], int, int, int> audioHandler;
            private Action<byte[], bool, int, int, uint> lossless444Handler;
            private volatile int lastVideoCodec = BoBoCoreInterop.VideoCodecH264;
            private volatile int lastAudioCodec = BoBoCoreInterop.AudioCodecAdpcm;
            private volatile string serverVersion = "";

            private byte rpcExpectedOp;
            private byte rpcResultOp;
            private byte[] rpcResultPayload;

            internal event Action Disconnected;

            internal bool IsConnected { get { return !disposed && !disconnected && pipe.IsConnected; } }
            internal int VideoCodec { get { return lastVideoCodec; } }
            internal int AudioCodec { get { return lastAudioCodec; } }
            internal string ServerVersion { get { return serverVersion ?? ""; } }

            private DesktopHelperClient(NamedPipeClientStream connectedPipe)
            {
                pipe = connectedPipe;
                readerThread = new Thread(ReadLoop)
                {
                    IsBackground = true,
                    Name = "BoBoHelperPipeClient"
                };
                readerThread.Start();
            }

            internal static DesktopHelperClient TryConnect(string pipeName, int timeoutMs)
            {
                return TryConnect(pipeName, timeoutMs, null, null, true);
            }

            internal static DesktopHelperClient TryConnect(
                string pipeName,
                int timeoutMs,
                string overrideGrantId,
                string overrideGrantSecret,
                bool authenticate = true)
            {
                int budgetMs = Math.Max(150, timeoutMs);
                Stopwatch sw = Stopwatch.StartNew();
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    int remainingMs = budgetMs - (int)sw.ElapsedMilliseconds;
                    if (attempt > 0 && remainingMs < 60) break;

                    NamedPipeClientStream p = null;
                    try
                    {
                        p = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                        p.Connect(Math.Max(60, remainingMs));
                        var c = new DesktopHelperClient(p);
                        p = null;
                        if (c.Ping() && (!authenticate || c.Authenticate(pipeName, overrideGrantId, overrideGrantSecret)))
                            return c;
                        c.Dispose();
                    }
                    catch (System.TimeoutException)
                    {
                    }
                    catch (IOException)
                    {
                    }
                    catch
                    {
                        break;
                    }
                    finally
                    {
                        if (p != null) { try { p.Dispose(); } catch { } }
                    }

                    if (attempt < 2 && (budgetMs - (int)sw.ElapsedMilliseconds) >= 60)
                    {
                        Thread.Sleep(25);
                    }
                }
                return null;
            }

            internal bool Authenticate(string pipeName, string overrideGrantId = null, string overrideGrantSecret = null)
            {
                string gid = overrideGrantId;
                string gsec = overrideGrantSecret;
                if (string.IsNullOrEmpty(gid) || string.IsNullOrEmpty(gsec))
                {
                    ServiceAuthGrant grant = TryGetInProcessTestGrant(pipeName) ?? TryLoadServiceAuthGrant();
                    if (grant == null || !grant.IsValidForAuth()) return false;
                    gid = grant.GrantId;
                    gsec = grant.GrantSecret;
                }

                byte[] ch = SendRpc(OpGetChallenge, null, OpChallengeReply, 1200);
                if (ch == null || ch.Length < 16) return false;
                byte[] nonce = new byte[16];
                Buffer.BlockCopy(ch, 0, nonce, 0, 16);
                uint myPid = unchecked((uint)Process.GetCurrentProcess().Id);
                uint mySid = unchecked((uint)Process.GetCurrentProcess().SessionId);
                byte[] mac = ComputePipeAuthProof(gsec, nonce, myPid, mySid);
                if (mac == null || mac.Length != 32) return false;

                byte[] gidBytes = Encoding.UTF8.GetBytes(gid);
                byte[] req = new byte[2 + gidBytes.Length + 32];
                WriteInt16LE(req, 0, (short)gidBytes.Length);
                Buffer.BlockCopy(gidBytes, 0, req, 2, gidBytes.Length);
                Buffer.BlockCopy(mac, 0, req, 2 + gidBytes.Length, 32);
                byte[] rep = SendRpc(OpAuthenticate, req, OpAuthReply, 1200);
                return rep != null && rep.Length >= 1 && rep[0] != 0;
            }

            internal bool RevokeServerAuthorization()
            {
                byte[] rep = SendRpc(OpRevokeAuth, null, OpAck, 1200);
                return rep != null && rep.Length >= 1 && rep[0] != 0;
            }

            internal bool Ping()
            {
                byte[] rep = SendRpc(OpPing, null, OpPong, 1200);
                if (rep == null) return false;
                if (rep.Length > 2)
                {
                    try { serverVersion = Encoding.UTF8.GetString(rep, 2, rep.Length - 2).Trim(); }
                    catch { }
                }
                return true;
            }

            internal bool CreateHostSession(
                int monitorIndex,
                int targetWidth,
                int targetHeight,
                int fps,
                int bitrateKbps,
                bool muteHostSpeakers,
                bool compositeCursor,
                bool preferAacAudio,
                bool preferHevcVideo,
                Action<byte[], bool, int, int, uint> onVideo,
                Action<byte[], int, int, int> onAudio,
                out string error)
            {
                videoHandler = onVideo;
                audioHandler = onAudio;
                byte[] req = new byte[24];
                WriteInt32LE(req, 0, monitorIndex);
                WriteInt32LE(req, 4, targetWidth);
                WriteInt32LE(req, 8, targetHeight);
                WriteInt32LE(req, 12, fps);
                WriteInt32LE(req, 16, bitrateKbps);
                req[20] = muteHostSpeakers ? (byte)1 : (byte)0;
                req[21] = compositeCursor ? (byte)1 : (byte)0;
                req[22] = preferAacAudio ? (byte)1 : (byte)0;
                req[23] = preferHevcVideo ? (byte)1 : (byte)0;

                byte[] rep = SendRpc(OpCreateSession, req, OpCreateReply, RpcTimeoutMs);
                if (rep == null || rep.Length < 3)
                {
                    error = "连接锁屏服务采集通道超时。";
                    return false;
                }
                if (rep[0] == 0)
                {
                    error = rep.Length > 3 ? Encoding.UTF8.GetString(rep, 3, rep.Length - 3) : "服务采编引擎初始化失败。";
                    return false;
                }
                lastVideoCodec = rep[1];
                lastAudioCodec = rep[2];
                error = "";
                return true;
            }

            internal void DestroyHostSession()
            {
                SendRpc(OpDestroySession, null, OpAck, 1500);
                videoHandler = null;
                audioHandler = null;
                lossless444Handler = null;
            }

            internal bool Reconfigure(int monitorIndex, int width, int height, int fps, int bitrateKbps, bool? preferHevc = null)
            {
                byte[] req = new byte[21];
                WriteInt32LE(req, 0, monitorIndex);
                WriteInt32LE(req, 4, width);
                WriteInt32LE(req, 8, height);
                WriteInt32LE(req, 12, fps);
                WriteInt32LE(req, 16, bitrateKbps);
                req[20] = preferHevc.HasValue ? (preferHevc.Value ? (byte)2 : (byte)1) : (byte)0;
                byte[] rep = SendRpc(OpReconfigure, req, OpAck, RpcTimeoutMs);
                if (rep == null || rep.Length < 1 || rep[0] == 0) return false;
                if (rep.Length >= 2) lastVideoCodec = rep[1];
                return true;
            }

            internal void SetBitrate(int bitrateKbps)
            {
                byte[] req = new byte[4];
                WriteInt32LE(req, 0, bitrateKbps);
                WritePipeMessage(pipe, writeLock, OpSetBitrate, req);
            }

            internal void SetFps(int fps)
            {
                byte[] req = new byte[4];
                WriteInt32LE(req, 0, fps);
                WritePipeMessage(pipe, writeLock, OpSetFps, req);
            }

            internal void SetTransportBacklogMs(int backlogMs)
            {
                byte[] req = new byte[4];
                WriteInt32LE(req, 0, backlogMs);
                WritePipeMessage(pipe, writeLock, OpSetTransportBacklogMs, req);
            }

            internal void SetCompositeCursor(bool enable)
            {
                WritePipeMessage(pipe, writeLock, OpSetCompositeCursor, new byte[] { enable ? (byte)1 : (byte)0 });
            }

            internal void SetChroma444(bool enable, Action<byte[], bool, int, int, uint> onLossless444)
            {
                lossless444Handler = enable ? onLossless444 : null;
                WritePipeMessage(pipe, writeLock, OpSetChroma444, new byte[] { enable ? (byte)1 : (byte)0 });
            }

            internal void RequestKeyframe()
            {
                WritePipeMessage(pipe, writeLock, OpRequestKeyframe, null);
            }

            internal void SetMuteHost(bool mute)
            {
                WritePipeMessage(pipe, writeLock, OpSetMuteHost, new byte[] { mute ? (byte)1 : (byte)0 });
            }

            internal void SetRestoreAudioOnStop(bool restore)
            {
                WritePipeMessage(pipe, writeLock, OpSetRestoreAudioOnStop, new byte[] { restore ? (byte)1 : (byte)0 });
            }

            internal int GetActualBitrateKbps()
            {
                byte[] rep = SendRpc(OpGetActualBitrate, null, OpBitrateReply, 800);
                if (rep != null && rep.Length >= 4)
                    return ReadInt32LE(rep, 0);
                return 0;
            }

            internal void InjectInput(int monitorIndex, BoBoInputPacket pkt)
            {
                byte[] req = new byte[10];
                req[0] = pkt.Kind;
                req[1] = pkt.Flags;
                WriteInt16LE(req, 2, pkt.A);
                WriteInt16LE(req, 4, pkt.B);
                WriteInt32LE(req, 6, monitorIndex);
                WritePipeMessage(pipe, writeLock, OpInjectInput, req);
            }

            internal void InjectUnicodeText(string text)
            {
                if (string.IsNullOrEmpty(text)) return;
                WritePipeMessage(pipe, writeLock, OpInjectUnicode, Encoding.UTF8.GetBytes(text));
            }

            internal void SendSAS()
            {
                WritePipeMessage(pipe, writeLock, OpSendSas, null);
            }

            internal bool ApplySuperDisplay(int monitorIndex, int clientW, int clientH, out int actualW, out int actualH)
            {
                int unusedHz;
                return ApplySuperDisplay(monitorIndex, clientW, clientH, 0, out actualW, out actualH, out unusedHz);
            }

            internal bool ApplySuperDisplay(int monitorIndex, int clientW, int clientH, int targetFps, out int actualW, out int actualH, out int actualHz)
            {
                actualW = 0;
                actualH = 0;
                actualHz = 0;
                if (targetFps >= 90)
                {
                    byte[] reqEx = new byte[16];
                    WriteInt32LE(reqEx, 0, monitorIndex);
                    WriteInt32LE(reqEx, 4, clientW);
                    WriteInt32LE(reqEx, 8, clientH);
                    WriteInt32LE(reqEx, 12, targetFps);
                    byte[] repEx = SendRpc(OpApplySuperDisplayEx, reqEx, OpSuperDisplayReply, RpcTimeoutMs);
                    if (repEx != null && repEx.Length >= 9)
                    {
                        actualW = ReadInt32LE(repEx, 1);
                        actualH = ReadInt32LE(repEx, 5);
                        if (repEx.Length >= 13) actualHz = ReadInt32LE(repEx, 9);
                        return repEx[0] != 0;
                    }
                }
                byte[] req = new byte[12];
                WriteInt32LE(req, 0, monitorIndex);
                WriteInt32LE(req, 4, clientW);
                WriteInt32LE(req, 8, clientH);
                byte[] rep = SendRpc(OpApplySuperDisplay, req, OpSuperDisplayReply, RpcTimeoutMs);
                if (rep == null || rep.Length < 9) return false;
                actualW = ReadInt32LE(rep, 1);
                actualH = ReadInt32LE(rep, 5);
                return rep[0] != 0;
            }

            internal int GetMonitorRefreshHz(int monitorIndex)
            {
                byte[] req = new byte[4];
                WriteInt32LE(req, 0, monitorIndex);
                byte[] rep = SendRpc(OpGetMonitorRefreshHz, req, OpRefreshHzReply, 800);
                if (rep != null && rep.Length >= 4) return ReadInt32LE(rep, 0);
                return 0;
            }

            internal void RestoreSuperDisplay()
            {
                if (AppUpdater.CompareVersions(ServerVersion, "7.6.21") >= 0)
                {
                    SendRpc(OpRestoreSuperDisplay, null, OpAck, 1500);
                    return;
                }
                WritePipeMessage(pipe, writeLock, OpRestoreSuperDisplay, null);
            }

            internal int GetDisplayScale(int monitorIndex)
            {
                byte[] req = new byte[4];
                WriteInt32LE(req, 0, monitorIndex);
                byte[] rep = SendRpc(OpGetDisplayScale, req, OpDisplayScaleReply, 800);
                if (rep != null && rep.Length >= 4) return ReadInt32LE(rep, 0);
                return 0;
            }

            internal int SetDisplayScale(int monitorIndex, int scalePercent)
            {
                byte[] req = new byte[8];
                WriteInt32LE(req, 0, monitorIndex);
                WriteInt32LE(req, 4, scalePercent);
                byte[] rep = SendRpc(OpSetDisplayScale, req, OpDisplayScaleReply, 1500);
                if (rep != null && rep.Length >= 4) return ReadInt32LE(rep, 0);
                return 0;
            }

            internal void RestoreDisplayScale()
            {
                if (AppUpdater.CompareVersions(ServerVersion, "7.6.21") >= 0)
                {
                    SendRpc(OpRestoreDisplayScale, null, OpAck, 1500);
                    return;
                }
                WritePipeMessage(pipe, writeLock, OpRestoreDisplayScale, null);
            }

            internal bool TryGetHostCursorInfo(int monitorIndex, out int shape, out int width, out int height, bool ignoreVersionCheck = false)
            {
                shape = 1;
                width = 0;
                height = 0;
                if (!ignoreVersionCheck && !string.IsNullOrWhiteSpace(ServerVersion) &&
                    AppUpdater.CompareVersions(ServerVersion, "8.6.1") < 0)
                {
                    return false;
                }
                byte[] req = new byte[4];
                WriteInt32LE(req, 0, monitorIndex);
                byte[] rep = SendRpc(OpGetCursorInfo, req, OpCursorInfoReply, 250);
                if (rep == null || rep.Length < 12) return false;
                shape = ReadInt32LE(rep, 0);
                width = ReadInt32LE(rep, 4);
                height = ReadInt32LE(rep, 8);
                return true;
            }

            internal List<BoBoMonitorDescriptor> EnumerateMonitors()
            {
                byte[] rep = SendRpc(OpEnumerateMonitors, null, OpMonitorsReply, 1500);
                var list = new List<BoBoMonitorDescriptor>();
                if (rep == null || rep.Length < 4) return list;
                int count = ReadInt32LE(rep, 0);
                int off = 4;
                for (int i = 0; i < count && off + 15 <= rep.Length; i++)
                {
                    int idx = ReadInt32LE(rep, off); off += 4;
                    bool pri = rep[off++] != 0;
                    int w = ReadInt32LE(rep, off); off += 4;
                    int h = ReadInt32LE(rep, off); off += 4;
                    int nLen = ReadInt16LE(rep, off); off += 2;
                    if (nLen < 0 || off + nLen > rep.Length) break;
                    string name = nLen > 0 ? Encoding.UTF8.GetString(rep, off, nLen) : ("DISPLAY" + (idx + 1));
                    off += nLen;
                    list.Add(new BoBoMonitorDescriptor
                    {
                        Index = idx,
                        IsPrimary = pri,
                        Width = w,
                        Height = h,
                        Name = name
                    });
                }
                return list;
            }

            private byte[] SendRpc(byte reqOp, byte[] payload, byte expectedReplyOp, int timeoutMs)
            {
                if (disposed || disconnected) return null;
                lock (rpcLock)
                {
                    if (disposed || disconnected) return null;
                    lock (rpcStateLock)
                    {
                        rpcExpectedOp = expectedReplyOp;
                        rpcResultOp = 0;
                        rpcResultPayload = null;
                        rpcEvent.Reset();
                    }
                    if (!WritePipeMessage(pipe, writeLock, reqOp, payload))
                    {
                        lock (rpcStateLock) { rpcExpectedOp = 0; }
                        return null;
                    }
                    bool signaled = rpcEvent.WaitOne(timeoutMs);
                    lock (rpcStateLock)
                    {
                        byte gotOp = rpcResultOp;
                        byte[] gotPayload = rpcResultPayload;
                        rpcExpectedOp = 0;
                        rpcResultPayload = null;
                        return (signaled && gotOp == expectedReplyOp) ? gotPayload : null;
                    }
                }
            }

            private void ReadLoop()
            {
                try
                {
                    while (!disposed && pipe.IsConnected)
                    {
                        byte op;
                        byte[] payload;
                        if (!ReadPipeMessage(pipe, out op, out payload)) break;

                        if (op == OpVideoFrame && payload != null && payload.Length > 14)
                        {
                            bool isKey = payload[0] != 0;
                            int w = ReadInt32LE(payload, 1);
                            int h = ReadInt32LE(payload, 5);
                            uint ts = ReadUInt32LE(payload, 9);
                            lastVideoCodec = payload[13];
                            int dataLen = payload.Length - 14;
                            byte[] frame = new byte[dataLen];
                            Buffer.BlockCopy(payload, 14, frame, 0, dataLen);
                            Action<byte[], bool, int, int, uint> cb = videoHandler;
                            if (cb != null)
                            {
                                try { cb(frame, isKey, w, h, ts); } catch { }
                            }
                        }
                        else if (op == OpLossless444Frame && payload != null && payload.Length > 13)
                        {
                            bool isFull = payload[0] != 0;
                            int w = ReadInt32LE(payload, 1);
                            int h = ReadInt32LE(payload, 5);
                            uint ts = ReadUInt32LE(payload, 9);
                            int dataLen = payload.Length - 13;
                            byte[] frame = new byte[dataLen];
                            Buffer.BlockCopy(payload, 13, frame, 0, dataLen);
                            Action<byte[], bool, int, int, uint> cb = lossless444Handler;
                            if (cb != null)
                            {
                                try { cb(frame, isFull, w, h, ts); } catch { }
                            }
                        }
                        else if (op == OpAudioFrame && payload != null && payload.Length > 13)
                        {
                            int sr = ReadInt32LE(payload, 0);
                            int ch = ReadInt32LE(payload, 4);
                            int samples = ReadInt32LE(payload, 8);
                            lastAudioCodec = payload[12];
                            int dataLen = payload.Length - 13;
                            byte[] audio = new byte[dataLen];
                            Buffer.BlockCopy(payload, 13, audio, 0, dataLen);
                            Action<byte[], int, int, int> cb = audioHandler;
                            if (cb != null)
                            {
                                try { cb(audio, sr, ch, samples); } catch { }
                            }
                        }
                        else if (op == OpCreateReply || op == OpAck || op == OpPong || op == OpSuperDisplayReply ||
                                 op == OpMonitorsReply || op == OpBitrateReply || op == OpRefreshHzReply ||
                                 op == OpDisplayScaleReply || op == OpChallengeReply || op == OpAuthReply ||
                                 op == OpCursorInfoReply)
                        {
                            lock (rpcStateLock)
                            {
                                if (op == rpcExpectedOp || rpcExpectedOp == 0)
                                {
                                    rpcResultOp = op;
                                    rpcResultPayload = payload ?? new byte[0];
                                    try { rpcEvent.Set(); } catch { }
                                }
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    disconnected = true;
                    lock (rpcStateLock)
                    {
                        rpcExpectedOp = 0;
                        try { rpcEvent.Set(); } catch { }
                    }
                    if (!disposed)
                    {
                        Action disc = Disconnected;
                        if (disc != null)
                        {
                            ThreadPool.QueueUserWorkItem(delegate { try { disc(); } catch { } });
                        }
                    }
                }
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                disconnected = true;
                try { pipe.Dispose(); } catch { }
                lock (rpcStateLock)
                {
                    rpcExpectedOp = 0;
                    try { rpcEvent.Set(); } catch { }
                }
                if (readerThread != null && readerThread.IsAlive)
                {
                    try { readerThread.Join(800); } catch { }
                }
                try { rpcEvent.Dispose(); } catch { }
            }
        }

        // ==================== BoBoSecureDesktopBridge ====================

        /// <summary>
        /// 宿主采编/输入统一桥接：优先连接同主机 Session 的 SYSTEM Helper（全程不断流穿透 Winlogon 与 UAC），
        /// 不可用时无缝回退至进程内 BoBoCoreInterop，并在 Helper 重启后自动重连重建采集并请求关键帧。
        /// </summary>
        internal sealed class BoBoSecureDesktopBridge : IDisposable
        {
            private readonly object gate = new object();
            private readonly Func<string> customPipeNameProvider;
            private volatile DesktopHelperClient helperClient;
            private volatile BoBoCoreInterop.BoBoHostNativeHandle localHandle;
            private volatile int cachedVideoCodec = BoBoCoreInterop.VideoCodecH264;
            private volatile int cachedAudioCodec = BoBoCoreInterop.AudioCodecAdpcm;
            private long lastHelperProbeTicks;
            private volatile bool disposed;

            private bool sessionActive;
            private bool recovering;
            private int recoveryCount;
            private int cfgMonitor;
            private int cfgWidth;
            private int cfgHeight;
            private int cfgFps;
            private int cfgBitrateKbps;
            private bool cfgMuteHost;
            private bool cfgRestoreAudioOnStop = true;
            private bool cfgCompositeCursor;
            private bool cfgPreferAac;
            private bool cfgPreferHevc;
            private bool cfgChroma444;
            private Action<byte[], bool, int, int, uint> userOnVideo;
            private Action<byte[], int, int, int> userOnAudio;
            private Action<byte[], bool, int, int, uint> userOnLossless444;

            internal BoBoSecureDesktopBridge(Func<string> pipeNameProvider = null)
            {
                customPipeNameProvider = pipeNameProvider;
            }

            private string ResolveTargetPipeName()
            {
                if (customPipeNameProvider != null) return customPipeNameProvider();
                int sid = GetActiveConsoleSessionIdSafe();
                if (sid < 0) sid = Process.GetCurrentProcess().SessionId;
                return GetPipeNameForSession(sid);
            }

            internal static bool ShouldBypassHelperForLocalDesktop(
                string helperVersion, string appVersion, bool hasCustomPipe, bool secureDesktopBlocked)
            {
                if (hasCustomPipe || secureDesktopBlocked) return false;
                if (string.IsNullOrWhiteSpace(helperVersion) || string.IsNullOrWhiteSpace(appVersion)) return false;
                return AppUpdater.CompareVersions(helperVersion, appVersion) != 0;
            }

            private DesktopHelperClient TryConnectHelper(bool bypassCooldown)
            {
                if (disposed) return null;
                if (customPipeNameProvider == null && IsRunningAsSystem()) return null;

                DesktopHelperClient cur = helperClient;
                if (cur != null && cur.IsConnected) return cur;

                lock (gate)
                {
                    cur = helperClient;
                    if (cur != null && cur.IsConnected) return cur;
                    if (cur != null)
                    {
                        helperClient = null;
                        try { cur.Dispose(); } catch { }
                    }
                    long now = Stopwatch.GetTimestamp();
                    if (!bypassCooldown && lastHelperProbeTicks != 0 &&
                        ((now - lastHelperProbeTicks) * 1000.0 / Stopwatch.Frequency) < 2500.0)
                    {
                        return null;
                    }
                    lastHelperProbeTicks = now;
                }

                string targetPipe = ResolveTargetPipeName();
                if (string.IsNullOrEmpty(targetPipe)) return null;
                DesktopHelperClient client = DesktopHelperClient.TryConnect(targetPipe, ConnectTimeoutMs);
                if (client != null)
                {
                    bool secureBlocked = !BoBoCoreInterop.IsInputDesktopAccessible()
                        || BoBoCoreInterop.IsCurrentSessionConfirmedLocked()
                        || BoBoCoreInterop.IsForegroundUipiBlocked();
                    if (ShouldBypassHelperForLocalDesktop(client.ServerVersion, AppUpdater.CurrentVersion, customPipeNameProvider != null, secureBlocked))
                    {
                        try { client.Dispose(); } catch { }
                        return null;
                    }
                    lock (gate) { lastHelperProbeTicks = 0; }
                }
                return client;
            }

            internal bool IsUsingSystemHelper
            {
                get
                {
                    DesktopHelperClient hc = helperClient;
                    return hc != null && hc.IsConnected;
                }
            }

            internal int RecoveryCount { get { return Volatile.Read(ref recoveryCount); } }

            internal int VideoCodec
            {
                get
                {
                    DesktopHelperClient hc = helperClient;
                    if (hc != null) return hc.VideoCodec;
                    BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                    if (lh != null) return lh.VideoCodec;
                    return cachedVideoCodec;
                }
            }

            internal int AudioCodec
            {
                get
                {
                    DesktopHelperClient hc = helperClient;
                    if (hc != null) return hc.AudioCodec;
                    BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                    if (lh != null) return lh.AudioCodec;
                    return cachedAudioCodec;
                }
            }

            private void AttachHelperClient(DesktopHelperClient client)
            {
                if (client == null) return;
                client.Disconnected += delegate { OnHelperClientDisconnected(client); };
                cachedVideoCodec = client.VideoCodec;
                cachedAudioCodec = client.AudioCodec;
                helperClient = client;
            }

            private void OnHelperClientDisconnected(DesktopHelperClient deadClient)
            {
                bool shouldRecover = false;
                lock (gate)
                {
                    if (disposed || !sessionActive) return;
                    if (object.ReferenceEquals(helperClient, deadClient))
                    {
                        helperClient = null;
                    }
                    if (!recovering)
                    {
                        recovering = true;
                        shouldRecover = true;
                    }
                }
                try { deadClient.Dispose(); } catch { }
                if (shouldRecover)
                {
                    Task.Run(delegate { RecoverHelperSessionLoop(); });
                }
            }

            private void WaitForPendingRecoveryBriefly()
            {
                for (int i = 0; i < 16 && !disposed; i++)
                {
                    lock (gate)
                    {
                        if (!recovering || !sessionActive) return;
                    }
                    Thread.Sleep(40);
                }
            }

            private void RecoverHelperSessionLoop()
            {
                try
                {
                    int[] delays = customPipeNameProvider != null
                        ? new int[] { 40, 80, 120, 180, 260, 400 }
                        : new int[] { 80, 180, 320, 500, 800, 1000, 1200 };

                    for (int attempt = 0; attempt < delays.Length && !disposed; attempt++)
                    {
                        int mon, w, h, fps, bps;
                        bool mute, restoreAudio, comp, pAac, pHevc;
                        Action<byte[], bool, int, int, uint> cbV;
                        Action<byte[], int, int, int> cbA;
                        bool c444;
                        Action<byte[], bool, int, int, uint> cb444;
                        lock (gate)
                        {
                            if (disposed || !sessionActive) return;
                            mon = cfgMonitor;
                            w = cfgWidth;
                            h = cfgHeight;
                            fps = cfgFps;
                            bps = cfgBitrateKbps;
                            mute = cfgMuteHost;
                            restoreAudio = cfgRestoreAudioOnStop;
                            comp = cfgCompositeCursor;
                            pAac = cfgPreferAac;
                            pHevc = cfgPreferHevc;
                            c444 = cfgChroma444;
                            cbV = userOnVideo;
                            cbA = userOnAudio;
                            cb444 = userOnLossless444;
                        }

                        DesktopHelperClient nextClient = TryConnectHelper(true);
                        if (nextClient != null)
                        {
                            string helperErr;
                            if (nextClient.CreateHostSession(
                                mon, w, h, fps, bps, mute, comp, pAac, pHevc,
                                cbV, cbA, out helperErr))
                            {
                                try { nextClient.SetRestoreAudioOnStop(restoreAudio); } catch { }
                                if (c444 && cb444 != null) { try { nextClient.SetChroma444(true, cb444); } catch { } }
                                bool attached = false;
                                lock (gate)
                                {
                                    if (!disposed && sessionActive)
                                    {
                                        DesktopHelperClient prev = helperClient;
                                        BoBoCoreInterop.BoBoHostNativeHandle prevLocal = localHandle;
                                        localHandle = null;
                                        AttachHelperClient(nextClient);
                                        attached = true;
                                        if (prev != null && !object.ReferenceEquals(prev, nextClient))
                                        {
                                            ThreadPool.QueueUserWorkItem(delegate { try { prev.Dispose(); } catch { } });
                                        }
                                        if (prevLocal != null)
                                        {
                                            ThreadPool.QueueUserWorkItem(delegate { try { prevLocal.Dispose(); } catch { } });
                                        }
                                    }
                                }
                                if (attached)
                                {
                                    Interlocked.Increment(ref recoveryCount);
                                    try { nextClient.RequestKeyframe(); } catch { }
                                    return;
                                }
                                try { nextClient.DestroyHostSession(); } catch { }
                            }
                            try { nextClient.Dispose(); } catch { }
                        }

                        try { Thread.Sleep(delays[attempt]); } catch { }
                    }

                    // Helper stayed offline; fall back to in-process capture when interactive desktop is accessible
                    if (!disposed && customPipeNameProvider == null && !IsSecureDesktopBlockedWithoutService())
                    {
                        int mon, w, h, fps, bps;
                        bool mute, comp, pAac, pHevc;
                        Action<byte[], bool, int, int, uint> cbV;
                        Action<byte[], int, int, int> cbA;
                        bool c444;
                        Action<byte[], bool, int, int, uint> cb444;
                        lock (gate)
                        {
                            if (disposed || !sessionActive || localHandle != null || helperClient != null) return;
                            mon = cfgMonitor;
                            w = cfgWidth;
                            h = cfgHeight;
                            fps = cfgFps;
                            bps = cfgBitrateKbps;
                            mute = cfgMuteHost;
                            comp = cfgCompositeCursor;
                            pAac = cfgPreferAac;
                            pHevc = cfgPreferHevc;
                            c444 = cfgChroma444;
                            cbV = userOnVideo;
                            cbA = userOnAudio;
                            cb444 = userOnLossless444;
                        }
                        string localErr;
                        BoBoCoreInterop.BoBoHostNativeHandle fallbackLocal = BoBoCoreInterop.CreateHostSession(
                            mon, w, h, fps, bps, mute, cbV, cbA, out localErr, comp, pAac, pHevc);
                        if (fallbackLocal != null)
                        {
                            if (c444 && cb444 != null) { try { fallbackLocal.SetChroma444(true, cb444); } catch { } }
                            lock (gate)
                            {
                                if (!disposed && sessionActive && helperClient == null && localHandle == null)
                                {
                                    cachedVideoCodec = fallbackLocal.VideoCodec;
                                    cachedAudioCodec = fallbackLocal.AudioCodec;
                                    localHandle = fallbackLocal;
                                    fallbackLocal = null;
                                }
                            }
                            if (fallbackLocal != null)
                            {
                                try { fallbackLocal.Dispose(); } catch { }
                            }
                            else
                            {
                                Interlocked.Increment(ref recoveryCount);
                                try { localHandle.RequestKeyframe(); } catch { }
                            }
                        }
                    }
                }
                finally
                {
                    lock (gate) { recovering = false; }
                }
            }

            internal bool StartHostSession(
                int monitorIndex,
                int targetWidth,
                int targetHeight,
                int fps,
                int bitrateKbps,
                bool muteHostSpeakers,
                bool compositeCursor,
                bool preferAacAudio,
                bool preferHevcVideo,
                Action<byte[], bool, int, int, uint> onVideo,
                Action<byte[], int, int, int> onAudio,
                out string error)
            {
                StopHostSession();
                lock (gate)
                {
                    if (disposed) { error = "Bridge disposed"; return false; }
                    sessionActive = true;
                    recovering = false;
                    cfgMonitor = monitorIndex;
                    cfgWidth = targetWidth;
                    cfgHeight = targetHeight;
                    cfgFps = fps;
                    cfgBitrateKbps = bitrateKbps;
                    cfgMuteHost = muteHostSpeakers;
                    cfgRestoreAudioOnStop = true;
                    cfgCompositeCursor = compositeCursor;
                    cfgPreferAac = preferAacAudio;
                    cfgPreferHevc = preferHevcVideo;
                    userOnVideo = onVideo;
                    userOnAudio = onAudio;
                    lastHelperProbeTicks = 0;
                }

                // Prefer SYSTEM Helper when available so capture survives Winlogon/UAC switches seamlessly.
                // When already on Winlogon/secure desktop, retry helper connection briefly before falling back to local capture.
                bool secureNow = customPipeNameProvider == null &&
                    (!BoBoCoreInterop.IsInputDesktopAccessible() || BoBoCoreInterop.IsCurrentSessionConfirmedLocked());
                int maxHelperAttempts = (secureNow && IsServiceRunning()) ? 3 : 2;
                int[] helperRetryDelays = new int[] { 150, 300 };
                for (int hAttempt = 0; hAttempt < maxHelperAttempts; hAttempt++)
                {
                    if (hAttempt > 0)
                    {
                        if (customPipeNameProvider != null || !IsServiceRunning()) break;
                        try { Thread.Sleep(helperRetryDelays[Math.Min(hAttempt - 1, helperRetryDelays.Length - 1)]); } catch { }
                    }
                    DesktopHelperClient client = TryConnectHelper(true);
                    if (client == null) continue;
                    string helperErr;
                    if (client.CreateHostSession(
                        monitorIndex, targetWidth, targetHeight, fps, bitrateKbps,
                        muteHostSpeakers, compositeCursor, preferAacAudio, preferHevcVideo,
                        onVideo, onAudio, out helperErr))
                    {
                        bool keep = false;
                        lock (gate)
                        {
                            if (!disposed && sessionActive)
                            {
                                AttachHelperClient(client);
                                keep = true;
                            }
                        }
                        if (keep)
                        {
                            error = "";
                            return true;
                        }
                        try { client.DestroyHostSession(); } catch { }
                    }
                    try { client.Dispose(); } catch { }
                    if (!secureNow) break;
                }

                if (customPipeNameProvider != null)
                {
                    lock (gate) { sessionActive = false; }
                    error = "未能连接到测试管道服务。";
                    return false;
                }

                BoBoCoreInterop.BoBoHostNativeHandle local = BoBoCoreInterop.CreateHostSession(
                    monitorIndex, targetWidth, targetHeight, fps, bitrateKbps, muteHostSpeakers,
                    onVideo, onAudio, out error, compositeCursor, preferAacAudio, preferHevcVideo);
                if (local == null)
                {
                    lock (gate) { sessionActive = false; }
                    return false;
                }
                bool keepLocal = false;
                lock (gate)
                {
                    if (!disposed && sessionActive)
                    {
                        cachedVideoCodec = local.VideoCodec;
                        cachedAudioCodec = local.AudioCodec;
                        localHandle = local;
                        keepLocal = true;
                    }
                }
                if (!keepLocal)
                {
                    try { local.Dispose(); } catch { }
                    error = "会话已关闭。";
                    return false;
                }
                return true;
            }

            internal bool Reconfigure(int monitorIndex, int width, int height, int fps, int bitrateKbps, bool? preferHevc = null)
            {
                if (disposed) return false;
                lock (gate)
                {
                    if (disposed || !sessionActive) return false;
                    cfgMonitor = monitorIndex;
                    cfgWidth = width;
                    cfgHeight = height;
                    cfgFps = fps;
                    cfgBitrateKbps = bitrateKbps;
                    if (preferHevc.HasValue) cfgPreferHevc = preferHevc.Value;
                }

                DesktopHelperClient hc = helperClient;
                BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                if (hc == null && lh == null && recovering)
                {
                    WaitForPendingRecoveryBriefly();
                    hc = helperClient;
                    lh = localHandle;
                }

                if (hc != null && hc.IsConnected)
                {
                    bool ok = hc.Reconfigure(monitorIndex, width, height, fps, bitrateKbps, preferHevc);
                    if (ok) cachedVideoCodec = hc.VideoCodec;
                    return ok;
                }
                if (lh != null)
                {
                    bool ok = lh.Reconfigure(monitorIndex, width, height, fps, bitrateKbps, preferHevc);
                    if (ok) cachedVideoCodec = lh.VideoCodec;
                    return ok;
                }
                return false;
            }

            internal bool SetBitrate(int bitrateKbps)
            {
                if (disposed) return false;
                lock (gate)
                {
                    if (disposed) return false;
                    cfgBitrateKbps = bitrateKbps;
                }
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected) { hc.SetBitrate(bitrateKbps); return true; }
                BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                if (lh != null) return lh.SetBitrate(bitrateKbps);
                return false;
            }

            internal bool SetFps(int fps)
            {
                if (disposed) return false;
                lock (gate)
                {
                    if (disposed) return false;
                    cfgFps = fps;
                }
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected) { hc.SetFps(fps); return true; }
                BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                if (lh != null) return lh.SetFps(fps);
                return false;
            }

            internal void SetTransportBacklogMs(int backlogMs)
            {
                if (disposed) return;
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    hc.SetTransportBacklogMs(backlogMs);
                    return;
                }
                BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                if (lh != null) lh.SetTransportBacklogMs(backlogMs);
            }

            internal void SetCompositeCursor(bool enable)
            {
                if (disposed) return;
                lock (gate) { cfgCompositeCursor = enable; }
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected) hc.SetCompositeCursor(enable);
                else
                {
                    BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                    if (lh != null) lh.SetCompositeCursor(enable);
                }
            }

            internal void RequestKeyframe()
            {
                if (disposed) return;
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected) hc.RequestKeyframe();
                else
                {
                    BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                    if (lh != null) lh.RequestKeyframe();
                }
            }

            internal void SetMuteHost(bool mute)
            {
                if (disposed) return;
                lock (gate) { cfgMuteHost = mute; }
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected) hc.SetMuteHost(mute);
                else
                {
                    BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                    if (lh != null) lh.SetMuteHost(mute);
                }
            }

            internal void SetRestoreAudioOnStop(bool restore)
            {
                if (disposed) return;
                lock (gate) { cfgRestoreAudioOnStop = restore; }
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected) hc.SetRestoreAudioOnStop(restore);
                else
                {
                    BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                    if (lh != null) lh.SetRestoreAudioOnStop(restore);
                }
            }

            internal void SetChroma444(bool enable, Action<byte[], bool, int, int, uint> onLossless444)
            {
                if (disposed) return;
                lock (gate)
                {
                    cfgChroma444 = enable;
                    userOnLossless444 = enable ? onLossless444 : null;
                }
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    hc.SetChroma444(enable, onLossless444);
                    return;
                }
                BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                if (lh != null) lh.SetChroma444(enable, onLossless444);
            }

            internal int ActualBitrateKbps
            {
                get
                {
                    if (disposed) return 0;
                    DesktopHelperClient hc = helperClient;
                    if (hc != null && hc.IsConnected) return hc.GetActualBitrateKbps();
                    BoBoCoreInterop.BoBoHostNativeHandle lh = localHandle;
                    if (lh != null) return lh.ActualBitrateKbps;
                    return 0;
                }
            }

            internal void InjectInput(int monitorIndex, BoBoInputPacket pkt)
            {
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    Action<BoBoInputPacket> hook = BoBoCoreInterop.RemoteInputHook;
                    if (hook != null) hook(pkt);
                    hc.InjectInput(monitorIndex, pkt);
                    return;
                }
                BoBoCoreInterop.InjectInput(monitorIndex, pkt);
            }

            internal void InjectUnicodeText(string text)
            {
                if (string.IsNullOrEmpty(text)) return;
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    Action textHook = BoBoCoreInterop.RemoteTextInputHook;
                    if (textHook != null) textHook();
                    hc.InjectUnicodeText(text);
                    return;
                }
                BoBoCoreInterop.InjectUnicodeText(text);
            }

            internal bool SendSAS()
            {
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    hc.SendSAS();
                    return true;
                }
                using (DesktopHelperClient temp = TryConnectHelper(false))
                {
                    if (temp != null && temp.IsConnected)
                    {
                        temp.SendSAS();
                        return true;
                    }
                }
                return BoBoCoreInterop.SendSAS();
            }

            internal bool ApplySuperDisplay(int monitorIndex, int clientW, int clientH, out int actualW, out int actualH)
            {
                int unusedHz;
                return ApplySuperDisplay(monitorIndex, clientW, clientH, 0, out actualW, out actualH, out unusedHz);
            }

            internal bool ApplySuperDisplay(int monitorIndex, int clientW, int clientH, int targetFps, out int actualW, out int actualH, out int actualHz)
            {
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    return hc.ApplySuperDisplay(monitorIndex, clientW, clientH, targetFps, out actualW, out actualH, out actualHz);
                }
                using (DesktopHelperClient temp = TryConnectHelper(false))
                {
                    if (temp != null && temp.IsConnected)
                    {
                        return temp.ApplySuperDisplay(monitorIndex, clientW, clientH, targetFps, out actualW, out actualH, out actualHz);
                    }
                }
                return BoBoCoreInterop.ApplySuperDisplayEx(monitorIndex, clientW, clientH, targetFps, out actualW, out actualH, out actualHz);
            }

            internal int GetMonitorRefreshHz(int monitorIndex)
            {
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    int hz = hc.GetMonitorRefreshHz(monitorIndex);
                    if (hz > 0) return hz;
                }
                return BoBoCoreInterop.GetMonitorRefreshHz(monitorIndex);
            }

            internal void RestoreSuperDisplay()
            {
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    hc.RestoreSuperDisplay();
                    return;
                }
                using (DesktopHelperClient temp = TryConnectHelper(false))
                {
                    if (temp != null && temp.IsConnected)
                    {
                        temp.RestoreSuperDisplay();
                        return;
                    }
                }
                BoBoCoreInterop.RestoreSuperDisplay();
            }

            internal int GetDisplayScale(int monitorIndex)
            {
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    int sc = hc.GetDisplayScale(monitorIndex);
                    if (sc > 0) return sc;
                }
                return BoBoCoreInterop.GetDisplayScale(monitorIndex);
            }

            internal int SetDisplayScale(int monitorIndex, int scalePercent)
            {
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    int sc = hc.SetDisplayScale(monitorIndex, scalePercent);
                    if (sc > 0) return sc;
                }
                using (DesktopHelperClient temp = TryConnectHelper(false))
                {
                    if (temp != null && temp.IsConnected)
                    {
                        int sc = temp.SetDisplayScale(monitorIndex, scalePercent);
                        if (sc > 0) return sc;
                    }
                }
                return BoBoCoreInterop.SetDisplayScale(monitorIndex, scalePercent);
            }

            internal void RestoreDisplayScale()
            {
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    hc.RestoreDisplayScale();
                    return;
                }
                using (DesktopHelperClient temp = TryConnectHelper(false))
                {
                    if (temp != null && temp.IsConnected)
                    {
                        temp.RestoreDisplayScale();
                        return;
                    }
                }
                BoBoCoreInterop.RestoreDisplayScale();
            }

            internal static int ResolveCursorShapeForDesktop(int rawShape, bool inputDesktopAccessible, bool sessionConfirmedLocked)
            {
                if (rawShape > 0) return rawShape;
                // Never send hidden cursor (0) on Winlogon/UAC secure desktop; fall back to visible arrow (1).
                return (!inputDesktopAccessible || sessionConfirmedLocked) ? 1 : 0;
            }

            internal int GetHostCursorInfo(int monitorIndex, out int width, out int height)
            {
                width = 0;
                height = 0;
                bool desktopAccessible = BoBoCoreInterop.IsInputDesktopAccessible();
                bool sessionLocked = BoBoCoreInterop.IsCurrentSessionConfirmedLocked();
                if (desktopAccessible && !sessionLocked)
                {
                    return BoBoCoreInterop.GetHostCursorInfo(monitorIndex, out width, out height);
                }
                int rawShape = 0;
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected &&
                    hc.TryGetHostCursorInfo(monitorIndex, out rawShape, out width, out height, customPipeNameProvider != null))
                {
                    int resolved = ResolveCursorShapeForDesktop(rawShape, desktopAccessible, sessionLocked);
                    if (resolved != rawShape) { width = 0; height = 0; }
                    return resolved;
                }
                rawShape = BoBoCoreInterop.GetHostCursorInfo(monitorIndex, out width, out height);
                int fallback = ResolveCursorShapeForDesktop(rawShape, desktopAccessible, sessionLocked);
                if (fallback != rawShape) { width = 0; height = 0; }
                return fallback;
            }

            internal List<BoBoMonitorDescriptor> EnumerateMonitors()
            {
                DesktopHelperClient hc = helperClient;
                if (hc != null && hc.IsConnected)
                {
                    List<BoBoMonitorDescriptor> remoteMons = hc.EnumerateMonitors();
                    if (remoteMons != null && remoteMons.Count > 0) return remoteMons;
                }
                using (DesktopHelperClient temp = TryConnectHelper(false))
                {
                    if (temp != null && temp.IsConnected)
                    {
                        List<BoBoMonitorDescriptor> remoteMons = temp.EnumerateMonitors();
                        if (remoteMons != null && remoteMons.Count > 0) return remoteMons;
                    }
                }
                return BoBoCoreInterop.EnumerateMonitors();
            }

            internal void EnsureHelperIfSecureDesktopLocked()
            {
                if (disposed || customPipeNameProvider != null || IsRunningAsSystem()) return;
                if (helperClient != null && helperClient.IsConnected) return;
                if (!BoBoCoreInterop.IsCurrentSessionConfirmedLocked() && BoBoCoreInterop.IsInputDesktopAccessible()) return;
                bool startPromote = false;
                lock (gate)
                {
                    if (disposed || !sessionActive || recovering || (helperClient != null && helperClient.IsConnected)) return;
                    long now = Stopwatch.GetTimestamp();
                    if (lastHelperProbeTicks != 0 && ((now - lastHelperProbeTicks) * 1000.0 / Stopwatch.Frequency) < 1500.0)
                        return;
                    lastHelperProbeTicks = now;
                    recovering = true;
                    startPromote = true;
                }
                if (startPromote)
                {
                    Task.Run(delegate { RecoverHelperSessionLoop(); });
                }
            }

            internal bool IsSecureDesktopBlockedWithoutService()
            {
                if (IsUsingSystemHelper || IsRunningAsSystem()) return false;
                return !BoBoCoreInterop.IsInputDesktopAccessible()
                    || BoBoCoreInterop.IsCurrentSessionConfirmedLocked()
                    || BoBoCoreInterop.IsForegroundUipiBlocked();
            }

            internal void StopHostSession()
            {
                DesktopHelperClient hc;
                BoBoCoreInterop.BoBoHostNativeHandle lh;
                lock (gate)
                {
                    sessionActive = false;
                    recovering = false;
                    hc = helperClient;
                    lh = localHandle;
                    localHandle = null;
                    helperClient = null;
                    userOnVideo = null;
                    userOnAudio = null;
                    cfgChroma444 = false;
                    userOnLossless444 = null;
                }
                if (hc != null)
                {
                    try { hc.DestroyHostSession(); } catch { }
                    try { hc.Dispose(); } catch { }
                }
                if (lh != null)
                {
                    try { lh.Dispose(); } catch { }
                }
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                StopHostSession();
            }
        }

        // ==================== Win32 SCM & Token P/Invokes ====================

        private const uint SC_MANAGER_CONNECT = 0x0001u;
        private const uint SC_MANAGER_ALL_ACCESS = 0xF003Fu;
        private const uint SERVICE_QUERY_CONFIG = 0x0001u;
        private const uint SERVICE_ALL_ACCESS = 0xF01FFu;
        private const uint SERVICE_NO_CHANGE = 0xFFFFFFFFu;
        private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010u;
        private const uint SERVICE_AUTO_START = 0x00000002u;
        private const uint SERVICE_ERROR_NORMAL = 0x00000001u;
        private const int ERROR_SERVICE_MARKED_FOR_DELETE = 1072;
        private const int SERVICE_CONFIG_DESCRIPTION = 1;
        private const int SERVICE_CONFIG_FAILURE_ACTIONS = 2;
        private const int SC_ACTION_RESTART = 1;

        private const uint TOKEN_ALL_ACCESS = 0xF01FFu;
        private const int SecurityImpersonation = 2;
        private const int TokenPrimary = 1;
        private const int TokenUser = 1;
        private const int TokenSessionId = 12;
        private const int TokenUIAccess = 26;
        private const int STARTF_USESHOWWINDOW = 0x00000001;
        private const short SW_HIDE = 0;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400u;
        private const uint CREATE_NO_WINDOW = 0x08000000u;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct QUERY_SERVICE_CONFIG
        {
            public uint dwServiceType;
            public uint dwStartType;
            public uint dwErrorControl;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpBinaryPathName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpLoadOrderGroup;
            public uint dwTagId;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpDependencies;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpServiceStartName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpDisplayName;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SC_ACTION
        {
            public int Type;
            public uint Delay;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SERVICE_FAILURE_ACTIONS
        {
            public int dwResetPeriod;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpRebootMsg;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpCommand;
            public int cActions;
            public IntPtr lpsaActions;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SERVICE_DESCRIPTION
        {
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpDescription;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManagerW(string lpMachineName, string lpDatabaseName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryServiceConfigW(IntPtr hService, IntPtr lpServiceConfig, int cbBufSize, out int pcbBytesNeeded);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateServiceW(
            IntPtr hSCManager,
            string lpServiceName,
            string lpDisplayName,
            uint dwDesiredAccess,
            uint dwServiceType,
            uint dwStartType,
            uint dwErrorControl,
            string lpBinaryPathName,
            string lpLoadOrderGroup,
            IntPtr lpdwTagId,
            string lpDependencies,
            string lpServiceStartName,
            string lpPassword);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ChangeServiceConfigW(
            IntPtr hService,
            uint dwServiceType,
            uint dwStartType,
            uint dwErrorControl,
            string lpBinaryPathName,
            string lpLoadOrderGroup,
            IntPtr lpdwTagId,
            string lpDependencies,
            string lpServiceStartName,
            string lpPassword,
            string lpDisplayName);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ChangeServiceConfig2W(IntPtr hService, int dwInfoLevel, IntPtr lpInfo);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteService(IntPtr hService);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseServiceHandle(IntPtr hSCObject);

        [DllImport("kernel32.dll")]
        private static extern uint WTSGetActiveConsoleSessionId();

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DuplicateTokenEx(
            IntPtr hExistingToken,
            uint dwDesiredAccess,
            IntPtr lpTokenAttributes,
            int ImpersonationLevel,
            int TokenType,
            out IntPtr phNewToken);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetTokenInformation(IntPtr TokenHandle, int TokenInformationClass, ref uint TokenInformation, int TokenInformationLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation(IntPtr TokenHandle, int TokenInformationClass, IntPtr TokenInformation, int TokenInformationLength, out int ReturnLength);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSQueryUserToken(uint SessionId, out IntPtr phToken);

        [DllImport("userenv.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, [MarshalAs(UnmanagedType.Bool)] bool bInherit);

        [DllImport("userenv.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000u;
        private const uint FileAccessReadAttributes = 0x80u;
        private const uint FileShareAll = 0x00000007u;
        private const uint OpenExisting = 3u;
        private const uint VolumeNameDos = 0x0u;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            SafeFileHandle hFile,
            StringBuilder lpszFilePath,
            uint cchFilePath,
            uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetNamedPipeClientProcessId(IntPtr Pipe, out uint ClientProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessAsUserW(
            IntPtr hToken,
            string lpApplicationName,
            string lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("imm32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ImmDisableIME(uint idThread);
    }
}
