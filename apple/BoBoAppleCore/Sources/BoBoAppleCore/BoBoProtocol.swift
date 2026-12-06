import Foundation

public enum BoBoPacketType: UInt8, Sendable {
    case controlJson = 0x01
    case videoH264 = 0x02
    case audioAdpcm = 0x03
    case inputEvent = 0x04
    case fileChunk = 0x05
    case cursorShape = 0x06
    case audioAac = 0x07
}

public struct BoBoMonitorDescriptor: Codable, Equatable, Identifiable, Sendable {
    public var id: Int { index }
    public var index: Int
    public var name: String
    public var width: Int
    public var height: Int
    public var isPrimary: Bool

    public init(index: Int = 0, name: String = "DISPLAY1", width: Int = 1920, height: Int = 1080, isPrimary: Bool = true) {
        self.index = index
        self.name = name
        self.width = width
        self.height = height
        self.isPrimary = isPrimary
    }

    enum CodingKeys: String, CodingKey {
        case index, name, width, height
        case isPrimary = "primary"
    }
}

public struct BoBoDiscoveredPeer: Equatable, Identifiable, Sendable {
    public var id: String { nodeId }
    public var nodeId: String
    public var deviceCode: String
    public var deviceName: String
    public var host: String
    public var port: Int
    public var version: String
    public var platform: String
    public var hostControlMode: String
    public var allowIncoming: Bool
    public var lastSeen: Date

    public init(
        nodeId: String,
        deviceCode: String,
        deviceName: String,
        host: String,
        port: Int = BoBoProtocol.defaultTcpPort,
        version: String = BoBoProtocol.appVersion,
        platform: String = BoBoProtocol.platformWindows,
        hostControlMode: String = BoBoProtocol.controlModeFull,
        allowIncoming: Bool = true,
        lastSeen: Date = Date()
    ) {
        self.nodeId = nodeId
        self.deviceCode = deviceCode
        self.deviceName = deviceName
        self.host = host
        self.port = port
        self.version = version
        self.platform = platform
        self.hostControlMode = hostControlMode
        self.allowIncoming = allowIncoming
        self.lastSeen = lastSeen
    }
}

public struct BoBoFrame: Sendable {
    public var type: BoBoPacketType
    public var flagsOrTimestamp: UInt32
    public var payload: Data

    public init(type: BoBoPacketType, flagsOrTimestamp: UInt32, payload: Data) {
        self.type = type
        self.flagsOrTimestamp = flagsOrTimestamp
        self.payload = payload
    }
}

public struct BoBoVideoPayload: Sendable {
    public var width: Int
    public var height: Int
    public var isKeyframe: Bool
    public var h264Data: Data

    public init(width: Int, height: Int, isKeyframe: Bool, h264Data: Data) {
        self.width = width
        self.height = height
        self.isKeyframe = isKeyframe
        self.h264Data = h264Data
    }
}

public struct BoBoAudioPayload: Sendable {
    public var sampleRate: Int
    public var channels: Int
    public var sampleCount: Int
    public var adpcmData: Data

    public init(sampleRate: Int, channels: Int, sampleCount: Int, adpcmData: Data) {
        self.sampleRate = sampleRate
        self.channels = channels
        self.sampleCount = sampleCount
        self.adpcmData = adpcmData
    }
}

public struct BoBoShareInvite: Equatable, Sendable {
    public var endpoints: [String]
    public var pin: String
    public var deviceCode: String
    public var fingerprint: String
    public var endpoint: String { endpoints.first ?? "" }

    public init(endpoints: [String], pin: String = "", deviceCode: String = "", fingerprint: String = "") {
        self.endpoints = endpoints
        self.pin = pin
        self.deviceCode = deviceCode
        self.fingerprint = fingerprint
    }
}

public struct BoBoInputPacket: Equatable, Sendable {
    public var kind: UInt8
    public var flags: UInt8
    public var a: Int16
    public var b: Int16

    public init(kind: UInt8, flags: UInt8, a: Int16, b: Int16) {
        self.kind = kind
        self.flags = flags
        self.a = a
        self.b = b
    }
}

public struct BoBoFileChunk: Equatable, Sendable {
    public var transferId: String
    public var offset: Int64
    public var data: Data

