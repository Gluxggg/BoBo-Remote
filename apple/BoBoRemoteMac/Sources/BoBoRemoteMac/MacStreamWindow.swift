import AppKit
import AVFoundation
import BoBoAppleCore
import CoreMedia
import SwiftUI

private struct MacStreamQuality {
    var width = 2560
    var height = 1440
    var fps = 60
    var bitrateKbps = 18_000
}

@MainActor
public final class MacStreamSessionModel: ObservableObject, BoBoStreamClientDelegate {
    public let hostName: String
    public let displayLayer = AVSampleBufferDisplayLayer()

    private let identity: BoBoIdentityStore
    private let host: String
    private let port: Int
    private let autoPrivacy: Bool
    private let expectedHostThumbprint: String
    private let client: BoBoStreamClient
    private let media = MacStreamMedia()
    private var quality = MacStreamQuality()
    private var requestedQuality: MacStreamQuality?
    private var reconfigureTimeout: Task<Void, Never>?
    private var reconnectTask: Task<Void, Never>?
    private var reconnectAttemptContinuation: CheckedContinuation<(started: Bool, code: String, message: String, allowAutoReconnect: Bool), Never>?
    private var lastKeyframeRequest: TimeInterval = -.infinity
    private var hasEverConnected = false
    private var finished = false

    @Published public private(set) var connected = false
    @Published public private(set) var reconnecting = false
    @Published public private(set) var canRetry = false
    @Published public private(set) var statusMessage: String?
    @Published public private(set) var fileSending = false
    @Published public private(set) var fileTransferNotice: String?
    @Published public private(set) var rttMs: Double = 0
    @Published public private(set) var remotePlatform = BoBoProtocol.platformWindows
    @Published public private(set) var viewOnly = false
    @Published public private(set) var hostCursorComposited = false
    @Published public private(set) var videoSize = CGSize.zero
    @Published public private(set) var privacyActive = false
    @Published public private(set) var superDisplayActive = false
    @Published public private(set) var muted = false
    @Published public private(set) var monitors: [BoBoMonitorDescriptor] = []
    @Published public private(set) var activeMonitorIndex = 0
    @Published public private(set) var receivedFPS = 0
    @Published public private(set) var reconfiguring = false
    @Published public private(set) var reconfigureNotice: String?
    @Published public private(set) var closedReason: String?
    @Published public var scale = MacVideoScale.fit
    @Published public var mapCommandToControl = true

    var inputEnabled: Bool { connected && !viewOnly && !reconfiguring && videoSize != .zero }
    var supportsPrivacy: Bool { connected && !viewOnly && (remotePlatform == BoBoProtocol.platformWindows || remotePlatform == BoBoProtocol.platformMacOS) }
    var supportsSuperDisplay: Bool { connected && !viewOnly && remotePlatform == BoBoProtocol.platformWindows }

    public init(identity: BoBoIdentityStore, host: String, port: Int, hostName: String, autoPrivacy: Bool,
                expectedHostThumbprint: String) {
        self.identity = identity
        self.host = host
        self.port = port
        self.hostName = hostName
        self.autoPrivacy = autoPrivacy
        self.expectedHostThumbprint = expectedHostThumbprint
        client = BoBoStreamClient(identity: identity)
        statusMessage = "正在建立加密连接…"
        startStreamAttempt(isReconnect: false)
    }

    private func startStreamAttempt(isReconnect: Bool) {
        var options = BoBoStreamOptions(host: host, port: port)
        options.monitorIndex = activeMonitorIndex
        options.width = quality.width
        options.height = quality.height
        options.fps = quality.fps
        options.bitrateKbps = quality.bitrateKbps
        options.requestPrivacy = isReconnect ? privacyActive : autoPrivacy
        options.superDisplay = isReconnect ? superDisplayActive : true
        options.expectedHostThumbprint = expectedHostThumbprint
        if let screen = NSScreen.main {
            options.clientWidth = Int(screen.frame.width * screen.backingScaleFactor)
            options.clientHeight = Int(screen.frame.height * screen.backingScaleFactor)
        }
        client.connectAndStartStream(options: options, delegate: self)
    }

