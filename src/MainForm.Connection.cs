using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Theme = DualRemote.RemoteTheme;

namespace DualRemote
{
    internal sealed partial class MainForm
    {
        private TableLayoutPanel clientPairCardLayout;
        private Control clientPairCard;
        private Control clientPairPanel;
        private TableLayoutPanel clientPairPanelLayout;
        private int clientPairPanelRow;
        private int assistStreamCardRow = -1;
        private Label clientPairTargetLabel;
        private Label clientPairFingerprintLabel;
        private CheckBox clientPairFingerprintConfirmCheck;
        private Label clientPairStatusLabel;
        private TextBox clientPairPinText;
        private Control clientPairPinWrap;
        private Button clientPairStartButton;
        private Button clientPairCancelButton;
        private bool clientPairBusy;
        private int clientPairOperation;
        private CancellationTokenSource clientPairCancellation;
        private string clientPairHost = "";
        private string clientPairHostName = "";
        private int clientPairPort = BoBoProtocol.DefaultTcpPort;
        private string clientPairDisplayInput = "";
        private string clientPairNodeId = "";
        private string clientPairThumbprint = "";
        private bool clientPairHasTrustedThumbprint;
        private System.Collections.Generic.List<string> clientPairAlternateEndpoints = new System.Collections.Generic.List<string>();
        private int connectRequestGeneration;
        private ComboBox connectionRouteChoice;
        private Label connectionRouteHint;
        private BoBoRoutePreference preferredConnectionRoute = BoBoRoutePreference.Auto;
        private BoBoConnectionRoute clientPairRoute;
        private BoBoConnectionRoute activeConnectionRoute;

        // Custom self-hosted fallback relay inline UI
        private TableLayoutPanel assistStreamPanelLayout;
        private Button customRelayToggleBtn;
        private Control customRelayPanel;
        private TableLayoutPanel customRelayPanelLayout;
        private ComboBox customRelayModeChoice;
        private Button customRelayAutoSelectBtn;
        private ComboBox customRelayChoice;
        private Button customRelayTestBtn;
        private Button customRelayDeleteBtn;
        private TextBox customRelayNameInput;
        private TextBox customRelayEndpointInput;
        private TextBox customRelayHealthInput;
        private Button customRelayAddBtn;
        private Label customRelayStatusLabel;
        private int customRelaySpacerRowIndex = -1;
        private int customRelayRowIndex = -1;
        private bool customRelayPanelExpanded;
        private bool customRelayProbeBusy;
        private bool suppressRouteUiEvents;

        private BoBoRoutePreference SelectedConnectionRoute
        {
            get
            {
                if (connectionRouteChoice == null) return preferredConnectionRoute;
                int idx = connectionRouteChoice.SelectedIndex;
                if (idx < (int)BoBoRoutePreference.Auto || idx > (int)BoBoRoutePreference.CustomRelayFallback)
                    return BoBoRoutePreference.Auto;
                return (BoBoRoutePreference)idx;
            }
        }

        private void ShowConnectionRouteHint(BoBoConnectionRoute route)
        {
            if (connectionRouteHint == null) return;
            if (route != null)
            {
                connectionRouteHint.ForeColor = Theme.Muted;
                connectionRouteHint.Text = route.Label;
                return;
            }
            switch (SelectedConnectionRoute)
            {
                case BoBoRoutePreference.LanOnly:
                    connectionRouteHint.ForeColor = Theme.Muted;
                    connectionRouteHint.Text = "仅连接局域网同网段 IP。";
                    break;
                case BoBoRoutePreference.Tailnet:
                    connectionRouteHint.ForeColor = Theme.Muted;
                    connectionRouteHint.Text = "优先 Tailscale P2P 直连，必要时经节点中继。";
                    break;
                case BoBoRoutePreference.CustomRelayFallback:
                    BoBoCustomRelay activeRelay = customRelayStore != null ? customRelayStore.ActiveRelay : null;
                    BoBoRelaySelectionMode selMode = customRelayStore != null
                        ? customRelayStore.SelectionMode
                        : BoBoRelaySelectionMode.DynamicLoadBalanced;
                    if (activeRelay != null)
                    {
                        connectionRouteHint.ForeColor = Theme.Muted;
                        if (customRelayStore != null && customRelayStore.Relays.Count > 1 && selMode != BoBoRelaySelectionMode.Manual)
                        {
                            string schedDesc = selMode == BoBoRelaySelectionMode.LowestLatency
                                ? "按最低延迟择优"
                                : "按延迟+负载动态调度";
                            connectionRouteHint.Text = "直连未通时在 " + customRelayStore.Relays.Count + " 个节点中" + schedDesc + "（当前：" + activeRelay.DisplayLabel + "）";
                        }
                        else
                        {
                            connectionRouteHint.Text = "直连未通时切换兜底中转「" + activeRelay.DisplayLabel + "」（TLS 1.2）";
                        }
                    }
                    else
                    {
                        connectionRouteHint.ForeColor = Theme.Warning;
                        connectionRouteHint.Text = "请点右侧「+ 添加中转」填写自建 VPS 兜底地址与端口。";
                    }
                    break;
                default:
                    connectionRouteHint.ForeColor = Theme.Muted;
                    connectionRouteHint.Text = "自动优先局域网与 P2P 直连；需要自建中转可在上方切换。";
                    break;
            }
        }

        private sealed class RelaySectionBox : Panel
        {
            internal RelaySectionBox()
            {
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Theme.SurfaceSubtle;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                Theme.FillBg(e.Graphics, e.ClipRectangle, Theme.ResolveSurface(this, Theme.Paper));
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = Math.Max(1f, e.Graphics.DpiX / 96f);
                Theme.Surface(e.Graphics, new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f),
                    8f * scale, Theme.SurfaceSubtle, Theme.Stroke, 1f);
            }
        }

