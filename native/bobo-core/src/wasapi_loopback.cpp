#include "wasapi_loopback.h"
#include "ima_adpcm.h"

#include <ksmedia.h>
#include <mmsystem.h>
#include <algorithm>
#include <cmath>
#include <cstring>

namespace bobo {

namespace {

double SteadyNowMs() {
    static LARGE_INTEGER freq = []() {
        LARGE_INTEGER f = {};
        QueryPerformanceFrequency(&f);
        return f;
    }();
    LARGE_INTEGER now = {};
    QueryPerformanceCounter(&now);
    return (freq.QuadPart > 0)
        ? (static_cast<double>(now.QuadPart) * 1000.0 / static_cast<double>(freq.QuadPart))
        : static_cast<double>(GetTickCount64());
}

inline float SoftLimitUnit(float x) {
    if (!std::isfinite(x)) return 0.0f;
    const float ax = std::fabs(x);
    if (ax <= 0.92f) return x;
    // Smooth knee above 0.92 so multi-channel surround downmix never hard-clips dialogue peaks.
    const float excess = ax - 0.92f;
    const float compressed = 0.92f + 0.08f * std::tanh(excess / 0.08f);
    return (x < 0.0f) ? -compressed : compressed;
}

inline int16_t FloatToPcm16(float x) {
    if (!std::isfinite(x)) return 0;
    if (x > 1.0f) x = 1.0f;
    else if (x < -1.0f) x = -1.0f;
    const float scaled = x * 32767.0f;
    const int iv = static_cast<int>(std::lround(scaled));
    if (iv > 32767) return 32767;
    if (iv < -32768) return -32768;
    return static_cast<int16_t>(iv);
}

inline float DecodeSampleToFloat(const uint8_t* ptr, int bitsPerSample, bool isFloat) {
    if (isFloat && bitsPerSample == 32) {
        float v = 0.0f;
        std::memcpy(&v, ptr, sizeof(float));
        return std::isfinite(v) ? v : 0.0f;
    }
    if (!isFloat && bitsPerSample == 16) {
        int16_t s = 0;
        std::memcpy(&s, ptr, sizeof(int16_t));
        return static_cast<float>(s) / 32768.0f;
    }
    if (!isFloat && bitsPerSample == 24) {
        int32_t s = static_cast<int32_t>(ptr[0]) |
                    (static_cast<int32_t>(ptr[1]) << 8) |
                    (static_cast<int32_t>(static_cast<int8_t>(ptr[2])) << 16);
        return static_cast<float>(s) / 8388608.0f;
    }
    if (!isFloat && bitsPerSample == 32) {
        int32_t s = 0;
        std::memcpy(&s, ptr, sizeof(int32_t));
        return static_cast<float>(static_cast<double>(s) / 2147483648.0);
    }
    return 0.0f;
}

uint32_t DefaultChannelMaskForCount(int channels) {
    switch (channels) {
    case 1: return SPEAKER_FRONT_CENTER;
    case 2: return SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT;
    case 4: return SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT | SPEAKER_BACK_LEFT | SPEAKER_BACK_RIGHT;
    case 6: return SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT | SPEAKER_FRONT_CENTER |
                   SPEAKER_LOW_FREQUENCY | SPEAKER_BACK_LEFT | SPEAKER_BACK_RIGHT;
    case 8: return SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT | SPEAKER_FRONT_CENTER |
                   SPEAKER_LOW_FREQUENCY | SPEAKER_BACK_LEFT | SPEAKER_BACK_RIGHT |
                   SPEAKER_SIDE_LEFT | SPEAKER_SIDE_RIGHT;
    default: return 0u;
    }
}

void BuildDownmixWeights(int channels, uint32_t channelMask, float* wL, float* wR) {
    const int n = std::min(channels, 16);
    if (n <= 0) return;
    if (n == 1) {
        wL[0] = 1.0f;
        wR[0] = 1.0f;
        return;
    }
    if (n == 2) {
        wL[0] = 1.0f; wR[0] = 0.0f;
        wL[1] = 0.0f; wR[1] = 1.0f;
        return;
    }

    uint32_t mask = channelMask ? channelMask : DefaultChannelMaskForCount(n);
    uint32_t bit = 1u;
    int assigned = 0;
    for (int b = 0; b < 32 && assigned < n; ++b, bit <<= 1) {
        if ((mask & bit) == 0) continue;
        float gl = 0.0f;
        float gr = 0.0f;
        switch (bit) {
        case SPEAKER_FRONT_LEFT:
            gl = 1.0f; break;
        case SPEAKER_FRONT_RIGHT:
            gr = 1.0f; break;
        case SPEAKER_FRONT_CENTER:
            // Preserve dialogue/vocals clearly at ITU-R BS.775 -3 dB into both stereo channels.
            gl = 0.70710678f; gr = 0.70710678f; break;
        case SPEAKER_LOW_FREQUENCY:
            gl = 0.35f; gr = 0.35f; break;
        case SPEAKER_BACK_LEFT:
        case SPEAKER_SIDE_LEFT:
        case SPEAKER_FRONT_LEFT_OF_CENTER:
        case SPEAKER_TOP_FRONT_LEFT:
        case SPEAKER_TOP_BACK_LEFT:
            gl = 0.70710678f; break;
        case SPEAKER_BACK_RIGHT:
        case SPEAKER_SIDE_RIGHT:
        case SPEAKER_FRONT_RIGHT_OF_CENTER:
        case SPEAKER_TOP_FRONT_RIGHT:
        case SPEAKER_TOP_BACK_RIGHT:
            gr = 0.70710678f; break;
        default:
            gl = 0.5f; gr = 0.5f; break;
        }
        wL[assigned] = gl;
        wR[assigned] = gr;
        ++assigned;
    }
    // Fallback if mask had fewer bits than channel count (standard Windows order: FL, FR, FC, LFE, BL, BR, SL, SR)
    for (int ch = assigned; ch < n; ++ch) {
        if (ch == 0) { wL[ch] = 1.0f; wR[ch] = 0.0f; }
        else if (ch == 1) { wL[ch] = 0.0f; wR[ch] = 1.0f; }
        else if (ch == 2) { wL[ch] = 0.70710678f; wR[ch] = 0.70710678f; }
        else if (ch == 3) { wL[ch] = 0.35f; wR[ch] = 0.35f; }
        else if ((ch % 2) == 0) { wL[ch] = 0.70710678f; wR[ch] = 0.0f; }
        else { wL[ch] = 0.0f; wR[ch] = 0.70710678f; }
    }
}

struct ScopedProAudioThread {
    HANDLE avrtHandle = nullptr;
    HMODULE avrtMod = nullptr;
    bool timer1ms = false;

    ScopedProAudioThread() {
        timer1ms = (timeBeginPeriod(1) == TIMERR_NOERROR);
        SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
        avrtMod = LoadLibraryExW(L"avrt.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (avrtMod) {
            using FnAvSetMm = HANDLE(WINAPI*)(LPCWSTR, LPDWORD);
            auto fnSet = reinterpret_cast<FnAvSetMm>(GetProcAddress(avrtMod, "AvSetMmThreadCharacteristicsW"));
            if (fnSet) {
                DWORD idx = 0;
                avrtHandle = fnSet(L"Pro Audio", &idx);
            }
        }
    }

