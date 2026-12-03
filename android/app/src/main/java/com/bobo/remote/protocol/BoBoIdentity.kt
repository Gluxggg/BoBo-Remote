package com.bobo.remote.protocol

import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.math.BigInteger
import java.nio.charset.StandardCharsets
import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.SecureRandom
import java.security.Signature
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import java.security.spec.PKCS8EncodedKeySpec
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.UUID
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.PBEKeySpec
import javax.crypto.spec.SecretKeySpec
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager
import java.util.Arrays

data class BoBoAuthorizedPeer(
    val nodeId: String,
    val deviceCode: String,
    val deviceName: String,
    val certThumbprint: String,
    val lastHost: String,
    val authorizedAtMs: Long = System.currentTimeMillis()
)

data class BoBoLocalPairSession(
    val pin: String,
    val createdMs: Long,
    val expiresMs: Long,
    var failedAttempts: Int = 0,
    val persistTrust: Boolean = false,
    val allowFileAccess: Boolean = false
) {
    val isExpired: Boolean get() = System.currentTimeMillis() >= expiresMs || failedAttempts >= MAX_FAILED_ATTEMPTS
    val remainingSeconds: Int get() = ((expiresMs - System.currentTimeMillis() + 999L) / 1000L).toInt().coerceAtLeast(0)

    companion object {
        const val MAX_FAILED_ATTEMPTS = 5
    }
}

/**
 * 零外部依赖纯 Kotlin RSA-2048 自签名 X.509 v3 证书、9 位设备码派生与 4 位临时配对码 HMAC 证明。
 * 与 Windows 端 BoBoIdentity.cs 和 Apple 端 BoBoIdentity.swift 保持字节级一致。
 */
