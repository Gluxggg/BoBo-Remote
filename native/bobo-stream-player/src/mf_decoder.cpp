#include "mf_decoder.h"

#include <codecapi.h>
#include <strmif.h>
#include <mferror.h>
#include <wmcodecdsp.h>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstring>
#include <mutex>

namespace bobo {

class DecoderAsyncEventCallback final : public IMFAsyncCallback {
public:
    DecoderAsyncEventCallback(IMFMediaEventGenerator* gen, std::shared_ptr<DecoderAsyncEventState> state)
        : gen_(gen), state_(std::move(state)) {}

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IMFAsyncCallback) {
            *ppv = static_cast<IMFAsyncCallback*>(this);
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
    STDMETHODIMP GetParameters(DWORD* pdwFlags, DWORD* pdwQueue) override {
        if (pdwFlags) *pdwFlags = 0;
        if (pdwQueue) *pdwQueue = MFASYNC_CALLBACK_QUEUE_MULTITHREADED;
        return S_OK;
    }
    STDMETHODIMP Invoke(IMFAsyncResult* pAsyncResult) override {
        if (!gen_ || !state_) return S_OK;
        Microsoft::WRL::ComPtr<IMFMediaEvent> ev;
        HRESULT hr = gen_->EndGetEvent(pAsyncResult, ev.GetAddressOf());
        bool rearm = false;
        {
            std::lock_guard<std::mutex> lk(state_->mtx);
            if (!state_->closed) {
                if (FAILED(hr) || !ev) {
                    state_->fatalError = true;
                } else {
                    MediaEventType met = MEUnknown;
                    if (SUCCEEDED(ev->GetType(&met))) {
                        if (met == METransformNeedInput) {
                            ++state_->needInput;
                        } else if (met == METransformHaveOutput) {
                            ++state_->haveOutput;
                        } else if (met == MEError) {
                            state_->fatalError = true;
                        }
                    }
                    rearm = !state_->fatalError;
                }
            }
        }
        state_->cv.notify_all();
        if (rearm) {
            if (FAILED(gen_->BeginGetEvent(this, nullptr))) {
                std::lock_guard<std::mutex> lk(state_->mtx);
                state_->fatalError = true;
                state_->cv.notify_all();
            }
        }
        return S_OK;
    }

private:
    ~DecoderAsyncEventCallback() = default;
    std::atomic<long> refCount_{ 1 };
    Microsoft::WRL::ComPtr<IMFMediaEventGenerator> gen_;
    std::shared_ptr<DecoderAsyncEventState> state_;
};

static HRESULT EnsureDecoderMfStartupOnce() {
    static std::once_flag mfInitOnce;
    static HRESULT mfInitHr = E_FAIL;
    std::call_once(mfInitOnce, []() {
        mfInitHr = MFStartup(MF_VERSION, MFSTARTUP_LITE);
    });
    return mfInitHr;
}

static std::string WideToUtf8Mf(const wchar_t* wstr) {
    if (!wstr || !*wstr) return std::string();
    int len = WideCharToMultiByte(CP_UTF8, 0, wstr, -1, nullptr, 0, nullptr, nullptr);
    if (len <= 1) return std::string();
    std::string result(static_cast<size_t>(len - 1), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wstr, -1, &result[0], len, nullptr, nullptr);
    return result;
}

static std::string FormatMfHr(const char* label, HRESULT hr) {
    char buf[160];
    std::snprintf(buf, sizeof(buf), "%s (HRESULT=0x%08lX)", label, static_cast<unsigned long>(hr));
    return std::string(buf);
}

static std::vector<std::string> EnumMftNames(const GUID& subtype, UINT32 flags) {
    std::vector<std::string> names;
    MFT_REGISTER_TYPE_INFO inType = { MFMediaType_Video, subtype };
    IMFActivate** activates = nullptr;
    UINT32 count = 0;
    HRESULT hr = MFTEnumEx(MFT_CATEGORY_VIDEO_DECODER, flags, &inType, nullptr, &activates, &count);
    if (SUCCEEDED(hr) && activates) {
        for (UINT32 i = 0; i < count; ++i) {
            wchar_t* friendly = nullptr;
            UINT32 cch = 0;
            if (SUCCEEDED(activates[i]->GetAllocatedString(MFT_FRIENDLY_NAME_Attribute, &friendly, &cch)) && friendly) {
                names.push_back(WideToUtf8Mf(friendly));
                CoTaskMemFree(friendly);
            } else {
                names.push_back("Unnamed Video Decoder MFT");
            }
            activates[i]->Release();
        }
        CoTaskMemFree(activates);
    }
    return names;
}

MfHardwareDecoder::~MfHardwareDecoder() {
    CloseCodec();
    dxgiManager_.Reset();
    mfStarted_ = false;
}

void MfHardwareDecoder::StartAsyncEventPump() {
    StopAsyncEventPump();
    if (!isAsync_ || !eventGen_) return;
    asyncState_ = std::make_shared<DecoderAsyncEventState>();
    asyncCb_.Attach(new DecoderAsyncEventCallback(eventGen_.Get(), asyncState_));
    if (FAILED(eventGen_->BeginGetEvent(asyncCb_.Get(), nullptr))) {
        asyncCb_.Reset();
        asyncState_.reset();
    }
}

void MfHardwareDecoder::StopAsyncEventPump() {
    if (asyncState_) {
        {
            std::lock_guard<std::mutex> lk(asyncState_->mtx);
            asyncState_->closed = true;
        }
        asyncState_->cv.notify_all();
        asyncState_.reset();
    }
    asyncCb_.Reset();
}

void MfHardwareDecoder::CloseCodec() {
    StopAsyncEventPump();
    if (decoder_) {
        decoder_->ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0);
        decoder_->ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, 0);
        Microsoft::WRL::ComPtr<IMFShutdown> sd;
        if (isAsync_ && SUCCEEDED(decoder_.As(&sd)) && sd) {
            sd->Shutdown();
        }
        decoder_.Reset();
    }
    eventGen_.Reset();
    isAsync_ = false;
    submittedAwaitingOutput_ = false;
    pendingInputs_ = 0;
    pendingOutputs_ = 0;
    activeDecoderName_.clear();
}

