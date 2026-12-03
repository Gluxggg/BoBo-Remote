import AVFoundation
import BoBoAppleCore
import SwiftUI
import UIKit

@MainActor
public final class iOSStreamSessionModel: ObservableObject, BoBoStreamClientDelegate {
    private struct Quality {
        let width: Int
        let height: Int
        let fps: Int
        let bitrateKbps: Int
    }

    public let host: String
    public let port: Int
    public let hostName: String
    public let displayLayer = AVSampleBufferDisplayLayer()

    private let identity: BoBoIdentityStore
    private let client: BoBoStreamClient
    private let requestPrivacy: Bool
    private let expectedHostThumbprint: String
    private let converter = H264AnnexBToSampleBufferConverter()
    private let videoDelivery = VideoDelivery()
    private let audio = StreamAudio()
    private var started = false
    private var hasEverConnected = false
    private var finished = false
    private var suspended = false
    private var clientSize = CGSize.zero
    private var lastPayloadSize: CGSize?
    private var lastKeyframeRequest: UInt64?
    private var quality = Quality(width: 1920, height: 1080, fps: 60, bitrateKbps: 12000)
    private var pendingQuality: Quality?
    private var reconfigureTimeout: Task<Void, Never>?
    private var reconnectTask: Task<Void, Never>?
    private var reconnectAttemptContinuation: CheckedContinuation<(started: Bool, code: String, message: String, allowAutoReconnect: Bool), Never>?

    @Published public private(set) var connected = false
    @Published public private(set) var reconnecting = false
    @Published public private(set) var canRetry = false
    @Published public private(set) var statusMessage: String?
    @Published public private(set) var fileSending = false
    @Published public private(set) var fileTransferNotice: String?
    @Published public private(set) var videoSize = CGSize.zero
    @Published public private(set) var rttMs: Double = 0
    @Published public private(set) var remotePlatform = BoBoProtocol.platformWindows
    @Published public private(set) var viewOnly = false
    @Published public var touchpadMode = true
    @Published public private(set) var superDisplay = false
    @Published public private(set) var privacyActive = false
    @Published public private(set) var muted = false
    @Published public private(set) var closedReason: String?
    @Published public private(set) var monitors: [BoBoMonitorDescriptor] = []
    @Published public private(set) var monitorIndex = 0
    @Published public private(set) var negotiatedFps = 0
    @Published public private(set) var configurationPending = false
    @Published public private(set) var configurationNotice: String?

    public init(identity: BoBoIdentityStore, host: String, port: Int, hostName: String, autoPrivacy: Bool, expectedHostThumbprint: String) {
        self.identity = identity
        self.host = host
        self.port = port
        self.hostName = hostName
        self.client = BoBoStreamClient(identity: identity)
        self.requestPrivacy = autoPrivacy
        self.expectedHostThumbprint = expectedHostThumbprint
    }

    func start(viewSize: CGSize, scale: CGFloat) {
        updateViewport(size: viewSize, scale: scale)
        guard !started, !finished else { return }
        started = true
        statusMessage = "正在建立加密连接..."
        startStreamAttempt(isReconnect: false)
    }

    private func startStreamAttempt(isReconnect: Bool) {
        var options = BoBoStreamOptions(host: host, port: port)
        options.expectedHostThumbprint = expectedHostThumbprint
        options.monitorIndex = monitorIndex
        options.width = quality.width
        options.height = quality.height
        options.fps = quality.fps
        options.bitrateKbps = quality.bitrateKbps
        options.requestPrivacy = isReconnect ? privacyActive : requestPrivacy
        options.superDisplay = isReconnect ? superDisplay : true
        options.clientWidth = Int(clientSize.width)
        options.clientHeight = Int(clientSize.height)
        client.connectAndStartStream(options: options, delegate: self)
    }

    func updateViewport(size: CGSize, scale: CGFloat) {
        clientSize = CGSize(width: (size.width * scale).rounded(), height: (size.height * scale).rounded())
    }