        private Control BuildCustomRelayPanel()
        {
            var box = new RelaySectionBox { Padding = new Padding(14, 10, 14, 10) };
            var grid = Theme.Grid(1);
            grid.Dock = DockStyle.Fill;
            Theme.FillColumn(grid);
            customRelayPanelLayout = grid;

            // Row 0: Scheduling strategy + Auto-select best button
            var modeRow = Theme.Grid(5);
            Theme.FixedColumn(modeRow, 64);
            Theme.FixedColumn(modeRow, 8);
            Theme.FillColumn(modeRow);
            Theme.FixedColumn(modeRow, 8);
            Theme.FixedColumn(modeRow, 102);

            customRelayModeChoice = Theme.Choice("中转调度策略", false);
            customRelayModeChoice.Items.AddRange(new object[]
            {
                "手动固定所选节点",
                "延迟优先（自动选最低 RTT）",
                "智能动态调度（延迟 + 服务器负载）"
            });
            customRelayModeChoice.DropDownWidth = 290;
            customRelayModeChoice.SelectedIndexChanged += delegate
            {
                if (suppressRouteUiEvents || customRelayStore == null) return;
                int idx = Math.Max(0, Math.Min(2, customRelayModeChoice.SelectedIndex));
                customRelayStore.SelectionMode = (BoBoRelaySelectionMode)idx;
                SaveCustomRelayStoreSafely();
                UpdateCustomRelayButtonsState();
                ShowConnectionRouteHint(activeConnectionRoute);
                if (customRelayStore.SelectionMode == BoBoRelaySelectionMode.Manual)
                    SetCustomRelayStatus("已设为手动固定节点（故障时仍可顺序兜底）", Theme.Muted);
                else if (customRelayStore.SelectionMode == BoBoRelaySelectionMode.LowestLatency)
                    SetCustomRelayStatus("已设为延迟优先：连控时并发测速并选择最低 RTT 节点", Theme.Accent);
                else
                    SetCustomRelayStatus("已设为智能动态调度：综合延迟与负载优选，过载自动切换", Theme.Accent);
            };

            customRelayAutoSelectBtn = Theme.Action("智能优选", Theme.ButtonStyle.AccentSoft, Theme.Glyph.Bolt);
            customRelayAutoSelectBtn.Click += async delegate { await ProbeAndSelectBestCustomRelayAsync(); };

            Theme.Row(modeRow, 36,
                Theme.Text("调度策略", Theme.TextSize.Small, Theme.Muted), null,
                Theme.WrapInput(customRelayModeChoice), null,
                customRelayAutoSelectBtn);
            Theme.Row(grid, 36, modeRow);
            Theme.Row(grid, 8);

            // Row 1: Saved fallback relay selector + Test + Delete
            var selectRow = Theme.Grid(7);
            Theme.FixedColumn(selectRow, 64);
            Theme.FixedColumn(selectRow, 8);
            Theme.FillColumn(selectRow);
            Theme.FixedColumn(selectRow, 8);
            Theme.FixedColumn(selectRow, 78);
            Theme.FixedColumn(selectRow, 6);
            Theme.FixedColumn(selectRow, 74);

            customRelayChoice = Theme.Choice("自建兜底中转节点", false);
            customRelayChoice.DropDownWidth = 340;
            customRelayChoice.SelectedIndexChanged += delegate
            {
                if (suppressRouteUiEvents || customRelayStore == null) return;
                var selected = customRelayChoice.SelectedItem as BoBoCustomRelay;
                if (selected == null) return;
                customRelayStore.SelectById(selected.Id);
                SaveCustomRelayStoreSafely();
                UpdateCustomRelayButtonsState();
                ShowConnectionRouteHint(activeConnectionRoute);
                UpdateAssistConnectButtons();
            };

            customRelayTestBtn = Theme.Action("测速", Theme.ButtonStyle.Secondary, Theme.Glyph.Activity);
            customRelayTestBtn.Click += async delegate { await ProbeSelectedCustomRelayAsync(); };

            customRelayDeleteBtn = Theme.Action("删除", Theme.ButtonStyle.DangerSoft, Theme.Glyph.Trash);
            customRelayDeleteBtn.Click += delegate { DeleteSelectedCustomRelay(); };

            Theme.Row(selectRow, 36,
                Theme.Text("兜底节点", Theme.TextSize.Small, Theme.Muted), null,
                Theme.WrapInput(customRelayChoice), null,
                customRelayTestBtn, null, customRelayDeleteBtn);
            Theme.Row(grid, 36, selectRow);
            Theme.Row(grid, 8);

            // Row 2: Add custom VPS fallback relay
            var addRow = Theme.Grid(7);
            Theme.FixedColumn(addRow, 64);
            Theme.FixedColumn(addRow, 8);
            Theme.FixedColumn(addRow, 118);
            Theme.FixedColumn(addRow, 8);
            Theme.FillColumn(addRow);
            Theme.FixedColumn(addRow, 8);
            Theme.FixedColumn(addRow, 84);

            customRelayNameInput = Theme.InputBox("中转节点备注", "");
            customRelayNameInput.MaxLength = 28;
            Theme.Cue(customRelayNameInput, "备注，如 华北 VPS");

            customRelayEndpointInput = Theme.InputBox("兜底中转地址与端口", "");
            customRelayEndpointInput.MaxLength = 253;
            Theme.Cue(customRelayEndpointInput, "VPS IP 或域名[:端口]，默认 49810");

            customRelayAddBtn = Theme.Action("添加", Theme.ButtonStyle.AccentSoft, Theme.Glyph.Plus);
            customRelayAddBtn.Click += delegate { AddCustomRelayFromInputs(); };

            customRelayNameInput.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode == Keys.Enter)
                {
                    args.SuppressKeyPress = true;
                    if (customRelayEndpointInput != null) customRelayEndpointInput.Focus();
                }
            };
            customRelayEndpointInput.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode == Keys.Enter)
                {
                    args.SuppressKeyPress = true;
                    AddCustomRelayFromInputs();
                }
            };

            Theme.Row(addRow, 36,
                Theme.Text("新增节点", Theme.TextSize.Small, Theme.Muted), null,
                Theme.WrapInput(customRelayNameInput), null,
                Theme.WrapInput(customRelayEndpointInput), null,
                customRelayAddBtn);
            Theme.Row(grid, 36, addRow);
            Theme.Row(grid, 8);

            // Row 3: Optional health/load endpoint for bobo-relay
            var healthRow = Theme.Grid(3);
            Theme.FixedColumn(healthRow, 64);
            Theme.FixedColumn(healthRow, 8);
            Theme.FillColumn(healthRow);

            customRelayHealthInput = Theme.InputBox("负载监控接口", "");
            customRelayHealthInput.MaxLength = 300;
            Theme.Cue(customRelayHealthInput, "负载接口（可选）：如 :49811，留空自动探测端口+1");
            customRelayHealthInput.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode == Keys.Enter)
                {
                    args.SuppressKeyPress = true;
                    AddCustomRelayFromInputs();
                }
            };
            Theme.Row(healthRow, 34,
                Theme.Text("负载接口", Theme.TextSize.Small, Theme.Muted), null,
                Theme.WrapInput(customRelayHealthInput));
            Theme.Row(grid, 34, healthRow);
            Theme.Row(grid, 6);

            customRelayStatusLabel = Theme.Text(
                "支持多节点并发测速、实时负载优选与过载切换",
                Theme.TextSize.Small, Theme.Muted);
            customRelayStatusLabel.AutoEllipsis = true;
            Theme.Row(grid, 22, customRelayStatusLabel);

            box.Controls.Add(grid);
            return box;
        }

        private int MeasureCustomRelayPanelHeight()
        {
            if (customRelayPanel == null || customRelayPanelLayout == null) return 0;
            return SumRows(customRelayPanelLayout) + customRelayPanel.Padding.Vertical + DevicePixels(2);
        }

        private void SetCustomRelayPanelExpanded(bool expanded)
        {
            customRelayPanelExpanded = expanded;
            if (customRelayPanel == null || assistAdvancedPanel == null) return;
            customRelayPanel.Visible = expanded;
            if (customRelaySpacerRowIndex >= 0 && customRelaySpacerRowIndex < assistAdvancedPanel.RowStyles.Count)
                assistAdvancedPanel.RowStyles[customRelaySpacerRowIndex].Height = expanded ? DevicePixels(8) : 0;
            if (customRelayRowIndex >= 0 && customRelayRowIndex < assistAdvancedPanel.RowStyles.Count)
                assistAdvancedPanel.RowStyles[customRelayRowIndex].Height = expanded ? MeasureCustomRelayPanelHeight() : 0;
            assistAdvancedPanel.PerformLayout();
            UpdateCustomRelayToggleButtonText();

            if (assistStreamPanelLayout != null && assistAdvancedRowIndex >= 0 && assistAdvancedRowIndex < assistStreamPanelLayout.RowStyles.Count)
            {
                assistStreamPanelLayout.RowStyles[assistAdvancedRowIndex].Height = assistAdvancedExpanded ? SumRows(assistAdvancedPanel) : 0;
                assistStreamPanelLayout.PerformLayout();
            }

            if (clientPairCardLayout != null && assistModeHostRow >= 0 && activeAssistMode == 0)
            {
                int minBodyH = DevicePixels(246);
                int panelH = Math.Max(minBodyH, SumRows(assistStreamModePanel));
                clientPairCardLayout.RowStyles[assistModeHostRow].Height = panelH;
                if (assistDesk != null && assistStreamCardRow >= 0)
                    assistDesk.RowStyles[assistStreamCardRow].Height = ClientStreamCardHeight();
                LayoutAssistDesk();
            }
        }

        private void ToggleCustomRelayPanel()
        {
            SetCustomRelayPanelExpanded(!customRelayPanelExpanded);
            if (customRelayPanelExpanded && customRelayStore != null && customRelayStore.Relays.Count == 0 && customRelayEndpointInput != null)
                customRelayEndpointInput.Focus();
        }

        private void UpdateCustomRelayToggleButtonText()
        {
            if (customRelayToggleBtn == null) return;
            int count = customRelayStore != null ? customRelayStore.Relays.Count : 0;
            if (customRelayPanelExpanded)
            {
                customRelayToggleBtn.Text = "收起中转";
                Theme.ChangeGlyph(customRelayToggleBtn, Theme.Glyph.ChevronUp);
            }
            else
            {
                customRelayToggleBtn.Text = count > 0 ? ("管理中转 (" + count + ")") : "添加中转";
                Theme.ChangeGlyph(customRelayToggleBtn, count > 0 ? Theme.Glyph.Sliders : Theme.Glyph.Plus);
            }
            customRelayToggleBtn.AccessibleName = customRelayToggleBtn.Text;
        }

        private void SyncCustomRelayUi()
        {
            if (customRelayChoice == null) return;
            suppressRouteUiEvents = true;
            try
            {
                if (customRelayModeChoice != null && customRelayStore != null)
                {
                    int mIdx = Math.Max(0, Math.Min(customRelayModeChoice.Items.Count - 1, (int)customRelayStore.SelectionMode));
                    if (customRelayModeChoice.SelectedIndex != mIdx)
                        customRelayModeChoice.SelectedIndex = mIdx;
                }

                customRelayChoice.BeginUpdate();
                customRelayChoice.Items.Clear();
                if (customRelayStore != null && customRelayStore.Relays.Count > 0)
                {
                    for (int i = 0; i < customRelayStore.Relays.Count; i++)
                        customRelayChoice.Items.Add(customRelayStore.Relays[i]);
                    BoBoCustomRelay active = customRelayStore.ActiveRelay;
                    int activeIdx = 0;
                    if (active != null)
                    {
                        for (int i = 0; i < customRelayStore.Relays.Count; i++)
                        {
                            if (string.Equals(customRelayStore.Relays[i].Id, active.Id, StringComparison.OrdinalIgnoreCase))
                            {
                                activeIdx = i;
                                break;
                            }
                        }
                    }
                    customRelayChoice.SelectedIndex = activeIdx;
                    customRelayChoice.Enabled = true;
                }
                else
                {
                    customRelayChoice.Items.Add("尚未添加自建兜底中转（请在下方新增）");
                    customRelayChoice.SelectedIndex = 0;
                    customRelayChoice.Enabled = false;
                }
            }
            finally
            {
                customRelayChoice.EndUpdate();
                suppressRouteUiEvents = false;
            }
            UpdateCustomRelayButtonsState();
            UpdateCustomRelayToggleButtonText();
        }

        private void UpdateCustomRelayButtonsState()
        {
            bool hasAny = customRelayStore != null && customRelayStore.Relays.Count > 0;
            bool hasRelay = customRelayStore != null && customRelayStore.ActiveRelay != null;
            if (customRelayAutoSelectBtn != null) customRelayAutoSelectBtn.Enabled = hasAny && !customRelayProbeBusy;
            if (customRelayModeChoice != null) customRelayModeChoice.Enabled = !customRelayProbeBusy;
            if (customRelayTestBtn != null) customRelayTestBtn.Enabled = hasRelay && !customRelayProbeBusy;
            if (customRelayDeleteBtn != null) customRelayDeleteBtn.Enabled = hasRelay && !customRelayProbeBusy;
        }

        private void SetCustomRelayStatus(string text, Color color)
        {
            if (customRelayStatusLabel == null) return;
            customRelayStatusLabel.ForeColor = color;
            customRelayStatusLabel.Text = text;
        }

        private void SaveCustomRelayStoreSafely()
        {
            if (customRelayStore == null) return;
            if (boboHostServer != null)
            {
                try { boboHostServer.SetV8SignalingRelays(customRelayStore.Relays); } catch { }
            }
            try
            {
                customRelayStore.Save();
            }
            catch (IOException ex)
            {
                SetCustomRelayStatus("当前目录不可写，本次节点修改仅在窗口内有效：" + ex.Message, Theme.Warning);
            }
            catch (UnauthorizedAccessException ex)
            {
                SetCustomRelayStatus("当前权限受限，本次节点修改仅在窗口内有效：" + ex.Message, Theme.Warning);
            }
        }

        private void HandleConnectionRouteSelectionChanged()
        {
            if (suppressRouteUiEvents) return;
            preferredConnectionRoute = SelectedConnectionRoute;
            SavePreferences();
            if (preferredConnectionRoute == BoBoRoutePreference.CustomRelayFallback && !customRelayPanelExpanded)
            {
                SetCustomRelayPanelExpanded(true);
                if (customRelayStore != null && customRelayStore.Relays.Count == 0 && customRelayEndpointInput != null)
                    customRelayEndpointInput.Focus();
            }
            ShowConnectionRouteHint(activeConnectionRoute);
            UpdateAssistConnectButtons();
        }

        private void AddCustomRelayFromInputs()
        {
            if (customRelayStore == null || customRelayEndpointInput == null) return;
            string name = customRelayNameInput != null ? customRelayNameInput.Text : "";
            string endpoint = customRelayEndpointInput.Text ?? "";
            string healthUrl = customRelayHealthInput != null ? customRelayHealthInput.Text : "";

            BoBoCustomRelay saved;
            string error;
            if (!customRelayStore.TryAddOrUpdate(name, endpoint, healthUrl, 100, out saved, out error))
            {
                SetCustomRelayStatus(error, Theme.Alert);
                customRelayEndpointInput.Focus();
                return;
            }

            SaveCustomRelayStoreSafely();
            if (customRelayNameInput != null) customRelayNameInput.Text = "";
            customRelayEndpointInput.Text = "";
            if (customRelayHealthInput != null) customRelayHealthInput.Text = "";
            SyncCustomRelayUi();

            if (connectionRouteChoice != null && SelectedConnectionRoute != BoBoRoutePreference.CustomRelayFallback)
            {
                suppressRouteUiEvents = true;
                connectionRouteChoice.SelectedIndex = (int)BoBoRoutePreference.CustomRelayFallback;
                suppressRouteUiEvents = false;
                preferredConnectionRoute = BoBoRoutePreference.CustomRelayFallback;
                SavePreferences();
            }

            ShowConnectionRouteHint(activeConnectionRoute);
            UpdateAssistConnectButtons();
            SetCustomRelayStatus("已保存兜底中转「" + saved.DisplayLabel + "」，可点上方「智能优选」一键测速排序。", Theme.Success);
            SetStatus("已添加自建兜底中转：" + saved.DisplayLabel + "。", Theme.PillTone.Success);
        }

        private void DeleteSelectedCustomRelay()
        {
            if (customRelayStore == null) return;
            BoBoCustomRelay target = customRelayStore.ActiveRelay;
            if (target == null) return;
            string removedLabel = target.DisplayLabel;
            if (!customRelayStore.RemoveById(target.Id)) return;

            SaveCustomRelayStoreSafely();
            SyncCustomRelayUi();
            ShowConnectionRouteHint(activeConnectionRoute);
            UpdateAssistConnectButtons();
            SetCustomRelayStatus("已移除兜底中转「" + removedLabel + "」。", Theme.Muted);
            SetStatus("已删除自建兜底中转节点：" + removedLabel + "。", Theme.PillTone.Info);
        }

        private async Task ProbeSelectedCustomRelayAsync()
        {
            if (customRelayProbeBusy || customRelayStore == null) return;
            BoBoCustomRelay relay = customRelayStore.ActiveRelay;
            if (relay == null) return;

            customRelayProbeBusy = true;
            UpdateCustomRelayButtonsState();
            SetCustomRelayStatus("正在探测「" + relay.DisplayLabel + "」的 TCP 延迟与服务器负载…", Theme.Accent);
            try
            {
                BoBoRelayProbeSnapshot snap = await BoBoRelayScheduler.ProbeRelayWithTelemetryAsync(
                    relay, 3500, 900, customRelayStore.SelectionMode, CancellationToken.None);
                if (IsDisposed) return;
                SyncCustomRelayUi();
                Theme.PillTone tone = !snap.Reachable ? Theme.PillTone.Alert
                    : (!snap.Accepting || (snap.HasServerLoad && snap.ServerLoad >= 0.85)) ? Theme.PillTone.Warning
                    : Theme.PillTone.Success;
                Color statusColor = !snap.Reachable ? Theme.Alert
                    : (!snap.Accepting || (snap.HasServerLoad && snap.ServerLoad >= 0.85)) ? Theme.Warning
                    : Theme.Success;
                SetCustomRelayStatus(snap.Summary, statusColor);
                SetStatus(snap.Summary, tone);
                ShowConnectionRouteHint(activeConnectionRoute);
            }
            finally
            {
                customRelayProbeBusy = false;
                if (!IsDisposed) UpdateCustomRelayButtonsState();
            }
        }

        private async Task ProbeAndSelectBestCustomRelayAsync()
        {
            if (customRelayProbeBusy || customRelayStore == null || customRelayStore.Relays.Count == 0) return;
            customRelayProbeBusy = true;
            UpdateCustomRelayButtonsState();
            int total = customRelayStore.Relays.Count;
            SetCustomRelayStatus("正在并发探测全部 " + total + " 个自建中转节点的延迟与实时负载…", Theme.Accent);
            SetStatus("正在并发评估 " + total + " 个自建中转节点的 RTT 与负载…", Theme.PillTone.Info);
            try
            {
                System.Collections.Generic.List<BoBoRelayProbeSnapshot> ranked =
                    await BoBoRelayScheduler.ProbeAndRankAllAsync(customRelayStore, 3000, CancellationToken.None);
                if (IsDisposed) return;

                BoBoRelayProbeSnapshot best = null;
                for (int i = 0; i < ranked.Count; i++)
                {
                    if (ranked[i].Reachable)
                    {
                        best = ranked[i];
                        break;
                    }
                }

                if (best != null && best.Relay != null)
                {
                    customRelayStore.SelectById(best.Relay.Id);
                    SaveCustomRelayStoreSafely();
                    SyncCustomRelayUi();
                    ShowConnectionRouteHint(activeConnectionRoute);
                    UpdateAssistConnectButtons();

                    string modeTag = customRelayStore.SelectionMode == BoBoRelaySelectionMode.LowestLatency
                        ? "延迟优选"
                        : customRelayStore.SelectionMode == BoBoRelaySelectionMode.Manual ? "手动" : "动态优选";
                    string msg = "已从 " + ranked.Count + " 节点" + modeTag + "：" + best.Summary;
                    Theme.PillTone tone = !best.Accepting ? Theme.PillTone.Warning : Theme.PillTone.Success;
                    SetCustomRelayStatus(msg, !best.Accepting ? Theme.Warning : Theme.Success);
                    SetStatus(msg, tone);
                }
                else
                {
                    SyncCustomRelayUi();
                    string failMsg = "全部 " + ranked.Count + " 个自建中转节点均暂不可达，请检查 VPS 防火墙或 bobo-relay 运行状态。";
                    SetCustomRelayStatus(failMsg, Theme.Alert);
                    SetStatus(failMsg, Theme.PillTone.Alert);
                }
            }
            finally
            {
                customRelayProbeBusy = false;
                if (!IsDisposed) UpdateCustomRelayButtonsState();
            }
        }

        private void TrackSessionRoute(NativeStreamForm session, BoBoConnectionRoute route)
        {
            session.ConnectionRouteLabelProvider = delegate { return route == null ? "" : route.Label; };
            if (route == null) return;

            if (route.IsTailnet)
            {
                var timer = new System.Windows.Forms.Timer { Interval = 10000 };
                bool refreshing = false;
                timer.Tick += async delegate
                {
                    if (IsDisposed || session.IsDisposed || activeNativeStreamForm != session)
                    {
                        timer.Stop();
                        timer.Dispose();
                        return;
                    }
                    if (refreshing) return;
                    refreshing = true;
                    try
                    {
                        LinkProbeResult result = await Task.Run(delegate
                        {
                            string target = route.RemoteAddress.ToString();
                            return BoBoEmbeddedTailnet.Default.ShouldRouteHost(target)
                                ? BoBoEmbeddedTailnet.Default.PingPeerSync(target, 2200)
                                : Tailscale.Probe(target, 2200);
                        });
                        if (!IsDisposed && !session.IsDisposed && activeNativeStreamForm == session)
                        {
                            route.UpdateTailnetPath(result.LastPong);
                            ShowConnectionRouteHint(route);
                        }
                    }
                    catch { }
                    finally { refreshing = false; }
                };
                session.Disposed += delegate { timer.Dispose(); };
                timer.Start();
                return;
            }

            if (route.Kind == BoBoRouteKind.CustomRelay
                && customRelayStore != null
                && customRelayStore.Relays.Count >= 2
                && customRelayStore.SelectionMode != BoBoRelaySelectionMode.Manual)
            {
                var relayTimer = new System.Windows.Forms.Timer { Interval = 15000 };
                bool checking = false;
                int degradeStrikes = 0;
                long lastMigrationUtcTicks = DateTime.UtcNow.Ticks;
                relayTimer.Tick += async delegate
                {
                    if (IsDisposed || session.IsDisposed || activeNativeStreamForm != session)
                    {
                        relayTimer.Stop();
                        relayTimer.Dispose();
                        return;
                    }
                    if (checking) return;
                    if (customRelayStore == null || customRelayStore.Relays.Count < 2 || customRelayStore.SelectionMode == BoBoRelaySelectionMode.Manual)
                        return;

                    checking = true;
                    try
                    {
                        BoBoCustomRelay active = null;
                        for (int i = 0; i < customRelayStore.Relays.Count; i++)
                        {
                            if (string.Equals(customRelayStore.Relays[i].Id, route.CustomRelayId, StringComparison.OrdinalIgnoreCase))
                            {
                                active = customRelayStore.Relays[i];
                                break;
                            }
                        }
                        if (active == null) active = customRelayStore.ActiveRelay;
                        if (active == null) return;

                        BoBoRelayProbeSnapshot curSnap = await BoBoRelayScheduler.ProbeRelayWithTelemetryAsync(
                            active, 2500, 800, customRelayStore.SelectionMode, CancellationToken.None);
                        if (IsDisposed || session.IsDisposed || activeNativeStreamForm != session) return;

                        route.UpdateCustomRelayMetrics(curSnap.RttMs, curSnap.HasServerLoad, curSnap.ServerLoad, curSnap.Accepting);
                        ShowConnectionRouteHint(route);

                        double liveLossPct, liveJitterMs;
                        bool liveUdpBlocked;
                        session.GetLiveMediaQuality(out liveLossPct, out liveJitterMs, out liveUdpBlocked);

                        bool hardTrigger = !curSnap.Reachable || !curSnap.Accepting;
                        bool udpProbeBad = curSnap.UdpProbed && (!curSnap.UdpReachable || curSnap.UdpLossPct >= 5.0 || curSnap.UdpJitterMs >= 45.0);
                        bool liveMediaBad = liveUdpBlocked || liveLossPct >= 6.0 || liveJitterMs >= 55.0;
                        bool softTrigger = (curSnap.HasServerLoad && (curSnap.ServerLoad >= 0.85 || curSnap.RecentUdpDropDelta > 0))
                            || curSnap.RttMs >= 130.0
                            || udpProbeBad
                            || liveMediaBad;
                        if (hardTrigger)
                            degradeStrikes = 2;
                        else if (softTrigger)
                            degradeStrikes++;
                        else
                            degradeStrikes = 0;

                        if (degradeStrikes < 2) return;
                        if ((DateTime.UtcNow.Ticks - lastMigrationUtcTicks) < TimeSpan.FromSeconds(45).Ticks) return;

                        System.Collections.Generic.List<BoBoRelayProbeSnapshot> ranked =
                            await BoBoRelayScheduler.ProbeAndRankAllAsync(customRelayStore, 2500, CancellationToken.None);
                        if (IsDisposed || session.IsDisposed || activeNativeStreamForm != session) return;

                        BoBoRelayProbeSnapshot best = null;
                        for (int i = 0; i < ranked.Count; i++)
                        {
                            BoBoRelayProbeSnapshot cand = ranked[i];
                            if (cand.Relay == null || string.Equals(cand.Relay.Id, active.Id, StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (BoBoRelayScheduler.ShouldMigrateActiveRelay(
                                curSnap, cand, customRelayStore.SelectionMode, liveLossPct, liveJitterMs, liveUdpBlocked))
                            {
                                best = cand;
                                break;
                            }
                        }
                        if (best == null || best.Relay == null) return;

                        string candV8Base = route.IsV8DynamicRoom ? BoBoSignalingClient.DeriveBaseUrl(best.Relay) : "";
                        string candV8Code = route.IsV8DynamicRoom ? route.V8TargetDeviceCode : "";
                        BoBoHostProbeResult hp = null;
                        try
                        {
                            hp = await BoBoStreamClient.ProbeHostAsync(
                                best.Relay.Host, best.Relay.Port, BoBoIdentityStore.Default, 3500, CancellationToken.None,
                                session.PinnedHostNodeId, session.PinnedHostThumbprint, candV8Base, candV8Code);
                        }
                        catch { }
                        if (IsDisposed || session.IsDisposed || activeNativeStreamForm != session) return;

                        bool hpOk = hp != null && hp.Reachable && hp.IsBoBoHost && hp.AllowIncoming && !hp.IdentityConflict;
                        customRelayStore.RecordConnectOutcome(best.Relay.Id, hpOk);
                        if (!hpOk) return;

                        if (!hardTrigger && !liveMediaBad && session.IsLiveStreamHealthyForRelayHold())
                        {
                            degradeStrikes = 0;
                            SetStatus("备用中转延迟/负载略优，当前线路画面稳定流畅，已继续保持不中断会话。", Theme.PillTone.Success);
                            return;
                        }

                        string switchPrompt = "原中转「" + active.DisplayLabel + "」"
                            + (!curSnap.Reachable ? "连接中断" : !curSnap.Accepting ? "进入维护" : (liveUdpBlocked || (curSnap.UdpProbed && !curSnap.UdpReachable)) ? "UDP 通道受限" : "负载或线路质量劣化")
                            + "，正在切换至 " + best.Summary;
                        EndpointSwitchOutcome switchOutcome = await session.SwitchEndpointAsync(
                            best.Relay.Host,
                            best.Relay.Port,
                            best.UdpPort,
                            best.Relay.Host,
                            best.StunPort,
                            switchPrompt,
                            candV8Base,
                            candV8Code,
                            true);
                        if (IsDisposed || session.IsDisposed || activeNativeStreamForm != session) return;
                        if (switchOutcome != EndpointSwitchOutcome.Switched)
                        {
                            customRelayStore.RecordConnectOutcome(best.Relay.Id, false);
                            SetStatus(switchOutcome == EndpointSwitchOutcome.RolledBackToPrevious
                                ? "备用中转验证出画未通过，已恢复原线路运行。"
                                : "备用中转验证未通过且原线路暂未恢复，正在自动重连中…",
                                Theme.PillTone.Warning);
                            return;
                        }

                        lastMigrationUtcTicks = DateTime.UtcNow.Ticks;
                        degradeStrikes = 0;
                        customRelayStore.SelectById(best.Relay.Id);
                        SaveCustomRelayStoreSafely();
                        SyncCustomRelayUi();

                        route.SwitchCustomRelay(
                            hp.ConnectedAddress ?? route.RemoteAddress,
                            best.RttMs,
                            best.Relay,
                            customRelayStore.SelectionMode,
                            best.HasServerLoad,
                            best.ServerLoad,
                            best.Accepting,
                            best.UdpPort,
                            best.StunPort);
                        if (!string.IsNullOrEmpty(candV8Base) && !string.IsNullOrEmpty(candV8Code))
                            route.SetV8SignalingRoute(candV8Base, candV8Code);
                        clientPairPort = best.Relay.Port;
                        clientPairHost = best.Relay.Host;
                        ShowConnectionRouteHint(route);

                        string reason = "原中转「" + active.DisplayLabel + "」"
                            + (!curSnap.Reachable ? "连接中断" : !curSnap.Accepting ? "进入维护" : (liveUdpBlocked || (curSnap.UdpProbed && !curSnap.UdpReachable)) ? "UDP 通道受限" : "负载或线路质量劣化")
                            + "，已无感迁移至 " + best.Summary;
                        SetCustomRelayStatus(reason, Theme.Accent);
                        SetStatus(reason, Theme.PillTone.Info);
                    }
                    catch { }
                    finally { checking = false; }
                };
                session.Disposed += delegate { relayTimer.Dispose(); };
                relayTimer.Start();
            }
        }

        private Control BuildClientPairPanel()
        {
            var panel = Theme.Grid(1);
            Theme.FillColumn(panel);
            panel.Padding = new Padding(22, 4, 22, 10);
            clientPairPanelLayout = panel;
            Theme.Row(panel, 1, Theme.Rule());
            Theme.Row(panel, 14);

            clientPairTargetLabel = Theme.Text("这台电脑首次通过 BoBo远程 连接，需要完成一次 4 位临时码双向授权。", Theme.TextSize.LabelBold, Theme.Ink);
            Theme.Row(panel, 26, clientPairTargetLabel);
            Theme.Row(panel, 4);

            clientPairFingerprintLabel = Theme.Text("对方证书指纹核对：等待探测…", Theme.TextSize.Small, Theme.Muted);
            Theme.Row(panel, 22, clientPairFingerprintLabel);

            clientPairFingerprintConfirmCheck = new CheckBox
            {
                Text = "我已与被控端核对上述证书指纹一致（手工地址首次配对必选）",
                Checked = false,
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.BodyInk,
                BackColor = Theme.Paper,
                Font = Theme.GetFont(Theme.TextSize.Small),
                Cursor = Cursors.Hand,
                Margin = Padding.Empty
            };
            clientPairFingerprintConfirmCheck.CheckedChanged += delegate
            {
                if (!clientPairBusy && clientPairStartButton != null)
                {
                    clientPairStartButton.Enabled = clientPairHasTrustedThumbprint || clientPairFingerprintConfirmCheck.Checked;
                }
            };
            Theme.Row(panel, 26, clientPairFingerprintConfirmCheck);
            Theme.Row(panel, 6);

            clientPairPinText = Theme.InputBox("4 位配对码", "");
            clientPairPinText.MaxLength = 4;
            clientPairPinText.TextAlign = HorizontalAlignment.Center;
            clientPairPinText.Font = Theme.GetFont(Theme.TextSize.BigCode);
            clientPairPinText.KeyPress += delegate(object sender, KeyPressEventArgs args)
            {
                if (!char.IsControl(args.KeyChar) && !char.IsDigit(args.KeyChar)) args.Handled = true;
            };

            var pinRow = Theme.Grid(3);
            Theme.FixedColumn(pinRow, 168);
            Theme.FixedColumn(pinRow, 12);
            Theme.FillColumn(pinRow);
            clientPairPinWrap = Theme.WrapInput(clientPairPinText);
            Theme.Row(pinRow, 42, clientPairPinWrap, null,
                Theme.Text("请在被控端 BoBo远程 点「生成配对码」，并将显示的 4 位数字输入此处。", Theme.TextSize.Small, Theme.Muted));
            Theme.Row(panel, 42, pinRow);
            Theme.Row(panel, 10);

            var actions = Theme.Grid(4);
            Theme.FixedColumn(actions, 148);
            Theme.FixedColumn(actions, 10);
            Theme.FixedColumn(actions, 92);
            Theme.FillColumn(actions);
            clientPairStartButton = Theme.Action("配对并连接", Theme.ButtonStyle.Primary, Theme.Glyph.Keypad);
            clientPairCancelButton = Theme.Action("取消", Theme.ButtonStyle.Secondary);
            clientPairStartButton.Click += async delegate { await StartClientPairingAsync(); };
            clientPairCancelButton.Click += delegate { CancelClientPairing("已取消本次配对。"); };
            clientPairPinText.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode == Keys.Enter && !args.Shift)
                {
                    args.SuppressKeyPress = true;
                    if (clientPairStartButton.Enabled) clientPairStartButton.PerformClick();
                }
            };
            Theme.Row(actions, 38, clientPairStartButton, null, clientPairCancelButton);
            Theme.Row(panel, 38, actions);
            Theme.Row(panel, 8);

            clientPairStatusLabel = Theme.Text("等待输入被控端 4 位配对码。", Theme.TextSize.Small, Theme.Muted);
            Theme.Row(panel, 28, clientPairStatusLabel);
            return panel;
        }

        private int ClientStreamCardHeight()
        {
            if (clientPairCardLayout == null || clientPairCard == null) return 0;
            return SumRows(clientPairCardLayout) + clientPairCard.Padding.Vertical;
        }

        private void SetClientPairPanelVisible(bool visible)
        {
            if (clientPairPanel == null || clientPairCardLayout == null) return;
            clientPairPanel.Visible = visible;
            clientPairCardLayout.RowStyles[clientPairPanelRow].Height =
                visible ? SumRows(clientPairPanelLayout) : 0;
            if (visible) SetClientPairBusyUi(clientPairBusy);
            LayoutAssistDesk();
        }

        private void LayoutAssistDesk()
        {
            if (assistDesk == null) return;
            SyncAssistCardsContainerHeight();
            assistDesk.Height = SumRows(assistDesk);
            assistDesk.PerformLayout();
            if (pages != null && AssistPage >= 0 && AssistPage < pages.Length)
            {
                var vp = pages[AssistPage] as Theme.SlimScrollViewport;
                if (vp != null) vp.RefreshLayout();
            }
            NotifyOnboardingLayoutChanged();
        }

        private void SetClientPairStatus(string text, Color color)
        {
            if (clientPairStatusLabel == null) return;
            clientPairStatusLabel.ForeColor = color;
            clientPairStatusLabel.Text = text;
        }

        private void SetClientPairBusyUi(bool busy)
        {
            if (clientPairPinText != null) clientPairPinText.Enabled = !busy;
            if (clientPairFingerprintConfirmCheck != null)
                clientPairFingerprintConfirmCheck.Enabled = !busy && !clientPairHasTrustedThumbprint;
            if (clientPairStartButton != null)
            {
                bool fpReady = clientPairHasTrustedThumbprint ||
                    (clientPairFingerprintConfirmCheck != null && clientPairFingerprintConfirmCheck.Checked);
                clientPairStartButton.Enabled = !busy && fpReady;
                clientPairStartButton.Text = busy ? "双向验证中…" : "配对并连接";
                clientPairStartButton.AccessibleName = clientPairStartButton.Text;
            }
            if (clientPairCancelButton != null)
                clientPairCancelButton.Enabled = busy || (clientPairPanel != null && clientPairPanel.Visible);
        }

        private static void AddUniqueEndpoint(
            System.Collections.Generic.List<string> list,
            string host,
            int port,
            string excludeEndpoint)
        {
            if (list == null || string.IsNullOrWhiteSpace(host)) return;
            int effectivePort = (port > 0 && port <= 65535) ? port : BoBoProtocol.DefaultTcpPort;
            string ep = Engines.FormatHostPort(host, effectivePort);
            if (string.IsNullOrEmpty(ep)) return;
            if (!string.IsNullOrEmpty(excludeEndpoint) &&
                string.Equals(ep, excludeEndpoint, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], ep, StringComparison.OrdinalIgnoreCase)) return;
            }
            list.Add(ep);
        }

        private static bool HasExplicitPort(string rawInput)
        {
            string s = (rawInput ?? "").Trim();
            if (s.Length == 0) return false;
            if (s[0] == '[')
            {
                int closeIdx = s.IndexOf(']');
                return closeIdx > 1 && closeIdx + 1 < s.Length && s[closeIdx + 1] == ':';
            }
            int firstColon = s.IndexOf(':');
            return firstColon > 0 && firstColon == s.LastIndexOf(':');
        }

        private static bool MatchesRoutePreference(BoBoRoutePreference preference, string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            IPAddress requestedAddress;
            if (preference == BoBoRoutePreference.LanOnly)
                return IPAddress.TryParse(host, out requestedAddress) && BoBoConnectionRoute.IsOnLocalSubnet(requestedAddress, null);
            if (preference == BoBoRoutePreference.Tailnet)
                return Tailscale.IsTailnetAddress(host);
            return true;
        }

        internal bool ResolveBoBoTargetEndpoint(
            string rawInput,
            TsPeer sourcePeer,
            out string cleanHost,
            out int port,
            out System.Collections.Generic.List<string> alternateEndpoints,
            out string error)
        {
            string unusedNodeId;
            string unusedThumb;
            return ResolveBoBoTargetEndpoint(
                rawInput, sourcePeer, out cleanHost, out port, out alternateEndpoints,
                out error, out unusedNodeId, out unusedThumb);
        }

        internal bool ResolveBoBoTargetEndpoint(
            string rawInput,
            TsPeer sourcePeer,
            out string cleanHost,
            out int port,
            out System.Collections.Generic.List<string> alternateEndpoints,
            out string error,
            out string expectedNodeId,
            out string expectedThumbprint)
        {
            cleanHost = null;
            port = BoBoProtocol.DefaultTcpPort;
            alternateEndpoints = new System.Collections.Generic.List<string>();
            error = null;
            expectedNodeId = "";
            expectedThumbprint = "";

            string raw = (rawInput ?? "").Trim();
            BoBoAuthorizedPeer saved = null;
            bool pinByIdentity = false;

            if (sourcePeer != null && !string.IsNullOrWhiteSpace(sourcePeer.Ip))
            {
                string parsedHost;
                int parsedPort;
                string unusedErr;
                int peerPort = (sourcePeer.Port > 0 && sourcePeer.Port <= 65535) ? sourcePeer.Port : BoBoProtocol.DefaultTcpPort;
                if (Engines.TryNormalizeHostAndPort(sourcePeer.PrimaryEndpoint, peerPort, out parsedHost, out parsedPort, out unusedErr))
                {
                    cleanHost = parsedHost;
                    port = parsedPort;
                }
                if (!string.IsNullOrEmpty(sourcePeer.NodeId))
                    saved = BoBoIdentityStore.Default.FindPeerByNodeId(sourcePeer.NodeId);
                else if (!string.IsNullOrEmpty(cleanHost))
                    saved = BoBoIdentityStore.Default.FindPeerByAddress(cleanHost);

                expectedNodeId = !string.IsNullOrEmpty(sourcePeer.NodeId)
                    ? sourcePeer.NodeId
                    : (saved != null ? (saved.NodeId ?? "") : "");
                expectedThumbprint = !string.IsNullOrEmpty(sourcePeer.CertThumbprint)
                    ? sourcePeer.CertThumbprint
                    : (saved != null ? (saved.CertThumbprint ?? "") : "");
                pinByIdentity = !string.IsNullOrEmpty(expectedNodeId) || !string.IsNullOrEmpty(expectedThumbprint);
            }

            if (string.IsNullOrEmpty(cleanHost))
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    error = "请先填写主机地址或 9 位 BoBo 设备码，或点「发现设备」。";
                    return false;
                }

                if (BoBoIdentityStore.IsNineDigitCode(raw))
                {
                    if (boboHostServer != null)
                    {
                        string lanHost;
                        int lanPort;
                        if (boboHostServer.ResolveTargetEndpoint(raw, out lanHost, out lanPort) && !string.IsNullOrWhiteSpace(lanHost))
                        {
                            cleanHost = lanHost.Trim();
                            port = (lanPort > 0 && lanPort <= 65535) ? lanPort : BoBoProtocol.DefaultTcpPort;
                        }
                    }
                    saved = BoBoIdentityStore.Default.FindPeerByCodeOrHost(raw);
                    if (saved != null)
                    {
                        expectedNodeId = saved.NodeId ?? "";
                        expectedThumbprint = saved.CertThumbprint ?? "";
                        pinByIdentity = !string.IsNullOrEmpty(expectedNodeId) || !string.IsNullOrEmpty(expectedThumbprint);
                    }
                    if (string.IsNullOrEmpty(cleanHost) && saved != null && !string.IsNullOrWhiteSpace(saved.LastHost))
                    {
                        cleanHost = saved.LastHost.Trim();
                        port = (saved.LastPort > 0 && saved.LastPort <= 65535) ? saved.LastPort : BoBoProtocol.DefaultTcpPort;
                    }
                    if (string.IsNullOrEmpty(cleanHost))
                    {
                        error = "当前为去中心化直连架构，9 位设备码仅用于局域网自动发现与已授权设备；首次跨网协助请直接粘贴对方「复制并分享」的完整邀请信息，或输入对方 IP 地址。";
                        return false;
                    }
                }
                else
                {
                    string parsedHost;
                    int parsedPort;
                    if (!Engines.TryNormalizeHostAndPort(raw, BoBoProtocol.DefaultTcpPort, out parsedHost, out parsedPort, out error))
                        return false;

                    cleanHost = parsedHost;
                    port = parsedPort;
                    saved = BoBoIdentityStore.Default.FindPeerByAddress(parsedHost) ?? BoBoIdentityStore.Default.FindPeerByCodeOrHost(raw);

                    if (!HasExplicitPort(raw))
                    {
                        string discHost;
                        int discPort;
                        if (boboHostServer != null && boboHostServer.ResolveTargetEndpoint(parsedHost, out discHost, out discPort) && discPort > 0)
                            port = discPort;
                        else if (saved != null && saved.LastPort > 0 && saved.LastPort <= 65535)
                            port = saved.LastPort;
                    }
                }
            }

            string primaryEp = Engines.FormatHostPort(cleanHost, port);
            if (sourcePeer != null)
            {
                for (int i = 0; i < sourcePeer.Endpoints.Count; i++)
                {
                    string epHost;
                    int epPort;
                    string epErr;
                    if (Engines.TryNormalizeHostAndPort(sourcePeer.Endpoints[i], port, out epHost, out epPort, out epErr))
                        AddUniqueEndpoint(alternateEndpoints, epHost, epPort, primaryEp);
                }
            }
            if (saved != null && pinByIdentity)
            {
                if (!string.IsNullOrWhiteSpace(saved.LastHost))
                    AddUniqueEndpoint(alternateEndpoints, saved.LastHost, saved.LastPort, primaryEp);
                if (saved.KnownEndpoints != null)
                {
                    for (int i = 0; i < saved.KnownEndpoints.Count; i++)
                    {
                        string epHost;
                        int epPort;
                        string epErr;
                        if (Engines.TryNormalizeHostAndPort(saved.KnownEndpoints[i], BoBoProtocol.DefaultTcpPort, out epHost, out epPort, out epErr))
                            AddUniqueEndpoint(alternateEndpoints, epHost, epPort, primaryEp);
                    }
                }
            }
            if (pinByIdentity)
            {
                string aliasName = (saved != null && !string.IsNullOrWhiteSpace(saved.DeviceName))
                    ? saved.DeviceName
                    : (sourcePeer != null ? sourcePeer.HostName : "");
                if (!string.IsNullOrWhiteSpace(aliasName))
                {
                    // Protected by expectedNodeId + expectedThumbprint TLS pinning; rescues LAN-paired or rotated Tailnet peers.
                    System.Collections.Generic.List<string> liveTailnetEps =
                        BoBoEmbeddedTailnet.Default.FindLiveTailnetEndpointsForDeviceName(aliasName, cachedPeers);
                    for (int i = 0; i < liveTailnetEps.Count; i++)
                    {
                        string epHost;
                        int epPort;
                        string epErr;
                        if (Engines.TryNormalizeHostAndPort(liveTailnetEps[i], BoBoProtocol.DefaultTcpPort, out epHost, out epPort, out epErr))
                            AddUniqueEndpoint(alternateEndpoints, epHost, epPort, primaryEp);
                    }
                }
            }
            return true;
        }

        internal static string FormatActionableProbeFailure(BoBoHostProbeResult probe, string targetHost, int targetPort, int totalTriedCount)
        {
            return FormatActionableProbeFailure(probe, targetHost, targetPort, totalTriedCount, null, BoBoEmbeddedTailnet.Default.IsRunning);
        }

        internal static string FormatActionableProbeFailure(
            BoBoHostProbeResult probe,
            string targetHost,
            int targetPort,
            int totalTriedCount,
            string triedTailnetHost,
            bool embeddedTailnetRunning)
        {
            if (probe != null && probe.Reachable && probe.IsBoBoHost && !probe.AllowIncoming)
            {
                if (string.Equals(probe.AllowIncomingReason, "HOST_CLIENT_CLOSED", StringComparison.OrdinalIgnoreCase))
                {
                    return "【请在被控端操作】对方电脑在线，但 BoBo远程 仅在托盘静默且未开启后台被控；请让对方打开 BoBo远程 主窗口，或在设置中开启「后台无人值守被控」。";
                }
                return "【请在被控端操作】对方已关闭「允许本机被控」；请在对方 BoBo远程「设置 → 网络与服务」或右侧栏开启后重试。";
            }
            if (probe != null && probe.IdentityConflict)
            {
                return "【请在本机核对】该地址响应的设备身份与已保存记录不一致；请核对对方最新地址，或在「管理授权」移除旧记录后重新配对。";
            }
            if (probe != null && probe.ConnectionRefused)
            {
                return "【请在被控端操作】对方设备在线，但未检测到 BoBo远程 运行（端口 " + targetPort + " 未开放）；请先在被控端打开 BoBo远程。";
            }
            string triedTag = totalTriedCount > 1 ? ("（已依次探测 " + totalTriedCount + " 个地址）") : "";
            if (!string.IsNullOrEmpty(targetHost) && Tailscale.IsTailnetAddress(targetHost))
            {
                return "【请检查双端跨网通道】无法连通对方组网地址 " + targetHost + triedTag + "：请确认双端已加入同一跨网通道，且被控端已打开 BoBo远程。";
            }
            if (!string.IsNullOrEmpty(triedTailnetHost) && Tailscale.IsTailnetAddress(triedTailnetHost))
            {
                return "【请检查双端跨网通道】局域网地址 " + targetHost + " 与跨网地址 " + triedTailnetHost + " 均未连通" + triedTag + "：请确认双端已登录同一跨网账号且均在线，并确认被控端已打开 BoBo远程。";
            }
            if (!string.IsNullOrEmpty(targetHost) && BoBoProtocol.IsPrivateLanIp(targetHost))
            {
                if (embeddedTailnetRunning)
                {
                    return "【请检查双端跨网状态】连接局域网地址 " + targetHost + " 失败" + triedTag + "：双端不在同一局域网，且跨网列表中暂未匹配到对方在线节点；请确认被控端已登录同一跨网账号并保持 BoBo远程 在线。";
                }
                return "【请检查双端网络】连接局域网地址 " + targetHost + " 失败" + triedTag + "：请确认双端处于同一局域网，且被控端已打开 BoBo远程 并放行防火墙。";
            }
            string baseErr = (probe != null && !string.IsNullOrEmpty(probe.Error))
                ? probe.Error
                : "未检测到对方打开 BoBo远程。";
            return "【请检查被控端与网络】" + baseErr + triedTag + " 请确认被控端已打开 BoBo远程，或改用跨网通道 / 自建中转重试。";
        }

        private async Task ConnectToDeviceAsync(string host, string hostName, TsPeer sourcePeer = null)
        {
            BoBoRoutePreference preference = SelectedConnectionRoute;
            BoBoCustomRelay activeRelay = customRelayStore != null ? customRelayStore.ActiveRelay : null;
            string rawTrimmed = (host ?? "").Trim();
            string inviteAutoPin = "";
            string inviteFingerprint = "";
            var inviteBackupEndpoints = new System.Collections.Generic.List<string>();

            if (sourcePeer == null && !string.IsNullOrWhiteSpace(rawTrimmed))
            {
                string invPrimary;
                System.Collections.Generic.List<string> invAlts;
                string invPin;
                string invCode;
                string invFp;
                if (BoBoProtocol.TryParseShareInvite(rawTrimmed, out invPrimary, out invAlts, out invPin, out invCode, out invFp))
                {
                    rawTrimmed = invPrimary;
                    inviteAutoPin = invPin ?? "";
                    inviteFingerprint = invFp ?? "";
                    if (invAlts != null && invAlts.Count > 0) inviteBackupEndpoints.AddRange(invAlts);
                }
            }

            bool directToRelayOnly = string.IsNullOrWhiteSpace(rawTrimmed)
                && sourcePeer == null
                && preference == BoBoRoutePreference.CustomRelayFallback
                && activeRelay != null;

            string cleanHost = null;
            int targetPort = BoBoProtocol.DefaultTcpPort;
            var alternateEndpoints = new System.Collections.Generic.List<string>();
            string resolvedExpectedNodeId = "";
            string resolvedExpectedThumbprint = "";
            string requestedNineDigitCode = BoBoIdentityStore.IsNineDigitCode(rawTrimmed)
                ? rawTrimmed.Replace(" ", "").Trim()
                : "";
            BoBoCustomRelay v8ResolvedRelay = null;
            string v8ResolvedBaseUrl = "";
            BoBoV8ResolvedPeer v8ResolvedPeer = null;
            bool v8DirectRoomOnly = false;
            if (!directToRelayOnly)
            {
                string error;
                if (!ResolveBoBoTargetEndpoint(rawTrimmed, sourcePeer, out cleanHost, out targetPort, out alternateEndpoints,
                    out error, out resolvedExpectedNodeId, out resolvedExpectedThumbprint))
                {
                    bool resolvedViaV8 = false;
                    if (!string.IsNullOrEmpty(requestedNineDigitCode) && customRelayStore != null && customRelayStore.Relays.Count > 0)
                    {
                        SetStatus("正在经 V8 多节点信令集群（自动熔断/故障转移）查询 9 位设备码 " + requestedNineDigitCode + "…", Theme.PillTone.Info);
                        Tuple<BoBoCustomRelay, string, BoBoV8ResolvedPeer> resolvedTuple =
                            await BoBoSignalingClient.ResolveByCodeWithFailoverAsync(customRelayStore.Relays, requestedNineDigitCode, CancellationToken.None);
                        BoBoCustomRelay candRelay = resolvedTuple.Item1;
                        string bUrl = resolvedTuple.Item2;
                        BoBoV8ResolvedPeer peerInfo = resolvedTuple.Item3;
                        if (candRelay != null && peerInfo != null && peerInfo.Ok && !string.IsNullOrEmpty(peerInfo.NodeId))
                        {
                            if ((!string.IsNullOrEmpty(resolvedExpectedNodeId) &&
                                 !string.Equals(resolvedExpectedNodeId, peerInfo.NodeId, StringComparison.OrdinalIgnoreCase)) ||
                                (!string.IsNullOrEmpty(resolvedExpectedThumbprint) &&
                                 !string.IsNullOrEmpty(peerInfo.CertThumbprint) &&
                                 !BoBoIdentityStore.FixedTimeEqualsHex(resolvedExpectedThumbprint, peerInfo.CertThumbprint)))
                            {
                                SetStatus("V8 信令返回的设备身份与本地已保存记录不一致，已拒绝连接。", Theme.PillTone.Alert);
                                return;
                            }
                            v8ResolvedRelay = candRelay;
                            v8ResolvedBaseUrl = bUrl;
                            v8ResolvedPeer = peerInfo;
                            resolvedExpectedNodeId = peerInfo.NodeId;
                            if (BoBoProtocol.IsValidHexSha256(peerInfo.CertThumbprint))
                                resolvedExpectedThumbprint = peerInfo.CertThumbprint;
                            if (string.IsNullOrEmpty(hostName) && !string.IsNullOrEmpty(peerInfo.DeviceName))
                                hostName = peerInfo.DeviceName;
                            if (peerInfo.Endpoints != null)
                            {
                                for (int ei = 0; ei < peerInfo.Endpoints.Count; ei++)
                                {
                                    string eh;
                                    int ep;
                                    string eerr;
                                    if (Engines.TryNormalizeHostAndPort(peerInfo.Endpoints[ei], peerInfo.HostPort > 0 ? peerInfo.HostPort : BoBoProtocol.DefaultTcpPort, out eh, out ep, out eerr))
                                    {
                                        if (string.IsNullOrEmpty(cleanHost)) { cleanHost = eh; targetPort = ep; }
                                        else AddUniqueEndpoint(alternateEndpoints, eh, ep, Engines.FormatHostPort(cleanHost, targetPort));
                                    }
                                }
                            }
                            if (string.IsNullOrEmpty(cleanHost))
                            {
                                cleanHost = candRelay.Host;
                                targetPort = peerInfo.RelayTcpPort > 0 ? peerInfo.RelayTcpPort : candRelay.Port;
                                v8DirectRoomOnly = true;
                            }
                            resolvedViaV8 = true;
                        }
                    }
                    if (!resolvedViaV8)
                    {
                        SetStatus(error, Theme.PillTone.Warning);
                        streamHost.Focus();
                        return;
                    }
                }
                if (BoBoProtocol.IsValidHexSha256(inviteFingerprint))
                {
                    if (!string.IsNullOrEmpty(resolvedExpectedThumbprint) &&
                        !BoBoIdentityStore.FixedTimeEqualsHex(resolvedExpectedThumbprint, inviteFingerprint))
                    {
                        SetStatus("邀请口令中的证书指纹与本地已授权设备记录不一致，已拒绝连接。", Theme.PillTone.Alert);
                        return;
                    }
                    resolvedExpectedThumbprint = inviteFingerprint;
                }
                string primaryFmt = Engines.FormatHostPort(cleanHost, targetPort);
                for (int bi = 0; bi < inviteBackupEndpoints.Count; bi++)
                {
                    string bh;
                    int bp;
                    string berr;
                    if (Engines.TryNormalizeHostAndPort(inviteBackupEndpoints[bi], BoBoProtocol.DefaultTcpPort, out bh, out bp, out berr))
                    {
                        AddUniqueEndpoint(alternateEndpoints, bh, bp, primaryFmt);
                    }
                }

                if (!MatchesRoutePreference(preference, cleanHost))
                {
                    bool promotedAlt = false;
                    for (int i = 0; i < alternateEndpoints.Count; i++)
                    {
                        string altH;
                        int altP;
                        string altE;
                        if (Engines.TryNormalizeHostAndPort(alternateEndpoints[i], BoBoProtocol.DefaultTcpPort, out altH, out altP, out altE)
                            && MatchesRoutePreference(preference, altH))
                        {
                            string oldPrimary = Engines.FormatHostPort(cleanHost, targetPort);
                            alternateEndpoints.RemoveAt(i);
                            if (!string.IsNullOrEmpty(oldPrimary)) alternateEndpoints.Add(oldPrimary);
                            cleanHost = altH;
                            targetPort = altP;
                            promotedAlt = true;
                            break;
                        }
                    }
                    if (!promotedAlt)
                    {
                        if (preference == BoBoRoutePreference.LanOnly)
                        {
                            SetStatus("局域网直连需要对方的同网段 IP 地址，可在「发现设备」选择。", Theme.PillTone.Warning);
                            return;
                        }
                        if (preference == BoBoRoutePreference.Tailnet)
                        {
                            SetStatus("跨网连接请输入对方的 Tailscale IP 或完整 MagicDNS 地址。", Theme.PillTone.Warning);
                            return;
                        }
                    }
                }
            }

            int request = ++connectRequestGeneration;
            string pendingDisplayHost = directToRelayOnly ? activeRelay.Host : cleanHost;
            if (clientPairBusy)
            {
                if (string.Equals(clientPairHost, pendingDisplayHost, StringComparison.OrdinalIgnoreCase))
                {
                    SetClientPairPanelVisible(true);
                    SetClientPairStatus("正在与对方 BoBo远程 完成双向配对，请稍候。", Theme.Muted);
                    return;
                }
                CancelClientPairing("已切换连接目标。");
            }

            clientPairHost = pendingDisplayHost;
            clientPairPort = directToRelayOnly ? activeRelay.Port : targetPort;
            clientPairDisplayInput = directToRelayOnly ? activeRelay.EndpointText : Engines.FormatHostPort(cleanHost, targetPort);
            clientPairHostName = string.IsNullOrEmpty(hostName) && directToRelayOnly ? activeRelay.Name : (hostName ?? "");
            clientPairNodeId = directToRelayOnly ? "" : (resolvedExpectedNodeId ?? "");
            clientPairThumbprint = directToRelayOnly ? "" : (resolvedExpectedThumbprint ?? "");
            clientPairHasTrustedThumbprint = !directToRelayOnly && BoBoProtocol.IsValidHexSha256(clientPairThumbprint);
            clientPairAlternateEndpoints = directToRelayOnly
                ? new System.Collections.Generic.List<string>()
                : new System.Collections.Generic.List<string>(alternateEndpoints);
            ShowPage(AssistPage);
            SelectAssistMode(0);
            if (!directToRelayOnly) streamHost.Text = clientPairDisplayInput;
            SetClientPairPanelVisible(false);

            BoBoHostProbeResult probe = null;
            bool usedCustomRelayFallback = directToRelayOnly;
            BoBoRelayProbeSnapshot selectedRelaySnap = null;
            BoBoCustomRelay selectedRelay = null;

            int totalEndpointsTried = 0;
            string firstTriedTailnetHost = "";
            bool usedV8DynamicRoom = false;
            string activeV8BaseUrl = "";
            string activeV8Code = "";

            string peerHintKey = !string.IsNullOrEmpty(clientPairNodeId)
                ? clientPairNodeId
                : (!string.IsNullOrEmpty(requestedNineDigitCode) ? requestedNineDigitCode : (cleanHost ?? ""));
            BoBoPeerPathHint peerHint = BoBoNetworkIntelligence.TryGetPeerHint(peerHintKey);

            // Unified Happy Eyeballs parallel endpoint racing (LAN / Direct IPv6 / IPv4 / Tailnet / V8 Relay)
            var raceCandidates = new System.Collections.Generic.List<BoBoEndpointCandidate>();
            var seenRaceEps = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!directToRelayOnly && !v8DirectRoomOnly && !string.IsNullOrEmpty(cleanHost))
            {
                string targetLabel = string.IsNullOrEmpty(hostName) ? clientPairDisplayInput : hostName;
                BoBoEndpointCategory primaryCat = BoBoNetworkIntelligence.ClassifyHost(cleanHost, false, false);
                if (Tailscale.IsTailnetAddress(cleanHost) && string.IsNullOrEmpty(firstTriedTailnetHost))
                    firstTriedTailnetHost = cleanHost;
                string primaryKey = Engines.FormatHostPort(cleanHost, targetPort);
                seenRaceEps.Add(primaryKey);
                int primaryStagger = BoBoNetworkIntelligence.DefaultStaggerMs(primaryCat, peerHint);
                if (peerHint != null && string.Equals(peerHint.LastWinningEndpoint, primaryKey, StringComparison.OrdinalIgnoreCase))
                    primaryStagger = 0;
                raceCandidates.Add(new BoBoEndpointCandidate
                {
                    Host = cleanHost,
                    Port = targetPort,
                    Category = primaryCat,
                    StaggerDelayMs = primaryStagger,
                    ProbeTimeoutMs = Tailscale.IsTailnetAddress(cleanHost) ? 7500 : 4200
                });

                for (int altIdx = 0; altIdx < alternateEndpoints.Count; altIdx++)
                {
                    string altHost;
                    int altPort;
                    string altErr;
                    if (!Engines.TryNormalizeHostAndPort(alternateEndpoints[altIdx], BoBoProtocol.DefaultTcpPort, out altHost, out altPort, out altErr))
                        continue;
                    if (!MatchesRoutePreference(preference, altHost))
                        continue;
                    string altKey = Engines.FormatHostPort(altHost, altPort);
                    if (!seenRaceEps.Add(altKey)) continue;
                    BoBoEndpointCategory altCat = BoBoNetworkIntelligence.ClassifyHost(altHost, false, false);
                    if (Tailscale.IsTailnetAddress(altHost) && string.IsNullOrEmpty(firstTriedTailnetHost))
                        firstTriedTailnetHost = altHost;
                    int altStagger = BoBoNetworkIntelligence.DefaultStaggerMs(altCat, peerHint);
                    if (peerHint != null && string.Equals(peerHint.LastWinningEndpoint, altKey, StringComparison.OrdinalIgnoreCase))
                        altStagger = 0;
                    raceCandidates.Add(new BoBoEndpointCandidate
                    {
                        Host = altHost,
                        Port = altPort,
                        Category = altCat,
                        StaggerDelayMs = altStagger,
                        ProbeTimeoutMs = Tailscale.IsTailnetAddress(altHost) ? 6500 : 3500
                    });
                }

                // If V8 9-digit signaling resolved a relay, race the V8 room concurrently (staggered behind LAN/Direct)
                if (v8ResolvedRelay != null && !string.IsNullOrEmpty(requestedNineDigitCode))
                {
                    int rPort = (v8ResolvedPeer != null && v8ResolvedPeer.RelayTcpPort > 0)
                        ? v8ResolvedPeer.RelayTcpPort
                        : v8ResolvedRelay.Port;
                    string v8Url = !string.IsNullOrEmpty(v8ResolvedBaseUrl)
                        ? v8ResolvedBaseUrl
                        : BoBoSignalingClient.DeriveBaseUrl(v8ResolvedRelay);
                    raceCandidates.Add(new BoBoEndpointCandidate
                    {
                        Host = v8ResolvedRelay.Host,
                        Port = rPort,
                        Category = BoBoEndpointCategory.V8Relay,
                        StaggerDelayMs = BoBoNetworkIntelligence.DefaultStaggerMs(BoBoEndpointCategory.V8Relay, peerHint),
                        ProbeTimeoutMs = 5500,
                        V8RelayBaseUrl = v8Url,
                        V8TargetDeviceCode = requestedNineDigitCode,
                        Relay = v8ResolvedRelay,
                        RelaySnapshot = new BoBoRelayProbeSnapshot
                        {
                            Relay = v8ResolvedRelay,
                            Reachable = true,
                            Accepting = true,
                            RttMs = v8ResolvedRelay.LastRttMs,
                            HasServerLoad = v8ResolvedRelay.HasServerLoad,
                            ServerLoad = v8ResolvedRelay.LastServerLoad,
                            V8SignalingEnabled = true,
                            UdpPort = v8ResolvedPeer != null ? v8ResolvedPeer.RelayUdpPort : v8ResolvedRelay.LastUdpPort,
                            StunPort = v8ResolvedPeer != null ? v8ResolvedPeer.StunPort : v8ResolvedRelay.LastStunPort
                        }
                    });
                }

                SetStatus(raceCandidates.Count > 1
                    ? ("正在并发竞速 " + raceCandidates.Count + " 条路径连接 " + targetLabel + "…")
                    : ("正在验证对方是否已打开 BoBo远程（" + targetLabel + "）…"), Theme.PillTone.Info);

                BoBoEndpointRaceResult raceRes = await BoBoNetworkIntelligence.RaceEndpointsAsync(
                    raceCandidates,
                    async delegate(BoBoEndpointCandidate cand, CancellationToken rct)
                    {
                        return await BoBoStreamClient.ProbeHostAsync(
                            cand.Host, cand.Port, BoBoIdentityStore.Default, cand.ProbeTimeoutMs, rct,
                            clientPairNodeId, clientPairThumbprint, cand.V8RelayBaseUrl, cand.V8TargetDeviceCode).ConfigureAwait(false);
                    },
                    CancellationToken.None);
                if (IsDisposed || request != connectRequestGeneration) return;

                totalEndpointsTried = Math.Max(1, raceRes.TriedCount);
                if (raceRes.Winner != null && raceRes.Probe != null)
                {
                    probe = raceRes.Probe;
                    if (raceRes.Winner.IsRelay && raceRes.Winner.Relay != null)
                    {
                        usedCustomRelayFallback = true;
                        selectedRelay = raceRes.Winner.Relay;
                        selectedRelaySnap = raceRes.Winner.RelaySnapshot;
                        usedV8DynamicRoom = !string.IsNullOrEmpty(raceRes.Winner.V8RelayBaseUrl);
                        activeV8BaseUrl = raceRes.Winner.V8RelayBaseUrl ?? "";
                        activeV8Code = raceRes.Winner.V8TargetDeviceCode ?? "";
                        if (customRelayStore != null) customRelayStore.RecordConnectOutcome(selectedRelay.Id, true);
                    }
                    else
                    {
                        if (!string.Equals(raceRes.Winner.Host, cleanHost, StringComparison.OrdinalIgnoreCase) || raceRes.Winner.Port != targetPort)
                        {
                            AddUniqueEndpoint(clientPairAlternateEndpoints, cleanHost, targetPort, Engines.FormatHostPort(raceRes.Winner.Host, raceRes.Winner.Port));
                            cleanHost = raceRes.Winner.Host;
                            targetPort = raceRes.Winner.Port;
                            clientPairHost = cleanHost;
                            clientPairPort = targetPort;
                            clientPairDisplayInput = Engines.FormatHostPort(cleanHost, targetPort);
                            streamHost.Text = clientPairDisplayInput;
                        }
                    }
                    BoBoNetworkIntelligence.RecordPeerWin(
                        peerHintKey,
                        raceRes.Winner.Category,
                        Engines.FormatHostPort(raceRes.Winner.Host, raceRes.Winner.Port),
                        raceRes.Winner.Relay != null ? raceRes.Winner.Relay.Id : "",
                        probe.HandshakeRttMs);
                    ConnectionTelemetry.RecordFlightEvent("connect_race_win",
                        raceRes.Winner.Category + " in " + Math.Round(raceRes.ElapsedMs) + "ms (tried=" + raceRes.TriedCount + ")");
                }
                else
                {
                    probe = raceRes.LastProbe ?? new BoBoHostProbeResult { Error = raceRes.LastError };
                    // Single transient wakeup retry on Tailnet/primary direct endpoint even when multiple endpoints raced
                    bool anyTransient = (probe != null && probe.TransientFailure) || raceRes.AnyTransientFailure;
                    if ((!probe.Reachable || !probe.IsBoBoHost) && !probe.IdentityConflict && anyTransient && raceCandidates.Count > 0)
                    {
                        BoBoEndpointCandidate wakeupCand = null;
                        for (int wi = 0; wi < raceCandidates.Count; wi++)
                        {
                            if (!raceCandidates[wi].IsRelay && Tailscale.IsTailnetAddress(raceCandidates[wi].Host))
                            {
                                wakeupCand = raceCandidates[wi];
                                break;
                            }
                        }
                        if (wakeupCand == null && !raceCandidates[0].IsRelay) wakeupCand = raceCandidates[0];
                        if (wakeupCand != null)
                        {
                            SetStatus("首次连接正在唤醒跨网加密通道，正在自动重试（" + targetLabel + "）…", Theme.PillTone.Info);
                            if (Tailscale.IsTailnetAddress(wakeupCand.Host))
                            {
                                string pingTarget = wakeupCand.Host;
                                await Task.Run(delegate
                                {
                                    if (BoBoEmbeddedTailnet.Default.ShouldRouteHost(pingTarget))
                                        BoBoEmbeddedTailnet.Default.PingPeerSync(pingTarget, 1800);
                                });
                                if (IsDisposed || request != connectRequestGeneration) return;
                            }
                            try
                            {
                                probe = await BoBoStreamClient.ProbeHostAsync(
                                    wakeupCand.Host, wakeupCand.Port, BoBoIdentityStore.Default, wakeupCand.ProbeTimeoutMs, CancellationToken.None,
                                    clientPairNodeId, clientPairThumbprint);
                                if (probe != null && probe.Reachable && probe.IsBoBoHost && !probe.IdentityConflict &&
                                    (!string.Equals(wakeupCand.Host, cleanHost, StringComparison.OrdinalIgnoreCase) || wakeupCand.Port != targetPort))
                                {
                                    AddUniqueEndpoint(clientPairAlternateEndpoints, cleanHost, targetPort, Engines.FormatHostPort(wakeupCand.Host, wakeupCand.Port));
                                    cleanHost = wakeupCand.Host;
                                    targetPort = wakeupCand.Port;
                                    clientPairHost = cleanHost;
                                    clientPairPort = targetPort;
                                    clientPairDisplayInput = Engines.FormatHostPort(cleanHost, targetPort);
                                    streamHost.Text = clientPairDisplayInput;
                                }
                            }
                            catch (Exception ex)
                            {
                                probe = new BoBoHostProbeResult { Error = "探测目标 BoBo远程 失败：" + ex.Message };
                            }
                            if (IsDisposed || request != connectRequestGeneration) return;
                        }
                    }

                    if ((!probe.Reachable || !probe.IsBoBoHost) && !string.IsNullOrEmpty(requestedNineDigitCode) &&
                        customRelayStore != null && customRelayStore.Relays.Count > 0)
                    {
                        usedCustomRelayFallback = true;
                        SetStatus("直连未通，正在通过 V8 多租户 9 位码动态房间集群竞速连接…", Theme.PillTone.Info);
                    }
                    else if ((!probe.Reachable || !probe.IsBoBoHost) && preference == BoBoRoutePreference.CustomRelayFallback)
                    {
                        if (activeRelay == null)
                        {
                            SetCustomRelayPanelExpanded(true);
                            if (customRelayEndpointInput != null) customRelayEndpointInput.Focus();
                            string needRelayMsg = "直连目标未通，请先在下方「兜底节点」添加自建 VPS 中转地址与端口后再试。";
                            SetCustomRelayStatus(needRelayMsg, Theme.Warning);
                            SetStatus(needRelayMsg, Theme.PillTone.Warning);
                            return;
                        }
                        usedCustomRelayFallback = true;
                        SetStatus("直连未通，正在评估自建兜底中转节点延迟、UDP 质量与负载…", Theme.PillTone.Info);
                    }
                }
            }
            else
            {
                SetStatus("正在通过自建兜底中转建立 BoBo 加密连接…", Theme.PillTone.Info);
            }

            if (v8DirectRoomOnly && v8ResolvedRelay != null)
            {
                usedCustomRelayFallback = true;
            }

            if (usedCustomRelayFallback && (probe == null || !probe.Reachable || !probe.IsBoBoHost || selectedRelay == null))
            {
                var candidates = new System.Collections.Generic.List<BoBoRelayProbeSnapshot>();
                BoBoRelaySelectionMode selMode = customRelayStore != null
                    ? customRelayStore.SelectionMode
                    : BoBoRelaySelectionMode.DynamicLoadBalanced;

                if (customRelayStore != null && (selMode != BoBoRelaySelectionMode.Manual || customRelayStore.Relays.Count > 1))
                {
                    SetCustomRelayStatus("正在并发探测 " + customRelayStore.Relays.Count + " 个自建中转节点的延迟、UDP 质量与负载…", Theme.Accent);
                    System.Collections.Generic.List<BoBoRelayProbeSnapshot> ranked =
                        await BoBoRelayScheduler.ProbeAndRankAllAsync(customRelayStore, 2500, CancellationToken.None);
                    if (IsDisposed || request != connectRequestGeneration) return;
                    SyncCustomRelayUi();
                    for (int i = 0; i < ranked.Count; i++)
                    {
                        if (ranked[i].Reachable) candidates.Add(ranked[i]);
                    }
                    if (candidates.Count == 0 && ranked.Count > 0)
                        candidates.Add(ranked[0]);
                }

                if (candidates.Count == 0 && activeRelay != null)
                {
                    candidates.Add(new BoBoRelayProbeSnapshot
                    {
                        Relay = activeRelay,
                        Reachable = true,
                        Accepting = true
                    });
                }

                if (v8ResolvedRelay != null)
                {
                    BoBoRelayProbeSnapshot existingV8 = null;
                    for (int vi = 0; vi < candidates.Count; vi++)
                    {
                        if (candidates[vi].Relay != null && candidates[vi].Relay.Id == v8ResolvedRelay.Id)
                        {
                            existingV8 = candidates[vi];
                            candidates.RemoveAt(vi);
                            break;
                        }
                    }
                    candidates.Insert(0, existingV8 ?? new BoBoRelayProbeSnapshot
                    {
                        Relay = v8ResolvedRelay,
                        Reachable = true,
                        Accepting = true,
                        V8SignalingEnabled = true,
                        UdpPort = v8ResolvedPeer != null ? v8ResolvedPeer.RelayUdpPort : 0,
                        StunPort = v8ResolvedPeer != null ? v8ResolvedPeer.StunPort : 0
                    });
                }

                // Parallel Happy Eyeballs race across top ranked relay nodes (220ms stagger) instead of serial 10s/node loop!
                var relayRaceList = new System.Collections.Generic.List<BoBoEndpointCandidate>();
                for (int i = 0; i < candidates.Count && i < 4; i++)
                {
                    BoBoRelayProbeSnapshot cand = candidates[i];
                    if (cand.Relay == null) continue;
                    string candV8Base = !string.IsNullOrEmpty(requestedNineDigitCode)
                        ? ((!string.IsNullOrEmpty(v8ResolvedBaseUrl) && v8ResolvedRelay != null && cand.Relay.Id == v8ResolvedRelay.Id)
                            ? v8ResolvedBaseUrl
                            : BoBoSignalingClient.DeriveBaseUrl(cand.Relay))
                        : "";
                    bool tryV8Room = !string.IsNullOrEmpty(requestedNineDigitCode) && !string.IsNullOrEmpty(candV8Base);
                    int rPort = (tryV8Room && v8ResolvedPeer != null && v8ResolvedPeer.RelayTcpPort > 0 && v8ResolvedRelay != null && cand.Relay.Id == v8ResolvedRelay.Id)
                        ? v8ResolvedPeer.RelayTcpPort
                        : cand.Relay.Port;
                    relayRaceList.Add(new BoBoEndpointCandidate
                    {
                        Host = cand.Relay.Host,
                        Port = rPort,
                        Category = tryV8Room ? BoBoEndpointCategory.V8Relay : BoBoEndpointCategory.CustomRelay,
                        StaggerDelayMs = i * 220,
                        ProbeTimeoutMs = tryV8Room ? 5500 : 4500,
                        V8RelayBaseUrl = tryV8Room ? candV8Base : "",
                        V8TargetDeviceCode = tryV8Room ? requestedNineDigitCode : "",
                        Relay = cand.Relay,
                        RelaySnapshot = cand,
                        AllowLegacyFallbackOnV8Miss = tryV8Room
                    });
                }

                SetStatus("正在并发探测最优中转节点连接远端 BoBo 宿主…", Theme.PillTone.Info);
                BoBoEndpointRaceResult relayRace = await BoBoNetworkIntelligence.RaceEndpointsAsync(
                    relayRaceList,
                    async delegate(BoBoEndpointCandidate rc, CancellationToken rct)
                    {
                        BoBoHostProbeResult pr = null;
                        if (!string.IsNullOrEmpty(rc.V8RelayBaseUrl))
                        {
                            try
                            {
                                pr = await BoBoStreamClient.ProbeHostAsync(
                                    rc.Host, rc.Port, BoBoIdentityStore.Default, rc.ProbeTimeoutMs, rct,
                                    clientPairNodeId, clientPairThumbprint, rc.V8RelayBaseUrl, rc.V8TargetDeviceCode).ConfigureAwait(false);
                                if (pr != null && pr.Reachable && pr.IsBoBoHost) return pr;
                            }
                            catch { pr = null; }
                        }
                        if (rc.AllowLegacyFallbackOnV8Miss || string.IsNullOrEmpty(rc.V8RelayBaseUrl))
                        {
                            try
                            {
                                BoBoHostProbeResult leg = await BoBoStreamClient.ProbeHostAsync(
                                    rc.Host, rc.Relay != null ? rc.Relay.Port : rc.Port, BoBoIdentityStore.Default, 4000, rct,
                                    clientPairNodeId, clientPairThumbprint).ConfigureAwait(false);
                                if (leg != null && leg.Reachable && leg.IsBoBoHost)
                                {
                                    rc.V8RelayBaseUrl = "";
                                    rc.V8TargetDeviceCode = "";
                                    return leg;
                                }
                                return leg ?? pr;
                            }
                            catch (Exception ex)
                            {
                                return pr ?? new BoBoHostProbeResult { Error = "通过自建中转探测失败：" + ex.Message };
                            }
                        }
                        return pr ?? new BoBoHostProbeResult { Error = "V8 中转探测未响应" };
                    },
                    CancellationToken.None);
                if (IsDisposed || request != connectRequestGeneration) return;

                totalEndpointsTried += relayRace.TriedCount;
                BoBoHostProbeResult chosenProbe = relayRace.Probe;
                if (relayRace.Winner != null && chosenProbe != null && chosenProbe.Reachable && chosenProbe.IsBoBoHost)
                {
                    selectedRelay = relayRace.Winner.Relay;
                    selectedRelaySnap = relayRace.Winner.RelaySnapshot;
                    usedV8DynamicRoom = !string.IsNullOrEmpty(relayRace.Winner.V8RelayBaseUrl);
                    activeV8BaseUrl = relayRace.Winner.V8RelayBaseUrl ?? "";
                    activeV8Code = relayRace.Winner.V8TargetDeviceCode ?? "";
                    if (customRelayStore != null && selectedRelay != null)
                        customRelayStore.RecordConnectOutcome(selectedRelay.Id, true);
                    BoBoNetworkIntelligence.RecordPeerWin(
                        peerHintKey,
                        usedV8DynamicRoom ? BoBoEndpointCategory.V8Relay : BoBoEndpointCategory.CustomRelay,
                        selectedRelay != null ? selectedRelay.EndpointText : "",
                        selectedRelay != null ? selectedRelay.Id : "",
                        chosenProbe.HandshakeRttMs);
                }

                string lastProbeErr = relayRace.LastError ?? "";
                if (chosenProbe == null || selectedRelay == null)
                {
                    if (customRelayStore != null)
                    {
                        for (int fi = 0; fi < relayRaceList.Count; fi++)
                        {
                            if (relayRaceList[fi].Relay != null)
                                customRelayStore.RecordConnectOutcome(relayRaceList[fi].Relay.Id, false);
                        }
                    }
                    BoBoCustomRelay labelRelay = (candidates.Count > 0 && candidates[0].Relay != null) ? candidates[0].Relay : activeRelay;
                    string relayLabel = labelRelay != null ? labelRelay.DisplayLabel : "自建中转";
                    string relayErr = string.IsNullOrEmpty(lastProbeErr)
                        ? ("自建兜底中转「" + relayLabel + "」等候选节点均未连通 BoBo 服务端，请检查 VPS 端口转发与被控端状态。")
                        : ("自建兜底中转「" + relayLabel + "」未连通：" + lastProbeErr);
                    SetCustomRelayStatus(relayErr, Theme.Alert);
                    SetStatus(relayErr, Theme.PillTone.Alert);
                    deviceBanner.Set(relayErr, Theme.PillTone.Alert);
                    return;
                }

                probe = chosenProbe;
                if (customRelayStore != null)
                {
                    if (selMode != BoBoRelaySelectionMode.Manual)
                        customRelayStore.SelectById(selectedRelay.Id);
                    SaveCustomRelayStoreSafely();
                    SyncCustomRelayUi();
                }
                if (selectedRelaySnap != null && !string.IsNullOrEmpty(selectedRelaySnap.Summary))
                    SetCustomRelayStatus("已选用中转：" + selectedRelaySnap.Summary, Theme.Success);
            }

            if (!probe.Reachable || !probe.IsBoBoHost)
            {
                if (sourcePeer != null)
                {
                    ApplyProbeOutcomeToPeer(sourcePeer, probe);
                    DrawPeerRows(cachedPeers);
                    UpdateQuickDeviceShortcut();
                }
                string offlineMsg = FormatActionableProbeFailure(
                    probe, cleanHost, targetPort, totalEndpointsTried,
                    firstTriedTailnetHost, BoBoEmbeddedTailnet.Default.IsRunning);
                SetStatus(offlineMsg, Theme.PillTone.Alert);
                deviceBanner.Set(offlineMsg, Theme.PillTone.Alert);
                return;
            }

            if (!probe.AllowIncoming)
            {
                if (sourcePeer != null)
                {
                    ApplyProbeOutcomeToPeer(sourcePeer, probe);
                    DrawPeerRows(cachedPeers);
                    UpdateQuickDeviceShortcut();
                }
                string disabledMsg = FormatActionableProbeFailure(
                    probe, cleanHost, targetPort, totalEndpointsTried,
                    firstTriedTailnetHost, BoBoEmbeddedTailnet.Default.IsRunning);
                SetStatus(disabledMsg, Theme.PillTone.Warning);
                deviceBanner.Set(disabledMsg, Theme.PillTone.Warning);
                return;
            }
            if (sourcePeer != null)
            {
                ApplyProbeOutcomeToPeer(sourcePeer, probe);
            }

            if (!string.IsNullOrEmpty(probe.HostName))
                clientPairHostName = probe.HostName;
            // Keep pinned device identity locked so probe results on a reassigned IP never overwrite the target device.
            if (string.IsNullOrEmpty(clientPairNodeId) && !string.IsNullOrEmpty(probe.HostNodeId))
                clientPairNodeId = probe.HostNodeId;
            if (string.IsNullOrEmpty(clientPairThumbprint) && !string.IsNullOrEmpty(probe.HostThumbprint))
                clientPairThumbprint = probe.HostThumbprint;
            // Remember: clientPairHasTrustedThumbprint stays false unless the full 64-hex fingerprint came from a trusted invite or saved peer!

            BoBoConnectionRoute route;
            string effectiveHost;
            if (usedCustomRelayFallback && selectedRelay != null)
            {
                BoBoRelaySelectionMode selMode = customRelayStore != null
                    ? customRelayStore.SelectionMode
                    : BoBoRelaySelectionMode.Manual;
                double effectiveRtt = (selectedRelaySnap != null && selectedRelaySnap.RttMs > 0.1)
                    ? selectedRelaySnap.RttMs
                    : probe.HandshakeRttMs;
                route = BoBoConnectionRoute.CreateScheduledCustomRelay(
                    probe.ConnectedAddress,
                    probe.LocalAddress,
                    effectiveRtt,
                    selectedRelay,
                    selMode,
                    selectedRelaySnap != null && selectedRelaySnap.HasServerLoad,
                    selectedRelaySnap != null ? selectedRelaySnap.ServerLoad : 0.0,
                    selectedRelaySnap == null || selectedRelaySnap.Accepting);
                if (selectedRelaySnap != null)
                {
                    route.UpdateCustomRelayPorts(selectedRelaySnap.UdpPort, selectedRelaySnap.StunPort);
                }
                if (usedV8DynamicRoom)
                {
                    route.SetV8SignalingRoute(activeV8BaseUrl, activeV8Code);
                    if (v8ResolvedPeer != null)
                    {
                        int v8Udp = v8ResolvedPeer.RelayUdpPort > 0 ? v8ResolvedPeer.RelayUdpPort : (selectedRelaySnap != null ? selectedRelaySnap.UdpPort : 0);
                        int v8Stun = v8ResolvedPeer.StunPort > 0 ? v8ResolvedPeer.StunPort : (selectedRelaySnap != null ? selectedRelaySnap.StunPort : 0);
                        route.UpdateCustomRelayPorts(v8Udp, v8Stun);
                    }
                }
                effectiveHost = selectedRelay.Host;
                clientPairPort = selectedRelay.Port;
                clientPairDisplayInput = selectedRelay.EndpointText;
                clientPairAlternateEndpoints.Clear();
            }
            else
            {
                int resolvedPort = (probe.Port > 0 && probe.Port <= 65535) ? probe.Port : targetPort;
                route = new BoBoConnectionRoute(probe.ConnectedAddress, probe.LocalAddress, probe.HandshakeRttMs);
                if ((preference == BoBoRoutePreference.Auto || preference == BoBoRoutePreference.CustomRelayFallback) && route.IsTailnet)
                {
                    BoBoHostProbeResult direct = null;
                    try
                    {
                        direct = await BoBoStreamClient.TryResolveDirectLanHostAsync(probe, BoBoIdentityStore.Default, 1200, CancellationToken.None);
                    }
                    catch { }
                    if (IsDisposed || request != connectRequestGeneration) return;
                    if (direct != null)
                    {
                        AddUniqueEndpoint(clientPairAlternateEndpoints,
                            route.RemoteAddress != null ? route.RemoteAddress.ToString() : cleanHost,
                            resolvedPort,
                            null);
                        probe = direct;
                        if (direct.Port > 0 && direct.Port <= 65535)
                            resolvedPort = direct.Port;
                        route = new BoBoConnectionRoute(probe.ConnectedAddress, probe.LocalAddress, probe.HandshakeRttMs);
                    }
                }

                if ((preference == BoBoRoutePreference.LanOnly && route.Kind != BoBoRouteKind.Lan) ||
                    (preference == BoBoRoutePreference.Tailnet && !route.IsTailnet))
                {
                    SetStatus("目标实际使用的地址与所选线路不符，请检查地址或选择自动。", Theme.PillTone.Warning);
                    return;
                }
                if (route.IsTailnet)
                {
                    BoBoConnectionRoute asyncRoute = route;
                    string tsTarget = route.RemoteAddress.ToString();
                    Task _bgTailProbe = Task.Run(delegate
                    {
                        try
                        {
                            LinkProbeResult link = BoBoEmbeddedTailnet.Default.ShouldRouteHost(tsTarget)
                                ? BoBoEmbeddedTailnet.Default.PingPeerSync(tsTarget, 2400)
                                : Tailscale.Probe(tsTarget, 2400);
                            if (link == null || IsDisposed || !IsHandleCreated) return;
                            BeginInvoke(new Action(delegate
                            {
                                if (IsDisposed || request != connectRequestGeneration) return;
                                asyncRoute.UpdateTailnetPath(link.LastPong);
                                if (ReferenceEquals(clientPairRoute, asyncRoute) || ReferenceEquals(activeConnectionRoute, asyncRoute))
                                    ShowConnectionRouteHint(asyncRoute);
                            }));
                        }
                        catch { }
                    });
                }
                route.SetTargetPort(resolvedPort);
                effectiveHost = route.RemoteAddress != null ? route.RemoteAddress.ToString() : cleanHost;
                clientPairPort = route.TargetPort;
                string activeEp = Engines.FormatHostPort(effectiveHost, clientPairPort);
                int lanAdvPort = (probe.HostListeningTcpPort > 0 && probe.HostListeningTcpPort <= 65535)
                    ? probe.HostListeningTcpPort
                    : clientPairPort;
                if (probe.TailnetIps != null)
                {
                    for (int ti = 0; ti < probe.TailnetIps.Count; ti++)
                        AddUniqueEndpoint(clientPairAlternateEndpoints, probe.TailnetIps[ti], BoBoProtocol.DefaultTcpPort, activeEp);
                }
                if (probe.LanIps != null)
                {
                    for (int li = 0; li < probe.LanIps.Count; li++)
                        AddUniqueEndpoint(clientPairAlternateEndpoints, probe.LanIps[li], lanAdvPort, activeEp);
                }
                clientPairAlternateEndpoints.RemoveAll(delegate(string ep)
                {
                    return string.Equals(ep, activeEp, StringComparison.OrdinalIgnoreCase);
                });
            }

            clientPairRoute = route;
            clientPairHost = effectiveHost;
            ShowConnectionRouteHint(route);
            if (probe.Authorized)
            {
                await StartStreamAsync(effectiveHost, route);
                return;
            }

            ShowClientPairPrompt(effectiveHost, clientPairHostName, true, route.Label + " · 请输入对方生成的 4 位临时配对码。", route);
            if (IsFourDigitPin(inviteAutoPin))
            {
                clientPairPinText.Text = inviteAutoPin;
                if (clientPairHasTrustedThumbprint)
                {
                    SetClientPairStatus("已核验邀请口令中的完整证书指纹并自动填入 4 位配对码，正在完成双向加密验证…", Theme.Accent);
                    await StartClientPairingAsync();
                }
                else
                {
                    SetClientPairStatus("已填入 4 位配对码，但邀请口令未附带完整证书指纹；请先核对上述指纹一致并勾选确认后再点「配对并连接」。", Theme.Warning);
                }
            }
        }

        private void ShowClientPairPrompt(string cleanHost, string hostName, bool readable, string detail, BoBoConnectionRoute route)
        {
            string label = string.IsNullOrEmpty(hostName) ? cleanHost : (hostName + " (" + cleanHost + ")");
            clientPairHost = cleanHost;
            clientPairHostName = hostName ?? "";
            clientPairPort = (route != null && route.TargetPort > 0 && route.TargetPort <= 65535)
                ? route.TargetPort
                : BoBoProtocol.DefaultTcpPort;
            clientPairRoute = route;
            clientPairTargetLabel.Text = "连接 " + label + " 需要 BoBo 双端配对授权（仅首次一次）";
            string shortFp = BoBoProtocol.FormatShortFingerprint(clientPairThumbprint);
            if (clientPairFingerprintLabel != null)
            {
                if (clientPairHasTrustedThumbprint)
                {
                    clientPairFingerprintLabel.ForeColor = Theme.Success;
                    clientPairFingerprintLabel.Text = "✓ 已通过可信邀请核验对方证书指纹：" + shortFp;
                }
                else
                {
                    clientPairFingerprintLabel.ForeColor = Theme.Warning;
                    clientPairFingerprintLabel.Text = "⚠ 手工地址未绑定邀请指纹，对方当前证书指纹：" + (string.IsNullOrEmpty(shortFp) ? "未知" : shortFp);
                }
            }
            if (clientPairFingerprintConfirmCheck != null)
            {
                clientPairFingerprintConfirmCheck.Checked = clientPairHasTrustedThumbprint;
                clientPairFingerprintConfirmCheck.Visible = !clientPairHasTrustedThumbprint;
            }
            clientPairPinText.Text = "";
            SetClientPairPanelVisible(true);
            SetClientPairBusyUi(false);
            SetClientPairStatus(string.IsNullOrEmpty(detail) ? "请输入被控端 BoBo远程 显示的 4 位临时配对码。" : detail,
                readable ? Theme.Muted : Theme.Warning);
            SetStatus(clientPairHasTrustedThumbprint
                ? "已核验目标证书指纹，请在被控端点击「生成配对码」并输入 4 位码。"
                : "请先与被控端核对证书指纹一致并勾选确认，再输入 4 位临时配对码。", Theme.PillTone.Info);
            clientPairPinText.Focus();
        }

        private async Task StartClientPairingAsync()
        {
            if (clientPairBusy) return;
            string host = clientPairHost;
            int port = clientPairPort > 0 && clientPairPort <= 65535 ? clientPairPort : BoBoProtocol.DefaultTcpPort;
            BoBoConnectionRoute route = clientPairRoute;
            if (string.IsNullOrWhiteSpace(host))
            {
                SetClientPairStatus("目标主机地址无效，请重新点击连接。", Theme.Alert);
                return;
            }

            if (!clientPairHasTrustedThumbprint && (clientPairFingerprintConfirmCheck == null || !clientPairFingerprintConfirmCheck.Checked))
            {
                SetClientPairStatus("发送配对码前，请先与被控端核对证书指纹一致并勾选下方确认框，或直接粘贴带完整指纹的邀请口令。", Theme.Warning);
                return;
            }

            string pin = (clientPairPinText.Text ?? "").Trim();
            if (!IsFourDigitPin(pin))
            {
                Theme.TriggerCodeShake(clientPairPinWrap);
                SetClientPairStatus("请输入 4 位数字配对码。", Theme.Warning);
                clientPairPinText.Focus();
                return;
            }

            clientPairBusy = true;
            int operation = ++clientPairOperation;
            CancellationTokenSource cancellation = new CancellationTokenSource();
            clientPairCancellation = cancellation;
            SetClientPairBusyUi(true);
            SetClientPairStatus("正在与对方 BoBo远程 进行 TLS 1.2 双向配对校验…", Theme.Muted);
            SetStatus("正在提交 4 位配对码进行双向加密认证…", Theme.PillTone.Info);

            try
            {
                Tuple<bool, string, string> res;
                try
                {
                    res = await BoBoStreamClient.PairWithPinAsync(
                        host, port, pin, BoBoIdentityStore.Default, cancellation.Token,
                        clientPairNodeId, clientPairThumbprint,
                        route != null ? route.V8RelayBaseUrl : null,
                        route != null ? route.V8TargetDeviceCode : null);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    res = Tuple.Create(false, "", "配对异常：" + ex.Message);
                }

                if (IsDisposed || operation != clientPairOperation || cancellation.IsCancellationRequested)
                    return;

                if (res.Item1)
                {
                    if (!string.IsNullOrEmpty(res.Item2)) clientPairHostName = res.Item2;
                    bool isTempSession = string.Equals(res.Item3, "SESSION_ONLY", StringComparison.Ordinal);
                    PromoteCachedPeerAfterPairing(host, clientPairNodeId, clientPairThumbprint);
                    SetClientPairPanelVisible(false);
                    SetClientPairStatus(isTempSession ? "临时协助授权完成（仅本次有效）。" : "双向配对授权完成。", Theme.Success);
                    SetStatus(isTempSession
                        ? "临时协助授权完成（对方选择仅允许本次，断开后失效），正在建立加密远程桌面…"
                        : "双向配对授权完成，正在建立全内置加密远程桌面…", Theme.PillTone.Success);
                    await StartStreamAsync(host, route);
                    return;
                }

                Theme.TriggerCodeShake(clientPairPinWrap);
                string errText = string.IsNullOrEmpty(res.Item3)
                    ? "配对未能完成，请核对被控端 BoBo远程 的 4 位配对码后重试。"
                    : res.Item3;
                SetClientPairStatus(errText, Theme.Alert);
                SetStatus(errText, Theme.PillTone.Alert);
            }
            finally
            {
                if (operation == clientPairOperation)
                {
                    clientPairBusy = false;
                    if (clientPairCancellation == cancellation)
                    {
                        clientPairCancellation = null;
                        cancellation.Dispose();
                    }
                    if (!IsDisposed && clientPairPanel != null && clientPairPanel.Visible)
                    {
                        SetClientPairBusyUi(false);
                    }
                }
            }
        }

        private void PromoteCachedPeerAfterPairing(string pairedHost, string pairedNodeId, string pairedThumbprint)
        {
            if (cachedPeers == null || cachedPeers.Count == 0) return;
            bool updated = false;
            for (int i = 0; i < cachedPeers.Count; i++)
            {
                TsPeer p = cachedPeers[i];
                if (p == null) continue;
                bool matchNode = !string.IsNullOrEmpty(pairedNodeId)
                    && string.Equals(p.NodeId, pairedNodeId, StringComparison.OrdinalIgnoreCase);
                bool matchHost = !string.IsNullOrEmpty(pairedHost)
                    && string.Equals(p.Ip, pairedHost, StringComparison.OrdinalIgnoreCase);
                if (!matchNode && !matchHost) continue;

                p.Online = true;
                p.ExplicitPresence = DevicePresenceState.Online;
                p.MutualAuthorized = true;
                p.HostBoBoStopped = false;
                if (string.IsNullOrEmpty(p.NodeId) && !string.IsNullOrEmpty(pairedNodeId)) p.NodeId = pairedNodeId;
                if (string.IsNullOrEmpty(p.CertThumbprint) && !string.IsNullOrEmpty(pairedThumbprint)) p.CertThumbprint = pairedThumbprint;
                updated = true;
            }
            if (updated)
            {
                DrawPeerRows(cachedPeers);
                UpdateQuickDeviceShortcut();
            }
        }

        private void CancelClientPairing(string status)
        {
            if (clientPairCancellation != null) clientPairCancellation.Cancel();
            clientPairBusy = false;
            clientPairOperation++;
            SetClientPairPanelVisible(false);
            SetClientPairStatus(string.IsNullOrEmpty(status) ? "已取消本次配对。" : status, Theme.Muted);
            SetStatus(string.IsNullOrEmpty(status) ? "已取消本次配对。" : status, Theme.PillTone.Info);
            if (clientPairStartButton != null) clientPairStartButton.Enabled = false;
            if (clientPairCancelButton != null) clientPairCancelButton.Enabled = false;
        }

        private static bool IsFourDigitPin(string text)
        {
            if (text == null || text.Length != 4) return false;
            for (int i = 0; i < text.Length; i++)
                if (text[i] < '0' || text[i] > '9') return false;
            return true;
        }
    }
}
