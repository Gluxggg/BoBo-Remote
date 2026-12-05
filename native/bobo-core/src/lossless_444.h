#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#include <algorithm>
#include <cstdint>
#include <cstring>
#include <vector>

namespace bobo {

// BoBo V8 True RGB 4:4:4 Bit-Exact Lossless Dirty-Tile Codec ("B444")
// Uses 64x64 tile diffing + BGR24 left-pixel sub-prediction + Windows built-in Cabinet.dll XPRESS_HUFF
// Zero external dependencies, works on 100% of Windows GPUs (AMD/NVIDIA/Intel/WARP).
class Lossless444CabinetApi {
public:
    static constexpr DWORD kAlgXpressHuff = 3; // COMPRESS_ALGORITHM_XPRESS_HUFF

    using FnCreateCompressor = BOOL(WINAPI*)(DWORD, void*, void**);
    using FnCompress = BOOL(WINAPI*)(void*, const void*, SIZE_T, void*, SIZE_T, PSIZE_T);
    using FnCloseCompressor = BOOL(WINAPI*)(void*);
    using FnCreateDecompressor = BOOL(WINAPI*)(DWORD, void*, void**);
    using FnDecompress = BOOL(WINAPI*)(void*, const void*, SIZE_T, void*, SIZE_T, PSIZE_T);
    using FnCloseDecompressor = BOOL(WINAPI*)(void*);

    static const Lossless444CabinetApi& Instance() {
        static Lossless444CabinetApi api;
        return api;
    }

    bool Ready() const { return ready_; }

    bool CompressXpressHuff(const uint8_t* src, size_t srcLen, std::vector<uint8_t>& outDst) const {
        if (!ready_ || !src || srcLen == 0) return false;
        void* h = nullptr;
        if (!createComp_(kAlgXpressHuff, nullptr, &h) || !h) return false;
        SIZE_T needed = 0;
        BOOL okQuery = comp_(h, src, srcLen, nullptr, 0, &needed);
        if (!okQuery && GetLastError() != ERROR_INSUFFICIENT_BUFFER) {
            closeComp_(h);
            return false;
        }
        if (needed == 0 || needed > srcLen + 65536u) {
            closeComp_(h);
            return false;
        }
        outDst.resize(needed);
        SIZE_T written = 0;
        BOOL ok = comp_(h, src, srcLen, outDst.data(), outDst.size(), &written);
        closeComp_(h);
        if (!ok || written == 0) {
            outDst.clear();
            return false;
        }
        outDst.resize(written);
        return true;
    }

    bool DecompressXpressHuff(const uint8_t* src, size_t srcLen, uint8_t* dst, size_t expectedLen) const {
        if (!ready_ || !src || srcLen == 0 || !dst || expectedLen == 0) return false;
        void* h = nullptr;
        if (!createDecomp_(kAlgXpressHuff, nullptr, &h) || !h) return false;
        SIZE_T written = 0;
        BOOL ok = decomp_(h, src, srcLen, dst, expectedLen, &written);
        closeDecomp_(h);
        return ok != FALSE && written == expectedLen;
    }

private:
    Lossless444CabinetApi() {
        mod_ = LoadLibraryExW(L"Cabinet.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!mod_) mod_ = LoadLibraryW(L"Cabinet.dll");
        if (!mod_) return;
        createComp_ = reinterpret_cast<FnCreateCompressor>(GetProcAddress(mod_, "CreateCompressor"));
        comp_ = reinterpret_cast<FnCompress>(GetProcAddress(mod_, "Compress"));
        closeComp_ = reinterpret_cast<FnCloseCompressor>(GetProcAddress(mod_, "CloseCompressor"));
        createDecomp_ = reinterpret_cast<FnCreateDecompressor>(GetProcAddress(mod_, "CreateDecompressor"));
        decomp_ = reinterpret_cast<FnDecompress>(GetProcAddress(mod_, "Decompress"));
        closeDecomp_ = reinterpret_cast<FnCloseDecompressor>(GetProcAddress(mod_, "CloseDecompressor"));
        ready_ = createComp_ && comp_ && closeComp_ && createDecomp_ && decomp_ && closeDecomp_;
    }

    HMODULE mod_ = nullptr;
    bool ready_ = false;
    FnCreateCompressor createComp_ = nullptr;
    FnCompress comp_ = nullptr;
    FnCloseCompressor closeComp_ = nullptr;
    FnCreateDecompressor createDecomp_ = nullptr;
    FnDecompress decomp_ = nullptr;
    FnCloseDecompressor closeDecomp_ = nullptr;
};

class Lossless444Encoder {
public:
    static constexpr uint16_t kTileSize = 64u;
    static constexpr uint16_t kFlagFullFrame = 0x0001u;
    static constexpr uint16_t kFlagXpressHuff = 0x0002u;
    static constexpr size_t kHeaderSize = 18u;