    public init(transferId: String, offset: Int64, data: Data) {
        self.transferId = transferId
        self.offset = offset
        self.data = data
    }
}

/// BoBo V6.2 跨端二进制帧协议实现（与 Windows C# / Android Kotlin 字节级一致）
public enum BoBoProtocol {
    public static let protocolMagic = "BOBO6"
    public static let protocolVersion = "6.2"
    public static let appVersion = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "9.0.0"
    public static let tlsSniHost = "BoBoRemote-V6-Node"

    public static let platformWindows = "windows"
    public static let platformMacOS = "macos"
    public static let platformAndroid = "android"
    public static let platformIOS = "ios"

    public static let controlModeFull = "full"
    public static let controlModeViewOnly = "view_only"

    public static let defaultTcpPort: Int = 49810
    public static let discoveryUdpPort: Int = 49812
    public static let headerBytes: Int = 9
    public static let maxPreAuthPayloadBytes: Int = 64 * 1024
    public static let maxFileChunkPayloadBytes: Int = 512 * 1024
    public static let maxControlPayloadBytes: Int = 2 * 1024 * 1024
    public static let maxVideoPayloadBytes: Int = 16 * 1024 * 1024
    public static let maxFileTransferBytes: Int64 = 1024 * 1024 * 1024 * 1024 // 1 TiB 64-bit streaming cap

    public static let inputKindMouseAbs: UInt8 = 1
    public static let inputKindMouseRel: UInt8 = 2
    public static let inputKindMouseBtn: UInt8 = 3
    public static let inputKindMouseWheel: UInt8 = 4
    public static let inputKindKey: UInt8 = 5
    public static let inputKindReleaseAll: UInt8 = 6
    public static let inputKindTouch: UInt8 = 7
    public static let inputKindMobileNav: UInt8 = 8

    public static let touchActionDown: UInt8 = 0
    public static let touchActionMove: UInt8 = 1
    public static let touchActionUp: UInt8 = 2
    public static let touchActionCancel: UInt8 = 3

    public static let mobileNavBack: Int16 = 1
    public static let mobileNavHome: Int16 = 2
    public static let mobileNavRecents: Int16 = 3
    public static let mobileNavNotifications: Int16 = 4
    public static let mobileNavLock: Int16 = 5
    public static let mobileNavVolumeUp: Int16 = 6
    public static let mobileNavVolumeDown: Int16 = 7
    public static let mobileNavPowerDialog: Int16 = 8

    public static var currentPlatform: String {
        #if os(macOS)
        return platformMacOS
        #else
        return platformIOS
        #endif
    }

    public static func parseAddress(_ input: String, defaultPort: Int = BoBoProtocol.defaultTcpPort) -> (host: String, port: Int)? {
        let value = input.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !value.isEmpty, value.rangeOfCharacter(from: .whitespacesAndNewlines.union(.controlCharacters)) == nil,
              !value.contains("/"), !value.contains("\\") else { return nil }
        var host = value
        var port = defaultPort
        if value.hasPrefix("[") {
            guard let closing = value.firstIndex(of: "]") else { return nil }
            host = String(value[value.index(after: value.startIndex)..<closing])
            let suffix = value[value.index(after: closing)...]
            if !suffix.isEmpty {
                guard suffix.hasPrefix(":"), let parsedPort = Int(suffix.dropFirst()) else { return nil }
                port = parsedPort
            }
        } else if value.filter({ $0 == ":" }).count == 1, let colon = value.firstIndex(of: ":") {
            host = String(value[..<colon])
            guard let parsedPort = Int(value[value.index(after: colon)...]) else { return nil }
            port = parsedPort
        }
        guard !host.isEmpty, !host.contains("["), !host.contains("]"), (1...65535).contains(port) else { return nil }
        return (host, port)
    }

    public static func encodeFrame(type: BoBoPacketType, flagsOrTimestamp: UInt32 = 0, payload: Data) -> Data {
        var out = Data(capacity: headerBytes + payload.count)
        out.append(type.rawValue)
        appendInt32LE(&out, Int32(payload.count))
        appendUInt32LE(&out, flagsOrTimestamp)
        out.append(payload)
        return out
    }

    public static func encodeJsonFrame(_ object: [String: Any]) throws -> Data {
        let jsonData = try JSONSerialization.data(withJSONObject: object, options: [])
        return encodeFrame(type: .controlJson, flagsOrTimestamp: 0, payload: jsonData)
    }