void MfHardwareDecoder::Flush() {
    if (decoder_) {
        decoder_->ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, 0);
        if (isAsync_) {
            if (asyncState_) {
                std::lock_guard<std::mutex> lk(asyncState_->mtx);
                asyncState_->needInput = 0;
                asyncState_->haveOutput = 0;
                asyncState_->fatalError = false;
            }
            pendingInputs_ = 0;
            pendingOutputs_ = 0;
            submittedAwaitingOutput_ = false;
            decoder_->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);
            if (!asyncState_) {
                PumpAsyncEvents();
            }
        }
    }
}

void MfHardwareDecoder::PumpAsyncEvents() {
    if (!isAsync_ || !eventGen_) return;
    for (int iter = 0; iter < 64; ++iter) {
        Microsoft::WRL::ComPtr<IMFMediaEvent> ev;
        HRESULT hr = eventGen_->GetEvent(MF_EVENT_FLAG_NO_WAIT, ev.GetAddressOf());
        if (hr == MF_E_NO_EVENTS_AVAILABLE || FAILED(hr) || !ev) break;
        MediaEventType met = MEUnknown;
        if (FAILED(ev->GetType(&met))) continue;
        if (met == METransformNeedInput) {
            ++pendingInputs_;
        } else if (met == METransformHaveOutput) {
            ++pendingOutputs_;
        }
    }
}

bool MfHardwareDecoder::Initialize(ID3D11Device* d3dDevice, std::string& outError) {
    HRESULT hr = S_OK;
    if (!mfStarted_) {
        hr = EnsureDecoderMfStartupOnce();
        if (FAILED(hr)) {
            outError = FormatMfHr("MFStartup failed", hr);
            return false;
        }
        mfStarted_ = true;
    }

    hr = MFCreateDXGIDeviceManager(&resetToken_, dxgiManager_.ReleaseAndGetAddressOf());
    if (FAILED(hr)) {
        outError = FormatMfHr("MFCreateDXGIDeviceManager failed", hr);
        return false;
    }

    if (d3dDevice) {
        hr = dxgiManager_->ResetDevice(d3dDevice, resetToken_);
        if (FAILED(hr)) {
            outError = FormatMfHr("IMFDXGIDeviceManager::ResetDevice failed", hr);
            return false;
        }
    }
    return true;
}