    ~ScopedProAudioThread() {
        if (avrtHandle && avrtMod) {
            using FnAvRevert = BOOL(WINAPI*)(HANDLE);
            auto fnRev = reinterpret_cast<FnAvRevert>(GetProcAddress(avrtMod, "AvRevertMmThreadCharacteristics"));
            if (fnRev) fnRev(avrtHandle);
        }
        if (avrtMod) FreeLibrary(avrtMod);
        if (timer1ms) timeEndPeriod(1);
    }
};

} // namespace

static const CLSID kClsidMmDevEnum = __uuidof(MMDeviceEnumerator);
static const IID kIidMmDevEnum = __uuidof(IMMDeviceEnumerator);
static const IID kIidAudioClient = __uuidof(IAudioClient);
static const IID kIidAudioCaptureClient = __uuidof(IAudioCaptureClient);
static const IID kIidAudioRenderClient = __uuidof(IAudioRenderClient);
static const IID kIidAudioEndpointVol = __uuidof(IAudioEndpointVolume);

// ==================== StereoResampler ====================

void StereoResampler::Reset(int srcRate, int dstRate) {
    srcRate_ = srcRate > 0 ? srcRate : 48000;
    dstRate_ = dstRate > 0 ? dstRate : 48000;
    srcPos_ = 0.0;
    hist_.clear();
}

void StereoResampler::Process(const int16_t* inStereo, uint32_t inFrames, std::vector<int16_t>& outStereo) {
    outStereo.clear();
    if (!inStereo || inFrames == 0) return;
    if (srcRate_ == dstRate_) {
        outStereo.assign(inStereo, inStereo + static_cast<size_t>(inFrames) * 2u);
        return;
    }

    hist_.insert(hist_.end(), inStereo, inStereo + static_cast<size_t>(inFrames) * 2u);
    const uint32_t totalFrames = static_cast<uint32_t>(hist_.size() / 2u);
    const double ratio = static_cast<double>(srcRate_) / static_cast<double>(dstRate_);

    if (ratio > 1.0) {
        // Anti-aliased triangular low-pass decimation (clean 96k/192k -> 48k conversion with zero Nyquist folding).
        const double halfW = ratio;
        while (srcPos_ + halfW < static_cast<double>(totalFrames)) {
            const int kMin = std::max(0, static_cast<int>(std::ceil(srcPos_ - halfW)));
            const int kMax = std::min(static_cast<int>(totalFrames) - 1, static_cast<int>(std::floor(srcPos_ + halfW)));
            double sumL = 0.0, sumR = 0.0, wSum = 0.0;
            for (int k = kMin; k <= kMax; ++k) {
                const double w = 1.0 - std::fabs(static_cast<double>(k) - srcPos_) / halfW;
                if (w <= 0.0) continue;
                sumL += static_cast<double>(hist_[static_cast<size_t>(k) * 2u]) * w;
                sumR += static_cast<double>(hist_[static_cast<size_t>(k) * 2u + 1u]) * w;
                wSum += w;
            }
            const double invW = (wSum > 1e-9) ? (1.0 / wSum) : 0.0;
            outStereo.push_back(static_cast<int16_t>(std::max(-32768.0, std::min(32767.0, std::round(sumL * invW)))));
            outStereo.push_back(static_cast<int16_t>(std::max(-32768.0, std::min(32767.0, std::round(sumR * invW)))));
            srcPos_ += ratio;
        }
        const int keepFrom = std::max(0, static_cast<int>(std::floor(srcPos_ - halfW)) - 2);
        if (keepFrom > 0 && static_cast<uint32_t>(keepFrom) < totalFrames) {
            hist_.erase(hist_.begin(), hist_.begin() + static_cast<ptrdiff_t>(keepFrom) * 2);
            srcPos_ -= static_cast<double>(keepFrom);
        }
    } else {
        // Phase-continuous linear interpolation for upsampling (e.g. 32kHz -> 48kHz).
        while (srcPos_ + 1.0 < static_cast<double>(totalFrames)) {
            const uint32_t i0 = static_cast<uint32_t>(srcPos_);
            const uint32_t i1 = i0 + 1u;
            const double frac = srcPos_ - static_cast<double>(i0);
            const double l = static_cast<double>(hist_[static_cast<size_t>(i0) * 2u]) * (1.0 - frac) +
                             static_cast<double>(hist_[static_cast<size_t>(i1) * 2u]) * frac;
            const double r = static_cast<double>(hist_[static_cast<size_t>(i0) * 2u + 1u]) * (1.0 - frac) +
                             static_cast<double>(hist_[static_cast<size_t>(i1) * 2u + 1u]) * frac;
            outStereo.push_back(static_cast<int16_t>(std::max(-32768.0, std::min(32767.0, std::round(l)))));
            outStereo.push_back(static_cast<int16_t>(std::max(-32768.0, std::min(32767.0, std::round(r)))));
            srcPos_ += ratio;
        }
        const int keepFrom = std::max(0, static_cast<int>(std::floor(srcPos_)) - 1);
        if (keepFrom > 0 && static_cast<uint32_t>(keepFrom) < totalFrames) {
            hist_.erase(hist_.begin(), hist_.begin() + static_cast<ptrdiff_t>(keepFrom) * 2);
            srcPos_ -= static_cast<double>(keepFrom);
        }
    }
}

// ==================== AudioJitterBuffer ====================

AudioJitterBuffer::AudioJitterBuffer(int inputRate) {
    Reset(inputRate);
}

void AudioJitterBuffer::Reset(int inputRate) {
    inputRate_ = (inputRate >= 8000 && inputRate <= 192000) ? inputRate : 48000;
    capacity_ = std::max<uint32_t>(4800u, static_cast<uint32_t>((static_cast<uint64_t>(inputRate_) * 500ULL) / 1000ULL));
    ring_.assign(static_cast<size_t>(capacity_) * 2u, 0);
    readIdx_ = 0;
    writeIdx_ = 0;
    count_ = 0;
    priming_ = true;
    needFadeIn_ = true;
    fracPos_ = 0.0;
    driftRatio_ = 1.0;
    jitterMs_ = 0.0;
    ringTargetMs_ = 28.0;
    lastPushMs_ = 0.0;
    firstPrimingPushMs_ = 0.0;
    fadeInPos_ = 0;
    fadeInTotal_ = 0;
    underrunFadePos_ = 0;
    underrunFadeTotal_ = 0;
    lastL_ = 0.0f;
    lastR_ = 0.0f;
    overflowTrims_ = 0;
    underrunCount_ = 0;
}

void AudioJitterBuffer::ReadFrameAt(uint32_t offset, float& outL, float& outR) const {
    const uint32_t slot = (readIdx_ + offset) % capacity_;
    outL = static_cast<float>(ring_[static_cast<size_t>(slot) * 2u]) / 32768.0f;
    outR = static_cast<float>(ring_[static_cast<size_t>(slot) * 2u + 1u]) / 32768.0f;
}

void AudioJitterBuffer::PushStereo(const int16_t* pcmStereo, uint32_t frames, int inputRate, double nowMs) {
    if (!pcmStereo || frames == 0) return;
    if (inputRate <= 0) inputRate = 48000;
    if (inputRate != inputRate_ || ring_.empty()) {
        Reset(inputRate);
    }

    const double pktMs = (static_cast<double>(frames) * 1000.0) / static_cast<double>(inputRate_);
    if (lastPushMs_ > 0.0 && nowMs >= lastPushMs_) {
        const double interArrival = nowMs - lastPushMs_;
        // Ignore genuine silence pauses (>250ms) so idle gaps do not artificially bloat target depth.
        if (interArrival < 250.0) {
            const double dev = std::fabs(interArrival - pktMs);
            if (dev > jitterMs_) {
                jitterMs_ += (dev - jitterMs_) * 0.20;
            } else {
                jitterMs_ += (dev - jitterMs_) * 0.03;
            }
            if (jitterMs_ > 80.0) jitterMs_ = 80.0;
            ringTargetMs_ = std::max(28.0, std::min(140.0, 28.0 + 2.2 * jitterMs_));
        }
    }
    lastPushMs_ = nowMs;
    if (priming_ && firstPrimingPushMs_ <= 0.0) {
        firstPrimingPushMs_ = nowMs;
    }

    // If incoming chunk alone exceeds ring capacity, keep only its newest tail.
    if (frames >= capacity_) {
        const uint32_t skip = frames - capacity_;
        pcmStereo += static_cast<size_t>(skip) * 2u;
        frames = capacity_;
        readIdx_ = 0;
        writeIdx_ = 0;
        count_ = 0;
        fracPos_ = 0.0;
        needFadeIn_ = true;
        ++overflowTrims_;
    } else if (count_ + frames > capacity_) {
        const uint32_t drop = (count_ + frames) - capacity_;
        readIdx_ = (readIdx_ + drop) % capacity_;
        count_ -= drop;
        fracPos_ = 0.0;
        needFadeIn_ = true;
        ++overflowTrims_;
    }

    uint32_t firstPart = std::min(frames, capacity_ - writeIdx_);
    std::memcpy(&ring_[static_cast<size_t>(writeIdx_) * 2u], pcmStereo, static_cast<size_t>(firstPart) * 2u * sizeof(int16_t));
    if (frames > firstPart) {
        std::memcpy(&ring_[0], pcmStereo + static_cast<size_t>(firstPart) * 2u, static_cast<size_t>(frames - firstPart) * 2u * sizeof(int16_t));
    }
    writeIdx_ = (writeIdx_ + frames) % capacity_;
    count_ += frames;

    // Trim severe post-freeze backlog smoothly down to target+20ms; never clip normal 4-6 packet bursts.
    const double maxRingMs = std::min(420.0, std::max(220.0, ringTargetMs_ + 110.0));
    const double curMs = BufferedMs();
    if (!priming_ && curMs > maxRingMs) {
        const uint32_t keepFrames = std::min(
            capacity_ - 1u,
            static_cast<uint32_t>((static_cast<double>(inputRate_) * (ringTargetMs_ + 20.0)) / 1000.0));
        if (count_ > keepFrames) {
            const uint32_t drop = count_ - keepFrames;
            readIdx_ = (readIdx_ + drop) % capacity_;
            count_ -= drop;
            fracPos_ = 0.0;
            needFadeIn_ = true;
            ++overflowTrims_;
        }
    }
}

void AudioJitterBuffer::PullRenderStereo(float* outStereoFloat, uint32_t outFrames, int renderRate, double nowMs) {
    if (!outStereoFloat || outFrames == 0) return;
    if (renderRate <= 0) renderRate = inputRate_;

    auto emitUnderrunTailOrSilence = [&](uint32_t startIdx) {
        for (uint32_t i = startIdx; i < outFrames; ++i) {
            if (underrunFadePos_ < underrunFadeTotal_ && underrunFadeTotal_ > 0) {
                const float w = 1.0f - (static_cast<float>(underrunFadePos_ + 1u) / static_cast<float>(underrunFadeTotal_));
                const float l = lastL_ * w;
                const float r = lastR_ * w;
                outStereoFloat[static_cast<size_t>(i) * 2u] = l;
                outStereoFloat[static_cast<size_t>(i) * 2u + 1u] = r;
                ++underrunFadePos_;
                if (underrunFadePos_ >= underrunFadeTotal_) {
                    lastL_ = 0.0f;
                    lastR_ = 0.0f;
                }
            } else {
                outStereoFloat[static_cast<size_t>(i) * 2u] = 0.0f;
                outStereoFloat[static_cast<size_t>(i) * 2u + 1u] = 0.0f;
            }
        }
    };

    const double bufferedMs = BufferedMs();
    if (priming_) {
        const bool shortSoundTimeout = (count_ > 0 && firstPrimingPushMs_ > 0.0 && nowMs >= firstPrimingPushMs_ + 75.0);
        if (bufferedMs < ringTargetMs_ && !shortSoundTimeout) {
            emitUnderrunTailOrSilence(0);
            return;
        }
        priming_ = false;
        firstPrimingPushMs_ = 0.0;
        needFadeIn_ = true;
        fracPos_ = 0.0;
        driftRatio_ = 1.0;
        underrunFadePos_ = 0;
        underrunFadeTotal_ = 0;
    }

    // Imperceptible continuous drift stabilization (~+-1.5%..3.5%) without packet-boundary discontinuities.
    double targetDrift = 1.0;
    if (bufferedMs > ringTargetMs_ + 35.0) {
        const double over = bufferedMs - (ringTargetMs_ + 35.0);
        targetDrift = 1.0 + std::min(0.035, 0.008 + over * 0.00025);
    } else if (bufferedMs < std::max(8.0, ringTargetMs_ * 0.35)) {
        targetDrift = 0.985;
    }
    driftRatio_ += (targetDrift - driftRatio_) * 0.06;

    const double step = (static_cast<double>(inputRate_) / static_cast<double>(renderRate)) * driftRatio_;
    if (needFadeIn_) {
        fadeInTotal_ = std::max<uint32_t>(32u, static_cast<uint32_t>((static_cast<uint64_t>(renderRate) * 5ULL) / 1000ULL));
        fadeInPos_ = 0;
        needFadeIn_ = false;
    }

    for (uint32_t i = 0; i < outFrames; ++i) {
        const uint32_t idx0 = static_cast<uint32_t>(fracPos_);
        if (count_ == 0 || idx0 >= count_) {
            priming_ = true;
            firstPrimingPushMs_ = 0.0;
            fracPos_ = 0.0;
            driftRatio_ = 1.0;
            ++underrunCount_;
            underrunFadeTotal_ = std::max<uint32_t>(32u, static_cast<uint32_t>((static_cast<uint64_t>(renderRate) * 6ULL) / 1000ULL));
            underrunFadePos_ = 0;
            emitUnderrunTailOrSilence(i);
            return;
        }

        const uint32_t idx1 = (idx0 + 1u < count_) ? (idx0 + 1u) : (count_ - 1u);
        float s0L = 0.0f, s0R = 0.0f, s1L = 0.0f, s1R = 0.0f;
        ReadFrameAt(idx0, s0L, s0R);
        ReadFrameAt(idx1, s1L, s1R);
        const float frac = static_cast<float>(fracPos_ - static_cast<double>(idx0));
        float l = s0L + (s1L - s0L) * frac;
        float r = s0R + (s1R - s0R) * frac;

        if (fadeInPos_ < fadeInTotal_ && fadeInTotal_ > 0) {
            const float w = static_cast<float>(fadeInPos_) / static_cast<float>(fadeInTotal_);
            l *= w;
            r *= w;
            ++fadeInPos_;
        }

        outStereoFloat[static_cast<size_t>(i) * 2u] = l;
        outStereoFloat[static_cast<size_t>(i) * 2u + 1u] = r;
        lastL_ = l;
        lastR_ = r;

        fracPos_ += step;
        uint32_t consume = static_cast<uint32_t>(fracPos_);
        if (consume > 0) {
            if (consume > count_) consume = count_;
            readIdx_ = (readIdx_ + consume) % capacity_;
            count_ -= consume;
            fracPos_ -= static_cast<double>(consume);
        }
    }
}

// ==================== WasapiLoopbackCapturer ====================

void WasapiLoopbackCapturer::ConvertMixFramesToStereoPcm16(
    const uint8_t* rawData,
    uint32_t frameCount,
    int channels,
    int bitsPerSample,
    bool isFloat,
    uint32_t channelMask,
    std::vector<int16_t>& outStereo) {
    outStereo.clear();
    if (!rawData || frameCount == 0 || channels <= 0) return;
    if (bitsPerSample != 16 && bitsPerSample != 24 && bitsPerSample != 32) return;

    const int bytesPerSample = bitsPerSample / 8;
    const size_t frameStride = static_cast<size_t>(channels) * static_cast<size_t>(bytesPerSample);
    outStereo.resize(static_cast<size_t>(frameCount) * 2u);

    if (channels == 2) {
        for (uint32_t f = 0; f < frameCount; ++f) {
            const uint8_t* base = rawData + static_cast<size_t>(f) * frameStride;
            const float l = DecodeSampleToFloat(base, bitsPerSample, isFloat);
            const float r = DecodeSampleToFloat(base + bytesPerSample, bitsPerSample, isFloat);
            outStereo[static_cast<size_t>(f) * 2u] = FloatToPcm16(l);
            outStereo[static_cast<size_t>(f) * 2u + 1u] = FloatToPcm16(r);
        }
        return;
    }

    if (channels == 1) {
        for (uint32_t f = 0; f < frameCount; ++f) {
            const uint8_t* base = rawData + static_cast<size_t>(f) * frameStride;
            const int16_t s = FloatToPcm16(DecodeSampleToFloat(base, bitsPerSample, isFloat));
            outStereo[static_cast<size_t>(f) * 2u] = s;
            outStereo[static_cast<size_t>(f) * 2u + 1u] = s;
        }
        return;
    }

    float wL[16] = {};
    float wR[16] = {};
    const int effCh = std::min(channels, 16);
    BuildDownmixWeights(effCh, channelMask, wL, wR);

    for (uint32_t f = 0; f < frameCount; ++f) {
        const uint8_t* base = rawData + static_cast<size_t>(f) * frameStride;
        float sumL = 0.0f;
        float sumR = 0.0f;
        for (int ch = 0; ch < effCh; ++ch) {
            const float v = DecodeSampleToFloat(base + static_cast<size_t>(ch) * static_cast<size_t>(bytesPerSample), bitsPerSample, isFloat);
            sumL += v * wL[ch];
            sumR += v * wR[ch];
        }
        outStereo[static_cast<size_t>(f) * 2u] = FloatToPcm16(SoftLimitUnit(sumL));
        outStereo[static_cast<size_t>(f) * 2u + 1u] = FloatToPcm16(SoftLimitUnit(sumR));
    }
}

WasapiLoopbackCapturer::~WasapiLoopbackCapturer() {
    Stop();
}

bool WasapiLoopbackCapturer::Start(bool muteSpeakers, BoBoAudioFrameCallback cb, void* userCtx) {
    return Start(muteSpeakers, false, cb, userCtx);
}

bool WasapiLoopbackCapturer::Start(bool muteSpeakers, bool preferAac, BoBoAudioFrameCallback cb, void* userCtx) {
    Stop();
    callback_ = cb;
    userCtx_ = userCtx;
    restoreMuteOnStop_.store(true, std::memory_order_release);
    desiredMute_.store(muteSpeakers);
    preferAac_.store(preferAac, std::memory_order_release);
    activeCodec_.store(kAudioCodecAdpcm, std::memory_order_release);
    {
        std::lock_guard<std::mutex> lk(startMutex_);
        startReady_ = false;
    }
    running_.store(true);
    worker_ = std::thread([this]() { CaptureLoop(); });

    std::unique_lock<std::mutex> lk(startMutex_);
    startCv_.wait_for(lk, std::chrono::milliseconds(400), [this]() { return startReady_; });
    if (muteSpeakers) {
        ApplySpeakerMute(true);
    }
    return true;
}

void WasapiLoopbackCapturer::SignalStartupComplete(int codecId) {
    activeCodec_.store(codecId, std::memory_order_release);
    {
        std::lock_guard<std::mutex> lk(startMutex_);
        startReady_ = true;
    }
    startCv_.notify_all();
}

void WasapiLoopbackCapturer::SetMuteSpeakers(bool mute) {
    desiredMute_.store(mute);
    ApplySpeakerMute(mute);
}

void WasapiLoopbackCapturer::SetRestoreMuteOnStop(bool restore) {
    restoreMuteOnStop_.store(restore, std::memory_order_release);
}

bool WasapiLoopbackCapturer::RestoreMuteOnStop() const {
    return restoreMuteOnStop_.load(std::memory_order_acquire);
}

static std::wstring GetMmDeviceIdString(IMMDevice* dev) {
    if (!dev) return std::wstring();
    LPWSTR rawId = nullptr;
    if (FAILED(dev->GetId(&rawId)) || !rawId) return std::wstring();
    std::wstring result(rawId);
    CoTaskMemFree(rawId);
    return result;
}

void WasapiLoopbackCapturer::ApplySpeakerMute(bool mute) {
    std::lock_guard<std::mutex> lk(muteMutex_);
    HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    bool needUninit = SUCCEEDED(hrCo);
    {
        Microsoft::WRL::ComPtr<IMMDeviceEnumerator> en;
        Microsoft::WRL::ComPtr<IMMDevice> dev;
        Microsoft::WRL::ComPtr<IAudioEndpointVolume> epv;
        if (SUCCEEDED(CoCreateInstance(kClsidMmDevEnum, nullptr, CLSCTX_ALL, kIidMmDevEnum, reinterpret_cast<void**>(en.GetAddressOf()))) &&
            SUCCEEDED(en->GetDefaultAudioEndpoint(eRender, eConsole, dev.GetAddressOf()))) {
            std::wstring devId = GetMmDeviceIdString(dev.Get());
            if (!devId.empty() &&
                SUCCEEDED(dev->Activate(kIidAudioEndpointVol, CLSCTX_ALL, nullptr, reinterpret_cast<void**>(epv.GetAddressOf())))) {
                if (mute && savedDeviceMuteStates_.find(devId) == savedDeviceMuteStates_.end()) {
                    BOOL curMute = FALSE;
                    if (SUCCEEDED(epv->GetMute(&curMute))) {
                        savedDeviceMuteStates_[devId] = curMute;
                    }
                }
                epv->SetMute(mute ? TRUE : FALSE, nullptr);
            }
        }
    }
    if (needUninit) CoUninitialize();
}

void WasapiLoopbackCapturer::Stop() {
    running_.store(false);
    if (worker_.joinable()) {
        worker_.join();
    }
    bool shouldRestore = restoreMuteOnStop_.load(std::memory_order_acquire);
    std::lock_guard<std::mutex> lk(muteMutex_);
    if (!savedDeviceMuteStates_.empty()) {
        if (shouldRestore) {
            HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
            bool needUninit = SUCCEEDED(hrCo);
            {
                Microsoft::WRL::ComPtr<IMMDeviceEnumerator> en;
                if (SUCCEEDED(CoCreateInstance(kClsidMmDevEnum, nullptr, CLSCTX_ALL, kIidMmDevEnum, reinterpret_cast<void**>(en.GetAddressOf())))) {
                    for (const auto& entry : savedDeviceMuteStates_) {
                        Microsoft::WRL::ComPtr<IMMDevice> dev;
                        Microsoft::WRL::ComPtr<IAudioEndpointVolume> epv;
                        if (SUCCEEDED(en->GetDevice(entry.first.c_str(), dev.GetAddressOf())) &&
                            SUCCEEDED(dev->Activate(kIidAudioEndpointVol, CLSCTX_ALL, nullptr, reinterpret_cast<void**>(epv.GetAddressOf())))) {
                            epv->SetMute(entry.second, nullptr);
                        }
                    }
                }
            }
            if (needUninit) CoUninitialize();
        }
        savedDeviceMuteStates_.clear();
    }
}

class DefaultRenderDeviceNotifyClient final : public IMMNotificationClient {
public:
    explicit DefaultRenderDeviceNotifyClient(std::atomic<bool>& flag) : changedFlag_(flag) {}

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == __uuidof(IMMNotificationClient)) {
            *ppv = static_cast<IMMNotificationClient*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    STDMETHODIMP_(ULONG) AddRef() override {
        return static_cast<ULONG>(refCount_.fetch_add(1, std::memory_order_relaxed) + 1);
    }

    STDMETHODIMP_(ULONG) Release() override {
        ULONG r = static_cast<ULONG>(refCount_.fetch_sub(1, std::memory_order_acq_rel) - 1);
        if (r == 0) delete this;
        return r;
    }

    STDMETHODIMP OnDeviceStateChanged(LPCWSTR, DWORD) override { return S_OK; }
    STDMETHODIMP OnDeviceAdded(LPCWSTR) override { return S_OK; }
    STDMETHODIMP OnDeviceRemoved(LPCWSTR) override { return S_OK; }
    STDMETHODIMP OnDefaultDeviceChanged(EDataFlow flow, ERole role, LPCWSTR) override {
        if (flow == eRender && (role == eConsole || role == eMultimedia)) {
            changedFlag_.store(true, std::memory_order_release);
        }
        return S_OK;
    }
    STDMETHODIMP OnPropertyValueChanged(LPCWSTR, const PROPERTYKEY) override { return S_OK; }

private:
    std::atomic<long> refCount_{ 1 };
    std::atomic<bool>& changedFlag_;
};

struct EndpointNotificationRegGuard {
    IMMDeviceEnumerator* enumerator = nullptr;
    DefaultRenderDeviceNotifyClient* client = nullptr;
    ~EndpointNotificationRegGuard() {
        if (enumerator && client) {
            enumerator->UnregisterEndpointNotificationCallback(client);
        }
        if (client) {
            client->Release();
            client = nullptr;
        }
    }
};

void WasapiLoopbackCapturer::CaptureLoop() {
    ScopedProAudioThread proAudioGuard;
    HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    std::vector<int16_t> convertedBuf;
    std::vector<int16_t> resampledBuf;
    std::vector<int16_t> stereoBuf;
    std::vector<uint8_t> adpcmBuf;
    std::vector<std::vector<uint8_t>> aacFrames;
    StereoResampler resampler;

    while (running_.load(std::memory_order_acquire)) {
        Microsoft::WRL::ComPtr<IMMDeviceEnumerator> en;
        Microsoft::WRL::ComPtr<IMMDevice> dev;
        Microsoft::WRL::ComPtr<IAudioClient> client;
        Microsoft::WRL::ComPtr<IAudioCaptureClient> cap;

        if (FAILED(CoCreateInstance(kClsidMmDevEnum, nullptr, CLSCTX_ALL, kIidMmDevEnum, reinterpret_cast<void**>(en.GetAddressOf()))) ||
            FAILED(en->GetDefaultAudioEndpoint(eRender, eConsole, dev.GetAddressOf())) ||
            FAILED(dev->Activate(kIidAudioClient, CLSCTX_ALL, nullptr, reinterpret_cast<void**>(client.GetAddressOf())))) {
            SignalStartupComplete(kAudioCodecAdpcm);
            for (int w = 0; w < 6 && running_.load(std::memory_order_acquire); ++w) Sleep(50);
            continue;
        }

        std::atomic<bool> defaultRenderChanged{ false };
        EndpointNotificationRegGuard notifyGuard;
        auto* notifyClient = new DefaultRenderDeviceNotifyClient(defaultRenderChanged);
        if (SUCCEEDED(en->RegisterEndpointNotificationCallback(notifyClient))) {
            notifyGuard.enumerator = en.Get();
            notifyGuard.client = notifyClient;
        } else {
            notifyClient->Release();
        }

        std::wstring activeDevId = GetMmDeviceIdString(dev.Get());
        if (desiredMute_.load(std::memory_order_acquire)) {
            ApplySpeakerMute(true);
        }

        WAVEFORMATEX* mixFmt = nullptr;
        if (FAILED(client->GetMixFormat(&mixFmt)) || !mixFmt) {
            SignalStartupComplete(kAudioCodecAdpcm);
            for (int w = 0; w < 6 && running_.load(std::memory_order_acquire); ++w) Sleep(50);
            continue;
        }

        const int srcRate = static_cast<int>(mixFmt->nSamplesPerSec);
        const int srcCh = static_cast<int>(mixFmt->nChannels);
        const int srcBits = static_cast<int>(mixFmt->wBitsPerSample);
        bool isFloat = (mixFmt->wFormatTag == WAVE_FORMAT_IEEE_FLOAT);
        uint32_t channelMask = 0u;
        if (mixFmt->wFormatTag == WAVE_FORMAT_EXTENSIBLE && mixFmt->cbSize >= 22) {
            const auto* ext = reinterpret_cast<const WAVEFORMATEXTENSIBLE*>(mixFmt);
            if (IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_IEEE_FLOAT)) isFloat = true;
            else if (IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_PCM)) isFloat = false;
            channelMask = ext->dwChannelMask;
        }

