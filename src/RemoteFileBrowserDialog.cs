using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Theme = DualRemote.RemoteTheme;

namespace DualRemote
{
    /// <summary>
    /// 远控会话内双向文件浏览器：通过已认证 TLS 1.2 + 身份钉扎链路浏览被控端目录，
    /// 支持多选文件批量拉取、断点续传、SHA-256 校验与一键打开本机接收文件夹。
    /// </summary>
    internal sealed class RemoteFileBrowserDialog : Form
    {
        private readonly string primaryHost;
        private readonly int primaryPort;
        private readonly List<string> alternateEndpoints;
        private readonly BoBoIdentityStore identityStore;
        private string pinnedNodeId;
        private string pinnedThumbprint;
        private readonly string v8RelayBaseUrl;
        private readonly string v8TargetDeviceCode;

        private readonly TextBox pathBox;
        private readonly Button rootBtn;
        private readonly Button upBtn;
        private readonly Button refreshBtn;
        private readonly ListView listView;
        private readonly Label statusLabel;
        private readonly Button pullBtn;
        private readonly Button resumeBtn;
        private readonly Button openLocalBtn;
        private readonly Button closeBtn;

        private string currentPath = "";
        private string parentPath = "";
        private bool busy;
        private CancellationTokenSource activeCts;
        private int transferOpGen;
        private readonly List<BoBoRemoteDirEntry> currentEntries = new List<BoBoRemoteDirEntry>();
        private readonly List<BoBoRemoteDirEntry> resumableEntries = new List<BoBoRemoteDirEntry>();
        private readonly HashSet<string> cachedIncompletePullPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal Action<string> OnNotifyStreamHost;