DecoderProbeResult MfHardwareDecoder::ProbeHardwareDecoders() const {
    DecoderProbeResult res;
    res.dxgiManagerReady = (dxgiManager_ != nullptr);
    const UINT32 syncFlags = MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_SORTANDFILTER;
    const UINT32 hwFlags = MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER;

    res.h264Decoders = EnumMftNames(MFVideoFormat_H264, syncFlags);
    if (res.h264Decoders.empty()) {
        res.h264Decoders = EnumMftNames(MFVideoFormat_H264, hwFlags);
    }
    res.h264HwAvailable = !res.h264Decoders.empty();

    res.hevcDecoders = EnumMftNames(MFVideoFormat_HEVC, syncFlags);
    if (res.hevcDecoders.empty()) {
        res.hevcDecoders = EnumMftNames(MFVideoFormat_HEVC, hwFlags);
    }
    res.hevcHwAvailable = !res.hevcDecoders.empty();

    return res;
}

bool MfHardwareDecoder::NegotiateNv12Output() {
    if (!decoder_) return false;
    for (DWORD idx = 0; ; ++idx) {
        Microsoft::WRL::ComPtr<IMFMediaType> outMt;
        HRESULT hr = decoder_->GetOutputAvailableType(0, idx, outMt.GetAddressOf());
        if (hr == MF_E_NO_MORE_TYPES || FAILED(hr)) break;
        GUID outSub = GUID_NULL;
        if (SUCCEEDED(outMt->GetGUID(MF_MT_SUBTYPE, &outSub)) && outSub == MFVideoFormat_NV12) {
            if (SUCCEEDED(decoder_->SetOutputType(0, outMt.Get(), 0))) {
                UINT32 w = 0, h = 0;
                if (SUCCEEDED(MFGetAttributeSize(outMt.Get(), MF_MT_FRAME_SIZE, &w, &h)) && w > 0 && h > 0) {
                    surfaceWidth_ = w;
                    surfaceHeight_ = h;
                } else {
                    if (surfaceWidth_ == 0) surfaceWidth_ = outWidth_;
                    if (surfaceHeight_ == 0) surfaceHeight_ = outHeight_;
                }

                // Crop macroblock/CTU decoder padding (e.g. 1920x1088 -> 1920x1080, 2560x1472 -> 2560x1440)
                MFVideoArea area = {};
                UINT32 cbArea = 0;
                bool gotAperture = SUCCEEDED(outMt->GetBlob(MF_MT_MINIMUM_DISPLAY_APERTURE,
                                                            reinterpret_cast<UINT8*>(&area), sizeof(area), &cbArea)) &&
                                   cbArea == sizeof(MFVideoArea);
                if (!gotAperture) {
                    cbArea = 0;
                    gotAperture = SUCCEEDED(outMt->GetBlob(MF_MT_GEOMETRIC_APERTURE,
                                                           reinterpret_cast<UINT8*>(&area), sizeof(area), &cbArea)) &&
                                  cbArea == sizeof(MFVideoArea);
                }
                if (gotAperture && area.Area.cx > 0 && area.Area.cy > 0 &&
                    static_cast<uint32_t>(area.Area.cx) <= surfaceWidth_ &&
                    static_cast<uint32_t>(area.Area.cy) <= surfaceHeight_) {
                    outWidth_ = static_cast<uint32_t>(area.Area.cx);
                    outHeight_ = static_cast<uint32_t>(area.Area.cy);
                } else {
                    outWidth_ = (targetWidth_ > 0 && targetWidth_ <= surfaceWidth_) ? targetWidth_ : surfaceWidth_;
                    outHeight_ = (targetHeight_ > 0 && targetHeight_ <= surfaceHeight_) ? targetHeight_ : surfaceHeight_;
                }

                UINT32 stride = 0;
                if (SUCCEEDED(outMt->GetUINT32(MF_MT_DEFAULT_STRIDE, &stride)) && stride > 0) {
                    outStride_ = stride;
                } else {
                    outStride_ = surfaceWidth_ > 0 ? surfaceWidth_ : outWidth_;
                }
                MFT_OUTPUT_STREAM_INFO info = {};
                if (SUCCEEDED(decoder_->GetOutputStreamInfo(0, &info))) {
                    mftProvidesSamples_ = ((info.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0);
                    minOutputSampleSize_ = info.cbSize;
                }
                return true;
            }
        }
    }
    return false;
}

bool MfHardwareDecoder::OpenCodec(VideoCodec codec, uint32_t width, uint32_t height, std::string& outError) {
    if (!mfStarted_ || !dxgiManager_) {
        outError = "Media Foundation decoder not initialized";
        return false;
    }

    CloseCodec();
    targetWidth_ = width;
    targetHeight_ = height;
    surfaceWidth_ = width;
    surfaceHeight_ = height;
    outWidth_ = width;
    outHeight_ = height;
    outStride_ = width;

    const GUID subtype = (codec == VideoCodec::HEVC) ? MFVideoFormat_HEVC : MFVideoFormat_H264;
    MFT_REGISTER_TYPE_INFO inType = { MFMediaType_Video, subtype };

    auto tryActivateCandidate = [&](IMFActivate* act, bool allowAsync) -> bool {
        if (!act) return false;
        Microsoft::WRL::ComPtr<IMFTransform> candidate;
        if (FAILED(act->ActivateObject(IID_PPV_ARGS(candidate.GetAddressOf()))) || !candidate) {
            return false;
        }
        UINT32 isAsync = 0;
        Microsoft::WRL::ComPtr<IMFAttributes> mftAttrs;
        bool hasAttrs = SUCCEEDED(candidate->GetAttributes(mftAttrs.GetAddressOf())) && mftAttrs;
        bool asyncMode = (hasAttrs && SUCCEEDED(mftAttrs->GetUINT32(MF_TRANSFORM_ASYNC, &isAsync)) && isAsync != 0);
        Microsoft::WRL::ComPtr<IMFMediaEventGenerator> evGen;
        if (asyncMode) {
            if (!allowAsync || !hasAttrs ||
                FAILED(mftAttrs->SetUINT32(MF_TRANSFORM_ASYNC_UNLOCK, TRUE)) ||
                FAILED(candidate.As(&evGen)) || !evGen) {
                candidate.Reset();
                act->ShutdownObject();
                return false;
            }
        }
        if (hasAttrs) {
            mftAttrs->SetUINT32(CODECAPI_AVLowLatencyMode, TRUE);
            mftAttrs->SetUINT32(MF_LOW_LATENCY, TRUE);
        }

        decoder_ = candidate;
        eventGen_ = evGen;
        isAsync_ = asyncMode;
        pendingInputs_ = 0;
        pendingOutputs_ = 0;
        submittedAwaitingOutput_ = false;

        // Bind D3D11VA DXGI Device Manager (ignore failure on pure software fallback)
        decoder_->ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, reinterpret_cast<ULONG_PTR>(dxgiManager_.Get()));

        // Enforce low-latency decoding via ICodecAPI (in addition to IMFAttributes)
        Microsoft::WRL::ComPtr<ICodecAPI> decCodecApi;
        if (SUCCEEDED(decoder_.As(&decCodecApi)) && decCodecApi) {
            VARIANT v = {};
            v.vt = VT_BOOL;
            v.boolVal = VARIANT_TRUE;
            decCodecApi->SetValue(&CODECAPI_AVLowLatencyMode, &v);
        }

        Microsoft::WRL::ComPtr<IMFMediaType> inputMt;
        if (FAILED(MFCreateMediaType(inputMt.GetAddressOf()))) {
            CloseCodec();
            act->ShutdownObject();
            return false;
        }
        inputMt->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
        inputMt->SetGUID(MF_MT_SUBTYPE, subtype);
        MFSetAttributeSize(inputMt.Get(), MF_MT_FRAME_SIZE, width, height);
        inputMt->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);

        if (FAILED(decoder_->SetInputType(0, inputMt.Get(), 0)) || !NegotiateNv12Output()) {
            CloseCodec();
            act->ShutdownObject();
            return false;
        }

        wchar_t* friendly = nullptr;
        UINT32 cch = 0;
        if (SUCCEEDED(act->GetAllocatedString(MFT_FRIENDLY_NAME_Attribute, &friendly, &cch)) && friendly) {
            activeDecoderName_ = WideToUtf8Mf(friendly);
            CoTaskMemFree(friendly);
        } else {
            activeDecoderName_ = "MF Video Decoder MFT";
        }
        if (asyncMode) {
            activeDecoderName_ += " [Async]";
        }

        if (asyncMode) {
            StartAsyncEventPump();
        }
        decoder_->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
        decoder_->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);
        if (asyncMode) {
            if (asyncState_) {
                auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(15);
                std::unique_lock<std::mutex> lk(asyncState_->mtx);
                asyncState_->cv.wait_until(lk, deadline, [&]() {
                    return asyncState_->closed || asyncState_->fatalError || asyncState_->needInput > 0;
                });
            } else {
                for (int w = 0; w < 10 && pendingInputs_ == 0; ++w) {
                    PumpAsyncEvents();
                    if (pendingInputs_ == 0) Sleep(1);
                }
            }
        }
        return true;
    };

    auto enumAndTry = [&](UINT32 enumFlags, bool allowAsync) -> bool {
        IMFActivate** activates = nullptr;
        UINT32 count = 0;
        HRESULT ehr = MFTEnumEx(MFT_CATEGORY_VIDEO_DECODER, enumFlags, &inType, nullptr, &activates, &count);
        bool ok = false;
        if (SUCCEEDED(ehr) && activates) {
            for (UINT32 i = 0; i < count; ++i) {
                if (!ok) {
                    ok = tryActivateCandidate(activates[i], allowAsync);
                }
                activates[i]->Release();
            }
            CoTaskMemFree(activates);
        }
        return ok;
    };

    // Pass 0: Synchronous/local DXVA/D3D11VA MFTs first; Pass 1: Hardware/Async MFTs (unlocks HEVC Video Extensions).
    bool activated = enumAndTry(MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_SORTANDFILTER, false);
    if (!activated) {
        activated = enumAndTry(MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_SORTANDFILTER, true);
    }

    if (!activated && codec == VideoCodec::H264) {
        Microsoft::WRL::ComPtr<IMFTransform> builtin;
        if (SUCCEEDED(CoCreateInstance(CLSID_CMSH264DecoderMFT, nullptr, CLSCTX_INPROC_SERVER,
                                       IID_PPV_ARGS(builtin.GetAddressOf()))) && builtin) {
            Microsoft::WRL::ComPtr<IMFAttributes> mftAttrs;
            if (SUCCEEDED(builtin->GetAttributes(mftAttrs.GetAddressOf())) && mftAttrs) {
                mftAttrs->SetUINT32(CODECAPI_AVLowLatencyMode, TRUE);
                mftAttrs->SetUINT32(MF_LOW_LATENCY, TRUE);
            }
            decoder_ = builtin;
            eventGen_.Reset();
            isAsync_ = false;
            pendingInputs_ = 0;
            pendingOutputs_ = 0;
            submittedAwaitingOutput_ = false;
            decoder_->ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, reinterpret_cast<ULONG_PTR>(dxgiManager_.Get()));

            Microsoft::WRL::ComPtr<ICodecAPI> decCodecApi;
            if (SUCCEEDED(decoder_.As(&decCodecApi)) && decCodecApi) {
                VARIANT v = {};
                v.vt = VT_BOOL;
                v.boolVal = VARIANT_TRUE;
                decCodecApi->SetValue(&CODECAPI_AVLowLatencyMode, &v);
            }

            Microsoft::WRL::ComPtr<IMFMediaType> inputMt;
            HRESULT hr = MFCreateMediaType(inputMt.GetAddressOf());
            if (FAILED(hr)) { CloseCodec(); outError = FormatMfHr("MFCreateMediaType failed", hr); return false; }
            inputMt->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            inputMt->SetGUID(MF_MT_SUBTYPE, subtype);
            MFSetAttributeSize(inputMt.Get(), MF_MT_FRAME_SIZE, width, height);
            inputMt->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
            hr = decoder_->SetInputType(0, inputMt.Get(), 0);
            if (FAILED(hr)) { CloseCodec(); outError = FormatMfHr("SetInputType failed", hr); return false; }
            if (!NegotiateNv12Output()) { CloseCodec(); outError = "Failed to negotiate NV12 output on MFT decoder"; return false; }
            activeDecoderName_ = "Microsoft H264 Video Decoder MFT";
            decoder_->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
            decoder_->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);
            activated = true;
        }
    }

    if (!activated || !decoder_) {
        outError = (codec == VideoCodec::HEVC)
            ? "No synchronous or async Media Foundation HEVC decoder MFT found"
            : "No synchronous or async Media Foundation H.264 decoder MFT found";
        return false;
    }

    return true;
}