        // Larger 60ms loopback capture buffer avoids OS-scheduler overruns under GPU/game load with zero added latency.
        REFERENCE_TIME hnsBuf = 600000;
        HRESULT hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, hnsBuf, 0, mixFmt, nullptr);
        if (FAILED(hr)) {
            hnsBuf = 1000000;
            hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, hnsBuf, 0, mixFmt, nullptr);
        }
        CoTaskMemFree(mixFmt);
        if (FAILED(hr) ||
            FAILED(client->GetService(kIidAudioCaptureClient, reinterpret_cast<void**>(cap.GetAddressOf()))) ||
            FAILED(client->Start())) {
            SignalStartupComplete(kAudioCodecAdpcm);
            for (int w = 0; w < 6 && running_.load(std::memory_order_acquire); ++w) Sleep(50);
            continue;
        }

        // Normalize 96k/192k/32k/non-standard endpoints to canonical 48kHz so AAC-LC always activates cleanly.
        const int outRate = (srcRate == 48000 || srcRate == 44100) ? srcRate : 48000;
        resampler.Reset(srcRate, outRate);
        const int adpcmChunkFrames = std::max(160, outRate / 100); // exact 10ms chunk (480 @ 48k, 441 @ 44.1k)
        const int silenceTailBudget = (outRate * 240) / 1000;      // 240ms hang-over flushes speech endings & AAC MDCT

        MfAacEncoder aacEnc;
        bool usingAac = false;
        if (preferAac_.load(std::memory_order_acquire)) {
            if (aacEnc.Open(outRate, 2, 192000) ||
                aacEnc.Open(outRate, 2, 160000) ||
                aacEnc.Open(outRate, 2, 128000) ||
                aacEnc.Open(outRate, 2, 96000)) {
                usingAac = true;
            }
        }
        SignalStartupComplete(usingAac ? kAudioCodecAac : kAudioCodecAdpcm);

        stereoBuf.clear();
        int silenceTailRemaining = 0;
        int idleProbeTicks = 0;
        uint64_t lastActiveCheckMs = GetTickCount64();
        bool needRebind = false;

        auto emitEncodedPcm = [&](const int16_t* pcmStereo, uint32_t frames) {
            if (!pcmStereo || frames == 0) return;
            if (usingAac) {
                if (aacEnc.PushPcm(pcmStereo, static_cast<int>(frames), aacFrames)) {
                    for (const auto& pkt : aacFrames) {
                        if (callback_ && !pkt.empty()) {
                            callback_(pkt.data(), static_cast<int32_t>(pkt.size()), outRate, 2, 1024, userCtx_);
                        }
                    }
                }
            } else {
                stereoBuf.insert(stereoBuf.end(), pcmStereo, pcmStereo + static_cast<size_t>(frames) * 2u);
                while (static_cast<int>(stereoBuf.size() / 2u) >= adpcmChunkFrames) {
                    ImaAdpcmCodec::EncodeStereo(stereoBuf.data(), adpcmChunkFrames, adpcmBuf);
                    if (callback_ && !adpcmBuf.empty()) {
                        callback_(adpcmBuf.data(), static_cast<int32_t>(adpcmBuf.size()), outRate, 2, adpcmChunkFrames, userCtx_);
                    }
                    stereoBuf.erase(stereoBuf.begin(), stereoBuf.begin() + static_cast<ptrdiff_t>(adpcmChunkFrames * 2));
                }
            }
        };

        auto isDefaultEndpointChanged = [&]() -> bool {
            Microsoft::WRL::ComPtr<IMMDevice> curDev;
            if (SUCCEEDED(en->GetDefaultAudioEndpoint(eRender, eConsole, curDev.GetAddressOf()))) {
                std::wstring curId = GetMmDeviceIdString(curDev.Get());
                if (!curId.empty() && curId != activeDevId) {
                    return true;
                }
            }
            return false;
        };

        while (running_.load(std::memory_order_acquire) && !needRebind) {
            if (defaultRenderChanged.exchange(false, std::memory_order_acq_rel)) {
                if (isDefaultEndpointChanged()) {
                    needRebind = true;
                    break;
                }
            }
            uint64_t nowMs = GetTickCount64();
            if (nowMs >= lastActiveCheckMs + 2000ULL) {
                lastActiveCheckMs = nowMs;
                if (isDefaultEndpointChanged()) {
                    needRebind = true;
                    break;
                }
            }

            UINT32 packetLen = 0;
            HRESULT hrSize = cap->GetNextPacketSize(&packetLen);
            if (FAILED(hrSize)) {
                needRebind = true;
                break;
            }
            if (packetLen == 0) {
                Sleep(2);
                if (++idleProbeTicks >= 400) {
                    idleProbeTicks = 0;
                    if (isDefaultEndpointChanged()) {
                        needRebind = true;
                        break;
                    }
                }
                continue;
            }
            idleProbeTicks = 0;
            while (packetLen > 0 && running_.load(std::memory_order_acquire)) {
                BYTE* data = nullptr;
                UINT32 numFrames = 0;
                DWORD flags = 0;
                HRESULT hrBuf = cap->GetBuffer(&data, &numFrames, &flags, nullptr, nullptr);
                if (FAILED(hrBuf)) {
                    needRebind = true;
                    break;
                }

                if ((flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) != 0) {
                    resampler.Reset(srcRate, outRate);
                }

                bool silent = ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0) || !data;
                if (!silent && numFrames > 0) {
                    ConvertMixFramesToStereoPcm16(data, numFrames, srcCh, srcBits, isFloat, channelMask, convertedBuf);
                    const int16_t* readyPtr = convertedBuf.data();
                    uint32_t readyFrames = static_cast<uint32_t>(convertedBuf.size() / 2u);
                    if (srcRate != outRate && readyFrames > 0) {
                        resampler.Process(readyPtr, readyFrames, resampledBuf);
                        readyPtr = resampledBuf.data();
                        readyFrames = static_cast<uint32_t>(resampledBuf.size() / 2u);
                    }
                    if (readyFrames > 0) {
                        // Refresh silence tail whenever signal is non-zero so pauses don't clip word endings or splice MDCT frames.
                        bool hasSignal = false;
                        for (size_t i = 0; i < static_cast<size_t>(readyFrames) * 2u; i += 4) {
                            int v = readyPtr[i];
                            if (v > 2 || v < -2) { hasSignal = true; break; }
                        }
                        if (hasSignal) {
                            silenceTailRemaining = silenceTailBudget;
                        } else if (silenceTailRemaining > 0) {
                            silenceTailRemaining = std::max(0, silenceTailRemaining - static_cast<int>(readyFrames));
                        }
                        if (hasSignal || silenceTailRemaining > 0) {
                            emitEncodedPcm(readyPtr, readyFrames);
                        } else {
                            stereoBuf.clear();
                        }
                    }
                } else if (numFrames > 0 && silenceTailRemaining > 0) {
                    // Feed genuine zeros during 240ms hangover so speech tails & AAC MDCT overlap flush smoothly.
                    uint32_t outZeroFrames = (srcRate == outRate)
                        ? numFrames
                        : std::max<uint32_t>(1u, static_cast<uint32_t>((static_cast<uint64_t>(numFrames) * static_cast<uint64_t>(outRate)) / static_cast<uint64_t>(srcRate)));
                    uint32_t feedFrames = std::min<uint32_t>(outZeroFrames, static_cast<uint32_t>(silenceTailRemaining));
                    silenceTailRemaining -= static_cast<int>(feedFrames);
                    convertedBuf.assign(static_cast<size_t>(feedFrames) * 2u, 0);
                    emitEncodedPcm(convertedBuf.data(), feedFrames);
                    if (silenceTailRemaining <= 0) {
                        stereoBuf.clear();
                    }
                }
                cap->ReleaseBuffer(numFrames);
                if (FAILED(cap->GetNextPacketSize(&packetLen))) {
                    needRebind = true;
                    break;
                }
            }
        }

        aacEnc.Close();
        client->Stop();
        cap.Reset();
        client.Reset();
        dev.Reset();
        en.Reset();
        if (needRebind && running_.load(std::memory_order_acquire)) {
            for (int w = 0; w < 3 && running_.load(std::memory_order_acquire); ++w) Sleep(50);
        }
    }

    if (SUCCEEDED(hrCo)) CoUninitialize();
}