class BoBoIdentityStore(
    private val storageDir: File,
    private val defaultDeviceName: String = "Android Phone"
) {
    private val lock = Any()
    private var loaded = false

    lateinit var privateKey: PrivateKey
        private set
    lateinit var certificate: X509Certificate
        private set
    var nodeId: String = ""
        private set
    var certThumbprint: String = ""
        private set
    var deviceCode: String = ""
        private set
    var deviceName: String = defaultDeviceName
        private set

    private val peers = LinkedHashMap<String, BoBoAuthorizedPeer>()
    private val sessionPeers = LinkedHashMap<String, BoBoAuthorizedPeer>()

    val formattedDeviceCode: String get() = formatDeviceCode(deviceCode)
    val certificateDerBase64: String
        get() {
            ensureLoaded()
            return java.util.Base64.getEncoder().encodeToString(certificate.encoded)
        }

    fun signAuthChallenge(nonceHex: String, hostThumbprint: String): String {
        ensureLoaded()
        val msg = buildAuthChallengeBytes(nonceHex, certThumbprint, hostThumbprint)
        val signer = Signature.getInstance("SHA256withRSA")
        signer.initSign(privateKey)
        signer.update(msg)
        return java.util.Base64.getEncoder().encodeToString(signer.sign())
    }

    fun ensureLoaded() {
        synchronized(lock) {
            if (loaded) return
            if (!storageDir.exists()) storageDir.mkdirs()

            val keyFile = File(storageDir, "bobo_identity_key.der")
            val certFile = File(storageDir, "bobo_identity_cert.der")
            val metaFile = File(storageDir, "bobo_identity.json")

            var restored = false
            if (keyFile.exists() && certFile.exists()) {
                try {
                    val keyBytes = keyFile.readBytes()
                    val certBytes = certFile.readBytes()
                    val kf = KeyFactory.getInstance("RSA")
                    privateKey = kf.generatePrivate(PKCS8EncodedKeySpec(keyBytes))
                    val cf = CertificateFactory.getInstance("X.509")
                    certificate = cf.generateCertificate(ByteArrayInputStream(certBytes)) as X509Certificate
                    restored = true
                } catch (_: Exception) {
                    restored = false
                }
            }

            if (!restored) {
                val (kp, cert) = generateSelfSignedRsa2048Cert(BoBoProtocol.TLS_SNI_HOST)
                privateKey = kp.private
                certificate = cert
                keyFile.writeBytes(privateKey.encoded)
                certFile.writeBytes(certificate.encoded)
            }

            certThumbprint = computeCertSha256Hex(certificate.encoded)
            deviceCode = deriveNineDigitCode(certThumbprint)
            nodeId = certThumbprint.substring(0, 24)
            deviceName = defaultDeviceName

            var needSaveMeta = !restored
            if (metaFile.exists()) {
                try {
                    val json = JSONObject(metaFile.readText(StandardCharsets.UTF_8))
                    val savedThumb = json.optString("certThumbprint", "")
                    val savedNode = json.optString("nodeId", "")
                    if (savedNode.isNotBlank() && savedThumb.equals(certThumbprint, ignoreCase = true)) {
                        nodeId = savedNode
                    } else {
                        needSaveMeta = true
                    }
                    val savedName = json.optString("deviceName", "")
                    if (savedName.isNotBlank()) deviceName = savedName
                    val arr = json.optJSONArray("authorizedPeers")
                    if (arr != null) {
                        for (i in 0 until arr.length()) {
                            val p = arr.optJSONObject(i) ?: continue
                            val peer = BoBoAuthorizedPeer(
                                nodeId = p.optString("nodeId", ""),
                                deviceCode = p.optString("deviceCode", ""),
                                deviceName = p.optString("deviceName", ""),
                                certThumbprint = p.optString("certThumbprint", "").lowercase(Locale.US),
                                lastHost = p.optString("lastHost", ""),
                                authorizedAtMs = p.optLong("authorizedAtMs", System.currentTimeMillis())
                            )
                            if (peer.certThumbprint.isNotBlank()) {
                                peers[peer.certThumbprint] = peer
                            }
                        }
                    }
                } catch (_: Exception) {
                    needSaveMeta = true
                }
            } else {
                needSaveMeta = true
            }
            if (nodeId.isBlank()) nodeId = UUID.randomUUID().toString().replace("-", "").substring(0, 24)
            if (needSaveMeta) saveMetaLocked()

            loaded = true
        }
    }

    fun createServerSslContext(): SSLContext {
        ensureLoaded()
        val ks = KeyStore.getInstance(KeyStore.getDefaultType())
        ks.load(null, null)
        val pwd = "bobo6".toCharArray()
        ks.setKeyEntry("bobo", privateKey, pwd, arrayOf(certificate))
        val kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
        kmf.init(ks, pwd)
        val ctx = SSLContext.getInstance("TLSv1.2")
        ctx.init(kmf.keyManagers, null, SecureRandom())
        return ctx
    }

    fun findPeerByNodeId(peerNodeId: String): BoBoAuthorizedPeer? {
        ensureLoaded()
        val nid = peerNodeId.trim()
        if (nid.isEmpty()) return null
        synchronized(lock) {
            return peers.values.firstOrNull { it.nodeId.equals(nid, ignoreCase = true) }
                ?: sessionPeers.values.firstOrNull { it.nodeId.equals(nid, ignoreCase = true) }
        }
    }

    fun isPeerAuthorized(peerNodeId: String, peerThumbprint: String): Boolean {
        ensureLoaded()
        val normNode = peerNodeId.trim()
        val normThumb = peerThumbprint.trim().lowercase(Locale.US)
        if (normNode.isEmpty() || normThumb.isEmpty()) return false
        synchronized(lock) {
            return peers.values.any {
                it.nodeId.equals(normNode, ignoreCase = true) && it.certThumbprint == normThumb
            } || sessionPeers.values.any {
                it.nodeId.equals(normNode, ignoreCase = true) && it.certThumbprint == normThumb
            }
        }
    }

    fun isPersistentlyAuthorized(peerNodeId: String, peerThumbprint: String): Boolean {
        ensureLoaded()
        val normNode = peerNodeId.trim()
        val normThumb = peerThumbprint.trim().lowercase(Locale.US)
        if (normNode.isEmpty() || normThumb.isEmpty()) return false
        synchronized(lock) {
            return peers.values.any {
                it.nodeId.equals(normNode, ignoreCase = true) && it.certThumbprint == normThumb
            }
        }
    }

    fun authorizeSessionPeer(peer: BoBoAuthorizedPeer): Boolean {
        ensureLoaded()
        val normThumb = peer.certThumbprint.trim().lowercase(Locale.US)
        val nodeId = peer.nodeId.trim()
        if (nodeId.isEmpty() || !BoBoProtocol.isValidHexSha256(normThumb)) return false
        synchronized(lock) {
            if (peers.values.any { it.nodeId.equals(nodeId, ignoreCase = true) != (it.certThumbprint == normThumb) }) {
                return false
            }
            sessionPeers.values.removeAll { it.nodeId.equals(nodeId, ignoreCase = true) && it.certThumbprint != normThumb }
            sessionPeers[normThumb] = peer.copy(nodeId = nodeId, certThumbprint = normThumb)
            return true
        }
    }

    fun revokeSessionPeer(peerNodeId: String) {
        val nid = peerNodeId.trim()
        if (nid.isEmpty()) return
        synchronized(lock) {
            sessionPeers.values.removeAll { it.nodeId.equals(nid, ignoreCase = true) }
        }
    }

    fun authorizeOrUpdatePeer(peer: BoBoAuthorizedPeer): Boolean {
        ensureLoaded()
        val normThumb = peer.certThumbprint.trim().lowercase(Locale.US)
        val nodeId = peer.nodeId.trim()
        if (nodeId.isEmpty() || !BoBoProtocol.isValidHexSha256(normThumb)) return false
        synchronized(lock) {
            if (peers.values.any { it.nodeId.equals(nodeId, ignoreCase = true) != (it.certThumbprint == normThumb) }) {
                return false
            }
            peers[normThumb] = peer.copy(nodeId = nodeId, certThumbprint = normThumb)
            saveMetaLocked()
            return true
        }
    }

    fun listAuthorizedPeers(): List<BoBoAuthorizedPeer> {
        ensureLoaded()
        synchronized(lock) {
            return peers.values.toList()
        }
    }

    fun removeAuthorizedPeer(thumbprint: String) {
        ensureLoaded()
        synchronized(lock) {
            if (peers.remove(thumbprint.trim().lowercase(Locale.US)) != null) {
                saveMetaLocked()
            }
        }
    }

    fun findPeerByCodeOrHost(query: String): BoBoAuthorizedPeer? {
        ensureLoaded()
        val normCode = normalizeDeviceCode(query)
        val trimmed = query.trim()
        synchronized(lock) {
            return peers.values.firstOrNull {
                (normCode.length == 9 && normalizeDeviceCode(it.deviceCode) == normCode) ||
                    it.lastHost.equals(trimmed, ignoreCase = true)
            }
        }
    }

    private fun saveMetaLocked() {
        try {
            val root = JSONObject()
            root.put("nodeId", nodeId)
            root.put("deviceCode", deviceCode)
            root.put("deviceName", deviceName)
            root.put("certThumbprint", certThumbprint)
            val arr = JSONArray()
            for (p in peers.values) {
                arr.put(JSONObject().apply {
                    put("nodeId", p.nodeId)
                    put("deviceCode", p.deviceCode)
                    put("deviceName", p.deviceName)
                    put("certThumbprint", p.certThumbprint)
                    put("lastHost", p.lastHost)
                    put("authorizedAtMs", p.authorizedAtMs)
                })
            }
            root.put("authorizedPeers", arr)
            File(storageDir, "bobo_identity.json").writeText(root.toString(2), StandardCharsets.UTF_8)
        } catch (_: Exception) {
        }
    }

    /**
     * 导出加密的身份私钥、证书、9 位设备码与已授权信任设备名单（PBKDF2-HMAC-SHA256 + AES-256-GCM）。
     * 用于 Android 从 v7.5.0/v7.6.0 临时签名迁移至持久化正式签名时无损保留配对关系。
     */
    fun exportEncryptedBackup(passphrase: String, extraState: JSONObject? = null): String {
        require(passphrase.length >= 4) { "备份口令至少需要 4 个字符" }
        ensureLoaded()
        val inner = JSONObject()
        synchronized(lock) {
            inner.put("nodeId", nodeId)
            inner.put("deviceCode", deviceCode)
            inner.put("deviceName", deviceName)
            inner.put("certThumbprint", certThumbprint)
            inner.put("privateKeyDerB64", java.util.Base64.getEncoder().encodeToString(privateKey.encoded))
            inner.put("certificateDerB64", java.util.Base64.getEncoder().encodeToString(certificate.encoded))
            val arr = JSONArray()
            for (p in peers.values) {
                arr.put(JSONObject().apply {
                    put("nodeId", p.nodeId)
                    put("deviceCode", p.deviceCode)
                    put("deviceName", p.deviceName)
                    put("certThumbprint", p.certThumbprint)
                    put("lastHost", p.lastHost)
                    put("authorizedAtMs", p.authorizedAtMs)
                })
            }
            inner.put("authorizedPeers", arr)
            if (extraState != null) inner.put("extraState", extraState)
        }

        val salt = ByteArray(16).also { secureRandom.nextBytes(it) }
        val iv = ByteArray(12).also { secureRandom.nextBytes(it) }
        val rawKey = deriveBackupAesKeyBytes(passphrase, salt, BACKUP_PBKDF2_ITERATIONS)
        val plain = inner.toString().toByteArray(StandardCharsets.UTF_8)
        return try {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(rawKey, "AES"), GCMParameterSpec(128, iv))
            val ct = cipher.doFinal(plain)
            JSONObject().apply {
                put("format", BACKUP_FORMAT_MAGIC)
                put("version", 1)
                put("kdf", "PBKDF2WithHmacSHA256")
                put("iterations", BACKUP_PBKDF2_ITERATIONS)
                put("salt", java.util.Base64.getEncoder().encodeToString(salt))
                put("iv", java.util.Base64.getEncoder().encodeToString(iv))
                put("ct", java.util.Base64.getEncoder().encodeToString(ct))
            }.toString(2)
        } finally {
            Arrays.fill(rawKey, 0.toByte())
            Arrays.fill(plain, 0.toByte())
        }
    }

    /**
     * 解密并校验身份私钥、X.509 证书匹配性及已授权信任设备名单后落盘替换当前实例状态。
     */
    fun importEncryptedBackup(backupJson: String, passphrase: String): JSONObject? {
        require(passphrase.length >= 4) { "请输入至少 4 位备份口令" }
        ensureLoaded()
        val env = JSONObject(backupJson.trim())
        require(env.optString("format", "") == BACKUP_FORMAT_MAGIC) { "不是有效的 BoBo 身份备份文件" }
        val version = env.optInt("version", 0)
        require(version == 1) { "不支持的备份文件版本: $version" }
        val iters = env.optInt("iterations", BACKUP_PBKDF2_ITERATIONS).coerceIn(10_000, 600_000)
        val salt = java.util.Base64.getDecoder().decode(env.getString("salt"))
        val iv = java.util.Base64.getDecoder().decode(env.getString("iv"))
        val ct = java.util.Base64.getDecoder().decode(env.getString("ct"))
        require(salt.size == 16 && iv.size == 12 && ct.size >= 16) { "备份文件加密参数损坏" }

        val rawKey = deriveBackupAesKeyBytes(passphrase, salt, iters)
        val plain = try {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(rawKey, "AES"), GCMParameterSpec(128, iv))
            cipher.doFinal(ct)
        } finally {
            Arrays.fill(rawKey, 0.toByte())
        }

        val inner = try {
            JSONObject(String(plain, StandardCharsets.UTF_8))
        } finally {
            Arrays.fill(plain, 0.toByte())
        }

        val keyBytes = java.util.Base64.getDecoder().decode(inner.getString("privateKeyDerB64"))
        val certBytes = java.util.Base64.getDecoder().decode(inner.getString("certificateDerB64"))
        val importedPriv = KeyFactory.getInstance("RSA").generatePrivate(PKCS8EncodedKeySpec(keyBytes))
        val importedCert = CertificateFactory.getInstance("X.509")
            .generateCertificate(ByteArrayInputStream(certBytes)) as X509Certificate

        // Cryptographically prove the private key corresponds to the certificate's public key
        val probe = ByteArray(32).also { secureRandom.nextBytes(it) }
        val signer = Signature.getInstance("SHA256withRSA").apply {
            initSign(importedPriv)
            update(probe)
        }
        val sig = signer.sign()
        val verifier = Signature.getInstance("SHA256withRSA").apply {
            initVerify(importedCert.publicKey)
            update(probe)
        }
        require(verifier.verify(sig)) { "备份中的私钥与证书不匹配" }

        val actualThumb = computeCertSha256Hex(importedCert.encoded)
        val claimedThumb = inner.optString("certThumbprint", "")
        require(claimedThumb.isBlank() || fixedTimeEqualsHex(actualThumb, claimedThumb)) { "证书指纹校验失败" }
        val derivedCode = deriveNineDigitCode(actualThumb)
        val importedNode = inner.optString("nodeId", "").ifBlank { actualThumb.substring(0, 24) }
        val importedName = inner.optString("deviceName", "").ifBlank { deviceName }

        val restoredPeers = LinkedHashMap<String, BoBoAuthorizedPeer>()
        val arr = inner.optJSONArray("authorizedPeers")
        if (arr != null) {
            for (i in 0 until arr.length()) {
                val p = arr.optJSONObject(i) ?: continue
                val thumb = p.optString("certThumbprint", "").trim().lowercase(Locale.US)
                val nid = p.optString("nodeId", "").trim()
                if (nid.isNotEmpty() && BoBoProtocol.isValidHexSha256(thumb)) {
                    restoredPeers[thumb] = BoBoAuthorizedPeer(
                        nodeId = nid,
                        deviceCode = p.optString("deviceCode", ""),
                        deviceName = p.optString("deviceName", ""),
                        certThumbprint = thumb,
                        lastHost = p.optString("lastHost", ""),
                        authorizedAtMs = p.optLong("authorizedAtMs", System.currentTimeMillis())
                    )
                }
            }
        }

        synchronized(lock) {
            if (!storageDir.exists()) storageDir.mkdirs()
            val keyTmp = File(storageDir, "bobo_identity_key.der.tmp")
            val certTmp = File(storageDir, "bobo_identity_cert.der.tmp")
            keyTmp.writeBytes(importedPriv.encoded)
            certTmp.writeBytes(importedCert.encoded)
            val keyDst = File(storageDir, "bobo_identity_key.der")
            val certDst = File(storageDir, "bobo_identity_cert.der")
            if (keyDst.exists()) keyDst.delete()
            if (certDst.exists()) certDst.delete()
            check(keyTmp.renameTo(keyDst) && certTmp.renameTo(certDst)) { "保存恢复密钥文件失败" }

            privateKey = importedPriv
            certificate = importedCert
            certThumbprint = actualThumb
            deviceCode = derivedCode
            nodeId = importedNode
            deviceName = importedName
            peers.clear()
            peers.putAll(restoredPeers)
            saveMetaLocked()
            loaded = true
        }
        return inner.optJSONObject("extraState")
    }

    companion object {
        private const val BACKUP_FORMAT_MAGIC = "BoBoIdentityBackup"
        private const val BACKUP_PBKDF2_ITERATIONS = 120_000
        private val secureRandom = SecureRandom()

        private fun deriveBackupAesKeyBytes(passphrase: String, salt: ByteArray, iterations: Int): ByteArray {
            val spec = PBEKeySpec(passphrase.toCharArray(), salt, iterations, 256)
            return try {
                SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(spec).encoded
            } finally {
                spec.clearPassword()
            }
        }

        fun computeCertSha256Hex(derBytes: ByteArray): String {
            val digest = MessageDigest.getInstance("SHA-256").digest(derBytes)
            return BoBoProtocol.bytesToHex(digest)
        }

        fun deriveNineDigitCode(thumbprintHex: String): String {
            val input = ("BOBO6-CODE:" + thumbprintHex.lowercase(Locale.US)).toByteArray(StandardCharsets.UTF_8)
            val hash = MessageDigest.getInstance("SHA-256").digest(input)
            val u32 = BoBoProtocol.readUInt32LE(hash, 0)
            val code = (u32 % 900_000_000L) + 100_000_000L
            return code.toString()
        }

        fun computePinProof(
            pin: String,
            nonceHex: String,
            clientThumbprint: String,
            hostThumbprint: String
        ): String {
            val keyBytes = ("BOBO6-PIN:$pin").toByteArray(StandardCharsets.UTF_8)
            val msg = (nonceHex.lowercase(Locale.US) + "|" +
                clientThumbprint.lowercase(Locale.US) + "|" +
                hostThumbprint.lowercase(Locale.US)).toByteArray(StandardCharsets.UTF_8)
            val mac = Mac.getInstance("HmacSHA256")
            mac.init(SecretKeySpec(keyBytes, "HmacSHA256"))
            return BoBoProtocol.bytesToHex(mac.doFinal(msg))
        }

        fun fixedTimeEqualsHex(a: String, b: String): Boolean {
            if (a.length != b.length || a.isEmpty()) return false
            var diff = 0
            for (i in a.indices) {
                diff = diff or (a[i].lowercaseChar().code xor b[i].lowercaseChar().code)
            }
            return diff == 0
        }

        fun buildAuthChallengeBytes(
            nonceHex: String,
            clientThumbprint: String,
            hostThumbprint: String
        ): ByteArray {
            val canonical = "BOBO6-AUTH:" +
                nonceHex.trim().lowercase(Locale.US) + "|" +
                clientThumbprint.trim().lowercase(Locale.US) + "|" +
                hostThumbprint.trim().lowercase(Locale.US)
            return canonical.toByteArray(StandardCharsets.UTF_8)
        }

        fun verifyAuthChallenge(
            clientCertDerBase64: String,
            expectedClientThumbprint: String,
            nonceHex: String,
            hostThumbprint: String,
            signatureBase64: String
        ): Boolean {
            if (clientCertDerBase64.isBlank() || expectedClientThumbprint.isBlank() ||
                nonceHex.isBlank() || hostThumbprint.isBlank() || signatureBase64.isBlank()
            ) {
                return false
            }
            return try {
                val der = java.util.Base64.getDecoder().decode(clientCertDerBase64.trim())
                if (der.size !in 128..16384) return false
                val actualThumb = computeCertSha256Hex(der)
                if (!fixedTimeEqualsHex(actualThumb, expectedClientThumbprint.trim())) return false
                val sig = java.util.Base64.getDecoder().decode(signatureBase64.trim())
                if (sig.size !in 64..1024) return false
                val cf = CertificateFactory.getInstance("X.509")
                val cert = cf.generateCertificate(ByteArrayInputStream(der)) as X509Certificate
                val verifier = Signature.getInstance("SHA256withRSA")
                verifier.initVerify(cert.publicKey)
                verifier.update(buildAuthChallengeBytes(nonceHex, actualThumb, hostThumbprint))
                verifier.verify(sig)
            } catch (_: Exception) {
                false
            }
        }

        fun generateFourDigitPin(): String {
            val n = secureRandom.nextInt(10000)
            return String.format(Locale.US, "%04d", n)
        }

        fun generateNonceHex(bytes: Int = 16): String {
            val buf = ByteArray(bytes)
            secureRandom.nextBytes(buf)
            return BoBoProtocol.bytesToHex(buf)
        }

        fun normalizeDeviceCode(input: String): String = input.filter { it.isDigit() }

        fun formatDeviceCode(code: String): String {
            val digits = normalizeDeviceCode(code)
            return if (digits.length == 9) {
                "${digits.substring(0, 3)} ${digits.substring(3, 6)} ${digits.substring(6, 9)}"
            } else {
                digits
            }
        }

        fun createCapturingClientSslContext(onServerThumbprint: (String) -> Unit): SSLContext {
            val tm = object : X509TrustManager {
                override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = Unit
                override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                    val leaf = chain?.firstOrNull()
                        ?: throw java.security.cert.CertificateException("Empty server certificate chain")
                    onServerThumbprint(computeCertSha256Hex(leaf.encoded))
                }
                override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
            }
            val ctx = SSLContext.getInstance("TLSv1.2")
            ctx.init(null, arrayOf<TrustManager>(tm), secureRandom)
            return ctx
        }

        /**
         * 纯 ASN.1 DER 构造自签名 RSA-2048 X.509 v3 证书（不依赖 sun.security 或 BouncyCastle）。
         */
        fun generateSelfSignedRsa2048Cert(commonName: String): Pair<KeyPair, X509Certificate> {
            val kpg = KeyPairGenerator.getInstance("RSA")
            kpg.initialize(2048, secureRandom)
            val kp = kpg.generateKeyPair()

            val serialBytes = ByteArray(16).also { secureRandom.nextBytes(it) }
            serialBytes[0] = (serialBytes[0].toInt() and 0x7F).toByte()
            if (serialBytes[0].toInt() == 0) serialBytes[0] = 1
            val serial = BigInteger(1, serialBytes)

            val now = System.currentTimeMillis()
            val notBefore = Date(now - 86_400_000L) // -1 day for clock skew
            val notAfter = Date(now + 10L * 365L * 86_400_000L) // +10 years

            // sha256WithRSAEncryption OID: 1.2.840.113549.1.1.11
            val sigAlgId = derSeq(
                derOid(intArrayOf(1, 2, 840, 113549, 1, 1, 11)),
                byteArrayOf(0x05, 0x00) // NULL
            )

            // X.500 Name: CN=<commonName> (OID 2.5.4.3)
            val dn = derSeq(
                derSet(
                    derSeq(
                        derOid(intArrayOf(2, 5, 4, 3)),
                        derUtf8String(commonName)
                    )
                )
            )

            val validity = derSeq(derUtcTime(notBefore), derUtcTime(notAfter))

            // SubjectAltName extension: DNS:<commonName> (OID 2.5.29.17)
            val sanValue = derSeq(derContextPrimitive(2, commonName.toByteArray(StandardCharsets.US_ASCII)))
            val sanExt = derSeq(
                derOid(intArrayOf(2, 5, 29, 17)),
                derOctetString(sanValue)
            )
            // BasicConstraints: CA=FALSE (OID 2.5.29.19)
            val bcExt = derSeq(
                derOid(intArrayOf(2, 5, 29, 19)),
                byteArrayOf(0x01, 0x01, 0xFF.toByte()), // critical = TRUE
                derOctetString(derSeq())
            )
            val extensions = derExplicitTag(3, derSeq(bcExt, sanExt))

            val tbs = derSeq(
                derExplicitTag(0, derInteger(BigInteger.valueOf(2))), // version v3
                derInteger(serial),
                sigAlgId,
                dn,
                validity,
                dn,
                kp.public.encoded, // already DER SubjectPublicKeyInfo
                extensions
            )

            val signer = Signature.getInstance("SHA256withRSA")
            signer.initSign(kp.private)
            signer.update(tbs)
            val signatureBytes = signer.sign()

            val fullCert = derSeq(
                tbs,
                sigAlgId,
                derBitString(signatureBytes)
            )

            val cf = CertificateFactory.getInstance("X.509")
            val cert = cf.generateCertificate(ByteArrayInputStream(fullCert)) as X509Certificate
            return Pair(kp, cert)
        }

        private fun derTag(tag: Int, content: ByteArray): ByteArray {
            val out = ByteArrayOutputStream(content.size + 6)
            out.write(tag)
            val len = content.size
            when {
                len < 0x80 -> out.write(len)
                len <= 0xFF -> {
                    out.write(0x81)
                    out.write(len)
                }
                len <= 0xFFFF -> {
                    out.write(0x82)
                    out.write((len ushr 8) and 0xFF)
                    out.write(len and 0xFF)
                }
                else -> {
                    out.write(0x83)
                    out.write((len ushr 16) and 0xFF)
                    out.write((len ushr 8) and 0xFF)
                    out.write(len and 0xFF)
                }
            }
            out.write(content)
            return out.toByteArray()
        }

        private fun concat(vararg parts: ByteArray): ByteArray {
            val out = ByteArrayOutputStream()
            for (p in parts) out.write(p)
            return out.toByteArray()
        }

        private fun derSeq(vararg items: ByteArray) = derTag(0x30, concat(*items))
        private fun derSet(vararg items: ByteArray) = derTag(0x31, concat(*items))
        private fun derExplicitTag(num: Int, inner: ByteArray) = derTag(0xA0 or num, inner)
        private fun derContextPrimitive(num: Int, bytes: ByteArray) = derTag(0x80 or num, bytes)
        private fun derInteger(v: BigInteger) = derTag(0x02, v.toByteArray())
        private fun derOctetString(b: ByteArray) = derTag(0x04, b)
        private fun derUtf8String(s: String) = derTag(0x0C, s.toByteArray(StandardCharsets.UTF_8))

        private fun derBitString(bytes: ByteArray): ByteArray {
            val body = ByteArray(bytes.size + 1)
            body[0] = 0
            System.arraycopy(bytes, 0, body, 1, bytes.size)
            return derTag(0x03, body)
        }

        private fun derUtcTime(date: Date): ByteArray {
            val fmt = SimpleDateFormat("yyMMddHHmmss'Z'", Locale.US)
            fmt.timeZone = TimeZone.getTimeZone("UTC")
            return derTag(0x17, fmt.format(date).toByteArray(StandardCharsets.US_ASCII))
        }

        private fun derOid(arcs: IntArray): ByteArray {
            val out = ByteArrayOutputStream()
            out.write(arcs[0] * 40 + arcs[1])
            for (i in 2 until arcs.size) {
                var v = arcs[i]
                val stack = IntArray(6)
                var top = 0
                stack[top++] = v and 0x7F
                v = v ushr 7
                while (v > 0) {
                    stack[top++] = (v and 0x7F) or 0x80
                    v = v ushr 7
                }
                for (k in top - 1 downTo 0) out.write(stack[k])
            }
            return derTag(0x06, out.toByteArray())
        }
    }
}