    func sendInput(_ packet: BoBoInputPacket) {
        if connected && (inputEnabled || packet.kind == BoBoProtocol.inputKindReleaseAll) { client.sendInput(packet) }
    }

    func sendMobileNav(_ action: Int16) { sendInput(BoBoProtocol.buildMobileNav(action)) }
    func sendKeyCombo(_ vks: [UInt8]) { if inputEnabled { client.sendKeyCombo(vks) } }

    func toggleMute() {
        muted.toggle()
        media.audioPlayer.muted = muted
    }

    func setPrivacy(_ enable: Bool) {
        if supportsPrivacy { client.sendSetPrivacy(enable) }
    }

    func setSuperDisplay(_ enable: Bool) {
        guard supportsSuperDisplay else { return }
        let screen = NSScreen.main
        let w = Int((screen?.frame.width ?? 1920) * (screen?.backingScaleFactor ?? 1))
        let h = Int((screen?.frame.height ?? 1080) * (screen?.backingScaleFactor ?? 1))
        client.sendSetSuperDisplay(enable: enable, clientWidth: w, clientHeight: h)
    }

    func switchMonitor(_ index: Int) {
        guard index != activeMonitorIndex else { return }
        reconfigure(monitorIndex: index, quality: quality)
    }

    func switchQuality(width: Int, height: Int, fps: Int, bitrateKbps: Int) {
        reconfigure(monitorIndex: activeMonitorIndex,
                    quality: MacStreamQuality(width: width, height: height, fps: fps, bitrateKbps: bitrateKbps))
    }

    private func reconfigure(monitorIndex: Int, quality: MacStreamQuality) {
        guard connected, !reconfiguring else { return }
        client.sendInput(BoBoProtocol.buildReleaseAll())
        requestedQuality = quality
        reconfiguring = true
        reconfigureNotice = nil
        client.sendReconfigure(monitorIndex: monitorIndex, width: quality.width, height: quality.height,
                               fps: quality.fps, bitrateKbps: quality.bitrateKbps)
        reconfigureTimeout = Task { [weak self] in
            do { try await Task.sleep(nanoseconds: 5_000_000_000) } catch { return }
            guard let self else { return }
            self.requestedQuality = nil
            self.reconfiguring = false
            self.reconfigureNotice = "远端未确认显示设置"
        }
    }

    func syncClipboardToRemote() {
        guard inputEnabled, let text = NSPasteboard.general.string(forType: .string), !text.isEmpty else { return }
        client.sendClipboardText(text, injectUnicode: true)
    }

    func lockHost() { if inputEnabled { client.sendLockWorkstation() } }

    func sendFileWithPanel() {
        guard !fileSending, connected, !finished else { return }
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.title = "选择要发送到 \(hostName) 的文件"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        fileSending = true
        let fileName = url.lastPathComponent
        fileTransferNotice = "正在发送「\(fileName)」…"
        let targetHost = host
        let targetPort = port
        let idStore = identity
        Task { [weak self] in
            let result = await BoBoStreamClient.sendFile(
                host: targetHost,
                port: targetPort,
                fileURL: url,
                identity: idStore
            )
            await MainActor.run {
                guard let self else { return }
                self.fileSending = false
                self.fileTransferNotice = result.ok
                    ? "文件「\(fileName)」已通过 SHA-256 校验送达对方"
                    : "文件发送失败：\(result.info)"
            }
        }
    }

    func retryReconnect() {
        guard !finished else { return }
        beginAutoReconnect(reason: "正在重新建立加密连接…", forceRestart: true)
    }

    func disconnect() { endSession(reason: nil, sendRelease: true) }

    private func resolveReconnectAttempt(started: Bool, code: String, message: String, allowAutoReconnect: Bool) -> Bool {
        guard let cont = reconnectAttemptContinuation else { return false }
        reconnectAttemptContinuation = nil
        cont.resume(returning: (started, code, message, allowAutoReconnect))
        return true
    }