// ==================== Client WASAPI Adaptive-Jitter Player ====================

static void InspectWaveFormat(const WAVEFORMATEX* fmt, int& outChannels, bool& outFloat, int& outBits) {
    outChannels = (fmt && fmt->nChannels >= 1) ? static_cast<int>(fmt->nChannels) : 2;
    outBits = (fmt && fmt->wBitsPerSample >= 8) ? static_cast<int>(fmt->wBitsPerSample) : 16;
    outFloat = (fmt && fmt->wFormatTag == WAVE_FORMAT_IEEE_FLOAT);
    if (fmt && fmt->wFormatTag == WAVE_FORMAT_EXTENSIBLE && fmt->cbSize >= 22) {
        const auto* ext = reinterpret_cast<const WAVEFORMATEXTENSIBLE*>(fmt);
        if (IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_IEEE_FLOAT)) {
            outFloat = true;
        } else if (IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_PCM)) {
            outFloat = false;
        }
    }
}

WasapiAdpcmPlayer::~WasapiAdpcmPlayer() {
    Shutdown();
}

void WasapiAdpcmPlayer::SetVolume(float gain) {
    if (gain < 0.0f) gain = 0.0f;
    if (gain > 1.0f) gain = 1.0f;
    volumeGain_.store(gain, std::memory_order_release);
}

