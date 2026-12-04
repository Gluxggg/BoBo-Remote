import Foundation
import Network
import Security
import XCTest
@testable import BoBoAppleCore

final class BoBoGoldenVectorsTests: XCTestCase {

    private func loadGoldenVectors() throws -> [String: Any] {
        let thisFile = URL(fileURLWithPath: #filePath)
        // apple/BoBoAppleCore/Tests/BoBoAppleCoreTests/BoBoGoldenVectorsTests.swift -> repo root
        let repoRoot = thisFile
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
        let goldenURL = repoRoot.appendingPathComponent("protocol/golden-vectors.json")
        let data = try Data(contentsOf: goldenURL)
        return try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
    }

    func testGoldenVectorsByteExact() throws {
        let root = try loadGoldenVectors()

        // 1. Device code derivation
        let dc = try XCTUnwrap(root["deviceCodeDerivation"] as? [String: Any])
        XCTAssertEqual(
            BoBoIdentityStore.deriveNineDigitCode(try XCTUnwrap(dc["thumbprintHex"] as? String)),
            try XCTUnwrap(dc["expectedDeviceCode"] as? String)
        )

        // 2. PIN HMAC proof
        let pp = try XCTUnwrap(root["pinProof"] as? [String: Any])
        XCTAssertEqual(
            BoBoIdentityStore.computePinProof(
                pin: try XCTUnwrap(pp["pin"] as? String),
                nonceHex: try XCTUnwrap(pp["nonceHex"] as? String),
                clientThumbprint: try XCTUnwrap(pp["clientThumbprint"] as? String),
                hostThumbprint: try XCTUnwrap(pp["hostThumbprint"] as? String)
            ),
            try XCTUnwrap(pp["expectedProofHex"] as? String)
        )

        // 3. Video H.264 frame
        let vf = try XCTUnwrap(root["videoFrame"] as? [String: Any])
        let vPayload = BoBoProtocol.buildVideoPayload(
            width: try XCTUnwrap(vf["width"] as? Int),
            height: try XCTUnwrap(vf["height"] as? Int),
            isKeyframe: try XCTUnwrap(vf["isKeyframe"] as? Bool),
            h264Data: BoBoProtocol.hexToBytes(try XCTUnwrap(vf["h264Hex"] as? String))
        )
        XCTAssertEqual(BoBoProtocol.bytesToHex(vPayload), try XCTUnwrap(vf["payloadHex"] as? String))
        let vFrame = BoBoProtocol.encodeFrame(
            type: .videoH264,
            flagsOrTimestamp: UInt32(try XCTUnwrap(vf["timestampMs"] as? Int)),
            payload: vPayload
        )
        XCTAssertEqual(BoBoProtocol.bytesToHex(vFrame), try XCTUnwrap(vf["frameHex"] as? String))

        // 4. Audio IMA-ADPCM encode + decode + 9B frame
        let af = try XCTUnwrap(root["audioAdpcm"] as? [String: Any])
        let pcmNums = try XCTUnwrap(af["pcmInterleaved"] as? [Int])
        let pcmIn = pcmNums.map { Int16($0) }
        let sampleCount = try XCTUnwrap(af["sampleCount"] as? Int)
        let adpcm = ImaAdpcmCodec.encodeStereo(pcmIn, sampleFrames: sampleCount)
        XCTAssertEqual(BoBoProtocol.bytesToHex(adpcm), try XCTUnwrap(af["adpcmPacketHex"] as? String))

        let decoded = ImaAdpcmCodec.decodeStereo(adpcm, sampleFrames: sampleCount)
        let expDecoded = (try XCTUnwrap(af["expectedDecodedPcm"] as? [Int])).map { Int16($0) }
        XCTAssertEqual(decoded, expDecoded)

        let aPayload = BoBoProtocol.buildAudioPayload(
            sampleRate: try XCTUnwrap(af["sampleRate"] as? Int),
            channels: try XCTUnwrap(af["channels"] as? Int),
            sampleCount: sampleCount,
            adpcmData: adpcm
        )
        XCTAssertEqual(BoBoProtocol.bytesToHex(aPayload), try XCTUnwrap(af["payloadHex"] as? String))
        let aFrame = BoBoProtocol.encodeFrame(type: .audioAdpcm, flagsOrTimestamp: 0, payload: aPayload)
        XCTAssertEqual(BoBoProtocol.bytesToHex(aFrame), try XCTUnwrap(af["frameHex"] as? String))

        // 5. All 8 InputEvent payloads
        let inp = try XCTUnwrap(root["inputPackets"] as? [String: [String: Any]])
        XCTAssertEqual(
            BoBoProtocol.bytesToHex(BoBoProtocol.buildInputPayload(BoBoProtocol.buildMouseAbs(nx: 32767, ny: 32768))),
            inp["mouseAbsCenter"]?["payloadHex"] as? String
        )
        XCTAssertEqual(
            BoBoProtocol.bytesToHex(BoBoProtocol.buildInputPayload(BoBoProtocol.buildMouseRel(dx: -18, dy: 42))),
            inp["mouseRel"]?["payloadHex"] as? String
        )
        XCTAssertEqual(
            BoBoProtocol.bytesToHex(BoBoProtocol.buildInputPayload(BoBoProtocol.buildMouseButton(button: 3, down: true))),
            inp["mouseBtnRightDown"]?["payloadHex"] as? String
        )
        XCTAssertEqual(
            BoBoProtocol.bytesToHex(BoBoProtocol.buildInputPayload(BoBoProtocol.buildMouseWheel(delta: -120, horizontal: false))),
            inp["mouseWheelDown"]?["payloadHex"] as? String
        )
        XCTAssertEqual(
            BoBoProtocol.bytesToHex(BoBoProtocol.buildInputPayload(BoBoProtocol.buildKey(vk: 13, down: true, extended: false))),
            inp["keyEnterDown"]?["payloadHex"] as? String
        )
        XCTAssertEqual(
            BoBoProtocol.bytesToHex(BoBoProtocol.buildInputPayload(BoBoProtocol.buildReleaseAll())),
            inp["releaseAll"]?["payloadHex"] as? String
        )
        XCTAssertEqual(
            BoBoProtocol.bytesToHex(BoBoProtocol.buildInputPayload(BoBoProtocol.buildTouch(pointerId: 1, action: 0, nx: 16384, ny: 32768))),
            inp["touchPointer1Down"]?["payloadHex"] as? String
        )
        XCTAssertEqual(
            BoBoProtocol.bytesToHex(BoBoProtocol.buildInputPayload(BoBoProtocol.buildMobileNav(BoBoProtocol.mobileNavBack))),
            inp["mobileNavBack"]?["payloadHex"] as? String
        )

        // 6. FileChunk frame
        let fc = try XCTUnwrap(root["fileChunk"] as? [String: Any])
        let fPayload = BoBoProtocol.buildFileChunkPayload(
            transferId16: try XCTUnwrap(fc["transferId"] as? String),
            offset: Int64(try XCTUnwrap(fc["offset"] as? Int)),
            data: BoBoProtocol.hexToBytes(try XCTUnwrap(fc["chunkHex"] as? String))
        )
        XCTAssertEqual(BoBoProtocol.bytesToHex(fPayload), try XCTUnwrap(fc["payloadHex"] as? String))
        let fFrame = BoBoProtocol.encodeFrame(type: .fileChunk, flagsOrTimestamp: 0, payload: fPayload)
        XCTAssertEqual(BoBoProtocol.bytesToHex(fFrame), try XCTUnwrap(fc["frameHex"] as? String))

        // 7. v7.3 Standard AEAD AES-128-GCM UDP golden vector + security & FEC/NACK tests
        let gcm = try XCTUnwrap(root["udpAesGcm"] as? [String: Any])
        let masterKey = BoBoProtocol.hexToBytes(try XCTUnwrap(gcm["masterKey32Hex"] as? String))
        let sid = UInt32(try XCTUnwrap(gcm["sessionId"] as? Int))
        let seq = UInt32(try XCTUnwrap(gcm["seq"] as? Int))
        let pktType = UInt8(try XCTUnwrap(gcm["packetType"] as? Int))
        let isH2c = try XCTUnwrap(gcm["isHostToClient"] as? Bool)
        let derivedKey = BoBoUdpAesGcmCrypto.deriveDirectionKey(
            masterKey32: masterKey,
            sessionId: sid,
            label: isH2c ? "BoBo7.3-UDP-GCM-H2C" : "BoBo7.3-UDP-GCM-C2H"
        )
        XCTAssertEqual(BoBoProtocol.bytesToHex(derivedKey), try XCTUnwrap(gcm["expectedKeyHex"] as? String))

        let hostGcm = try BoBoUdpAesGcmCrypto(sessionId: sid, masterKey32: masterKey, isHost: isH2c)
        let clientGcm = try BoBoUdpAesGcmCrypto(sessionId: sid, masterKey32: masterKey, isHost: !isH2c)
        defer {
            hostGcm.close()
            clientGcm.close()
        }
        hostGcm.forceSendSeqForTest(seq - 1)
        let plain = BoBoProtocol.hexToBytes(try XCTUnwrap(gcm["plaintextHex"] as? String))
        let sealed = try XCTUnwrap(try hostGcm.seal(packetType: pktType, plaintext: plain))
        XCTAssertEqual(BoBoProtocol.bytesToHex(sealed), try XCTUnwrap(gcm["expectedDatagramHex"] as? String))

        // Tampered tag MUST fail without mutating replay window
        var tampered = sealed
        tampered[tampered.count - 1] ^= 0xFF
        XCTAssertNil(clientGcm.open(datagram: tampered))

        // Original packet still accepted, replay rejected
        let opened = try XCTUnwrap(clientGcm.open(datagram: sealed))
        XCTAssertEqual(opened.packetType, pktType)
        XCTAssertEqual(opened.seq, seq)
        XCTAssertEqual(opened.plaintext, plain)
        XCTAssertNil(clientGcm.open(datagram: sealed))

        // Empty payload round-trip
        let emptySealed = try XCTUnwrap(try hostGcm.seal(packetType: BoBoUdpPacketType.ping.rawValue, plaintext: Data()))
        let emptyOpened = try XCTUnwrap(clientGcm.open(datagram: emptySealed))
        XCTAssertEqual(emptyOpened.plaintext.count, 0)

        // Nonce exhaustion guard (0xFFFFFF00 fail-closed)
        hostGcm.forceSendSeqForTest(BoBoUdpAesGcmCrypto.maxSafeSequence)
        XCTAssertThrowsError(try hostGcm.seal(packetType: BoBoUdpPacketType.ping.rawValue, plaintext: Data()))

        // Interleaved XOR FEC burst-loss recovery (drop consecutive shards 1 & 2)
        var fakeIdrBytes = [UInt8](repeating: 0, count: 6800)
        for i in 0..<fakeIdrBytes.count { fakeIdrBytes[i] = UInt8((i * 41 + 7) & 0xFF) }
        let fakeIdr = Data(fakeIdrBytes)
        let shards = BoBoUdpFec.buildVideoShards(
            frameId: 1, timestampMs: 500, width: 1920, height: 1080, isKeyframe: true,
            h264Data: fakeIdr, groupSize: 2, interleavedFec: true
        )
        let assembler = BoBoUdpVideoAssembler(nackEnabled: true)
        var ready = [BoBoReassembledVideoFrame]()
        for s in shards {
            let isParity = (s[s.startIndex + 12] & BoBoUdpFec.flagParity) != 0
            let sIdx = Int(BoBoProtocol.readUInt16LE(s, offset: 13))
            if !isParity && (sIdx == 1 || sIdx == 2) { continue }
            assembler.processShard(s, currentRttMs: 15.0, outReady: &ready)
        }
        XCTAssertEqual(ready.count, 1)
        XCTAssertEqual(ready.first?.h264Data, fakeIdr)
        XCTAssertGreaterThanOrEqual(assembler.fecRecoveredPackets, 2)

        // Selective NACK round-trip
        let nacksIn = [BoBoUdpNackRequest(frameId: 12, shardIdx: 3), BoBoUdpNackRequest(frameId: 12, shardIdx: 5)]
        let nacksDecoded = BoBoUdpNackCodec.decode(try XCTUnwrap(BoBoUdpNackCodec.encode(nacksIn)))
        XCTAssertEqual(nacksDecoded, nacksIn)
    }

    func testSelfSignedX509AndPkcs12AndTlsLoopback() async throws {
        let tmpRoot = FileManager.default.temporaryDirectory.appendingPathComponent("bobo-apple-test-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: tmpRoot) }

        let hostId = BoBoIdentityStore(storageDir: tmpRoot.appendingPathComponent("host"), defaultDeviceName: "TestMacHost")
        let clientId = BoBoIdentityStore(storageDir: tmpRoot.appendingPathComponent("client"), defaultDeviceName: "TestAppleClient")
        defer {
            hostId.removeKeychainIdentity()
            clientId.removeKeychainIdentity()
        }
        hostId.ensureLoaded()
        clientId.ensureLoaded()

        XCTAssertEqual(hostId.certThumbprint.count, 64)
        XCTAssertEqual(hostId.deviceCode.count, 9)
        XCTAssertNotNil(SecCertificateCreateWithData(nil, hostId.certificateDer as CFData))

        // Verify P0-3 RSA challenge proof-of-possession
        let testNonce = BoBoIdentityStore.generateNonceHex(byteCount: 16)
        let goodSig = clientId.signAuthChallenge(nonceHex: testNonce, hostThumbprint: hostId.certThumbprint)
        XCTAssertFalse(goodSig.isEmpty)
        XCTAssertTrue(BoBoIdentityStore.verifyAuthChallenge(
            clientCertDerBase64: clientId.certificateDerBase64,
            expectedClientThumbprint: clientId.certThumbprint,
            nonceHex: testNonce,
            hostThumbprint: hostId.certThumbprint,
            signatureBase64: goodSig
        ))
        XCTAssertFalse(BoBoIdentityStore.verifyAuthChallenge(
            clientCertDerBase64: clientId.certificateDerBase64,
            expectedClientThumbprint: clientId.certThumbprint,
            nonceHex: "00000000000000000000000000000000",
            hostThumbprint: hostId.certThumbprint,
            signatureBase64: goodSig
        ))

        // Verify P0-6 cross-OS filename sanitization
        XCTAssertEqual(BoBoProtocol.sanitizeFileName("..\\..\\evil.exe"), "evil.exe")
        XCTAssertEqual(BoBoProtocol.sanitizeFileName("../a/b/report.pdf"), "report.pdf")
        XCTAssertEqual(BoBoProtocol.sanitizeFileName(".."), "received.bin")
        XCTAssertEqual(BoBoProtocol.sanitizeFileName("a:b*c?.txt"), "a_b_c_.txt")

        // Verify PKCS#12 -> SecIdentity + real NWListener TLS 1.2 <-> NWConnection loopback!
        let server = BoBoHostServer(
            identity: hostId,
            downloadDir: tmpRoot.appendingPathComponent("downloads"),
            port: 0
        )
        let boundPort = try await server.start()
        XCTAssertGreaterThan(boundPort, 0)
        defer { server.stop() }

        let probe1 = await BoBoStreamClient.probeHost(host: "127.0.0.1", port: boundPort, identity: clientId)
        XCTAssertTrue(probe1.reachable)
        XCTAssertTrue(probe1.isBoBoHost)
        XCTAssertFalse(probe1.authorized)
        XCTAssertEqual(probe1.platform, BoBoProtocol.currentPlatform)

        // Verify P0-4 5-attempt PIN brute-force lockout
        let lockSess = server.beginPairing(ttlSeconds: 120)
        let wrongPin = lockSess.pin == "0000" ? "9999" : "0000"
        for _ in 0..<BoBoLocalPairSession.maxFailedAttempts {
            let badRes = await BoBoStreamClient.pairWithPin(host: "127.0.0.1", port: boundPort, pin: wrongPin, identity: clientId)
            XCTAssertFalse(badRes.ok)
        }
        // Session must be invalidated after 5 failures even if the real PIN is supplied next
        let postLockRes = await BoBoStreamClient.pairWithPin(host: "127.0.0.1", port: boundPort, pin: lockSess.pin, identity: clientId)
        XCTAssertFalse(postLockRes.ok)

        // Fresh pairing session should succeed with RSA proof + PIN HMAC (explicit persistent trust + file transfer)
        let pairSess = server.beginPairing(ttlSeconds: 120, persistTrust: true, allowFileAccess: true)
        let pairRes = await BoBoStreamClient.pairWithPin(host: "127.0.0.1", port: boundPort, pin: pairSess.pin, identity: clientId)
        XCTAssertTrue(pairRes.ok, "Pair failed: \(pairRes.error)")

        let probe2 = await BoBoStreamClient.probeHost(host: "127.0.0.1", port: boundPort, identity: clientId)
        XCTAssertTrue(probe2.authorized)

        let sampleURL = tmpRoot.appendingPathComponent("apple-loopback.txt")
        let payloadText = "BoBoRemote V6.2 Apple TLS 1.2 SHA-256 loopback!"
        try payloadText.write(to: sampleURL, atomically: true, encoding: .utf8)
        let fileRes = await BoBoStreamClient.sendFile(host: "127.0.0.1", port: boundPort, fileURL: sampleURL, identity: clientId)
        XCTAssertTrue(fileRes.ok, "File send failed: \(fileRes.info)")
        let receivedText = try String(contentsOfFile: fileRes.info, encoding: .utf8)
        XCTAssertEqual(receivedText, payloadText)
    }

    func testV7626SessionOnlyTrustShareInviteAndReconnectPolicy() throws {
        let tmpRoot = FileManager.default.temporaryDirectory.appendingPathComponent("bobo-apple-v7626-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: tmpRoot, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: tmpRoot) }

        let id = BoBoIdentityStore(storageDir: tmpRoot, defaultDeviceName: "AppleClient")
        defer { id.removeKeychainIdentity() }
        id.ensureLoaded()
        let peerThumb = String(repeating: "b", count: 64)
        let peer = BoBoAuthorizedPeer(
            nodeId: "temp-host-mac",
            deviceCode: "112233445",
            deviceName: "FamilyPC",
            certThumbprint: peerThumb,
            lastHost: "100.83.253.84"
        )
        XCTAssertTrue(id.authorizeSessionPeer(peer))
        XCTAssertTrue(id.isPeerAuthorized(peerNodeId: "temp-host-mac", peerThumbprint: peerThumb))
        XCTAssertTrue(id.listAuthorizedPeers().isEmpty)
        id.revokeSessionPeer(nodeId: "temp-host-mac")
        XCTAssertFalse(id.isPeerAuthorized(peerNodeId: "temp-host-mac", peerThumbprint: peerThumb))

        XCTAssertFalse(BoBoStreamClient.isRetriableReconnectError(code: "AUTH_REVOKED", message: "授权已被撤销"))
        XCTAssertFalse(BoBoStreamClient.isRetriableReconnectError(code: "HOST_USER_DISCONNECT", message: "对方主动断开"))
        XCTAssertFalse(BoBoStreamClient.isRetriableReconnectError(code: "HOST_DISABLED", message: "关闭被控"))
        XCTAssertFalse(BoBoStreamClient.isRetriableReconnectError(code: "SESSION_SUPERSEDED", message: "另一台主控"))
        XCTAssertFalse(BoBoStreamClient.isRetriableReconnectError(code: "PAIR_REQUIRED", message: "配对"))
        XCTAssertTrue(BoBoStreamClient.isRetriableReconnectError(code: "NETWORK_INTERRUPTED", message: "Connection reset"))

        let inv = BoBoProtocol.parseShareInvite("BoBo设备码：123 456 789  连接地址：100.83.253.84  4位配对码：5829（仅本次）")
        XCTAssertEqual(inv?.endpoint, "100.83.253.84")
        XCTAssertEqual(inv?.pin, "5829")
        let inv2 = BoBoProtocol.parseShareInvite("100.83.253.84:49815 9042")
        XCTAssertEqual(inv2?.endpoint, "100.83.253.84:49815")
        XCTAssertEqual(inv2?.pin, "9042")
    }

    func testV7627AppleHostSessionOnlyMultiEndpointInviteAndReconnectGate() async throws {
        let tmpRoot = FileManager.default.temporaryDirectory.appendingPathComponent("bobo-apple-v7627-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: tmpRoot, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: tmpRoot) }

        let hostId = BoBoIdentityStore(storageDir: tmpRoot.appendingPathComponent("host"), defaultDeviceName: "MacHostV7627")
        let clientId = BoBoIdentityStore(storageDir: tmpRoot.appendingPathComponent("client"), defaultDeviceName: "AppleClientV7627")
        defer {
            hostId.removeKeychainIdentity()
            clientId.removeKeychainIdentity()
        }
        hostId.ensureLoaded()
        clientId.ensureLoaded()

        // 1. P1: Apple host default beginPairing(ttlSeconds: 120) MUST be session-only and block file transfer by default
        let server = BoBoHostServer(
            identity: hostId,
            downloadDir: tmpRoot.appendingPathComponent("downloads"),
            port: 0
        )
        let boundPort = try await server.start()
        defer { server.stop() }

        let tempSess = server.beginPairing(ttlSeconds: 120)
        XCTAssertFalse(tempSess.persistTrust)
        XCTAssertFalse(tempSess.allowFileAccess)

        let pair1 = await BoBoStreamClient.pairWithPin(host: "127.0.0.1", port: boundPort, pin: tempSess.pin, identity: clientId)
        XCTAssertTrue(pair1.ok)
        XCTAssertEqual(pair1.error, "SESSION_ONLY")
        XCTAssertTrue(hostId.listAuthorizedPeers().isEmpty)
        XCTAssertTrue(clientId.listAuthorizedPeers().isEmpty)
        XCTAssertTrue(server.hasActiveEphemeralGrant(nodeId: clientId.nodeId, thumbprint: clientId.certThumbprint))

        let sampleURL = tmpRoot.appendingPathComponent("temp-file.txt")
        try "ephemeral-gate".write(to: sampleURL, atomically: true, encoding: .utf8)
        let blockedFile = await BoBoStreamClient.sendFile(host: "127.0.0.1", port: boundPort, fileURL: sampleURL, identity: clientId)
        XCTAssertFalse(blockedFile.ok)

        let fileSess = server.beginPairing(ttlSeconds: 120, persistTrust: false, allowFileAccess: true)
        let pair2 = await BoBoStreamClient.pairWithPin(host: "127.0.0.1", port: boundPort, pin: fileSess.pin, identity: clientId)
        XCTAssertTrue(pair2.ok && pair2.error == "SESSION_ONLY")
        XCTAssertTrue(hostId.listAuthorizedPeers().isEmpty)
        let allowedFile = await BoBoStreamClient.sendFile(host: "127.0.0.1", port: boundPort, fileURL: sampleURL, identity: clientId)
        XCTAssertTrue(allowedFile.ok, "Explicit temporary file permission should allow transfer: \(allowedFile.info)")

        server.revokeAllEphemeralGrants()
        XCTAssertFalse(server.hasActiveEphemeralGrant(nodeId: clientId.nodeId, thumbprint: clientId.certThumbprint))
        let postRevoke = await BoBoStreamClient.probeHost(host: "127.0.0.1", port: boundPort, identity: clientId)
        XCTAssertFalse(postRevoke.authorized)

        // 2. P1: Multi-endpoint share invite parsing (primary + backup endpoints + bobo:// URI)
        let invFull = BoBoProtocol.parseShareInvite(
            "BoBo设备码：123 456 789  连接地址：100.83.253.84:49810  备用地址：[2409:8900::1]:49810, 192.168.1.5:49810  4位配对码：5829（仅本次）"
        )
        XCTAssertEqual(invFull?.endpoints, ["100.83.253.84:49810", "[2409:8900::1]:49810", "192.168.1.5:49810"])
        XCTAssertEqual(invFull?.pin, "5829")

        let invUri = BoBoProtocol.parseShareInvite(
            "bobo://100.83.253.84:49810?pin=9042&alt=%5B2409%3A8900%3A%3A1%5D%3A49810,192.168.1.5:49810"
        )
        XCTAssertEqual(invUri?.endpoints, ["100.83.253.84:49810", "[2409:8900::1]:49810", "192.168.1.5:49810"])
        XCTAssertEqual(invUri?.pin, "9042")

        // 3. P1: BoBoReconnectAttemptGate early-finished round 1 timer MUST NOT time out round 2
        let round2Outcome = await Task { @MainActor in
            let gate = BoBoReconnectAttemptGate()
            let r1 = await gate.runAttempt(timeoutNanoseconds: 120_000_000) {
                Task { @MainActor in
                    try? await Task.sleep(nanoseconds: 15_000_000)
                    gate.resolve(BoBoReconnectAttemptOutcome(started: false, code: "CONNECT_FAILED", message: "fast fail", allowAutoReconnect: true))
                }
            }
            XCTAssertEqual(r1.code, "CONNECT_FAILED")
            return await gate.runAttempt(timeoutNanoseconds: 600_000_000) {
                Task { @MainActor in
                    try? await Task.sleep(nanoseconds: 220_000_000)
                    gate.resolve(BoBoReconnectAttemptOutcome(started: true, code: "OK", message: "", allowAutoReconnect: true))
                }
            }
        }.value
        XCTAssertTrue(round2Outcome.started, "Stale round-1 timeout must not abort round 2 (got \(round2Outcome.code))")
        XCTAssertEqual(round2Outcome.code, "OK")
    }

    func testV774AuditSecurityHardening() async throws {
        let tmpRoot = FileManager.default.temporaryDirectory
            .appendingPathComponent("bobo-v774-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: tmpRoot) }

        let hostId = BoBoIdentityStore(storageDir: tmpRoot.appendingPathComponent("host"), defaultDeviceName: "AppleHost")
        let clientA = BoBoIdentityStore(storageDir: tmpRoot.appendingPathComponent("clientA"), defaultDeviceName: "PeerA")
        let clientB = BoBoIdentityStore(storageDir: tmpRoot.appendingPathComponent("clientB"), defaultDeviceName: "PeerB")
        hostId.ensureLoaded()
        clientA.ensureLoaded()
        clientB.ensureLoaded()

        let dlDir = tmpRoot.appendingPathComponent("downloads", isDirectory: true)
        let server = BoBoHostServer(identity: hostId, downloadDir: dlDir, port: 0)
        let boundPort = try await server.start()
        defer { server.stop() }

        // 1. P1-3: Share invite fingerprint parsing + pre-send expectedHostThumbprint gate
        let sampleFp = hostId.certThumbprint
        let invText = BoBoProtocol.parseShareInvite(
            "BoBo设备码：123 456 789  连接地址：100.83.253.84:49810  4位配对码：5829  证书指纹：\(sampleFp)"
        )
        XCTAssertEqual(invText?.fingerprint.lowercased(), sampleFp.lowercased())
        let invUri = BoBoProtocol.parseShareInvite("bobo://100.83.253.84:49810?pin=9042&fp=\(sampleFp)")
        XCTAssertEqual(invUri?.fingerprint.lowercased(), sampleFp.lowercased())
        XCTAssertGreaterThanOrEqual(BoBoProtocol.formatShortFingerprint(sampleFp).count, 17)

        let fpSess = server.beginPairing(ttlSeconds: 120, persistTrust: true, allowFileAccess: true)
        let wrongFp = String(repeating: sampleFp.hasPrefix("0") ? "1" : "0", count: 64)
        let badPair = await BoBoStreamClient.pairWithPin(
            host: "127.0.0.1", port: boundPort, pin: fpSess.pin, identity: clientA, expectedHostThumbprint: wrongFp
        )
        XCTAssertFalse(badPair.ok, "Mismatched fingerprint must be rejected before PAIR_REQUEST")
        XCTAssertEqual(server.getActivePairing()?.failedAttempts, 0, "Host must record 0 failed PIN attempts")

        let okPairA = await BoBoStreamClient.pairWithPin(
            host: "127.0.0.1", port: boundPort, pin: fpSess.pin, identity: clientA, expectedHostThumbprint: sampleFp
        )
        XCTAssertTrue(okPairA.ok, "Matching fingerprint should pair: \(okPairA.error)")

        let sessB = server.beginPairing(ttlSeconds: 120, persistTrust: true, allowFileAccess: true)
        let okPairB = await BoBoStreamClient.pairWithPin(
            host: "127.0.0.1", port: boundPort, pin: sessB.pin, identity: clientB, expectedHostThumbprint: sampleFp
        )
        XCTAssertTrue(okPairB.ok)

        final class TestThumbBox: @unchecked Sendable {
            private let lock = NSLock()
            private var value = ""
            func set(_ v: String) { lock.lock(); value = v; lock.unlock() }
            func get() -> String { lock.lock(); defer { lock.unlock() }; return value }
        }

        func openFramed() async throws -> (BoBoFramedConnection, String) {
            let box = TestThumbBox()
            let nw = NWConnection(
                host: NWEndpoint.Host("127.0.0.1"),
                port: NWEndpoint.Port(rawValue: UInt16(boundPort))!,
                using: BoBoFramedConnection.makeClientParameters { box.set($0) }
            )
            let fc = BoBoFramedConnection(connection: nw, queueLabel: "com.bobo.test.v774")
            try await fc.start(timeoutSeconds: 5.0)
            return (fc, box.get())
        }

        func openAuthed(_ cid: BoBoIdentityStore) async throws -> BoBoFramedConnection {
            let (fc, srvThumb) = try await openFramed()
            try await fc.sendJson([
                "type": "HELLO",
                "protocol": BoBoProtocol.protocolMagic,
                "protocolVersion": BoBoProtocol.protocolVersion,
                "nodeId": cid.nodeId,
                "deviceCode": cid.deviceCode,
                "deviceName": cid.deviceName,
                "certThumbprint": cid.certThumbprint,
                "clientCertDer": cid.certificateDerBase64
            ])
            let rawAckFrame = try await fc.readFrame(timeoutSeconds: 5.0)
            let ackFrame = try XCTUnwrap(rawAckFrame)
            let ack = try XCTUnwrap(BoBoProtocol.parseJson(ackFrame.payload))
            let nonce = (ack["nonce"] as? String) ?? ""
            try await fc.sendJson([
                "type": "AUTH_PROOF",
                "signature": cid.signAuthChallenge(nonceHex: nonce, hostThumbprint: srvThumb),
                "clientCertDer": cid.certificateDerBase64
            ])
            let rawResFrame = try await fc.readFrame(timeoutSeconds: 5.0)
            let resFrame = try XCTUnwrap(rawResFrame)
            let res = try XCTUnwrap(BoBoProtocol.parseJson(resFrame.payload))
            XCTAssertEqual((res["ok"] as? NSNumber)?.boolValue, true)
            return fc
        }

        // 2. P1-2: Revoking peer A disconnects A & aborts its file transfer while peer B stays alive
        let connA = try await openAuthed(clientA)
        let connB = try await openAuthed(clientB)
        defer { connA.close(); connB.close() }

        try await connA.sendJson([
            "type": "FILE_OFFER",
            "transferId": "applerevoke00001",
            "fileName": "aborted-a.bin",
            "totalBytes": 65536,
            "sha256": String(repeating: "c", count: 64)
        ])
        let rawAccFrame = try await connA.readFrame(timeoutSeconds: 5.0)
        let accFrame = try XCTUnwrap(rawAccFrame)
        let acc = try XCTUnwrap(BoBoProtocol.parseJson(accFrame.payload))
        XCTAssertEqual(acc["type"] as? String, "FILE_ACCEPT")

        hostId.removeAuthorizedPeer(thumbprint: clientA.certThumbprint)
        let closedCount = server.disconnectPeer(nodeId: clientA.nodeId, thumbprint: clientA.certThumbprint)
        XCTAssertEqual(closedCount, 1)

        var aClosed = false
        do {
            if let endF = try await connA.readFrame(timeoutSeconds: 3.0) {
                let endM = BoBoProtocol.parseJson(endF.payload)
                aClosed = (endM?["code"] as? String) == "AUTH_REVOKED"
            } else {
                aClosed = true
            }
        } catch {
            aClosed = true
        }
        XCTAssertTrue(aClosed, "Revoked peer A must receive AUTH_REVOKED or close")

        try await connB.sendJson(["type": "PING", "ts": 77403])
        let rawPongF = try await connB.readFrame(timeoutSeconds: 3.0)
        let pongF = try XCTUnwrap(rawPongF)
        let pong = try XCTUnwrap(BoBoProtocol.parseJson(pongF.payload))
        XCTAssertEqual(pong["type"] as? String, "PONG")
        XCTAssertEqual((pong["ts"] as? NSNumber)?.int64Value, 77403)
        XCTAssertFalse(FileManager.default.fileExists(atPath: dlDir.appendingPathComponent("aborted-a.bin").path))

        // 3. P1-4: Unauthenticated PING squatter must be closed by preAuthTotalTimeoutSeconds
        server.preAuthTotalTimeoutSeconds = 0.9
        let (squatConn, _) = try await openFramed()
        defer { squatConn.close() }
        try await squatConn.sendJson([
            "type": "HELLO",
            "protocol": BoBoProtocol.protocolMagic,
            "protocolVersion": BoBoProtocol.protocolVersion,
            "nodeId": "squatter-apple",
            "deviceCode": "111222333",
            "deviceName": "Squatter",
            "certThumbprint": String(repeating: "d", count: 64)
        ])
        let squatAck = try await squatConn.readFrame(timeoutSeconds: 3.0)
        XCTAssertNotNil(squatAck)

        let start = Date()
        var closedByServer = false
        while Date().timeIntervalSince(start) < 3.5 {
            do {
                try await squatConn.sendJson(["type": "PING", "ts": 1])
                guard (try await squatConn.readFrame(timeoutSeconds: 1.0)) != nil else {
                    closedByServer = true
                    break
                }
                try await Task.sleep(nanoseconds: 150_000_000)
            } catch {
                closedByServer = true
                break
            }
        }
        XCTAssertTrue(closedByServer, "Unauthenticated PING squatter must be terminated by total pre-auth deadline")
    }
}
