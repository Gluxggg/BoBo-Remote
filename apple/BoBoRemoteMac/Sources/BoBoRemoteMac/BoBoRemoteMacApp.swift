import AppKit
import BoBoAppleCore
import SwiftUI

@main
struct BoBoRemoteMacApp: App {
    @StateObject private var runtime = MacAppRuntime()

    var body: some Scene {
        WindowGroup("BoBo远程 · macOS") { MacRootView(runtime: runtime) }
            .windowStyle(.titleBar)
    }
}

@MainActor
private struct MacRootView: View {
    @ObservedObject var runtime: MacAppRuntime
    @State private var activeStream: MacStreamSessionModel?

    var body: some View {
        if let stream = activeStream {
            MacStreamView(model: stream) { activeStream = nil }
        } else {
            MacMainView(runtime: runtime) { host, port, name, autoPrivacy, thumbprint in
                activeStream = MacStreamSessionModel(identity: runtime.identity, host: host, port: port,
                                                     hostName: name, autoPrivacy: autoPrivacy,
                                                     expectedHostThumbprint: thumbprint)
            }
        }
    }
}

@MainActor
struct MacMainView: View {
    @ObservedObject var runtime: MacAppRuntime
    let onLaunchStream: (String, Int, String, Bool, String) -> Void

    @State private var targetInput = ""
    @State private var autoPrivacy = true
    @State private var statusNotice = ""
    @State private var busy = false

    @State private var showPairSheet = false
    @State private var pairTargetHost = ""
    @State private var pairTargetPort = BoBoProtocol.defaultTcpPort
    @State private var pairTargetName = ""
    @State private var pairTargetThumbprint = ""
    @State private var pairThumbprintTrusted = false
    @State private var pairThumbprintConfirmed = false
    @State private var pairPinInput = ""
    @State private var pairError = ""
    @State private var pairing = false