void WasapiAdpcmPlayer::EnsurePlayoutThreadStarted() {
    std::lock_guard<std::mutex> tlk(threadMutex_);
    {
        std::lock_guard<std::mutex> rlk(ringMutex_);
        if (running_) return;
        running_ = true;
    }
    if (playoutThread_.joinable()) {
        playoutThread_.join();
    }
    playoutThread_ = std::thread([this]() { PlayoutLoop(); });
}

bool WasapiAdpcmPlayer::Initialize(int sampleRate, int channels) {
    if (sampleRate <= 0) sampleRate = 48000;
    if (channels <= 0) channels = 2;

    std::lock_guard<std::mutex> tlk(threadMutex_);
    uint64_t targetGen = 0;
    bool needSpawn = false;
    {
        std::lock_guard<std::mutex> rlk(ringMutex_);
        desiredInputRate_ = sampleRate;
        desiredChannels_ = channels;
        jitterBuf_.Reset(sampleRate);
        targetGen = ++reinitGen_;
        if (!running_) {
            running_ = true;
            needSpawn = true;
        }
    }
    if (needSpawn) {
        if (playoutThread_.joinable()) {
            playoutThread_.join();
        }
        playoutThread_ = std::thread([this]() { PlayoutLoop(); });
    } else {
        ringCv_.notify_all();
    }

    std::unique_lock<std::mutex> rlk(ringMutex_);
    initCv_.wait_for(rlk, std::chrono::milliseconds(400), [&]() {
        return doneGen_ >= targetGen || !running_;
    });
    return (doneGen_ >= targetGen) ? lastInitOk_ : false;
}