    private func cancelReconnectLoop() {
        _ = resolveReconnectAttempt(started: false, code: "CANCELED", message: "", allowAutoReconnect: false)
        reconnectTask?.cancel()
        reconnectTask = nil
        reconnecting = false
    }

    private func beginAutoReconnect(reason: String, forceRestart: Bool = false) {
        guard !finished else { return }
        if reconnecting && !forceRestart { return }
        cancelReconnectLoop()
        reconnecting = true
        canRetry = false
        connected = false
        media.resetVideo()
        displayLayer.flushAndRemoveImage()
        videoSize = .zero
        statusMessage = "网络波动，正在自动重连（已保留画质与输入设置）…"

        reconnectTask = Task { [weak self] in
            guard let self else { return }
            let backoffsSec: [Double] = [1, 2, 3, 5, 5, 8, 10, 12]
            let totalBudgetSec = 45.0
            let startUptime = ProcessInfo.processInfo.systemUptime
            var lastErr = reason.isEmpty ? "网络波动导致连接中断" : reason

            for (round, delaySec) in backoffsSec.enumerated() {
                if Task.isCancelled || self.finished { return }
                let elapsed = ProcessInfo.processInfo.systemUptime - startUptime
                if elapsed >= totalBudgetSec { break }

                if round > 0 {
                    let remain = max(0.0, totalBudgetSec - elapsed)
                    let waitSec = min(delaySec, remain)
                    if waitSec > 0.05 {
                        self.statusMessage = "\(lastErr)\n将在 \(max(1, Int(waitSec.rounded()))) 秒后进行第 \(round + 1)/\(backoffsSec.count) 次重连（已保留画质与输入设置）…"
                        do { try await Task.sleep(nanoseconds: UInt64(waitSec * 1_000_000_000)) } catch { return }
                        if Task.isCancelled || self.finished { return }
                    }
                }

                self.connected = false
                self.media.resetVideo()
                self.displayLayer.flushAndRemoveImage()
                self.videoSize = .zero
                self.statusMessage = "正在自动重连 \(self.hostName)（第 \(round + 1)/\(backoffsSec.count) 轮 · 已锁定设备身份）…"
                self.client.disconnect()

                let outcome = await withCheckedContinuation { (cont: CheckedContinuation<(started: Bool, code: String, message: String, allowAutoReconnect: Bool), Never>) in
                    self.reconnectAttemptContinuation = cont
                    self.startStreamAttempt(isReconnect: true)
                    Task { [weak self] in
                        do { try await Task.sleep(nanoseconds: 10_000_000_000) } catch { return }
                        await MainActor.run {
                            _ = self?.resolveReconnectAttempt(started: false, code: "TIMEOUT", message: "连接超时", allowAutoReconnect: true)
                        }
                    }
                }
                if Task.isCancelled || self.finished { return }

                if outcome.started {
                    self.statusMessage = "控制已连通，等待真实桌面首帧上屏…"
                    let waitStart = ProcessInfo.processInfo.systemUptime
                    let frameBudget = min(5.5, max(1.5, totalBudgetSec - (waitStart - startUptime)))
                    var idrNudged = false
                    var frameShown = false
                    while !Task.isCancelled && !self.finished {
                        if self.connected && self.videoSize != .zero {
                            frameShown = true
                            break
                        }
                        if !self.client.lastDisconnectAllowsAutoReconnect {
                            self.endSession(reason: "对方已主动结束远控会话，已停止自动重连。", sendRelease: false)
                            return
                        }
                        let waited = ProcessInfo.processInfo.systemUptime - waitStart
                        if waited >= frameBudget || (!self.client.isConnected && waited >= 0.3) { break }
                        if !idrNudged && waited >= 1.8 && self.client.isConnected {
                            idrNudged = true
                            self.requestKeyframe()
                        }
                        do { try await Task.sleep(nanoseconds: 120_000_000) } catch { return }
                    }
                    if frameShown {
                        self.reconnecting = false
                        self.canRetry = false
                        self.statusMessage = nil
                        self.reconnectTask = nil
                        return
                    }
                    lastErr = "控制已连通但首帧上屏超时"
                    self.client.disconnect()
                    continue
                }

                if !outcome.message.isEmpty { lastErr = outcome.message }
                if !outcome.allowAutoReconnect || !BoBoStreamClient.isRetriableReconnectError(code: outcome.code, message: outcome.message) {
                    self.endSession(reason: lastErr, sendRelease: false)
                    return
                }
                self.client.disconnect()
            }

            if !Task.isCancelled && !self.finished {
                self.client.disconnect()
                self.reconnecting = false
                self.canRetry = true
                self.statusMessage = "已保留画质与输入设置并尝试多轮自动重连，仍未能恢复真实画面：\n\(lastErr)"
                self.reconnectTask = nil
            }
        }
    }