        internal RemoteFileBrowserDialog(
            string hostDisplayName,
            string primaryHost,
            int primaryPort,
            List<string> alternateEndpoints,
            string pinnedNodeId,
            string pinnedThumbprint,
            BoBoIdentityStore identityStore,
            Icon appIcon,
            string v8RelayBaseUrl = "",
            string v8TargetDeviceCode = "")
        {
            this.primaryHost = primaryHost ?? "";
            this.primaryPort = primaryPort > 0 ? primaryPort : BoBoProtocol.DefaultTcpPort;
            this.alternateEndpoints = alternateEndpoints != null ? new List<string>(alternateEndpoints) : new List<string>();
            this.pinnedNodeId = pinnedNodeId ?? "";
            this.pinnedThumbprint = pinnedThumbprint ?? "";
            this.identityStore = identityStore ?? BoBoIdentityStore.Default;
            this.v8RelayBaseUrl = v8RelayBaseUrl ?? "";
            this.v8TargetDeviceCode = v8TargetDeviceCode ?? "";

            float dpi = Theme.GetDpiScale(this);
            Text = "从被控端取回文件 — " + (string.IsNullOrEmpty(hostDisplayName) ? this.primaryHost : hostDisplayName);
            if (appIcon != null) Icon = appIcon;
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size((int)Math.Round(660 * dpi), (int)Math.Round(460 * dpi));
            ClientSize = new Size((int)Math.Round(760 * dpi), (int)Math.Round(540 * dpi));
            BackColor = Theme.Workspace;
            ForeColor = Theme.Ink;
            Font = Theme.GetFont(Theme.TextSize.Body);

            var rootLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding((int)Math.Round(14 * dpi)),
                BackColor = Theme.Workspace
            };
            rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var navBar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 4,
                RowCount = 1,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, (int)Math.Round(10 * dpi)),
                BackColor = Theme.Workspace
            };
            navBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            navBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            navBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            navBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            int btnH = Math.Max(30, (int)Math.Round(32 * dpi));
            rootBtn = Theme.Action("根目录", Theme.ButtonStyle.Secondary, Theme.Glyph.Desktop);
            rootBtn.AutoSize = true;
            rootBtn.MinimumSize = new Size(0, btnH);
            rootBtn.Margin = new Padding(0, 0, (int)Math.Round(6 * dpi), 0);
            rootBtn.Click += async delegate { await LoadDirectoryAsync(""); };

            upBtn = Theme.Action("上级", Theme.ButtonStyle.Secondary, Theme.Glyph.ChevronUp);
            upBtn.AutoSize = true;
            upBtn.MinimumSize = new Size(0, btnH);
            upBtn.Margin = new Padding(0, 0, (int)Math.Round(8 * dpi), 0);
            upBtn.Enabled = false;
            upBtn.Click += async delegate { await LoadDirectoryAsync(parentPath); };

            pathBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = Theme.GetFont(Theme.TextSize.Body),
                BackColor = Theme.Paper,
                ForeColor = Theme.Ink,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, (int)Math.Round(3 * dpi), (int)Math.Round(8 * dpi), (int)Math.Round(3 * dpi))
            };
            pathBox.KeyDown += async delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    await LoadDirectoryAsync(pathBox.Text.Trim());
                }
            };

            refreshBtn = Theme.Action("刷新", Theme.ButtonStyle.Secondary, Theme.Glyph.Refresh);
            refreshBtn.AutoSize = true;
            refreshBtn.MinimumSize = new Size(0, btnH);
            refreshBtn.Click += async delegate { await LoadDirectoryAsync(currentPath); };

            navBar.Controls.Add(rootBtn, 0, 0);
            navBar.Controls.Add(upBtn, 1, 0);
            navBar.Controls.Add(pathBox, 2, 0);
            navBar.Controls.Add(refreshBtn, 3, 0);
            rootLayout.Controls.Add(navBar, 0, 0);

            listView = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = true,
                HideSelection = false,
                GridLines = true,
                BackColor = Theme.Paper,
                ForeColor = Theme.Ink,
                Font = Theme.GetFont(Theme.TextSize.Body),
                BorderStyle = BorderStyle.FixedSingle
            };
            listView.Columns.Add("名称", (int)Math.Round(360 * dpi));
            listView.Columns.Add("类型", (int)Math.Round(90 * dpi));
            listView.Columns.Add("大小", (int)Math.Round(110 * dpi), HorizontalAlignment.Right);
            listView.Columns.Add("修改时间", (int)Math.Round(150 * dpi));
            listView.SelectedIndexChanged += delegate { RefreshSelectionUi(); };
            listView.DoubleClick += async delegate
            {
                if (busy || listView.SelectedItems.Count == 0) return;
                var entry = listView.SelectedItems[0].Tag as BoBoRemoteDirEntry;
                if (entry == null) return;
                if (entry.IsDirectory)
                {
                    await LoadDirectoryAsync(entry.FullPath);
                }
                else
                {
                    await PullSelectedFilesAsync();
                }
            };
            rootLayout.Controls.Add(listView, 0, 1);

            var bottomBar = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                ColumnCount = 2,
                RowCount = 1,
                AutoSize = true,
                Margin = new Padding(0, (int)Math.Round(10 * dpi), 0, 0),
                BackColor = Theme.Workspace
            };
            bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            statusLabel = Theme.Text("正在连接被控端目录…", Theme.TextSize.Small, Theme.Muted);
            statusLabel.Padding = new Padding(0, 0, (int)Math.Round(10 * dpi), 0);

            var btnFlow = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.RightToLeft,
                BackColor = Color.Transparent,
                Margin = Padding.Empty
            };

            closeBtn = Theme.Action("关闭", Theme.ButtonStyle.Secondary, Theme.Glyph.Close);
            closeBtn.AutoSize = true;
            closeBtn.MinimumSize = new Size(0, btnH);
            closeBtn.Click += delegate { Close(); };

            pullBtn = Theme.Action("取回到本机", Theme.ButtonStyle.Primary, Theme.Glyph.CloudDownload);
            pullBtn.AutoSize = true;
            pullBtn.MinimumSize = new Size(0, btnH);
            pullBtn.Margin = new Padding(0, 0, (int)Math.Round(8 * dpi), 0);
            pullBtn.Enabled = false;
            pullBtn.Click += async delegate { await PullSelectedFilesAsync(); };

            resumeBtn = Theme.Action("继续传输", Theme.ButtonStyle.Secondary, Theme.Glyph.Refresh);
            resumeBtn.AutoSize = true;
            resumeBtn.MinimumSize = new Size(0, btnH);
            resumeBtn.Margin = new Padding(0, 0, (int)Math.Round(8 * dpi), 0);
            resumeBtn.Enabled = false;
            resumeBtn.Click += async delegate { await ResumePendingFilesAsync(); };

            openLocalBtn = Theme.Action("打开本机接收夹", Theme.ButtonStyle.Secondary, Theme.Glyph.Folder);
            openLocalBtn.AutoSize = true;
            openLocalBtn.MinimumSize = new Size(0, btnH);
            openLocalBtn.Margin = new Padding(0, 0, (int)Math.Round(8 * dpi), 0);
            openLocalBtn.Click += delegate
            {
                try
                {
                    string recvDir = BoBoStreamClient.GetDefaultReceiveDirectory();
                    Directory.CreateDirectory(recvDir);
                    using (Process p = Process.Start(new ProcessStartInfo { FileName = recvDir, UseShellExecute = true })) { }
                }
                catch { }
            };

            btnFlow.Controls.Add(closeBtn);
            btnFlow.Controls.Add(pullBtn);
            btnFlow.Controls.Add(resumeBtn);
            btnFlow.Controls.Add(openLocalBtn);

            bottomBar.Controls.Add(statusLabel, 0, 0);
            bottomBar.Controls.Add(btnFlow, 1, 0);
            rootLayout.Controls.Add(bottomBar, 0, 2);

            Controls.Add(rootLayout);

            Shown += async delegate { await LoadDirectoryAsync(""); };
            FormClosing += delegate
            {
                CancelActiveOp();
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) CancelActiveOp();
            base.Dispose(disposing);
        }

        private void CancelActiveOp()
        {
            CancellationTokenSource cts = activeCts;
            activeCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
        }

        private void RefreshIncompletePullCache()
        {
            cachedIncompletePullPaths.Clear();
            string recvDir = BoBoStreamClient.GetDefaultReceiveDirectory();
            string scope = !string.IsNullOrEmpty(pinnedNodeId) ? pinnedNodeId : primaryHost;
            for (int i = 0; i < currentEntries.Count; i++)
            {
                BoBoRemoteDirEntry entry = currentEntries[i];
                if (entry == null || entry.IsDirectory || string.IsNullOrWhiteSpace(entry.FullPath)) continue;
                try
                {
                    if (BoBoStreamClient.HasIncompletePullForEntry(recvDir, scope, entry.FullPath, entry.SizeBytes, entry.LastWriteUtcTicks))
                        cachedIncompletePullPaths.Add(entry.FullPath);
                }
                catch { }
            }
        }

        private void SetBusyState(bool isBusy)
        {
            busy = isBusy;
            rootBtn.Enabled = !isBusy;
            upBtn.Enabled = !isBusy && !string.IsNullOrEmpty(currentPath);
            refreshBtn.Enabled = !isBusy;
            pathBox.ReadOnly = isBusy;
            RefreshSelectionUi();
        }

        private void RefreshSelectionUi()
        {
            if (busy)
            {
                pullBtn.Enabled = false;
                resumeBtn.Enabled = false;
                return;
            }
            int fileCount = 0;
            bool selectedResumable = false;
            foreach (ListViewItem item in listView.SelectedItems)
            {
                var entry = item.Tag as BoBoRemoteDirEntry;
                if (entry != null && !entry.IsDirectory)
                {
                    fileCount++;
                    if (!selectedResumable && !string.IsNullOrEmpty(entry.FullPath) && cachedIncompletePullPaths.Contains(entry.FullPath))
                    {
                        selectedResumable = true;
                    }
                    else if (!selectedResumable)
                    {
                        for (int ri = 0; ri < resumableEntries.Count; ri++)
                        {
                            if (string.Equals(resumableEntries[ri].FullPath, entry.FullPath, StringComparison.OrdinalIgnoreCase))
                            {
                                selectedResumable = true;
                                break;
                            }
                        }
                    }
                }
            }
            pullBtn.Enabled = fileCount > 0;
            pullBtn.Text = fileCount > 1 ? ("取回 " + fileCount + " 个文件") : "取回到本机";
            resumeBtn.Enabled = selectedResumable || resumableEntries.Count > 0;
        }

        private static string FormatByteSize(long bytes)
        {
            if (bytes < 0) return "-";
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            if (bytes < 1024L * 1024L) return (bytes / 1024.0).ToString("F1", CultureInfo.InvariantCulture) + " KB";
            if (bytes < 1024L * 1024L * 1024L) return (bytes / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture) + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("F2", CultureInfo.InvariantCulture) + " GB";
        }

        private async Task LoadDirectoryAsync(string targetPath)
        {
            if (IsDisposed || busy) return;
            CancelActiveOp();
            var cts = new CancellationTokenSource();
            activeCts = cts;
            SetBusyState(true);
            statusLabel.ForeColor = Theme.Muted;
            statusLabel.Text = string.IsNullOrEmpty(targetPath) ? "正在获取被控端常用目录与磁盘列表…" : ("正在读取 " + targetPath + "…");

            try
            {
                BoBoRemoteDirListing listing = await BoBoStreamClient.ListRemoteDirectoryWithFailoverAsync(
                    primaryHost, primaryPort, alternateEndpoints, targetPath ?? "",
                    identityStore, cts.Token, pinnedNodeId, pinnedThumbprint, v8RelayBaseUrl, v8TargetDeviceCode);
                if (IsDisposed || cts.IsCancellationRequested) return;

                if (!listing.IdentityConflict)
                {
                    if (string.IsNullOrEmpty(pinnedNodeId) && !string.IsNullOrEmpty(listing.RemoteNodeId))
                        pinnedNodeId = listing.RemoteNodeId;
                    if (string.IsNullOrEmpty(pinnedThumbprint) && !string.IsNullOrEmpty(listing.RemoteThumbprint))
                        pinnedThumbprint = listing.RemoteThumbprint;
                }

                if (!listing.Ok)
                {
                    statusLabel.ForeColor = Theme.Alert;
                    statusLabel.Text = string.IsNullOrEmpty(listing.Error) ? "读取远端目录失败。" : listing.Error;
                    return;
                }

                currentPath = listing.CurrentPath ?? "";
                parentPath = listing.ParentPath ?? "";
                pathBox.Text = currentPath;
                currentEntries.Clear();
                if (listing.Entries != null) currentEntries.AddRange(listing.Entries);

                listView.BeginUpdate();
                try
                {
                    listView.Items.Clear();
                    for (int i = 0; i < currentEntries.Count; i++)
                    {
                        BoBoRemoteDirEntry e = currentEntries[i];
                        var item = new ListViewItem(e.Name ?? "");
                        item.SubItems.Add(e.IsDirectory ? "文件夹" : "文件");
                        item.SubItems.Add(e.IsDirectory ? "-" : FormatByteSize(e.SizeBytes));
                        string tsText = e.LastWriteUtcTicks > 0
                            ? new DateTime(e.LastWriteUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                            : "-";
                        item.SubItems.Add(tsText);
                        item.Tag = e;
                        listView.Items.Add(item);
                    }
                }
                finally
                {
                    listView.EndUpdate();
                }

                statusLabel.ForeColor = Theme.Muted;
                statusLabel.Text = string.IsNullOrEmpty(currentPath)
                    ? "请选择磁盘或常用目录；双击文件夹进入，多选文件后点击「取回到本机」（支持断点续传）。"
                    : ("当前目录共 " + currentEntries.Count + " 项 · 可多选文件批量取回至「下载\\BoBoRemote」");
                RefreshIncompletePullCache();
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    statusLabel.ForeColor = Theme.Alert;
                    statusLabel.Text = "读取目录异常：" + ex.Message;
                }
            }
            finally
            {
                if (object.ReferenceEquals(activeCts, cts)) activeCts = null;
                try { cts.Dispose(); } catch { }
                if (!IsDisposed) SetBusyState(false);
            }
        }

        private async Task ResumePendingFilesAsync()
        {
            if (IsDisposed || busy) return;
            var targets = new List<BoBoRemoteDirEntry>();
            try
            {
                RefreshIncompletePullCache();
                foreach (ListViewItem item in listView.SelectedItems)
                {
                    var e = item.Tag as BoBoRemoteDirEntry;
                    if (e != null && !e.IsDirectory && !string.IsNullOrWhiteSpace(e.FullPath) &&
                        cachedIncompletePullPaths.Contains(e.FullPath))
                    {
                        targets.Add(e);
                    }
                }
            }
            catch { }
            if (targets.Count == 0 && resumableEntries.Count > 0)
            {
                targets.AddRange(resumableEntries);
            }
            if (targets.Count == 0)
            {
                await PullSelectedFilesAsync();
                return;
            }
            await PullEntriesInternalAsync(targets);
        }

        private Task PullSelectedFilesAsync()
        {
            if (IsDisposed || busy) return Task.FromResult(0);
            var targets = new List<BoBoRemoteDirEntry>();
            foreach (ListViewItem item in listView.SelectedItems)
            {
                var e = item.Tag as BoBoRemoteDirEntry;
                if (e != null && !e.IsDirectory && !string.IsNullOrWhiteSpace(e.FullPath))
                    targets.Add(e);
            }
            if (targets.Count == 0) return Task.FromResult(0);
            return PullEntriesInternalAsync(targets);
        }

        private async Task PullEntriesInternalAsync(List<BoBoRemoteDirEntry> targets)
        {
            if (IsDisposed || busy || targets == null || targets.Count == 0) return;

            CancelActiveOp();
            var cts = new CancellationTokenSource();
            activeCts = cts;
            int myOpGen = Interlocked.Increment(ref transferOpGen);
            SetBusyState(true);

            string localSaveDir = BoBoStreamClient.GetDefaultReceiveDirectory();
            int okCount = 0;
            string lastErr = "";
            string lastSavedPath = "";

            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    if (IsDisposed || cts.IsCancellationRequested) break;
                    BoBoRemoteDirEntry entry = targets[i];
                    int indexShown = i + 1;
                    int totalShown = targets.Count;
                    string scope = !string.IsNullOrEmpty(pinnedNodeId) ? pinnedNodeId : primaryHost;
                    string tid = BoBoStreamClient.ComputeDeterministicTransferId(scope, entry.FullPath, entry.SizeBytes, entry.LastWriteUtcTicks);

                    statusLabel.ForeColor = Theme.Accent;
                    statusLabel.Text = "正在取回 (" + indexShown + "/" + totalShown + ") " + entry.Name + "…";

                    long lastUiTicks = 0;
                    int lastUiPct = -1;
                    bool lastUiPrep = false;
                    BoBoFileTransferProgress latestProg = null;
                    int uiQueued = 0;

                    BoBoFileTransferProgress res = await BoBoStreamClient.PullFileWithFailoverAsync(
                        primaryHost,
                        primaryPort,
                        alternateEndpoints,
                        entry.FullPath,
                        localSaveDir,
                        identityStore,
                        delegate(BoBoFileTransferProgress p)
                        {
                            if (p == null || IsDisposed || !IsHandleCreated) return;
                            int pct = p.TotalBytes > 0
                                ? (int)Math.Min(100, ((p.Preparing ? p.PreparedBytes : p.BytesTransferred) * 100L) / p.TotalBytes)
                                : 100;
                            long nowTicks = Stopwatch.GetTimestamp();
                            double elapsedMs = lastUiTicks == 0 ? 1000.0 : ((nowTicks - lastUiTicks) * 1000.0 / Stopwatch.Frequency);
                            if (elapsedMs < 80.0 && pct == lastUiPct && p.Preparing == lastUiPrep && !p.Completed)
                                return;

                            lastUiTicks = nowTicks;
                            lastUiPct = pct;
                            lastUiPrep = p.Preparing;
                            Interlocked.Exchange(ref latestProg, p);
                            if (Interlocked.Exchange(ref uiQueued, 1) != 0) return;

                            try
                            {
                                BeginInvoke(new Action(delegate
                                {
                                    Interlocked.Exchange(ref uiQueued, 0);
                                    if (IsDisposed || Volatile.Read(ref transferOpGen) != myOpGen) return;
                                    BoBoFileTransferProgress cur = Volatile.Read(ref latestProg);
                                    if (cur == null) return;
                                    int curPct = cur.TotalBytes > 0
                                        ? (int)Math.Min(100, ((cur.Preparing ? cur.PreparedBytes : cur.BytesTransferred) * 100L) / cur.TotalBytes)
                                        : 100;
                                    if (cur.Preparing)
                                    {
                                        statusLabel.Text = "正在准备校验 (" + indexShown + "/" + totalShown + ") " + cur.FileName + " · " + curPct + "%";
                                    }
                                    else
                                    {
                                        string rTag = cur.Resumed ? "续传 " : "";
                                        statusLabel.Text = "正在" + rTag + "取回 (" + indexShown + "/" + totalShown + ") " + cur.FileName + " · " + curPct + "%";
                                    }
                                }));
                            }
                            catch
                            {
                                Interlocked.Exchange(ref uiQueued, 0);
                            }
                        },
                        cts.Token,
                        pinnedNodeId,
                        pinnedThumbprint,
                        tid,
                        v8RelayBaseUrl,
                        v8TargetDeviceCode);

                    if (IsDisposed) return;
                    if (!res.IdentityConflict)
                    {
                        if (string.IsNullOrEmpty(pinnedNodeId) && !string.IsNullOrEmpty(res.RemoteNodeId))
                            pinnedNodeId = res.RemoteNodeId;
                        if (string.IsNullOrEmpty(pinnedThumbprint) && !string.IsNullOrEmpty(res.RemoteThumbprint))
                            pinnedThumbprint = res.RemoteThumbprint;
                    }
                    if (res.Completed)
                    {
                        okCount++;
                        lastSavedPath = res.SavedPath;
                        resumableEntries.RemoveAll(delegate(BoBoRemoteDirEntry x)
                        {
                            return string.Equals(x.FullPath, entry.FullPath, StringComparison.OrdinalIgnoreCase);
                        });
                    }
                    else
                    {
                        lastErr = string.IsNullOrEmpty(res.Error) ? ("取回 " + entry.Name + " 失败。") : res.Error;
                        if (!res.IdentityConflict)
                        {
                            bool exists = false;
                            for (int ri = 0; ri < resumableEntries.Count; ri++)
                            {
                                if (string.Equals(resumableEntries[ri].FullPath, entry.FullPath, StringComparison.OrdinalIgnoreCase))
                                {
                                    exists = true;
                                    break;
                                }
                            }
                            if (!exists) resumableEntries.Add(entry);
                        }
                        if (res.IdentityConflict) break;
                    }
                }

                Interlocked.Increment(ref transferOpGen);
                RefreshIncompletePullCache();
                if (!IsDisposed)
                {
                    if (okCount == targets.Count)
                    {
                        string msg = okCount == 1
                            ? ("已安全取回并校验 SHA-256：" + lastSavedPath)
                            : ("已批量取回 " + okCount + " 个文件至「下载\\BoBoRemote」");
                        statusLabel.ForeColor = Theme.Success;
                        statusLabel.Text = msg;
                        if (OnNotifyStreamHost != null) { try { OnNotifyStreamHost(msg); } catch { } }
                    }
                    else if (okCount > 0)
                    {
                        string msg = "已完成 " + okCount + "/" + targets.Count + " 个文件取回（部分失败：" + lastErr + "）";
                        statusLabel.ForeColor = Theme.Warning;
                        statusLabel.Text = msg;
                        if (OnNotifyStreamHost != null) { try { OnNotifyStreamHost(msg); } catch { } }
                    }
                    else
                    {
                        statusLabel.ForeColor = Theme.Alert;
                        statusLabel.Text = string.IsNullOrEmpty(lastErr) ? "文件取回未完成。" : lastErr;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    statusLabel.ForeColor = Theme.Alert;
                    statusLabel.Text = "文件取回异常：" + ex.Message;
                }
            }
            finally
            {
                Interlocked.Increment(ref transferOpGen);
                if (object.ReferenceEquals(activeCts, cts)) activeCts = null;
                try { cts.Dispose(); } catch { }
                if (!IsDisposed) SetBusyState(false);
            }
        }
    }
}
