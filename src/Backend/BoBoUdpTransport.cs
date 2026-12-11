using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace DualRemote
{
    internal enum BoBoUdpPacketType : byte
    {
        Hello = 1,
        HelloAck = 2,
        VideoShard = 3,
        Audio = 4,
        Input = 5,
        Ping = 6,
        Pong = 7,
        CursorShape = 8,
        Feedback = 9,
        Nack = 10,
        AudioAac = 11,
        AudioRed = 12
    }

    internal enum BoBoUdpCipherMode : byte
    {
        Aes128CtrHmac = 0,
        Aes128Gcm = 1
    }

    internal enum BoBoCongestionSignal : byte
    {
        Normal = 0,
        Hold = 1,
        Overuse = 2
    }

    /// <summary>
    /// BoBo 加密低延迟 UDP 媒体与输入传输核心：
    /// - 支持标准 AEAD `AES-128-GCM`（128-bit 认证标签 + Windows CNG 原生 bcrypt.dll，默认协商）并向后兼容 v7.2 `AES-128-CTR + HMAC-SHA256`；
    /// - 密钥通过已认证的 TLS 1.2 通道按会话动态下发（32 字节会话主密钥），按方向派生独立子密钥防反射；
    /// - 单包总长严格控制在 ≤1220 字节，严格执行序号上限（0xFFFFFF00）防 Nonce 复用、先验签后更新 512 包防重放窗口，并在 Dispose 时清零密钥材料。
    /// </summary>
    internal sealed class BoBoUdpCrypto : IDisposable
    {
        internal const int HeaderBytes = 9;         // sessionId(4) + seq(4) + pktType(1)
        internal const int TagBytes = 8;            // legacy truncated HMAC-SHA256 (64-bit)
        internal const int GcmTagBytes = 16;        // standard AEAD AES-128-GCM tag (128-bit)
        internal const int OverheadBytes = HeaderBytes + TagBytes;       // legacy min datagram overhead (17B)
        internal const int GcmOverheadBytes = HeaderBytes + GcmTagBytes; // AEAD GCM datagram overhead (25B)
        internal const uint MaxSafeSequence = 0xFFFFFF00u;               // fail-closed before 32-bit wrap / nonce reuse

        private static readonly object CngInitGate = new object();
        private static IntPtr sharedGcmAlgHandle;
        private static int sharedGcmKeyObjLength;

        [StructLayout(LayoutKind.Sequential)]
        private struct BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO
        {
            public int cbSize;
            public int dwInfoVersion;
            public IntPtr pbNonce;
            public int cbNonce;
            public IntPtr pbAuthData;
            public int cbAuthData;
            public IntPtr pbTag;
            public int cbTag;
            public IntPtr pbMacContext;
            public int cbMacContext;
            public int cbAAD;
            public long cbData;
            public int dwFlags;
        }

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptOpenAlgorithmProvider(out IntPtr phAlgorithm, string pszAlgId, string pszImplementation, uint dwFlags);

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptSetProperty(IntPtr hObject, string pszProperty, byte[] pbInput, int cbInput, uint dwFlags);

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptGetProperty(IntPtr hObject, string pszProperty, byte[] pbOutput, int cbOutput, out int pcbResult, uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptGenerateSymmetricKey(IntPtr hAlgorithm, out IntPtr phKey, IntPtr pbKeyObject, int cbKeyObject, byte[] pbSecret, int cbSecret, uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptDestroyKey(IntPtr hKey);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptEncrypt(
            IntPtr hKey,
            byte[] pbInput,
            int cbInput,
            ref BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO pPaddingInfo,
            byte[] pbIV,
            int cbIV,
            byte[] pbOutput,
            int cbOutput,
            out int pcbResult,
            uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptDecrypt(
            IntPtr hKey,
            byte[] pbInput,
            int cbInput,
            ref BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO pPaddingInfo,
            byte[] pbIV,
            int cbIV,
            byte[] pbOutput,
            int cbOutput,
            out int pcbResult,
            uint dwFlags);

        private readonly uint sessionId;
        private readonly BoBoUdpCipherMode cipherMode;
        private readonly byte sendDir;
        private readonly byte recvDir;
        private readonly byte[] encAesKey;
        private readonly byte[] encHmacKey;
        private readonly byte[] decAesKey;
        private readonly byte[] decHmacKey;
        private readonly byte[] punchHmacKey;
        private readonly object encGate = new object();
        private readonly object decGate = new object();

        // Legacy CTR+HMAC primitives (when cipherMode == Aes128CtrHmac)
        private readonly AesCryptoServiceProvider encAes;
        private readonly AesCryptoServiceProvider decAes;
        private readonly ICryptoTransform encBlock;
        private readonly ICryptoTransform decBlock;
        private readonly HMACSHA256 encHmac;
        private readonly HMACSHA256 decHmac;
        private byte[] encCtrBatch;
        private byte[] encKsBatch;
        private byte[] decCtrBatch;
        private byte[] decKsBatch;

        // Standard AEAD AES-128-GCM primitives (when cipherMode == Aes128Gcm)
        private IntPtr encGcmKeyHandle;
        private IntPtr encGcmKeyObj;
        private IntPtr decGcmKeyHandle;
        private IntPtr decGcmKeyObj;
        private readonly byte[] encNonceScratch = new byte[12];
        private readonly byte[] decNonceScratch = new byte[12];
        private readonly byte[] encHeaderScratch = new byte[HeaderBytes];
        private readonly byte[] decHeaderScratch = new byte[HeaderBytes];
        private readonly byte[] encTagScratch = new byte[GcmTagBytes];
        private readonly byte[] decTagScratch = new byte[GcmTagBytes];
        private readonly byte[] emptyDummy = new byte[1];

        private uint sendSeq;
        private bool hasRecvSeq;
        private uint maxRecvSeq;
        private readonly ulong[] replayMask = new ulong[8]; // 512-packet sliding anti-replay window
        private volatile bool disposed;

        internal BoBoUdpCrypto(uint sessionId, byte[] key32, bool isHost)
            : this(sessionId, key32, isHost, BoBoUdpCipherMode.Aes128CtrHmac)
        {
        }

        internal BoBoUdpCrypto(uint sessionId, byte[] key32, bool isHost, BoBoUdpCipherMode cipherMode)
        {
            if (key32 == null || key32.Length < 32)
                throw new ArgumentException("UDP session key must be at least 32 bytes.");

            this.sessionId = sessionId;
            this.cipherMode = cipherMode;
            sendDir = isHost ? (byte)1 : (byte)0;
            recvDir = isHost ? (byte)0 : (byte)1;

            if (cipherMode == BoBoUdpCipherMode.Aes128Gcm)
            {
                byte[] h2c = DeriveDirectionKey(key32, sessionId, "BoBo7.3-UDP-GCM-H2C");
                byte[] c2h = DeriveDirectionKey(key32, sessionId, "BoBo7.3-UDP-GCM-C2H");
                byte[] txMat = isHost ? h2c : c2h;
                byte[] rxMat = isHost ? c2h : h2c;

                encAesKey = new byte[16];
                decAesKey = new byte[16];
                encHmacKey = null;
                decHmacKey = null;
                Buffer.BlockCopy(txMat, 0, encAesKey, 0, 16);
                Buffer.BlockCopy(rxMat, 0, decAesKey, 0, 16);
                Array.Clear(h2c, 0, h2c.Length);
                Array.Clear(c2h, 0, c2h.Length);

                CreateCngGcmKey(encAesKey, out encGcmKeyHandle, out encGcmKeyObj);
                try
                {
                    CreateCngGcmKey(decAesKey, out decGcmKeyHandle, out decGcmKeyObj);
                }
                catch
                {
                    DestroyCngGcmKey(ref encGcmKeyHandle, ref encGcmKeyObj);
                    throw;
                }
            }
            else
            {
                byte[] h2c = DeriveDirectionKey(key32, sessionId, "BoBo6.3-UDP-H2C");
                byte[] c2h = DeriveDirectionKey(key32, sessionId, "BoBo6.3-UDP-C2H");
                byte[] txMat = isHost ? h2c : c2h;
                byte[] rxMat = isHost ? c2h : h2c;

                encAesKey = new byte[16];
                encHmacKey = new byte[16];
                decAesKey = new byte[16];
                decHmacKey = new byte[16];
                Buffer.BlockCopy(txMat, 0, encAesKey, 0, 16);
                Buffer.BlockCopy(txMat, 16, encHmacKey, 0, 16);
                Buffer.BlockCopy(rxMat, 0, decAesKey, 0, 16);
                Buffer.BlockCopy(rxMat, 16, decHmacKey, 0, 16);
                Array.Clear(h2c, 0, h2c.Length);
                Array.Clear(c2h, 0, c2h.Length);

                encCtrBatch = new byte[1536];
                encKsBatch = new byte[1536];
                decCtrBatch = new byte[1536];
                decKsBatch = new byte[1536];
                encAes = new AesCryptoServiceProvider { Key = encAesKey, Mode = CipherMode.ECB, Padding = PaddingMode.None };
                decAes = new AesCryptoServiceProvider { Key = decAesKey, Mode = CipherMode.ECB, Padding = PaddingMode.None };
                encBlock = encAes.CreateEncryptor();
                decBlock = decAes.CreateEncryptor();
                encHmac = new HMACSHA256(encHmacKey);
                decHmac = new HMACSHA256(decHmacKey);
            }
            punchHmacKey = DeriveDirectionKey(key32, sessionId, "BoBo7.6-UDP-PUNCH");
        }

        private static void EnsureCngGcmProvider(out IntPtr hAlg, out int objLen)
        {
            lock (CngInitGate)
            {
                if (sharedGcmAlgHandle == IntPtr.Zero)
                {
                    IntPtr alg;
                    int st = BCryptOpenAlgorithmProvider(out alg, "AES", null, 0);
                    if (st != 0) throw new CryptographicException("BCryptOpenAlgorithmProvider(AES) failed: 0x" + st.ToString("X8"));
                    byte[] gcmMode = Encoding.Unicode.GetBytes("ChainingModeGCM\0");
                    st = BCryptSetProperty(alg, "ChainingMode", gcmMode, gcmMode.Length, 0);
                    if (st != 0) throw new CryptographicException("BCryptSetProperty(ChainingModeGCM) failed: 0x" + st.ToString("X8"));
                    byte[] lenBuf = new byte[4];
                    int cbRes;
                    st = BCryptGetProperty(alg, "ObjectLength", lenBuf, 4, out cbRes, 0);
                    if (st != 0 || cbRes != 4) throw new CryptographicException("BCryptGetProperty(ObjectLength) failed: 0x" + st.ToString("X8"));
                    sharedGcmKeyObjLength = BitConverter.ToInt32(lenBuf, 0);
                    sharedGcmAlgHandle = alg;
                }
                hAlg = sharedGcmAlgHandle;
                objLen = sharedGcmKeyObjLength;
            }
        }

        private static void CreateCngGcmKey(byte[] key16, out IntPtr hKey, out IntPtr hKeyObj)
        {
            IntPtr hAlg;
            int objLen;
            EnsureCngGcmProvider(out hAlg, out objLen);
            hKeyObj = Marshal.AllocHGlobal(objLen);
            hKey = IntPtr.Zero;
            int st = BCryptGenerateSymmetricKey(hAlg, out hKey, hKeyObj, objLen, key16, key16.Length, 0);
            if (st != 0 || hKey == IntPtr.Zero)
            {
                Marshal.FreeHGlobal(hKeyObj);
                hKeyObj = IntPtr.Zero;
                throw new CryptographicException("BCryptGenerateSymmetricKey(AES-GCM) failed: 0x" + st.ToString("X8"));
            }
        }

        private static void DestroyCngGcmKey(ref IntPtr hKey, ref IntPtr hKeyObj)
        {
            if (hKey != IntPtr.Zero)
            {
                try { BCryptDestroyKey(hKey); } catch { }
                hKey = IntPtr.Zero;
            }
            if (hKeyObj != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(hKeyObj);
                hKeyObj = IntPtr.Zero;
            }
        }

        internal static byte[] DeriveDirectionKey(byte[] masterKey32, uint sid, string label)
        {
            byte[] labelBytes = Encoding.ASCII.GetBytes(label);
            byte[] msg = new byte[labelBytes.Length + 4];
            Buffer.BlockCopy(labelBytes, 0, msg, 0, labelBytes.Length);
            WriteUInt32LE(msg, labelBytes.Length, sid);
            using (var h = new HMACSHA256(masterKey32))
            {
                return h.ComputeHash(msg);
            }
        }

        internal uint SessionId { get { return sessionId; } }
        internal BoBoUdpCipherMode CipherModeKind { get { return cipherMode; } }
        internal int ActiveOverheadBytes { get { return cipherMode == BoBoUdpCipherMode.Aes128Gcm ? GcmOverheadBytes : OverheadBytes; } }

        internal void ForceSendSeqForTest(uint nextBeforeIncrement)
        {
            lock (encGate)
            {
                sendSeq = nextBeforeIncrement;
            }
        }

        internal static byte[] GenerateRandomKey32()
        {
            byte[] key = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(key);
            }
            return key;
        }

        internal const int StatelessPunchBytes = 32;

        internal byte[] BuildStatelessPunchProbe()
        {
            if (disposed || punchHmacKey == null) return null;
            byte[] pkt = new byte[StatelessPunchBytes];
            WriteUInt32LE(pkt, 0, sessionId);
            pkt[4] = 0x42; // B
            pkt[5] = 0x4F; // O
            pkt[6] = 0x50; // P
            pkt[7] = 0x37; // 7
            WriteInt64LE(pkt, 8, Stopwatch.GetTimestamp());
            using (var h = new HMACSHA256(punchHmacKey))
            {
                byte[] tag = h.ComputeHash(pkt, 0, 16);
                Buffer.BlockCopy(tag, 0, pkt, 16, 16);
            }
            return pkt;
        }

        internal static bool IsPossibleStatelessPunchProbe(byte[] buf, int length)
        {
            return buf != null && length == StatelessPunchBytes &&
                buf[4] == 0x42 && buf[5] == 0x4F && buf[6] == 0x50 && buf[7] == 0x37;
        }

        internal bool TryVerifyStatelessPunchProbe(byte[] buf, int length)
        {
            if (disposed || punchHmacKey == null || !IsPossibleStatelessPunchProbe(buf, length)) return false;
            if (ReadUInt32LE(buf, 0) != sessionId) return false;
            byte[] tag;
            using (var h = new HMACSHA256(punchHmacKey))
            {
                tag = h.ComputeHash(buf, 0, 16);
            }
            uint diff = 0;
            for (int i = 0; i < 16; i++)
            {
                diff |= (uint)(buf[16 + i] ^ tag[i]);
            }
            return diff == 0;
        }

        internal static uint GenerateRandomSessionId()
        {
            byte[] buf = new byte[4];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(buf);
            }
            uint id = ReadUInt32LE(buf, 0);
            return id == 0 ? 0x52423633u : id;
        }

        internal byte[] Seal(BoBoUdpPacketType type, byte[] plaintext, int offset, int count)
        {
            if (disposed) return null;
            int bodyLen = (plaintext != null && count > 0) ? count : 0;
            int overhead = ActiveOverheadBytes;
            byte[] packet = new byte[overhead + bodyLen];

            lock (encGate)
            {
                if (disposed) return null;
                if (sendSeq >= MaxSafeSequence)
                    throw new CryptographicException("UDP_NONCE_EXHAUSTED");

                uint seq = ++sendSeq;
                WriteUInt32LE(packet, 0, sessionId);
                WriteUInt32LE(packet, 4, seq);
                packet[8] = (byte)type;

                if (cipherMode == BoBoUdpCipherMode.Aes128Gcm)
                {
                    Buffer.BlockCopy(packet, 0, encHeaderScratch, 0, HeaderBytes);
                    Buffer.BlockCopy(packet, 0, encNonceScratch, 0, HeaderBytes);
                    encNonceScratch[9] = sendDir;
                    encNonceScratch[10] = 0;
                    encNonceScratch[11] = 0;

                    byte[] inSlice = bodyLen > 0 ? new byte[bodyLen] : emptyDummy;
                    if (bodyLen > 0) Buffer.BlockCopy(plaintext, offset, inSlice, 0, bodyLen);
                    byte[] outSlice = bodyLen > 0 ? new byte[bodyLen] : emptyDummy;

                    GCHandle hN = GCHandle.Alloc(encNonceScratch, GCHandleType.Pinned);
                    GCHandle hA = GCHandle.Alloc(encHeaderScratch, GCHandleType.Pinned);
                    GCHandle hT = GCHandle.Alloc(encTagScratch, GCHandleType.Pinned);
                    try
                    {
                        var info = new BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO
                        {
                            cbSize = Marshal.SizeOf(typeof(BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO)),
                            dwInfoVersion = 1,
                            pbNonce = hN.AddrOfPinnedObject(),
                            cbNonce = 12,
                            pbAuthData = hA.AddrOfPinnedObject(),
                            cbAuthData = HeaderBytes,
                            pbTag = hT.AddrOfPinnedObject(),
                            cbTag = GcmTagBytes
                        };
                        int cbOut;
                        int st = BCryptEncrypt(encGcmKeyHandle, inSlice, bodyLen, ref info, null, 0, outSlice, bodyLen, out cbOut, 0);
                        if (st != 0) throw new CryptographicException("BCryptEncrypt(AES-GCM) failed: 0x" + st.ToString("X8"));
                    }
                    finally
                    {
                        hN.Free();
                        hA.Free();
                        hT.Free();
                    }
                    if (bodyLen > 0) Buffer.BlockCopy(outSlice, 0, packet, HeaderBytes, bodyLen);
                    Buffer.BlockCopy(encTagScratch, 0, packet, HeaderBytes + bodyLen, GcmTagBytes);
                }
                else
                {
                    if (bodyLen > 0)
                    {
                        ApplyCtr(encBlock, ref encCtrBatch, ref encKsBatch, sessionId, seq, (byte)type, sendDir,
                            plaintext, offset, packet, HeaderBytes, bodyLen);
                    }
                    byte[] mac = encHmac.ComputeHash(packet, 0, HeaderBytes + bodyLen);
                    Buffer.BlockCopy(mac, 0, packet, HeaderBytes + bodyLen, TagBytes);
                }
            }
            return packet;
        }

        internal bool TryOpen(byte[] datagram, int length, out BoBoUdpPacketType type, out uint seq, out byte[] plaintext)
        {
            type = 0;
            seq = 0;
            plaintext = null;
            int minLen = ActiveOverheadBytes;
            if (disposed || datagram == null || length < minLen) return false;
            if (ReadUInt32LE(datagram, 0) != sessionId) return false;

            seq = ReadUInt32LE(datagram, 4);
            type = (BoBoUdpPacketType)datagram[8];
            int bodyLen = length - minLen;

            lock (decGate)
            {
                if (disposed) return false;

                // Read-only replay pre-check (never mutate state until cryptographic tag verification passes!)
                if (!CheckReplayAcceptableLocked(seq)) return false;

                if (cipherMode == BoBoUdpCipherMode.Aes128Gcm)
                {
                    Buffer.BlockCopy(datagram, 0, decHeaderScratch, 0, HeaderBytes);
                    Buffer.BlockCopy(datagram, 0, decNonceScratch, 0, HeaderBytes);
                    decNonceScratch[9] = recvDir;
                    decNonceScratch[10] = 0;
                    decNonceScratch[11] = 0;
                    Buffer.BlockCopy(datagram, HeaderBytes + bodyLen, decTagScratch, 0, GcmTagBytes);

                    byte[] cipherSlice = bodyLen > 0 ? new byte[bodyLen] : emptyDummy;
                    if (bodyLen > 0) Buffer.BlockCopy(datagram, HeaderBytes, cipherSlice, 0, bodyLen);
                    byte[] plainSlice = bodyLen > 0 ? new byte[bodyLen] : emptyDummy;

                    GCHandle hN = GCHandle.Alloc(decNonceScratch, GCHandleType.Pinned);
                    GCHandle hA = GCHandle.Alloc(decHeaderScratch, GCHandleType.Pinned);
                    GCHandle hT = GCHandle.Alloc(decTagScratch, GCHandleType.Pinned);
                    int st;
                    try
                    {
                        var info = new BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO
                        {
                            cbSize = Marshal.SizeOf(typeof(BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO)),
                            dwInfoVersion = 1,
                            pbNonce = hN.AddrOfPinnedObject(),
                            cbNonce = 12,
                            pbAuthData = hA.AddrOfPinnedObject(),
                            cbAuthData = HeaderBytes,
                            pbTag = hT.AddrOfPinnedObject(),
                            cbTag = GcmTagBytes
                        };
                        int cbOut;
                        st = BCryptDecrypt(decGcmKeyHandle, cipherSlice, bodyLen, ref info, null, 0, plainSlice, bodyLen, out cbOut, 0);
                    }
                    finally
                    {
                        hN.Free();
                        hA.Free();
                        hT.Free();
                    }
                    if (st != 0) return false;
                    if (!CommitReplayLocked(seq)) return false;
                    plaintext = bodyLen > 0 ? plainSlice : new byte[0];
                    return true;
                }
                else
                {
                    // Verify 64-bit directional HMAC-SHA256 tag in constant time before touching anti-replay state or decrypting
                    byte[] expected = decHmac.ComputeHash(datagram, 0, HeaderBytes + bodyLen);
                    int diff = 0;
                    int tagOff = HeaderBytes + bodyLen;
                    for (int i = 0; i < TagBytes; i++)
                    {
                        diff |= (expected[i] ^ datagram[tagOff + i]);
                    }
                    if (diff != 0) return false;

                    if (!CommitReplayLocked(seq)) return false;

                    plaintext = new byte[bodyLen];
                    if (bodyLen > 0)
                    {
                        ApplyCtr(decBlock, ref decCtrBatch, ref decKsBatch, sessionId, seq, (byte)type, recvDir,
                            datagram, HeaderBytes, plaintext, 0, bodyLen);
                    }
                    return true;
                }
            }
        }

        private bool CheckReplayAcceptableLocked(uint seq)
        {
            if (!hasRecvSeq) return true;
            int delta = unchecked((int)(seq - maxRecvSeq));
            if (delta == 0) return false;
            if (delta > 0) return true;
            int back = -delta;
            if (back >= 512) return false;
            int wordIdx = back >> 6;
            ulong bit = 1UL << (back & 63);
            return (replayMask[wordIdx] & bit) == 0;
        }

        private bool CommitReplayLocked(uint seq)
        {
            if (!hasRecvSeq)
            {
                hasRecvSeq = true;
                maxRecvSeq = seq;
                Array.Clear(replayMask, 0, replayMask.Length);
                replayMask[0] = 1UL;
                return true;
            }
            int delta = unchecked((int)(seq - maxRecvSeq));
            if (delta == 0) return false;
            if (delta < 0)
            {
                int back = -delta;
                if (back >= 512) return false;
                int wordIdx = back >> 6;
                ulong bit = 1UL << (back & 63);
                if ((replayMask[wordIdx] & bit) != 0) return false;
                replayMask[wordIdx] |= bit;
                return true;
            }
            ShiftReplayWindowLeft(replayMask, delta);
            replayMask[0] |= 1UL;
            maxRecvSeq = seq;
            return true;
        }

        private static void ShiftReplayWindowLeft(ulong[] words, int shift)
        {
            int n = words.Length;
            int totalBits = n * 64;
            if (shift >= totalBits)
            {
                Array.Clear(words, 0, n);
                return;
            }
            int wordShift = shift >> 6;
            int bitShift = shift & 63;
            for (int i = n - 1; i >= 0; i--)
            {
                int src = i - wordShift;
                ulong val = (src >= 0) ? words[src] : 0UL;
                if (bitShift != 0 && src >= 0)
                {
                    ulong carry = (src - 1 >= 0) ? (words[src - 1] >> (64 - bitShift)) : 0UL;
                    val = (val << bitShift) | carry;
                }
                words[i] = val;
            }
        }

        private static void ApplyCtr(
            ICryptoTransform aesEcb,
            ref byte[] ctrBatch,
            ref byte[] ksBatch,
            uint sessId,
            uint seq,
            byte pktType,
            byte dir,
            byte[] src,
            int srcOffset,
            byte[] dst,
            int dstOffset,
            int count)
        {
            int blocks = (count + 15) >> 4;
            int totalBlockBytes = blocks << 4;
            if (ctrBatch.Length < totalBlockBytes)
            {
                ctrBatch = new byte[totalBlockBytes];
                ksBatch = new byte[totalBlockBytes];
            }

            // Build all 16-byte counter blocks in one contiguous buffer -> SINGLE native CryptoAPI TransformBlock call (3x faster!)
            byte s0 = (byte)(sessId & 0xFF);
            byte s1 = (byte)((sessId >> 8) & 0xFF);
            byte s2 = (byte)((sessId >> 16) & 0xFF);
            byte s3 = (byte)((sessId >> 24) & 0xFF);
            byte q0 = (byte)(seq & 0xFF);
            byte q1 = (byte)((seq >> 8) & 0xFF);
            byte q2 = (byte)((seq >> 16) & 0xFF);
            byte q3 = (byte)((seq >> 24) & 0xFF);

            for (int b = 0; b < blocks; b++)
            {
                int o = b << 4;
                ctrBatch[o] = s0;
                ctrBatch[o + 1] = s1;
                ctrBatch[o + 2] = s2;
                ctrBatch[o + 3] = s3;
                ctrBatch[o + 4] = q0;
                ctrBatch[o + 5] = q1;
                ctrBatch[o + 6] = q2;
                ctrBatch[o + 7] = q3;
                ctrBatch[o + 8] = pktType;
                ctrBatch[o + 9] = dir;
                ctrBatch[o + 10] = 0;
                ctrBatch[o + 11] = 0;
                ctrBatch[o + 12] = (byte)(b & 0xFF);
                ctrBatch[o + 13] = (byte)((b >> 8) & 0xFF);
                ctrBatch[o + 14] = (byte)((b >> 16) & 0xFF);
                ctrBatch[o + 15] = (byte)((b >> 24) & 0xFF);
            }

            aesEcb.TransformBlock(ctrBatch, 0, totalBlockBytes, ksBatch, 0);
            for (int i = 0; i < count; i++)
            {
                dst[dstOffset + i] = (byte)(src[srcOffset + i] ^ ksBatch[i]);
            }
        }

        public void Dispose()
        {
            disposed = true;
            lock (encGate)
            {
                DestroyCngGcmKey(ref encGcmKeyHandle, ref encGcmKeyObj);
                if (encBlock != null) { try { encBlock.Dispose(); } catch { } }
                if (encAes != null) { try { encAes.Dispose(); } catch { } }
                if (encHmac != null) { try { encHmac.Dispose(); } catch { } }
                if (encAesKey != null) Array.Clear(encAesKey, 0, encAesKey.Length);
                if (encHmacKey != null) Array.Clear(encHmacKey, 0, encHmacKey.Length);
                Array.Clear(encNonceScratch, 0, encNonceScratch.Length);
                Array.Clear(encTagScratch, 0, encTagScratch.Length);
            }
            lock (decGate)
            {
                DestroyCngGcmKey(ref decGcmKeyHandle, ref decGcmKeyObj);
                if (decBlock != null) { try { decBlock.Dispose(); } catch { } }
                if (decAes != null) { try { decAes.Dispose(); } catch { } }
                if (decHmac != null) { try { decHmac.Dispose(); } catch { } }
                if (decAesKey != null) Array.Clear(decAesKey, 0, decAesKey.Length);
                if (decHmacKey != null) Array.Clear(decHmacKey, 0, decHmacKey.Length);
                Array.Clear(decNonceScratch, 0, decNonceScratch.Length);
                Array.Clear(decTagScratch, 0, decTagScratch.Length);
            }
            if (punchHmacKey != null) Array.Clear(punchHmacKey, 0, punchHmacKey.Length);
        }

        internal static void WriteUInt16LE(byte[] b, int o, ushort v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
        }

        internal static ushort ReadUInt16LE(byte[] b, int o)
        {
            return (ushort)(b[o] | (b[o + 1] << 8));
        }

        internal static void WriteInt16LE(byte[] b, int o, short v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
        }

        internal static short ReadInt16LE(byte[] b, int o)
        {
            return (short)(b[o] | (b[o + 1] << 8));
        }

        internal static void WriteUInt32LE(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
            b[o + 2] = (byte)((v >> 16) & 0xFF);
            b[o + 3] = (byte)((v >> 24) & 0xFF);
        }

        internal static uint ReadUInt32LE(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        internal static void WriteInt64LE(byte[] b, int o, long v)
        {
            for (int i = 0; i < 8; i++) b[o + i] = (byte)((v >> (i * 8)) & 0xFF);
        }

        internal static long ReadInt64LE(byte[] b, int o)
        {
            long v = 0;
            for (int i = 0; i < 8; i++) v |= ((long)b[o + i]) << (i * 8);
            return v;
        }
    }

    /// <summary>
    /// MTU 安全视频分片 + 分组 XOR FEC 编码器（主机端调用）。
    /// 每个数据分片负载 ≤ 1140B，每组 G 个分片生成 1 个 XOR 校验分片（含 2B 长度前缀异或），
    /// 可在 0ms 额外 RTT 下直接恢复任意单包丢失（包括末尾短分片）。
    /// </summary>
    internal static class BoBoUdpFec
    {
        internal const int MaxShardPayloadBytes = 1140;
        internal const int DefaultSendShardPayloadBytes = 1060;
        internal const int ShardHeaderBytes = 19;
        internal const int MaxDataShardsPerFrame = 4096;
        internal const int MaxWireBudgetKbps = 260000;
        internal const int MaxEncoderBitrateKbps = 200000;
        internal const byte FlagKeyframe = 1;
        internal const byte FlagParity = 2;
        internal const byte FlagInterleaved = 4;
        internal const byte FlagRetransmit = 8;
        internal const byte FlagHevc = 16;
        internal const byte FlagRsFec = 32;

        internal static void SelectFecParams(
            int dataCount,
            bool isKeyframe,
            double recentLossPct,
            bool nackEnabled,
            out int groupSize,
            out bool emitFec)
        {
            SelectFecParams(dataCount, isKeyframe, recentLossPct, nackEnabled, 0.0, 0.0, 0, out groupSize, out emitFec);
        }

        internal static void SelectFecParams(
            int dataCount,
            bool isKeyframe,
            double recentLossPct,
            bool nackEnabled,
            double rttMs,
            double jitterMs,
            int burstLossStreak,
            out int groupSize,
            out bool emitFec)
        {
            if (isKeyframe)
            {
                groupSize = (recentLossPct >= 2.0 || burstLossStreak >= 2 || jitterMs >= 25.0 || rttMs >= 110.0) ? 2 : 3;
                emitFec = true;
            }
            else if (dataCount == 1)
            {
                groupSize = 1;
                emitFec = (recentLossPct >= 0.4 || burstLossStreak >= 1 || jitterMs >= 20.0);
            }
            else if (recentLossPct >= 2.5 || burstLossStreak >= 2 || (rttMs >= 160.0 && recentLossPct >= 0.8))
            {
                groupSize = 2;
                emitFec = true;
            }
            else if (recentLossPct >= 0.8 || jitterMs >= 24.0 || burstLossStreak >= 1 || (rttMs >= 120.0 && recentLossPct >= 0.3))
            {
                // Proactive G=3 FEC when real loss/jitter or high-RTT loss appears, while clean 65-119ms WAN keeps G=5.
                groupSize = 3;
                emitFec = true;
            }
            else if (nackEnabled && recentLossPct < 0.3 && rttMs < 55.0 && jitterMs < 16.0 && burstLossStreak == 0)
            {
                groupSize = 8;
                emitFec = true;
            }
            else
            {
                groupSize = 5;
                emitFec = true;
            }
        }

        /// <summary>
        /// P1-5 线速总预算优先分配：先确定总网络发送预算，再按当前 FEC 组大小、协议头占比与重传预留扣除开销，
        /// 得到不会撑爆 Pacer 发送队列的编码目标码率，并保持 Pacer 排水能力高于总发送码率。
        /// </summary>
        internal static void ComputeWireBudgetAllocation(
            int totalWireBudgetKbps,
            double recentLossPct,
            bool nackEnabled,
            double rttMs,
            double jitterMs,
            int burstLossStreak,
            int cipherOverheadBytes,
            BoBoCongestionSignal signal,
            out int encoderBitrateKbps,
            out int pacerWireKbps,
            out double pacerDrainMargin,
            out int activeGroupSize)
        {
            bool emitFec;
            SelectFecParams(6, false, recentLossPct, nackEnabled, rttMs, jitterMs, burstLossStreak,
                out activeGroupSize, out emitFec);
            if (activeGroupSize < 1) activeGroupSize = 1;

            double fecFactor = emitFec ? ((activeGroupSize + 1.0) / activeGroupSize) : 1.0;
            double perPacketOverhead = ShardHeaderBytes + Math.Max(BoBoUdpCrypto.OverheadBytes, cipherOverheadBytes) + 48.0;
            double headerFactor = ((DefaultSendShardPayloadBytes + perPacketOverhead) / DefaultSendShardPayloadBytes) * 1.015;
            double rtxReserve = nackEnabled
                ? Math.Min(0.10, 0.02 + Math.Max(0.0, recentLossPct) * 0.012)
                : 0.015;
            double audioAndCtrlReserve = 0.02;
            double totalExpansion = fecFactor * headerFactor * (1.0 + rtxReserve + audioAndCtrlReserve);

            int safeWire = Math.Max(600, Math.Min(MaxWireBudgetKbps, totalWireBudgetKbps));
            encoderBitrateKbps = Math.Max(450, Math.Min(MaxEncoderBitrateKbps, Math.Min(safeWire, (int)Math.Floor(safeWire / totalExpansion))));
            pacerWireKbps = safeWire;
            if (signal == BoBoCongestionSignal.Overuse) pacerDrainMargin = 1.04;
            else if (signal == BoBoCongestionSignal.Hold) pacerDrainMargin = 1.08;
            else pacerDrainMargin = 1.12;
        }

        /// <summary>
        /// 手动画质/固定码率反推线速总预算：保证经 ComputeWireBudgetAllocation 扣除 FEC 与加密头后，
        /// 编码器得到的目标码率精确等于用户期望的 desiredEncoderKbps（如 49000 kbps）。
        /// </summary>
        internal static int ComputeWireBudgetForEncoderTarget(
            int desiredEncoderKbps,
            double recentLossPct,
            bool nackEnabled,
            double rttMs,
            double jitterMs,
            int burstLossStreak,
            int cipherOverheadBytes)
        {
            int clampedEnc = Math.Max(450, Math.Min(MaxEncoderBitrateKbps, desiredEncoderKbps));
            int activeGroupSize;
            bool emitFec;
            SelectFecParams(6, false, recentLossPct, nackEnabled, rttMs, jitterMs, burstLossStreak,
                out activeGroupSize, out emitFec);
            if (activeGroupSize < 1) activeGroupSize = 1;

            double fecFactor = emitFec ? ((activeGroupSize + 1.0) / activeGroupSize) : 1.0;
            double perPacketOverhead = ShardHeaderBytes + Math.Max(BoBoUdpCrypto.OverheadBytes, cipherOverheadBytes) + 48.0;
            double headerFactor = ((DefaultSendShardPayloadBytes + perPacketOverhead) / DefaultSendShardPayloadBytes) * 1.015;
            double rtxReserve = nackEnabled
                ? Math.Min(0.10, 0.02 + Math.Max(0.0, recentLossPct) * 0.012)
                : 0.015;
            double audioAndCtrlReserve = 0.02;
            double totalExpansion = fecFactor * headerFactor * (1.0 + rtxReserve + audioAndCtrlReserve);

            int wire = Math.Max(600, Math.Min(MaxWireBudgetKbps, (int)Math.Ceiling(clampedEnc * totalExpansion)));
            while (wire < MaxWireBudgetKbps && (int)Math.Floor(wire / totalExpansion) < clampedEnc)
            {
                wire++;
            }
            return wire;
        }

        internal static List<byte[]> BuildVideoShards(
            uint frameId,
            uint timestampMs,
            int width,
            int height,
            bool isKeyframe,
            byte[] h264Data,
            double recentLossPct,
            bool interleavedFec = false,
            bool nackEnabled = false)
        {
            return BuildVideoShards(frameId, timestampMs, width, height, isKeyframe, h264Data,
                recentLossPct, interleavedFec, nackEnabled, 0.0, 0.0, 0);
        }

        internal static List<byte[]> BuildVideoShards(
            uint frameId,
            uint timestampMs,
            int width,
            int height,
            bool isKeyframe,
            byte[] h264Data,
            double recentLossPct,
            bool interleavedFec,
            bool nackEnabled,
            double rttMs,
            double jitterMs,
            int burstLossStreak,
            bool isHevc = false,
            bool rsFecEnabled = false,
            int rsStripeK = 0,
            int rsParityM = 0)
        {
            var shards = new List<byte[]>();
            if (h264Data == null || h264Data.Length == 0) return shards;

            int totalLen = h264Data.Length;
            int sendShardBytes = DefaultSendShardPayloadBytes;
            int dataCount = (totalLen + sendShardBytes - 1) / sendShardBytes;
            if (dataCount > MaxDataShardsPerFrame) return shards;

            int groupSize;
            bool emitFec;
            SelectFecParams(dataCount, isKeyframe, recentLossPct, nackEnabled, rttMs, jitterMs, burstLossStreak,
                out groupSize, out emitFec);

            // v8.4 GF(2^8) Systematic Reed-Solomon FEC fast path (when peer negotiated udpRsFec & multi-erasure protection is active)
            int effRsM = rsParityM;
            int effRsK = rsStripeK > 0 ? Math.Min(BoBoRsFec.MaxStripeDataShards, Math.Max(2, rsStripeK)) : 0;
            if (rsFecEnabled && dataCount >= 3 && (effRsM >= 2 || (emitFec && (isKeyframe || recentLossPct >= 0.8 || burstLossStreak >= 1 || rttMs >= 80.0))))
            {
                if (effRsM < 2)
                {
                    effRsM = (isKeyframe || burstLossStreak >= 2 || recentLossPct >= 3.2) ? 3 : 2;
                }
                effRsM = Math.Max(2, Math.Min(BoBoRsFec.MaxStripeParityShards, effRsM));
                if (effRsK <= 0)
                {
                    effRsK = Math.Min(BoBoRsFec.MaxStripeDataShards, dataCount <= 24 ? dataCount : 16);
                }
                int stripeCount = (dataCount + effRsK - 1) / effRsK;
                if (stripeCount * effRsM <= 65535)
                {
                    byte rsDataFlags = (byte)((isKeyframe ? FlagKeyframe : 0) | FlagRsFec | (isHevc ? FlagHevc : 0));
                    for (int i = 0; i < dataCount; i++)
                    {
                        int off = i * sendShardBytes;
                        int len = Math.Min(sendShardBytes, totalLen - off);
                        byte[] pkt = new byte[ShardHeaderBytes + len];
                        WriteShardHeader(pkt, frameId, timestampMs, width, height,
                            rsDataFlags, (ushort)i, (ushort)dataCount, (byte)effRsK, (byte)effRsM);
                        Buffer.BlockCopy(h264Data, off, pkt, ShardHeaderBytes, len);
                        shards.Add(pkt);
                    }
                    byte rsParFlags = (byte)(rsDataFlags | FlagParity);
                    for (int st = 0; st < stripeCount; st++)
                    {
                        int start = st * effRsK;
                        int k = Math.Min(effRsK, dataCount - start);
                        byte[][] parities = BoBoRsFec.EncodeStripe(h264Data, sendShardBytes, start, k, effRsM);
                        for (int p = 0; p < parities.Length; p++)
                        {
                            byte[] parBody = parities[p];
                            byte[] pkt = new byte[ShardHeaderBytes + parBody.Length];
                            WriteShardHeader(pkt, frameId, timestampMs, width, height,
                                rsParFlags, (ushort)(st * effRsM + p), (ushort)dataCount, (byte)effRsK, (byte)effRsM);
                            Buffer.BlockCopy(parBody, 0, pkt, ShardHeaderBytes, parBody.Length);
                            shards.Add(pkt);
                        }
                    }
                    return shards;
                }
            }

            int parityCount = emitFec ? ((dataCount + groupSize - 1) / groupSize) : 0;
            if (parityCount > 255)
            {
                groupSize = (dataCount + 254) / 255;
                parityCount = (dataCount + groupSize - 1) / groupSize;
            }

            // Flag 0x04 selects stride-interleaved parity; Flag 0x10 signals H.265 (HEVC).
            bool useInterleavedFec = interleavedFec && parityCount > 0;
            byte dataFlags = (byte)((isKeyframe ? FlagKeyframe : 0) | (useInterleavedFec ? FlagInterleaved : 0) | (isHevc ? FlagHevc : 0));
            for (int i = 0; i < dataCount; i++)
            {
                int off = i * sendShardBytes;
                int len = Math.Min(sendShardBytes, totalLen - off);
                byte[] pkt = new byte[ShardHeaderBytes + len];
                WriteShardHeader(pkt, frameId, timestampMs, width, height,
                    dataFlags, (ushort)i, (ushort)dataCount, (byte)groupSize, (byte)parityCount);
                Buffer.BlockCopy(h264Data, off, pkt, ShardHeaderBytes, len);
                shards.Add(pkt);
            }

            byte parityFlags = (byte)(dataFlags | FlagParity);
            for (int g = 0; g < parityCount; g++)
            {
                int start = useInterleavedFec ? g : g * groupSize;
                int end = useInterleavedFec ? dataCount : Math.Min(dataCount, start + groupSize);
                int step = useInterleavedFec ? parityCount : 1;
                int maxMemberLen = Math.Min(sendShardBytes, totalLen - start * sendShardBytes);

                byte[] pkt = new byte[ShardHeaderBytes + 2 + maxMemberLen];
                WriteShardHeader(pkt, frameId, timestampMs, width, height,
                    parityFlags, (ushort)g, (ushort)dataCount, (byte)groupSize, (byte)parityCount);

                ushort xorLen = 0;
                for (int i = start; i < end; i += step)
                {
                    int off = i * sendShardBytes;
                    int len = Math.Min(sendShardBytes, totalLen - off);
                    xorLen ^= (ushort)len;
                    for (int k = 0; k < len; k++)
                    {
                        pkt[ShardHeaderBytes + 2 + k] ^= h264Data[off + k];
                    }
                }
                BoBoUdpCrypto.WriteUInt16LE(pkt, ShardHeaderBytes, xorLen);
                shards.Add(pkt);
            }

            return shards;
        }

        private static void WriteShardHeader(
            byte[] pkt,
            uint frameId,
            uint timestampMs,
            int width,
            int height,
            byte flags,
            ushort shardIdx,
            ushort dataCount,
            byte groupSize,
            byte parityCount)
        {
            BoBoUdpCrypto.WriteUInt32LE(pkt, 0, frameId);
            BoBoUdpCrypto.WriteUInt32LE(pkt, 4, timestampMs);
            BoBoUdpCrypto.WriteUInt16LE(pkt, 8, (ushort)(width & 0xFFFF));
            BoBoUdpCrypto.WriteUInt16LE(pkt, 10, (ushort)(height & 0xFFFF));
            pkt[12] = flags;
            BoBoUdpCrypto.WriteUInt16LE(pkt, 13, shardIdx);
            BoBoUdpCrypto.WriteUInt16LE(pkt, 15, dataCount);
            pkt[17] = groupSize;
            pkt[18] = parityCount;
        }
    }

    internal struct BoBoUdpNackRequest
    {
        internal uint FrameId;
        internal ushort ShardIdx;
    }

    internal static class BoBoUdpNackCodec
    {
        internal const int MaxEntriesPerPacket = 48;

        internal static byte[] Encode(List<BoBoUdpNackRequest> requests)
        {
            if (requests == null || requests.Count == 0) return null;
            int count = Math.Min(requests.Count, MaxEntriesPerPacket);
            byte[] buf = new byte[2 + count * 6];
            BoBoUdpCrypto.WriteUInt16LE(buf, 0, (ushort)count);
            int pos = 2;
            for (int i = 0; i < count; i++)
            {
                BoBoUdpNackRequest req = requests[i];
                BoBoUdpCrypto.WriteUInt32LE(buf, pos, req.FrameId);
                BoBoUdpCrypto.WriteUInt16LE(buf, pos + 4, req.ShardIdx);
                pos += 6;
            }
            return buf;
        }

        internal static List<BoBoUdpNackRequest> Decode(byte[] payload)
        {
            var result = new List<BoBoUdpNackRequest>();
            if (payload == null || payload.Length < 2) return result;
            int declared = BoBoUdpCrypto.ReadUInt16LE(payload, 0);
            if (declared <= 0 || 2L + (long)declared * 6L > payload.Length) return result;

            int count = Math.Min(declared, MaxEntriesPerPacket);
            result.Capacity = count;
            int pos = 2;
            for (int i = 0; i < count; i++)
            {
                result.Add(new BoBoUdpNackRequest
                {
                    FrameId = BoBoUdpCrypto.ReadUInt32LE(payload, pos),
                    ShardIdx = BoBoUdpCrypto.ReadUInt16LE(payload, pos + 4)
                });
                pos += 6;
            }
            return result;
        }
    }

    /// <summary>
    /// 主机端短时视频分片重传环形缓存（最多保留 160 帧 / 24 MiB，匹配高刷与 550 ms 跨网 NACK 补发窗口）。
    /// </summary>
    internal sealed class BoBoUdpRetransmitCache
    {
        internal const int MaxCachedFrames = 160;
        internal const int MaxCachedBytes = 24 * 1024 * 1024;

        private sealed class CachedFrame
        {
            internal uint FrameId;
            internal byte[][] Shards;
            internal long[] LastSentTicks;
            internal byte[] RetryCounts;
            internal int ByteCount;
        }

        private readonly object gate = new object();
        private readonly Queue<uint> order = new Queue<uint>(MaxCachedFrames + 2);
        private readonly Dictionary<uint, CachedFrame> frames = new Dictionary<uint, CachedFrame>(MaxCachedFrames + 2);
        private int totalBytes;

        internal void StoreFrame(uint frameId, List<byte[]> shards)
        {
            if (shards == null || shards.Count == 0) return;

            int dataCount = 0;
            for (int i = 0; i < shards.Count; i++)
            {
                byte[] s = shards[i];
                if (s != null && s.Length >= BoBoUdpFec.ShardHeaderBytes && (s[12] & BoBoUdpFec.FlagParity) == 0)
                {
                    dataCount = BoBoUdpCrypto.ReadUInt16LE(s, 15);
                    break;
                }
            }
            if (dataCount <= 0 || dataCount > BoBoUdpFec.MaxDataShardsPerFrame) return;

            var stored = new byte[dataCount][];
            int frameBytes = 0;
            for (int i = 0; i < shards.Count; i++)
            {
                byte[] s = shards[i];
                if (s == null || s.Length < BoBoUdpFec.ShardHeaderBytes) continue;
                if ((s[12] & BoBoUdpFec.FlagParity) != 0) continue;
                int idx = BoBoUdpCrypto.ReadUInt16LE(s, 13);
                if (idx >= 0 && idx < dataCount && stored[idx] == null)
                {
                    stored[idx] = s;
                    frameBytes += s.Length;
                }
            }
            if (frameBytes <= 0 || frameBytes > MaxCachedBytes) return;

            var entry = new CachedFrame
            {
                FrameId = frameId,
                Shards = stored,
                LastSentTicks = new long[dataCount],
                RetryCounts = new byte[dataCount],
                ByteCount = frameBytes
            };

            lock (gate)
            {
                InsertFrameLocked(frameId, entry);
            }
        }

        internal void BeginFrame(uint frameId, int dataCount)
        {
            if (dataCount <= 0 || dataCount > BoBoUdpFec.MaxDataShardsPerFrame) return;
            var entry = new CachedFrame
            {
                FrameId = frameId,
                Shards = new byte[dataCount][],
                LastSentTicks = new long[dataCount],
                RetryCounts = new byte[dataCount],
                ByteCount = 0
            };
            lock (gate)
            {
                InsertFrameLocked(frameId, entry);
            }
        }

        internal void StoreSentShard(uint frameId, byte[] shard)
        {
            if (shard == null || shard.Length < BoBoUdpFec.ShardHeaderBytes) return;
            if ((shard[12] & BoBoUdpFec.FlagParity) != 0) return;
            int idx = BoBoUdpCrypto.ReadUInt16LE(shard, 13);
            if (idx < 0) return;

            lock (gate)
            {
                CachedFrame entry;
                if (!frames.TryGetValue(frameId, out entry) || idx >= entry.Shards.Length) return;
                if (entry.Shards[idx] != null) return;
                if (shard.Length > MaxCachedBytes) return;

                entry.Shards[idx] = shard;
                entry.ByteCount += shard.Length;
                totalBytes += shard.Length;
                EvictOverflowLocked(entry);
            }
        }

        private void InsertFrameLocked(uint frameId, CachedFrame entry)
        {
            CachedFrame existing;
            if (frames.TryGetValue(frameId, out existing))
            {
                totalBytes -= existing.ByteCount;
                frames.Remove(frameId);
            }

            frames[frameId] = entry;
            order.Enqueue(frameId);
            totalBytes += entry.ByteCount;
            EvictOverflowLocked(entry);
        }

        private void EvictOverflowLocked(CachedFrame protectedEntry)
        {
            while (order.Count > 0 && (frames.Count > MaxCachedFrames || totalBytes > MaxCachedBytes))
            {
                uint oldestId = order.Dequeue();
                CachedFrame oldest;
                if (frames.TryGetValue(oldestId, out oldest) && !object.ReferenceEquals(oldest, protectedEntry))
                {
                    frames.Remove(oldestId);
                    totalBytes -= oldest.ByteCount;
                }
            }
        }

        internal byte[] TryGetForRetransmit(uint frameId, ushort shardIdx, long nowTicks, double minCooldownMs = 20.0, int maxRetriesPerShard = 2)
        {
            lock (gate)
            {
                CachedFrame entry;
                if (!frames.TryGetValue(frameId, out entry)) return null;
                if (shardIdx >= entry.Shards.Length) return null;
                byte[] src = entry.Shards[shardIdx];
                if (src == null || src.Length < BoBoUdpFec.ShardHeaderBytes) return null;
                if (entry.RetryCounts[shardIdx] >= maxRetriesPerShard) return null;

                long prevTicks = entry.LastSentTicks[shardIdx];
                if (prevTicks != 0)
                {
                    double elapsedMs = (nowTicks - prevTicks) * 1000.0 / Stopwatch.Frequency;
                    if (elapsedMs < minCooldownMs) return null;
                }

                entry.LastSentTicks[shardIdx] = nowTicks;
                entry.RetryCounts[shardIdx]++;

                byte[] copy = new byte[src.Length];
                Buffer.BlockCopy(src, 0, copy, 0, src.Length);
                copy[12] |= BoBoUdpFec.FlagRetransmit;
                return copy;
            }
        }

        internal void Clear()
        {
            lock (gate)
            {
                frames.Clear();
                order.Clear();
                totalBytes = 0;
            }
        }
    }

    internal struct BoBoReassembledVideoFrame
    {
        internal uint FrameId;
        internal uint TimestampMs;
        internal int Width;
        internal int Height;
        internal bool IsKeyframe;
        internal bool IsHevc;
        internal byte[] H264Data;
    }

    /// <summary>
    /// 客户端零阻塞 UDP 视频重组与 XOR FEC + 选择性 NACK 协同修复器：
    /// - 维护最近 8 帧重组槽，单组丢 1 包 0ms 恢复，突发多包丢帧通过精准 NACK 1-RTT 补发；
    /// - 不可恢复断链与静帧尾包超时时自动触发防抖 PLI，杜绝花屏与长久僵死；
    /// - 基于 UDP 序列号间隔精确统计滑动窗口丢包率（供 HUD 与 ABR 实时使用）。
    /// </summary>
    internal sealed class BoBoUdpVideoAssembler
    {
        internal static int ComputeMaxAheadFrames(bool nackEnabled, double baseRttMs)
        {
            int rttFrames = (int)Math.Ceiling(Math.Max(15.0, baseRttMs) / 11.0);
            return nackEnabled
                ? Math.Max(16, Math.Min(48, rttFrames + 8))
                : Math.Max(10, Math.Min(28, rttFrames + 4));
        }

        private sealed class FrameBucket
        {
            internal uint FrameId;
            internal uint TimestampMs;
            internal int Width;
            internal int Height;
            internal bool IsKeyframe;
            internal bool IsHevc;
            internal int DataCount;
            internal int GroupSize;
            internal int ParityCount;
            internal bool InterleavedFec;
            internal bool RsFec;
            internal byte[][] DataShards;
            internal byte[][] ParityShards;
            internal int ReceivedDataCount;
            internal int HighestDataIdxSeen = -1;
            internal bool AnyParitySeen;
            internal long CreatedTicks;
            internal long LastShardTicks;
            internal long[] NackSentTicks;
            internal byte[] NackRetries;
            internal bool HasActiveNack;
            internal bool IsComplete;
            internal byte[] AssembledData;
        }

        private const double BaseOutOfOrderGraceMs = 48.0;
        private static readonly Comparison<FrameBucket> BucketFrameIdComparison = delegate(FrameBucket a, FrameBucket c)
        {
            return unchecked((int)(a.FrameId - c.FrameId));
        };
        private readonly object gate = new object();
        private readonly Dictionary<uint, FrameBucket> buckets = new Dictionary<uint, FrameBucket>();
        private readonly List<FrameBucket> scratchOrdered = new List<FrameBucket>(12);
        private uint lastDeliveredFrameId;
        private bool hasDeliveredFrame;
        private bool awaitingKeyframe;
        private long awaitingKeyframeSinceTicks;
        private long gapFirstSeenTicks;
        private long lastPliTicks;
        private int fecRecoveredPackets;
        private int nackRecoveredPackets;
        private int nackRequestsSent;
        private int droppedIncompleteFrames;

        // Rolling sequence-gap packet loss estimator
        private bool hasSeqBaseline;
        private uint highestSeq;
        private int windowReceived;
        private int windowExpected;
        private long windowStartTicks = Stopwatch.GetTimestamp();
        private double latestLossPct;
        private int windowMaxBurstLen;
        private int latestMaxBurstLen;
        private readonly BoBoOwdObserver owdObserver = new BoBoOwdObserver();

        internal bool NackEnabled { get; set; }
        internal double LatestLossPct { get { lock (gate) { return latestLossPct; } } }
        internal double LatestOwdQueueMs { get { lock (gate) { return owdObserver.LatestOwdQueueMs; } } }
        internal double LatestOwdTrendMs { get { lock (gate) { return owdObserver.LatestOwdTrendMs; } } }
        internal bool HasOwdMetrics { get { lock (gate) { return owdObserver.HasSamples; } } }
        internal int LatestMaxBurstLen { get { lock (gate) { return Math.Max(latestMaxBurstLen, windowMaxBurstLen); } } }
        internal int FecRecoveredPackets { get { return Volatile.Read(ref fecRecoveredPackets); } }
        internal int NackRecoveredPackets { get { return Volatile.Read(ref nackRecoveredPackets); } }
        internal int NackRequestsSent { get { return Volatile.Read(ref nackRequestsSent); } }
        internal int DroppedIncompleteFrames { get { return Volatile.Read(ref droppedIncompleteFrames); } }
        internal bool HasPendingBuckets { get { lock (gate) { return buckets.Count > 0; } } }
        internal bool IsAwaitingKeyframe { get { lock (gate) { return awaitingKeyframe; } } }
        internal uint LastDeliveredFrameId { get { lock (gate) { return lastDeliveredFrameId; } } }

        internal void ResetForRecovery()
        {
            ResetForRecovery(Stopwatch.GetTimestamp());
        }

        internal void ResetForRecovery(long nowTicks)
        {
            lock (gate)
            {
                buckets.Clear();
                gapFirstSeenTicks = 0;
                awaitingKeyframe = true;
                awaitingKeyframeSinceTicks = nowTicks;
                lastPliTicks = 0;
                hasSeqBaseline = false;
                highestSeq = 0;
                windowReceived = 0;
                windowExpected = 0;
                windowStartTicks = nowTicks;
                latestLossPct = 0.0;
                windowMaxBurstLen = 0;
                latestMaxBurstLen = 0;
                owdObserver.Reset(nowTicks);
            }
        }

        /// <summary>切换活跃端点或过滤非活跃探测后，仅平滑重置丢包统计窗口而保留在途视频重组桶。</summary>
        internal void ResetLossBaseline(long nowTicks)
        {
            lock (gate)
            {
                hasSeqBaseline = false;
                highestSeq = 0;
                windowReceived = 0;
                windowExpected = 0;
                windowStartTicks = nowTicks;
                latestLossPct = 0.0;
            }
        }

        internal void RecordReceivedUdpSeq(uint seq)
        {
            lock (gate)
            {
                if (!hasSeqBaseline)
                {
                    hasSeqBaseline = true;
                    highestSeq = seq;
                    windowReceived = 1;
                    windowExpected = 1;
                    windowStartTicks = Stopwatch.GetTimestamp();
                    return;
                }
                windowReceived++;
                int diff = unchecked((int)(seq - highestSeq));
                if (diff > 0 && diff < 20000)
                {
                    windowExpected += diff;
                    if (diff > 1)
                    {
                        int gap = Math.Min(255, diff - 1);
                        if (gap > windowMaxBurstLen) windowMaxBurstLen = gap;
                    }
                    highestSeq = seq;
                }
                EvaluateLossWindowLocked(Stopwatch.GetTimestamp());
            }
        }

        /// <summary>Periodic decay check so VFR idle desktops do not keep a stale historical loss spike frozen forever.</summary>
        internal void RefreshLossWindow(long nowTicks)
        {
            lock (gate)
            {
                if (!hasSeqBaseline) return;
                EvaluateLossWindowLocked(nowTicks);
            }
        }

        private void EvaluateLossWindowLocked(long now)
        {
            double elapsedSec = (now - windowStartTicks) / (double)Stopwatch.Frequency;
            if (elapsedSec >= 1.5 || (elapsedSec >= 0.75 && windowExpected >= 6))
            {
                int lost = windowExpected - windowReceived;
                if (lost < 0) lost = 0;
                double instant = windowExpected > 0 ? ((lost * 100.0) / windowExpected) : 0.0;
                latestLossPct = latestLossPct * 0.35 + instant * 0.65;
                if (latestLossPct < 0.05) latestLossPct = 0.0;
                latestMaxBurstLen = windowMaxBurstLen;
                windowMaxBurstLen = 0;
                windowReceived = 0;
                windowExpected = 0;
                windowStartTicks = now;
            }
        }

        internal bool ProcessShard(byte[] payload, out BoBoReassembledVideoFrame completed, out bool needPli)
        {
            var ready = new List<BoBoReassembledVideoFrame>(2);
            ProcessShardBatch(payload, 20.0, ready, out needPli);
            if (ready.Count > 0)
            {
                completed = ready[ready.Count - 1];
                return true;
            }
            completed = new BoBoReassembledVideoFrame();
            return false;
        }

        internal void ProcessShardBatch(byte[] payload, List<BoBoReassembledVideoFrame> outReadyFrames, out bool needPli)
        {
            ProcessShardBatch(payload, 20.0, outReadyFrames, out needPli);
        }

        internal void ProcessShardBatch(byte[] payload, double currentRttMs, List<BoBoReassembledVideoFrame> outReadyFrames, out bool needPli)
        {
            needPli = false;
            if (outReadyFrames == null || payload == null || payload.Length < BoBoUdpFec.ShardHeaderBytes) return;

            uint frameId = BoBoUdpCrypto.ReadUInt32LE(payload, 0);
            uint tsMs = BoBoUdpCrypto.ReadUInt32LE(payload, 4);
            int width = BoBoUdpCrypto.ReadUInt16LE(payload, 8);
            int height = BoBoUdpCrypto.ReadUInt16LE(payload, 10);
            byte flags = payload[12];
            bool isKey = (flags & BoBoUdpFec.FlagKeyframe) != 0;
            bool isParity = (flags & BoBoUdpFec.FlagParity) != 0;
            bool interleaved = (flags & BoBoUdpFec.FlagInterleaved) != 0;
            bool isRetransmit = (flags & BoBoUdpFec.FlagRetransmit) != 0;
            bool isHevc = (flags & BoBoUdpFec.FlagHevc) != 0;
            bool isRsFec = (flags & BoBoUdpFec.FlagRsFec) != 0;
            int shardIdx = BoBoUdpCrypto.ReadUInt16LE(payload, 13);
            int dataCount = BoBoUdpCrypto.ReadUInt16LE(payload, 15);
            int groupSize = payload[17];
            int parityCount = payload[18];

            if (dataCount <= 0 || dataCount > BoBoUdpFec.MaxDataShardsPerFrame || groupSize <= 0) return;
            int bodyLen = payload.Length - BoBoUdpFec.ShardHeaderBytes;
            if (bodyLen <= 0 || bodyLen > BoBoUdpFec.MaxShardPayloadBytes + 2) return;

            long nowTicks = Stopwatch.GetTimestamp();
            double baseRtt = (currentRttMs > 0.1 && currentRttMs < 8000.0) ? currentRttMs : 20.0;
            double jitterGraceMs = Math.Max(BaseOutOfOrderGraceMs, Math.Min(140.0, baseRtt * 0.9));
            double effectiveGraceMs = NackEnabled
                ? Math.Max(jitterGraceMs, Math.Min(520.0, baseRtt * 1.65 + 35.0))
                : jitterGraceMs;
            int maxAhead = ComputeMaxAheadFrames(NackEnabled, baseRtt);

            lock (gate)
            {
                if (hasDeliveredFrame && unchecked((int)(frameId - lastDeliveredFrameId)) <= 0)
                {
                    return; // Late shard for already-delivered or superseded frame
                }
                if (awaitingKeyframe && !isKey)
                {
                    if (!HasPendingKeyframeBucketLocked() && HasExceededKeyframeStartupGraceLocked(baseRtt, nowTicks))
                    {
                        needPli = ShouldTriggerPliLocked(baseRtt, nowTicks);
                    }
                    return;
                }

                if (!isParity && !isRetransmit && tsMs > 0)
                {
                    owdObserver.RecordFrameArrival(tsMs, nowTicks);
                }

                FrameBucket b;
                if (!buckets.TryGetValue(frameId, out b))
                {
                    int paritySlots = parityCount;
                    if (isRsFec && groupSize > 0 && parityCount > 0)
                    {
                        int stripes = (dataCount + groupSize - 1) / groupSize;
                        paritySlots = stripes * parityCount;
                    }
                    b = new FrameBucket
                    {
                        FrameId = frameId,
                        TimestampMs = tsMs,
                        Width = width,
                        Height = height,
                        IsKeyframe = isKey,
                        IsHevc = isHevc,
                        DataCount = dataCount,
                        GroupSize = groupSize,
                        ParityCount = parityCount,
                        InterleavedFec = interleaved,
                        RsFec = isRsFec,
                        DataShards = new byte[dataCount][],
                        ParityShards = paritySlots > 0 ? new byte[paritySlots][] : null,
                        CreatedTicks = nowTicks,
                        LastShardTicks = nowTicks
                    };
                    buckets[frameId] = b;
                    PruneStaleBucketsLocked(frameId, maxAhead, baseRtt, nowTicks, ref needPli);
                }

                if (!b.IsComplete)
                {
                    b.LastShardTicks = nowTicks;
                    byte[] slice = new byte[bodyLen];
                    Buffer.BlockCopy(payload, BoBoUdpFec.ShardHeaderBytes, slice, 0, bodyLen);

                    int affectedGroup = -1;
                    if (!isParity)
                    {
                        if (shardIdx < b.DataCount)
                        {
                            if (shardIdx > b.HighestDataIdxSeen) b.HighestDataIdxSeen = shardIdx;
                            if (b.DataShards[shardIdx] == null)
                            {
                                b.DataShards[shardIdx] = slice;
                                b.ReceivedDataCount++;
                                if (isRetransmit) Interlocked.Increment(ref nackRecoveredPackets);
                                if (b.ParityCount > 0)
                                {
                                    affectedGroup = b.RsFec
                                        ? (shardIdx / b.GroupSize)
                                        : (b.InterleavedFec ? (shardIdx % b.ParityCount) : (shardIdx / b.GroupSize));
                                }
                            }
                        }
                    }
                    else
                    {
                        b.AnyParitySeen = true;
                        if (b.ParityShards != null && shardIdx < b.ParityShards.Length && b.ParityShards[shardIdx] == null)
                        {
                            b.ParityShards[shardIdx] = slice;
                            affectedGroup = (b.RsFec && b.ParityCount > 0) ? (shardIdx / b.ParityCount) : shardIdx;
                        }
                    }

                    // 0-RTT FEC recovery: GF(2^8) multi-erasure RS-FEC or O(1) XOR group recovery
                    if (b.ReceivedDataCount < b.DataCount && b.ParityShards != null && affectedGroup >= 0)
                    {
                        if (b.RsFec)
                        {
                            int stStart = affectedGroup * b.GroupSize;
                            int stK = Math.Min(b.GroupSize, b.DataCount - stStart);
                            int parBase = affectedGroup * b.ParityCount;
                            if (stK > 0 && parBase + b.ParityCount <= b.ParityShards.Length)
                            {
                                int rec = BoBoRsFec.TryRecoverStripe(b.DataShards, stStart, stK, b.ParityShards, parBase, b.ParityCount);
                                if (rec > 0)
                                {
                                    b.ReceivedDataCount += rec;
                                    Interlocked.Add(ref fecRecoveredPackets, rec);
                                }
                            }
                        }
                        else
                        {
                            TryFecRecoverGroupLocked(b, affectedGroup);
                        }
                    }

                    if (b.ReceivedDataCount >= b.DataCount)
                    {
                        AssembleBucketLocked(b);
                    }
                }

                // 1. If a completed keyframe is ready, it cleanly resets any prior missing gap and delivers immediately
                if (b.IsComplete && b.IsKeyframe)
                {
                    DeliverBucketAndFollowingLocked(b, outReadyFrames);
                    return;
                }

                // 2. If this completed frame is the exact next frame in sequence (or the very first frame), deliver it and any buffered contiguous successors!
                if (b.IsComplete && (!hasDeliveredFrame || unchecked((int)(frameId - lastDeliveredFrameId)) == 1))
                {
                    DeliverBucketAndFollowingLocked(b, outReadyFrames);
                    return;
                }

                // 3. Out-of-order later frame completed while an older frame is still in flight:
                // hold briefly (adaptive jitterGraceMs / nackGraceMs) so jitter, FEC parity & NACKs can arrive before declaring a gap!
                if (hasDeliveredFrame && !awaitingKeyframe)
                {
                    bool hasCompletedFutureFrame = false;
                    uint maxCompleteFuture = lastDeliveredFrameId;
                    foreach (KeyValuePair<uint, FrameBucket> kv in buckets)
                    {
                        if (kv.Value.IsComplete && unchecked((int)(kv.Key - lastDeliveredFrameId)) > 1)
                        {
                            hasCompletedFutureFrame = true;
                            if (unchecked((int)(kv.Key - maxCompleteFuture)) > 0)
                                maxCompleteFuture = kv.Key;
                        }
                    }

                    if (hasCompletedFutureFrame)
                    {
                        if (gapFirstSeenTicks == 0) gapFirstSeenTicks = nowTicks;
                        double waitMs = (nowTicks - gapFirstSeenTicks) * 1000.0 / Stopwatch.Frequency;
                        int aheadFrames = unchecked((int)(maxCompleteFuture - lastDeliveredFrameId));
                        if (waitMs >= effectiveGraceMs || aheadFrames >= maxAhead)
                        {
                            // Prior P-frame truly vanished beyond grace -> drop broken chain & request single debounced PLI
                            Interlocked.Increment(ref droppedIncompleteFrames);
                            buckets.Clear();
                            gapFirstSeenTicks = 0;
                            awaitingKeyframe = true;
                            awaitingKeyframeSinceTicks = nowTicks;
                            needPli = ShouldTriggerPliLocked(baseRtt, nowTicks);
                        }
                    }
                }
            }
        }

        internal void PollRecovery(long nowTicks, double currentRttMs, List<BoBoUdpNackRequest> outNacks, out bool needPli)
        {
            needPli = false;
            if (outNacks != null) outNacks.Clear();

            double baseRtt = (currentRttMs > 0.1 && currentRttMs < 8000.0) ? currentRttMs : 20.0;
            double jitterGraceMs = Math.Max(BaseOutOfOrderGraceMs, Math.Min(140.0, baseRtt * 0.9));
            double nackGraceMs = NackEnabled
                ? Math.Max(jitterGraceMs, Math.Min(520.0, baseRtt * 1.65 + 35.0))
                : jitterGraceMs;
            int maxAhead = ComputeMaxAheadFrames(NackEnabled, baseRtt);

            lock (gate)
            {
                if (hasSeqBaseline) EvaluateLossWindowLocked(nowTicks);
                if (buckets.Count == 0)
                {
                    if (awaitingKeyframe && HasExceededKeyframeStartupGraceLocked(baseRtt, nowTicks))
                    {
                        needPli = ShouldTriggerPliLocked(baseRtt, nowTicks);
                    }
                    return;
                }

                scratchOrdered.Clear();
                try
                {
                    foreach (FrameBucket fb in buckets.Values) scratchOrdered.Add(fb);
                    scratchOrdered.Sort(BucketFrameIdComparison);
                    uint highestSeenFrameId = scratchOrdered[scratchOrdered.Count - 1].FrameId;

                    int addedNacks = 0;
                    if (NackEnabled && outNacks != null)
                    {
                        for (int bi = 0; bi < scratchOrdered.Count && outNacks.Count < BoBoUdpNackCodec.MaxEntriesPerPacket; bi++)
                        {
                            FrameBucket b = scratchOrdered[bi];
                            if (b.IsComplete) continue;
                            if (awaitingKeyframe && !b.IsKeyframe) continue;
                            bool rttEligible = (b.IsKeyframe ? (baseRtt <= 550.0) : (baseRtt <= 450.0)) && latestLossPct < 25.0;
                            if (!rttEligible) continue;

                            double ageMs = (nowTicks - b.CreatedTicks) * 1000.0 / Stopwatch.Frequency;
                            if (!b.IsKeyframe && ageMs >= nackGraceMs * 0.92) continue;

                            double idleMs = (nowTicks - b.LastShardTicks) * 1000.0 / Stopwatch.Frequency;
                            bool hasNewerFrame = b.FrameId != highestSeenFrameId;
                            int maxRetries = b.IsKeyframe ? 3 : 2;
                            double retryIntervalMs = Math.Max(10.0, Math.Min(120.0, baseRtt * 0.90 + 4.0));

                            int groupCount = b.ParityCount > 0 ? b.ParityCount : 1;
                            for (int g = 0; g < groupCount && outNacks.Count < BoBoUdpNackCodec.MaxEntriesPerPacket; g++)
                            {
                                int start = (b.ParityCount > 0 && b.InterleavedFec) ? g : (b.ParityCount > 0 ? g * b.GroupSize : 0);
                                int step = (b.ParityCount > 0 && b.InterleavedFec) ? b.ParityCount : 1;
                                int end = (b.ParityCount > 0 && b.InterleavedFec)
                                    ? b.DataCount
                                    : (b.ParityCount > 0 ? Math.Min(b.DataCount, start + b.GroupSize) : b.DataCount);
                                if (step <= 0) continue;

                                int missingCount = 0;
                                int firstMissing = -1;
                                int lastMissing = -1;
                                for (int idx = start; idx < end; idx += step)
                                {
                                    if (b.DataShards[idx] == null)
                                    {
                                        if (firstMissing < 0) firstMissing = idx;
                                        lastMissing = idx;
                                        missingCount++;
                                    }
                                }
                                if (missingCount == 0) continue;

                                bool groupEligible;
                                double fastIdleMs = Math.Max(3.5, Math.Min(8.0, baseRtt * 0.35));
                                if (missingCount >= 2)
                                {
                                    groupEligible = hasNewerFrame || b.AnyParitySeen || idleMs >= fastIdleMs || b.HighestDataIdxSeen >= lastMissing + 2;
                                }
                                else if (b.ParityCount == 0)
                                {
                                    groupEligible = hasNewerFrame || idleMs >= Math.Max(4.5, Math.Min(10.0, baseRtt * 0.40)) || b.HighestDataIdxSeen >= firstMissing + 2;
                                }
                                else
                                {
                                    double pacerTailGraceMs = b.AnyParitySeen
                                        ? Math.Max(2.5, Math.Min(10.0, baseRtt * 0.22))
                                        : Math.Max(4.5, Math.Min(16.0, baseRtt * 0.35));
                                    groupEligible = hasNewerFrame || idleMs >= pacerTailGraceMs;
                                }
                                if (!groupEligible) continue;

                                if (b.NackSentTicks == null)
                                {
                                    b.NackSentTicks = new long[b.DataCount];
                                    b.NackRetries = new byte[b.DataCount];
                                }

                                for (int idx = start; idx < end && outNacks.Count < BoBoUdpNackCodec.MaxEntriesPerPacket; idx += step)
                                {
                                    if (b.DataShards[idx] != null) continue;
                                    if (b.NackRetries[idx] >= maxRetries) continue;
                                    long prevSent = b.NackSentTicks[idx];
                                    double sinceSentMs = prevSent == 0 ? double.MaxValue : (nowTicks - prevSent) * 1000.0 / Stopwatch.Frequency;
                                    if (prevSent == 0 || sinceSentMs >= retryIntervalMs)
                                    {
                                        b.NackSentTicks[idx] = nowTicks;
                                        b.NackRetries[idx]++;
                                        b.HasActiveNack = true;
                                        outNacks.Add(new BoBoUdpNackRequest { FrameId = b.FrameId, ShardIdx = (ushort)idx });
                                        addedNacks++;
                                    }
                                }
                            }
                        }
                    }
                    if (addedNacks > 0) Interlocked.Add(ref nackRequestsSent, addedNacks);

                    if (hasDeliveredFrame && !awaitingKeyframe)
                    {
                        bool hasCompletedFutureFrame = false;
                        uint maxCompleteFuture = lastDeliveredFrameId;
                        foreach (KeyValuePair<uint, FrameBucket> kv in buckets)
                        {
                            if (kv.Value.IsComplete && unchecked((int)(kv.Key - lastDeliveredFrameId)) > 1)
                            {
                                hasCompletedFutureFrame = true;
                                if (unchecked((int)(kv.Key - maxCompleteFuture)) > 0)
                                    maxCompleteFuture = kv.Key;
                            }
                        }

                        if (hasCompletedFutureFrame)
                        {
                            if (gapFirstSeenTicks == 0) gapFirstSeenTicks = nowTicks;
                            double waitMs = (nowTicks - gapFirstSeenTicks) * 1000.0 / Stopwatch.Frequency;
                            int aheadFrames = unchecked((int)(maxCompleteFuture - lastDeliveredFrameId));
                            if (waitMs >= nackGraceMs || aheadFrames >= maxAhead)
                            {
                                Interlocked.Increment(ref droppedIncompleteFrames);
                                buckets.Clear();
                                gapFirstSeenTicks = 0;
                                awaitingKeyframe = true;
                                awaitingKeyframeSinceTicks = nowTicks;
                                needPli = ShouldTriggerPliLocked(baseRtt, nowTicks);
                                return;
                            }
                        }
                    }

                    FrameBucket head = null;
                    for (int i = 0; i < scratchOrdered.Count; i++)
                    {
                        if (!scratchOrdered[i].IsComplete)
                        {
                            head = scratchOrdered[i];
                            break;
                        }
                    }
                    if (head != null && (!awaitingKeyframe || head.IsKeyframe))
                    {
                        double headIdleMs = (nowTicks - head.LastShardTicks) * 1000.0 / Stopwatch.Frequency;
                        double tailLimitMs = head.IsKeyframe
                            ? Math.Max(420.0, Math.Min(900.0, baseRtt * 3.2 + 220.0))
                            : Math.Max(180.0, nackGraceMs + 40.0);
                        if (headIdleMs >= tailLimitMs)
                        {
                            Interlocked.Increment(ref droppedIncompleteFrames);
                            buckets.Clear();
                            gapFirstSeenTicks = 0;
                            awaitingKeyframe = true;
                            awaitingKeyframeSinceTicks = nowTicks;
                            needPli = ShouldTriggerPliLocked(baseRtt, nowTicks);
                        }
                    }
                }
                finally
                {
                    scratchOrdered.Clear();
                }
            }
        }

        private static void AssembleBucketLocked(FrameBucket b)
        {
            int totalBytes = 0;
            for (int i = 0; i < b.DataCount; i++) totalBytes += b.DataShards[i].Length;
            byte[] full = new byte[totalBytes];
            int writePos = 0;
            for (int i = 0; i < b.DataCount; i++)
            {
                byte[] s = b.DataShards[i];
                Buffer.BlockCopy(s, 0, full, writePos, s.Length);
                writePos += s.Length;
            }
            b.AssembledData = full;
            b.IsComplete = true;
            b.DataShards = null;
            b.ParityShards = null;
        }

        private void DeliverBucketAndFollowingLocked(FrameBucket first, List<BoBoReassembledVideoFrame> outReady)
        {
            FrameBucket cur = first;
            while (cur != null && cur.IsComplete)
            {
                uint fid = cur.FrameId;
                outReady.Add(new BoBoReassembledVideoFrame
                {
                    FrameId = fid,
                    TimestampMs = cur.TimestampMs,
                    Width = cur.Width,
                    Height = cur.Height,
                    IsKeyframe = cur.IsKeyframe,
                    IsHevc = cur.IsHevc,
                    H264Data = cur.AssembledData
                });
                lastDeliveredFrameId = fid;
                hasDeliveredFrame = true;
                if (cur.IsKeyframe)
                {
                    awaitingKeyframe = false;
                    awaitingKeyframeSinceTicks = 0;
                }
                RemoveOlderBucketsLocked(fid);
                buckets.Remove(fid);
                gapFirstSeenTicks = 0;

                FrameBucket nextB;
                if (buckets.TryGetValue(unchecked(fid + 1), out nextB) && nextB.IsComplete)
                {
                    cur = nextB;
                }
                else
                {
                    cur = null;
                }
            }
        }

        private void TryFecRecoverGroupLocked(FrameBucket b, int g)
        {
            if (b.ParityShards == null || g < 0 || g >= b.ParityShards.Length) return;
            byte[] par = b.ParityShards[g];
            if (par == null || par.Length < 2) return;

            int start = b.InterleavedFec ? g : (g * b.GroupSize);
            int step = b.InterleavedFec ? b.ParityCount : 1;
            int end = b.InterleavedFec ? b.DataCount : Math.Min(b.DataCount, start + b.GroupSize);
            if (step <= 0) return;

            int missingIdx = -1;
            int missingCount = 0;
            for (int i = start; i < end; i += step)
            {
                if (b.DataShards[i] == null)
                {
                    missingIdx = i;
                    missingCount++;
                    if (missingCount > 1) return;
                }
            }
            if (missingCount != 1 || missingIdx < 0) return;

            ushort recLen = BoBoUdpCrypto.ReadUInt16LE(par, 0);
            for (int i = start; i < end; i += step)
            {
                if (i == missingIdx) continue;
                recLen ^= (ushort)b.DataShards[i].Length;
            }
            if (recLen == 0 || recLen > BoBoUdpFec.MaxShardPayloadBytes || recLen + 2 > par.Length) return;

            byte[] recovered = new byte[recLen];
            Buffer.BlockCopy(par, 2, recovered, 0, recLen);
            for (int i = start; i < end; i += step)
            {
                if (i == missingIdx) continue;
                byte[] other = b.DataShards[i];
                int n = Math.Min(recLen, other.Length);
                for (int k = 0; k < n; k++) recovered[k] ^= other[k];
            }

            b.DataShards[missingIdx] = recovered;
            b.ReceivedDataCount++;
            Interlocked.Increment(ref fecRecoveredPackets);
        }

        private bool HasPendingKeyframeBucketLocked()
        {
            foreach (FrameBucket b in buckets.Values)
            {
                if (b.IsKeyframe && !b.IsComplete) return true;
            }
            return false;
        }

        private bool HasExceededKeyframeStartupGraceLocked(double baseRtt, long nowTicks)
        {
            if (awaitingKeyframeSinceTicks == 0) return true;
            double graceMs = Math.Max(260.0, Math.Min(900.0, baseRtt * 2.5 + 120.0));
            return ((nowTicks - awaitingKeyframeSinceTicks) * 1000.0 / Stopwatch.Frequency) >= graceMs;
        }

        private void PruneStaleBucketsLocked(uint newestFrameId, int maxAhead, double currentRttMs, long nowTicks, ref bool needPli)
        {
            int pruneLimit = Math.Max(12, maxAhead + 4);
            if (buckets.Count <= pruneLimit) return;
            var toRemove = new List<uint>();
            foreach (KeyValuePair<uint, FrameBucket> kv in buckets)
            {
                if (unchecked((int)(newestFrameId - kv.Key)) >= pruneLimit)
                {
                    toRemove.Add(kv.Key);
                }
            }
            if (toRemove.Count > 0)
            {
                for (int i = 0; i < toRemove.Count; i++) buckets.Remove(toRemove[i]);
                Interlocked.Add(ref droppedIncompleteFrames, toRemove.Count);
                if (!awaitingKeyframe)
                {
                    awaitingKeyframe = true;
                    awaitingKeyframeSinceTicks = nowTicks;
                    needPli = ShouldTriggerPliLocked(currentRttMs, nowTicks);
                }
            }
        }

        private void RemoveOlderBucketsLocked(uint upToFrameId)
        {
            if (buckets.Count <= 1) return;
            var toRemove = new List<uint>();
            foreach (KeyValuePair<uint, FrameBucket> kv in buckets)
            {
                if (unchecked((int)(kv.Key - upToFrameId)) < 0) toRemove.Add(kv.Key);
            }
            for (int i = 0; i < toRemove.Count; i++) buckets.Remove(toRemove[i]);
        }

        private bool ShouldTriggerPliLocked(double currentRttMs, long now)
        {
            double ms = (now - lastPliTicks) * 1000.0 / Stopwatch.Frequency;
            double cooldownMs = Math.Max(500.0, Math.Min(1200.0, currentRttMs * 4.0));
            if (lastPliTicks == 0 || ms >= cooldownMs)
            {
                lastPliTicks = now;
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// 实时自研拥塞控制与自适应码率/帧率控制器（GCC / AIMD 思路，兼容 UDP 与 TCP+TLS 双通道）：
    /// - 结合滚动 12 秒基线队列延迟（currentRtt - minRtt）、抖动（EWMA Jitter）、丢包率与发送背压事件，毫秒级乘性降码率；
    /// - 网络空闲稳定且低抖动后平缓加性回升至目标码率与帧率，全程通过 ICodecAPI 热生效，零重启无黑屏。
    /// </summary>
    internal sealed class BoBoAdaptiveBitrateController
    {
        private const double MinRttWindowSec = 6.0;
        private readonly object gate = new object();
        private bool isLanLink;
        private bool enabled;
        private int targetBitrateKbps;
        private int targetFps;
        private int currentBitrateKbps;
        private int currentFps;
        private double minRttMs = -1.0;
        private double currentBucketMinRtt = -1.0;
        private double prevBucketMinRtt = -1.0;
        private long rttBucketStartTicks;
        private double smoothedRttMs = -1.0;
        private double prevRttMs = -1.0;
        private double rttJitterMs;
        private double rttWin0 = -1.0;
        private double rttWin1 = -1.0;
        private double rttWin2 = -1.0;
        private double clientJitterMs;
        private double delayTrendMs;
        private double overuseThresholdMs = 12.0;
        private int consecutiveOveruseTicks;
        private long overuseStartTicks;
        private BoBoCongestionSignal congestionSignal = BoBoCongestionSignal.Normal;
        private double smoothedLossPct;
        private long lastDecreaseTicks;
        private long lastIncreaseTicks;
        private long lowBitrateSinceTicks;
        private long fpsStepDownSinceTicks;
        private int consecutiveManualBackpressures;
        private double smoothedRecvKbps;
        private double smoothedSendKbps;
        private int consecutiveSevereTicks;
        private int bottleneckCeilingKbps;
        private long bottleneckHoldUntilTicks;
        private long manualFloorStuckSinceTicks;
        private readonly BoBoBweV9Controller bweV9;
        private bool v9Active;

        internal static int ComputeTcpQueueLimit(int fps)
        {
            int safeFps = Math.Max(15, Math.Min(240, fps));
            return Math.Max(4, Math.Min(10, (int)Math.Ceiling(safeFps / 16.0)));
        }

        internal BoBoAdaptiveBitrateController(bool autoEnabled, int targetBitrateKbps, int targetFps, double initialRttMs, bool isLan = true)
        {
            enabled = autoEnabled;
            isLanLink = isLan && (initialRttMs <= 0.0 || initialRttMs <= 55.0);
            this.targetBitrateKbps = ClampBitrate(targetBitrateKbps);
            this.targetFps = ClampFps(targetFps);
            this.currentFps = this.targetFps;

            // On WAN / Campus / Cellular / Tailscale links, preserve high frame rate when RTT is moderate
            // and ramp smoothly toward 30 Mbps without unnecessarily throttling 90Hz down to 60fps.
            if (autoEnabled && initialRttMs > 95.0)
            {
                this.currentBitrateKbps = Math.Min(this.targetBitrateKbps, 3500);
                this.currentFps = Math.Min(this.targetFps, 45);
            }
            else if (autoEnabled && !isLanLink)
            {
                this.currentBitrateKbps = Math.Min(this.targetBitrateKbps, 6000);
                this.currentFps = (this.targetFps > 90 && initialRttMs <= 85.0)
                    ? this.targetFps
                    : Math.Min(this.targetFps, 90);
            }
            else if (!autoEnabled && !isLanLink && initialRttMs >= 95.0)
            {
                // Smoothly warm up fixed bitrate presets on high-RTT links so Frame 0 IDR bursts never spike packet loss.
                this.currentBitrateKbps = Math.Min(this.targetBitrateKbps, 3200);
            }
            else
            {
                this.currentBitrateKbps = this.targetBitrateKbps;
            }

            if (initialRttMs > 0.1)
            {
                minRttMs = initialRttMs;
                currentBucketMinRtt = initialRttMs;
                smoothedRttMs = initialRttMs;
                prevRttMs = initialRttMs;
                rttWin0 = initialRttMs;
                rttWin1 = initialRttMs;
                rttWin2 = initialRttMs;
            }
            long now = Stopwatch.GetTimestamp();
            lastIncreaseTicks = now;
            rttBucketStartTicks = now;
            bweV9 = new BoBoBweV9Controller(autoEnabled, targetBitrateKbps, targetFps, initialRttMs, isLan);
        }

        internal int TargetBitrateKbps { get { lock (gate) { return targetBitrateKbps; } } }
        internal int CurrentBitrateKbps { get { lock (gate) { return currentBitrateKbps; } } }
        internal int CurrentFps { get { lock (gate) { return currentFps; } } }
        internal bool AutoEnabled { get { lock (gate) { return enabled; } } }
        internal bool IsCongestionThrottled { get { lock (gate) { return !enabled && currentBitrateKbps < targetBitrateKbps; } } }
        internal bool IsBandwidthLimited
        {
            get
            {
                lock (gate)
                {
                    // 仅在实测检测到拥塞天花板或发生过拥塞降档时标记带宽受限，避免初始热身爬坡期误报
                    return bottleneckCeilingKbps > 0
                        || congestionSignal == BoBoCongestionSignal.Overuse
                        || (lastDecreaseTicks != 0 && currentBitrateKbps < targetBitrateKbps);
                }
            }
        }
        internal double LatestJitterMs { get { lock (gate) { return Math.Max(rttJitterMs, clientJitterMs); } } }
        internal double CurrentBaselineRttMs { get { lock (gate) { return minRttMs; } } }
        internal BoBoCongestionSignal CurrentSignal { get { lock (gate) { return congestionSignal; } } }
        internal double CurrentDelayTrendMs { get { lock (gate) { return delayTrendMs; } } }
        internal double PacingHeadroomFactor
        {
            get
            {
                lock (gate)
                {
                    if (congestionSignal == BoBoCongestionSignal.Overuse) return 1.04;
                    if (congestionSignal == BoBoCongestionSignal.Hold) return 1.08;
                    return 1.12;
                }
            }
        }

        internal void UpdateTarget(bool autoEnabled, int newTargetBitrateKbps, int newTargetFps)
        {
            lock (gate)
            {
                bweV9.UpdateTarget(autoEnabled, newTargetBitrateKbps, newTargetFps);
                bool enablingAuto = autoEnabled && !enabled;
                enabled = autoEnabled;
                targetBitrateKbps = ClampBitrate(newTargetBitrateKbps);
                targetFps = ClampFps(newTargetFps);
                lowBitrateSinceTicks = 0;
                fpsStepDownSinceTicks = 0;
                consecutiveManualBackpressures = 0;
                manualFloorStuckSinceTicks = 0;
                consecutiveSevereTicks = 0;
                if (!enabled)
                {
                    currentBitrateKbps = (smoothedRecvKbps >= 600.0 && bottleneckCeilingKbps > 0)
                        ? Math.Min(targetBitrateKbps, bottleneckCeilingKbps)
                        : targetBitrateKbps;
                    currentFps = targetFps;
                    return;
                }
                int maxBitrate = isLanLink ? targetBitrateKbps : Math.Min(targetBitrateKbps, enablingAuto ? 18000 : 45000);
                if (!isLanLink && bottleneckCeilingKbps > 0)
                {
                    maxBitrate = Math.Min(maxBitrate, bottleneckCeilingKbps);
                }
                bool linkHealthyForHighFps = congestionSignal != BoBoCongestionSignal.Overuse
                    && (smoothedRttMs <= 0.0 || smoothedRttMs <= 85.0)
                    && smoothedLossPct < 2.0;
                int maxFps = (isLanLink || (targetFps > 90 && linkHealthyForHighFps))
                    ? targetFps
                    : Math.Min(targetFps, 90);
                bool linkHealthyForAuto = congestionSignal != BoBoCongestionSignal.Overuse
                    && (smoothedRttMs <= 0.0 || smoothedRttMs <= 65.0)
                    && smoothedLossPct < 1.5;
                if (linkHealthyForAuto)
                {
                    int wanFloorCap = (bottleneckCeilingKbps > 0)
                        ? Math.Min(maxBitrate, bottleneckCeilingKbps)
                        : Math.Min(maxBitrate, Math.Min(targetBitrateKbps, 14000));
                    int healthyFloor = isLanLink ? maxBitrate : wanFloorCap;
                    currentBitrateKbps = Math.Min(maxBitrate, Math.Max(currentBitrateKbps, healthyFloor));
                }
                else
                {
                    currentBitrateKbps = Math.Min(currentBitrateKbps, maxBitrate);
                }
                currentFps = maxFps;
                if (enablingAuto) lastIncreaseTicks = Stopwatch.GetTimestamp();
            }
        }

        internal bool OnDirectPathPromoted(out int newBitrateKbps, out int newFps)
        {
            return OnDirectPathPromoted(false, out newBitrateKbps, out newFps);
        }

        internal bool OnDirectPathPromoted(bool promotedLanDirect, out int newBitrateKbps, out int newFps)
        {
            lock (gate)
            {
                int prevBps = currentBitrateKbps;
                int prevFps = currentFps;

                if (promotedLanDirect) isLanLink = true;
                bweV9.OnDirectPathPromoted(promotedLanDirect, Stopwatch.GetTimestamp());
                minRttMs = -1.0;
                currentBucketMinRtt = -1.0;
                prevBucketMinRtt = -1.0;
                smoothedRttMs = -1.0;
                prevRttMs = -1.0;
                rttWin0 = -1.0;
                rttWin1 = -1.0;
                rttWin2 = -1.0;
                rttJitterMs = 0.0;
                clientJitterMs = 0.0;
                delayTrendMs = 0.0;
                consecutiveOveruseTicks = 0;
                overuseStartTicks = 0;
                lowBitrateSinceTicks = 0;
                fpsStepDownSinceTicks = 0;
                consecutiveManualBackpressures = 0;
                smoothedRecvKbps = 0.0;
                smoothedSendKbps = 0.0;
                consecutiveSevereTicks = 0;
                bottleneckCeilingKbps = 0;
                bottleneckHoldUntilTicks = 0;
                manualFloorStuckSinceTicks = 0;
                lastDecreaseTicks = 0;
                lastIncreaseTicks = Stopwatch.GetTimestamp();
                congestionSignal = BoBoCongestionSignal.Normal;

                int maxFps = (isLanLink || targetFps > 90) ? targetFps : Math.Min(targetFps, 90);
                currentFps = maxFps;
                if (enabled)
                {
                    int directStart = Math.Min(targetBitrateKbps, promotedLanDirect ? 28000 : 8000);
                    currentBitrateKbps = Math.Max(currentBitrateKbps, directStart);
                }
                else
                {
                    currentBitrateKbps = targetBitrateKbps;
                }

                newBitrateKbps = currentBitrateKbps;
                newFps = currentFps;
                return currentBitrateKbps != prevBps || currentFps != prevFps;
            }
        }

        internal bool OnPathSwitched(bool newIsLan, out int newBitrateKbps, out int newFps)
        {
            lock (gate)
            {
                int prevBps = currentBitrateKbps;
                int prevFps = currentFps;

                isLanLink = newIsLan;
                bweV9.OnPathSwitched(newIsLan, Stopwatch.GetTimestamp());
                minRttMs = -1.0;
                currentBucketMinRtt = -1.0;
                prevBucketMinRtt = -1.0;
                smoothedRttMs = -1.0;
                prevRttMs = -1.0;
                rttWin0 = -1.0;
                rttWin1 = -1.0;
                rttWin2 = -1.0;
                rttJitterMs = 0.0;
                clientJitterMs = 0.0;
                delayTrendMs = 0.0;
                consecutiveOveruseTicks = 0;
                overuseStartTicks = 0;
                consecutiveSevereTicks = 0;
                bottleneckCeilingKbps = 0;
                bottleneckHoldUntilTicks = 0;
                congestionSignal = BoBoCongestionSignal.Normal;

                if (enabled)
                {
                    currentBitrateKbps = bweV9.CurrentWireKbps;
                }
                else
                {
                    currentBitrateKbps = targetBitrateKbps;
                }
                newBitrateKbps = currentBitrateKbps;
                newFps = currentFps;
                return currentBitrateKbps != prevBps || currentFps != prevFps;
            }
        }

        internal bool OnCongestionBackpressure(out int newBitrateKbps, out int newFps)
        {
            lock (gate)
            {
                long now = Stopwatch.GetTimestamp();
                bool severeCollapse = (smoothedRttMs >= 420.0 || smoothedLossPct >= 12.0);
                if (!enabled && !severeCollapse)
                {
                    consecutiveManualBackpressures++;
                    if (consecutiveManualBackpressures < 6 && smoothedLossPct < 5.0)
                    {
                        newBitrateKbps = currentBitrateKbps;
                        newFps = currentFps;
                        return false;
                    }
                }
                congestionSignal = BoBoCongestionSignal.Overuse;
                double cooldownMs = severeCollapse ? 400.0 : (enabled ? 600.0 : 1200.0);
                if (lastDecreaseTicks != 0 && ElapsedMs(lastDecreaseTicks, now) < cooldownMs)
                {
                    newBitrateKbps = currentBitrateKbps;
                    newFps = currentFps;
                    return false;
                }

                int floorBps = (enabled ? 600 : (severeCollapse ? 1200 : ManualFloorKbps()));
                double factor = severeCollapse ? 0.55 : (enabled ? 0.65 : 0.85);
                int reduced = Math.Max(floorBps, ClampBitrate((int)(currentBitrateKbps * factor)));
                if (reduced < currentBitrateKbps)
                {
                    currentBitrateKbps = reduced;
                    lastDecreaseTicks = now;
                    lastIncreaseTicks = now;
                    consecutiveManualBackpressures = 0;
                    if ((enabled || severeCollapse) && currentBitrateKbps <= 1800 && currentFps > 30)
                    {
                        currentFps = 30;
                    }
                    newBitrateKbps = currentBitrateKbps;
                    newFps = currentFps;
                    return true;
                }
                newBitrateKbps = currentBitrateKbps;
                newFps = currentFps;
                return false;
            }
        }

        internal bool OnTelemetryV9(
            BoBoBweTelemetry tel,
            int streamWidth,
            int streamHeight,
            bool textPriorityMode,
            bool rsFecNegotiated,
            out int newBitrateKbps,
            out int newFps,
            out BoBoMediaAllocation alloc)
        {
            lock (gate)
            {
                v9Active = true;
                bool changed;
                alloc = bweV9.OnTelemetry(tel, streamWidth, streamHeight, textPriorityMode, rsFecNegotiated, out changed);
                currentBitrateKbps = alloc.WireBudgetKbps;
                currentFps = alloc.RecommendedFps;
                congestionSignal = alloc.Signal;
                if (tel.RttMs > 0.1 && tel.RttMs < 8000.0)
                {
                    if (minRttMs < 0.0 || tel.RttMs < minRttMs) minRttMs = tel.RttMs;
                    smoothedRttMs = smoothedRttMs < 0.0 ? tel.RttMs : (smoothedRttMs * 0.65 + tel.RttMs * 0.35);
                }
                if (tel.LossPct >= 0.0 && tel.LossPct <= 100.0) smoothedLossPct = tel.LossPct;
                if (tel.JitterMs >= 0.0) clientJitterMs = tel.JitterMs;
                if (bweV9.IsBandwidthLimited && bweV9.EstimatedBtlBwKbps > 600.0)
                    bottleneckCeilingKbps = ClampBitrate((int)Math.Round(bweV9.EstimatedBtlBwKbps));
                else if (!bweV9.IsBandwidthLimited)
                    bottleneckCeilingKbps = 0;
                newBitrateKbps = currentBitrateKbps;
                newFps = currentFps;
                return changed;
            }
        }

        internal bool IsV9Active { get { lock (gate) { return v9Active; } } }
        internal BoBoBweState V9State { get { lock (gate) { return bweV9.State; } } }
        internal BoBoLossClass V9LossClass { get { lock (gate) { return bweV9.LastLossClass; } } }

        internal bool OnTelemetry(double rttMs, double lossPct, out int newBitrateKbps, out int newFps)
        {
            return OnTelemetry(rttMs, lossPct, 0.0, Stopwatch.GetTimestamp(), out newBitrateKbps, out newFps);
        }

        internal bool OnTelemetry(double rttMs, double lossPct, long nowTicks, out int newBitrateKbps, out int newFps)
        {
            return OnTelemetry(rttMs, lossPct, 0.0, nowTicks, out newBitrateKbps, out newFps);
        }

        internal bool OnTelemetry(double rttMs, double lossPct, double reportedJitterMs, out int newBitrateKbps, out int newFps)
        {
            return OnTelemetry(rttMs, lossPct, reportedJitterMs, Stopwatch.GetTimestamp(), out newBitrateKbps, out newFps);
        }

        internal bool OnTelemetry(double rttMs, double lossPct, double reportedJitterMs, long nowTicks, out int newBitrateKbps, out int newFps)
        {
            return OnTelemetry(rttMs, lossPct, reportedJitterMs, 0, nowTicks, out newBitrateKbps, out newFps);
        }

        internal bool OnTelemetry(double rttMs, double lossPct, double reportedJitterMs, int measuredRecvKbps, long nowTicks, out int newBitrateKbps, out int newFps)
        {
            return OnTelemetry(rttMs, lossPct, reportedJitterMs, measuredRecvKbps, -1, nowTicks, out newBitrateKbps, out newFps);
        }

        internal bool OnTelemetry(double rttMs, double lossPct, double reportedJitterMs, int measuredRecvKbps, int actualSendKbps, long nowTicks, out int newBitrateKbps, out int newFps)
        {
            lock (gate)
            {
                long now = nowTicks;
                if (rttBucketStartTicks == 0) rttBucketStartTicks = now;
                double bucketElapsedSec = (now - rttBucketStartTicks) / (double)Stopwatch.Frequency;
                if (bucketElapsedSec >= MinRttWindowSec)
                {
                    if (bucketElapsedSec >= MinRttWindowSec * 2.0)
                    {
                        prevBucketMinRtt = -1.0;
                    }
                    else
                    {
                        prevBucketMinRtt = currentBucketMinRtt;
                    }
                    currentBucketMinRtt = -1.0;
                    rttBucketStartTicks = now;
                }

                if (reportedJitterMs >= 0.0 && reportedJitterMs < 5000.0)
                {
                    clientJitterMs = reportedJitterMs;
                }

                if (rttMs > 0.1 && rttMs < 8000.0)
                {
                    if (prevRttMs > 0.1)
                    {
                        double signedDelta = rttMs - prevRttMs;
                        double absDelta = Math.Abs(signedDelta);
                        rttJitterMs = rttJitterMs * 0.75 + Math.Min(absDelta, 120.0) * 0.25;
                        // GCC-inspired smoothed delay gradient (+ = queue growing, <=0 = draining)
                        double clampedGrad = Math.Max(-80.0, Math.Min(80.0, signedDelta));
                        delayTrendMs = delayTrendMs * 0.75 + clampedGrad * 0.25;

                        // Require >=2 consecutive upward ticks to ignore one-off baseline steps or Wi-Fi spikes
                        if (signedDelta > 1.5 && delayTrendMs > overuseThresholdMs)
                        {
                            consecutiveOveruseTicks++;
                            if (overuseStartTicks == 0) overuseStartTicks = now;
                        }
                        else if (delayTrendMs > overuseThresholdMs && consecutiveOveruseTicks >= 1 && signedDelta >= -1.0)
                        {
                            consecutiveOveruseTicks++;
                        }
                        else
                        {
                            consecutiveOveruseTicks = 0;
                            overuseStartTicks = 0;
                        }

                        // Slowly adapt threshold toward observed noise floor (GCC adaptive gamma)
                        double targetGamma = Math.Max(6.0, Math.Min(28.0, Math.Abs(delayTrendMs) * 1.15 + 6.0));
                        overuseThresholdMs = overuseThresholdMs * 0.92 + targetGamma * 0.08;
                    }
                    prevRttMs = rttMs;
                    if (rttWin0 <= 0.1)
                    {
                        rttWin0 = rttMs;
                        rttWin1 = rttMs;
                        rttWin2 = rttMs;
                    }
                    else
                    {
                        rttWin2 = rttWin1;
                        rttWin1 = rttWin0;
                        rttWin0 = rttMs;
                    }
                    double filteredRttMs = Median3(rttWin0, rttWin1, rttWin2);
                    if (currentBucketMinRtt < 0 || rttMs < currentBucketMinRtt) currentBucketMinRtt = rttMs;

                    if (currentBucketMinRtt > 0 && prevBucketMinRtt > 0)
                        minRttMs = Math.Min(currentBucketMinRtt, prevBucketMinRtt);
                    else if (currentBucketMinRtt > 0)
                        minRttMs = currentBucketMinRtt;
                    else if (prevBucketMinRtt > 0)
                        minRttMs = prevBucketMinRtt;

                    smoothedRttMs = (smoothedRttMs < 0) ? filteredRttMs : (smoothedRttMs * 0.65 + filteredRttMs * 0.35);
                }
                if (lossPct >= 0.0 && lossPct <= 100.0)
                {
                    smoothedLossPct = smoothedLossPct * 0.5 + lossPct * 0.5;
                }
                if (measuredRecvKbps >= 500 && measuredRecvKbps <= MaxSupportedBitrateKbps)
                {
                    smoothedRecvKbps = (smoothedRecvKbps <= 1.0)
                        ? measuredRecvKbps
                        : (smoothedRecvKbps * 0.45 + measuredRecvKbps * 0.55);
                }
                bool hasSendSample = (actualSendKbps >= 0 && actualSendKbps <= MaxSupportedBitrateKbps);
                if (hasSendSample)
                {
                    smoothedSendKbps = (smoothedSendKbps <= 1.0)
                        ? actualSendKbps
                        : (smoothedSendKbps * 0.45 + actualSendKbps * 0.55);
                }

                double instantQueueDelayMs = (minRttMs > 0.1 && rttMs > minRttMs) ? (rttMs - minRttMs) : 0.0;
                double queueDelayMs = (minRttMs > 0 && smoothedRttMs > minRttMs) ? (smoothedRttMs - minRttMs) : 0.0;
                double effectiveJitterMs = Math.Max(rttJitterMs, clientJitterMs);
                bool trendOveruse = consecutiveOveruseTicks >= 2 &&
                    (overuseStartTicks == 0 || ElapsedMs(overuseStartTicks, now) >= 160.0 || delayTrendMs >= overuseThresholdMs * 1.25);

                if (!enabled && lossPct < 3.5 && queueDelayMs < 24.0)
                {
                    consecutiveManualBackpressures = 0;
                    manualFloorStuckSinceTicks = 0;
                }

                if (rttMs >= 420.0 || queueDelayMs >= 260.0 || lossPct >= 14.0)
                {
                    consecutiveSevereTicks++;
                }
                else
                {
                    consecutiveSevereTicks = 0;
                }
                bool severeCollapse = (smoothedRttMs >= 420.0 && rttMs >= 420.0) ||
                    (queueDelayMs >= 300.0 && consecutiveSevereTicks >= 2) ||
                    (rttMs >= 800.0 && lossPct >= 8.0) ||
                    lossPct >= 15.0 ||
                    smoothedLossPct >= 12.0;
                double appLimitedRatio = currentBitrateKbps <= 8000 ? 0.78 : 0.62;
                bool appLimited = hasSendSample && (smoothedSendKbps < currentBitrateKbps * appLimitedRatio);
                double effectiveWireKbps = (!enabled && bottleneckCeilingKbps == 0 && congestionSignal == BoBoCongestionSignal.Normal)
                    ? (currentBitrateKbps * 1.18)
                    : currentBitrateKbps;
                double wireOverRecvRatio = (bottleneckCeilingKbps > 0 || queueDelayMs >= 14.0 || instantQueueDelayMs >= 14.0) ? 0.99 : 1.03;
                bool deliveryGap = hasSendSample
                    ? (smoothedSendKbps >= 800.0 && smoothedSendKbps > smoothedRecvKbps * 1.15)
                    : (effectiveWireKbps > (smoothedRecvKbps * wireOverRecvRatio));
                bool receiverBacklogged = !appLimited && smoothedRecvKbps >= 600.0 && deliveryGap &&
                    (queueDelayMs >= (hasSendSample ? 16.0 : 14.0) ||
                     (!isLanLink && instantQueueDelayMs >= 12.0 && (trendOveruse || lossPct >= 3.5 || !hasSendSample)) ||
                     trendOveruse || lossPct >= 5.0);
                bool earlyQueueOveruse = (lossPct >= 5.0 ||
                    (lossPct >= 3.0 && (queueDelayMs >= 32.0 || trendOveruse)) ||
                    queueDelayMs >= 45.0 ||
                    (trendOveruse && queueDelayMs >= 18.0));

                if (severeCollapse || receiverBacklogged || lossPct >= 5.5 || smoothedLossPct >= 5.0 || queueDelayMs >= (enabled ? 95.0 : 120.0) || earlyQueueOveruse)
                {
                    congestionSignal = BoBoCongestionSignal.Overuse;
                }
                else if (delayTrendMs > overuseThresholdMs * 0.50 ||
                         effectiveJitterMs >= (enabled ? 40.0 : 50.0) ||
                         queueDelayMs >= (enabled ? 24.0 : 30.0) ||
                         (!isLanLink && instantQueueDelayMs >= 16.0) ||
                         lossPct >= 3.8)
                {
                    congestionSignal = BoBoCongestionSignal.Hold;
                }
                else
                {
                    congestionSignal = BoBoCongestionSignal.Normal;
                }

                bool changed = false;
                if (severeCollapse)
                {
                    if (lastDecreaseTicks == 0 || ElapsedMs(lastDecreaseTicks, now) >= 400.0)
                    {
                        int emergencyFloor = enabled ? 600 : 1500;
                        int next = Math.Max(emergencyFloor, ClampBitrate((int)(currentBitrateKbps * 0.55)));
                        if (!appLimited && measuredRecvKbps >= 600 && smoothedRecvKbps >= 1500.0)
                        {
                            next = Math.Max(emergencyFloor, Math.Min(next, ClampBitrate((int)Math.Round(smoothedRecvKbps * 0.85))));
                        }
                        if (next < currentBitrateKbps)
                        {
                            currentBitrateKbps = next;
                            changed = true;
                        }
                        if (!appLimited && smoothedRecvKbps >= 600.0 && (deliveryGap || !hasSendSample))
                        {
                            bottleneckCeilingKbps = ClampBitrate(Math.Max(1800, currentBitrateKbps));
                            bottleneckHoldUntilTicks = now + (long)(Stopwatch.Frequency * 3.5);
                        }
                        else if (smoothedRecvKbps < 600.0)
                        {
                            bottleneckCeilingKbps = 0;
                            bottleneckHoldUntilTicks = 0;
                        }
                        if (currentBitrateKbps <= 1800 && currentFps > 30)
                        {
                            currentFps = 30;
                            changed = true;
                        }
                        lastDecreaseTicks = now;
                        lastIncreaseTicks = now;
                    }
                }
                else if (receiverBacklogged)
                {
                    double capBase = (smoothedRecvKbps >= 3500.0 || queueDelayMs >= 28.0)
                        ? smoothedRecvKbps
                        : Math.Max(smoothedRecvKbps, currentBitrateKbps * 0.55);
                    int safeTarget = ClampBitrate(Math.Max(1500, (int)Math.Round(capBase * 0.88)));
                    bottleneckCeilingKbps = ClampBitrate(Math.Max(1800, (int)Math.Round(capBase * 0.94)));
                    bottleneckHoldUntilTicks = now + (long)(Stopwatch.Frequency * 3.5);
                    if (lastDecreaseTicks == 0 || ElapsedMs(lastDecreaseTicks, now) >= 200.0)
                    {
                        int next = (smoothedRecvKbps >= 3000.0 && safeTarget < currentBitrateKbps)
                            ? safeTarget
                            : Math.Max(safeTarget, ClampBitrate((int)(currentBitrateKbps * 0.65)));
                        if (next < currentBitrateKbps)
                        {
                            currentBitrateKbps = next;
                            changed = true;
                        }
                        lastDecreaseTicks = now;
                        lastIncreaseTicks = now;
                        consecutiveOveruseTicks = 0;
                        overuseStartTicks = 0;
                    }
                }
                else if (enabled ? (lossPct >= 5.5 || smoothedLossPct >= 5.0 || queueDelayMs >= 95.0) : (lossPct >= 5.5 || smoothedLossPct >= 5.0 || queueDelayMs >= 110.0))
                {
                    if (lastDecreaseTicks == 0 || ElapsedMs(lastDecreaseTicks, now) >= (enabled ? 650.0 : 950.0))
                    {
                        int floorBps = enabled ? 600 : ManualFloorKbps();
                        if (!enabled && currentBitrateKbps <= floorBps + 200 && queueDelayMs >= 75.0)
                        {
                            if (manualFloorStuckSinceTicks == 0) manualFloorStuckSinceTicks = now;
                            else if (ElapsedMs(manualFloorStuckSinceTicks, now) >= 4200.0) floorBps = 1500;
                        }
                        int next = Math.Max(floorBps, ClampBitrate((int)(currentBitrateKbps * (enabled ? 0.65 : 0.80))));
                        if (next < currentBitrateKbps)
                        {
                            currentBitrateKbps = next;
                            changed = true;
                        }
                        if (!appLimited && smoothedRecvKbps >= 600.0 && (deliveryGap || !hasSendSample))
                        {
                            bottleneckCeilingKbps = ClampBitrate(Math.Max(1800, (int)Math.Round(currentBitrateKbps * 1.06)));
                            bottleneckHoldUntilTicks = now + (long)(Stopwatch.Frequency * 3.0);
                        }
                        lastDecreaseTicks = now;
                        lastIncreaseTicks = now;
                    }
                }
                else if (congestionSignal == BoBoCongestionSignal.Overuse)
                {
                    if (lastDecreaseTicks == 0 || ElapsedMs(lastDecreaseTicks, now) >= (enabled ? 800.0 : 950.0))
                    {
                        int floorBps = enabled ? 600 : ManualFloorKbps();
                        if (!enabled && currentBitrateKbps <= floorBps + 200 && queueDelayMs >= 38.0)
                        {
                            if (manualFloorStuckSinceTicks == 0) manualFloorStuckSinceTicks = now;
                            else if (ElapsedMs(manualFloorStuckSinceTicks, now) >= 4200.0) floorBps = 1500;
                        }
                        int next = Math.Max(floorBps, ClampBitrate((int)(currentBitrateKbps * (enabled ? 0.84 : 0.86))));
                        if (next < currentBitrateKbps)
                        {
                            currentBitrateKbps = next;
                            changed = true;
                        }
                        if (!appLimited && smoothedRecvKbps >= 600.0 && (deliveryGap || !hasSendSample))
                        {
                            bottleneckCeilingKbps = ClampBitrate(Math.Max(1800, (int)Math.Round(currentBitrateKbps * 1.06)));
                            bottleneckHoldUntilTicks = now + (long)(Stopwatch.Frequency * 3.0);
                        }
                        lastDecreaseTicks = now;
                        lastIncreaseTicks = now;
                        consecutiveOveruseTicks = 0;
                        overuseStartTicks = 0;
                    }
                }
                else if ((enabled
                              ? (congestionSignal == BoBoCongestionSignal.Normal ||
                                 (congestionSignal == BoBoCongestionSignal.Hold && delayTrendMs <= overuseThresholdMs * 0.5 && smoothedLossPct < 3.5 && queueDelayMs < 24.0))
                              : (congestionSignal != BoBoCongestionSignal.Overuse)) &&
                         smoothedLossPct < (enabled ? 3.5 : 4.5) &&
                         queueDelayMs < (enabled ? 30.0 : 36.0) &&
                         rttJitterMs < (enabled ? 65.0 : 85.0))
                {
                    int probeCeiling = targetBitrateKbps;
                    if (hasSendSample && appLimited && !deliveryGap && congestionSignal == BoBoCongestionSignal.Normal && queueDelayMs < 24.0 && now >= bottleneckHoldUntilTicks)
                    {
                        bottleneckCeilingKbps = 0;
                        probeCeiling = targetBitrateKbps;
                    }
                    else if (bottleneckCeilingKbps > 0 && bottleneckCeilingKbps < targetBitrateKbps)
                    {
                        if (hasSendSample && !appLimited && smoothedRecvKbps > bottleneckCeilingKbps * 1.05 && queueDelayMs < 20.0)
                        {
                            bottleneckCeilingKbps = Math.Min(targetBitrateKbps, ClampBitrate((int)Math.Round(smoothedRecvKbps * 1.08)));
                            probeCeiling = bottleneckCeilingKbps;
                        }
                        else if (now < bottleneckHoldUntilTicks ||
                                 (!appLimited && ((hasSendSample && !deliveryGap) ? (queueDelayMs >= 18.0) : (queueDelayMs >= 8.0 || instantQueueDelayMs >= 10.0))))
                        {
                            probeCeiling = bottleneckCeilingKbps;
                        }
                        else if (smoothedLossPct < 3.5 && ElapsedMs(lastIncreaseTicks, now) >= 1100.0)
                        {
                            int ceilStep = (bottleneckCeilingKbps < 12000)
                                ? Math.Max(900, Math.Min(2000, (int)(bottleneckCeilingKbps * 0.22)))
                                : Math.Max(500, Math.Min(1200, (int)(bottleneckCeilingKbps * 0.05)));
                            bottleneckCeilingKbps = Math.Min(targetBitrateKbps, bottleneckCeilingKbps + ceilStep);
                            if (bottleneckCeilingKbps >= targetBitrateKbps)
                            {
                                bottleneckCeilingKbps = 0;
                                probeCeiling = targetBitrateKbps;
                            }
                            else
                            {
                                probeCeiling = bottleneckCeilingKbps;
                            }
                        }
                        else
                        {
                            probeCeiling = bottleneckCeilingKbps;
                        }
                    }

                    bool cleanFastRamp = bottleneckCeilingKbps == 0
                        && congestionSignal == BoBoCongestionSignal.Normal
                        && smoothedLossPct < 0.8
                        && queueDelayMs < 5.0
                        && instantQueueDelayMs < 6.0
                        && rttJitterMs < 20.0
                        && (measuredRecvKbps < 600 || appLimited || measuredRecvKbps >= currentBitrateKbps * 0.96);
                    int maxBps = (enabled && !isLanLink) ? Math.Min(probeCeiling, cleanFastRamp ? 80000 : 45000) : probeCeiling;
                    double incInterval = (bottleneckCeilingKbps > 0)
                        ? 1100.0
                        : (enabled ? (isLanLink ? 500.0 : (cleanFastRamp ? 450.0 : 1200.0)) : 650.0);
                    if (currentBitrateKbps < maxBps && ElapsedMs(lastIncreaseTicks, now) >= incInterval)
                    {
                        int step = enabled
                            ? (isLanLink
                                ? Math.Max(2500, (int)(currentBitrateKbps * 0.30))
                                : (cleanFastRamp
                                    ? (currentBitrateKbps < 15000
                                        ? Math.Max(2000, (int)(currentBitrateKbps * 0.24))
                                        : Math.Min(1800, Math.Max(1200, (int)(currentBitrateKbps * 0.10))))
                                    : (currentBitrateKbps >= 14000
                                        ? Math.Max(600, Math.Min(1300, (int)(currentBitrateKbps * 0.08)))
                                        : Math.Max(600, (int)(currentBitrateKbps * 0.14)))))
                            : (!isLanLink && bottleneckCeilingKbps > 0
                                ? (currentBitrateKbps < 12000
                                    ? Math.Max(900, Math.Min(2000, (int)(currentBitrateKbps * 0.22)))
                                    : Math.Max(500, Math.Min(1200, (int)(currentBitrateKbps * 0.06))))
                                : Math.Max(2000, (int)(currentBitrateKbps * 0.28)));
                        int next = Math.Min(maxBps, currentBitrateKbps + step);
                        if (next != currentBitrateKbps)
                        {
                            currentBitrateKbps = next;
                            changed = true;
                        }
                        lastIncreaseTicks = now;
                    }
                }

                // Clarity-first WAN FPS scaling: when a real cross-ISP bottleneck caps bitrate low, step FPS down
                // smoothly (60/30Hz) so bits-per-frame stays sharp instead of flooding 90-144Hz into a thin pipe.
                bool realWanBottleneck = !isLanLink && (bottleneckCeilingKbps > 0 || congestionSignal == BoBoCongestionSignal.Overuse);
                if (!isLanLink && realWanBottleneck && currentBitrateKbps < 12000)
                {
                    int clarityCap = ComputeClarityFpsCap(currentBitrateKbps, targetFps);
                    if (currentBitrateKbps <= 1800)
                    {
                        if (lowBitrateSinceTicks == 0) lowBitrateSinceTicks = now;
                        double holdMs = enabled ? 1400.0 : 1800.0;
                        int lowFps = enabled ? 30 : Math.Min(targetFps, 30);
                        if (ElapsedMs(lowBitrateSinceTicks, now) >= holdMs && currentFps > lowFps)
                        {
                            currentFps = lowFps;
                            changed = true;
                        }
                    }
                    else
                    {
                        lowBitrateSinceTicks = 0;
                        if (currentFps > clarityCap)
                        {
                            double clarityHoldMs = (bottleneckCeilingKbps > 0 || enabled) ? 1600.0 : 4200.0;
                            if (fpsStepDownSinceTicks == 0) fpsStepDownSinceTicks = now;
                            else if (ElapsedMs(fpsStepDownSinceTicks, now) >= clarityHoldMs)
                            {
                                currentFps = clarityCap;
                                changed = true;
                            }
                        }
                        else
                        {
                            fpsStepDownSinceTicks = 0;
                            if (currentFps < clarityCap && congestionSignal != BoBoCongestionSignal.Overuse &&
                                smoothedLossPct < 3.5 && queueDelayMs < 28.0 && rttJitterMs < 65.0)
                            {
                                currentFps = clarityCap;
                                changed = true;
                            }
                        }
                    }
                }
                else if (enabled)
                {
                    fpsStepDownSinceTicks = 0;
                    int maxFps = (isLanLink || targetFps > 90 || (currentBitrateKbps >= 14000 && smoothedRttMs > 0.0 && smoothedRttMs <= 85.0))
                        ? targetFps
                        : Math.Min(targetFps, 90);
                    if (currentBitrateKbps <= 1800)
                    {
                        if (lowBitrateSinceTicks == 0) lowBitrateSinceTicks = now;
                        else if (ElapsedMs(lowBitrateSinceTicks, now) >= 1800.0 && currentFps > 30)
                        {
                            currentFps = 30;
                            changed = true;
                        }
                    }
                    else
                    {
                        lowBitrateSinceTicks = 0;
                        if (currentBitrateKbps >= 3200 && currentFps < maxFps && congestionSignal != BoBoCongestionSignal.Overuse &&
                            smoothedLossPct < 3.5 && queueDelayMs < 26.0 && rttJitterMs < 65.0)
                        {
                            currentFps = maxFps;
                            changed = true;
                        }
                    }
                }
                else
                {
                    fpsStepDownSinceTicks = 0;
                    if (currentBitrateKbps <= 1800 && targetBitrateKbps > 2500)
                    {
                        if (lowBitrateSinceTicks == 0) lowBitrateSinceTicks = now;
                        else if (ElapsedMs(lowBitrateSinceTicks, now) >= 2500.0 && currentFps > Math.Min(targetFps, 45))
                        {
                            currentFps = Math.Min(targetFps, 45);
                            changed = true;
                        }
                    }
                    else
                    {
                        lowBitrateSinceTicks = 0;
                        if (currentBitrateKbps >= 2200 && !severeCollapse && currentFps != targetFps)
                        {
                            currentFps = targetFps;
                            changed = true;
                        }
                    }
                }

                newBitrateKbps = currentBitrateKbps;
                newFps = currentFps;
                return changed;
            }
        }

        private int ManualFloorKbps()
        {
            if (bottleneckCeilingKbps > 0 || smoothedRecvKbps >= 600.0)
            {
                return Math.Min(targetBitrateKbps, 2000);
            }
            return Math.Min(targetBitrateKbps, Math.Max(2500, (int)((long)targetBitrateKbps * 35L / 100L)));
        }

        private static int ComputeClarityFpsCap(int kbps, int tgtFps)
        {
            if (kbps >= 14000) return tgtFps;
            if (kbps >= 7500) return Math.Min(tgtFps, 90);
            if (kbps >= 4000) return Math.Min(tgtFps, 60);
            return Math.Min(tgtFps, 30);
        }

        internal const int MaxSupportedBitrateKbps = 200000;

        private static int ClampBitrate(int kbps)
        {
            if (kbps < 600) return 600;
            if (kbps > MaxSupportedBitrateKbps) return MaxSupportedBitrateKbps;
            return kbps;
        }

        private static int ClampFps(int fps)
        {
            if (fps < 15) return 15;
            if (fps > 240) return 240;
            return fps;
        }

        private static double ElapsedMs(long fromTicks, long toTicks)
        {
            return (toTicks - fromTicks) * 1000.0 / Stopwatch.Frequency;
        }

        private static double Median3(double a, double b, double c)
        {
            if (a > b)
            {
                if (b > c) return b;
                return a > c ? c : a;
            }
            if (a > c) return a;
            return b > c ? c : b;
        }
    }

    /// <summary>
    /// UDP 输入打包与可靠去重工具（零 HoL 鼠标移动 + 最近 3 条离散键鼠事件冗余附带）：
    /// 即使校园网出现 10% 随机丢包，鼠标移动零卡顿，点击/按键也绝不丢失不重放。
    /// </summary>
    internal sealed class BoBoUdpInputCodec
    {
        private readonly object txGate = new object();
        private uint nextDiscreteSeq;
        private readonly List<KeyValuePair<uint, BoBoInputPacket>> recentDiscrete = new List<KeyValuePair<uint, BoBoInputPacket>>(8);

        private readonly object rxGate = new object();
        private uint maxAppliedDiscreteSeq;
        private ulong appliedDiscreteMask;
        private bool hasAppliedDiscrete;

        internal byte[] BuildPacket(bool hasAbs, BoBoInputPacket absPkt, bool hasRel, short relDx, short relDy, BoBoInputPacket? newDiscrete)
        {
            lock (txGate)
            {
                if (newDiscrete.HasValue)
                {
                    uint seq = ++nextDiscreteSeq;
                    recentDiscrete.Add(new KeyValuePair<uint, BoBoInputPacket>(seq, newDiscrete.Value));
                    if (recentDiscrete.Count > 6) recentDiscrete.RemoveAt(0);
                }

                int dCount = recentDiscrete.Count;
                byte flags = (byte)((hasAbs ? 1 : 0) | (hasRel ? 2 : 0) | ((hasAbs && (absPkt.Flags & 1) != 0) ? 4 : 0));
                int len = 2 + (hasAbs ? 4 : 0) + (hasRel ? 4 : 0) + (dCount * 10);
                byte[] buf = new byte[len];
                int pos = 0;
                buf[pos++] = flags;
                buf[pos++] = (byte)dCount;
                if (hasAbs)
                {
                    BoBoUdpCrypto.WriteInt16LE(buf, pos, absPkt.A); pos += 2;
                    BoBoUdpCrypto.WriteInt16LE(buf, pos, absPkt.B); pos += 2;
                }
                if (hasRel)
                {
                    BoBoUdpCrypto.WriteInt16LE(buf, pos, relDx); pos += 2;
                    BoBoUdpCrypto.WriteInt16LE(buf, pos, relDy); pos += 2;
                }
                for (int i = 0; i < dCount; i++)
                {
                    BoBoUdpCrypto.WriteUInt32LE(buf, pos, recentDiscrete[i].Key); pos += 4;
                    BoBoInputPacket p = recentDiscrete[i].Value;
                    buf[pos++] = p.Kind;
                    buf[pos++] = p.Flags;
                    BoBoUdpCrypto.WriteInt16LE(buf, pos, p.A); pos += 2;
                    BoBoUdpCrypto.WriteInt16LE(buf, pos, p.B); pos += 2;
                }
                return buf;
            }
        }

        internal List<BoBoInputPacket> ParseAndDeduplicate(byte[] payload)
        {
            var result = new List<BoBoInputPacket>(4);
            if (payload == null || payload.Length < 2) return result;
            byte flags = payload[0];
            int dCount = payload[1];
            int pos = 2;

            if ((flags & 1) != 0)
            {
                if (pos + 4 > payload.Length) return result;
                short ax = BoBoUdpCrypto.ReadInt16LE(payload, pos); pos += 2;
                short ay = BoBoUdpCrypto.ReadInt16LE(payload, pos); pos += 2;
                byte absFlags = (byte)((flags & 4) != 0 ? 1 : 0);
                result.Add(new BoBoInputPacket { Kind = 1, Flags = absFlags, A = ax, B = ay });
            }
            if ((flags & 2) != 0)
            {
                if (pos + 4 > payload.Length) return result;
                short dx = BoBoUdpCrypto.ReadInt16LE(payload, pos); pos += 2;
                short dy = BoBoUdpCrypto.ReadInt16LE(payload, pos); pos += 2;
                if (dx != 0 || dy != 0)
                {
                    result.Add(new BoBoInputPacket { Kind = 2, Flags = 0, A = dx, B = dy });
                }
            }

            if (dCount > 0)
            {
                lock (rxGate)
                {
                    for (int i = 0; i < dCount && pos + 10 <= payload.Length; i++)
                    {
                        uint seq = BoBoUdpCrypto.ReadUInt32LE(payload, pos); pos += 4;
                        var p = new BoBoInputPacket
                        {
                            Kind = payload[pos++],
                            Flags = payload[pos++],
                            A = BoBoUdpCrypto.ReadInt16LE(payload, pos),
                            B = BoBoUdpCrypto.ReadInt16LE(payload, pos + 2)
                        };
                        pos += 4;

                        if (MarkDiscreteSeqIfNewLocked(seq))
                        {
                            result.Add(p);
                        }
                    }
                }
            }
            return result;
        }

        private bool MarkDiscreteSeqIfNewLocked(uint seq)
        {
            if (!hasAppliedDiscrete)
            {
                hasAppliedDiscrete = true;
                maxAppliedDiscreteSeq = seq;
                appliedDiscreteMask = 1UL;
                return true;
            }
            int delta = unchecked((int)(seq - maxAppliedDiscreteSeq));
            if (delta == 0) return false;
            if (delta < 0)
            {
                int back = -delta;
                if (back >= 64) return false;
                ulong bit = 1UL << back;
                if ((appliedDiscreteMask & bit) != 0) return false;
                appliedDiscreteMask |= bit;
                return true;
            }
            if (delta >= 64) appliedDiscreteMask = 1UL;
            else appliedDiscreteMask = (appliedDiscreteMask << delta) | 1UL;
            maxAppliedDiscreteSeq = seq;
            return true;
        }
    }

    internal static class BoBoUdpSocketUtil
    {
        internal static void ConfigureLowLatencySocket(Socket sock, int sendBufBytes, int recvBufBytes)
        {
            int actualSend, actualRecv;
            ConfigureLowLatencySocket(sock, sendBufBytes, recvBufBytes, out actualSend, out actualRecv);
        }

        internal static void ConfigureLowLatencySocket(
            Socket sock,
            int sendBufBytes,
            int recvBufBytes,
            out int actualSendBytes,
            out int actualRecvBytes)
        {
            actualSendBytes = 0;
            actualRecvBytes = 0;
            if (sock == null) return;
            TrySetSocketBuffer(sock, true, sendBufBytes);
            TrySetSocketBuffer(sock, false, recvBufBytes);
            try { actualSendBytes = sock.SendBufferSize; } catch { }
            try { actualRecvBytes = sock.ReceiveBufferSize; } catch { }
            try { sock.SendTimeout = 50; } catch { }
            try
            {
                // Disable Windows SIO_UDP_CONNRESET (prevents ICMP Port Unreachable from killing shared UdpClient!)
                const int SIO_UDP_CONNRESET = -1744830452;
                sock.IOControl((IOControlCode)SIO_UDP_CONNRESET, new byte[] { 0 }, null);
            }
            catch { }
            try
            {
                // DSCP AF41 / WMM Video priority on Wi-Fi routers (best effort)
                if (sock.AddressFamily == AddressFamily.InterNetwork)
                    sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.TypeOfService, 0x88);
            }
            catch { }
        }

        internal static void TrySetTcpDscp(Socket sock)
        {
            if (sock == null) return;
            try
            {
                if (sock.AddressFamily == AddressFamily.InterNetwork)
                    sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.TypeOfService, 0x88);
            }
            catch { }
        }

        private static void TrySetSocketBuffer(Socket sock, bool isSend, int desiredBytes)
        {
            try
            {
                if (isSend) sock.SendBufferSize = desiredBytes;
                else sock.ReceiveBufferSize = desiredBytes;
            }
            catch
            {
                if (desiredBytes > 4 * 1024 * 1024)
                {
                    try
                    {
                        if (isSend) sock.SendBufferSize = 4 * 1024 * 1024;
                        else sock.ReceiveBufferSize = 4 * 1024 * 1024;
                    }
                    catch { }
                }
            }
        }
    }

    internal enum BoBoUdpPathDecisionKind
    {
        KeepCurrent = 0,
        SwitchCandidate = 1,
        FallbackToTcp = 2
    }

    internal struct BoBoUdpPathDecision
    {
        internal BoBoUdpPathDecisionKind Kind;
        internal uint TargetProbeId;
        internal string Reason;
    }

    /// <summary>
    /// 基于实测延迟、抖动、丢包与真实视频收帧表现的 UDP 选路与劣化回退评估器：
    /// - 杜绝高优先级线路单包盲目抢占更稳定的低延迟线路（如拥塞公网 IPv6 抢占流畅系统 Tailscale）；
    /// - 支持双向质量切路（既可升优至更佳直连，也可在当前直连劣化时切回健康 Tailscale/中转）；
    /// - 在“仍断续收包但持续高丢包/高抖动/残帧停滞”场景下主动切换备选路或优雅回退可靠 TCP+TLS。
    /// </summary>
    internal sealed class BoBoUdpPathQualitySelector
    {
        private const int ProbeWindowSize = 12;
        private const int MinSwitchSamples = 3;
        private const double MinDwellSec = 4.0;
        private const double DemotionCooldownSec = 15.0;
        private const double HealthySwitchMarginMs = 24.0;
        private const double DegradedSwitchMarginMs = 10.0;
        private const int DegradedFallbackTicksThreshold = 18; // ~3.6s at 200ms ticks

        private struct ProbeSlot
        {
            internal uint SendStampMs;
            internal long SentTicks;
            internal bool Acked;
            internal bool Used;
        }

        private sealed class CandidateMetrics
        {
            internal uint ProbeId;
            internal string Kind = "";
            internal int Rank;
            internal readonly ProbeSlot[] Window = new ProbeSlot[ProbeWindowSize];
            internal int WindowCursor;
            internal double SmoothedRttMs;
            internal double PrevRttMs;
            internal double JitterMs;
            internal int AckSamples;
            internal long LastAckTicks;
            internal long DemotedUntilTicks;
            internal int DemotionCount;
            internal int ConsecutiveWinTicks;
        }

        internal static double ComputeEscalatedDemotionCooldownSec(int failureCount)
        {
            if (failureCount <= 1) return DemotionCooldownSec;
            if (failureCount == 2) return 45.0;
            if (failureCount == 3) return 120.0;
            return 300.0;
        }

        private void DemoteCandidateLocked(uint probeId, long nowTicks)
        {
            if (probeId == 0) return;
            CandidateMetrics m;
            if (candidates.TryGetValue(probeId, out m))
            {
                m.DemotionCount = Math.Min(6, m.DemotionCount + 1);
                double cooldownSec = ComputeEscalatedDemotionCooldownSec(m.DemotionCount);
                m.DemotedUntilTicks = nowTicks + (long)(Stopwatch.Frequency * cooldownSec);
                m.ConsecutiveWinTicks = 0;
            }
        }

        private readonly object gate = new object();
        private readonly Dictionary<uint, CandidateMetrics> candidates = new Dictionary<uint, CandidateMetrics>();
        private uint activeProbeId;
        private string activeKind = "";
        private int activeRank;
        private long switchedAtTicks;
        private long lastVideoFramesSnapshot;
        private int lastDroppedFramesSnapshot;
        private int degradedStreakTicks;
        private int stallStreakTicks;

        internal void Reset()
        {
            lock (gate)
            {
                candidates.Clear();
                activeProbeId = 0;
                activeKind = "";
                activeRank = 0;
                switchedAtTicks = 0;
                lastVideoFramesSnapshot = 0;
                lastDroppedFramesSnapshot = 0;
                degradedStreakTicks = 0;
                stallStreakTicks = 0;
            }
        }

        internal static double ComputePathScore(
            string kind,
            double rttMs,
            double jitterMs,
            double lossPct,
            double frameDropRatioPct)
        {
            double tieBonus = 0.0;
            if (string.Equals(kind, BoBoUdpCandidate.KindLan, StringComparison.OrdinalIgnoreCase))
                tieBonus = -14.0;
            else if (string.Equals(kind, BoBoUdpCandidate.KindDirectIPv6, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(kind, BoBoUdpCandidate.KindDirectIPv4, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(kind, BoBoUdpCandidate.KindStunSrflx, StringComparison.OrdinalIgnoreCase))
                tieBonus = -6.0;
            else if (string.Equals(kind, BoBoUdpCandidate.KindTailscale, StringComparison.OrdinalIgnoreCase))
                tieBonus = -4.0;

            double safeRtt = Math.Max(0.5, rttMs);
            double safeJit = Math.Max(0.0, jitterMs);
            double safeLoss = Math.Max(0.0, Math.Min(100.0, lossPct));
            double safeDrop = Math.Max(0.0, Math.Min(100.0, frameDropRatioPct));
            return safeRtt + safeJit * 2.0 + safeLoss * 24.0 + safeDrop * 35.0 + tieBonus;
        }

        internal void RegisterCandidate(uint probeId, string kind, int rank)
        {
            if (probeId == 0) return;
            lock (gate)
            {
                CandidateMetrics m;
                if (!candidates.TryGetValue(probeId, out m))
                {
                    m = new CandidateMetrics { ProbeId = probeId, Kind = kind ?? "", Rank = rank };
                    candidates[probeId] = m;
                }
                else
                {
                    m.Kind = kind ?? m.Kind;
                    m.Rank = rank;
                }
            }
        }

        internal void RecordProbeSent(uint probeId, string kind, int rank, uint sendStampMs, long nowTicks)
        {
            if (probeId == 0) return;
            lock (gate)
            {
                CandidateMetrics m;
                if (!candidates.TryGetValue(probeId, out m))
                {
                    m = new CandidateMetrics { ProbeId = probeId, Kind = kind ?? "", Rank = rank };
                    candidates[probeId] = m;
                }
                int idx = m.WindowCursor % ProbeWindowSize;
                m.WindowCursor++;
                m.Window[idx] = new ProbeSlot
                {
                    SendStampMs = sendStampMs,
                    SentTicks = nowTicks,
                    Acked = false,
                    Used = true
                };
            }
        }

        internal void RecordProbeAck(uint probeId, string kind, int rank, uint echoStampMs, double measuredRttMs, long nowTicks)
        {
            if (probeId == 0) return;
            double clampedRtt = (measuredRttMs > 0.1 && measuredRttMs < 8000.0) ? measuredRttMs : 0.0;
            lock (gate)
            {
                CandidateMetrics m;
                if (!candidates.TryGetValue(probeId, out m))
                {
                    m = new CandidateMetrics { ProbeId = probeId, Kind = kind ?? "", Rank = rank };
                    candidates[probeId] = m;
                }
                for (int i = 0; i < ProbeWindowSize; i++)
                {
                    if (m.Window[i].Used && !m.Window[i].Acked && m.Window[i].SendStampMs == echoStampMs)
                    {
                        m.Window[i].Acked = true;
                        break;
                    }
                }
                if (clampedRtt > 0.0)
                {
                    if (m.AckSamples == 0 || m.SmoothedRttMs <= 0.1)
                    {
                        m.SmoothedRttMs = clampedRtt;
                        m.PrevRttMs = clampedRtt;
                    }
                    else
                    {
                        double delta = Math.Abs(clampedRtt - m.PrevRttMs);
                        m.JitterMs = m.JitterMs * 0.75 + Math.Min(120.0, delta) * 0.25;
                        m.SmoothedRttMs = m.SmoothedRttMs * 0.70 + clampedRtt * 0.30;
                        m.PrevRttMs = clampedRtt;
                    }
                }
                m.AckSamples++;
                m.LastAckTicks = nowTicks;
            }
        }

        internal void SetActivePath(uint probeId, string kind, int rank, long nowTicks, long currentVideoFrames, int currentDroppedFrames)
        {
            lock (gate)
            {
                activeProbeId = probeId;
                activeKind = kind ?? "";
                activeRank = rank;
                switchedAtTicks = nowTicks;
                lastVideoFramesSnapshot = currentVideoFrames;
                lastDroppedFramesSnapshot = currentDroppedFrames;
                degradedStreakTicks = 0;
                stallStreakTicks = 0;
                foreach (CandidateMetrics c in candidates.Values) c.ConsecutiveWinTicks = 0;
            }
        }

        internal void DemotePath(uint probeId, long nowTicks)
        {
            if (probeId == 0) return;
            lock (gate)
            {
                DemoteCandidateLocked(probeId, nowTicks);
            }
        }

        internal bool IsCandidateDemoted(uint probeId, long nowTicks)
        {
            if (probeId == 0) return false;
            lock (gate)
            {
                CandidateMetrics m;
                return candidates.TryGetValue(probeId, out m) && nowTicks < m.DemotedUntilTicks;
            }
        }

        internal BoBoUdpPathDecision EvaluateActivePath(
            double activeRttMs,
            double activeJitterMs,
            double activeLossPct,
            long totalVideoFramesDelivered,
            int totalDroppedIncompleteFrames,
            long nowTicks)
        {
            var decision = new BoBoUdpPathDecision { Kind = BoBoUdpPathDecisionKind.KeepCurrent };
            lock (gate)
            {
                if (activeProbeId == 0) return decision;

                long deltaFrames = Math.Max(0L, totalVideoFramesDelivered - lastVideoFramesSnapshot);
                int deltaDropped = Math.Max(0, totalDroppedIncompleteFrames - lastDroppedFramesSnapshot);
                lastVideoFramesSnapshot = totalVideoFramesDelivered;
                lastDroppedFramesSnapshot = totalDroppedIncompleteFrames;

                double dropRatioPct = (deltaFrames + deltaDropped) > 0
                    ? (deltaDropped * 100.0 / (deltaFrames + deltaDropped))
                    : 0.0;

                // Severe active degradation: chronic high loss/jitter OR frame reassembly stall (shards arriving, 0 complete frames)
                bool tickHighLossDegraded = activeLossPct >= 14.0 && (activeJitterMs >= 60.0 || deltaDropped > 0);
                bool tickJitterRttDegraded = activeRttMs >= 320.0 && activeJitterMs >= 120.0 && activeLossPct >= 8.0;
                bool tickFrameStall = deltaDropped > 0 && deltaFrames == 0;
                bool tickModerateDegraded = activeLossPct >= 5.5 || activeJitterMs >= 55.0 || dropRatioPct >= 15.0;

                if (tickHighLossDegraded || tickJitterRttDegraded)
                    degradedStreakTicks = Math.Min(40, degradedStreakTicks + 1);
                else if (degradedStreakTicks > 0)
                    degradedStreakTicks = Math.Max(0, degradedStreakTicks - 2);

                if (tickFrameStall)
                    stallStreakTicks = Math.Min(40, stallStreakTicks + 2);
                else if (deltaFrames > 0)
                    stallStreakTicks = 0;
                else if (stallStreakTicks > 0 && activeLossPct < 5.0)
                    stallStreakTicks = Math.Max(0, stallStreakTicks - 1);

                bool activeBadNow = tickModerateDegraded || degradedStreakTicks >= 4 || stallStreakTicks >= 4;
                bool severeFallbackDue = degradedStreakTicks >= DegradedFallbackTicksThreshold || stallStreakTicks >= 16;

                double effActiveRtt = activeRttMs > 0.1 ? activeRttMs : 60.0;
                CandidateMetrics activeCand;
                if (activeRttMs <= 0.1 && candidates.TryGetValue(activeProbeId, out activeCand) && activeCand.SmoothedRttMs > 0.1)
                    effActiveRtt = activeCand.SmoothedRttMs;

                double activeScore = ComputePathScore(activeKind, effActiveRtt, activeJitterMs, activeLossPct, dropRatioPct);
                double dwellSec = switchedAtTicks == 0 ? 10.0 : ((nowTicks - switchedAtTicks) / (double)Stopwatch.Frequency);
                if (dwellSec >= 15.0 && deltaFrames > 0 && !activeBadNow && activeLossPct < 3.0 && activeJitterMs < 35.0)
                {
                    CandidateMetrics healthyActive;
                    if (candidates.TryGetValue(activeProbeId, out healthyActive) && healthyActive.DemotionCount > 0)
                        healthyActive.DemotionCount = 0;
                }

                uint bestId = 0;
                double bestScore = double.MaxValue;
                CandidateMetrics bestCand = null;

                foreach (CandidateMetrics cand in candidates.Values)
                {
                    if (cand.ProbeId == activeProbeId) continue;
                    if (nowTicks < cand.DemotedUntilTicks) { cand.ConsecutiveWinTicks = 0; continue; }
                    if (cand.AckSamples < MinSwitchSamples || cand.LastAckTicks == 0) { cand.ConsecutiveWinTicks = 0; continue; }
                    double ackAgeSec = (nowTicks - cand.LastAckTicks) / (double)Stopwatch.Frequency;
                    if (ackAgeSec > 2.5) { cand.ConsecutiveWinTicks = 0; continue; }

                    double probeLossPct = ComputeProbeLossLocked(cand, nowTicks);
                    if (probeLossPct > 8.0) { cand.ConsecutiveWinTicks = 0; continue; }

                    double candRtt = cand.SmoothedRttMs > 0.1 ? cand.SmoothedRttMs : 50.0;
                    double candScore = ComputePathScore(cand.Kind, candRtt, cand.JitterMs, probeLossPct, 0.0);
                    double reqMargin = activeBadNow ? DegradedSwitchMarginMs : HealthySwitchMarginMs;

                    if (candScore + reqMargin <= activeScore)
                    {
                        cand.ConsecutiveWinTicks = Math.Min(10, cand.ConsecutiveWinTicks + 1);
                        if (candScore < bestScore)
                        {
                            bestScore = candScore;
                            bestId = cand.ProbeId;
                            bestCand = cand;
                        }
                    }
                    else
                    {
                        cand.ConsecutiveWinTicks = 0;
                    }
                }

                if (bestCand != null && bestId != 0)
                {
                    int neededWins = activeBadNow ? 1 : 2;
                    bool dwellReady = activeBadNow ? (dwellSec >= 1.5) : (dwellSec >= MinDwellSec);
                    if (bestCand.ConsecutiveWinTicks >= neededWins && dwellReady)
                    {
                        if (activeBadNow)
                        {
                            DemoteCandidateLocked(activeProbeId, nowTicks);
                        }
                        decision.Kind = BoBoUdpPathDecisionKind.SwitchCandidate;
                        decision.TargetProbeId = bestId;
                        decision.Reason = activeBadNow
                            ? "active-path-degraded-switch"
                            : "sustained-better-quality-switch";
                        return decision;
                    }
                }

                if (severeFallbackDue)
                {
                    bool wasStall = stallStreakTicks >= 16;
                    DemoteCandidateLocked(activeProbeId, nowTicks);
                    degradedStreakTicks = 0;
                    stallStreakTicks = 0;
                    decision.Kind = BoBoUdpPathDecisionKind.FallbackToTcp;
                    decision.Reason = wasStall
                        ? "udp-frame-stall-fallback"
                        : "udp-sustained-jitter-loss-fallback";
                    return decision;
                }
            }
            return decision;
        }

        private static double ComputeProbeLossLocked(CandidateMetrics m, long nowTicks)
        {
            double matureMs = Math.Max(450.0, m.SmoothedRttMs * 2.5);
            int evaluated = 0;
            int lost = 0;
            for (int i = 0; i < ProbeWindowSize; i++)
            {
                if (!m.Window[i].Used) continue;
                if (m.Window[i].Acked)
                {
                    evaluated++;
                }
                else
                {
                    double ageMs = (nowTicks - m.Window[i].SentTicks) * 1000.0 / Stopwatch.Frequency;
                    if (ageMs >= matureMs)
                    {
                        evaluated++;
                        lost++;
                    }
                }
            }
            return evaluated >= 3 ? (lost * 100.0 / evaluated) : 0.0;
        }
    }

    /// <summary>
    /// RFC 2198 风格单帧 RED 音频打包与接收去重恢复器（仅在双端协商 udpAudioRed 后启用，保持旧端与移动端完全兼容）。
    /// 每包携带 [seq + 当前音频帧 + 可选上一帧冗余]，单次随机丢包或乱序均可零卡顿恢复且总包长严格 ≤1160B 防止分片。
    /// </summary>
    internal sealed class BoBoUdpAudioRedReceiver
    {
        internal const int MaxRedPayloadBytes = 1160;
        internal const byte FlagIsAac = 0x01;
        internal const byte FlagHasPrev = 0x02;

        private bool initialized;
        private uint lastDeliveredSeq;
        private int recoveredFrames;
        private int duplicateDroppedFrames;

        internal int RecoveredFrames { get { return recoveredFrames; } }
        internal int DuplicateDroppedFrames { get { return duplicateDroppedFrames; } }

        internal void Reset()
        {
            initialized = false;
            lastDeliveredSeq = 0;
            recoveredFrames = 0;
            duplicateDroppedFrames = 0;
        }

        internal static byte[] BuildRedPayload(
            uint seq,
            bool isAac,
            int sampleRate,
            int channels,
            int sampleCount,
            byte[] curData,
            bool includePrev,
            int prevSampleCount,
            byte[] prevData)
        {
            if (curData == null || curData.Length == 0 || curData.Length > 65535) return null;
            bool attachPrev = includePrev &&
                prevData != null &&
                prevData.Length > 0 &&
                prevData.Length <= 65535 &&
                (18 + curData.Length + prevData.Length) <= MaxRedPayloadBytes;

            int totalLen = attachPrev ? (18 + curData.Length + prevData.Length) : (14 + curData.Length);
            byte[] buf = new byte[totalLen];
            BoBoUdpCrypto.WriteUInt32LE(buf, 0, seq);
            buf[4] = (byte)((isAac ? FlagIsAac : 0) | (attachPrev ? FlagHasPrev : 0));
            BoBoUdpCrypto.WriteUInt32LE(buf, 5, unchecked((uint)sampleRate));
            buf[9] = (byte)(channels & 0xFF);
            buf[10] = (byte)(sampleCount & 0xFF);
            buf[11] = (byte)((sampleCount >> 8) & 0xFF);
            buf[12] = (byte)(curData.Length & 0xFF);
            buf[13] = (byte)((curData.Length >> 8) & 0xFF);
            Buffer.BlockCopy(curData, 0, buf, 14, curData.Length);

            if (attachPrev)
            {
                int off = 14 + curData.Length;
                buf[off] = (byte)(prevSampleCount & 0xFF);
                buf[off + 1] = (byte)((prevSampleCount >> 8) & 0xFF);
                buf[off + 2] = (byte)(prevData.Length & 0xFF);
                buf[off + 3] = (byte)((prevData.Length >> 8) & 0xFF);
                Buffer.BlockCopy(prevData, 0, buf, off + 4, prevData.Length);
            }
            return buf;
        }

        internal int ProcessPacket(byte[] plain, Action<byte[], int, int, int, int> onAudioFrame)
        {
            if (plain == null || plain.Length < 15) return 0;
            uint seq = BoBoUdpCrypto.ReadUInt32LE(plain, 0);
            byte flags = plain[4];
            int sr = unchecked((int)BoBoUdpCrypto.ReadUInt32LE(plain, 5));
            int ch = plain[9];
            int curSamples = plain[10] | (plain[11] << 8);
            int curLen = plain[12] | (plain[13] << 8);
            if (curLen <= 0 || 14 + curLen > plain.Length) return 0;

            int codecId = (flags & FlagIsAac) != 0 ? BoBoCoreInterop.AudioCodecAac : BoBoCoreInterop.AudioCodecAdpcm;
            byte[] curData = new byte[curLen];
            Buffer.BlockCopy(plain, 14, curData, 0, curLen);

            bool hasPrev = false;
            int prevSamples = 0;
            byte[] prevData = null;
            if ((flags & FlagHasPrev) != 0)
            {
                int prevOff = 14 + curLen;
                if (prevOff + 4 <= plain.Length)
                {
                    prevSamples = plain[prevOff] | (plain[prevOff + 1] << 8);
                    int prevLen = plain[prevOff + 2] | (plain[prevOff + 3] << 8);
                    if (prevLen > 0 && prevOff + 4 + prevLen <= plain.Length)
                    {
                        prevData = new byte[prevLen];
                        Buffer.BlockCopy(plain, prevOff + 4, prevData, 0, prevLen);
                        hasPrev = true;
                    }
                }
            }

            if (!initialized)
            {
                initialized = true;
                lastDeliveredSeq = seq;
                if (onAudioFrame != null) onAudioFrame(curData, sr, ch, curSamples, codecId);
                return 1;
            }

            int diff = unchecked((int)(seq - lastDeliveredSeq));
            if (diff <= 0)
            {
                duplicateDroppedFrames++;
                return 0;
            }

            int delivered = 0;
            if (diff >= 2 && hasPrev && prevData != null)
            {
                recoveredFrames++;
                if (onAudioFrame != null) onAudioFrame(prevData, sr, ch, prevSamples, codecId);
                delivered++;
            }
            lastDeliveredSeq = seq;
            if (onAudioFrame != null) onAudioFrame(curData, sr, ch, curSamples, codecId);
            delivered++;
            return delivered;
        }
    }
}