    public static func parseJson(_ payload: Data) -> [String: Any]? {
        (try? JSONSerialization.jsonObject(with: payload, options: [])) as? [String: Any]
    }

    public static func buildVideoPayload(width: Int, height: Int, isKeyframe: Bool, h264Data: Data) -> Data {
        var buf = Data(capacity: 5 + h264Data.count)
        appendUInt16LE(&buf, UInt16(truncatingIfNeeded: width))
        appendUInt16LE(&buf, UInt16(truncatingIfNeeded: height))
        buf.append(isKeyframe ? 1 : 0)
        buf.append(h264Data)
        return buf
    }

    public static func parseVideoPayload(_ payload: Data) -> BoBoVideoPayload? {
        guard payload.count > 5 else { return nil }
        let w = Int(readUInt16LE(payload, offset: 0))
        let h = Int(readUInt16LE(payload, offset: 2))
        let isKey = (payload[payload.startIndex + 4] & 1) != 0
        let h264 = payload.subdata(in: (payload.startIndex + 5)..<payload.endIndex)
        return BoBoVideoPayload(width: w, height: h, isKeyframe: isKey, h264Data: h264)
    }

    public static func buildAudioPayload(sampleRate: Int, channels: Int, sampleCount: Int, adpcmData: Data) -> Data {
        var buf = Data(capacity: 7 + adpcmData.count)
        appendInt32LE(&buf, Int32(sampleRate))
        buf.append(UInt8(truncatingIfNeeded: channels))
        appendUInt16LE(&buf, UInt16(truncatingIfNeeded: sampleCount))
        buf.append(adpcmData)
        return buf
    }

    public static func parseAudioPayload(_ payload: Data) -> BoBoAudioPayload? {
        guard payload.count > 7 else { return nil }
        let sr = Int(readInt32LE(payload, offset: 0))
        let ch = Int(payload[payload.startIndex + 4])
        let sc = Int(readUInt16LE(payload, offset: 5))
        let adpcm = payload.subdata(in: (payload.startIndex + 7)..<payload.endIndex)
        return BoBoAudioPayload(sampleRate: sr, channels: ch, sampleCount: sc, adpcmData: adpcm)
    }

    public static func buildInputPayload(_ pkt: BoBoInputPacket) -> Data {
        var buf = Data(capacity: 6)
        buf.append(pkt.kind)
        buf.append(pkt.flags)
        appendInt16LE(&buf, pkt.a)
        appendInt16LE(&buf, pkt.b)
        return buf
    }

    public static func parseInputPayload(_ payload: Data) -> BoBoInputPacket? {
        guard payload.count >= 6 else { return nil }
        let base = payload.startIndex
        return BoBoInputPacket(
            kind: payload[base],
            flags: payload[base + 1],
            a: readInt16LE(payload, offset: 2),
            b: readInt16LE(payload, offset: 4)
        )
    }

    public static func buildMouseAbs(nx: UInt16, ny: UInt16) -> BoBoInputPacket {
        BoBoInputPacket(kind: inputKindMouseAbs, flags: 0, a: Int16(bitPattern: nx), b: Int16(bitPattern: ny))
    }

    public static func buildMouseRel(dx: Int, dy: Int) -> BoBoInputPacket {
        let cx = max(-32768, min(32767, dx))
        let cy = max(-32768, min(32767, dy))
        return BoBoInputPacket(kind: inputKindMouseRel, flags: 0, a: Int16(cx), b: Int16(cy))
    }

    public static func buildMouseButton(button: Int16, down: Bool) -> BoBoInputPacket {
        BoBoInputPacket(kind: inputKindMouseBtn, flags: down ? 1 : 0, a: button, b: 0)
    }

    public static func buildMouseWheel(delta: Int, horizontal: Bool = false) -> BoBoInputPacket {
        let cd = max(-32768, min(32767, delta))
        return BoBoInputPacket(kind: inputKindMouseWheel, flags: horizontal ? 1 : 0, a: Int16(cd), b: 0)
    }

    public static func buildKey(vk: UInt8, down: Bool, extended: Bool = false) -> BoBoInputPacket {
        let flags: UInt8 = (down ? 1 : 0) | (extended ? 2 : 0)
        return BoBoInputPacket(kind: inputKindKey, flags: flags, a: Int16(vk), b: 0)
    }

