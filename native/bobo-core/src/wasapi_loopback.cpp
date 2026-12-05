#include "wasapi_loopback.h"
#include "ima_adpcm.h"

#include <ksmedia.h>
#include <mmsystem.h>
#include <algorithm>
#include <cstring>

namespace bobo {

namespace {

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
    startCv_.wait_for(lk, std::chrono::milliseconds(150), [this]() { return startReady_; });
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
    std::vector<int16_t> stereoBuf;
    std::vector<uint8_t> adpcmBuf;
    std::vector<std::vector<uint8_t>> aacFrames;
    const int kChunkFrames = 480; // 10ms @ 48kHz for ADPCM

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

        int srcRate = static_cast<int>(mixFmt->nSamplesPerSec);
        int srcCh = static_cast<int>(mixFmt->nChannels);
        bool isFloat = (mixFmt->wFormatTag == WAVE_FORMAT_IEEE_FLOAT);
        if (mixFmt->wFormatTag == WAVE_FORMAT_EXTENSIBLE && mixFmt->cbSize >= 22) {
            const auto* ext = reinterpret_cast<const WAVEFORMATEXTENSIBLE*>(mixFmt);
            if (IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_IEEE_FLOAT)) isFloat = true;
        }

        REFERENCE_TIME hnsBuf = 200000; // 20ms low-latency loopback capture
        HRESULT hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, hnsBuf, 0, mixFmt, nullptr);
        if (FAILED(hr)) {
            hnsBuf = 400000; // fallback 40ms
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

        MfAacEncoder aacEnc;
        bool usingAac = false;
        if (preferAac_.load(std::memory_order_acquire)) {
            // Prefer 192 kbps AAC-LC for studio-clear PC-to-PC desktop/game/video audio; fall back to 96 kbps if rejected
            if (aacEnc.Open(srcRate, 2, 192000) || aacEnc.Open(srcRate, 2, 96000)) {
                usingAac = true;
            }
        }
        SignalStartupComplete(usingAac ? kAudioCodecAac : kAudioCodecAdpcm);

        stereoBuf.clear();
        int idleProbeTicks = 0;
        uint64_t lastActiveCheckMs = GetTickCount64();
        bool needRebind = false;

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

                bool silent = ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0) || !data;
                if (!silent && numFrames > 0) {
                    for (UINT32 f = 0; f < numFrames; ++f) {
                        int16_t sL = 0, sR = 0;
                        if (isFloat) {
                            const float* fp = reinterpret_cast<const float*>(data) + static_cast<size_t>(f) * static_cast<size_t>(srcCh);
                            float l = fp[0];
                            float r = (srcCh >= 2) ? fp[1] : l;
                            if (l > 1.0f) l = 1.0f; else if (l < -1.0f) l = -1.0f;
                            if (r > 1.0f) r = 1.0f; else if (r < -1.0f) r = -1.0f;
                            sL = static_cast<int16_t>(l * 32767.0f);
                            sR = static_cast<int16_t>(r * 32767.0f);
                        } else {
                            const int16_t* sp = reinterpret_cast<const int16_t*>(data) + static_cast<size_t>(f) * static_cast<size_t>(srcCh);
                            sL = sp[0];
                            sR = (srcCh >= 2) ? sp[1] : sL;
                        }
                        stereoBuf.push_back(sL);
                        stereoBuf.push_back(sR);
                    }

                    if (usingAac) {
                        int totalFrames = static_cast<int>(stereoBuf.size() / 2);
                        if (totalFrames > 0) {
                            if (aacEnc.PushPcm(stereoBuf.data(), totalFrames, aacFrames)) {
                                for (const auto& pkt : aacFrames) {
                                    if (callback_ && !pkt.empty()) {
                                        callback_(pkt.data(), static_cast<int32_t>(pkt.size()), srcRate, 2, 1024, userCtx_);
                                    }
                                }
                            }
                            stereoBuf.clear();
                        }
                    } else {
                        while (static_cast<int>(stereoBuf.size() / 2) >= kChunkFrames) {
                            ImaAdpcmCodec::EncodeStereo(stereoBuf.data(), kChunkFrames, adpcmBuf);
                            if (callback_ && !adpcmBuf.empty()) {
                                callback_(adpcmBuf.data(), static_cast<int32_t>(adpcmBuf.size()), srcRate, 2, kChunkFrames, userCtx_);
                            }
                            stereoBuf.erase(stereoBuf.begin(), stereoBuf.begin() + static_cast<ptrdiff_t>(kChunkFrames * 2));
                        }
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

// ==================== Client WASAPI ADPCM Player ====================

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
    volumeGain_.store(gain);
}

bool WasapiAdpcmPlayer::Initialize(int sampleRate, int channels) {
    std::lock_guard<std::mutex> lk(mutex_);
    return InitializeLocked(sampleRate, channels);
}

bool WasapiAdpcmPlayer::InitializeLocked(int sampleRate, int channels) {
    ShutdownLocked();
    if (sampleRate <= 0) sampleRate = 48000;
    if (channels <= 0) channels = 2;

    HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    bool needUninit = SUCCEEDED(hrCo);
    auto uninitGuard = [&]() {
        if (needUninit) {
            CoUninitialize();
            needUninit = false;
        }
    };

    if (FAILED(CoCreateInstance(kClsidMmDevEnum, nullptr, CLSCTX_ALL, kIidMmDevEnum,
                                reinterpret_cast<void**>(deviceEnum_.ReleaseAndGetAddressOf())))) {
        ShutdownLocked();
        uninitGuard();
        return false;
    }
    if (FAILED(deviceEnum_->GetDefaultAudioEndpoint(eRender, eConsole, device_.ReleaseAndGetAddressOf()))) {
        ShutdownLocked();
        uninitGuard();
        return false;
    }
    if (FAILED(device_->Activate(kIidAudioClient, CLSCTX_ALL, nullptr,
                                 reinterpret_cast<void**>(audioClient_.ReleaseAndGetAddressOf())))) {
        ShutdownLocked();
        uninitGuard();
        return false;
    }
    activeDeviceId_ = GetMmDeviceIdString(device_.Get());
    defaultRenderChanged_.store(false, std::memory_order_release);
    if (!notifyClient_) {
        auto* nc = new DefaultRenderDeviceNotifyClient(defaultRenderChanged_);
        if (SUCCEEDED(deviceEnum_->RegisterEndpointNotificationCallback(nc))) {
            notifyClient_ = nc;
        } else {
            nc->Release();
        }
    }

    WAVEFORMATEX* mixFmt = nullptr;
    if (FAILED(audioClient_->GetMixFormat(&mixFmt)) || !mixFmt) {
        ShutdownLocked();
        uninitGuard();
        return false;
    }

    int mixCh = 2;
    bool mixFloat = false;
    int mixBits = 16;
    InspectWaveFormat(mixFmt, mixCh, mixFloat, mixBits);

    WAVEFORMATEX desired = {};
    desired.wFormatTag = mixFloat ? WAVE_FORMAT_IEEE_FLOAT : WAVE_FORMAT_PCM;
    desired.nChannels = static_cast<WORD>(mixCh >= 2 ? 2 : 1);
    desired.nSamplesPerSec = static_cast<DWORD>(sampleRate);
    desired.wBitsPerSample = mixFloat ? 32 : 16;
    desired.nBlockAlign = static_cast<WORD>(desired.nChannels * (desired.wBitsPerSample / 8));
    desired.nAvgBytesPerSec = desired.nSamplesPerSec * desired.nBlockAlign;

    WAVEFORMATEX* closest = nullptr;
    HRESULT supHr = audioClient_->IsFormatSupported(AUDCLNT_SHAREMODE_SHARED, &desired, &closest);
    const WAVEFORMATEX* useFmt = (supHr == S_OK) ? &desired : (closest ? closest : mixFmt);
    InspectWaveFormat(useFmt, outputChannels_, outputFloat_, outputBitsPerSample_);

    REFERENCE_TIME hnsDur = 400000; // 40ms low-latency bounded render buffer
    DWORD initFlags = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
    HRESULT hr = audioClient_->Initialize(AUDCLNT_SHAREMODE_SHARED, initFlags, hnsDur, 0, useFmt, nullptr);
    if (FAILED(hr)) {
        hnsDur = 600000;
        hr = audioClient_->Initialize(AUDCLNT_SHAREMODE_SHARED, initFlags, hnsDur, 0, useFmt, nullptr);
    }
    if (FAILED(hr)) {
        // Fallback directly to endpoint mixFmt and refresh actual channel/bit/float metadata so we never overrun dst
        InspectWaveFormat(mixFmt, outputChannels_, outputFloat_, outputBitsPerSample_);
        hr = audioClient_->Initialize(AUDCLNT_SHAREMODE_SHARED, 0, hnsDur, 0, mixFmt, nullptr);
    }
    if (closest) CoTaskMemFree(closest);
    CoTaskMemFree(mixFmt);

    if (FAILED(hr) ||
        outputChannels_ <= 0 ||
        FAILED(audioClient_->GetBufferSize(&bufferFrameCount_)) ||
        FAILED(audioClient_->GetService(kIidAudioRenderClient, reinterpret_cast<void**>(renderClient_.ReleaseAndGetAddressOf()))) ||
        FAILED(audioClient_->Start())) {
        ShutdownLocked();
        uninitGuard();
        return false;
    }

    activeRate_ = sampleRate;
    active_ = true;
    hadDiscontinuity_ = true;
    highWaterStreak_ = 0;
    uninitGuard();
    return true;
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

void WasapiAdpcmPlayer::PlayAdpcm(const uint8_t* adpcmData, int len, int sampleRate, int channels) {
    std::lock_guard<std::mutex> lk(mutex_);
    if (!adpcmData || len < 9) return;
    if (sampleRate <= 0) sampleRate = 48000;
    bool deviceHotSwitched = false;
    if (active_ && defaultRenderChanged_.exchange(false, std::memory_order_acq_rel) && deviceEnum_) {
        Microsoft::WRL::ComPtr<IMMDevice> curDev;
        if (SUCCEEDED(deviceEnum_->GetDefaultAudioEndpoint(eRender, eConsole, curDev.GetAddressOf()))) {
            std::wstring curId = GetMmDeviceIdString(curDev.Get());
            if (!curId.empty() && curId != activeDeviceId_) deviceHotSwitched = true;
        }
    }
    if (!active_ || activeRate_ != sampleRate || deviceHotSwitched) {
        if (!InitializeLocked(sampleRate, channels)) return;
    }

    if (!ImaAdpcmCodec::DecodeStereo(adpcmData, len, pcmBuf_) || pcmBuf_.empty()) return;
    uint32_t frames = static_cast<uint32_t>(pcmBuf_.size() / 2);
    RenderPcmStereoLocked(pcmBuf_.data(), frames);
}

void WasapiAdpcmPlayer::PlayAac(const uint8_t* aacData, int len, int sampleRate, int channels) {
    std::lock_guard<std::mutex> lk(mutex_);
    if (!aacData || len < 7) return;
    if (sampleRate <= 0) sampleRate = 48000;
    int ch = channels > 0 ? channels : 2;
    bool deviceHotSwitched = false;
    if (active_ && defaultRenderChanged_.exchange(false, std::memory_order_acq_rel) && deviceEnum_) {
        Microsoft::WRL::ComPtr<IMMDevice> curDev;
        if (SUCCEEDED(deviceEnum_->GetDefaultAudioEndpoint(eRender, eConsole, curDev.GetAddressOf()))) {
            std::wstring curId = GetMmDeviceIdString(curDev.Get());
            if (!curId.empty() && curId != activeDeviceId_) deviceHotSwitched = true;
        }
    }
    if (!active_ || activeRate_ != sampleRate || deviceHotSwitched) {
        if (!InitializeLocked(sampleRate, ch)) return;
    }
    if (!aacDec_.IsOpen() || aacDec_.SampleRate() != sampleRate || aacDec_.Channels() != ch) {
        if (!aacDec_.Open(sampleRate, ch)) return;
    }
    if (!aacDec_.DecodeAdts(aacData, len, pcmBuf_) || pcmBuf_.empty()) return;
    uint32_t frames = static_cast<uint32_t>(pcmBuf_.size() / static_cast<size_t>(ch));
    if (ch == 1) {
        // Upsample mono to stereo interleaved for shared renderer
        std::vector<int16_t> stereo(frames * 2);
        for (uint32_t i = 0; i < frames; ++i) {
            stereo[i * 2] = pcmBuf_[i];
            stereo[i * 2 + 1] = pcmBuf_[i];
        }
        RenderPcmStereoLocked(stereo.data(), frames);
    } else {
        RenderPcmStereoLocked(pcmBuf_.data(), frames);
    }
}

void WasapiAdpcmPlayer::RenderPcmStereoLocked(const int16_t* pcmStereo, uint32_t frames) {
    if (!pcmStereo || frames == 0 || !audioClient_ || !renderClient_) return;
    UINT32 padding = 0;
    HRESULT padHr = audioClient_->GetCurrentPadding(&padding);
    if (FAILED(padHr)) {
        if (padHr == AUDCLNT_E_DEVICE_INVALIDATED) ShutdownLocked();
        return;
    }
    if (padding == 0) {
        hadDiscontinuity_ = true;
        highWaterStreak_ = 0;
    }
    if (padding + frames > bufferFrameCount_) {
        hadDiscontinuity_ = true;
        highWaterStreak_ = 0;
        return; // drop overflow burst and ramp smoothly on next frame to avoid clicks
    }

    const int16_t* srcPcm = pcmStereo;
    bool usingSmoothBuf = false;
    const uint32_t highWaterFrames = activeRate_ > 0
        ? static_cast<uint32_t>((static_cast<uint64_t>(activeRate_) * 28ULL) / 1000ULL)
        : 1344u;
    if (padding > highWaterFrames && frames >= 64u) {
        ++highWaterStreak_;
        if (highWaterStreak_ >= 3) {
            uint32_t compressedFrames = 0;
            SmoothTimeCompressStereo(pcmStereo, frames, smoothBuf_, compressedFrames);
            if (compressedFrames > 0 && padding + compressedFrames <= bufferFrameCount_) {
                srcPcm = smoothBuf_.data();
                frames = compressedFrames;
                usingSmoothBuf = true;
            }
        }
    } else if (padding < (highWaterFrames * 2u) / 3u) {
        highWaterStreak_ = 0;
    }

    if (hadDiscontinuity_) {
        if (!usingSmoothBuf) {
            smoothBuf_.assign(srcPcm, srcPcm + static_cast<size_t>(frames) * 2u);
            srcPcm = smoothBuf_.data();
        }
        uint32_t rampFrames = activeRate_ > 0
            ? static_cast<uint32_t>((static_cast<uint64_t>(activeRate_) * 3ULL) / 1000ULL)
            : 144u;
        ApplyFadeInRampStereo(smoothBuf_.data(), frames, std::max<uint32_t>(32u, rampFrames));
        hadDiscontinuity_ = false;
    }

    BYTE* dst = nullptr;
    HRESULT bufHr = renderClient_->GetBuffer(frames, &dst);
    if (FAILED(bufHr) || !dst) {
        if (bufHr == AUDCLNT_E_DEVICE_INVALIDATED) ShutdownLocked();
        return;
    }

    const int ch = outputChannels_;
    const int bytesPerSample = (outputBitsPerSample_ >= 8) ? (outputBitsPerSample_ / 8) : 2;
    const size_t totalBytes = static_cast<size_t>(frames) * static_cast<size_t>(ch) * static_cast<size_t>(bytesPerSample);

    float gain = volumeGain_.load();
    if (gain <= 0.001f) {
        std::memset(dst, 0, totalBytes);
    } else if (outputFloat_ && outputBitsPerSample_ == 32) {
        float* fdst = reinterpret_cast<float*>(dst);
        if (ch > 2) std::memset(dst, 0, totalBytes);
        for (uint32_t i = 0; i < frames; ++i) {
            float l = (static_cast<float>(srcPcm[i * 2]) / 32768.0f) * gain;
            float r = (static_cast<float>(srcPcm[i * 2 + 1]) / 32768.0f) * gain;
            if (ch >= 2) {
                fdst[static_cast<size_t>(i) * ch + 0] = l;
                fdst[static_cast<size_t>(i) * ch + 1] = r;
            } else {
                fdst[i] = (l + r) * 0.5f;
            }
        }
    } else if (!outputFloat_ && outputBitsPerSample_ == 16) {
        int16_t* sdst = reinterpret_cast<int16_t*>(dst);
        if (ch > 2) std::memset(dst, 0, totalBytes);
        for (uint32_t i = 0; i < frames; ++i) {
            int16_t l = static_cast<int16_t>(static_cast<float>(srcPcm[i * 2]) * gain);
            int16_t r = static_cast<int16_t>(static_cast<float>(srcPcm[i * 2 + 1]) * gain);
            if (ch >= 2) {
                sdst[static_cast<size_t>(i) * ch + 0] = l;
                sdst[static_cast<size_t>(i) * ch + 1] = r;
            } else {
                sdst[i] = static_cast<int16_t>((static_cast<int>(l) + static_cast<int>(r)) / 2);
            }
        }
    } else if (!outputFloat_ && outputBitsPerSample_ == 32) {
        int32_t* idst = reinterpret_cast<int32_t*>(dst);
        if (ch > 2) std::memset(dst, 0, totalBytes);
        for (uint32_t i = 0; i < frames; ++i) {
            int32_t l = static_cast<int32_t>(static_cast<float>(srcPcm[i * 2]) * gain) << 16;
            int32_t r = static_cast<int32_t>(static_cast<float>(srcPcm[i * 2 + 1]) * gain) << 16;
            if (ch >= 2) {
                idst[static_cast<size_t>(i) * ch + 0] = l;
                idst[static_cast<size_t>(i) * ch + 1] = r;
            } else {
                idst[i] = (l / 2) + (r / 2);
            }
        }
    } else {
        std::memset(dst, 0, totalBytes);
    }
    renderClient_->ReleaseBuffer(frames, 0);
}

void WasapiAdpcmPlayer::ShutdownLocked() {
    active_ = false;
    activeRate_ = 0;
    bufferFrameCount_ = 0;
    hadDiscontinuity_ = true;
    highWaterStreak_ = 0;
    activeDeviceId_.clear();
    defaultRenderChanged_.store(false, std::memory_order_release);
    aacDec_.Close();
    if (audioClient_) {
        audioClient_->Stop();
    }
    if (deviceEnum_ && notifyClient_) {
        deviceEnum_->UnregisterEndpointNotificationCallback(notifyClient_);
    }
    if (notifyClient_) {
        notifyClient_->Release();
        notifyClient_ = nullptr;
    }
    renderClient_.Reset();
    audioClient_.Reset();
    device_.Reset();
    deviceEnum_.Reset();
}

void WasapiAdpcmPlayer::Shutdown() {
    std::lock_guard<std::mutex> lk(mutex_);
    ShutdownLocked();
}

} // namespace bobo