bool MfHardwareDecoder::SubmitAccessUnit(const uint8_t* data, size_t size, int64_t pts100ns, std::string& outError) {
    if (!decoder_ || !data || size == 0) {
        outError = "Invalid decoder input";
        return false;
    }
    if (isAsync_) {
        if (asyncState_) {
            auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(25);
            std::unique_lock<std::mutex> lk(asyncState_->mtx);
            if (asyncState_->needInput == 0 && !asyncState_->fatalError && !asyncState_->closed) {
                asyncState_->cv.wait_until(lk, deadline, [&]() {
                    return asyncState_->closed || asyncState_->fatalError || asyncState_->needInput > 0;
                });
            }
            if (asyncState_->needInput == 0) {
                outError = asyncState_->fatalError ? "Async decoder event error" : "Async decoder input queue busy";
                return false;
            }
            --asyncState_->needInput;
        } else {
            PumpAsyncEvents();
            for (int w = 0; w < 15 && pendingInputs_ == 0; ++w) {
                Sleep(1);
                PumpAsyncEvents();
            }
            if (pendingInputs_ == 0) {
                outError = "Async decoder input queue busy";
                return false;
            }
            --pendingInputs_;
        }
    }
    DWORD reqSize = static_cast<DWORD>(size);
    // Async hardware MFTs (HEVC/H.264) may read the submitted sample buffer after ProcessInput returns, so allocate per-sample.
    Microsoft::WRL::ComPtr<IMFMediaBuffer> activeBuf;
    if (isAsync_) {
        HRESULT allocHr = MFCreateMemoryBuffer(reqSize, activeBuf.GetAddressOf());
        if (FAILED(allocHr) || !activeBuf) {
            if (asyncState_) { std::lock_guard<std::mutex> lk(asyncState_->mtx); ++asyncState_->needInput; }
            else ++pendingInputs_;
            outError = FormatMfHr("MFCreateMemoryBuffer failed", allocHr);
            return false;
        }
    } else {
        if (!inputBuf_ || inputBufCapacity_ < reqSize) {
            DWORD allocCap = reqSize < 262144u ? 262144u : reqSize;
            inputBuf_.Reset();
            HRESULT allocHr = MFCreateMemoryBuffer(allocCap, inputBuf_.GetAddressOf());
            if (FAILED(allocHr)) {
                outError = FormatMfHr("MFCreateMemoryBuffer failed", allocHr);
                return false;
            }
            inputBufCapacity_ = allocCap;
        }
        activeBuf = inputBuf_;
    }

    BYTE* dst = nullptr;
    HRESULT hr = activeBuf->Lock(&dst, nullptr, nullptr);
    if (FAILED(hr)) {
        if (isAsync_) {
            if (asyncState_) { std::lock_guard<std::mutex> lk(asyncState_->mtx); ++asyncState_->needInput; }
            else ++pendingInputs_;
        }
        outError = FormatMfHr("Buffer Lock failed", hr);
        return false;
    }
    std::memcpy(dst, data, size);
    activeBuf->Unlock();
    activeBuf->SetCurrentLength(reqSize);

    Microsoft::WRL::ComPtr<IMFSample> sample;
    hr = MFCreateSample(sample.GetAddressOf());
    if (FAILED(hr)) {
        if (isAsync_) {
            if (asyncState_) { std::lock_guard<std::mutex> lk(asyncState_->mtx); ++asyncState_->needInput; }
            else ++pendingInputs_;
        }
        outError = FormatMfHr("MFCreateSample failed", hr);
        return false;
    }
    sample->AddBuffer(activeBuf.Get());
    sample->SetSampleTime(pts100ns);

    hr = decoder_->ProcessInput(0, sample.Get(), 0);
    if (FAILED(hr)) {
        if (isAsync_) {
            if (asyncState_) { std::lock_guard<std::mutex> lk(asyncState_->mtx); ++asyncState_->needInput; }
            else ++pendingInputs_;
        }
        outError = FormatMfHr("ProcessInput failed", hr);
        return false;
    }
    if (isAsync_) submittedAwaitingOutput_ = true;
    return true;
}