void WasapiAdpcmPlayer::SmoothTimeCompressStereo(const int16_t* src, uint32_t inFrames,
                                                 std::vector<int16_t>& outStereo, uint32_t& outFrames) {
    outFrames = 0;
    if (!src || inFrames == 0) return;
    if (inFrames < 32u) {
        outStereo.assign(src, src + static_cast<size_t>(inFrames) * 2u);
        outFrames = inFrames;
        return;
    }
    uint32_t dropFrames = std::max<uint32_t>(1u, inFrames / 32u); // ~3.1% gentle drift drain
    if (dropFrames >= inFrames) dropFrames = 1u;
    outFrames = inFrames - dropFrames;
    outStereo.resize(static_cast<size_t>(outFrames) * 2u);
    const double step = static_cast<double>(inFrames - 1u) / static_cast<double>(outFrames - 1u);
    for (uint32_t i = 0; i < outFrames; ++i) {
        double pos = static_cast<double>(i) * step;
        uint32_t idx0 = static_cast<uint32_t>(pos);
        uint32_t idx1 = (idx0 + 1u < inFrames) ? (idx0 + 1u) : (inFrames - 1u);
        double frac = pos - static_cast<double>(idx0);
        double l = static_cast<double>(src[static_cast<size_t>(idx0) * 2u]) * (1.0 - frac) +
                   static_cast<double>(src[static_cast<size_t>(idx1) * 2u]) * frac;
        double r = static_cast<double>(src[static_cast<size_t>(idx0) * 2u + 1u]) * (1.0 - frac) +
                   static_cast<double>(src[static_cast<size_t>(idx1) * 2u + 1u]) * frac;
        outStereo[static_cast<size_t>(i) * 2u] = static_cast<int16_t>(std::max(-32768.0, std::min(32767.0, l)));
        outStereo[static_cast<size_t>(i) * 2u + 1u] = static_cast<int16_t>(std::max(-32768.0, std::min(32767.0, r)));
    }
}

void WasapiAdpcmPlayer::ApplyFadeInRampStereo(int16_t* pcmStereo, uint32_t frames, uint32_t rampFrames) {
    if (!pcmStereo || frames == 0 || rampFrames == 0) return;
    uint32_t n = std::min(frames, rampFrames);
    for (uint32_t i = 0; i < n; ++i) {
        float w = static_cast<float>(i) / static_cast<float>(n);
        pcmStereo[static_cast<size_t>(i) * 2u] = static_cast<int16_t>(static_cast<float>(pcmStereo[static_cast<size_t>(i) * 2u]) * w);
        pcmStereo[static_cast<size_t>(i) * 2u + 1u] = static_cast<int16_t>(static_cast<float>(pcmStereo[static_cast<size_t>(i) * 2u + 1u]) * w);
    }
}

void WasapiAdpcmPlayer::PushDecodedStereo(const int16_t* pcmStereo, uint32_t frames, int sampleRate, int channels) {
    if (!pcmStereo || frames == 0) return;
    if (sampleRate <= 0) sampleRate = 48000;
    if (channels <= 0) channels = 2;

    bool needStart = false;
    {
        std::lock_guard<std::mutex> rlk(ringMutex_);
        if (desiredInputRate_ != sampleRate) {
            desiredInputRate_ = sampleRate;
            desiredChannels_ = channels;
            ++reinitGen_;
        }
        jitterBuf_.PushStereo(pcmStereo, frames, sampleRate, SteadyNowMs());
        needStart = !running_;
    }
    ringCv_.notify_one();
    if (needStart) {
        EnsurePlayoutThreadStarted();
    }
}

void WasapiAdpcmPlayer::PlayAdpcm(const uint8_t* adpcmData, int len, int sampleRate, int channels) {
    if (!adpcmData || len < 9) return;
    if (sampleRate <= 0) sampleRate = 48000;

    std::vector<int16_t> localCopy;
    uint32_t frames = 0;
    {
        std::lock_guard<std::mutex> dlk(decodeMutex_);
        if (!ImaAdpcmCodec::DecodeStereo(adpcmData, len, pcmBuf_) || pcmBuf_.empty()) return;
        frames = static_cast<uint32_t>(pcmBuf_.size() / 2u);
        localCopy = pcmBuf_;
    }
    PushDecodedStereo(localCopy.data(), frames, sampleRate, channels);
}