    func updateScenePhase(_ phase: ScenePhase) {
        guard !finished else { return }
        if phase == .background, !suspended {
            suspended = true
            if connected, !viewOnly { client.sendInput(BoBoProtocol.buildReleaseAll()) }
            audio.setActive(false)
            resetRendering(removeImage: true)
        } else if phase == .active, suspended {
            suspended = false
            if connected {
                audio.setActive(true)
                requestKeyframe(force: true)
            } else if hasEverConnected && !reconnecting {
                beginAutoReconnect(reason: "应用返回前台，正在恢复连接…", forceRestart: true)
            }
        }
    }

    public func sendInput(_ packet: BoBoInputPacket) {
        guard connected, !viewOnly, !suspended, !configurationPending else { return }
        client.sendInput(packet)
    }

    public func sendKeyCombo(_ keys: [UInt8]) {
        guard connected, !viewOnly else { return }
        client.sendKeyCombo(keys)
    }

    public func sendText(_ text: String) {
        guard connected, !viewOnly else { return }
        client.sendClipboardText(text, injectUnicode: true)
    }

    public func sendMobileNav(_ action: Int16) { sendInput(BoBoProtocol.buildMobileNav(action)) }

    public func toggleMute() {
        muted.toggle()
        audio.player.muted = muted
    }

    public func togglePrivacy() {
        guard connected, !viewOnly else { return }
        client.sendSetPrivacy(!privacyActive)
    }

    public func toggleSuperDisplay() {
        guard connected, !viewOnly else { return }
        client.sendSetSuperDisplay(enable: !superDisplay, clientWidth: Int(clientSize.width), clientHeight: Int(clientSize.height))
    }

    public func switchQuality(width: Int, height: Int, fps: Int, bitrateKbps: Int) {
        reconfigure(monitorIndex: monitorIndex, quality: Quality(width: width, height: height, fps: fps, bitrateKbps: bitrateKbps))
    }

    func selectMonitor(_ index: Int) {
        guard index != monitorIndex, monitors.contains(where: { $0.index == index }) else { return }
        reconfigure(monitorIndex: index, quality: quality)
    }

    private func reconfigure(monitorIndex: Int, quality: Quality) {
        guard connected, remotePlatform != BoBoProtocol.platformIOS, !configurationPending else { return }
        configurationPending = true
        configurationNotice = nil
        pendingQuality = quality
        if !viewOnly { client.sendInput(BoBoProtocol.buildReleaseAll()) }
        client.sendReconfigure(
            monitorIndex: monitorIndex, width: quality.width, height: quality.height,
            fps: quality.fps, bitrateKbps: quality.bitrateKbps
        )
        reconfigureTimeout = Task { [weak self] in
            do { try await Task.sleep(nanoseconds: 5_000_000_000) } catch { return }
            guard let self else { return }
            self.pendingQuality = nil
            self.configurationPending = false
            self.configurationNotice = "远端未确认画面切换"
        }
    }

    public func syncClipboardToRemote() {
        if let text = UIPasteboard.general.string { sendText(text) }
    }

    public func lockHost() {
        guard connected, !viewOnly else { return }
        client.sendLockWorkstation()
    }