    void Reset() {
        prevW_ = 0;
        prevH_ = 0;
        prevBgra_.clear();
    }

    bool Encode(const uint8_t* bgra, uint32_t w, uint32_t h, uint32_t stride,
                bool forceFull, std::vector<uint8_t>& outPacket,
                bool& outIsFull, uint32_t& outDirtyTiles) {
        outPacket.clear();
        outIsFull = false;
        outDirtyTiles = 0;
        if (!bgra || w < 16u || h < 16u || w > 7680u || h > 4320u || stride < w * 4u) {
            return false;
        }

        const size_t canvasBytes = static_cast<size_t>(w) * static_cast<size_t>(h) * 4u;
        const bool full = forceFull || (prevW_ != w) || (prevH_ != h) || (prevBgra_.size() != canvasBytes);
        if (full) {
            prevBgra_.resize(canvasBytes);
            prevW_ = w;
            prevH_ = h;
        }

        const uint32_t tilesX = (w + kTileSize - 1u) / kTileSize;
        const uint32_t tilesY = (h + kTileSize - 1u) / kTileSize;
        rawBuf_.clear();
        uint32_t dirtyCount = 0;

        for (uint32_t tyIdx = 0; tyIdx < tilesY; ++tyIdx) {
            const uint32_t ty = tyIdx * kTileSize;
            const uint32_t th = std::min<uint32_t>(kTileSize, h - ty);
            for (uint32_t txIdx = 0; txIdx < tilesX; ++txIdx) {
                const uint32_t tx = txIdx * kTileSize;
                const uint32_t tw = std::min<uint32_t>(kTileSize, w - tx);

                bool dirty = full;
                if (!dirty) {
                    const size_t rowBytes = static_cast<size_t>(tw) * 4u;
                    for (uint32_t r = 0; r < th; ++r) {
                        const uint8_t* srcRow = bgra + static_cast<size_t>(ty + r) * stride + static_cast<size_t>(tx) * 4u;
                        const uint8_t* refRow = prevBgra_.data() + (static_cast<size_t>(ty + r) * w + tx) * 4u;
                        if (std::memcmp(srcRow, refRow, rowBytes) != 0) {
                            dirty = true;
                            break;
                        }
                    }
                }
                if (!dirty) continue;

                ++dirtyCount;
                const size_t tileRawOff = rawBuf_.size();
                rawBuf_.resize(tileRawOff + 8u + static_cast<size_t>(tw) * static_cast<size_t>(th) * 3u);
                uint8_t* p = rawBuf_.data() + tileRawOff;
                WriteU16(p + 0, static_cast<uint16_t>(tx));
                WriteU16(p + 2, static_cast<uint16_t>(ty));
                WriteU16(p + 4, static_cast<uint16_t>(tw));
                WriteU16(p + 6, static_cast<uint16_t>(th));
                uint8_t* dst = p + 8u;

                // Update reference buffer & apply horizontal left-pixel sub-predictor on B,G,R
                for (uint32_t r = 0; r < th; ++r) {
                    const uint8_t* srcRow = bgra + static_cast<size_t>(ty + r) * stride + static_cast<size_t>(tx) * 4u;
                    uint8_t* refRow = prevBgra_.data() + (static_cast<size_t>(ty + r) * w + tx) * 4u;
                    std::memcpy(refRow, srcRow, static_cast<size_t>(tw) * 4u);
                    uint8_t pb = 0, pg = 0, pr = 0;
                    for (uint32_t x = 0; x < tw; ++x) {
                        const uint8_t b = srcRow[x * 4u + 0u];
                        const uint8_t g = srcRow[x * 4u + 1u];
                        const uint8_t rv = srcRow[x * 4u + 2u];
                        *dst++ = static_cast<uint8_t>(b - pb);
                        *dst++ = static_cast<uint8_t>(g - pg);
                        *dst++ = static_cast<uint8_t>(rv - pr);
                        pb = b;
                        pg = g;
                        pr = rv;
                    }
                }
            }
        }

        outIsFull = full;
        outDirtyTiles = dirtyCount;
        if (dirtyCount == 0 || rawBuf_.empty()) {
            return true;
        }
        if (dirtyCount > 0xFFFFu || rawBuf_.size() > 64u * 1024u * 1024u) {
            return false;
        }

        uint16_t flags = full ? kFlagFullFrame : 0u;
        const uint8_t* bodyPtr = rawBuf_.data();
        size_t bodyLen = rawBuf_.size();
        compBuf_.clear();
        if (Lossless444CabinetApi::Instance().CompressXpressHuff(rawBuf_.data(), rawBuf_.size(), compBuf_) &&
            compBuf_.size() < rawBuf_.size()) {
            flags |= kFlagXpressHuff;
            bodyPtr = compBuf_.data();
            bodyLen = compBuf_.size();
        }

        outPacket.resize(kHeaderSize + bodyLen);
        uint8_t* hPtr = outPacket.data();
        hPtr[0] = 'B';
        hPtr[1] = '4';
        hPtr[2] = '4';
        hPtr[3] = '4';
        WriteU16(hPtr + 4, flags);
        WriteU16(hPtr + 6, static_cast<uint16_t>(w));
        WriteU16(hPtr + 8, static_cast<uint16_t>(h));
        WriteU16(hPtr + 10, kTileSize);
        WriteU16(hPtr + 12, static_cast<uint16_t>(dirtyCount));
        WriteU32(hPtr + 14, static_cast<uint32_t>(rawBuf_.size()));
        std::memcpy(hPtr + kHeaderSize, bodyPtr, bodyLen);
        return true;
    }

private:
    static inline void WriteU16(uint8_t* p, uint16_t v) {
        p[0] = static_cast<uint8_t>(v & 0xFFu);
        p[1] = static_cast<uint8_t>((v >> 8) & 0xFFu);
    }
    static inline void WriteU32(uint8_t* p, uint32_t v) {
        p[0] = static_cast<uint8_t>(v & 0xFFu);
        p[1] = static_cast<uint8_t>((v >> 8) & 0xFFu);
        p[2] = static_cast<uint8_t>((v >> 16) & 0xFFu);
        p[3] = static_cast<uint8_t>((v >> 24) & 0xFFu);
    }