void WasapiAdpcmPlayer::PlayAac(const uint8_t* aacData, int len, int sampleRate, int channels) {
    if (!aacData || len < 7) return;
    if (sampleRate <= 0) sampleRate = 48000;
    const int ch = channels > 0 ? channels : 2;

    std::vector<int16_t> stereoOut;
    uint32_t frames = 0;
    {
        std::lock_guard<std::mutex> dlk(decodeMutex_);
        if (!aacDec_.IsOpen() || aacDec_.SampleRate() != sampleRate || aacDec_.Channels() != ch) {
            aacErrorStreak_ = 0;
            if (!aacDec_.Open(sampleRate, ch)) return;
        }
        if (!aacDec_.DecodeAdts(aacData, len, pcmBuf_)) {
            if (++aacErrorStreak_ >= 3) {
                // Recover automatically if a corrupt packet ever leaves MF AAC MFT in a bad state.
                aacDec_.Close();
                aacErrorStreak_ = 0;
            }
            return;
        }
        aacErrorStreak_ = 0;
        if (pcmBuf_.empty()) return;
        frames = static_cast<uint32_t>(pcmBuf_.size() / static_cast<size_t>(ch));
        if (ch == 1) {
            monoScratch_.resize(static_cast<size_t>(frames) * 2u);
            for (uint32_t i = 0; i < frames; ++i) {
                monoScratch_[static_cast<size_t>(i) * 2u] = pcmBuf_[i];
                monoScratch_[static_cast<size_t>(i) * 2u + 1u] = pcmBuf_[i];
            }
            stereoOut = monoScratch_;
        } else {
            stereoOut = pcmBuf_;
        }
    }
    PushDecodedStereo(stereoOut.data(), frames, sampleRate, ch);
}