    public func sendFile(url: URL) {
        guard !fileSending, connected, !finished else { return }
        fileSending = true
        let fileName = url.lastPathComponent
        fileTransferNotice = "正在发送「\(fileName)」…"
        let targetHost = host
        let targetPort = port
        let idStore = identity
        Task { [weak self] in
            let accessed = url.startAccessingSecurityScopedResource()
            defer { if accessed { url.stopAccessingSecurityScopedResource() } }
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

    public func retryReconnect() {
        guard !finished else { return }
        beginAutoReconnect(reason: "正在重新建立加密连接…", forceRestart: true)
    }

    public func disconnect() { finish(reason: nil) }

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
        audio.setActive(false)
        resetRendering(removeImage: true)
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
                self.resetRendering(removeImage: true)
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
                            self.finish(reason: "对方已主动结束远控会话，已停止自动重连。")
                            return
                        }
                        let waited = ProcessInfo.processInfo.systemUptime - waitStart
                        if waited >= frameBudget || (!self.client.isConnected && waited >= 0.3) { break }
                        if !idrNudged && waited >= 1.8 && self.client.isConnected {
                            idrNudged = true
                            self.requestKeyframe(force: true)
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
                    self.finish(reason: lastErr)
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

    private func finish(reason: String?) {
        guard !finished else { return }
        finished = true
        cancelReconnectLoop()
        canRetry = false
        closedReason = reason
        statusMessage = reason
        connected = false
        reconfigureTimeout?.cancel()
        reconfigureTimeout = nil
        configurationPending = false
        pendingQuality = nil
        if client.isSessionOnly && !client.connectedHostNodeId.isEmpty {
            identity.revokeSessionPeer(nodeId: client.connectedHostNodeId)
        }
        client.disconnect()
        audio.setActive(false)
        resetRendering(removeImage: true)
    }

    private func resetRendering(removeImage: Bool) {
        converter.reset()
        if removeImage {
            displayLayer.flushAndRemoveImage()
            videoSize = .zero
            lastPayloadSize = nil
        } else {
            displayLayer.flush()
        }
    }

    private func requestKeyframe(force: Bool = false) {
        guard connected, !suspended else { return }
        let now = DispatchTime.now().uptimeNanoseconds
        if !force, let lastKeyframeRequest, now - lastKeyframeRequest < 500_000_000 { return }
        lastKeyframeRequest = now
        client.sendRequestKeyframe()
    }

    private func displayVideo(_ payload: BoBoVideoPayload, timestampMs: UInt32, followsDrop: Bool) {
        guard connected, !finished, !suspended else { return }
        let size = CGSize(width: CGFloat(payload.width), height: CGFloat(payload.height))
        let sizeChanged = lastPayloadSize.map { $0 != size } ?? false
        if sizeChanged || displayLayer.status == .failed || displayLayer.requiresFlushToResumeDecoding {
            resetRendering(removeImage: true)
        } else if followsDrop {
            resetRendering(removeImage: false)
        }
        lastPayloadSize = size
        guard displayLayer.isReadyForMoreMediaData else {
            resetRendering(removeImage: false)
            requestKeyframe()
            return
        }
        guard let sample = converter.convert(annexB: payload.h264Data, timestampMs: timestampMs, isKeyframeHint: payload.isKeyframe) else {
            requestKeyframe()
            return
        }
        displayLayer.enqueue(sample)
        let presentationSize = CMSampleBufferGetFormatDescription(sample).map {
            CMVideoFormatDescriptionGetPresentationDimensions($0, usePixelAspectRatio: true, useCleanAperture: true)
        } ?? size
        if videoSize != presentationSize { videoSize = presentationSize }
    }

    // Main-queue delivery preserves control and video order from the client's read loop.
    nonisolated public func streamClientDidStart(
        monitors: [BoBoMonitorDescriptor], width: Int, height: Int, fps: Int, remotePlatform: String, hostControlMode: String
    ) {
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.finished else { return }
            let wasFirstStart = !self.hasEverConnected
            self.hasEverConnected = true
            self.remotePlatform = remotePlatform
            self.viewOnly = hostControlMode == BoBoProtocol.controlModeViewOnly
            if wasFirstStart {
                self.touchpadMode = remotePlatform == BoBoProtocol.platformWindows || remotePlatform == BoBoProtocol.platformMacOS
            }
            self.monitors = monitors
            if monitors.contains(where: { $0.index == self.monitorIndex }) == false {
                self.monitorIndex = monitors.first(where: { $0.index == 0 })?.index
                    ?? monitors.first(where: { $0.isPrimary })?.index ?? monitors.first?.index ?? 0
            }
            self.negotiatedFps = fps
            self.connected = true
            self.audio.setActive(!self.suspended)
            self.requestKeyframe(force: true)
            _ = self.resolveReconnectAttempt(started: true, code: "OK", message: "", allowAutoReconnect: true)
        }
    }

    nonisolated public func streamClientDidReceiveVideo(_ payload: BoBoVideoPayload, timestampMs: UInt32) {
        guard let followsDrop = videoDelivery.takeSlot() else { return }
        DispatchQueue.main.async { [weak self, videoDelivery] in
            defer { videoDelivery.releaseSlot() }
            self?.displayVideo(payload, timestampMs: timestampMs, followsDrop: followsDrop)
        }
    }

    nonisolated public func streamClientDidReceiveAudio(_ payload: BoBoAudioPayload) {
        audio.play(payload)
    }

    nonisolated public func streamClientDidUpdateRtt(_ rttMs: Double) {
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.finished else { return }
            self.rttMs = rttMs
        }
    }