    public static func buildReleaseAll() -> BoBoInputPacket {
        BoBoInputPacket(kind: inputKindReleaseAll, flags: 0, a: 0, b: 0)
    }

    public static func buildTouch(pointerId: UInt8, action: UInt8, nx: UInt16, ny: UInt16) -> BoBoInputPacket {
        let flags = ((pointerId & 0x0F) << 4) | (action & 0x0F)
        return BoBoInputPacket(kind: inputKindTouch, flags: flags, a: Int16(bitPattern: nx), b: Int16(bitPattern: ny))
    }

    public static func buildMobileNav(_ action: Int16) -> BoBoInputPacket {
        BoBoInputPacket(kind: inputKindMobileNav, flags: 0, a: action, b: 0)
    }

    public static func buildFileChunkPayload(transferId16: String, offset: Int64, data: Data) -> Data {
        var idBytes = Data(repeating: 0, count: 16)
        if let ascii = transferId16.data(using: .ascii) {
            let n = min(16, ascii.count)
            idBytes.replaceSubrange(0..<n, with: ascii.prefix(n))
        }
        var buf = Data(capacity: 24 + data.count)
        buf.append(idBytes)
        appendInt64LE(&buf, offset)
        buf.append(data)
        return buf
    }

    public static func parseFileChunkPayload(_ payload: Data) -> BoBoFileChunk? {
        guard payload.count >= 24 else { return nil }
        let base = payload.startIndex
        var len = 0
        while len < 16 && payload[base + len] != 0 { len += 1 }
        let tid = String(data: payload.subdata(in: base..<(base + len)), encoding: .ascii) ?? ""
        let offset = readInt64LE(payload, offset: 16)
        let chunk = payload.subdata(in: (base + 24)..<payload.endIndex)
        return BoBoFileChunk(transferId: tid, offset: offset, data: chunk)
    }

    public static func serializeMonitors(_ monitors: [BoBoMonitorDescriptor]) -> [[String: Any]] {
        monitors.map { m in
            [
                "index": m.index,
                "name": m.name,
                "width": m.width,
                "height": m.height,
                "primary": m.isPrimary
            ]
        }
    }

    public static func parseMonitors(from dict: [String: Any], key: String = "monitors") -> [BoBoMonitorDescriptor] {
        guard let arr = dict[key] as? [[String: Any]] else { return [] }
        return arr.enumerated().map { idx, item in
            BoBoMonitorDescriptor(
                index: (item["index"] as? NSNumber)?.intValue ?? idx,
                name: (item["name"] as? String) ?? "DISPLAY\(idx + 1)",
                width: (item["width"] as? NSNumber)?.intValue ?? 1920,
                height: (item["height"] as? NSNumber)?.intValue ?? 1080,
                isPrimary: (item["primary"] as? NSNumber)?.boolValue ?? (idx == 0)
            )
        }
    }

    // MARK: - Little-Endian Helpers

    public static func appendInt16LE(_ data: inout Data, _ v: Int16) {
        var le = v.littleEndian
        withUnsafeBytes(of: &le) { data.append(contentsOf: $0) }
    }

    public static func appendUInt16LE(_ data: inout Data, _ v: UInt16) {
        var le = v.littleEndian
        withUnsafeBytes(of: &le) { data.append(contentsOf: $0) }
    }

    public static func appendInt32LE(_ data: inout Data, _ v: Int32) {
        var le = v.littleEndian
        withUnsafeBytes(of: &le) { data.append(contentsOf: $0) }
    }

    public static func appendUInt32LE(_ data: inout Data, _ v: UInt32) {
        var le = v.littleEndian
        withUnsafeBytes(of: &le) { data.append(contentsOf: $0) }
    }

    public static func appendInt64LE(_ data: inout Data, _ v: Int64) {
        var le = v.littleEndian
        withUnsafeBytes(of: &le) { data.append(contentsOf: $0) }
    }

    public static func readInt16LE(_ data: Data, offset: Int) -> Int16 {
        Int16(bitPattern: readUInt16LE(data, offset: offset))
    }

    public static func readUInt16LE(_ data: Data, offset: Int) -> UInt16 {
        let b = data.startIndex + offset
        return UInt16(data[b]) | (UInt16(data[b + 1]) << 8)
    }