    private func endSession(reason: String?, sendRelease: Bool) {
        guard !finished else { return }
        if sendRelease && connected { client.sendInput(BoBoProtocol.buildReleaseAll()) }
        finished = true
        cancelReconnectLoop()
        canRetry = false
        reconfigureTimeout?.cancel()
        if client.isSessionOnly && !client.connectedHostNodeId.isEmpty {
            identity.revokeSessionPeer(nodeId: client.connectedHostNodeId)
        }
        client.disconnect()
        media.finish()
        displayLayer.flushAndRemoveImage()
        videoSize = .zero
        connected = false
        closedReason = reason
        statusMessage = reason
    }

    private func requestKeyframe() {
        let now = ProcessInfo.processInfo.systemUptime
        guard connected, now - lastKeyframeRequest >= 0.5 else { return }
        lastKeyframeRequest = now
        client.sendRequestKeyframe()
    }

    private func recoverVideo() {
        media.resetVideo()
        displayLayer.flushAndRemoveImage()
        videoSize = .zero
        requestKeyframe()
    }

    nonisolated public func streamClientDidStart(monitors: [BoBoMonitorDescriptor], width: Int, height: Int, fps: Int,
                                                remotePlatform: String, hostControlMode: String) {
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.finished else { return }
            let wasFirstStart = !self.hasEverConnected
            self.hasEverConnected = true
            self.monitors = monitors
            self.remotePlatform = remotePlatform
            self.viewOnly = hostControlMode == BoBoProtocol.controlModeViewOnly
            if wasFirstStart {
                self.mapCommandToControl = remotePlatform != BoBoProtocol.platformMacOS
            }
            self.receivedFPS = fps
            self.connected = true
            self.requestKeyframe()
            _ = self.resolveReconnectAttempt(started: true, code: "OK", message: "", allowAutoReconnect: true)
        }
    }

    nonisolated public func streamClientDidReceiveVideo(_ payload: BoBoVideoPayload, timestampMs: UInt32) {
        guard let frame = media.convert(payload, timestampMs: timestampMs) else { return }
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.finished else { return }
            switch self.media.consume(frame) {
            case .discard:
                return
            case .recover:
                self.recoverVideo()
            case .display:
                guard self.displayLayer.status != .failed, !self.displayLayer.requiresFlushToResumeDecoding,
                      self.displayLayer.isReadyForMoreMediaData else {
                    self.recoverVideo()
                    return
                }
                self.displayLayer.enqueue(frame.sample)
                let dimensions = CMSampleBufferGetFormatDescription(frame.sample).map {
                    CMVideoFormatDescriptionGetPresentationDimensions($0, usePixelAspectRatio: true, useCleanAperture: true)
                } ?? frame.size
                if dimensions.width > 0, dimensions.height > 0, dimensions != self.videoSize {
                    self.videoSize = dimensions
                }
            }
        }
    }

    nonisolated public func streamClientDidReceiveAudio(_ payload: BoBoAudioPayload) { media.play(payload) }

    nonisolated public func streamClientDidUpdateRtt(_ rttMs: Double) {
        DispatchQueue.main.async { [weak self] in self?.rttMs = rttMs }
    }

    nonisolated public func streamClientDidUpdatePrivacy(active: Bool) {
        DispatchQueue.main.async { [weak self] in self?.privacyActive = active }
    }

    nonisolated public func streamClientDidUpdateCursorMode(hostCursorComposited: Bool) {
        DispatchQueue.main.async { [weak self] in self?.hostCursorComposited = hostCursorComposited }
    }

    nonisolated public func streamClientDidUpdateSuperDisplay(active: Bool, nativeMatch: Bool, width: Int, height: Int) {
        DispatchQueue.main.async { [weak self] in self?.superDisplayActive = active }
    }

    nonisolated public func streamClientDidReconfigureResult(
        ok: Bool,
        monitorIndex: Int,
        width: Int,
        height: Int,
        fps: Int,
        bitrateKbps: Int,
        message: String?
    ) {
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.finished else { return }
            self.reconfigureTimeout?.cancel()
            self.reconfigureTimeout = nil
            self.reconfiguring = false
            guard ok else {
                self.requestedQuality = nil
                self.reconfigureNotice = (message?.isEmpty == false) ? message : "画质或屏幕切换失败，已保持当前参数"
                return
            }
            let monChanged = monitorIndex != self.activeMonitorIndex
            let curW = Int(self.videoSize.width.rounded())
            let curH = Int(self.videoSize.height.rounded())
            let sizeChanged = width > 0 && height > 0 && curW > 0 && curH > 0 && (width != curW || height != curH)
            let latestMonitors = self.client.remoteMonitors
            if !latestMonitors.isEmpty { self.monitors = latestMonitors }
            self.activeMonitorIndex = monitorIndex
            if fps > 0 { self.receivedFPS = fps }
            let base = self.requestedQuality ?? self.quality
            self.quality = MacStreamQuality(
                width: width > 0 ? width : base.width,
                height: height > 0 ? height : base.height,
                fps: fps > 0 ? fps : base.fps,
                bitrateKbps: bitrateKbps > 0 ? bitrateKbps : base.bitrateKbps
            )
            self.requestedQuality = nil
            self.reconfigureNotice = message
            if monChanged || sizeChanged {
                self.recoverVideo()
            }
        }
    }

    nonisolated public func streamClientDidFail(code: String, message: String) {
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.finished else { return }
            let retriable = BoBoStreamClient.isRetriableReconnectError(code: code, message: message)
            if self.resolveReconnectAttempt(started: false, code: code, message: message, allowAutoReconnect: retriable) {
                return
            }
            if self.hasEverConnected && retriable {
                self.beginAutoReconnect(reason: message)
            } else {
                self.endSession(reason: message, sendRelease: false)
            }
        }
    }

    nonisolated public func streamClientDidDisconnect(reason: String) {
        let allow = client.lastDisconnectAllowsAutoReconnect
        streamClientDidDisconnect(reason: reason, allowAutoReconnect: allow)
    }

    nonisolated public func streamClientDidDisconnect(reason: String, allowAutoReconnect: Bool) {
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.finished else { return }
            let code = self.client.lastDisconnectCode
            let canRetryNow = allowAutoReconnect && BoBoStreamClient.isRetriableReconnectError(code: code, message: reason)
            if self.resolveReconnectAttempt(started: false, code: code, message: reason, allowAutoReconnect: canRetryNow) {
                return
            }
            if !canRetryNow {
                self.endSession(reason: reason, sendRelease: false)
            } else if !self.reconnecting {
                self.beginAutoReconnect(reason: reason)
            }
        }
    }
}