    nonisolated public func streamClientDidUpdatePrivacy(active: Bool) {
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.finished else { return }
            self.privacyActive = active
        }
    }

    nonisolated public func streamClientDidUpdateSuperDisplay(active: Bool, nativeMatch: Bool, width: Int, height: Int) {
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.finished, self.superDisplay != active else { return }
            self.superDisplay = active
            self.resetRendering(removeImage: true)
            self.requestKeyframe()
        }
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
            self.configurationPending = false
            guard ok else {
                self.pendingQuality = nil
                self.configurationNotice = (message?.isEmpty == false) ? message : "画质或屏幕切换失败，已保持当前参数"
                return
            }
            let monChanged = monitorIndex != self.monitorIndex
            let curW = Int(self.videoSize.width.rounded())
            let curH = Int(self.videoSize.height.rounded())
            let sizeChanged = width > 0 && height > 0 && curW > 0 && curH > 0 && (width != curW || height != curH)
            let latestMonitors = self.client.remoteMonitors
            if !latestMonitors.isEmpty { self.monitors = latestMonitors }
            let base = self.pendingQuality ?? self.quality
            self.quality = Quality(
                width: width > 0 ? width : base.width,
                height: height > 0 ? height : base.height,
                fps: fps > 0 ? fps : base.fps,
                bitrateKbps: bitrateKbps > 0 ? bitrateKbps : base.bitrateKbps
            )
            self.pendingQuality = nil
            self.configurationNotice = message
            self.monitorIndex = monitorIndex
            if fps > 0 { self.negotiatedFps = fps }
            if monChanged || sizeChanged {
                self.resetRendering(removeImage: true)
                self.requestKeyframe()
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
                self.finish(reason: message)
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
                self.finish(reason: reason)
            } else if !self.reconnecting {
                self.beginAutoReconnect(reason: reason)
            }
        }
    }
}

private final class VideoDelivery: @unchecked Sendable {
    private let lock = NSLock()
    private var inFlight = 0
    private var dropped = false

    func takeSlot() -> Bool? {
        lock.lock()
        defer { lock.unlock() }
        guard inFlight < 2 else {
            dropped = true
            return nil
        }
        inFlight += 1
        let followsDrop = dropped
        dropped = false
        return followsDrop
    }

    func releaseSlot() {
        lock.lock()
        inFlight -= 1
        lock.unlock()
    }
}

private final class StreamAudio: @unchecked Sendable {
    let player = BoBoAudioPlayer()
    private let lock = NSLock()
    private var active = false

    func setActive(_ active: Bool) {
        lock.lock()
        defer { lock.unlock() }
        guard self.active != active else { return }
        self.active = active
        if !active { player.stop() }
    }

    func play(_ payload: BoBoAudioPayload) {
        lock.lock()
        defer { lock.unlock() }
        guard active else { return }
        player.playAdpcm(sampleRate: payload.sampleRate, channels: payload.channels, sampleCount: payload.sampleCount, adpcmData: payload.adpcmData)
    }
}