    var body: some View {
        NavigationSplitView {
            VStack(alignment: .leading, spacing: 14) {
                HStack(spacing: 10) {
                    RoundedRectangle(cornerRadius: 9)
                        .fill(LinearGradient(colors: [Color(red: 0.102, green: 0.102, blue: 0.102), Color(red: 0.227, green: 0.227, blue: 0.227)], startPoint: .topLeading, endPoint: .bottomTrailing))
                        .frame(width: 34, height: 34)
                        .overlay(Text("B").font(.title3.bold()).foregroundColor(Color(red: 0.953, green: 0.937, blue: 0.902)))
                    VStack(alignment: .leading, spacing: 2) {
                        Text("BoBo远程").font(.headline)
                        Text("V\(BoBoProtocol.appVersion) · 四端互通").font(.caption).foregroundColor(.secondary)
                    }
                }
                .padding(.bottom, 6)

                // Local Host Device Code & 4-digit PIN card
                VStack(alignment: .leading, spacing: 8) {
                    Text("本机 Mac 设备码").font(.caption).foregroundColor(.secondary)
                    HStack {
                        Text(runtime.identity.formattedDeviceCode)
                            .font(.system(size: 20, weight: .heavy, design: .monospaced))
                        Spacer()
                        Button(action: {
                            NSPasteboard.general.clearContents()
                            NSPasteboard.general.setString(runtime.identity.deviceCode, forType: .string)
                        }) {
                            Image(systemName: "doc.on.doc")
                        }
                        .buttonStyle(.borderless)
                    }
                    Picker("授权范围", selection: $runtime.pairPersistTrust) {
                        Text("仅允许本次").tag(false)
                        Text("记住此设备").tag(true)
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    if !runtime.pairPersistTrust {
                        Toggle("允许本次传文件", isOn: $runtime.pairAllowFiles)
                            .font(.caption)
                    }
                    if let sess = runtime.localPairSession, runtime.pairCountdown > 0 {
                        HStack {
                            VStack(alignment: .leading) {
                                Text("4 位临时配对码（\(runtime.pairCountdown)s · \(sess.persistTrust ? "记住设备" : (sess.allowFileAccess ? "仅本次·可传文件" : "仅本次·禁传文件"))）").font(.caption2).foregroundColor(.secondary)
                                Text(sess.pin).font(.system(size: 22, weight: .bold, design: .monospaced)).foregroundColor(Color(red: 0.102, green: 0.102, blue: 0.102))
                                Text("指纹核对：\(BoBoProtocol.formatShortFingerprint(runtime.identity.certThumbprint))")
                                    .font(.caption2.monospaced()).foregroundColor(.secondary)
                            }
                            Spacer()
                            Button("刷新") { runtime.generatePairingPin() }.buttonStyle(.bordered)
                        }
                        .padding(8)
                        .background(Color(red: 0.910, green: 0.886, blue: 0.831).opacity(0.65))
                        .cornerRadius(8)
                    } else {
                        Button("生成 4 位临时配对码") { runtime.generatePairingPin() }
                            .buttonStyle(.borderedProminent)
                            .frame(maxWidth: .infinity)
                    }
                }
                .padding(12)
                .background(Color(NSColor.controlBackgroundColor))
                .cornerRadius(12)

                // macOS Host Permissions Checklist
                VStack(alignment: .leading, spacing: 8) {
                    Text("macOS 被控系统权限").font(.caption.bold()).foregroundColor(.secondary)
                    HStack {
                        Image(systemName: runtime.screenRecordingGranted ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                            .foregroundColor(runtime.screenRecordingGranted ? .green : .orange)
                        Text("屏幕录制与声音").font(.caption)
                        Spacer()
                        if !runtime.screenRecordingGranted {
                            Button("授权") { runtime.requestScreenRecordingPermission() }.font(.caption)
                        }
                    }
                    HStack {
                        Image(systemName: runtime.accessibilityGranted ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                            .foregroundColor(runtime.accessibilityGranted ? .green : .orange)
                        Text("辅助功能（键鼠）").font(.caption)
                        Spacer()
                        if !runtime.accessibilityGranted {
                            Button("授权") { runtime.requestAccessibilityPermission() }.font(.caption)
                        }
                    }
                    Toggle("允许本机被远控", isOn: Binding(
                        get: { runtime.allowIncoming },
                        set: { runtime.setAllowIncoming($0) }
                    ))
                    .font(.caption)
                }
                .padding(12)
                .background(Color(NSColor.controlBackgroundColor))
                .cornerRadius(12)

                if let activePeer = runtime.activeIncomingPeer {
                    HStack {
                        Text("正在被「\(activePeer)」控制").font(.caption.bold()).foregroundColor(.red)
                        Spacer()
                        Button("断开") { runtime.disconnectIncoming() }
                            .font(.caption).tint(.red)
                    }
                    .padding(10)
                    .background(Color.red.opacity(0.1))
                    .cornerRadius(10)
                }

                Spacer()
            }
            .padding(14)
            .frame(minWidth: 260)
        } detail: {
            ScrollView {
                VStack(alignment: .leading, spacing: 18) {
                    // Quick Connect Card
                    VStack(alignment: .leading, spacing: 10) {
                        Text("连接远端设备（Windows / macOS / Android / iOS）").font(.headline)
                        HStack {
                            TextField("输入 IP、主机名、地址:端口或 9 位设备码", text: $targetInput)
                                .textFieldStyle(.roundedBorder)
                            Button(busy ? "探测中..." : "进入远程桌面") {
                                connectTarget(targetInput, port: BoBoProtocol.defaultTcpPort, name: targetInput)
                            }
                            .buttonStyle(.borderedProminent)
                            .disabled(busy || targetInput.trimmingCharacters(in: .whitespaces).isEmpty)
                        }
                        Toggle("连接电脑时自动开启被控端防窥屏", isOn: $autoPrivacy)
                        if !statusNotice.isEmpty {
                            Text(statusNotice).font(.caption).foregroundColor(.red)
                        }
                    }
                    .padding(16)
                    .background(Color(NSColor.controlBackgroundColor))
                    .cornerRadius(14)

                    // LAN Peers
                    HStack {
                        Text("局域网自动发现（UDP 49812 · \(runtime.lanPeers.count) 台）").font(.headline)
                        Spacer()
                        Button("刷新发现") { runtime.discovery.sendProbeNow() }.buttonStyle(.bordered)
                    }

                    if runtime.lanPeers.isEmpty {
                        Text("暂未发现同局域网在线的 BoBo远程 设备。你也可以直接输入 Tailscale 虚拟内网 IP 跨网直连。")
                            .font(.subheadline)
                            .foregroundColor(.secondary)
                            .padding(14)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .background(Color(NSColor.controlBackgroundColor))
                            .cornerRadius(12)
                    } else {
                        ForEach(runtime.lanPeers) { peer in
                            HStack {
                                Image(systemName: platformSymbol(peer.platform))
                                    .font(.title2).foregroundColor(Color(red: 0.169, green: 0.169, blue: 0.169))
                                    .frame(width: 34)
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(peer.deviceName).font(.headline)
                                    Text("\(peer.platform.uppercased()) · \(peer.host) · 码 \(BoBoIdentityStore.formatDeviceCode(peer.deviceCode))")
                                        .font(.caption).foregroundColor(.secondary)
                                }
                                Spacer()
                                Button(peer.hostControlMode == BoBoProtocol.controlModeViewOnly ? "观看投屏" : "连接") {
                                    connectTarget(peer.host, port: peer.port, name: peer.deviceName)
                                }
                                .buttonStyle(.borderedProminent)
                                .disabled(!peer.allowIncoming)
                            }
                            .padding(12)
                            .background(Color(NSColor.controlBackgroundColor))
                            .cornerRadius(12)
                        }
                    }

                    // Authorized Peers
                    if !runtime.authorizedPeers.isEmpty {
                        Text("已授权信任设备（\(runtime.authorizedPeers.count) 台）").font(.headline)
                        ForEach(runtime.authorizedPeers) { peer in
                            HStack {
                                VStack(alignment: .leading) {
                                    Text(peer.deviceName.isEmpty ? peer.lastHost : peer.deviceName).font(.headline)
                                    Text("\(peer.lastHost) · 设备码 \(BoBoIdentityStore.formatDeviceCode(peer.deviceCode))")
                                        .font(.caption).foregroundColor(.secondary)
                                }
                                Spacer()
                                Button("移除") {
                                    runtime.identity.removeAuthorizedPeer(thumbprint: peer.certThumbprint)
                                    runtime.hostServer.disconnectPeer(nodeId: peer.nodeId, thumbprint: peer.certThumbprint)
                                    runtime.authorizedPeers = runtime.identity.listAuthorizedPeers()
                                }
                                .buttonStyle(.bordered)
                                Button("直连") {
                                    connectTarget(peer.lastHost, port: BoBoProtocol.defaultTcpPort, name: peer.deviceName, expectedPeer: peer)
                                }
                                .buttonStyle(.borderedProminent)
                                .disabled(busy)
                            }
                            .padding(12)
                            .background(Color(NSColor.controlBackgroundColor))
                            .cornerRadius(12)
                        }
                    }
                }
                .padding(20)
            }
        }
        .frame(minWidth: 880, minHeight: 580)
        .sheet(isPresented: $showPairSheet) {
            VStack(spacing: 14) {
                Text("BoBo 双端配对授权").font(.headline)
                Text("请输入「\(pairTargetName)」上生成的 4 位临时配对码：").font(.subheadline).foregroundColor(.secondary)
                Text(pairThumbprintTrusted
                     ? "✓ 已核验邀请证书指纹：\(BoBoProtocol.formatShortFingerprint(pairTargetThumbprint))"
                     : "⚠ 手工地址未绑定邀请指纹，对方当前指纹：\(BoBoProtocol.formatShortFingerprint(pairTargetThumbprint))")
                    .font(.caption.monospaced())
                    .foregroundColor(pairThumbprintTrusted ? .green : .orange)
                    .multilineTextAlignment(.center)
                if !pairThumbprintTrusted {
                    Toggle("我已与被控端核对上述证书指纹一致", isOn: $pairThumbprintConfirmed)
                        .font(.caption)
                        .disabled(pairing)
                }
                TextField("4 位数字配对码", text: $pairPinInput)
                    .textFieldStyle(.roundedBorder)
                    .frame(width: 180)
                if !pairError.isEmpty {
                    Text(pairError).font(.caption).foregroundColor(.red)
                }
                HStack {
                    Button("取消") { showPairSheet = false }
                        .disabled(pairing)
                    Button(pairing ? "正在配对…" : "配对并连接") { submitPair() }
                        .buttonStyle(.borderedProminent)
                        .disabled(pairing || !validPairPin || (!pairThumbprintTrusted && !pairThumbprintConfirmed))
                }
            }
            .padding(24)
            .frame(width: 400)
            .interactiveDismissDisabled(pairing)
        }
    }

    private func connectTarget(_ raw: String, port: Int, name: String, expectedPeer: BoBoAuthorizedPeer? = nil) {
        guard !busy else { return }
        var input = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        var invitePin = ""
        var inviteFingerprint = ""
        var inviteEndpoints: [(host: String, port: Int)] = []
        if expectedPeer == nil, let invite = BoBoProtocol.parseShareInvite(input) {
            invitePin = invite.pin
            inviteFingerprint = invite.fingerprint
            inviteEndpoints = invite.endpoints.compactMap { BoBoProtocol.parseAddress($0, defaultPort: port) }
            if let first = invite.endpoints.first {
                input = first
            } else if !invite.deviceCode.isEmpty {
                input = invite.deviceCode
            }
        }
        let code = BoBoIdentityStore.normalizeDeviceCode(input)
        let isDeviceCode = inviteEndpoints.isEmpty && code.count == 9 && input.utf8.allSatisfy { (48...57).contains($0) || $0 == 32 || $0 == 45 }
        let savedPeer = expectedPeer ?? (isDeviceCode ? runtime.identity.findPeerByCodeOrHost(code) : nil)
        if let savedPeer, !inviteFingerprint.isEmpty,
           savedPeer.certThumbprint.caseInsensitiveCompare(inviteFingerprint) != .orderedSame {
            statusNotice = "邀请口令中的证书指纹与本地已授权设备不一致，已拒绝连接"
            return
        }
        let pinnedThumbprint = savedPeer?.certThumbprint ?? inviteFingerprint
        let livePeer = runtime.discovery.getPeers().first { peer in
            if let savedPeer { return peer.nodeId == savedPeer.nodeId }
            return isDeviceCode && BoBoIdentityStore.normalizeDeviceCode(peer.deviceCode) == code
        }
        var endpoints: [(host: String, port: Int)] = []
        if !inviteEndpoints.isEmpty {
            endpoints = inviteEndpoints
        } else {
            let resolved = livePeer.map { (host: $0.host, port: $0.port) }
                ?? BoBoProtocol.parseAddress(savedPeer?.lastHost ?? input, defaultPort: port)
            if let resolved, !isDeviceCode || livePeer != nil || savedPeer != nil {
                endpoints = [resolved]
            }
        }
        guard let firstEndpoint = endpoints.first else {
            statusNotice = isDeviceCode ? "未找到该设备码对应的在线设备或已保存地址" : "请输入有效的地址或地址:端口"
            return
        }

        busy = true
        statusNotice = endpoints.count > 1
            ? "正在按顺序探测 \(firstEndpoint.host)（含 \(endpoints.count - 1) 个备用地址）…"
            : "正在探测 \(firstEndpoint.host)…"
        Task {
            defer { busy = false }
            var lastError = "未检测到对方开启 BoBo远程"
            for (idx, endpoint) in endpoints.enumerated() {
                if idx > 0 {
                    statusNotice = "主地址不可达，正在尝试备用地址 \(endpoint.host)…"
                }
                let probe = await BoBoStreamClient.probeHost(host: endpoint.host, port: endpoint.port, identity: runtime.identity)
                if !probe.reachable || !probe.isBoBoHost {
                    if !probe.error.isEmpty { lastError = probe.error }
                    continue
                }
                if !pinnedThumbprint.isEmpty, probe.hostThumbprint.caseInsensitiveCompare(pinnedThumbprint) != .orderedSame {
                    lastError = "远端证书指纹与可信设备或邀请记录不匹配"
                    continue
                }
                if !probe.allowIncoming {
                    statusNotice = "对方已关闭「允许本机被控」"
                    return
                }
                if !probe.authorized {
                    let trusted = BoBoProtocol.isValidHexSha256(pinnedThumbprint)
                    pairTargetHost = endpoint.host
                    pairTargetPort = endpoint.port
                    pairTargetName = probe.hostName.isEmpty ? (name.isEmpty ? endpoint.host : name) : probe.hostName
                    pairTargetThumbprint = trusted ? pinnedThumbprint : probe.hostThumbprint
                    pairThumbprintTrusted = trusted
                    pairThumbprintConfirmed = trusted
                    pairPinInput = invitePin
                    pairError = ""
                    statusNotice = ""
                    showPairSheet = true
                } else {
                    statusNotice = ""
                    onLaunchStream(endpoint.host, endpoint.port, probe.hostName.isEmpty ? name : probe.hostName,
                                   autoPrivacy, probe.hostThumbprint)
                }
                return
            }
            statusNotice = lastError
        }
    }

    private var validPairPin: Bool {
        pairPinInput.utf8.count == 4 && pairPinInput.utf8.allSatisfy { (48...57).contains($0) }
    }

    private func submitPair() {
        guard validPairPin, !pairing else { return }
        pairing = true
        pairError = ""
        Task {
            let result = await BoBoStreamClient.pairWithPin(host: pairTargetHost, port: pairTargetPort, pin: pairPinInput,
                                                           identity: runtime.identity, expectedHostThumbprint: pairTargetThumbprint)
            pairing = false
            if result.ok {
                showPairSheet = false
                onLaunchStream(pairTargetHost, pairTargetPort, result.hostName.isEmpty ? pairTargetName : result.hostName,
                               autoPrivacy, pairTargetThumbprint)
            } else {
                pairError = result.error.isEmpty ? "配对失败" : result.error
            }
        }
    }

    private func platformSymbol(_ platform: String) -> String {
        switch platform.lowercased() {
        case BoBoProtocol.platformMacOS: return "laptopcomputer"
        case BoBoProtocol.platformAndroid: return "smartphone"
        case BoBoProtocol.platformIOS: return "iphone"
        default: return "desktopcomputer"
        }
    }
}