private final class MacStreamMedia: @unchecked Sendable {
    struct Frame: @unchecked Sendable {
        let sample: CMSampleBuffer
        let size: CGSize
        let generation: UInt
    }

    enum Disposition { case discard, recover, display }

    let audioPlayer = BoBoAudioPlayer()
    private let converter = H264AnnexBToSampleBufferConverter()
    private let lock = NSLock()
    private var generation: UInt = 0
    private var pendingFrames = 0
    private var framesDropped = false
    private var finished = false

    func convert(_ payload: BoBoVideoPayload, timestampMs: UInt32) -> Frame? {
        lock.withLock {
            guard !finished, !framesDropped else { return nil }
            guard pendingFrames < 3 else { framesDropped = true; return nil }
            guard let sample = converter.convert(annexB: payload.h264Data, timestampMs: timestampMs,
                                                 isKeyframeHint: payload.isKeyframe) else { return nil }
            pendingFrames += 1
            return Frame(sample: sample, size: CGSize(width: payload.width, height: payload.height), generation: generation)
        }
    }

    func consume(_ frame: Frame) -> Disposition {
        lock.withLock {
            guard !finished, generation == frame.generation else { return .discard }
            pendingFrames -= 1
            return framesDropped ? .recover : .display
        }
    }

    func play(_ payload: BoBoAudioPayload) {
        lock.withLock {
            guard !finished else { return }
            audioPlayer.playAdpcm(sampleRate: payload.sampleRate, channels: payload.channels,
                                  sampleCount: payload.sampleCount, adpcmData: payload.adpcmData)
        }
    }