bool MfHardwareDecoder::PullDecodedFrame(DecodedFrame& outFrame, bool& outNeedMoreInput) {
    outFrame = DecodedFrame{};
    outNeedMoreInput = false;
    if (!decoder_) return false;
    if (isAsync_) {
        if (asyncState_) {
            std::unique_lock<std::mutex> lk(asyncState_->mtx);
            if (asyncState_->haveOutput == 0 && submittedAwaitingOutput_ && !asyncState_->fatalError && !asyncState_->closed) {
                // Event-driven wakeup (<0.05ms): wait briefly for decoded output; if MFT immediately asks for another input,
                // allow up to 1.5ms for the GPU output event before returning need-more-input.
                auto maxWait = std::chrono::steady_clock::now() + std::chrono::milliseconds(10);
                asyncState_->cv.wait_until(lk, maxWait, [&]() {
                    return asyncState_->closed || asyncState_->fatalError ||
                           asyncState_->haveOutput > 0 || asyncState_->needInput > 0;
                });
                if (asyncState_->haveOutput == 0 && asyncState_->needInput > 0 && !asyncState_->closed && !asyncState_->fatalError) {
                    auto grace = std::chrono::steady_clock::now() + std::chrono::microseconds(1500);
                    if (grace > maxWait) grace = maxWait;
                    asyncState_->cv.wait_until(lk, grace, [&]() {
                        return asyncState_->closed || asyncState_->fatalError || asyncState_->haveOutput > 0;
                    });
                }
            }
            submittedAwaitingOutput_ = false;
            if (asyncState_->haveOutput == 0) {
                outNeedMoreInput = true;
                return false;
            }
            --asyncState_->haveOutput;
        } else {
            PumpAsyncEvents();
            if (pendingOutputs_ == 0 && submittedAwaitingOutput_) {
                for (int w = 0; w < 8 && pendingOutputs_ == 0; ++w) {
                    Sleep(1);
                    PumpAsyncEvents();
                }
            }
            submittedAwaitingOutput_ = false;
            if (pendingOutputs_ == 0) {
                outNeedMoreInput = true;
                return false;
            }
            --pendingOutputs_;
        }
    }

    Microsoft::WRL::ComPtr<IMFSample> sample;
    for (int attempt = 0; attempt < 3; ++attempt) {
        MFT_OUTPUT_DATA_BUFFER outBuf = {};
        Microsoft::WRL::ComPtr<IMFSample> callerSample;
        if (!mftProvidesSamples_) {
            DWORD allocSize = minOutputSampleSize_;
            uint32_t allocH = surfaceHeight_ > outHeight_ ? surfaceHeight_ : outHeight_;
            if (allocSize == 0) {
                allocSize = outStride_ * allocH * 3 / 2;
            }
            if (SUCCEEDED(MFCreateSample(callerSample.GetAddressOf()))) {
                Microsoft::WRL::ComPtr<IMFMediaBuffer> memBuf;
                if (SUCCEEDED(MFCreateMemoryBuffer(allocSize, memBuf.GetAddressOf()))) {
                    callerSample->AddBuffer(memBuf.Get());
                    outBuf.pSample = callerSample.Get();
                }
            }
        }

        DWORD status = 0;
        HRESULT hr = decoder_->ProcessOutput(0, 1, &outBuf, &status);
        if (outBuf.pEvents) {
            outBuf.pEvents->Release();
            outBuf.pEvents = nullptr;
        }

        if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT) {
            outNeedMoreInput = true;
            return false;
        }
        if (hr == MF_E_TRANSFORM_STREAM_CHANGE) {
            if (mftProvidesSamples_ && outBuf.pSample) outBuf.pSample->Release();
            if (!NegotiateNv12Output()) {
                return false;
            }
            if (isAsync_) {
                bool gotNextOutput = false;
                if (asyncState_) {
                    auto maxWait = std::chrono::steady_clock::now() + std::chrono::milliseconds(20);
                    std::unique_lock<std::mutex> lk(asyncState_->mtx);
                    if (asyncState_->haveOutput == 0 && !asyncState_->fatalError && !asyncState_->closed) {
                        asyncState_->cv.wait_until(lk, maxWait, [&]() {
                            return asyncState_->closed || asyncState_->fatalError || asyncState_->haveOutput > 0;
                        });
                    }
                    if (asyncState_->haveOutput > 0) {
                        --asyncState_->haveOutput;
                        gotNextOutput = true;
                    }
                } else {
                    PumpAsyncEvents();
                    for (int w = 0; w < 20 && pendingOutputs_ == 0; ++w) {
                        Sleep(1);
                        PumpAsyncEvents();
                    }
                    if (pendingOutputs_ > 0) {
                        --pendingOutputs_;
                        gotNextOutput = true;
                    }
                }
                if (!gotNextOutput) {
                    outNeedMoreInput = true;
                    return false;
                }
            }
            continue;
        }
        if (FAILED(hr) || !outBuf.pSample) {
            if (mftProvidesSamples_ && outBuf.pSample) outBuf.pSample->Release();
            return false;
        }

        if (mftProvidesSamples_) {
            sample.Attach(outBuf.pSample);
        } else {
            sample = callerSample;
        }
        break;
    }
    if (!sample) {
        return false;
    }

    Microsoft::WRL::ComPtr<IMFMediaBuffer> mediaBuf;
    if (FAILED(sample->GetBufferByIndex(0, mediaBuf.GetAddressOf())) || !mediaBuf) {
        return false;
    }

    Microsoft::WRL::ComPtr<IMFDXGIBuffer> dxgiBuf;
    if (SUCCEEDED(mediaBuf.As(&dxgiBuf)) && dxgiBuf) {
        UINT sub = 0;
        dxgiBuf->GetSubresourceIndex(&sub);
        if (SUCCEEDED(dxgiBuf->GetResource(IID_PPV_ARGS(outFrame.gpuTexture.GetAddressOf()))) && outFrame.gpuTexture) {
            outFrame.isGpuTexture = true;
            outFrame.sampleKeepAlive = sample;
            outFrame.subresourceIndex = sub;
            outFrame.width = outWidth_;
            outFrame.height = outHeight_;
            outFrame.stride = outStride_;
            outFrame.surfaceHeight = surfaceHeight_ >= outHeight_ ? surfaceHeight_ : outHeight_;
            return true;
        }
    }

    // Fallback: system-memory NV12 buffer
    BYTE* raw = nullptr;
    DWORD curLen = 0;
    if (SUCCEEDED(mediaBuf->Lock(&raw, nullptr, &curLen)) && raw && curLen > 0) {
        outFrame.isGpuTexture = false;
        outFrame.width = outWidth_;
        outFrame.height = outHeight_;
        outFrame.stride = outStride_ >= outWidth_ ? outStride_ : outWidth_;
        uint32_t surfH = surfaceHeight_ >= outHeight_ ? surfaceHeight_ : outHeight_;
        if (static_cast<size_t>(curLen) < static_cast<size_t>(outFrame.stride) * surfH * 3u / 2u) {
            surfH = outHeight_;
        }
        outFrame.surfaceHeight = surfH;
        outFrame.cpuNv12.assign(raw, raw + curLen);
        mediaBuf->Unlock();
        return true;
    }

    return false;
}

bool MfHardwareDecoder::PullDecodedTexture(Microsoft::WRL::ComPtr<ID3D11Texture2D>& outTexture, uint32_t& outSubresource) {
    outTexture.Reset();
    outSubresource = 0;
    DecodedFrame frame;
    bool needMore = false;
    if (PullDecodedFrame(frame, needMore) && frame.isGpuTexture && frame.gpuTexture) {
        outTexture = frame.gpuTexture;
        outSubresource = frame.subresourceIndex;
        return true;
    }
    return false;
}

} // namespace bobo