    public static func readInt32LE(_ data: Data, offset: Int) -> Int32 {
        Int32(bitPattern: readUInt32LE(data, offset: offset))
    }

    public static func readUInt32LE(_ data: Data, offset: Int) -> UInt32 {
        let b = data.startIndex + offset
        return UInt32(data[b])
            | (UInt32(data[b + 1]) << 8)
            | (UInt32(data[b + 2]) << 16)
            | (UInt32(data[b + 3]) << 24)
    }

    public static func readInt64LE(_ data: Data, offset: Int) -> Int64 {
        let b = data.startIndex + offset
        var v: UInt64 = 0
        for i in 0..<8 {
            v |= UInt64(data[b + i]) << UInt64(i * 8)
        }
        return Int64(bitPattern: v)
    }

    public static func bytesToHex(_ data: Data) -> String {
        let hexChars = Array("0123456789abcdef".utf8)
        var out = [UInt8]()
        out.reserveCapacity(data.count * 2)
        for byte in data {
            out.append(hexChars[Int(byte >> 4)])
            out.append(hexChars[Int(byte & 0x0F)])
        }
        return String(bytes: out, encoding: .ascii) ?? ""
    }

    public static func hexToBytes(_ hex: String) -> Data {
        let clean = hex.trimmingCharacters(in: .whitespacesAndNewlines)
        var data = Data(capacity: clean.count / 2)
        var idx = clean.startIndex
        while idx < clean.endIndex {
            let next = clean.index(idx, offsetBy: 2, limitedBy: clean.endIndex) ?? clean.endIndex
            if let b = UInt8(clean[idx..<next], radix: 16) {
                data.append(b)
            }
            idx = next
        }
        return data
    }