    uint32_t prevW_ = 0;
    uint32_t prevH_ = 0;
    std::vector<uint8_t> prevBgra_;
    std::vector<uint8_t> rawBuf_;
    std::vector<uint8_t> compBuf_;
};

class Lossless444Decoder {
public:
    void Reset() {
        canvasW_ = 0;
        canvasH_ = 0;
        canvasBgra_.clear();
    }

    const uint8_t* CanvasData() const { return canvasBgra_.empty() ? nullptr : canvasBgra_.data(); }
    uint32_t CanvasWidth() const { return canvasW_; }
    uint32_t CanvasHeight() const { return canvasH_; }

    bool Decode(const uint8_t* pkt, size_t pktLen, uint32_t& outW, uint32_t& outH, uint32_t& outTilesDecoded) {
        outW = 0;
        outH = 0;
        outTilesDecoded = 0;
        if (!pkt || pktLen < Lossless444Encoder::kHeaderSize) return false;
        if (pkt[0] != 'B' || pkt[1] != '4' || pkt[2] != '4' || pkt[3] != '4') return false;

        const uint16_t flags = ReadU16(pkt + 4);
        const uint32_t w = ReadU16(pkt + 6);
        const uint32_t h = ReadU16(pkt + 8);
        const uint32_t tileCount = ReadU16(pkt + 12);
        const uint32_t rawBytes = ReadU32(pkt + 14);

        if (w < 16u || h < 16u || w > 7680u || h > 4320u) return false;
        if (tileCount == 0u || tileCount > 16384u) return false;
        if (rawBytes < 8u || rawBytes > 64u * 1024u * 1024u) return false;

        const bool isFull = (flags & Lossless444Encoder::kFlagFullFrame) != 0u;
        const bool isComp = (flags & Lossless444Encoder::kFlagXpressHuff) != 0u;
        const size_t bodyLen = pktLen - Lossless444Encoder::kHeaderSize;
        const uint8_t* bodyPtr = pkt + Lossless444Encoder::kHeaderSize;
        if (bodyLen == 0) return false;

        const size_t needCanvas = static_cast<size_t>(w) * static_cast<size_t>(h) * 4u;
        if (!isFull) {
            if (canvasW_ != w || canvasH_ != h || canvasBgra_.size() != needCanvas) {
                return false; // Refuse incremental delta without a matching full base canvas
            }
        } else if (canvasW_ != w || canvasH_ != h || canvasBgra_.size() != needCanvas) {
            canvasBgra_.assign(needCanvas, 0u);
            canvasW_ = w;
            canvasH_ = h;
        }

        const uint8_t* rawPtr = nullptr;
        if (isComp) {
            rawScratch_.resize(rawBytes);
            if (!Lossless444CabinetApi::Instance().DecompressXpressHuff(bodyPtr, bodyLen, rawScratch_.data(), rawBytes)) {
                return false;
            }
            rawPtr = rawScratch_.data();
        } else {
            if (bodyLen != rawBytes) return false;
            rawPtr = bodyPtr;
        }

        size_t off = 0;
        for (uint32_t ti = 0; ti < tileCount; ++ti) {
            if (off + 8u > rawBytes) return false;
            const uint32_t tx = ReadU16(rawPtr + off + 0);
            const uint32_t ty = ReadU16(rawPtr + off + 2);
            const uint32_t tw = ReadU16(rawPtr + off + 4);
            const uint32_t th = ReadU16(rawPtr + off + 6);
            off += 8u;
            if (tw == 0u || th == 0u || tx >= w || ty >= h || tw > w - tx || th > h - ty) {
                return false;
            }
            const uint64_t pixBytes = static_cast<uint64_t>(tw) * static_cast<uint64_t>(th) * 3ULL;
            if (pixBytes > rawBytes - off) return false;

            const uint8_t* src = rawPtr + off;
            for (uint32_t r = 0; r < th; ++r) {
                uint8_t* dstRow = canvasBgra_.data() + (static_cast<size_t>(ty + r) * w + tx) * 4u;
                uint8_t pb = 0, pg = 0, pr = 0;
                for (uint32_t x = 0; x < tw; ++x) {
                    pb = static_cast<uint8_t>(pb + *src++);
                    pg = static_cast<uint8_t>(pg + *src++);
                    pr = static_cast<uint8_t>(pr + *src++);
                    dstRow[x * 4u + 0u] = pb;
                    dstRow[x * 4u + 1u] = pg;
                    dstRow[x * 4u + 2u] = pr;
                    dstRow[x * 4u + 3u] = 0xFFu;
                }
            }
            off += static_cast<size_t>(pixBytes);
        }

        if (off != rawBytes) return false;
        outW = w;
        outH = h;
        outTilesDecoded = tileCount;
        return true;
    }

private:
    static inline uint16_t ReadU16(const uint8_t* p) {
        return static_cast<uint16_t>(p[0]) | (static_cast<uint16_t>(p[1]) << 8);
    }
    static inline uint32_t ReadU32(const uint8_t* p) {
        return static_cast<uint32_t>(p[0]) |
               (static_cast<uint32_t>(p[1]) << 8) |
               (static_cast<uint32_t>(p[2]) << 16) |
               (static_cast<uint32_t>(p[3]) << 24);
    }

    uint32_t canvasW_ = 0;
    uint32_t canvasH_ = 0;
    std::vector<uint8_t> canvasBgra_;
    std::vector<uint8_t> rawScratch_;
};

} // namespace bobo