    func resetVideo() { lock.withLock { resetVideoLocked() } }

    func finish() {
        lock.withLock {
            finished = true
            resetVideoLocked()
        }
        audioPlayer.stop()
    }

    private func resetVideoLocked() {
        generation &+= 1
        pendingFrames = 0
        framesDropped = false
        converter.reset()
    }
}

@MainActor
public struct MacStreamView: View {
    @ObservedObject var model: MacStreamSessionModel
    let onClose: () -> Void
    @State private var showControls = false

    public var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 10) {
                Text("BoBo远程 · \(model.hostName)").font(.system(size: 13, weight: .bold))
                if model.rttMs > 0 {
                    Text("\(Int(model.rttMs.rounded())) ms").font(.caption.monospacedDigit()).foregroundStyle(.secondary)
                }
                if model.viewOnly { Text("仅查看模式").font(.caption).foregroundStyle(.secondary) }
                Spacer()
                Button(action: model.toggleMute) {
                    Image(systemName: model.muted ? "speaker.slash.fill" : "speaker.wave.2.fill")
                }
                .help(model.muted ? "恢复播放声音" : "静音本机播放")
                Button("控制中心") { showControls.toggle() }
                    .popover(isPresented: $showControls, arrowEdge: .bottom) { controlCenter }
                Button("退出远控", action: close)
                    .help("退出远控（⌃⌥⇧Esc）")
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 7)
            .background(Color(NSColor.windowBackgroundColor))

            if model.remotePlatform == BoBoProtocol.platformAndroid && !model.viewOnly {
                HStack(spacing: 8) {
                    Button("返回") { model.sendMobileNav(BoBoProtocol.mobileNavBack) }
                    Button("主页") { model.sendMobileNav(BoBoProtocol.mobileNavHome) }
                    Button("多任务") { model.sendMobileNav(BoBoProtocol.mobileNavRecents) }
                    Button("通知栏") { model.sendMobileNav(BoBoProtocol.mobileNavNotifications) }
                    Button("音量+") { model.sendMobileNav(BoBoProtocol.mobileNavVolumeUp) }
                    Button("音量-") { model.sendMobileNav(BoBoProtocol.mobileNavVolumeDown) }
                    Button("锁屏") { model.sendMobileNav(BoBoProtocol.mobileNavLock) }
                    Spacer()
                }
                .disabled(!model.inputEnabled)
                .padding(.horizontal, 12).padding(.vertical, 5)
            }

            ZStack {
                MacRemoteVideoView(displayLayer: model.displayLayer, videoSize: model.videoSize, scale: model.scale,
                                   inputEnabled: model.inputEnabled, hostCursorComposited: model.hostCursorComposited,
                                   mapCommandToControl: model.mapCommandToControl, onInput: model.sendInput, onClose: close)
                if !model.connected || model.videoSize == .zero {
                    VStack(spacing: 12) {
                        if model.closedReason == nil && !model.canRetry { ProgressView() }
                        Text(model.closedReason ?? model.statusMessage ?? (model.connected ? "正在等待远端画面…" : "正在建立加密连接…"))
                            .font(.headline)
                            .foregroundStyle(.white)
                            .multilineTextAlignment(.center)
                        HStack(spacing: 10) {
                            if model.canRetry {
                                Button("立即重试") { model.retryReconnect() }
                                    .buttonStyle(.borderedProminent)
                            }
                            if model.closedReason != nil || model.canRetry {
                                Button("返回主界面", action: close)
                            }
                        }
                    }
                    .padding(24)
                    .background(.black.opacity(0.78), in: RoundedRectangle(cornerRadius: 12))
                }
            }
        }
        .buttonStyle(.bordered)
        .frame(minWidth: 960, minHeight: 600)
        .onDisappear { model.disconnect() }
    }

    private func close() {
        model.disconnect()
        onClose()
    }

    private var controlCenter: some View {
        VStack(alignment: .leading, spacing: 10) {
            Picker("窗口缩放", selection: $model.scale) {
                Text("等比适配").tag(MacVideoScale.fit)
                Text("铺满窗口").tag(MacVideoScale.fill)
                Text("实际大小 1:1").tag(MacVideoScale.actualSize)
            }
            if model.supportsSuperDisplay {
                Toggle("远端超级屏", isOn: Binding(get: { model.superDisplayActive }, set: model.setSuperDisplay))
            }
            if model.supportsPrivacy {
                Toggle("远端防窥屏", isOn: Binding(get: { model.privacyActive }, set: model.setPrivacy))
            }
            if model.connected && !model.viewOnly {
                Toggle("交换 ⌘ 与 Ctrl", isOn: $model.mapCommandToControl)
            }
            if model.monitors.count > 1 {
                Picker("远端显示器", selection: Binding(get: { model.activeMonitorIndex }, set: model.switchMonitor)) {
                    ForEach(model.monitors) { monitor in Text(monitor.name).tag(monitor.index) }
                }
                .disabled(!model.connected || model.reconfiguring)
            }
            if model.connected {
                Divider()
                if model.videoSize != .zero {
                    Text("\(Int(model.videoSize.width)) × \(Int(model.videoSize.height)) · \(model.receivedFPS) fps")
                        .font(.caption).foregroundStyle(.secondary)
                }
                if !model.viewOnly {
                    HStack {
                        Button("720p") { model.switchQuality(width: 1280, height: 720, fps: 30, bitrateKbps: 5000) }
                        Button("1080p") { model.switchQuality(width: 1920, height: 1080, fps: 60, bitrateKbps: 14_000) }
                        Button("1440p") { model.switchQuality(width: 2560, height: 1440, fps: 60, bitrateKbps: 24_000) }
                    }
                    .disabled(model.reconfiguring)
                }
                if let notice = model.reconfigureNotice { Text(notice).font(.caption).foregroundStyle(.secondary) }
            }
            if model.connected {
                Divider()
                HStack {
                    Button(model.fileSending ? "正在发送…" : "发送文件", action: model.sendFileWithPanel)
                        .disabled(model.fileSending)
                    if !model.viewOnly {
                        Button("同步剪贴板", action: model.syncClipboardToRemote)
                            .disabled(!model.inputEnabled)
                        if model.remotePlatform == BoBoProtocol.platformWindows || model.remotePlatform == BoBoProtocol.platformMacOS {
                            Button("锁定远端", action: model.lockHost)
                                .disabled(!model.inputEnabled)
                        }
                        if model.remotePlatform == BoBoProtocol.platformWindows {
                            Button("Ctrl+Alt+Del") { model.sendKeyCombo([0x11, 0x12, 0x2E]) }
                                .disabled(!model.inputEnabled)
                        }
                    }
                }
                if let fileNotice = model.fileTransferNotice {
                    Text(fileNotice).font(.caption).foregroundStyle(.secondary)
                }
            }
        }
        .padding(16)
        .frame(width: 320)
    }
}