    /// 跨平台文件名安全净化：剥离 Windows `\` 与 POSIX `/` 路径、控制字符与非法字符，防止目录穿越。
    public static func sanitizeFileName(_ rawName: String) -> String {
        let normalized = rawName.replacingOccurrences(of: "\\", with: "/")
        let lastSeg = normalized.split(separator: "/", omittingEmptySubsequences: true).last.map(String.init) ?? ""
        let illegal: Set<Character> = ["<", ">", ":", "\"", "/", "\\", "|", "?", "*"]
        var cleaned = String()
        cleaned.reserveCapacity(lastSeg.count)
        for scalar in lastSeg.unicodeScalars {
            if CharacterSet.controlCharacters.contains(scalar) { continue }
            let character = Character(scalar)
            cleaned.append(illegal.contains(character) ? "_" : character)
        }
        cleaned = cleaned.trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: ".")))
        if cleaned.isEmpty || cleaned == "." || cleaned == ".." {
            return "received.bin"
        }
        if cleaned.utf8.count <= 180 { return cleaned }
        var result = String()
        var originalByteCount = 0
        for character in cleaned {
            originalByteCount += String(character).utf8.count
            if originalByteCount > 180 { break }
            result.append(character)
        }
        return result.isEmpty ? "received.bin" : result
    }

    public static func formatShortFingerprint(_ hex64: String) -> String {
        let clean = hex64.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        guard clean.count >= 16 else { return clean }
        let s0 = clean.prefix(4)
        let s1 = clean.dropFirst(4).prefix(4)
        let e0 = clean.suffix(8).prefix(4)
        let e1 = clean.suffix(4)
        return "\(s0)-\(s1) … \(e0)-\(e1)"
    }

    public static func parseShareInvite(_ raw: String) -> BoBoShareInvite? {
        let text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return nil }

        var endpoints: [String] = []
        func addEndpoint(_ candidate: String) {
            let trimmed = candidate.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty else { return }
            if !endpoints.contains(where: { $0.caseInsensitiveCompare(trimmed) == .orderedSame }) {
                endpoints.append(trimmed)
            }
        }

        if text.lowercased().hasPrefix("bobo://") {
            let body = String(text.dropFirst(7)).trimmingCharacters(in: .whitespacesAndNewlines)
            let qIdx = body.firstIndex(of: "?")
            let hostPart = (qIdx.map { String(body[..<$0]) } ?? body).trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            addEndpoint(hostPart)
            var pin = ""
            var code = ""
            var fp = ""
            if let qIdx, body.index(after: qIdx) < body.endIndex {
                let query = String(body[body.index(after: qIdx)...])
                for pair in query.split(separator: "&") {
                    guard let eq = pair.firstIndex(of: "=") else { continue }
                    let k = String(pair[..<eq]).trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                    let rawVal = String(pair[pair.index(after: eq)...]).trimmingCharacters(in: .whitespacesAndNewlines)
                    let v = rawVal.removingPercentEncoding ?? rawVal
                    if k == "pin", v.utf8.count == 4, v.utf8.allSatisfy({ (48...57).contains($0) }) {
                        pin = v
                    } else if k == "code" {
                        code = v
                    } else if (k == "fp" || k == "thumb" || k == "thumbprint"), isValidHexSha256(v) {
                        fp = v.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                    } else if k == "alt" {
                        for ep in v.split(whereSeparator: { $0 == "," || $0 == ";" || $0.isWhitespace }) {
                            addEndpoint(String(ep))
                        }
                    }
                }
            }
            return endpoints.isEmpty ? nil : BoBoShareInvite(endpoints: endpoints, pin: pin, deviceCode: code, fingerprint: fp)
        }

        let ns = text as NSString
        let fullRange = NSRange(location: 0, length: ns.length)

        func firstCapture(_ pattern: String) -> String? {
            guard let regex = try? NSRegularExpression(pattern: pattern, options: []),
                  let m = regex.firstMatch(in: text, options: [], range: fullRange),
                  m.numberOfRanges >= 2 else { return nil }
            let r = m.range(at: 1)
            guard r.location != NSNotFound else { return nil }
            return ns.substring(with: r).trimmingCharacters(in: .whitespacesAndNewlines)
        }

        let hasLabels = text.contains("连接地址") || text.contains("备用地址") || text.contains("配对码") || text.contains("设备码") || text.contains("证书指纹")
        if hasLabels {
            if let addr = firstCapture("连接地址\\s*[:：]\\s*([^\\s,，;；]+)") {
                addEndpoint(addr)
            }
            if let regex = try? NSRegularExpression(pattern: "备用地址\\s*[:：]\\s*([^\\s,，;；]+(?:\\s*[,，]\\s*[^\\s,，;；]+)*)", options: []) {
                for m in regex.matches(in: text, options: [], range: fullRange) where m.numberOfRanges >= 2 {
                    let r = m.range(at: 1)
                    if r.location != NSNotFound {
                        let rawAlts = ns.substring(with: r)
                        for part in rawAlts.split(whereSeparator: { $0 == "," || $0 == "，" }) {
                            addEndpoint(String(part))
                        }
                    }
                }
            }
            let pin = firstCapture("(?:4位)?配对码\\s*[:：]\\s*(\\d{4})") ?? ""
            let code = firstCapture("设备码\\s*[:：]\\s*(\\d{3}[\\s\\-]?\\d{3}[\\s\\-]?\\d{3})") ?? ""
            let rawFp = firstCapture("(?:证书)?指纹\\s*[:：]\\s*([0-9a-fA-F]{64})") ?? ""
            let fp = isValidHexSha256(rawFp) ? rawFp.lowercased() : ""
            if !endpoints.isEmpty {
                return BoBoShareInvite(endpoints: endpoints, pin: pin, deviceCode: code, fingerprint: fp)
            }
            if !code.isEmpty {
                return BoBoShareInvite(endpoints: [], pin: pin, deviceCode: code, fingerprint: fp)
            }
            return nil
        }

        let parts = text.split(whereSeparator: { $0.isWhitespace }).map(String.init)
        if parts.count == 2 && parts[1].utf8.count == 4 && parts[1].utf8.allSatisfy({ (48...57).contains($0) }) &&
            (parts[0].contains(".") || parts[0].contains(":")) {
            addEndpoint(parts[0])
            return BoBoShareInvite(endpoints: endpoints, pin: parts[1])
        }
        return nil
    }

    public static func isValidHexSha256(_ value: String) -> Bool {
        let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
        guard trimmed.count == 64 else { return false }
        return trimmed.utf8.allSatisfy {
            ($0 >= 48 && $0 <= 57) || ($0 >= 65 && $0 <= 70) || ($0 >= 97 && $0 <= 102)
        }
    }
}
