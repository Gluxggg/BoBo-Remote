#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <audioclient.h>
#include <endpointvolume.h>
#include <mmdeviceapi.h>
#include <wrl/client.h>

#include "bobo_core.h"
#include "mf_audio_aac.h"

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <map>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

namespace bobo {

// Phase-continuous anti-aliased stereo resampler (normalizes 96kHz/192kHz/32kHz loopback devices to canonical 48kHz).
class StereoResampler {
public:
    void Reset(int srcRate, int dstRate);
    void Process(const int16_t* inStereo, uint32_t inFrames, std::vector<int16_t>& outStereo);

private:
    int srcRate_ = 48000;
    int dstRate_ = 48000;
    double srcPos_ = 0.0;
    std::vector<int16_t> hist_;
};

// Adaptive stereo PCM jitter buffer with continuous-phase drift/rate resampling & click-free fade-in/fade-out PLC.
class AudioJitterBuffer {
public:
    explicit AudioJitterBuffer(int inputRate = 48000);

    void Reset(int inputRate);
    void PushStereo(const int16_t* pcmStereo, uint32_t frames, int inputRate, double nowMs);
    void PullRenderStereo(float* outStereoFloat, uint32_t outFrames, int renderRate, double nowMs);

    int InputRate() const { return inputRate_; }
    uint32_t BufferedFrames() const { return count_; }
    double BufferedMs() const { return inputRate_ > 0 ? (static_cast<double>(count_) * 1000.0 / static_cast<double>(inputRate_)) : 0.0; }
    double TargetBufferMs() const { return ringTargetMs_; }
    double JitterMs() const { return jitterMs_; }
    uint64_t OverflowTrims() const { return overflowTrims_; }
    uint64_t UnderrunCount() const { return underrunCount_; }
    bool IsPriming() const { return priming_; }

private:
    void ReadFrameAt(uint32_t offset, float& outL, float& outR) const;

    int inputRate_ = 48000;
    uint32_t capacity_ = 24000; // 500ms @ 48kHz
    std::vector<int16_t> ring_;
    uint32_t readIdx_ = 0;
    uint32_t writeIdx_ = 0;
    uint32_t count_ = 0;

    bool priming_ = true;
    bool needFadeIn_ = true;
    double fracPos_ = 0.0;
    double driftRatio_ = 1.0;
    double jitterMs_ = 0.0;
    double ringTargetMs_ = 28.0; // + ~22ms WASAPI HW cushion => ~50ms clean LAN, up to ~160ms jittery WAN
    double lastPushMs_ = 0.0;
    double firstPrimingPushMs_ = 0.0;

    uint32_t fadeInPos_ = 0;
    uint32_t fadeInTotal_ = 0;
    uint32_t underrunFadePos_ = 0;
    uint32_t underrunFadeTotal_ = 0;
    float lastL_ = 0.0f;
    float lastR_ = 0.0f;

    uint64_t overflowTrims_ = 0;
    uint64_t underrunCount_ = 0;
};

// Host-side WASAPI Loopback system audio capture -> stereo 44.1/48kHz AAC-LC (ADTS) or IMA-ADPCM + safe host speaker mute/restore.
class WasapiLoopbackCapturer {
public:
    WasapiLoopbackCapturer() = default;
    ~WasapiLoopbackCapturer();

    bool Start(bool muteSpeakers, BoBoAudioFrameCallback cb, void* userCtx);
    bool Start(bool muteSpeakers, bool preferAac, BoBoAudioFrameCallback cb, void* userCtx);
    void SetMuteSpeakers(bool mute);
    void SetRestoreMuteOnStop(bool restore);
    bool RestoreMuteOnStop() const;
    void Stop();
    int ActiveCodec() const { return activeCodec_.load(std::memory_order_acquire); }

    // Converts float/16/24/32-bit mono/stereo/5.1/7.1 WASAPI mix frames to stereo 16-bit PCM with dialogue-preserving downmix.
    static void ConvertMixFramesToStereoPcm16(
        const uint8_t* rawData,
        uint32_t frameCount,
        int channels,
        int bitsPerSample,
        bool isFloat,
        uint32_t channelMask,
        std::vector<int16_t>& outStereo);

private:
    void CaptureLoop();
    void ApplySpeakerMute(bool mute);
    void SignalStartupComplete(int codecId);

    std::atomic<bool> running_{ false };
    std::atomic<bool> desiredMute_{ false };
    std::atomic<bool> restoreMuteOnStop_{ true };
    std::atomic<bool> preferAac_{ false };
    std::atomic<int> activeCodec_{ kAudioCodecAdpcm };
    std::mutex startMutex_;
    std::condition_variable startCv_;
    bool startReady_ = false;
    std::map<std::wstring, BOOL> savedDeviceMuteStates_;
    std::mutex muteMutex_;

    BoBoAudioFrameCallback callback_ = nullptr;
    void* userCtx_ = nullptr;
    std::thread worker_;
};

// Client-side WASAPI low-latency audio player with dedicated Pro Audio playout thread & adaptive jitter buffer.
class WasapiAdpcmPlayer {
public:
    WasapiAdpcmPlayer() = default;
    ~WasapiAdpcmPlayer();

    bool Initialize(int sampleRate, int channels);
    void PlayAdpcm(const uint8_t* adpcmData, int len, int sampleRate, int channels);
    void PlayAac(const uint8_t* aacData, int len, int sampleRate, int channels);
    void SetVolume(float gain);
    void Shutdown();

    static void SmoothTimeCompressStereo(const int16_t* src, uint32_t inFrames, std::vector<int16_t>& outStereo, uint32_t& outFrames);
    static void ApplyFadeInRampStereo(int16_t* pcmStereo, uint32_t frames, uint32_t rampFrames);

private:
    void EnsurePlayoutThreadStarted();
    void PushDecodedStereo(const int16_t* pcmStereo, uint32_t frames, int sampleRate, int channels);
    void PlayoutLoop();

    // Decode-side state (network caller thread, never touches WASAPI COM)
    std::mutex decodeMutex_;
    MfAacDecoder aacDec_;
    int aacErrorStreak_ = 0;
    std::vector<int16_t> pcmBuf_;
    std::vector<int16_t> monoScratch_;

    // Thread lifecycle coordination
    std::mutex threadMutex_;
    std::thread playoutThread_;

    // Shared ring & control state between network ingress and dedicated WASAPI playout thread
    std::mutex ringMutex_;
    std::condition_variable ringCv_;
    std::condition_variable initCv_;
    AudioJitterBuffer jitterBuf_;
    bool running_ = false;
    int desiredInputRate_ = 48000;
    int desiredChannels_ = 2;
    uint64_t reinitGen_ = 0;
    uint64_t doneGen_ = 0;
    bool lastInitOk_ = false;

    std::atomic<float> volumeGain_{ 1.0f };
};

} // namespace bobo