void WasapiAdpcmPlayer::PlayoutLoop() {
    ScopedProAudioThread proAudioGuard;
    HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    Microsoft::WRL::ComPtr<IMMDeviceEnumerator> deviceEnum;
    Microsoft::WRL::ComPtr<IMMDevice> device;
    Microsoft::WRL::ComPtr<IAudioClient> audioClient;
    Microsoft::WRL::ComPtr<IAudioRenderClient> renderClient;
    std::atomic<bool> defaultRenderChanged{ false };
    DefaultRenderDeviceNotifyClient* notifyClient = nullptr;

    uint32_t bufferFrameCount = 0;
    int renderRate = 48000;
    int outputChannels = 2;
    int outputBitsPerSample = 16;
    bool outputFloat = false;
    bool deviceActive = false;
    std::wstring activeDeviceId;
    uint64_t appliedGen = 0;
    float smoothedGain = volumeGain_.load(std::memory_order_acquire);
    std::vector<float> renderStereoFloat;

    auto teardownDevice = [&]() {
        deviceActive = false;
        bufferFrameCount = 0;
        activeDeviceId.clear();
        defaultRenderChanged.store(false, std::memory_order_release);
        if (audioClient) {
            audioClient->Stop();
        }
        if (deviceEnum && notifyClient) {
            deviceEnum->UnregisterEndpointNotificationCallback(notifyClient);
        }
        if (notifyClient) {
            notifyClient->Release();
            notifyClient = nullptr;
        }
        renderClient.Reset();
        audioClient.Reset();
        device.Reset();
        deviceEnum.Reset();
    };

    auto openDevice = [&](int reqRate) -> bool {
        teardownDevice();
        if (reqRate <= 0) reqRate = 48000;

        if (FAILED(CoCreateInstance(kClsidMmDevEnum, nullptr, CLSCTX_ALL, kIidMmDevEnum,
                                    reinterpret_cast<void**>(deviceEnum.ReleaseAndGetAddressOf()))) ||
            FAILED(deviceEnum->GetDefaultAudioEndpoint(eRender, eConsole, device.ReleaseAndGetAddressOf())) ||
            FAILED(device->Activate(kIidAudioClient, CLSCTX_ALL, nullptr,
                                    reinterpret_cast<void**>(audioClient.ReleaseAndGetAddressOf())))) {
            teardownDevice();
            return false;
        }

        activeDeviceId = GetMmDeviceIdString(device.Get());
        defaultRenderChanged.store(false, std::memory_order_release);
        auto* nc = new DefaultRenderDeviceNotifyClient(defaultRenderChanged);
        if (SUCCEEDED(deviceEnum->RegisterEndpointNotificationCallback(nc))) {
            notifyClient = nc;
        } else {
            nc->Release();
        }

        WAVEFORMATEX* mixFmt = nullptr;
        if (FAILED(audioClient->GetMixFormat(&mixFmt)) || !mixFmt) {
            teardownDevice();
            return false;
        }

        int mixCh = 2;
        bool mixFloat = false;
        int mixBits = 16;
        InspectWaveFormat(mixFmt, mixCh, mixFloat, mixBits);

        WAVEFORMATEX desired = {};
        desired.wFormatTag = mixFloat ? WAVE_FORMAT_IEEE_FLOAT : WAVE_FORMAT_PCM;
        desired.nChannels = static_cast<WORD>(mixCh >= 2 ? 2 : 1);
        desired.nSamplesPerSec = static_cast<DWORD>(reqRate);
        desired.wBitsPerSample = mixFloat ? 32 : 16;
        desired.nBlockAlign = static_cast<WORD>(desired.nChannels * (desired.wBitsPerSample / 8));
        desired.nAvgBytesPerSec = desired.nSamplesPerSec * desired.nBlockAlign;

        // 100ms WASAPI hardware buffer gives large DMA headroom; actual latency is paced tightly (~22ms HW cushion + jitter ring).
        REFERENCE_TIME hnsDur = 1000000;
        const DWORD autoFlags = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
        HRESULT hr = audioClient->Initialize(AUDCLNT_SHAREMODE_SHARED, autoFlags, hnsDur, 0, &desired, nullptr);
        if (FAILED(hr)) {
            hnsDur = 1200000;
            hr = audioClient->Initialize(AUDCLNT_SHAREMODE_SHARED, autoFlags, hnsDur, 0, &desired, nullptr);
        }
        if (SUCCEEDED(hr)) {
            InspectWaveFormat(&desired, outputChannels, outputFloat, outputBitsPerSample);
            renderRate = static_cast<int>(desired.nSamplesPerSec);
        } else {
            // Exact mixFmt fallback: record true hardware sample rate so AudioJitterBuffer resamples cleanly in software!
            InspectWaveFormat(mixFmt, outputChannels, outputFloat, outputBitsPerSample);
            renderRate = static_cast<int>(mixFmt->nSamplesPerSec);
            hr = audioClient->Initialize(AUDCLNT_SHAREMODE_SHARED, 0, hnsDur, 0, mixFmt, nullptr);
        }
        CoTaskMemFree(mixFmt);

        if (FAILED(hr) ||
            outputChannels <= 0 ||
            renderRate <= 0 ||
            FAILED(audioClient->GetBufferSize(&bufferFrameCount)) ||
            FAILED(audioClient->GetService(kIidAudioRenderClient, reinterpret_cast<void**>(renderClient.ReleaseAndGetAddressOf()))) ||
            FAILED(audioClient->Start())) {
            teardownDevice();
            return false;
        }

        deviceActive = true;
        return true;
    };

    uint64_t nextRetryMs = 0;
    for (;;) {
        int reqRate = 48000;
        uint64_t targetGen = 0;
        bool shouldRun = true;
        {
            std::lock_guard<std::mutex> rlk(ringMutex_);
            shouldRun = running_;
            reqRate = desiredInputRate_;
            targetGen = reinitGen_;
        }
        if (!shouldRun) break;

        bool hotSwitched = false;
        if (deviceActive && defaultRenderChanged.exchange(false, std::memory_order_acq_rel) && deviceEnum) {
            Microsoft::WRL::ComPtr<IMMDevice> curDev;
            if (SUCCEEDED(deviceEnum->GetDefaultAudioEndpoint(eRender, eConsole, curDev.GetAddressOf()))) {
                std::wstring curId = GetMmDeviceIdString(curDev.Get());
                if (!curId.empty() && curId != activeDeviceId) hotSwitched = true;
            }
        }

        const uint64_t tickMs = GetTickCount64();
        const bool needExplicitReinit = (targetGen != appliedGen);
        if (!deviceActive || needExplicitReinit || hotSwitched) {
            if (needExplicitReinit || hotSwitched || tickMs >= nextRetryMs) {
                bool ok = openDevice(reqRate);
                appliedGen = targetGen;
                if (!ok) {
                    nextRetryMs = tickMs + 250ULL;
                }
                {
                    std::lock_guard<std::mutex> rlk(ringMutex_);
                    doneGen_ = appliedGen;
                    lastInitOk_ = ok;
                }
                initCv_.notify_all();
            }
        }

        if (!deviceActive) {
            std::unique_lock<std::mutex> rlk(ringMutex_);
            ringCv_.wait_for(rlk, std::chrono::milliseconds(10), [&]() {
                return !running_ || reinitGen_ != appliedGen;
            });
            continue;
        }

        UINT32 padding = 0;
        HRESULT padHr = audioClient->GetCurrentPadding(&padding);
        if (FAILED(padHr)) {
            teardownDevice();
            nextRetryMs = GetTickCount64() + 100ULL;
            continue;
        }

        // Maintain ~22ms of audio queued inside WASAPI DMA (clamped to half HW buffer) -> zero hardware underrun + bounded latency.
        const uint32_t hwCushion = std::min<uint32_t>(
            bufferFrameCount / 2u,
            std::max<uint32_t>(256u, static_cast<uint32_t>((static_cast<uint64_t>(renderRate) * 22ULL) / 1000ULL)));

        if (padding < hwCushion) {
            const uint32_t avail = (bufferFrameCount > padding) ? (bufferFrameCount - padding) : 0u;
            const uint32_t maxStep = std::max<uint32_t>(128u, static_cast<uint32_t>((static_cast<uint64_t>(renderRate) * 12ULL) / 1000ULL));
            const uint32_t toWrite = std::min(avail, std::min(hwCushion - padding, maxStep));
            if (toWrite > 0) {
                renderStereoFloat.resize(static_cast<size_t>(toWrite) * 2u);
                {
                    std::lock_guard<std::mutex> rlk(ringMutex_);
                    jitterBuf_.PullRenderStereo(renderStereoFloat.data(), toWrite, renderRate, SteadyNowMs());
                }

                BYTE* dst = nullptr;
                HRESULT bufHr = renderClient->GetBuffer(toWrite, &dst);
                if (FAILED(bufHr) || !dst) {
                    if (bufHr == AUDCLNT_E_DEVICE_INVALIDATED) {
                        teardownDevice();
                        nextRetryMs = GetTickCount64() + 100ULL;
                    }
                } else {
                    const int ch = outputChannels;
                    const int bytesPerSample = (outputBitsPerSample >= 8) ? (outputBitsPerSample / 8) : 2;
                    const size_t totalBytes = static_cast<size_t>(toWrite) * static_cast<size_t>(ch) * static_cast<size_t>(bytesPerSample);
                    const float targetGain = volumeGain_.load(std::memory_order_acquire);
                    const float gainStep = (targetGain - smoothedGain) / static_cast<float>(toWrite);

                    if (targetGain <= 0.0005f && smoothedGain <= 0.0005f) {
                        smoothedGain = 0.0f;
                        std::memset(dst, 0, totalBytes);
                    } else if (outputFloat && outputBitsPerSample == 32) {
                        float* fdst = reinterpret_cast<float*>(dst);
                        if (ch > 2) std::memset(dst, 0, totalBytes);
                        for (uint32_t i = 0; i < toWrite; ++i) {
                            smoothedGain += gainStep;
                            const float l = renderStereoFloat[static_cast<size_t>(i) * 2u] * smoothedGain;
                            const float r = renderStereoFloat[static_cast<size_t>(i) * 2u + 1u] * smoothedGain;
                            if (ch >= 2) {
                                fdst[static_cast<size_t>(i) * ch + 0] = l;
                                fdst[static_cast<size_t>(i) * ch + 1] = r;
                            } else {
                                fdst[i] = (l + r) * 0.5f;
                            }
                        }
                        smoothedGain = targetGain;
                    } else if (!outputFloat && outputBitsPerSample == 16) {
                        int16_t* sdst = reinterpret_cast<int16_t*>(dst);
                        if (ch > 2) std::memset(dst, 0, totalBytes);
                        for (uint32_t i = 0; i < toWrite; ++i) {
                            smoothedGain += gainStep;
                            const int16_t l = FloatToPcm16(renderStereoFloat[static_cast<size_t>(i) * 2u] * smoothedGain);
                            const int16_t r = FloatToPcm16(renderStereoFloat[static_cast<size_t>(i) * 2u + 1u] * smoothedGain);
                            if (ch >= 2) {
                                sdst[static_cast<size_t>(i) * ch + 0] = l;
                                sdst[static_cast<size_t>(i) * ch + 1] = r;
                            } else {
                                sdst[i] = static_cast<int16_t>((static_cast<int>(l) + static_cast<int>(r)) / 2);
                            }
                        }
                        smoothedGain = targetGain;
                    } else if (!outputFloat && outputBitsPerSample == 24) {
                        if (ch > 2) std::memset(dst, 0, totalBytes);
                        const size_t stride = static_cast<size_t>(ch) * 3u;
                        for (uint32_t i = 0; i < toWrite; ++i) {
                            smoothedGain += gainStep;
                            const float lf = std::max(-1.0f, std::min(1.0f, renderStereoFloat[static_cast<size_t>(i) * 2u] * smoothedGain));
                            const float rf = std::max(-1.0f, std::min(1.0f, renderStereoFloat[static_cast<size_t>(i) * 2u + 1u] * smoothedGain));
                            uint8_t* p = dst + static_cast<size_t>(i) * stride;
                            if (ch >= 2) {
                                const int32_t li = static_cast<int32_t>(std::lround(lf * 8388607.0f));
                                const int32_t ri = static_cast<int32_t>(std::lround(rf * 8388607.0f));
                                p[0] = static_cast<uint8_t>(li & 0xFF);
                                p[1] = static_cast<uint8_t>((li >> 8) & 0xFF);
                                p[2] = static_cast<uint8_t>((li >> 16) & 0xFF);
                                p[3] = static_cast<uint8_t>(ri & 0xFF);
                                p[4] = static_cast<uint8_t>((ri >> 8) & 0xFF);
                                p[5] = static_cast<uint8_t>((ri >> 16) & 0xFF);
                            } else {
                                const int32_t mi = static_cast<int32_t>(std::lround(((lf + rf) * 0.5f) * 8388607.0f));
                                p[0] = static_cast<uint8_t>(mi & 0xFF);
                                p[1] = static_cast<uint8_t>((mi >> 8) & 0xFF);
                                p[2] = static_cast<uint8_t>((mi >> 16) & 0xFF);
                            }
                        }
                        smoothedGain = targetGain;
                    } else if (!outputFloat && outputBitsPerSample == 32) {
                        int32_t* idst = reinterpret_cast<int32_t*>(dst);
                        if (ch > 2) std::memset(dst, 0, totalBytes);
                        for (uint32_t i = 0; i < toWrite; ++i) {
                            smoothedGain += gainStep;
                            const float lf = std::max(-1.0f, std::min(1.0f, renderStereoFloat[static_cast<size_t>(i) * 2u] * smoothedGain));
                            const float rf = std::max(-1.0f, std::min(1.0f, renderStereoFloat[static_cast<size_t>(i) * 2u + 1u] * smoothedGain));
                            const int32_t l = static_cast<int32_t>(std::llround(static_cast<double>(lf) * 2147483647.0));
                            const int32_t r = static_cast<int32_t>(std::llround(static_cast<double>(rf) * 2147483647.0));
                            if (ch >= 2) {
                                idst[static_cast<size_t>(i) * ch + 0] = l;
                                idst[static_cast<size_t>(i) * ch + 1] = r;
                            } else {
                                idst[i] = (l / 2) + (r / 2);
                            }
                        }
                        smoothedGain = targetGain;
                    } else {
                        std::memset(dst, 0, totalBytes);
                    }
                    renderClient->ReleaseBuffer(toWrite, 0);
                }
            }
        }

        // Sleep ~4ms (1ms timer active under ScopedProAudioThread), waking immediately on shutdown/reinit.
        std::unique_lock<std::mutex> rlk(ringMutex_);
        ringCv_.wait_for(rlk, std::chrono::milliseconds(4), [&]() {
            return !running_ || reinitGen_ != appliedGen;
        });
    }

    teardownDevice();
    if (SUCCEEDED(hrCo)) CoUninitialize();
}

void WasapiAdpcmPlayer::Shutdown() {
    {
        std::lock_guard<std::mutex> tlk(threadMutex_);
        {
            std::lock_guard<std::mutex> rlk(ringMutex_);
            running_ = false;
        }
        ringCv_.notify_all();
        initCv_.notify_all();
        if (playoutThread_.joinable()) {
            playoutThread_.join();
        }
    }
    {
        std::lock_guard<std::mutex> dlk(decodeMutex_);
        aacDec_.Close();
        aacErrorStreak_ = 0;
        pcmBuf_.clear();
        monoScratch_.clear();
    }
    {
        std::lock_guard<std::mutex> rlk(ringMutex_);
        jitterBuf_.Reset(48000);
        doneGen_ = reinitGen_;
        lastInitOk_ = false;
    }
}

} // namespace bobo
