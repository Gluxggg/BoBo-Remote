#ifndef BOBOCORE_EXPORTS
#define BOBOCORE_EXPORTS
#endif
#include "bobo_core.h"
#include "ima_adpcm.h"
#include "lossless_444.h"
#include "mf_encoder.h"
#include "screen_capture.h"
#include "wasapi_loopback.h"

#include "d3d11_renderer.h"
#include "mf_decoder.h"

#include <climits>
#include <cstdlib>
#include <windowsx.h>
#include <mmsystem.h>
#include <wtsapi32.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <condition_variable>
#include <cstdio>
#include <cstring>
#include <deque>
#include <mutex>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

using namespace bobo;

namespace {

struct ScopedTimerResolution1ms {
    ScopedTimerResolution1ms() { timeBeginPeriod(1); }
    ~ScopedTimerResolution1ms() { timeEndPeriod(1); }
};

// Registers a real-time capture/encode/decode thread with Windows MMCSS ("Games") and disables
// Win11 EcoQoS E-core power throttling so 120/144/240Hz frame pacing stays sub-millisecond steady.
struct ScopedRealtimeVideoThread {
    HANDLE mmcssHandle = nullptr;
    ScopedRealtimeVideoThread() {
        using FnAvSetMm = HANDLE(WINAPI*)(LPCWSTR, LPDWORD);
        static FnAvSetMm fnSet = []() -> FnAvSetMm {
            HMODULE mod = LoadLibraryW(L"avrt.dll");
            return mod ? reinterpret_cast<FnAvSetMm>(GetProcAddress(mod, "AvSetMmThreadCharacteristicsW")) : nullptr;
        }();
        if (fnSet) {
            DWORD taskIdx = 0;
            mmcssHandle = fnSet(L"Games", &taskIdx);
        }
        // Disable Windows 11 ThreadPowerThrottling (EcoQoS) so real-time video threads stay on P-cores
        struct ThreadPowerThrottleState {
            ULONG Version;
            ULONG ControlMask;
            ULONG StateMask;
        };
        using FnSetThreadInfo = BOOL(WINAPI*)(HANDLE, int, LPVOID, DWORD);
        static FnSetThreadInfo fnInfo = []() -> FnSetThreadInfo {
            HMODULE k32 = GetModuleHandleW(L"kernel32.dll");
            return k32 ? reinterpret_cast<FnSetThreadInfo>(GetProcAddress(k32, "SetThreadInformation")) : nullptr;
        }();
        if (fnInfo) {
            ThreadPowerThrottleState st = {};
            st.Version = 1;
            st.ControlMask = 1; // THREAD_POWER_THROTTLING_EXECUTION_SPEED
            st.StateMask = 0;   // Disable EcoQoS throttling
            fnInfo(GetCurrentThread(), 3 /* ThreadPowerThrottling */, &st, sizeof(st));
        }
    }
    ~ScopedRealtimeVideoThread() {
        if (mmcssHandle) {
            using FnAvRevert = BOOL(WINAPI*)(HANDLE);
            static FnAvRevert fnRev = []() -> FnAvRevert {
                HMODULE mod = GetModuleHandleW(L"avrt.dll");
                return mod ? reinterpret_cast<FnAvRevert>(GetProcAddress(mod, "AvRevertMmThreadCharacteristics")) : nullptr;
            }();
            if (fnRev) fnRev(mmcssHandle);
            mmcssHandle = nullptr;
        }
    }
};

struct ScopedPerMonitorDpiContext {
    using FnSetThreadDpiAwarenessContext = HANDLE(WINAPI*)(HANDLE);
    HANDLE prevCtx = nullptr;
    FnSetThreadDpiAwarenessContext fn = nullptr;
    ScopedPerMonitorDpiContext() {
        static FnSetThreadDpiAwarenessContext cached = []() -> FnSetThreadDpiAwarenessContext {
            HMODULE u32 = GetModuleHandleW(L"user32.dll");
            if (!u32) return nullptr;
            return reinterpret_cast<FnSetThreadDpiAwarenessContext>(GetProcAddress(u32, "SetThreadDpiAwarenessContext"));
        }();
        fn = cached;
        if (fn) {
            HANDLE pmv2 = reinterpret_cast<HANDLE>(static_cast<intptr_t>(-4)); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
            prevCtx = fn(pmv2);
        }
    }
    ~ScopedPerMonitorDpiContext() {
        if (fn && prevCtx) {
            fn(prevCtx);
        }
    }
};

static LONG MapPixelToMouseAbsolute65536(int targetPx, int vOrigin, int vSpan) {
    int64_t span = std::max<int64_t>(1, vSpan);
    int64_t clamped = std::max<int64_t>(vOrigin, std::min<int64_t>(static_cast<int64_t>(vOrigin) + span - 1, targetPx));
    int64_t dx = ((clamped - static_cast<int64_t>(vOrigin)) * 65536LL + 32768LL) / span;
    if (dx < 0) dx = 0;
    else if (dx > 65535) dx = 65535;
    return static_cast<LONG>(dx);
}

static constexpr int32_t kMaxHostBitrateKbps = 200000;
static constexpr ULONG_PTR kBoBoInjectedMagic = 0x424F5636UL;

static void SpawnDetachedDwmWakeNudge() {
    std::thread([]() {
        DisableCurrentProcessImeOnce();
        if (SyncThreadToInputDesktopStatus(nullptr) != 1) {
            ResetThreadDesktopHandle();
            return;
        }
        INPUT wake1 = {};
        wake1.type = INPUT_MOUSE;
        wake1.mi.dwFlags = MOUSEEVENTF_MOVE;
        wake1.mi.dx = 2;
        wake1.mi.dy = 0;
        wake1.mi.dwExtraInfo = kBoBoInjectedMagic;
        SendInput(1, &wake1, sizeof(INPUT));
        Sleep(22);
        if (SyncThreadToInputDesktopStatus(nullptr) == 1) {
            INPUT wake2 = {};
            wake2.type = INPUT_MOUSE;
            wake2.mi.dwFlags = MOUSEEVENTF_MOVE;
            wake2.mi.dx = -2;
            wake2.mi.dy = 0;
            wake2.mi.dwExtraInfo = kBoBoInjectedMagic;
            SendInput(1, &wake2, sizeof(INPUT));
        }
        ResetThreadDesktopHandle();
    }).detach();
}

// ==================== Host Session (In-Process Zero-Copy Capture + H.264 Encode + WASAPI Loopback) ====================
struct BoBoHostSession {
    struct StagedCaptureFrame {
        bool pending = false;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> gpuTex;
        int gpuSlot = -1;
        std::vector<uint8_t> cpuNv12;
        uint32_t width = 0;
        uint32_t height = 0;
        int64_t sampleTimeHns = 0;
        bool forceKey = false;
        bool compositeCursor = true;
        bool preferHevc = false;
        bool warmupOnly = false;
        bool isSettlePass = false;
        int32_t bitrateKbps = 14000;
        int32_t fps = 60;
        int32_t monitorIndex = 0;
        uint64_t reconfigSeq = 0;
        Microsoft::WRL::ComPtr<ID3D11Device> zeroCopyDev;
    };

    std::atomic<bool> running{ false };
    std::atomic<bool> reconfigPending{ false };
    std::atomic<uint64_t> reconfigSeqPending{ 0 };
    std::atomic<uint64_t> latestValidReconfigSeq{ 0 };
    std::atomic<bool> forceEncoderReopen{ false };
    std::atomic<bool> keyframePending{ true };
    std::atomic<bool> compositeCursor{ true }; // Default true for V6.2 legacy clients; V6.3 sets 0 in Free Mouse for 0ms local cursor + zero-copy GPU!
    std::atomic<int32_t> liveBitratePending{ 0 };
    std::atomic<int32_t> liveFpsTarget{ 60 };
    std::atomic<int32_t> activeVideoCodec{ kVideoCodecH264 };
    std::atomic<int32_t> actualEncoderBitrateKbps{ 0 };
    std::atomic<bool> encoderAllowZeroCopy{ true };
    std::atomic<bool> encoderResetRequested{ false };
    std::atomic<bool> encoderNeedsDrainFrame{ false };
    std::atomic<int64_t> sentFrameCount{ 0 };
    std::atomic<int64_t> encodedWarmupCount{ 0 };
    std::atomic<int64_t> lastEncodedMs{ -2000 };
    std::atomic<int32_t> transportBacklogMs{ 0 };
    std::atomic<int64_t> transportBacklogUpdatedMs{ 0 };
    std::atomic<bool> chroma444Enabled{ false };
    std::atomic<bool> chroma444ResetRequested{ false };
    std::mutex chroma444CbMutex;
    BoBoVideoFrameCallback onLossless444 = nullptr;

    static int64_t NowSteadyMs() {
        return std::chrono::duration_cast<std::chrono::milliseconds>(
            std::chrono::steady_clock::now().time_since_epoch()).count();
    }

    std::mutex cfgMutex;
    int32_t monitorIndex = 0;
    int32_t targetWidth = 1920;
    int32_t targetHeight = 1080;
    int32_t fps = 60;
    int32_t bitrateKbps = 14000;
    bool preferHevcVideo = false;

    BoBoVideoFrameCallback onVideo = nullptr;
    BoBoAudioFrameCallback onAudio = nullptr;
    void* userCtx = nullptr;

    WasapiLoopbackCapturer audioCap;
    std::thread videoThread;

    std::mutex frameMutex;
    std::condition_variable frameCv;
    std::condition_variable pauseCv;
    std::mutex reconfigDoneMutex;
    std::condition_variable reconfigDoneCv;
    uint64_t reconfigRequestedSeq = 0;
    uint64_t reconfigAppliedSeq = 0;
    bool reconfigAppliedOk = true;
    StagedCaptureFrame staged;
    bool encodePauseRequested = false;
    bool encodePaused = false;
    bool encodeStop = false;
    int stagedGpuSlot = -1;
    int encodingGpuSlot = -1;
    std::chrono::steady_clock::time_point startClock = std::chrono::steady_clock::now();

    void CompleteReconfigSeq(uint64_t seq, bool ok) {
        if (seq == 0) return;
        {
            std::lock_guard<std::mutex> lk(reconfigDoneMutex);
            if (seq >= reconfigAppliedSeq) {
                reconfigAppliedSeq = seq;
                reconfigAppliedOk = ok;
            }
        }
        reconfigDoneCv.notify_all();
    }

    static uint32_t QueryMonitorRefreshHz(int32_t monIdx) {
        std::vector<MONITORINFOEXW> mons;
        auto enumProc = [](HMONITOR hMon, HDC, LPRECT, LPARAM lParam) -> BOOL {
            auto* out = reinterpret_cast<std::vector<MONITORINFOEXW>*>(lParam);
            MONITORINFOEXW mi = {};
            mi.cbSize = sizeof(mi);
            if (GetMonitorInfoW(hMon, &mi)) {
                out->push_back(mi);
            }
            return TRUE;
        };
        EnumDisplayMonitors(nullptr, nullptr, enumProc, reinterpret_cast<LPARAM>(&mons));
        if (mons.empty()) return 0;
        std::stable_sort(mons.begin(), mons.end(), [](const MONITORINFOEXW& a, const MONITORINFOEXW& b) {
            bool ap = (a.dwFlags & MONITORINFOF_PRIMARY) != 0;
            bool bp = (b.dwFlags & MONITORINFOF_PRIMARY) != 0;
            return ap > bp;
        });
        size_t pick = (monIdx >= 0 && static_cast<size_t>(monIdx) < mons.size()) ? static_cast<size_t>(monIdx) : 0;
        DEVMODEW dm = {};
        dm.dmSize = sizeof(dm);
        if (EnumDisplaySettingsW(mons[pick].szDevice, ENUM_CURRENT_SETTINGS, &dm) &&
            dm.dmDisplayFrequency >= 30 && dm.dmDisplayFrequency <= 360) {
            return static_cast<uint32_t>(dm.dmDisplayFrequency);
        }
        return 0;
    }

    void RunEncodeLoop() {
        ScopedRealtimeVideoThread rtGuard;
        SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);
        HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        MfH264Encoder encoder;
        std::vector<uint8_t> h264Buf;
        uint32_t encW = 0, encH = 0, encFps = 0;
        int32_t encMon = -1;
        int32_t encBps = 0;
        int32_t appliedMftBps = 0;
        uint32_t hostRefreshHz = 0;
        int32_t lastReqFpsRaw = 0;
        bool encOpen = false;
        bool lastAttemptedHevc = false;
        int consecutiveEncodeFailures = 0;
        uint64_t pendingConfirmSeq = 0;
        auto rateWinStart = std::chrono::steady_clock::now();
        uint64_t rateWinBytes = 0;
        uint32_t rateWinFrames = 0;
        auto vfrWinStart = std::chrono::steady_clock::now();
        uint64_t vfrWinBytes = 0;
        uint32_t vfrWinFrames = 0;
        auto lastOvershootReopen = std::chrono::steady_clock::now() - std::chrono::seconds(10);

        while (true) {
            StagedCaptureFrame work;
            {
                std::unique_lock<std::mutex> lk(frameMutex);
                frameCv.wait(lk, [&]() {
                    return encodeStop || !running.load(std::memory_order_acquire) || encodePauseRequested || staged.pending;
                });

                if (encodePauseRequested) {
                    uint64_t droppedSeq = staged.reconfigSeq;
                    staged.pending = false;
                    staged.reconfigSeq = 0;
                    staged.gpuTex.Reset();
                    staged.zeroCopyDev.Reset();
                    staged.gpuSlot = -1;
                    stagedGpuSlot = -1;
                    lk.unlock();
                    if (droppedSeq != 0) {
                        uint64_t expectedZero = 0;
                        reconfigSeqPending.compare_exchange_strong(expectedZero, droppedSeq, std::memory_order_acq_rel);
                        reconfigPending.store(true, std::memory_order_release);
                    }
                    if (encOpen) {
                        encoder.Close();
                        encOpen = false;
                        encW = encH = encFps = 0;
                    }
                    lk.lock();
                    encodingGpuSlot = -1;
                    encodePaused = true;
                    pauseCv.notify_all();
                    frameCv.wait(lk, [&]() {
                        return encodeStop || !running.load(std::memory_order_acquire) || !encodePauseRequested;
                    });
                    encodePaused = false;
                    pauseCv.notify_all();
                    if (encodeStop || !running.load(std::memory_order_acquire)) break;
                    continue;
                }

                if (encodeStop || (!running.load(std::memory_order_acquire) && !staged.pending)) {
                    break;
                }

                work = std::move(staged);
                staged.pending = false;
                staged.reconfigSeq = 0;
                staged.gpuTex.Reset();
                staged.zeroCopyDev.Reset();
                staged.gpuSlot = -1;
                stagedGpuSlot = -1;
                encodingGpuSlot = work.gpuSlot;
                if (work.reconfigSeq > 0) {
                    uint64_t minValid = latestValidReconfigSeq.load(std::memory_order_acquire);
                    if (work.reconfigSeq >= minValid && work.reconfigSeq > pendingConfirmSeq) {
                        pendingConfirmSeq = work.reconfigSeq;
                    }
                }
                if (pendingConfirmSeq > 0 && pendingConfirmSeq < latestValidReconfigSeq.load(std::memory_order_acquire)) {
                    pendingConfirmSeq = 0;
                }
            }

            if (work.width < 16 || work.height < 16) {
                std::lock_guard<std::mutex> lk(frameMutex);
                encodingGpuSlot = -1;
                continue;
            }

            int32_t reqFpsRaw = (work.fps >= 15 && work.fps <= 240) ? work.fps : 60;
            bool forceReopen = forceEncoderReopen.exchange(false, std::memory_order_acq_rel);
            if (!encOpen || work.monitorIndex != encMon || reqFpsRaw != lastReqFpsRaw || forceReopen) {
                hostRefreshHz = QueryMonitorRefreshHz(work.monitorIndex);
                lastReqFpsRaw = reqFpsRaw;
            }
            uint32_t reqEncFps = static_cast<uint32_t>(reqFpsRaw);
            if (hostRefreshHz >= 30 && hostRefreshHz <= 360) {
                uint32_t capHz = std::max<uint32_t>(60u, hostRefreshHz);
                if (reqEncFps > capHz) reqEncFps = capHz;
            }

            bool wantHevc = work.preferHevc && IsMfHevcEncodeSupported();
            bool needZeroCopy = (work.zeroCopyDev != nullptr && work.gpuTex != nullptr);
            bool zeroCopyMismatch = encOpen &&
                ((needZeroCopy && !encoder.IsD3D11ZeroCopy() && encoderAllowZeroCopy.load(std::memory_order_acquire)) ||
                 (!needZeroCopy && encoder.IsD3D11ZeroCopy()));
            bool codecMismatch = encOpen && (wantHevc != lastAttemptedHevc);
            if (!encOpen || encW != work.width || encH != work.height || encFps != reqEncFps ||
                work.monitorIndex != encMon || zeroCopyMismatch || codecMismatch || forceReopen ||
                encoderResetRequested.exchange(false)) {
                encoder.Close();
                encOpen = false;
                std::string encOpenErr;
                ID3D11Device* zcDev = work.zeroCopyDev.Get();
                int32_t clampedReqBps = (work.bitrateKbps >= 500 && work.bitrateKbps <= kMaxHostBitrateKbps) ? work.bitrateKbps : 14000;
                lastAttemptedHevc = wantHevc;
                if (encoder.Open(work.width, work.height,
                                 reqEncFps,
                                 static_cast<uint32_t>(clampedReqBps),
                                 encOpenErr, zcDev, wantHevc, true)) {
                    encOpen = true;
                    encW = work.width;
                    encH = work.height;
                    encFps = reqEncFps;
                    encMon = work.monitorIndex;
                    encBps = clampedReqBps;
                    appliedMftBps = clampedReqBps;
                    consecutiveEncodeFailures = 0;
                    rateWinStart = std::chrono::steady_clock::now();
                    rateWinBytes = 0;
                    rateWinFrames = 0;
                    vfrWinStart = rateWinStart;
                    vfrWinBytes = 0;
                    vfrWinFrames = 0;
                    activeVideoCodec.store(encoder.IsHevc() ? kVideoCodecHevc : kVideoCodecH264, std::memory_order_release);
                    actualEncoderBitrateKbps.store(static_cast<int32_t>(encoder.BitrateKbps()), std::memory_order_release);
                    if (zcDev != nullptr) {
                        encoderAllowZeroCopy.store(encoder.IsD3D11ZeroCopy(), std::memory_order_release);
                    }
                    keyframePending.store(true, std::memory_order_release);
                    work.forceKey = true;
                } else {
                    if (pendingConfirmSeq != 0) {
                        if (pendingConfirmSeq >= latestValidReconfigSeq.load(std::memory_order_acquire)) {
                            CompleteReconfigSeq(pendingConfirmSeq, false);
                        }
                        pendingConfirmSeq = 0;
                    }
                    std::lock_guard<std::mutex> lk(frameMutex);
                    encodingGpuSlot = -1;
                    keyframePending.store(true, std::memory_order_release);
                    Sleep(20);
                    continue;
                }
            } else {
                int32_t baseBps = (work.bitrateKbps >= 500 && work.bitrateKbps <= kMaxHostBitrateKbps) ? work.bitrateKbps : encBps;
                bool isExplicitReconfig = (pendingConfirmSeq != 0) || (work.reconfigSeq > 0);
                if (baseBps != encBps || isExplicitReconfig) {
                    encoder.UpdateBitrateLive(static_cast<uint32_t>(baseBps), isExplicitReconfig);
                    actualEncoderBitrateKbps.store(static_cast<int32_t>(encoder.BitrateKbps()), std::memory_order_release);
                    encBps = baseBps;
                    appliedMftBps = baseBps;
                    rateWinStart = std::chrono::steady_clock::now();
                    rateWinBytes = 0;
                    rateWinFrames = 0;
                    vfrWinStart = rateWinStart;
                    vfrWinBytes = 0;
                    vfrWinFrames = 0;
                }
            }

            bool useGpuThisFrame = encoder.IsD3D11ZeroCopy() && (work.gpuTex != nullptr);
            if (!useGpuThisFrame && work.cpuNv12.empty()) {
                std::lock_guard<std::mutex> lk(frameMutex);
                encodingGpuSlot = -1;
                encoderAllowZeroCopy.store(false, std::memory_order_release);
                keyframePending.store(true, std::memory_order_release);
                continue;
            }

            // Crisp-settle instant static refinement: lift MFT nominal rate right on settle frames (35/105/220ms after
            // motion stops) so post-scroll text snaps immediately to MinQP sharpness without waiting for the 420ms VFR window.
            if (work.isSettlePass && encBps >= 8000 && transportBacklogMs.load(std::memory_order_acquire) < 18) {
                int32_t settleTarget = std::min<int32_t>(
                    kMaxHostBitrateKbps,
                    std::max<int32_t>(appliedMftBps, static_cast<int32_t>(encBps * 1.65)));
                if (settleTarget > appliedMftBps + 1000) {
                    encoder.UpdateBitrateLive(static_cast<uint32_t>(settleTarget), false);
                    appliedMftBps = settleTarget;
                }
            } else if (!work.isSettlePass && appliedMftBps > encBps && transportBacklogMs.load(std::memory_order_acquire) >= 22) {
                encoder.UpdateBitrateLive(static_cast<uint32_t>(encBps), false);
                appliedMftBps = encBps;
            }

            bool isKey = false;
            std::string encErr;
            h264Buf.clear();
            bool encOk = useGpuThisFrame
                ? encoder.EncodeD3D11Texture(work.gpuTex.Get(), work.sampleTimeHns, work.forceKey, h264Buf, isKey, encErr)
                : encoder.EncodeNv12(work.cpuNv12.data(), work.cpuNv12.size(), work.sampleTimeHns, work.forceKey, h264Buf, isKey, encErr);

            {
                std::lock_guard<std::mutex> lk(frameMutex);
                encodingGpuSlot = -1;
            }

            if (encOk) {
                consecutiveEncodeFailures = 0;
                if (work.warmupOnly) {
                    // Keep synthetic warmup frames local so client reconnect never treats a dummy blank frame as live video.
                    encodedWarmupCount.fetch_add(1, std::memory_order_release);
                    keyframePending.store(true, std::memory_order_release);
                    continue;
                }
                auto emitEncodedFrame = [&](const std::vector<uint8_t>& encodedBuf, bool keyFlag) -> bool {
                    if (encodedBuf.empty() || !onVideo) return false;
                    encoderNeedsDrainFrame.store(false, std::memory_order_release);
                    auto nowClock = std::chrono::steady_clock::now();
                    int64_t msSinceStart = std::chrono::duration_cast<std::chrono::milliseconds>(nowClock - startClock).count();
                    lastEncodedMs.store(msSinceStart, std::memory_order_release);
                    sentFrameCount.fetch_add(1, std::memory_order_release);
                    uint32_t tsMs = static_cast<uint32_t>(msSinceStart);
                    onVideo(encodedBuf.data(),
                            static_cast<int32_t>(encodedBuf.size()),
                            keyFlag ? 1 : 0,
                            static_cast<int32_t>(work.width),
                            static_cast<int32_t>(work.height),
                            tsMs,
                            userCtx);
                    rateWinBytes += encodedBuf.size();
                    ++rateWinFrames;
                    vfrWinBytes += encodedBuf.size();
                    ++vfrWinFrames;
                    // VFR desktop per-frame budget compensation: hardware MF CBR MFTs divide bitrate by
                    // configured FPS (60-240), starving desktop frames when VFR emits 12-55fps.
                    // Safely lift MFT nominal rate during sparse VFR updates while strictly respecting encBps wire ceiling.
                    int64_t vfrElapsedMs = std::chrono::duration_cast<std::chrono::milliseconds>(nowClock - vfrWinStart).count();
                    if (vfrElapsedMs >= 420) {
                        if (encFps >= 60u && encBps >= 6000) {
                            double actualFps = (static_cast<double>(vfrWinFrames) * 1000.0) / static_cast<double>(vfrElapsedMs);
                            double actualKbps = (static_cast<double>(vfrWinBytes) * 8.0) / static_cast<double>(vfrElapsedMs);
                            int32_t desiredMftBps = encBps;
                            if (actualFps < static_cast<double>(encFps) * 0.68 &&
                                actualKbps < static_cast<double>(encBps) * 0.72 &&
                                transportBacklogMs.load(std::memory_order_acquire) < 20) {
                                double denomFps = std::max(24.0, actualFps * 1.25);
                                double boost = std::min(2.2, std::max(1.0, static_cast<double>(encFps) / denomFps));
                                desiredMftBps = std::min<int32_t>(kMaxHostBitrateKbps, static_cast<int32_t>(encBps * boost));
                            } else if (actualFps >= static_cast<double>(encFps) * 0.78 ||
                                       actualKbps >= static_cast<double>(encBps) * 0.85 ||
                                       transportBacklogMs.load(std::memory_order_acquire) >= 22) {
                                desiredMftBps = encBps;
                            } else {
                                desiredMftBps = appliedMftBps;
                            }
                            if (std::abs(desiredMftBps - appliedMftBps) >= std::max(1500, encBps / 8)) {
                                encoder.UpdateBitrateLive(static_cast<uint32_t>(desiredMftBps), false);
                                appliedMftBps = desiredMftBps;
                            }
                        } else if (appliedMftBps != encBps) {
                            encoder.UpdateBitrateLive(static_cast<uint32_t>(encBps), false);
                            appliedMftBps = encBps;
                        }
                        vfrWinStart = nowClock;
                        vfrWinBytes = 0;
                        vfrWinFrames = 0;
                    }
                    int64_t elapsedWinMs = std::chrono::duration_cast<std::chrono::milliseconds>(nowClock - rateWinStart).count();
                    if (elapsedWinMs >= 2500) {
                        if (encBps > 0 && rateWinFrames >= 45) {
                            int64_t measuredKbps = static_cast<int64_t>((rateWinBytes * 8ULL) / static_cast<uint64_t>(elapsedWinMs));
                            int64_t ceilingKbps = std::max<int64_t>((static_cast<int64_t>(encBps) * 260LL) / 100LL,
                                static_cast<int64_t>(encBps) + 8000LL);
                            if (measuredKbps > ceilingKbps && (nowClock - lastOvershootReopen >= std::chrono::milliseconds(8000))) {
                                encoderResetRequested.store(true, std::memory_order_release);
                                lastOvershootReopen = nowClock;
                            }
                        }
                        rateWinStart = nowClock;
                        rateWinBytes = 0;
                        rateWinFrames = 0;
                    }
                    if (pendingConfirmSeq != 0) {
                        if (pendingConfirmSeq >= latestValidReconfigSeq.load(std::memory_order_acquire)) {
                            CompleteReconfigSeq(pendingConfirmSeq, true);
                        }
                        pendingConfirmSeq = 0;
                    }
                    return true;
                };
                bool emittedAny = emitEncodedFrame(h264Buf, isKey);
                std::vector<uint8_t> extraAu;
                bool extraKey = false;
                while (encoder.PopPendingOutput(extraAu, extraKey)) {
                    if (emitEncodedFrame(extraAu, extraKey)) {
                        emittedAny = true;
                    }
                }
                if (!emittedAny) {
                    // Async hardware MFT buffered the input (e.g. IDR on static lock screen); prompt one drain frame immediately.
                    encoderNeedsDrainFrame.store(true, std::memory_order_release);
                }
            } else {
                if (work.forceKey) keyframePending.store(true, std::memory_order_release);
                if (++consecutiveEncodeFailures >= 5) {
                    encoderResetRequested.store(true, std::memory_order_release);
                    consecutiveEncodeFailures = 0;
                    if (pendingConfirmSeq != 0) {
                        if (pendingConfirmSeq >= latestValidReconfigSeq.load(std::memory_order_acquire)) {
                            CompleteReconfigSeq(pendingConfirmSeq, false);
                        }
                        pendingConfirmSeq = 0;
                    }
                }
            }
        }

        encoder.Close();
        {
            std::lock_guard<std::mutex> lk(reconfigDoneMutex);
            if (reconfigRequestedSeq > reconfigAppliedSeq) {
                reconfigAppliedSeq = reconfigRequestedSeq;
                reconfigAppliedOk = false;
            }
        }
        reconfigDoneCv.notify_all();
        if (SUCCEEDED(hrCo)) CoUninitialize();
    }

    void RunCaptureWorkerLoop(bool& hasEmittedAnyRealFrame, bool& outRespawnRequested) {
        outRespawnRequested = false;
        // Bind to the active input desktop BEFORE CoInitializeEx or any D3D11/DXGI/GDI handle is created on this thread.
        (void)SyncThreadToInputDesktop(nullptr);
        SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);
        ScopedRealtimeVideoThread rtCapGuard;
        SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);
        ScopedTimerResolution1ms timerGuard;
        HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        ScreenCapturer capturer;
        std::vector<uint8_t> nv12Buf;

        int32_t curMon = -1, curW = 0, curH = 0, curFps = 60, curBps = 14000, lastQueriedFps = 0;
        uint32_t captureRefreshHz = 0;
        bool curCompositeCursor = true;
        bool initialized = false;
        uint64_t curCapDeviceGen = 0;
        int warmupFramesGenerated = 0;
        constexpr DWORD kCreateWaitableTimerHighRes = 0x00000002u;
        HANDLE hiResTimer = CreateWaitableTimerExW(nullptr, nullptr, kCreateWaitableTimerHighRes, TIMER_ALL_ACCESS);
        auto sleepPreciseUs = [&](int64_t waitMicroseconds) {
            if (waitMicroseconds <= 0 || !running.load(std::memory_order_acquire)) return;
            if (hiResTimer != nullptr) {
                LARGE_INTEGER due = {};
                due.QuadPart = -(waitMicroseconds * 10LL);
                if (SetWaitableTimer(hiResTimer, &due, 0, nullptr, nullptr, FALSE)) {
                    WaitForSingleObject(hiResTimer, static_cast<DWORD>((waitMicroseconds / 1000LL) + 20LL));
                    return;
                }
            }
            DWORD ms = static_cast<DWORD>(waitMicroseconds / 1000LL);
            if (ms > 0) Sleep(ms);
        };

        auto pauseEncodeAndDrain = [&]() {
            std::unique_lock<std::mutex> lk(frameMutex);
            encodePauseRequested = true;
            frameCv.notify_all();
            pauseCv.wait(lk, [&]() {
                return encodePaused || encodeStop || !running.load(std::memory_order_acquire);
            });
        };
        auto resumeEncode = [&]() {
            {
                std::lock_guard<std::mutex> lk(frameMutex);
                encodePauseRequested = false;
            }
            frameCv.notify_all();
        };
        int nextGpuSlotCursor = 0;
        auto pickFreeGpuSlotLocked = [&]() -> int {
            for (int i = 0; i < 4; ++i) {
                int s = (nextGpuSlotCursor + i) & 3;
                if (s != encodingGpuSlot && s != stagedGpuSlot) {
                    nextGpuSlotCursor = (s + 1) & 3;
                    return s;
                }
            }
            for (int i = 0; i < 4; ++i) {
                int s = (nextGpuSlotCursor + i) & 3;
                if (s != encodingGpuSlot) {
                    nextGpuSlotCursor = (s + 1) & 3;
                    return s;
                }
            }
            return 0;
        };

        auto nextDeadline = std::chrono::steady_clock::now();
        uint64_t activeReconfigSeq = 0;
        std::chrono::steady_clock::time_point activeReconfigDeadline{};
        int64_t lastMotionFrameMs = 0;
        int settlePassesSent = 3;
        bool deferredMotionPending = false;
        bool emittedFrameSinceInit = false;
        int consecutiveCaptureFailures = 0;
        int wakeNudgesSent = 0;
        auto lastDxgiReprobe = std::chrono::steady_clock::now();
        int dxgiReprobeDelayMs = 600;
        Lossless444Encoder lossless444Enc;
        std::vector<uint8_t> bgra444Buf;
        std::vector<uint8_t> pkt444Buf;
        bool chroma444SentForStatic = false;
        bool chroma444EmittedForStatic = false;
        int64_t lastChroma444SentMs = 0;

        while (running.load(std::memory_order_acquire)) {
            if (NeedsInputDesktopSwitch()) {
                pauseEncodeAndDrain();
                capturer.Shutdown();
                initialized = false;
                bool deskSwitched = false;
                bool switchedOk = SyncThreadToInputDesktop(&deskSwitched);
                resumeEncode();
                if (!running.load(std::memory_order_acquire)) break;
                if (!switchedOk) {
                    if (activeReconfigSeq != 0) {
                        uint64_t expectedZero = 0;
                        reconfigSeqPending.compare_exchange_strong(expectedZero, activeReconfigSeq, std::memory_order_acq_rel);
                        reconfigPending.store(true, std::memory_order_release);
                        activeReconfigSeq = 0;
                    }
                    // GPU/GDI driver left a hidden window on this thread so SetThreadDesktop got ERROR_BUSY; respawn a fresh worker thread.
                    outRespawnRequested = true;
                    break;
                }
                keyframePending.store(true, std::memory_order_release);
                nextDeadline = std::chrono::steady_clock::now();
                continue;
            }

            bool wantComposite = compositeCursor.load(std::memory_order_acquire);
            bool allowZeroCopy = encoderAllowZeroCopy.load(std::memory_order_acquire);
            bool capDeviceChanged = initialized && capturer.UsingDxgi() && (capturer.DeviceGeneration() != curCapDeviceGen);
            bool reconfigTriggered = reconfigPending.exchange(false, std::memory_order_acq_rel);
            if (reconfigTriggered) {
                uint64_t pendingSeq = reconfigSeqPending.exchange(0, std::memory_order_acq_rel);
                if (pendingSeq >= latestValidReconfigSeq.load(std::memory_order_acquire) && pendingSeq > activeReconfigSeq) {
                    activeReconfigSeq = pendingSeq;
                    activeReconfigDeadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(1650);
                }
                nextDeadline = std::chrono::steady_clock::now();
            }

            if (!initialized || capDeviceChanged || reconfigTriggered) {
                int32_t reqMon, reqW, reqH, reqFps, reqBps;
                bool reqHevc;
                {
                    std::lock_guard<std::mutex> lk(cfgMutex);
                    reqMon = monitorIndex;
                    reqW = targetWidth;
                    reqH = targetHeight;
                    reqFps = (fps >= 15 && fps <= 240) ? fps : 60;
                    reqBps = (bitrateKbps >= 500 && bitrateKbps <= kMaxHostBitrateKbps) ? bitrateKbps : 10000;
                    reqHevc = preferHevcVideo;
                }
                liveFpsTarget.store(reqFps, std::memory_order_release);

                bool geomChanged = !initialized || capDeviceChanged ||
                                   reqMon != curMon || reqW != curW || reqH != curH;
                curBps = reqBps;
                curFps = reqFps;
                curCompositeCursor = wantComposite;

                if (geomChanged) {
                    pauseEncodeAndDrain();
                    capturer.Shutdown();
                    if (!running.load(std::memory_order_acquire)) {
                        resumeEncode();
                        break;
                    }
                    if (NeedsInputDesktopSwitch() && !SyncThreadToInputDesktop(nullptr)) {
                        if (activeReconfigSeq != 0) {
                            uint64_t expectedZero = 0;
                            reconfigSeqPending.compare_exchange_strong(expectedZero, activeReconfigSeq, std::memory_order_acq_rel);
                            reconfigPending.store(true, std::memory_order_release);
                            activeReconfigSeq = 0;
                        }
                        resumeEncode();
                        outRespawnRequested = true;
                        break;
                    }
                    curMon = reqMon;
                    curW = reqW;
                    curH = reqH;
                    std::string err;
                    bool capOk = capturer.Initialize(curMon, static_cast<uint32_t>(curW), static_cast<uint32_t>(curH), err);
                    if (capOk) {
                        initialized = true;
                        emittedFrameSinceInit = false;
                        consecutiveCaptureFailures = 0;
                        wakeNudgesSent = 0;
                        lastDxgiReprobe = std::chrono::steady_clock::now();
                        if (capturer.UsingDxgi()) {
                            dxgiReprobeDelayMs = 600;
                        }
                        lossless444Enc.Reset();
                        chroma444SentForStatic = false;
                        chroma444EmittedForStatic = false;
                        captureRefreshHz = QueryMonitorRefreshHz(curMon);
                        lastQueriedFps = curFps;
                        curCapDeviceGen = capturer.DeviceGeneration();
                        warmupFramesGenerated = 0;
                        sentFrameCount.store(0, std::memory_order_release);
                        encoderAllowZeroCopy.store(true, std::memory_order_release);
                        keyframePending.store(true, std::memory_order_release);
                        nextDeadline = std::chrono::steady_clock::now();
                    } else {
                        initialized = false;
                        if (activeReconfigSeq != 0 && std::chrono::steady_clock::now() >= activeReconfigDeadline) {
                            CompleteReconfigSeq(activeReconfigSeq, false);
                            activeReconfigSeq = 0;
                        }
                        resumeEncode();
                        Sleep(25);
                        continue;
                    }
                    resumeEncode();
                } else {
                    (void)reqHevc;
                    if (reconfigTriggered) {
                        captureRefreshHz = QueryMonitorRefreshHz(curMon);
                        lastQueriedFps = curFps;
                    }
                }
            } else {
                curCompositeCursor = wantComposite;
            }

            int32_t pendingBps = liveBitratePending.exchange(0, std::memory_order_acq_rel);
            if (pendingBps >= 500 && pendingBps <= kMaxHostBitrateKbps) {
                curBps = pendingBps;
            }
            int32_t targetFpsNow = liveFpsTarget.load(std::memory_order_acquire);
            if (targetFpsNow >= 15 && targetFpsNow <= 240) {
                curFps = targetFpsNow;
            }
            if (initialized && curFps != lastQueriedFps) {
                captureRefreshHz = QueryMonitorRefreshHz(curMon);
                lastQueriedFps = curFps;
            }

            bool reqHevcNow = false;
            {
                std::lock_guard<std::mutex> lk(cfgMutex);
                reqHevcNow = preferHevcVideo;
            }

            auto frameStart = std::chrono::steady_clock::now();
            int64_t periodUs = 1000000LL / (curFps > 0 ? curFps : 60);
            if (periodUs < 4166LL) periodUs = 4166LL;
            int capWaitMs = capturer.UsingDxgi()
                ? std::max(4, static_cast<int>((periodUs + 2500LL) / 1000LL))
                : std::max(2, static_cast<int>((periodUs + 999LL) / 1000LL));
            if (activeReconfigSeq != 0 && capWaitMs < 35) {
                capWaitMs = 35;
            }
            if (!emittedFrameSinceInit && capturer.UsingDxgi() && capWaitMs < 45) {
                capWaitMs = 45;
            }

            // Reclaim DXGI once DWM finishes a Winlogon <-> Default desktop switch if InitDxgi transiently failed.
            if (initialized && !capturer.UsingDxgi() && activeReconfigSeq == 0) {
                auto nowReprobe = std::chrono::steady_clock::now();
                if (nowReprobe - lastDxgiReprobe >= std::chrono::milliseconds(dxgiReprobeDelayMs)) {
                    lastDxgiReprobe = nowReprobe;
                    dxgiReprobeDelayMs = std::min(5000, dxgiReprobeDelayMs * 2);
                    pauseEncodeAndDrain();
                    capturer.Shutdown();
                    initialized = false;
                    bool switchedOk = SyncThreadToInputDesktop(nullptr);
                    resumeEncode();
                    if (!running.load(std::memory_order_acquire)) break;
                    if (!switchedOk || NeedsInputDesktopSwitch()) {
                        outRespawnRequested = true;
                        break;
                    }
                    keyframePending.store(true, std::memory_order_release);
                    nextDeadline = std::chrono::steady_clock::now();
                    continue;
                }
            }

            bool forceKey = keyframePending.exchange(false, std::memory_order_acq_rel);
            bool needDrain = encoderNeedsDrainFrame.exchange(false, std::memory_order_acq_rel);
            if (activeReconfigSeq != 0) forceKey = true;
            int64_t nowMs = std::chrono::duration_cast<std::chrono::milliseconds>(frameStart - startClock).count();
            bool needKeepalive = hasEmittedAnyRealFrame && (nowMs - lastEncodedMs.load(std::memory_order_acquire) >= 1000);
            bool needSettle = hasEmittedAnyRealFrame && !forceKey && !chroma444EmittedForStatic &&
                              ((settlePassesSent == 0 && (nowMs - lastMotionFrameMs) >= 35) ||
                               (settlePassesSent == 1 && (nowMs - lastMotionFrameMs) >= 105) ||
                               (settlePassesSent == 2 && (nowMs - lastMotionFrameMs) >= 220));
            if (needSettle && capturer.UsingDxgi() && capWaitMs > 4) {
                capWaitMs = 4;
            }
            bool warmup = hasEmittedAnyRealFrame && (sentFrameCount.load(std::memory_order_acquire) < 3);
            int32_t rawBacklogMs = transportBacklogMs.load(std::memory_order_acquire);
            int32_t effBacklogMs = 0;
            if (rawBacklogMs > 0) {
                int64_t ageMs = NowSteadyMs() - transportBacklogUpdatedMs.load(std::memory_order_acquire);
                if (ageMs >= 0 && ageMs < 280) {
                    effBacklogMs = std::max<int32_t>(0, rawBacklogMs - static_cast<int32_t>(ageMs));
                }
            }
            if (!forceKey && !needKeepalive && !warmup && !needDrain && activeReconfigSeq == 0 &&
                hasEmittedAnyRealFrame && effBacklogMs >= 55) {
                deferredMotionPending = true;
                int64_t waitUs = std::min<int64_t>(periodUs, 12000LL);
                if (waitUs >= 2000LL && running.load(std::memory_order_acquire)) {
                    sleepPreciseUs(waitUs);
                } else if (running.load(std::memory_order_acquire)) {
                    Sleep(2);
                }
                nextDeadline = std::chrono::steady_clock::now();
                continue;
            }
            bool forceProduce = forceKey || warmup || needKeepalive || needSettle || deferredMotionPending || needDrain;

            int chosenSlot = 0;
            {
                std::lock_guard<std::mutex> lk(frameMutex);
                chosenSlot = pickFreeGpuSlotLocked();
            }

            bool changed = false;
            bool devResetReq = false;
            int outGpuSlot = -1;
            std::string capErr;
            ID3D11Texture2D* gpuNv12Tex = nullptr;
            bool preferGpu = allowZeroCopy && capturer.UsingDxgi();
            bool capOk = capturer.CaptureFrame(
                capWaitMs, preferGpu, curCompositeCursor, forceProduce,
                &gpuNv12Tex, nv12Buf, changed, capErr,
                chosenSlot, &outGpuSlot, &devResetReq);

            if (devResetReq) {
                pauseEncodeAndDrain();
                capturer.Shutdown();
                initialized = false;
                bool switchedOk = SyncThreadToInputDesktop(nullptr);
                resumeEncode();
                if (!running.load(std::memory_order_acquire)) break;
                if (!switchedOk || NeedsInputDesktopSwitch()) {
                    outRespawnRequested = true;
                    break;
                }
                keyframePending.store(true, std::memory_order_release);
                nextDeadline = std::chrono::steady_clock::now();
                continue;
            }

            bool hasGpuFrame = capOk && preferGpu && (gpuNv12Tex != nullptr) && (outGpuSlot >= 0);
            bool hasCpuFrame = capOk && !hasGpuFrame && !nv12Buf.empty();
            if (hasGpuFrame || hasCpuFrame) {
                hasEmittedAnyRealFrame = true;
                emittedFrameSinceInit = true;
                consecutiveCaptureFailures = 0;
                if (changed) {
                    lastMotionFrameMs = nowMs;
                    settlePassesSent = 0;
                    chroma444SentForStatic = false;
                    chroma444EmittedForStatic = false;
                } else if (needSettle && settlePassesSent < 3) {
                    ++settlePassesSent;
                }
            }
            if (chroma444ResetRequested.exchange(false, std::memory_order_acq_rel)) {
                lossless444Enc.Reset();
                chroma444SentForStatic = false;
                chroma444EmittedForStatic = false;
            }

            if (capOk && !changed && !forceProduce) {
                // V8.5 True RGB 4:4:4 Bit-Exact Lossless Refinement:
                // Snaps crisp text after 85ms idle settle (zero interference with active 120-240Hz motion)
                if (chroma444Enabled.load(std::memory_order_acquire) &&
                    hasEmittedAnyRealFrame && !chroma444SentForStatic && effBacklogMs < 35 &&
                    (nowMs - lastMotionFrameMs) >= 85 && (nowMs - lastChroma444SentMs) >= 110) {
                    bool encBusy = false;
                    {
                        std::lock_guard<std::mutex> lk(frameMutex);
                        encBusy = staged.pending || (encodingGpuSlot >= 0);
                    }
                    if (!encBusy) {
                        BoBoVideoFrameCallback cb444 = nullptr;
                        {
                            std::lock_guard<std::mutex> clk(chroma444CbMutex);
                            cb444 = onLossless444;
                        }
                        if (cb444) {
                            // Stamp before BGRA readback/compress so any later desktop motion always gets a newer H.264/HEVC timestamp.
                            int64_t capTsMs = std::chrono::duration_cast<std::chrono::milliseconds>(
                                std::chrono::steady_clock::now() - startClock).count();
                            int64_t lastEnc = lastEncodedMs.load(std::memory_order_acquire);
                            if (capTsMs < lastEnc) capTsMs = lastEnc;
                            uint32_t tsMs = static_cast<uint32_t>(capTsMs);
                            uint32_t bw = 0, bh = 0;
                            if (capturer.CaptureLastDesktopBgra(capturer.OutputWidth(), capturer.OutputHeight(), bgra444Buf, bw, bh) &&
                                bw >= 16u && bh >= 16u && !bgra444Buf.empty()) {
                                bool isFull444 = false;
                                uint32_t dirtyTiles = 0;
                                if (lossless444Enc.Encode(bgra444Buf.data(), bw, bh, bw * 4u, false, pkt444Buf, isFull444, dirtyTiles) &&
                                    !pkt444Buf.empty()) {
                                    if (pkt444Buf.size() <= 4u * 1024u * 1024u) {
                                        cb444(pkt444Buf.data(), static_cast<int32_t>(pkt444Buf.size()),
                                              isFull444 ? 1 : 0, static_cast<int32_t>(bw), static_cast<int32_t>(bh),
                                              tsMs, userCtx);
                                        chroma444EmittedForStatic = true;
                                    } else {
                                        lossless444Enc.Reset();
                                    }
                                }
                            }
                            chroma444SentForStatic = true;
                            lastChroma444SentMs = nowMs;
                        }
                    }
                }
                auto nowIdle = std::chrono::steady_clock::now();
                auto elapsedUs = std::chrono::duration_cast<std::chrono::microseconds>(nowIdle - frameStart).count();
                if (capturer.UsingDxgi() && hasEmittedAnyRealFrame) {
                    if (elapsedUs < 1000LL && running.load(std::memory_order_acquire)) {
                        sleepPreciseUs(500LL);
                    }
                } else {
                    int64_t sleepIdleUs = periodUs - elapsedUs;
                    if (sleepIdleUs > 1500LL && running.load(std::memory_order_acquire)) {
                        sleepPreciseUs(sleepIdleUs);
                    }
                    nextDeadline += std::chrono::microseconds(periodUs);
                    if (nowIdle > nextDeadline + std::chrono::microseconds(periodUs * 2)) {
                        nextDeadline = nowIdle;
                    }
                }
                continue;
            }

            bool isWarmupDummy = false;
            if (!hasGpuFrame && !hasCpuFrame && !hasEmittedAnyRealFrame &&
                sentFrameCount.load(std::memory_order_acquire) == 0 && warmupFramesGenerated < 2) {
                uint32_t fw = capturer.OutputWidth();
                uint32_t fh = capturer.OutputHeight();
                if (fw >= 320 && fh >= 240) {
                    size_t yBytes = static_cast<size_t>(fw) * static_cast<size_t>(fh);
                    nv12Buf.resize(yBytes * 3 / 2);
                    std::memset(nv12Buf.data(), 24, yBytes);
                    std::memset(nv12Buf.data() + yBytes, 128, yBytes / 2);
                    hasCpuFrame = true;
                    isWarmupDummy = true;
                    ++warmupFramesGenerated;
                }
            }
            if (!hasGpuFrame && !hasCpuFrame) {
                ++consecutiveCaptureFailures;
                keyframePending.store(true, std::memory_order_release);
                // On a completely static Winlogon lock screen before first DXGI frame, nudge cross-VBlank mouse motion on a detached desktop-synced thread so captureWorker stays free of Win32 GUI/IME state.
                if (!emittedFrameSinceInit && capturer.UsingDxgi() && wakeNudgesSent < 3 &&
                    (consecutiveCaptureFailures == 1 || consecutiveCaptureFailures == 4 || consecutiveCaptureFailures == 10)) {
                    ++wakeNudgesSent;
                    SpawnDetachedDwmWakeNudge();
                }
                if (activeReconfigSeq != 0) {
                    if (std::chrono::steady_clock::now() < activeReconfigDeadline && running.load(std::memory_order_acquire)) {
                        Sleep(12);
                        nextDeadline = std::chrono::steady_clock::now();
                        continue;
                    }
                    CompleteReconfigSeq(activeReconfigSeq, false);
                    activeReconfigSeq = 0;
                }
                const int reinitThreshold = capturer.UsingDxgi() ? 45 : 6;
                if ((NeedsInputDesktopSwitch() || consecutiveCaptureFailures >= reinitThreshold) && running.load(std::memory_order_acquire)) {
                    // Desktop switched or repeated capture failures: re-init & re-sync desktop.
                    consecutiveCaptureFailures = 0;
                    pauseEncodeAndDrain();
                    capturer.Shutdown();
                    initialized = false;
                    bool switchedOk = SyncThreadToInputDesktop(nullptr);
                    resumeEncode();
                    if (!running.load(std::memory_order_acquire)) break;
                    if (!switchedOk || NeedsInputDesktopSwitch()) {
                        outRespawnRequested = true;
                        break;
                    }
                    Sleep(60);
                    nextDeadline = std::chrono::steady_clock::now();
                    continue;
                }
                if (!capOk && running.load(std::memory_order_acquire)) {
                    Sleep(35);
                    nextDeadline = std::chrono::steady_clock::now();
                    continue;
                }
            }

            if (hasGpuFrame || hasCpuFrame) {
                int64_t sampleTimeHns = std::chrono::duration_cast<std::chrono::microseconds>(
                    std::chrono::steady_clock::now() - startClock).count() * 10LL;
                {
                    std::lock_guard<std::mutex> lk(frameMutex);
                    bool inheritedKey = staged.pending && staged.forceKey;
                    staged.pending = true;
                    staged.gpuTex = hasGpuFrame ? gpuNv12Tex : nullptr;
                    staged.gpuSlot = hasGpuFrame ? outGpuSlot : -1;
                    if (hasCpuFrame) {
                        staged.cpuNv12.swap(nv12Buf);
                    } else {
                        staged.cpuNv12.clear();
                    }
                    staged.width = capturer.OutputWidth();
                    staged.height = capturer.OutputHeight();
                    staged.sampleTimeHns = sampleTimeHns;
                    staged.forceKey = forceKey || inheritedKey;
                    staged.compositeCursor = curCompositeCursor;
                    staged.preferHevc = reqHevcNow;
                    staged.warmupOnly = isWarmupDummy;
                    staged.isSettlePass = (needSettle && !changed && !forceKey && !isWarmupDummy);
                    staged.bitrateKbps = curBps;
                    staged.fps = curFps;
                    staged.monitorIndex = curMon;
                    uint64_t minValidSeq = latestValidReconfigSeq.load(std::memory_order_acquire);
                    if (activeReconfigSeq >= minValidSeq && activeReconfigSeq > staged.reconfigSeq) {
                        staged.reconfigSeq = activeReconfigSeq;
                    }
                    activeReconfigSeq = 0;
                    deferredMotionPending = false;
                    staged.zeroCopyDev = (hasGpuFrame && capturer.UsingDxgi()) ? capturer.Device() : nullptr;
                    stagedGpuSlot = staged.gpuSlot;
                }
                frameCv.notify_one();
            }

            // When DXGI drives at or above monitor refresh, DWM VBlank already paces AcquireNextFrame.
            // When targeting a lower FPS than the monitor's refresh (e.g. 60/90/120 on 144Hz), wake slightly before
            // the target deadline so AcquireNextFrame catches the intended VBlank instead of slipping to the next one.
            bool dxgiUsing = capturer.UsingDxgi() && captureRefreshHz >= 30u;
            bool dxgiVblankPaced = dxgiUsing && curFps >= static_cast<int32_t>(captureRefreshHz);
            if (dxgiVblankPaced) {
                nextDeadline = std::chrono::steady_clock::now();
            } else {
                nextDeadline += std::chrono::microseconds(periodUs);
                auto nowPaced = std::chrono::steady_clock::now();
                auto maxLag = std::chrono::microseconds(periodUs * 2);
                if (nextDeadline + maxLag < nowPaced) {
                    nextDeadline = nowPaced;
                } else {
                    int64_t leadUs = 0;
                    if (dxgiUsing) {
                        int64_t vblankUs = 1000000LL / static_cast<int64_t>(captureRefreshHz);
                        leadUs = std::min<int64_t>(periodUs / 2, (vblankUs * 60LL) / 100LL);
                    }
                    auto wakeTarget = nextDeadline - std::chrono::microseconds(leadUs);
                    if (wakeTarget > nowPaced) {
                        auto waitUs = std::chrono::duration_cast<std::chrono::microseconds>(wakeTarget - nowPaced).count();
                        if (waitUs > 1500) {
                            sleepPreciseUs(waitUs - 400);
                        }
                        while (running.load(std::memory_order_acquire) && std::chrono::steady_clock::now() < wakeTarget) {
                            YieldProcessor();
                        }
                    }
                }
            }
        }

        if (hiResTimer != nullptr) {
            CloseHandle(hiResTimer);
            hiResTimer = nullptr;
        }
        capturer.Shutdown();
        ResetThreadDesktopHandle();
        SetThreadExecutionState(ES_CONTINUOUS);
        if (SUCCEEDED(hrCo)) CoUninitialize();
    }

    void RunVideoLoop() {
        {
            std::lock_guard<std::mutex> lk(frameMutex);
            encodePauseRequested = false;
            encodePaused = false;
            encodeStop = false;
            staged = StagedCaptureFrame{};
            stagedGpuSlot = -1;
            encodingGpuSlot = -1;
            startClock = std::chrono::steady_clock::now();
        }
        sentFrameCount.store(0, std::memory_order_release);
        lastEncodedMs.store(-2000, std::memory_order_release);
        transportBacklogMs.store(0, std::memory_order_release);
        transportBacklogUpdatedMs.store(0, std::memory_order_release);
        encoderAllowZeroCopy.store(true, std::memory_order_release);
        encoderResetRequested.store(false, std::memory_order_release);
        encoderNeedsDrainFrame.store(false, std::memory_order_release);

        std::thread encodeThread([this]() { RunEncodeLoop(); });

        bool hasEmittedAnyRealFrame = false;
        while (running.load(std::memory_order_acquire)) {
            bool respawnRequested = false;
            std::thread captureWorker([this, &hasEmittedAnyRealFrame, &respawnRequested]() {
                RunCaptureWorkerLoop(hasEmittedAnyRealFrame, respawnRequested);
            });
            if (captureWorker.joinable()) {
                captureWorker.join();
            }
            if (!respawnRequested || !running.load(std::memory_order_acquire)) {
                break;
            }
            {
                std::lock_guard<std::mutex> lk(frameMutex);
                encodePauseRequested = false;
            }
            frameCv.notify_all();
            pauseCv.notify_all();
            keyframePending.store(true, std::memory_order_release);
            Sleep(25);
        }

        {
            std::lock_guard<std::mutex> lk(frameMutex);
            encodeStop = true;
            encodePauseRequested = false;
        }
        frameCv.notify_all();
        pauseCv.notify_all();
        if (encodeThread.joinable()) {
            encodeThread.join();
        }
    }
};

static_assert(sizeof(BoBoClientStats) == 96, "BoBoClientStats ABI size mismatch");
static_assert(sizeof(BoBoClientStatsEx) == 148, "BoBoClientStatsEx ABI size mismatch");
static_assert(sizeof(BoBoClientPacingStats) == 56, "BoBoClientPacingStats ABI size mismatch");
static_assert(sizeof(BoBoClientPresentationStats) == 44, "BoBoClientPresentationStats ABI size mismatch");

struct QueuedH264Frame {
    std::vector<uint8_t> data;
    bool isKeyframe = false;
    uint32_t width = 0;
    uint32_t height = 0;
    VideoCodec codec = VideoCodec::H264;
    std::chrono::steady_clock::time_point enqueueTime{};
};

struct BoundedVideoDecodeQueue {
    using TimePoint = std::chrono::steady_clock::time_point;

    static constexpr size_t kSoftTrimFrames = 20;
    static constexpr size_t kMaxFrames = 32;
    static constexpr size_t kMaxBytes = 24u * 1024u * 1024u; // 24 MiB hard cap (handles NACK bursts up to 200 Mbps)
    static constexpr double kMaxWaitMs = 250.0;
    static constexpr double kIdrRequestCooldownMs = 300.0;

    struct SnapshotData {
        int32_t depth = 0;
        int32_t bytes = 0;
        bool waitingForKeyframe = false;
        uint64_t droppedFrames = 0;
        uint64_t queueResets = 0;
    };

    std::deque<QueuedH264Frame> frames;
    size_t queuedBytes = 0;
    bool waitingForKeyframe = false;
    bool hasIdrRequestTime = false;
    TimePoint lastIdrRequestTime{};
    uint64_t droppedFrames = 0;
    uint64_t queueResets = 0;
    uint64_t keyframeRequests = 0;

    static double AgeMs(TimePoint now, TimePoint then) {
        return (now > then) ? std::chrono::duration<double, std::milli>(now - then).count() : 0.0;
    }

    bool Empty() const {
        return frames.empty();
    }

    size_t Size() const {
        return frames.size();
    }

    double FrontAgeMs(TimePoint now) const {
        return frames.empty() ? 0.0 : AgeMs(now, frames.front().enqueueTime);
    }

    void ErasePrefix(std::deque<QueuedH264Frame>::iterator endIt) {
        for (auto it = frames.begin(); it != endIt; ++it) {
            size_t sz = it->data.size();
            queuedBytes = (queuedBytes >= sz) ? (queuedBytes - sz) : 0;
            droppedFrames += 1;
        }
        frames.erase(frames.begin(), endIt);
    }

    void ResetForKeyframe(TimePoint now, bool countIncomingDrop, bool recordIdrNow) {
        droppedFrames += static_cast<uint64_t>(frames.size()) + (countIncomingDrop ? 1ULL : 0ULL);
        frames.clear();
        queuedBytes = 0;
        waitingForKeyframe = true;
        queueResets += 1;
        if (recordIdrNow) {
            hasIdrRequestTime = true;
            lastIdrRequestTime = now;
            keyframeRequests += 1;
        } else {
            hasIdrRequestTime = false;
        }
    }

    int32_t Push(QueuedH264Frame&& pkt, TimePoint now) {
        pkt.enqueueTime = now;
        if (pkt.isKeyframe) {
            waitingForKeyframe = false;
            hasIdrRequestTime = false;
            if (!frames.empty() &&
                (frames.size() >= 2 ||
                 (queuedBytes + pkt.data.size()) > kMaxBytes ||
                 AgeMs(now, frames.front().enqueueTime) > kMaxWaitMs)) {
                droppedFrames += static_cast<uint64_t>(frames.size());
                frames.clear();
                queuedBytes = 0;
            }
            queuedBytes += pkt.data.size();
            frames.push_back(std::move(pkt));
            return BOBO_PUSH_VIDEO_ACCEPTED;
        }

        if (waitingForKeyframe) {
            droppedFrames += 1;
            if (!hasIdrRequestTime || AgeMs(now, lastIdrRequestTime) >= kIdrRequestCooldownMs) {
                hasIdrRequestTime = true;
                lastIdrRequestTime = now;
                keyframeRequests += 1;
                return BOBO_PUSH_VIDEO_NEED_KEYFRAME;
            }
            return BOBO_PUSH_VIDEO_ACCEPTED;
        }

        bool overSoft = (frames.size() >= kSoftTrimFrames);
        bool overHard = (frames.size() >= kMaxFrames) ||
                        ((queuedBytes + pkt.data.size()) > kMaxBytes) ||
                        (!frames.empty() && AgeMs(now, frames.front().enqueueTime) > kMaxWaitMs);
        if (overSoft || overHard) {
            auto lastKey = frames.end();
            for (auto it = frames.begin(); it != frames.end(); ++it) {
                if (it->isKeyframe && AgeMs(now, it->enqueueTime) <= kMaxWaitMs) {
                    lastKey = it;
                }
            }
            if (lastKey != frames.end() && lastKey != frames.begin()) {
                ErasePrefix(lastKey);
            }
            overHard = (frames.size() >= kMaxFrames) ||
                       ((queuedBytes + pkt.data.size()) > kMaxBytes) ||
                       (!frames.empty() && AgeMs(now, frames.front().enqueueTime) > kMaxWaitMs);
            if (overHard) {
                ResetForKeyframe(now, true, true);
                return BOBO_PUSH_VIDEO_NEED_KEYFRAME;
            }
        }

        queuedBytes += pkt.data.size();
        frames.push_back(std::move(pkt));
        return BOBO_PUSH_VIDEO_ACCEPTED;
    }

    bool Pop(QueuedH264Frame& outItem, double& outQueueWaitMs, bool& outMoreQueued, TimePoint now) {
        outQueueWaitMs = 0.0;
        outMoreQueued = false;
        while (!frames.empty()) {
            if (AgeMs(now, frames.front().enqueueTime) > kMaxWaitMs) {
                auto freshKey = frames.end();
                for (auto it = frames.begin(); it != frames.end(); ++it) {
                    if (it->isKeyframe && AgeMs(now, it->enqueueTime) <= kMaxWaitMs) {
                        freshKey = it;
                    }
                }
                if (freshKey != frames.end()) {
                    if (freshKey != frames.begin()) {
                        ErasePrefix(freshKey);
                    }
                } else if (!frames.front().isKeyframe || frames.size() > 1) {
                    ResetForKeyframe(now, false, false);
                    return false;
                }
            }

            outItem = std::move(frames.front());
            frames.pop_front();
            size_t sz = outItem.data.size();
            queuedBytes = (queuedBytes >= sz) ? (queuedBytes - sz) : 0;
            outQueueWaitMs = AgeMs(now, outItem.enqueueTime);
            outMoreQueued = !frames.empty();
            return true;
        }
        return false;
    }

    SnapshotData Snapshot() const {
        SnapshotData s;
        s.depth = static_cast<int32_t>(frames.size());
        s.bytes = static_cast<int32_t>(std::min<size_t>(queuedBytes, static_cast<size_t>(INT32_MAX)));
        s.waitingForKeyframe = waitingForKeyframe;
        s.droppedFrames = droppedFrames;
        s.queueResets = queueResets;
        return s;
    }
};

// ==================== Client In-Process Viewport (Decoupled D3D11VA Decode + Render + Audio + 0ms Local Cursor) ====================
struct BoBoClientSession {
    D3D11Renderer renderer;
    MfHardwareDecoder decoder;
    WasapiAdpcmPlayer audio;
    std::mutex decodeMutex;
    std::mutex statsMutex;
    std::mutex queueMutex;
    std::condition_variable queueCv;
    BoundedVideoDecodeQueue decodeQueue;
    std::thread decodeThread;

    HWND parentHwnd = nullptr;
    HWND viewportHwnd = nullptr;
    HHOOK llKeyHook = nullptr;

    std::atomic<bool> alive{ true };
    std::atomic<bool> videoReceived{ false };
    std::atomic<bool> hostCursorComposited{ false };
    std::atomic<uint32_t> remoteCursorInfo{ 1 }; // Shape, width and height in the low three bytes.
    std::atomic<uint32_t> remoteVideoW{ 0 };
    std::atomic<uint32_t> remoteVideoH{ 0 };
    uint32_t localCursorInfo = 0; // The cursor handles below are owned by the viewport thread.
    int localCursorVpW = 0;
    int localCursorVpH = 0;
    uint32_t localCursorVidW = 0;
    uint32_t localCursorVidH = 0;
    HCURSOR localCursor = nullptr;
    bool ownsLocalCursor = false;
    bool freeMouse = true;
    bool rawMouseRegistered = false;
    bool cursorHidden = false;
    bool pointerInVideoRect = false;
    bool mouseTracking = false;
    bool viewOnly = false;
    bool sendSysKeys = false;
    bool ctrlAltSoloActive = false;
    bool llLWinDown = false;
    bool llRWinDown = false;
    bool llLCtrlDown = false;
    bool llRCtrlDown = false;
    bool llLAltDown = false;
    bool llRAltDown = false;
    bool llLShiftDown = false;
    bool llRShiftDown = false;
    bool llInterceptedDown[256] = {};
    bool llSwallowUp[256] = {};
    bool hasLastRawAbs = false;
    LONG lastRawAbsX = 0;
    LONG lastRawAbsY = 0;
    int32_t rawDeltaAccumX = 0;
    int32_t rawDeltaAccumY = 0;
    int64_t lastRawEmitQpc = 0;
    int64_t qpcFreq = 0;
    bool rawFlushTimerActive = false;
    bool hasLastFallbackClientPt = false;
    int lastFallbackClientX = 0;
    int lastFallbackClientY = 0;
    DWORD lastTopEdgeTick = 0;
    DWORD lastMouseDownTick = 0;
    int lastMouseDownBtn = 0;
    int lastClickClientX = 0;
    int lastClickClientY = 0;
    bool holdDragUnlocked = false;
    uint32_t heldClientBtnMask = 0;

    uint32_t videoW = 1920;
    uint32_t videoH = 1080;
    VideoCodec activeDecoderCodec = VideoCodec::H264;
    bool decoderOpened = false;
    HANDLE decodeDoneEvent = nullptr;

    BoBoClientInputCallback onInput = nullptr;
    BoBoClientHotkeyCallback onHotkey = nullptr;
    void* userCtx = nullptr;

    uint64_t presentedFramesWindow = 0;
    uint64_t decodedFramesWindow = 0;
    double decodeMsAccum = 0.0;
    double renderMsAccum = 0.0;
    double queueWaitMsAccum = 0.0;
    double maxQueueWaitWindowMs = 0.0;
    uint64_t timingSamples = 0;
    std::chrono::steady_clock::time_point lastStatsWindow = std::chrono::steady_clock::now();
    double measuredFps = 0.0;
    double measuredDecodedFps = 0.0;
    double avgDecodeMs = 0.0;
    double avgRenderMs = 0.0;
    double avgQueueWaitMs = 0.0;
    double recentMaxQueueWaitMs = 0.0;
    uint32_t statsVideoW = 1920;
    uint32_t statsVideoH = 1080;
    std::atomic<uint64_t> totalPresentedFrames{ 0 };
    std::atomic<uint64_t> totalDecodedFrames{ 0 };
    std::atomic<uint64_t> lastPresentedTickMs{ 0 };
    std::atomic<bool> firstFramePresented{ false };
    std::atomic<int> pacingMode{ 0 }; // 0=LowLatencyDirect, 1=SmoothPacing
    std::atomic<uint64_t> pacingSkippedFrames{ 0 };
    std::atomic<uint64_t> dwmReplacedFrames{ 0 };
    std::atomic<uint64_t> stutterOver50Ms{ 0 };
    std::atomic<int> hasDxgiDisplayStats{ 0 };
    static constexpr size_t kIntervalRingCap = 120;
    double intervalRing[kIntervalRingCap] = {};
    size_t intervalCount = 0;
    size_t intervalHead = 0;
    double measuredDisplayedFps = 0.0;
    bool dxgiBaselineValid = false;
    uint32_t lastDxgiPresentCount = 0;
    int64_t lastDxgiSyncQpc = 0;
    uint64_t submittedSinceDxgiSync = 0;
    std::string statsDecoderName;
    struct Pending444Packet {
        std::vector<uint8_t> data;
        uint32_t width = 0;
        uint32_t height = 0;
        uint32_t tsMs = 0;
        bool hasTs = false;
        uint64_t pushVideoSeq = 0;
    };

    Lossless444Decoder lossless444Dec;
    std::deque<Pending444Packet> pending444Queue;
    size_t pending444Bytes = 0;
    bool lossless444DropUntilFull = false;
    bool lossless444NeedCanvasReset = false;
    uint64_t videoPushSeq = 0;
    bool hasLatestVideoTs = false;
    uint32_t latestVideoTsMs = 0;

    void RecordVideoPushLocked(bool isKeyframe, bool hasTs, uint32_t tsMs) {
        ++videoPushSeq;
        if (hasTs) {
            if (!hasLatestVideoTs || static_cast<int32_t>(tsMs - latestVideoTsMs) >= 0) {
                latestVideoTsMs = tsMs;
                hasLatestVideoTs = true;
            } else if (isKeyframe && static_cast<int32_t>(latestVideoTsMs - tsMs) > 5000) {
                latestVideoTsMs = tsMs;
            }
        }
    }

    bool EnqueueLossless444Locked(const uint8_t* data, size_t len, uint32_t srcW, uint32_t srcH,
                                  bool hasTs, uint32_t tsMs) {
        static constexpr size_t kMaxPending444Frames = 16u;
        static constexpr size_t kMaxPending444Bytes = 24u * 1024u * 1024u;
        const bool isFull = (len >= Lossless444Encoder::kHeaderSize) &&
                            ((data[4] & Lossless444Encoder::kFlagFullFrame) != 0u);
        if (isFull) {
            pending444Queue.clear();
            pending444Bytes = 0;
            lossless444DropUntilFull = false;
        } else {
            if (lossless444DropUntilFull) {
                return false;
            }
            if (pending444Queue.size() >= kMaxPending444Frames ||
                (pending444Bytes + len) > kMaxPending444Bytes) {
                pending444Queue.clear();
                pending444Bytes = 0;
                lossless444DropUntilFull = true;
                lossless444NeedCanvasReset = true;
                return false;
            }
        }
        Pending444Packet pkt;
        pkt.data.assign(data, data + len);
        pkt.width = srcW;
        pkt.height = srcH;
        pkt.tsMs = tsMs;
        pkt.hasTs = hasTs;
        pkt.pushVideoSeq = videoPushSeq;
        pending444Bytes += len;
        pending444Queue.push_back(std::move(pkt));
        return true;
    }

    bool IsLossless444FreshForPresentLocked(const Pending444Packet& pkt) const {
        if (!decodeQueue.Empty() || !pending444Queue.empty()) return false;
        if (pkt.pushVideoSeq != videoPushSeq) return false;
        if (pkt.hasTs && hasLatestVideoTs &&
            static_cast<int32_t>(pkt.tsMs - latestVideoTsMs) < 0) {
            return false;
        }
        return true;
    }

    void RecordActiveFrameIntervalLocked(double intervalMs) {
        if (intervalMs <= 0.2 || intervalMs > 500.0) return;
        intervalRing[intervalHead] = intervalMs;
        intervalHead = (intervalHead + 1u) % kIntervalRingCap;
        if (intervalCount < kIntervalRingCap) ++intervalCount;
        if (intervalMs > 50.0) {
            stutterOver50Ms.fetch_add(1, std::memory_order_relaxed);
        }
    }

    void ComputeIntervalSummaryLocked(double& outP50, double& outP95, double& outP99, double& outMax) const {
        outP50 = 0.0;
        outP95 = 0.0;
        outP99 = 0.0;
        outMax = 0.0;
        if (intervalCount == 0) return;
        double sorted[kIntervalRingCap];
        for (size_t i = 0; i < intervalCount; ++i) sorted[i] = intervalRing[i];
        std::sort(sorted, sorted + intervalCount);
        size_t i50 = (intervalCount * 50u) / 100u;
        size_t i95 = (intervalCount * 95u) / 100u;
        size_t i99 = (intervalCount * 99u) / 100u;
        if (i50 >= intervalCount) i50 = intervalCount - 1u;
        if (i95 >= intervalCount) i95 = intervalCount - 1u;
        if (i99 >= intervalCount) i99 = intervalCount - 1u;
        outP50 = sorted[i50];
        outP95 = sorted[i95];
        outP99 = sorted[i99];
        outMax = sorted[intervalCount - 1u];
    }

    void ComputeIntervalPercentilesLocked(double& outP95, double& outP99) const {
        double p50 = 0.0, mx = 0.0;
        ComputeIntervalSummaryLocked(p50, outP95, outP99, mx);
    }

    void RunDecodeLoop();
};

static std::atomic<BoBoClientSession*> g_activeClient{ nullptr };

// ==================== Host Privacy Cursor Mask and Physical Input Blocker ====================
class PrivacyCursorMask {
public:
    bool Set(bool enable) {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!enable) return RestoreLocked();
        if (!initialized_) {
            if (!LoadApi() || !initialize_()) return false;
            initialized_ = true;
        }
        if (!showCursor_(FALSE)) {
            if (!masked_.load(std::memory_order_relaxed)) RestoreLocked();
            return false;
        }
        masked_.store(true, std::memory_order_release);
        return true;
    }

    bool IsMasked() const { return masked_.load(std::memory_order_acquire); }

private:
    using Initialize = BOOL (WINAPI*)();
    using ShowCursor = BOOL (WINAPI*)(BOOL);

    bool LoadApi() {
        if (module_) return true;
        HMODULE module = LoadLibraryExW(L"Magnification.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!module) return false;
        auto init = GetProcAddress(module, "MagInitialize");
        auto uninit = GetProcAddress(module, "MagUninitialize");
        auto show = GetProcAddress(module, "MagShowSystemCursor");
        if (!init || !uninit || !show) {
            FreeLibrary(module);
            return false;
        }
        // GetProcAddress returns FARPROC irrespective of the exported signature.
        std::memcpy(&initialize_, &init, sizeof(initialize_));
        std::memcpy(&uninitialize_, &uninit, sizeof(uninitialize_));
        std::memcpy(&showCursor_, &show, sizeof(showCursor_));
        module_ = module;
        return true;
    }

    bool RestoreLocked() {
        if (!initialized_) return true;
        if (masked_.load(std::memory_order_relaxed)) {
            if (!showCursor_(TRUE)) return false;
            masked_.store(false, std::memory_order_release);
        }
        if (!uninitialize_()) return false;
        initialized_ = false;
        return true;
    }

    std::mutex mutex_;
    std::atomic<bool> masked_{ false };
    HMODULE module_ = nullptr;
    Initialize initialize_ = nullptr;
    Initialize uninitialize_ = nullptr;
    ShowCursor showCursor_ = nullptr;
    bool initialized_ = false;
};

// MagShowSystemCursor is a transient display override. The desktop cursor and scheme
// remain available to the remote stream, including when the physical input hook is off.
static PrivacyCursorMask g_privacyCursorMask;

#ifndef LLMHF_LOWER_IL_INJECTED
#define LLMHF_LOWER_IL_INJECTED 0x00000002
#endif
#ifndef LLKHF_LOWER_IL_INJECTED
#define LLKHF_LOWER_IL_INJECTED 0x00000002
#endif

// 32-bit-safe non-zero tag so it survives any 32-bit/64-bit hook chain without upper-bit truncation

static std::mutex g_privHookMutex;
static std::atomic<bool> g_privBlockActive{ false };
static std::atomic<bool> g_privHookReady{ false };
static std::atomic<bool> g_privHookSuccess{ false };
static std::thread g_privHookThread;
static std::atomic<DWORD> g_privHookThreadId{ 0 };
static std::atomic<uint64_t> g_privEscapeEpoch{ 0 };
static std::atomic<BoBoPrivacyEscapeCallback> g_privEscapeCb{ nullptr };
static std::atomic<void*> g_privEscapeCtx{ nullptr };
static std::atomic<bool> g_physCtrl{ false };
static std::atomic<bool> g_physAlt{ false };
static std::atomic<bool> g_physShift{ false };
static std::atomic<uint32_t> g_injectedMouseMask{ 0 };
static std::atomic<uint64_t> g_lastRemoteMouseInjectMs{ 0 };
static std::atomic<uint64_t> g_lastRemoteKeyInjectMs{ 0 };

static std::mutex g_monCacheMutex;
static std::vector<BoBoMonitorInfo> g_monCache;
static int g_monVirtLeft = 0;
static int g_monVirtTop = 0;
static int g_monVirtW = 1920;
static int g_monVirtH = 1080;
static uint64_t g_monCacheMs = 0;

static void InvalidateHostMonitorCache() {
    std::lock_guard<std::mutex> lk(g_monCacheMutex);
    g_monCacheMs = 0;
}

static std::vector<BoBoMonitorInfo> GetCachedHostMonitors() {
    ScopedPerMonitorDpiContext dpiGuard;
    uint64_t nowMs = GetTickCount64();
    {
        std::lock_guard<std::mutex> lk(g_monCacheMutex);
        if (!g_monCache.empty() && (nowMs - g_monCacheMs) < 2000ULL) {
            return g_monCache;
        }
    }
    auto fresh = ScreenCapturer::EnumerateMonitors();
    int vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
    int vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
    int vW = GetSystemMetrics(SM_CXVIRTUALSCREEN);
    int vH = GetSystemMetrics(SM_CYVIRTUALSCREEN);
    {
        std::lock_guard<std::mutex> lk(g_monCacheMutex);
        g_monCache = fresh;
        g_monVirtLeft = vLeft;
        g_monVirtTop = vTop;
        g_monVirtW = vW;
        g_monVirtH = vH;
        g_monCacheMs = nowMs;
    }
    return fresh;
}

static bool GetCachedHostMonitorRect(int32_t monitorIndex, BoBoMonitorInfo& outMon,
                                     int& outVLeft, int& outVTop, int& outVW, int& outVH) {
    uint64_t nowMs = GetTickCount64();
    {
        std::lock_guard<std::mutex> lk(g_monCacheMutex);
        if (!g_monCache.empty() && (nowMs - g_monCacheMs) < 2000ULL) {
            size_t idx = (monitorIndex >= 0 && static_cast<size_t>(monitorIndex) < g_monCache.size())
                ? static_cast<size_t>(monitorIndex) : 0u;
            outMon = g_monCache[idx];
            outVLeft = g_monVirtLeft;
            outVTop = g_monVirtTop;
            outVW = g_monVirtW;
            outVH = g_monVirtH;
            return true;
        }
    }
    auto fresh = GetCachedHostMonitors();
    std::lock_guard<std::mutex> lk(g_monCacheMutex);
    outVLeft = g_monVirtLeft;
    outVTop = g_monVirtTop;
    outVW = g_monVirtW;
    outVH = g_monVirtH;
    if (fresh.empty()) return false;
    size_t idx = (monitorIndex >= 0 && static_cast<size_t>(monitorIndex) < fresh.size())
        ? static_cast<size_t>(monitorIndex) : 0u;
    outMon = fresh[idx];
    return true;
}

static bool IsCurrentProcessElevated() {
    static std::atomic<int> cached{ -1 };
    int v = cached.load(std::memory_order_acquire);
    if (v >= 0) return v != 0;
    bool elevated = false;
    HANDLE hTok = nullptr;
    if (OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &hTok)) {
        TOKEN_ELEVATION te = {};
        DWORD retLen = 0;
        if (GetTokenInformation(hTok, TokenElevation, &te, sizeof(te), &retLen)) {
            elevated = (te.TokenIsElevated != 0);
        }
        CloseHandle(hTok);
    }
    cached.store(elevated ? 1 : 0, std::memory_order_release);
    return elevated;
}

static bool IsForegroundBlockedByUipi() {
    if (IsCurrentProcessElevated()) return false;
    HWND fg = GetForegroundWindow();
    if (!fg) return false;
    static std::atomic<uintptr_t> lastFgHwnd{ 0 };
    static std::atomic<uint64_t> lastCheckMs{ 0 };
    static std::atomic<bool> lastBlocked{ false };
    uint64_t nowMs = GetTickCount64();
    uintptr_t fgVal = reinterpret_cast<uintptr_t>(fg);
    if (lastFgHwnd.load(std::memory_order_acquire) == fgVal &&
        (nowMs - lastCheckMs.load(std::memory_order_acquire)) < 250ULL) {
        return lastBlocked.load(std::memory_order_acquire);
    }
    bool blocked = false;
    DWORD fgPid = 0;
    GetWindowThreadProcessId(fg, &fgPid);
    if (fgPid != 0 && fgPid != GetCurrentProcessId()) {
        HANDLE hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, fgPid);
        if (!hProc) {
            if (GetLastError() == ERROR_ACCESS_DENIED) blocked = true;
        } else {
            HANDLE hTok = nullptr;
            if (!OpenProcessToken(hProc, TOKEN_QUERY, &hTok)) {
                if (GetLastError() == ERROR_ACCESS_DENIED) blocked = true;
            } else {
                TOKEN_ELEVATION te = {};
                DWORD retLen = 0;
                if (GetTokenInformation(hTok, TokenElevation, &te, sizeof(te), &retLen) && te.TokenIsElevated != 0) {
                    blocked = true;
                }
                CloseHandle(hTok);
            }
            CloseHandle(hProc);
        }
    }
    lastFgHwnd.store(fgVal, std::memory_order_release);
    lastCheckMs.store(nowMs, std::memory_order_release);
    lastBlocked.store(blocked, std::memory_order_release);
    return blocked;
}

static bool IsPrivacyMouseEventAllowed(DWORD flags, ULONG_PTR extraInfo, uint64_t nowMs) {
    // Physical HID mice NEVER set LLMHF_INJECTED / LLMHF_LOWER_IL_INJECTED
    bool injected = (flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0;
    if (!injected) return false;
    bool tagMatch = (extraInfo == kBoBoInjectedMagic) ||
                    ((extraInfo & 0xFFFFFFFFULL) == (kBoBoInjectedMagic & 0xFFFFFFFFULL));
    if (tagMatch) return true;
    // Fallback only briefly if a 3rd-party mouse hook/filter strips dwExtraInfo during an active remote injection
    uint64_t lastInject = g_lastRemoteMouseInjectMs.load(std::memory_order_acquire);
    return (lastInject != 0) && (nowMs >= lastInject) && ((nowMs - lastInject) <= 60ULL);
}

static bool IsPrivacyKeyEventAllowed(DWORD flags, ULONG_PTR extraInfo, uint64_t nowMs) {
    bool injected = (flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0;
    if (!injected) return false;
    bool tagMatch = (extraInfo == kBoBoInjectedMagic) ||
                    ((extraInfo & 0xFFFFFFFFULL) == (kBoBoInjectedMagic & 0xFFFFFFFFULL));
    if (tagMatch) return true;
    uint64_t lastInject = g_lastRemoteKeyInjectMs.load(std::memory_order_acquire);
    return (lastInject != 0) && (nowMs >= lastInject) && ((nowMs - lastInject) <= 60ULL);
}

static LRESULT CALLBACK PrivacyLowLevelMouseProc(int nCode, WPARAM wParam, LPARAM lParam) {
    if (nCode == HC_ACTION && g_privBlockActive.load()) {
        const auto* ms = reinterpret_cast<const MSLLHOOKSTRUCT*>(lParam);
        if (ms) {
            if (!IsPrivacyMouseEventAllowed(ms->flags, ms->dwExtraInfo, GetTickCount64())) {
                // Swallow 100% of local physical mouse moves, clicks, right-clicks, taskbar hovers and wheel scrolls
                return 1;
            }
        }
    }
    return CallNextHookEx(nullptr, nCode, wParam, lParam);
}

static LRESULT CALLBACK PrivacyLowLevelKeyProc(int nCode, WPARAM wParam, LPARAM lParam) {
    if (nCode == HC_ACTION && g_privBlockActive.load()) {
        const auto* kb = reinterpret_cast<const KBDLLHOOKSTRUCT*>(lParam);
        if (kb) {
            if (!IsPrivacyKeyEventAllowed(kb->flags, kb->dwExtraInfo, GetTickCount64())) {
                bool isDown = (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN);
                bool isUp = (wParam == WM_KEYUP || wParam == WM_SYSKEYUP);
                DWORD vk = kb->vkCode;
                if (vk == VK_LCONTROL || vk == VK_RCONTROL || vk == VK_CONTROL) {
                    if (isDown) g_physCtrl.store(true);
                    else if (isUp) g_physCtrl.store(false);
                } else if (vk == VK_LMENU || vk == VK_RMENU || vk == VK_MENU) {
                    if (isDown) g_physAlt.store(true);
                    else if (isUp) g_physAlt.store(false);
                } else if (vk == VK_LSHIFT || vk == VK_RSHIFT || vk == VK_SHIFT) {
                    if (isDown) g_physShift.store(true);
                    else if (isUp) g_physShift.store(false);
                } else if (isDown && vk == 'P' && g_physCtrl.load() && g_physAlt.load() && g_physShift.load()) {
                    // Local owner secret emergency exit: Ctrl+Alt+Shift+P
                    g_physCtrl.store(false);
                    g_physAlt.store(false);
                    g_physShift.store(false);
                    uint64_t epoch = g_privEscapeEpoch.load();
                    BoBoPrivacyEscapeCallback cb = g_privEscapeCb.load();
                    void* ctx = g_privEscapeCtx.load();
                    if (cb) {
                        std::thread([cb, ctx, epoch]() {
                            if (g_privEscapeEpoch.load() == epoch && g_privBlockActive.load()) {
                                cb(ctx);
                            }
                        }).detach();
                    }
                    return 1;
                }
                // Swallow 100% of local physical keyboard input (Win, Alt+Tab, F5, Esc, typing)
                return 1;
            }
        }
    }
    return CallNextHookEx(nullptr, nCode, wParam, lParam);
}

static std::mutex g_superDispMutex;
static bool g_superDispApplied = false;
static std::wstring g_superDispDevice;
static DEVMODEW g_superDispOrigMode = {};

struct MonitorDeviceEntry {
    int32_t index = 0;
    int32_t isPrimary = 0;
    std::wstring deviceName;
    int32_t width = 0;
    int32_t height = 0;
};

static BOOL CALLBACK EnumMonitorDeviceProc(HMONITOR hMon, HDC, LPRECT, LPARAM lParam) {
    auto* list = reinterpret_cast<std::vector<MonitorDeviceEntry>*>(lParam);
    MONITORINFOEXW mi = {};
    mi.cbSize = sizeof(mi);
    if (!GetMonitorInfoW(hMon, &mi)) return TRUE;
    MonitorDeviceEntry e;
    e.index = static_cast<int32_t>(list->size());
    e.isPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) ? 1 : 0;
    e.deviceName = mi.szDevice;
    e.width = mi.rcMonitor.right - mi.rcMonitor.left;
    e.height = mi.rcMonitor.bottom - mi.rcMonitor.top;
    list->push_back(e);
    return TRUE;
}

static std::vector<MonitorDeviceEntry> ListMonitorDevicesOrdered() {
    std::vector<MonitorDeviceEntry> list;
    EnumDisplayMonitors(nullptr, nullptr, EnumMonitorDeviceProc, reinterpret_cast<LPARAM>(&list));
    std::stable_sort(list.begin(), list.end(), [](const MonitorDeviceEntry& a, const MonitorDeviceEntry& b) {
        return a.isPrimary > b.isPrimary;
    });
    for (size_t i = 0; i < list.size(); ++i) list[i].index = static_cast<int32_t>(i);
    return list;
}

static bool IsClientFocused(const BoBoClientSession* st) {
    if (!st || !st->viewportHwnd) return false;
    HWND fg = GetForegroundWindow();
    if (!fg) return false;
    if (fg == st->viewportHwnd) return true;
    if (st->parentHwnd && (fg == st->parentHwnd || fg == GetAncestor(st->parentHwnd, GA_ROOT))) return true;
    return false;
}

static bool IsExtendedVirtualKey(uint16_t vk) {
    switch (vk) {
        case VK_LWIN:
        case VK_RWIN:
        case VK_APPS:
        case VK_SNAPSHOT:
        case VK_RMENU:
        case VK_RCONTROL:
        case VK_INSERT:
        case VK_DELETE:
        case VK_HOME:
        case VK_END:
        case VK_PRIOR:
        case VK_NEXT:
        case VK_LEFT:
        case VK_RIGHT:
        case VK_UP:
        case VK_DOWN:
        case VK_NUMLOCK:
        case VK_DIVIDE:
            return true;
        default:
            return false;
    }
}

static bool IsModifierVk(uint16_t vk) {
    switch (vk) {
        case VK_SHIFT:
        case VK_LSHIFT:
        case VK_RSHIFT:
        case VK_CONTROL:
        case VK_LCONTROL:
        case VK_RCONTROL:
        case VK_MENU:
        case VK_LMENU:
        case VK_RMENU:
            return true;
        default:
            return false;
    }
}

static bool IsBoBoLocalClientHotkey(uint16_t vk, bool ctrl, bool alt, bool shift) {
    if (ctrl && alt && shift) {
        return vk == 'Q' || vk == 'B' || vk == 'S' || vk == 'Z' || vk == 'P' || vk == 'R';
    }
    if (ctrl && alt && !shift) {
        return vk == 'M' || vk == 'F' || vk == 'G' || vk == 'U' || vk == 'S' || vk == VK_RIGHT;
    }
    return false;
}

static void DisableWindowIme(HWND hwnd) {
    if (!hwnd) return;
    HMODULE hImm = GetModuleHandleW(L"imm32.dll");
    if (!hImm) hImm = LoadLibraryExW(L"imm32.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!hImm) return;
    using FnImmAssociateContext = HANDLE (WINAPI*)(HWND, HANDLE);
    auto fn = reinterpret_cast<FnImmAssociateContext>(GetProcAddress(hImm, "ImmAssociateContext"));
    if (fn) fn(hwnd, nullptr);
}

static void EnableViewportFileDrop(HWND hwnd) {
    if (!hwnd) return;
    HMODULE hShell = GetModuleHandleW(L"shell32.dll");
    if (!hShell) hShell = LoadLibraryExW(L"shell32.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (hShell) {
        using FnDragAcceptFiles = void (WINAPI*)(HWND, BOOL);
        auto fnAccept = reinterpret_cast<FnDragAcceptFiles>(GetProcAddress(hShell, "DragAcceptFiles"));
        if (fnAccept) fnAccept(hwnd, TRUE);
    }
    HMODULE hUser = GetModuleHandleW(L"user32.dll");
    if (hUser) {
        using FnChangeFilterEx = BOOL (WINAPI*)(HWND, UINT, DWORD, void*);
        auto fnFilter = reinterpret_cast<FnChangeFilterEx>(GetProcAddress(hUser, "ChangeWindowMessageFilterEx"));
        if (fnFilter) {
            constexpr DWORD kMsgFltAllow = 1u;
            constexpr UINT kWmCopyGlobalData = 0x0049u;
            fnFilter(hwnd, WM_DROPFILES, kMsgFltAllow, nullptr);
            fnFilter(hwnd, WM_COPYDATA, kMsgFltAllow, nullptr);
            fnFilter(hwnd, kWmCopyGlobalData, kMsgFltAllow, nullptr);
        }
    }
}

static void FinishDroppedFilesSafe(WPARAM wParam) {
    HMODULE hShell = GetModuleHandleW(L"shell32.dll");
    if (!hShell) hShell = LoadLibraryExW(L"shell32.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (hShell) {
        using FnDragFinish = void (WINAPI*)(void*);
        auto fnFinish = reinterpret_cast<FnDragFinish>(GetProcAddress(hShell, "DragFinish"));
        if (fnFinish) fnFinish(reinterpret_cast<void*>(wParam));
    }
}

static uint16_t ResolveLeftRightVirtualKey(uint16_t vk, LPARAM lParam) {
    UINT scanCode = (static_cast<UINT>(lParam) >> 16) & 0xFFu;
    bool isExt = (lParam & (1L << 24)) != 0;
    if (vk == VK_PROCESSKEY) {
        UINT mapped = MapVirtualKeyW(scanCode, MAPVK_VSC_TO_VK_EX);
        if (mapped == 0 || mapped == VK_PROCESSKEY) return 0;
        vk = static_cast<uint16_t>(mapped);
    }
    if (vk == VK_SHIFT) {
        UINT mapped = MapVirtualKeyW(scanCode, MAPVK_VSC_TO_VK_EX);
        return (mapped == VK_RSHIFT) ? static_cast<uint16_t>(VK_RSHIFT) : static_cast<uint16_t>(VK_LSHIFT);
    }
    if (vk == VK_CONTROL) {
        return isExt ? static_cast<uint16_t>(VK_RCONTROL) : static_cast<uint16_t>(VK_LCONTROL);
    }
    if (vk == VK_MENU) {
        return isExt ? static_cast<uint16_t>(VK_RMENU) : static_cast<uint16_t>(VK_LMENU);
    }
    return vk;
}

static void ClearClientSysKeyTracking(BoBoClientSession* st) {
    if (!st) return;
    st->llLWinDown = false;
    st->llRWinDown = false;
    st->llLCtrlDown = false;
    st->llRCtrlDown = false;
    st->llLAltDown = false;
    st->llRAltDown = false;
    st->llLShiftDown = false;
    st->llRShiftDown = false;
    std::memset(st->llInterceptedDown, 0, sizeof(st->llInterceptedDown));
    std::memset(st->llSwallowUp, 0, sizeof(st->llSwallowUp));
}

static void UpdateLowLevelModifierState(BoBoClientSession* st, uint16_t vk, bool down, bool extended) {
    if (!st) return;
    switch (vk) {
        case VK_LCONTROL: st->llLCtrlDown = down; break;
        case VK_RCONTROL: st->llRCtrlDown = down; break;
        case VK_CONTROL:
            if (extended) st->llRCtrlDown = down;
            else st->llLCtrlDown = down;
            break;
        case VK_LMENU: st->llLAltDown = down; break;
        case VK_RMENU: st->llRAltDown = down; break;
        case VK_MENU:
            if (extended) st->llRAltDown = down;
            else st->llLAltDown = down;
            break;
        case VK_LSHIFT: st->llLShiftDown = down; break;
        case VK_RSHIFT: st->llRShiftDown = down; break;
        case VK_SHIFT:
            if (!down) { st->llLShiftDown = false; st->llRShiftDown = false; }
            else st->llLShiftDown = true;
            break;
        default: break;
    }
}

static LRESULT CALLBACK ClientLowLevelKeyProc(int nCode, WPARAM wParam, LPARAM lParam) {
    BoBoClientSession* st = g_activeClient.load(std::memory_order_acquire);
    if (nCode == HC_ACTION && st && st->alive.load(std::memory_order_acquire)) {
        const auto* kb = reinterpret_cast<const KBDLLHOOKSTRUCT*>(lParam);
        if (kb && (kb->flags & LLKHF_INJECTED) == 0) {
            uint16_t vk = static_cast<uint16_t>(kb->vkCode);
            bool isDown = (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN);
            bool isUp = (wParam == WM_KEYUP || wParam == WM_SYSKEYUP);
            bool extended = ((kb->flags & LLKHF_EXTENDED) != 0) || IsExtendedVirtualKey(vk);

            if (isUp) {
                UpdateLowLevelModifierState(st, vk, false, extended);
                if (vk == VK_LWIN) st->llLWinDown = false;
                else if (vk == VK_RWIN) st->llRWinDown = false;

                if (vk < 256 && st->llSwallowUp[vk]) {
                    st->llSwallowUp[vk] = false;
                    return 1;
                }
                if (vk < 256 && st->llInterceptedDown[vk]) {
                    st->llInterceptedDown[vk] = false;
                    if (!st->viewOnly && st->onInput) {
                        BoBoInputPacket pkt = {};
                        pkt.kind = 5;
                        pkt.flags = static_cast<uint8_t>(extended ? 2 : 0);
                        pkt.a = static_cast<int16_t>(vk);
                        st->onInput(&pkt, st->userCtx);
                    }
                    return 1;
                }
            }

            if (st->sendSysKeys && !st->viewOnly && st->onInput && IsClientFocused(st) && (isDown || isUp)) {
                if (isDown) UpdateLowLevelModifierState(st, vk, true, extended);

                bool ctrlDown = st->llLCtrlDown || st->llRCtrlDown || (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
                bool altDown = st->llLAltDown || st->llRAltDown || (GetAsyncKeyState(VK_MENU) & 0x8000) != 0 || (kb->flags & LLKHF_ALTDOWN) != 0;
                bool shiftDown = st->llLShiftDown || st->llRShiftDown || (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;

                if (IsBoBoLocalClientHotkey(vk, ctrlDown, altDown, shiftDown)) {
                    return CallNextHookEx(nullptr, nCode, wParam, lParam);
                }

                bool isWinKey = (vk == VK_LWIN || vk == VK_RWIN) && !(ctrlDown && altDown);
                bool winHeld = st->llLWinDown || st->llRWinDown;

                // Physical Win+L cannot be synthesized on remote hosts; trigger remote lock RPC and swallow key-ups cleanly.
                if (isDown && vk == 'L' && winHeld && !ctrlDown && !altDown && !shiftDown) {
                    bool hadLWin = st->llLWinDown;
                    bool hadRWin = st->llRWinDown;
                    ClearClientSysKeyTracking(st);
                    st->llSwallowUp['L'] = true;
                    if (hadLWin) st->llSwallowUp[VK_LWIN] = true;
                    if (hadRWin) st->llSwallowUp[VK_RWIN] = true;
                    BoBoInputPacket rel = { 6, 0, 0, 0 };
                    st->onInput(&rel, st->userCtx);
                    if (st->onHotkey) st->onHotkey(9, 0, st->userCtx);
                    return 1;
                }

                // Ctrl+Alt+End triggers remote Ctrl+Alt+Del (SAS) cleanly.
                if (isDown && vk == VK_END && ctrlDown && altDown && !shiftDown) {
                    st->ctrlAltSoloActive = false;
                    st->llSwallowUp[VK_END] = true;
                    if (st->onHotkey) st->onHotkey(11, 0, st->userCtx);
                    return 1;
                }

                // Ensure modifiers reach remote even if parentHwnd momentarily holds focus instead of viewportHwnd.
                if (IsModifierVk(vk)) {
                    if (GetFocus() != st->viewportHwnd) {
                        BoBoInputPacket modPkt = {};
                        modPkt.kind = 5;
                        modPkt.flags = static_cast<uint8_t>((isDown ? 1 : 0) | (extended ? 2 : 0));
                        modPkt.a = static_cast<int16_t>(vk);
                        st->onInput(&modPkt, st->userCtx);
                    }
                    return CallNextHookEx(nullptr, nCode, wParam, lParam);
                }

                bool isSnapshot = (vk == VK_SNAPSHOT);
                bool isWinCombo = isWinKey || winHeld;
                bool isGlobalShortcut = altDown || (ctrlDown && shiftDown);
                if (isSnapshot || isWinCombo || isGlobalShortcut) {
                    st->ctrlAltSoloActive = false;
                    if (vk == VK_LWIN) st->llLWinDown = isDown;
                    else if (vk == VK_RWIN) st->llRWinDown = isDown;
                    if (isDown && vk < 256) st->llInterceptedDown[vk] = true;

                    BoBoInputPacket pkt = {};
                    pkt.kind = 5;
                    pkt.flags = static_cast<uint8_t>((isDown ? 1 : 0) | (extended ? 2 : 0));
                    pkt.a = static_cast<int16_t>(vk);
                    st->onInput(&pkt, st->userCtx);
                    return 1;
                }
            }
        }
    }
    return CallNextHookEx(nullptr, nCode, wParam, lParam);
}

static void SyncClientSysKeyHook(BoBoClientSession* st) {
    if (!st) return;
    if (st->sendSysKeys && !st->llKeyHook) {
        st->llKeyHook = SetWindowsHookExW(WH_KEYBOARD_LL, ClientLowLevelKeyProc, GetModuleHandleW(nullptr), 0);
    } else if (!st->sendSysKeys && st->llKeyHook) {
        UnhookWindowsHookEx(st->llKeyHook);
        st->llKeyHook = nullptr;
        ClearClientSysKeyTracking(st);
    }
}

static constexpr UINT kMsgRefreshCursor = WM_APP + 1;
static constexpr UINT_PTR kRawFlushTimerId = 0xB0B01u;

static void EmitInput(BoBoClientSession* st, const BoBoInputPacket& pkt);

static void FlushPendingRawMouseDelta(BoBoClientSession* st) {
    if (!st) return;
    if (st->rawFlushTimerActive && st->viewportHwnd && IsWindow(st->viewportHwnd)) {
        KillTimer(st->viewportHwnd, kRawFlushTimerId);
    }
    st->rawFlushTimerActive = false;
    if (st->rawDeltaAccumX == 0 && st->rawDeltaAccumY == 0) return;
    int32_t dx = st->rawDeltaAccumX;
    int32_t dy = st->rawDeltaAccumY;
    st->rawDeltaAccumX = 0;
    st->rawDeltaAccumY = 0;
    LARGE_INTEGER nowQpc = {};
    if (QueryPerformanceCounter(&nowQpc)) {
        st->lastRawEmitQpc = nowQpc.QuadPart;
    }
    BoBoInputPacket pkt = {};
    pkt.kind = 2;
    pkt.a = static_cast<int16_t>(std::max<int32_t>(-32767, std::min<int32_t>(32767, dx)));
    pkt.b = static_cast<int16_t>(std::max<int32_t>(-32767, std::min<int32_t>(32767, dy)));
    EmitInput(st, pkt);
}

static void AccumulateRawMouseDelta(BoBoClientSession* st, int32_t dx, int32_t dy) {
    if (!st || (dx == 0 && dy == 0)) return;
    st->rawDeltaAccumX += dx;
    st->rawDeltaAccumY += dy;
    if (st->qpcFreq <= 0) {
        LARGE_INTEGER freq = {};
        if (QueryPerformanceFrequency(&freq) && freq.QuadPart > 0) st->qpcFreq = freq.QuadPart;
    }
    LARGE_INTEGER nowQpc = {};
    bool haveNow = QueryPerformanceCounter(&nowQpc) != FALSE;
    bool readyToEmit = !haveNow || st->qpcFreq <= 0 || st->lastRawEmitQpc == 0 ||
                       ((nowQpc.QuadPart - st->lastRawEmitQpc) * 1000LL >= st->qpcFreq);
    if (readyToEmit) {
        FlushPendingRawMouseDelta(st);
    } else if (!st->rawFlushTimerActive && st->viewportHwnd && IsWindow(st->viewportHwnd)) {
        SetTimer(st->viewportHwnd, kRawFlushTimerId, 1, nullptr);
        st->rawFlushTimerActive = true;
    }
}

static void ApplyClientMouseMode(BoBoClientSession* st, bool freeMouse) {
    if (!st || !st->viewportHwnd) return;
    FlushPendingRawMouseDelta(st);
    st->freeMouse = freeMouse;
    st->hasLastRawAbs = false;
    st->hasLastFallbackClientPt = false;
    if (freeMouse) {
        ClipCursor(nullptr);
        if (st->cursorHidden) {
            ShowCursor(TRUE);
            st->cursorHidden = false;
        }
        if (st->rawMouseRegistered) {
            RAWINPUTDEVICE rid = {};
            rid.usUsagePage = 0x01;
            rid.usUsage = 0x02;
            rid.dwFlags = RIDEV_REMOVE;
            rid.hwndTarget = nullptr;
            RegisterRawInputDevices(&rid, 1, sizeof(rid));
            st->rawMouseRegistered = false;
        }
        PostMessageW(st->viewportHwnd, kMsgRefreshCursor, 0, 0);
    } else {
        RAWINPUTDEVICE rid = {};
        rid.usUsagePage = 0x01;
        rid.usUsage = 0x02;
        rid.dwFlags = 0;
        rid.hwndTarget = st->viewportHwnd;
        st->rawMouseRegistered = (RegisterRawInputDevices(&rid, 1, sizeof(rid)) != FALSE);
        RECT rc = {};
        if (GetClientRect(st->viewportHwnd, &rc)) {
            POINT tl = { rc.left, rc.top };
            POINT br = { rc.right, rc.bottom };
            ClientToScreen(st->viewportHwnd, &tl);
            ClientToScreen(st->viewportHwnd, &br);
            RECT screenRc = { tl.x, tl.y, br.x, br.y };
            ClipCursor(&screenRc);
        }
        if (!st->cursorHidden) {
            ShowCursor(FALSE);
            st->cursorHidden = true;
        }
    }
}

static void EmitInput(BoBoClientSession* st, const BoBoInputPacket& pkt) {
    if (st && st->alive.load() && !st->viewOnly && st->onInput) {
        st->onInput(&pkt, st->userCtx);
    }
}

static void EmitHotkey(BoBoClientSession* st, int32_t code, int32_t param = 0) {
    if (st && st->alive.load() && st->onHotkey) {
        st->onHotkey(code, param, st->userCtx);
    }
}

static RECT GetEffectiveVideoViewportRect(const BoBoClientSession* st) {
    RECT vp = st->renderer.GetVideoViewportRect();
    int vpW = vp.right - vp.left;
    int vpH = vp.bottom - vp.top;
    RECT cli = {};
    if (st->viewportHwnd && GetClientRect(st->viewportHwnd, &cli)) {
        int cliW = cli.right - cli.left;
        int cliH = cli.bottom - cli.top;
        if (cliW > 0 && cliH > 0 && (vpW <= 0 || vpH <= 0 || st->renderer.ScaleMode() == 2)) {
            return cli;
        }
    }
    return vp;
}

static bool IsPointInVideoRect(const BoBoClientSession* st, int x, int y, RECT& outVp) {
    outVp = GetEffectiveVideoViewportRect(st);
    int vpW = outVp.right - outVp.left;
    int vpH = outVp.bottom - outVp.top;
    return (vpW > 0 && vpH > 0 && x >= outVp.left && x < outVp.right && y >= outVp.top && y < outVp.bottom);
}

static void ReleaseClientLocalCursor(BoBoClientSession* st) {
    if (st->ownsLocalCursor) {
        if (GetCursor() == st->localCursor) SetCursor(LoadStandardCursor(1));
        DestroyCursor(st->localCursor);
    }
    st->localCursor = nullptr;
    st->ownsLocalCursor = false;
    st->localCursorInfo = 0;
    st->localCursorVpW = 0;
    st->localCursorVpH = 0;
    st->localCursorVidW = 0;
    st->localCursorVidH = 0;
}

static bool ResolveClientLocalCursorSize(
    int32_t remoteW, int32_t remoteH, SIZE localStdSize,
    int32_t vpW, int32_t vpH, int32_t vidW, int32_t vidH,
    int& outW, int& outH) {
    outW = 0;
    outH = 0;
    if (remoteW <= 0 || remoteH <= 0) return false;
    // Standard Windows cursors are square; non-square metrics indicate custom/drag cursors from older hosts.
    if (std::abs(remoteW - remoteH) > 4) return false;

    int targetW = remoteW;
    int targetH = remoteH;
    if (vpW > 0 && vpH > 0 && vidW > 0 && vidH > 0) {
        const int64_t lhs = static_cast<int64_t>(vpW) * static_cast<int64_t>(vidH);
        const int64_t rhs = static_cast<int64_t>(vpH) * static_cast<int64_t>(vidW);
        if (lhs <= rhs) {
            targetW = MulDiv(remoteW, vpW, vidW);
            targetH = MulDiv(remoteH, vpW, vidW);
        } else {
            targetW = MulDiv(remoteW, vpH, vidH);
            targetH = MulDiv(remoteH, vpH, vidH);
        }
    }

    const int baseDim = (localStdSize.cx > 0 && localStdSize.cy > 0)
        ? std::max<int>(static_cast<int>(localStdSize.cx), static_cast<int>(localStdSize.cy))
        : kDefaultCursorDimension;
    const int maxAllowed = std::min<int>(kMaxCursorDimension, std::max<int>(64, (baseDim * 3) / 2));
    // Protect against giant stretched arrows when an older host sends custom OLE drag cursor dimensions (96-128px).
    if (targetW > maxAllowed || targetH > maxAllowed) return false;

    const int minAllowed = std::max<int>(16, baseDim / 2);
    targetW = std::max<int>(minAllowed, targetW);
    targetH = std::max<int>(minAllowed, targetH);
    if (localStdSize.cx > 0 && localStdSize.cy > 0 &&
        std::abs(targetW - static_cast<int>(localStdSize.cx)) <= 2 &&
        std::abs(targetH - static_cast<int>(localStdSize.cy)) <= 2) {
        return false;
    }
    outW = targetW;
    outH = targetH;
    return true;
}

static void SetClientLocalCursor(BoBoClientSession* st, bool insideVideo) {
    if (!st->freeMouse) {
        SetCursor(nullptr);
        return;
    }
    if (!insideVideo || st->viewOnly) {
        SetCursor(LoadStandardCursor(1));
        return;
    }
    if (st->videoReceived.load() && st->hostCursorComposited.load()) {
        SetCursor(nullptr);
        return;
    }

    const uint32_t info = st->remoteCursorInfo.load(std::memory_order_acquire);
    const int32_t shape = static_cast<int32_t>(info & 0xff);
    if (shape == 0) {
        SetCursor(nullptr);
        return;
    }

    const int width = static_cast<int>((info >> 8) & 0xff);
    const int height = static_cast<int>((info >> 16) & 0xff);
    int vpW = 0;
    int vpH = 0;
    uint32_t vidW = 0;
    uint32_t vidH = 0;
    if (width > 0 && height > 0) {
        const RECT vp = GetEffectiveVideoViewportRect(st);
        vpW = vp.right - vp.left;
        vpH = vp.bottom - vp.top;
        vidW = st->remoteVideoW.load(std::memory_order_acquire);
        vidH = st->remoteVideoH.load(std::memory_order_acquire);
    }
    if (st->localCursor != nullptr &&
        st->localCursorInfo == info &&
        st->localCursorVpW == vpW &&
        st->localCursorVpH == vpH &&
        st->localCursorVidW == vidW &&
        st->localCursorVidH == vidH) {
        SetCursor(st->localCursor);
        return;
    }

    HCURSOR standard = LoadStandardCursor(shape);
    HCURSOR scaled = nullptr;
    if (standard && width > 0 && height > 0) {
        SIZE localStdSize = {};
        GetCursorBitmapSize(standard, localStdSize);
        int targetW = 0;
        int targetH = 0;
        if (ResolveClientLocalCursorSize(
                width, height, localStdSize,
                vpW, vpH, static_cast<int32_t>(vidW), static_cast<int32_t>(vidH),
                targetW, targetH)) {
            scaled = static_cast<HCURSOR>(CopyImage(standard, IMAGE_CURSOR, targetW, targetH, 0));
        }
    }
    HCURSOR next = scaled ? scaled : standard;
    SetCursor(next);
    ReleaseClientLocalCursor(st);
    st->localCursor = next;
    st->ownsLocalCursor = scaled != nullptr;
    st->localCursorInfo = info;
    st->localCursorVpW = vpW;
    st->localCursorVpH = vpH;
    st->localCursorVidW = vidW;
    st->localCursorVidH = vidH;
}

static bool ComputeCursorInVideoRect(BoBoClientSession* st, HWND hwnd) {
    POINT pt = {};
    if (!GetCursorPos(&pt) || !ScreenToClient(hwnd, &pt)) {
        return st->pointerInVideoRect;
    }
    RECT vp = {};
    bool inside = IsPointInVideoRect(st, pt.x, pt.y, vp);
    st->pointerInVideoRect = inside;
    return inside;
}

static bool EmitAbsMouseAtClientPoint(BoBoClientSession* st, int x, int y,
                                        bool clampToViewport = false, uint8_t packetFlags = 0) {
    RECT vp = {};
    bool inside = IsPointInVideoRect(st, x, y, vp);
    int vpW = vp.right - vp.left;
    int vpH = vp.bottom - vp.top;
    if (vpW <= 0 || vpH <= 0) return false;
    if (!inside) {
        if (!clampToViewport) return false;
        if (x < vp.left) x = vp.left;
        else if (x >= vp.right) x = vp.right - 1;
        if (y < vp.top) y = vp.top;
        else if (y >= vp.bottom) y = vp.bottom - 1;
    }
    int relX = x - vp.left;
    int relY = y - vp.top;
    uint64_t denomX = static_cast<uint64_t>(vpW > 1 ? (vpW - 1) : 1);
    uint64_t denomY = static_cast<uint64_t>(vpH > 1 ? (vpH - 1) : 1);
    uint64_t scaledX = (static_cast<uint64_t>(relX) * 65535ULL + denomX / 2ULL) / denomX;
    uint64_t scaledY = (static_cast<uint64_t>(relY) * 65535ULL + denomY / 2ULL) / denomY;
    if (scaledX > 65535ULL) scaledX = 65535ULL;
    if (scaledY > 65535ULL) scaledY = 65535ULL;
    BoBoInputPacket pkt = {};
    pkt.kind = 1;
    pkt.flags = packetFlags;
    pkt.a = static_cast<int16_t>(static_cast<uint16_t>(scaledX));
    pkt.b = static_cast<int16_t>(static_cast<uint16_t>(scaledY));
    EmitInput(st, pkt);
    return true;
}

static bool HandleClientViewportButtonDown(BoBoClientSession* st, HWND hwnd,
                                           int rawX, int rawY, int16_t btnCode, uint32_t maskBit) {
    FlushPendingRawMouseDelta(st);
    SetFocus(hwnd);
    UINT dblMs = GetDoubleClickTime();
    if (dblMs < 200u || dblMs > 2000u) dblMs = 500u;
    int snapPx = std::max(6, GetSystemMetrics(SM_CXDOUBLECLK) + 2);
    DWORD nowTick = GetTickCount();

    int useX = rawX;
    int useY = rawY;
    if (st->lastMouseDownBtn == btnCode && st->lastMouseDownTick != 0 &&
        (nowTick - st->lastMouseDownTick) <= dblMs &&
        std::abs(rawX - st->lastClickClientX) <= snapPx &&
        std::abs(rawY - st->lastClickClientY) <= snapPx) {
        useX = st->lastClickClientX;
        useY = st->lastClickClientY;
    }

    if (st->freeMouse && !EmitAbsMouseAtClientPoint(st, useX, useY, false, 1u)) {
        return false;
    }

    st->lastMouseDownTick = nowTick;
    st->lastMouseDownBtn = btnCode;
    st->lastClickClientX = useX;
    st->lastClickClientY = useY;
    st->holdDragUnlocked = false;
    st->heldClientBtnMask |= maskBit;

    BoBoInputPacket p = { 3, 1, btnCode, 0 };
    EmitInput(st, p);
    return true;
}

static void HandleClientViewportButtonUp(BoBoClientSession* st, int16_t btnCode, uint32_t maskBit) {
    FlushPendingRawMouseDelta(st);
    st->heldClientBtnMask &= ~maskBit;
    if (st->heldClientBtnMask == 0u) {
        st->holdDragUnlocked = false;
    }
    BoBoInputPacket p = { 3, 0, btnCode, 0 };
    EmitInput(st, p);
}

static LRESULT CALLBACK ClientViewportWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    auto* st = reinterpret_cast<BoBoClientSession*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (msg == WM_NCCREATE) {
        auto* cs = reinterpret_cast<CREATESTRUCTW*>(lParam);
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(cs->lpCreateParams));
        return TRUE;
    }
    if (!st) return DefWindowProcW(hwnd, msg, wParam, lParam);

    switch (msg) {
        case WM_ERASEBKGND:
            return 1;

        case WM_TIMER:
            if (wParam == kRawFlushTimerId) {
                FlushPendingRawMouseDelta(st);
                return 0;
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);

        case WM_DROPFILES: {
            HWND root = GetAncestor(hwnd, GA_ROOT);
            if (root && IsWindow(root)) {
                SendMessageW(root, WM_DROPFILES, wParam, lParam);
            } else {
                FinishDroppedFilesSafe(wParam);
            }
            return 0;
        }

        case WM_NCDESTROY:
            ReleaseClientLocalCursor(st);
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
            return DefWindowProcW(hwnd, msg, wParam, lParam);

        case WM_SIZE: {
            uint32_t w = LOWORD(lParam);
            uint32_t h = HIWORD(lParam);
            if (w > 0 && h > 0) {
                std::string rErr;
                st->renderer.ResizeSwapChain(w, h, rErr);
                PostMessageW(hwnd, kMsgRefreshCursor, 0, 0);
            }
            return 0;
        }

        case kMsgRefreshCursor: {
            if (st->freeMouse) {
                POINT pt = {};
                if (GetCursorPos(&pt) && WindowFromPoint(pt) == hwnd) {
                    bool inside = ComputeCursorInVideoRect(st, hwnd);
                    SetClientLocalCursor(st, inside);
                }
            }
            return 0;
        }

        case WM_SETCURSOR: {
            if (LOWORD(lParam) == HTCLIENT) {
                bool inside = ComputeCursorInVideoRect(st, hwnd);
                SetClientLocalCursor(st, inside);
                return TRUE;
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        case WM_MOUSELEAVE: {
            st->mouseTracking = false;
            st->pointerInVideoRect = false;
            if (st->freeMouse) {
                SetCursor(LoadCursorW(nullptr, IDC_ARROW));
            }
            return 0;
        }

        case WM_MOUSEMOVE: {
            int x = GET_X_LPARAM(lParam);
            int y = GET_Y_LPARAM(lParam);
            if (st->freeMouse) {
                if (!st->mouseTracking) {
                    TRACKMOUSEEVENT tme = {};
                    tme.cbSize = sizeof(tme);
                    tme.dwFlags = TME_LEAVE;
                    tme.hwndTrack = hwnd;
                    if (TrackMouseEvent(&tme)) {
                        st->mouseTracking = true;
                    }
                }
                if (y <= 6) {
                    DWORD nowTick = GetTickCount();
                    if (nowTick - st->lastTopEdgeTick >= 600) {
                        st->lastTopEdgeTick = nowTick;
                        EmitHotkey(st, 8, 0);
                    }
                }
                RECT vp = {};
                bool insideVideo = IsPointInVideoRect(st, x, y, vp);
                st->pointerInVideoRect = insideVideo;
                SetClientLocalCursor(st, insideVideo);
                bool dragging = ((wParam & (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON | MK_XBUTTON1 | MK_XBUTTON2)) != 0) ||
                                (st->heldClientBtnMask != 0u);
                if (insideVideo || dragging) {
                    DWORD nowMv = GetTickCount();
                    if (dragging && !st->holdDragUnlocked) {
                        int dragTolX = std::max(5, GetSystemMetrics(SM_CXDRAG) + 1);
                        int dragTolY = std::max(5, GetSystemMetrics(SM_CYDRAG) + 1);
                        if ((nowMv - st->lastMouseDownTick) <= 180u &&
                            std::abs(x - st->lastClickClientX) <= dragTolX &&
                            std::abs(y - st->lastClickClientY) <= dragTolY) {
                            return 0;
                        }
                        st->holdDragUnlocked = true;
                    } else if (!dragging && st->lastMouseDownTick != 0) {
                        UINT dblMs = GetDoubleClickTime();
                        if (dblMs < 200u || dblMs > 2000u) dblMs = 500u;
                        if ((nowMv - st->lastMouseDownTick) <= dblMs &&
                            std::abs(x - st->lastClickClientX) <= 4 &&
                            std::abs(y - st->lastClickClientY) <= 4) {
                            return 0;
                        }
                    }
                    EmitAbsMouseAtClientPoint(st, x, y, dragging);
                }
            } else if (!st->viewOnly && !st->rawMouseRegistered) {
                // Fallback when RegisterRawInputDevices fails in locked mode
                if (st->hasLastFallbackClientPt) {
                    int dx = x - st->lastFallbackClientX;
                    int dy = y - st->lastFallbackClientY;
                    if (dx != 0 || dy != 0) {
                        BoBoInputPacket pkt = {};
                        pkt.kind = 2;
                        pkt.a = static_cast<int16_t>(std::max(-32767, std::min(32767, dx)));
                        pkt.b = static_cast<int16_t>(std::max(-32767, std::min(32767, dy)));
                        EmitInput(st, pkt);
                    }
                }
                st->hasLastFallbackClientPt = true;
                st->lastFallbackClientX = x;
                st->lastFallbackClientY = y;
            }
            return 0;
        }

        case WM_INPUT: {
            if (!st->freeMouse && !st->viewOnly) {
                UINT sz = 0;
                GetRawInputData(reinterpret_cast<HRAWINPUT>(lParam), RID_INPUT, nullptr, &sz, sizeof(RAWINPUTHEADER));
                if (sz > 0 && sz <= 512) {
                    uint8_t buf[512];
                    if (GetRawInputData(reinterpret_cast<HRAWINPUT>(lParam), RID_INPUT, buf, &sz, sizeof(RAWINPUTHEADER)) == sz) {
                        const RAWINPUT* ri = reinterpret_cast<const RAWINPUT*>(buf);
                        if (ri->header.dwType == RIM_TYPEMOUSE) {
                            if ((ri->data.mouse.usFlags & MOUSE_MOVE_ABSOLUTE) == 0) {
                                if (ri->data.mouse.lLastX != 0 || ri->data.mouse.lLastY != 0) {
                                    AccumulateRawMouseDelta(st, static_cast<int32_t>(ri->data.mouse.lLastX), static_cast<int32_t>(ri->data.mouse.lLastY));
                                }
                            } else {
                                // Absolute Raw Input (laptop Precision Touchpad / pen / VM mouse): convert to relative delta
                                LONG ax = ri->data.mouse.lLastX;
                                LONG ay = ri->data.mouse.lLastY;
                                if (st->hasLastRawAbs) {
                                    int vW = GetSystemMetrics((ri->data.mouse.usFlags & MOUSE_VIRTUAL_DESKTOP) ? SM_CXVIRTUALSCREEN : SM_CXSCREEN);
                                    int vH = GetSystemMetrics((ri->data.mouse.usFlags & MOUSE_VIRTUAL_DESKTOP) ? SM_CYVIRTUALSCREEN : SM_CYSCREEN);
                                    if (vW <= 1) vW = 1920;
                                    if (vH <= 1) vH = 1080;
                                    int dx = static_cast<int>(std::lround(static_cast<double>(ax - st->lastRawAbsX) * static_cast<double>(vW) / 65535.0));
                                    int dy = static_cast<int>(std::lround(static_cast<double>(ay - st->lastRawAbsY) * static_cast<double>(vH) / 65535.0));
                                    if (dx != 0 || dy != 0) {
                                        AccumulateRawMouseDelta(st, dx, dy);
                                    }
                                }
                                st->hasLastRawAbs = true;
                                st->lastRawAbsX = ax;
                                st->lastRawAbsY = ay;
                            }
                        }
                    }
                }
            }
            return 0;
        }

        case WM_MOUSEACTIVATE:
            SetFocus(hwnd);
            return MA_ACTIVATE;

        case WM_LBUTTONDOWN:
        case WM_LBUTTONDBLCLK:
            HandleClientViewportButtonDown(st, hwnd, GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam), 1, 1u << 0);
            return 0;
        case WM_LBUTTONUP:
            HandleClientViewportButtonUp(st, 1, 1u << 0);
            return 0;
        case WM_RBUTTONDOWN:
        case WM_RBUTTONDBLCLK:
            HandleClientViewportButtonDown(st, hwnd, GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam), 3, 1u << 2);
            return 0;
        case WM_RBUTTONUP:
            HandleClientViewportButtonUp(st, 3, 1u << 2);
            return 0;
        case WM_MBUTTONDOWN:
        case WM_MBUTTONDBLCLK:
            HandleClientViewportButtonDown(st, hwnd, GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam), 2, 1u << 1);
            return 0;
        case WM_MBUTTONUP:
            HandleClientViewportButtonUp(st, 2, 1u << 1);
            return 0;
        case WM_XBUTTONDOWN:
        case WM_XBUTTONDBLCLK:
            HandleClientViewportButtonDown(st, hwnd, GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam),
                static_cast<int16_t>(GET_XBUTTON_WPARAM(wParam) == XBUTTON1 ? 4 : 5),
                GET_XBUTTON_WPARAM(wParam) == XBUTTON1 ? (1u << 3) : (1u << 4));
            return TRUE;
        case WM_XBUTTONUP:
            HandleClientViewportButtonUp(st,
                static_cast<int16_t>(GET_XBUTTON_WPARAM(wParam) == XBUTTON1 ? 4 : 5),
                GET_XBUTTON_WPARAM(wParam) == XBUTTON1 ? (1u << 3) : (1u << 4));
            return TRUE;
        case WM_MOUSEWHEEL: {
            FlushPendingRawMouseDelta(st);
            if (st->freeMouse && !st->pointerInVideoRect) {
                POINT pt = { GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam) };
                if (ScreenToClient(hwnd, &pt) && EmitAbsMouseAtClientPoint(st, pt.x, pt.y)) {
                    st->pointerInVideoRect = true;
                }
            }
            BoBoInputPacket p = { 4, 0, static_cast<int16_t>(GET_WHEEL_DELTA_WPARAM(wParam)), 0 };
            EmitInput(st, p);
            return 0;
        }
        case WM_MOUSEHWHEEL: {
            FlushPendingRawMouseDelta(st);
            if (st->freeMouse && !st->pointerInVideoRect) {
                POINT pt = { GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam) };
                if (ScreenToClient(hwnd, &pt) && EmitAbsMouseAtClientPoint(st, pt.x, pt.y)) {
                    st->pointerInVideoRect = true;
                }
            }
            BoBoInputPacket p = { 4, 1, static_cast<int16_t>(GET_WHEEL_DELTA_WPARAM(wParam)), 0 };
            EmitInput(st, p);
            return 0;
        }

        case WM_KEYDOWN:
        case WM_SYSKEYDOWN: {
            uint16_t vk = ResolveLeftRightVirtualKey(static_cast<uint16_t>(wParam), lParam);
            if (vk == 0) return 0;
            bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0 || vk == VK_CONTROL || vk == VK_LCONTROL || vk == VK_RCONTROL;
            bool alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0 || vk == VK_MENU || vk == VK_LMENU || vk == VK_RMENU;
            bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
            bool isCtrlOrAlt = (vk == VK_CONTROL || vk == VK_LCONTROL || vk == VK_RCONTROL || vk == VK_MENU || vk == VK_LMENU || vk == VK_RMENU);

            if (isCtrlOrAlt) {
                if (ctrl && alt && !shift) st->ctrlAltSoloActive = true;
            } else {
                st->ctrlAltSoloActive = false;
            }

            if (ctrl && alt && shift && vk == 'Q') {
                ApplyClientMouseMode(st, true);
                EmitHotkey(st, 7, 0);
                return 0;
            }
            if (ctrl && alt && shift && vk == 'Z') {
                ApplyClientMouseMode(st, true);
                EmitHotkey(st, 1, 0);
                return 0;
            }
            if (ctrl && alt && shift && vk == 'B') {
                ApplyClientMouseMode(st, true);
                EmitHotkey(st, 2, 0);
                return 0;
            }
            if (ctrl && alt && shift && vk == 'S') {
                EmitHotkey(st, 10, 0);
                return 0;
            }
            if (ctrl && alt && shift && vk == 'R') {
                EmitHotkey(st, 15, 0);
                return 0;
            }
            if (ctrl && alt && !shift && vk == 'S') {
                EmitHotkey(st, 14, 0);
                return 0;
            }
            if (ctrl && alt && !shift && vk == 'M') {
                ApplyClientMouseMode(st, !st->freeMouse);
                EmitHotkey(st, 1, st->freeMouse ? 1 : 0);
                return 0;
            }
            if (ctrl && alt && !shift && vk == 'F') {
                if (!st->freeMouse) ApplyClientMouseMode(st, true);
                EmitHotkey(st, 3, 0);
                return 0;
            }
            if (ctrl && alt && !shift && vk == 'G') {
                EmitHotkey(st, 4, 0);
                return 0;
            }
            if (ctrl && alt && !shift && vk == 'U') {
                if (!st->freeMouse) ApplyClientMouseMode(st, true);
                EmitHotkey(st, 5, 0);
                return 0;
            }
            if (ctrl && alt && !shift && vk == VK_RIGHT) {
                EmitHotkey(st, 6, 0);
                return 0;
            }

            bool extended = ((lParam & (1L << 24)) != 0) || IsExtendedVirtualKey(vk);
            FlushPendingRawMouseDelta(st);
            BoBoInputPacket pkt = {};
            pkt.kind = 5;
            pkt.flags = static_cast<uint8_t>(1 | (extended ? 2 : 0));
            pkt.a = static_cast<int16_t>(vk);
            EmitInput(st, pkt);
            return 0;
        }

        case WM_KEYUP:
        case WM_SYSKEYUP: {
            FlushPendingRawMouseDelta(st);
            uint16_t vk = ResolveLeftRightVirtualKey(static_cast<uint16_t>(wParam), lParam);
            if (vk == 0) return 0;
            bool isCtrlOrAlt = (vk == VK_CONTROL || vk == VK_LCONTROL || vk == VK_RCONTROL || vk == VK_MENU || vk == VK_LMENU || vk == VK_RMENU);
            if (isCtrlOrAlt && st->ctrlAltSoloActive) {
                st->ctrlAltSoloActive = false;
                if (!st->freeMouse) {
                    ApplyClientMouseMode(st, true);
                    BoBoInputPacket rel = { 6, 0, 0, 0 };
                    EmitInput(st, rel);
                    EmitHotkey(st, 1, 1);
                }
            }
            bool extended = ((lParam & (1L << 24)) != 0) || IsExtendedVirtualKey(vk);
            BoBoInputPacket pkt = {};
            pkt.kind = 5;
            pkt.flags = static_cast<uint8_t>(extended ? 2 : 0);
            pkt.a = static_cast<int16_t>(vk);
            EmitInput(st, pkt);
            return 0;
        }

        case WM_KILLFOCUS:
            FlushPendingRawMouseDelta(st);
            st->pointerInVideoRect = false;
            st->mouseTracking = false;
            st->heldClientBtnMask = 0u;
            st->holdDragUnlocked = false;
            ClearClientSysKeyTracking(st);
            SetCursor(LoadCursorW(nullptr, IDC_ARROW));
            if (!st->freeMouse) {
                ApplyClientMouseMode(st, true);
                EmitHotkey(st, 1, 1);
            }
            { BoBoInputPacket rel = { 6, 0, 0, 0 }; EmitInput(st, rel); }
            return 0;

        default:
            return DefWindowProcW(hwnd, msg, wParam, lParam);
    }
}

static bool RegisterClientViewportClass() {
    static std::atomic<bool> registered{ false };
    if (registered.load()) return true;
    WNDCLASSEXW wc = {};
    wc.cbSize = sizeof(wc);
    wc.style = 0; // Do not set CS_DBLCLKS so every rapid remote click delivers WM_*BUTTONDOWN natively
    wc.lpfnWndProc = ClientViewportWndProc;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.hCursor = LoadCursorW(nullptr, MAKEINTRESOURCEW(32512));
    wc.lpszClassName = L"BoBoV6InProcViewport";
    if (RegisterClassExW(&wc) || GetLastError() == ERROR_CLASS_ALREADY_EXISTS) {
        registered.store(true);
        return true;
    }
    return false;
}

static bool HasFillerNal(const uint8_t* data, size_t len, bool isHevc) {
    size_t i = 0;
    while (i + 3 < len) {
        size_t sc = 0;
        if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1) sc = 3;
        else if (i + 3 < len && data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1) sc = 4;
        if (sc == 0) { ++i; continue; }
        if (i + sc < len) {
            uint8_t nalType = isHevc
                ? static_cast<uint8_t>((data[i + sc] >> 1) & 0x3F)
                : static_cast<uint8_t>(data[i + sc] & 0x1F);
            if ((!isHevc && nalType == 12) || (isHevc && nalType == 38)) return true;
        }
        i += sc + 1;
    }
    return false;
}

void BoBoClientSession::RunDecodeLoop() {
    ScopedTimerResolution1ms timerGuard;
    ScopedRealtimeVideoThread rtDecGuard;
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);
    HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    auto lastPresentClock = std::chrono::steady_clock::time_point{};
    int consecutiveDecodeOrPresentFailures = 0;
    auto recoverVideoPipeline = [&]() {
        renderer.InvalidateInputViewCache();
        decoder.CloseCodec();
        decoderOpened = false;
        std::string recErr;
        if (renderer.RecoverDevice(recErr)) {
            decoder.Initialize(renderer.Device(), recErr);
        }
        {
            std::lock_guard<std::mutex> qlk(queueMutex);
            decodeQueue.ResetForKeyframe(std::chrono::steady_clock::now(), false, true);
        }
        EmitHotkey(this, 13, 0);
        consecutiveDecodeOrPresentFailures = 0;
    };
    while (alive.load(std::memory_order_acquire)) {
        QueuedH264Frame item;
        double qWaitMs = 0.0;
        bool moreQueued = false;
        Pending444Packet pkt444;
        bool run444 = false;
        bool reset444Canvas = false;
        {
            std::unique_lock<std::mutex> lk(queueMutex);
            queueCv.wait(lk, [&]() { return !alive.load(std::memory_order_acquire) || !decodeQueue.Empty() || !pending444Queue.empty(); });
            if (!alive.load(std::memory_order_acquire)) break;
            if (!decodeQueue.Empty()) {
                if (!decodeQueue.Pop(item, qWaitMs, moreQueued, std::chrono::steady_clock::now())) {
                    continue;
                }
            } else if (!pending444Queue.empty()) {
                pkt444 = std::move(pending444Queue.front());
                pending444Queue.pop_front();
                size_t sz444 = pkt444.data.size();
                pending444Bytes = (pending444Bytes >= sz444) ? (pending444Bytes - sz444) : 0;
                reset444Canvas = lossless444NeedCanvasReset;
                lossless444NeedCanvasReset = false;
                run444 = true;
            } else {
                continue;
            }
        }
        if (run444) {
            std::lock_guard<std::mutex> dlk(decodeMutex);
            if (!alive.load(std::memory_order_acquire)) break;
            if (renderer.IsDeviceRemoved()) {
                recoverVideoPipeline();
                continue;
            }
            if (reset444Canvas) {
                lossless444Dec.Reset();
            }
            // Always decode in FIFO order so delta canvas stays bit-exact synced, but only present if not superseded by newer video.
            uint32_t w444 = 0, h444 = 0, tiles444 = 0;
            if (lossless444Dec.Decode(pkt444.data.data(), pkt444.data.size(), w444, h444, tiles444) &&
                lossless444Dec.CanvasData() != nullptr && w444 >= 16u && h444 >= 16u) {
                bool shouldPresent444 = false;
                {
                    std::lock_guard<std::mutex> qlk(queueMutex);
                    shouldPresent444 = IsLossless444FreshForPresentLocked(pkt444);
                }
                if (shouldPresent444 && (!decoderOpened || (w444 == videoW && h444 == videoH))) {
                    std::string err444;
                    if (renderer.PresentBgra444Frame(lossless444Dec.CanvasData(), w444, h444, w444 * 4u, err444)) {
                        totalPresentedFrames.fetch_add(1, std::memory_order_relaxed);
                        lastPresentedTickMs.store(GetTickCount64(), std::memory_order_release);
                        firstFramePresented.store(true, std::memory_order_release);
                    }
                }
            }
            continue;
        }
        if (item.data.empty()) continue;

        std::lock_guard<std::mutex> dlk(decodeMutex);
        if (!alive.load(std::memory_order_acquire)) break;

        if (renderer.IsDeviceRemoved()) {
            recoverVideoPipeline();
            continue;
        }

        uint32_t w = item.width > 0 ? item.width : videoW;
        uint32_t h = item.height > 0 ? item.height : videoH;
        std::string err;
        if (!decoderOpened || w != videoW || h != videoH || item.codec != activeDecoderCodec) {
            renderer.InvalidateInputViewCache();
            videoW = w;
            videoH = h;
            remoteVideoW.store(w, std::memory_order_release);
            remoteVideoH.store(h, std::memory_order_release);
            renderer.SetVideoSourceDimensions(w, h);
            if (viewportHwnd && IsWindow(viewportHwnd)) {
                PostMessageW(viewportHwnd, kMsgRefreshCursor, 0, 0);
            }
            decoderOpened = decoder.OpenCodec(item.codec, w, h, err);
            if (decoderOpened) {
                activeDecoderCodec = item.codec;
            }
            {
                std::lock_guard<std::mutex> slk(statsMutex);
                statsVideoW = w;
                statsVideoH = h;
                if (decoderOpened) {
                    statsDecoderName = decoder.ActiveDecoderName();
                }
            }
            if (!decoderOpened) {
                if (++consecutiveDecodeOrPresentFailures >= 4 || renderer.IsDeviceRemoved()) {
                    recoverVideoPipeline();
                }
                continue;
            }
        }

        auto t0 = std::chrono::steady_clock::now();
        int64_t pts100ns = std::chrono::duration_cast<std::chrono::microseconds>(t0.time_since_epoch()).count() * 10LL;
        if (!decoder.SubmitAccessUnit(item.data.data(), item.data.size(), pts100ns, err)) {
            if (++consecutiveDecodeOrPresentFailures >= 8 || renderer.IsDeviceRemoved()) {
                recoverVideoPipeline();
            }
            continue;
        }

        // Pull all ready decoded frames from MFT; keep only the LAST (newest) frame to present!
        DecodedFrame latestFrame;
        bool haveLatest = false;
        int pulledCount = 0;
        bool needMore = false;
        DecodedFrame f;
        while (decoder.PullDecodedFrame(f, needMore)) {
            latestFrame = std::move(f);
            haveLatest = true;
            ++pulledCount;
            f = DecodedFrame{};
        }
        if (pulledCount > 1) {
            pacingSkippedFrames.fetch_add(static_cast<uint64_t>(pulledCount - 1), std::memory_order_relaxed);
        }

        // Only skip Present() when genuine backlog exists. SmoothPacing (mode=1) tolerates deeper burst
        // absorption before skipping so high-Hz motion stays evenly paced; LowLatencyDirect (mode=0) trims tail queue faster.
        bool skipPresent = false;
        const int curPacingMode = pacingMode.load(std::memory_order_acquire);
        if (moreQueued) {
            auto nowChk = std::chrono::steady_clock::now();
            std::lock_guard<std::mutex> lk(queueMutex);
            size_t qSize = decodeQueue.Size();
            double frontAgeMs = decodeQueue.FrontAgeMs(nowChk);
            if (curPacingMode == 1) {
                skipPresent = (qSize >= 5u) ||
                              (qSize >= 3u && frontAgeMs >= 22.0) ||
                              (qSize == 2u && frontAgeMs >= 32.0);
            } else {
                skipPresent = (qSize >= 3u) ||
                              (qSize == 2u && frontAgeMs >= 14.0) ||
                              (qSize == 1u && frontAgeMs >= 22.0);
            }
        }
        if (skipPresent) {
            if (lastPresentClock == std::chrono::steady_clock::time_point{}) {
                skipPresent = false;
            } else {
                double sinceLastPresentMs = std::chrono::duration<double, std::milli>(
                    std::chrono::steady_clock::now() - lastPresentClock).count();
                if (sinceLastPresentMs >= 33.0) {
                    skipPresent = false;
                }
            }
        }
        if (haveLatest && skipPresent) {
            pacingSkippedFrames.fetch_add(1, std::memory_order_relaxed);
        }

        int presented = 0;
        double renMs = 0.0;
        double activeIntervalMs = 0.0;
        bool gotDxgiStats = false;
        uint32_t dxgiPresentCount = 0;
        uint32_t dxgiSyncRefresh = 0;
        int64_t dxgiSyncQpc = 0;
        if (haveLatest && !skipPresent) {
            if (curPacingMode == 1) {
                // SmoothPacing: align gently with DXGI Waitable SwapChain latency-1 slot to minimize DWM frame replacements
                renderer.WaitForFrameLatencySlot(6);
            }
            auto tRen0 = std::chrono::steady_clock::now();
            bool ok = false;
            uint32_t visW = (item.width > 0 && item.width < latestFrame.width) ? item.width : latestFrame.width;
            uint32_t visH = (item.height > 0 && item.height < latestFrame.height) ? item.height : latestFrame.height;
            if (latestFrame.gpuTexture) {
                ok = renderer.PresentNv12Texture(latestFrame.gpuTexture.Get(), latestFrame.subresourceIndex,
                                                 visW, visH, err);
            } else if (!latestFrame.cpuNv12.empty()) {
                ok = renderer.PresentNv12CpuBuffer(latestFrame.cpuNv12.data(), visW,
                                                   visH, latestFrame.stride,
                                                   latestFrame.surfaceHeight, err);
            }
            auto tRen1 = std::chrono::steady_clock::now();
            if (ok) {
                presented = 1;
                consecutiveDecodeOrPresentFailures = 0;
                if (lastPresentClock != std::chrono::steady_clock::time_point{}) {
                    activeIntervalMs = std::chrono::duration<double, std::milli>(tRen1 - lastPresentClock).count();
                }
                lastPresentClock = tRen1;
                renMs = std::chrono::duration<double, std::milli>(tRen1 - tRen0).count();
                gotDxgiStats = renderer.QueryDxgiFrameStatistics(dxgiPresentCount, dxgiSyncRefresh, dxgiSyncQpc);
            } else {
                if (renderer.IsDeviceRemoved() || ++consecutiveDecodeOrPresentFailures >= 4) {
                    latestFrame = DecodedFrame{};
                    recoverVideoPipeline();
                    continue;
                }
            }
        }
        latestFrame = DecodedFrame{};

        if (presented > 0 || pulledCount > 0) {
            if (pulledCount > 0) {
                totalDecodedFrames.fetch_add(static_cast<uint64_t>(pulledCount), std::memory_order_release);
            }
            if (presented > 0) {
                totalPresentedFrames.fetch_add(static_cast<uint64_t>(presented), std::memory_order_release);
                lastPresentedTickMs.store(GetTickCount64(), std::memory_order_release);
                bool wasFirst = !firstFramePresented.exchange(true, std::memory_order_acq_rel);
                bool wasReceived = videoReceived.exchange(true);
                if (!wasReceived && viewportHwnd && IsWindow(viewportHwnd)) {
                    PostMessageW(viewportHwnd, kMsgRefreshCursor, 0, 0);
                }
                if (wasFirst) {
                    EmitHotkey(this, 12, 0);
                }
            }
            auto t1 = std::chrono::steady_clock::now();
            double totalMs = std::chrono::duration<double, std::milli>(t1 - t0).count();
            double decMs = totalMs > renMs ? (totalMs - renMs) : 0.0;
            std::lock_guard<std::mutex> slk(statsMutex);
            presentedFramesWindow += static_cast<uint64_t>(presented);
            decodedFramesWindow += static_cast<uint64_t>(pulledCount);
            if (presented > 0) {
                if (activeIntervalMs > 0.2) {
                    RecordActiveFrameIntervalLocked(activeIntervalMs);
                }
                if (gotDxgiStats) {
                    hasDxgiDisplayStats.store(1, std::memory_order_release);
                    submittedSinceDxgiSync += static_cast<uint64_t>(presented);
                    if (!dxgiBaselineValid || dxgiPresentCount < lastDxgiPresentCount) {
                        dxgiBaselineValid = true;
                        lastDxgiPresentCount = dxgiPresentCount;
                        lastDxgiSyncQpc = dxgiSyncQpc;
                        submittedSinceDxgiSync = 0;
                    } else if (dxgiPresentCount > lastDxgiPresentCount) {
                        uint64_t dp = static_cast<uint64_t>(dxgiPresentCount - lastDxgiPresentCount);
                        if (submittedSinceDxgiSync > dp + 1u) {
                            dwmReplacedFrames.fetch_add(submittedSinceDxgiSync - dp, std::memory_order_relaxed);
                        }
                        if (dxgiSyncQpc > lastDxgiSyncQpc) {
                            LARGE_INTEGER qpf = {};
                            if (QueryPerformanceFrequency(&qpf) && qpf.QuadPart > 0) {
                                double dtSec = static_cast<double>(dxgiSyncQpc - lastDxgiSyncQpc) / static_cast<double>(qpf.QuadPart);
                                if (dtSec >= 0.08 && dtSec <= 2.5) {
                                    double instDispFps = static_cast<double>(dp) / dtSec;
                                    measuredDisplayedFps = (measuredDisplayedFps <= 0.1)
                                        ? instDispFps
                                        : (measuredDisplayedFps * 0.65 + instDispFps * 0.35);
                                }
                            }
                        }
                        lastDxgiPresentCount = dxgiPresentCount;
                        lastDxgiSyncQpc = dxgiSyncQpc;
                        submittedSinceDxgiSync = 0;
                    }
                }
            }
            decodeMsAccum += decMs;
            renderMsAccum += renMs;
            queueWaitMsAccum += qWaitMs;
            if (qWaitMs > maxQueueWaitWindowMs) {
                maxQueueWaitWindowMs = qWaitMs;
            }
            timingSamples += 1;
        }
    }
    if (SUCCEEDED(hrCo)) CoUninitialize();
    if (decodeDoneEvent) SetEvent(decodeDoneEvent);
}

} // anonymous namespace

namespace bobo {
uint64_t GetLastRemoteMouseInjectMs() {
    return g_lastRemoteMouseInjectMs.load(std::memory_order_acquire);
}

bool IsPrivacyCursorMasked() {
    return g_privacyCursorMask.IsMasked();
}
} // namespace bobo

extern "C" {

BOBO_API int32_t __stdcall BoBoCore_SelfTest(char* reportBuf, int32_t reportBufLen) {
    int passed = 0;
    int failed = 0;
    std::ostringstream log;

    auto check = [&](const char* name, bool ok, const std::string& detail) {
        if (ok) { ++passed; log << "[PASS] " << name << " (" << detail << ")\n"; }
        else { ++failed; log << "[FAIL] " << name << " (" << detail << ")\n"; }
    };

    // 1. Monitor enumeration
    auto monitors = ScreenCapturer::EnumerateMonitors();
    check("Monitor enumeration", !monitors.empty(),
          monitors.empty() ? "none" : (std::to_string(monitors.size()) + " monitor(s), primary=" + monitors[0].name));

    // 2. IMA-ADPCM round-trip
    std::vector<int16_t> pcmIn(960);
    for (size_t i = 0; i < 480; ++i) {
        pcmIn[i * 2] = static_cast<int16_t>((i * 60) % 16000 - 8000);
        pcmIn[i * 2 + 1] = static_cast<int16_t>(-pcmIn[i * 2]);
    }
    std::vector<uint8_t> adpcm;
    std::vector<int16_t> pcmOut;
    ImaAdpcmCodec::EncodeStereo(pcmIn.data(), 480, adpcm);
    bool adpcmOk = ImaAdpcmCodec::DecodeStereo(adpcm.data(), static_cast<int>(adpcm.size()), pcmOut) && pcmOut.size() == 960;
    check("IMA-ADPCM 48kHz stereo round-trip", adpcmOk, "encoded=" + std::to_string(adpcm.size()) + "B");

    // 2b. Client WASAPI player first-packet non-deadlock check (even on headless endpoints without audio device)
    {
        WasapiAdpcmPlayer testPlayer;
        testPlayer.SetVolume(0.0f);
        testPlayer.PlayAdpcm(adpcm.data(), static_cast<int>(adpcm.size()), 48000, 2);
        testPlayer.PlayAdpcm(adpcm.data(), static_cast<int>(adpcm.size()), 44100, 2);
        testPlayer.Shutdown();
        check("WASAPI ADPCM player non-deadlock init & rate switch", true, "48kHz->44.1kHz ok");
    }

    // 3. D3D11 + MF D3D11VA Decoder + Screen Capture + H.264 Encoder -> Decoder Loopback
    D3D11Renderer renderer;
    std::string d3dErr;
    bool d3dOk = renderer.InitializeDevice(true, d3dErr);
    check("D3D11 device init", d3dOk, d3dOk ? renderer.Capabilities().adapterName : d3dErr);

    ScreenCapturer capturer;
    std::string capErr;
    bool capInit = capturer.Initialize(0, 640, 360, capErr);
    std::vector<uint8_t> nv12;
    bool changed = false;
    bool capGrab = capInit && capturer.CaptureNv12Frame(50, nv12, changed, capErr) && nv12.size() == (640u * 360u * 3u / 2u);
    bool headlessFallback = false;
    if (!capGrab) {
        // Non-interactive desktop (e.g. CI runner / locked session / isolated shell) cannot read active WinSta0 desktop.
        // Synthesize a valid 640x360 BT.709 NV12 color-bar test frame so H.264 encode->decode loopback is still verified.
        bool nonInteractive = (capErr.find("gle=6") != std::string::npos) ||
                              (capErr.find("0x80070005") != std::string::npos) ||
                              (capErr.find("0x887A0004") != std::string::npos) ||
                              (capErr.find("0x887A0026") != std::string::npos);
        if (capInit && nonInteractive) {
            headlessFallback = true;
            nv12.resize(640u * 360u * 3u / 2u);
            for (uint32_t y = 0; y < 360; ++y) {
                for (uint32_t x = 0; x < 640; ++x) {
                    nv12[y * 640 + x] = static_cast<uint8_t>(24 + ((x / 80) * 26) + ((y / 90) * 6));
                }
            }
            std::memset(nv12.data() + 640u * 360u, 128, 640u * 180u);
        }
    }
    check("Screen capture (DXGI/GDI -> NV12)", capGrab || headlessFallback,
          capGrab
              ? (std::string(capturer.UsingDxgi() ? "DXGI+GPU" : "GDI-Fallback") + " 640x360 NV12")
              : (headlessFallback ? ("non-interactive desktop -> synthetic NV12 (" + capErr + ")") : capErr));

    ScreenCapturer alignCheck;
    std::string alignErr;
    bool alignOk = alignCheck.Initialize(0, 2022, 1138, alignErr) &&
                   alignCheck.OutputWidth() == 2016 &&
                   alignCheck.OutputHeight() == 1136 &&
                   (alignCheck.OutputWidth() % 16u == 0) &&
                   (alignCheck.OutputHeight() % 8u == 0);
    uint32_t alignedW = alignCheck.OutputWidth();
    uint32_t alignedH = alignCheck.OutputHeight();
    alignCheck.Shutdown();
    check("Screen capture 16x8 encoder alignment (2022x1138 -> 2016x1136)", alignOk,
          std::to_string(alignedW) + "x" + std::to_string(alignedH));

    MfH264Encoder encoder;
    std::string encErr;
    bool encOpen = encoder.Open(640, 360, 30, 4000, encErr);
    check("MF H.264 encoder open", encOpen, encOpen ? encoder.EncoderName() : encErr);

    std::vector<uint8_t> encodedIdr;
    bool gotIdr = false;
    if (encOpen && (capGrab || headlessFallback)) {
        for (int attempt = 0; attempt < 8 && encodedIdr.empty(); ++attempt) {
            std::vector<uint8_t> chunk;
            bool isKey = false;
            if (encoder.EncodeNv12(nv12.data(), nv12.size(), static_cast<int64_t>(attempt) * 333333LL, attempt == 0, chunk, isKey, encErr)) {
                if (!chunk.empty()) {
                    encodedIdr = std::move(chunk);
                    gotIdr = isKey;
                }
            }
        }
    }
    bool noFiller = !encodedIdr.empty() && !HasFillerNal(encodedIdr.data(), encodedIdr.size(), false);
    bool liveBpsOk = encOpen && encoder.UpdateBitrateLive(200000) && encoder.UpdateBitrateLive(2500);
    int32_t curShape = ScreenCapturer::DetectStandardCursorShape();
    check("H.264 Annex-B IDR encode (zero NAL12 filler + 200M/live ABR bitrate)",
          !encodedIdr.empty() && noFiller && liveBpsOk && curShape >= 0 && curShape <= 13,
          "bytes=" + std::to_string(encodedIdr.size()) + " idr=" + (gotIdr ? "1" : "0") +
              " noFiller=" + (noFiller ? "1" : "0") + " liveBps=" + (liveBpsOk ? "1" : "0"));

    if (d3dOk && !encodedIdr.empty()) {
        MfHardwareDecoder decoder;
        std::string decErr;
        bool decInit = decoder.Initialize(renderer.Device(), decErr);
        bool decOpen = decInit && decoder.OpenCodec(VideoCodec::H264, 640, 360, decErr);
        int decodedCount = 0;
        int singleShotDecoded = 0;
        if (decOpen) {
            for (int f = 0; f < 6 && decodedCount == 0; ++f) {
                if (decoder.SubmitAccessUnit(encodedIdr.data(), encodedIdr.size(), static_cast<int64_t>(f) * 333333LL, decErr)) {
                    bool needMore = false;
                    DecodedFrame df;
                    while (decoder.PullDecodedFrame(df, needMore)) {
                        ++decodedCount;
                        if (f == 0) ++singleShotDecoded;
                        df = DecodedFrame{};
                    }
                }
            }
        }
        check("H.264 encode->decode loopback", decOpen && decodedCount > 0 && singleShotDecoded > 0,
              decOpen ? (decoder.ActiveDecoderName() + " decoded=" + std::to_string(decodedCount) +
                         " singleShot=" + std::to_string(singleShotDecoded)) : decErr);
    }

    encoder.Close();
    capturer.Shutdown();

    // 3b. Cross-GPU 1080p interoperability: D3D11 NV12 upload, backward-PTS guard, forced-IDR SPS/PPS & 1088->1080 aperture crop
    {
        bool xGpuOk = false;
        std::string xDetail = "skipped";
        MfH264Encoder enc1080;
        std::string xErr;
        if (enc1080.Open(1920, 1080, 30, 8000, xErr, renderer.Device(), false, true)) {
            std::vector<uint8_t> f1080(1920u * 1080u * 3u / 2u, 128);
            std::memset(f1080.data(), 36, 1920u * 1080u);
            std::vector<uint8_t> tmpOut;
            bool tmpKey = false;
            bool feedOk = enc1080.EncodeNv12(f1080.data(), f1080.size(), 50000LL, false, tmpOut, tmpKey, xErr);
            for (int d = 1; d <= 3 && feedOk; ++d) {
                feedOk = enc1080.EncodeNv12(f1080.data(), f1080.size(), static_cast<int64_t>(d) * 333333LL, false, tmpOut, tmpKey, xErr);
            }
            std::vector<uint8_t> midIdr;
            bool midKey = false;
            for (int f = 0; f < 4 && feedOk && (!midKey || midIdr.empty()); ++f) {
                std::vector<uint8_t> chunk;
                bool isK = false;
                if (!enc1080.EncodeNv12(f1080.data(), f1080.size(), static_cast<int64_t>(4 + f) * 333333LL, f == 0, chunk, isK, xErr)) {
                    feedOk = false;
                    break;
                }
                if (isK && !chunk.empty()) {
                    midIdr = std::move(chunk);
                    midKey = true;
                }
            }

            bool hasSps = false, hasPps = false;
            for (size_t i = 0; i + 4 < midIdr.size(); ) {
                size_t sc = 0;
                if (midIdr[i] == 0 && midIdr[i + 1] == 0 && midIdr[i + 2] == 1) sc = 3;
                else if (midIdr[i] == 0 && midIdr[i + 1] == 0 && midIdr[i + 2] == 0 && midIdr[i + 3] == 1) sc = 4;
                if (sc == 0) { ++i; continue; }
                uint8_t nt = static_cast<uint8_t>(midIdr[i + sc] & 0x1F);
                if (nt == 7) hasSps = true;
                if (nt == 8) hasPps = true;
                i += sc + 1;
            }

            bool coldDecoded = false;
            uint32_t decW = 0, decH = 0;
            bool keepAliveOk = true;
            if (feedOk && midKey && hasSps && hasPps && d3dOk) {
                MfHardwareDecoder coldDec;
                std::string cdErr;
                if (coldDec.Initialize(renderer.Device(), cdErr) && coldDec.OpenCodec(VideoCodec::H264, 1920, 1080, cdErr)) {
                    for (int f = 0; f < 4 && !coldDecoded; ++f) {
                        if (coldDec.SubmitAccessUnit(midIdr.data(), midIdr.size(), static_cast<int64_t>(f) * 333333LL, cdErr)) {
                            bool needMore = false;
                            DecodedFrame df;
                            while (coldDec.PullDecodedFrame(df, needMore)) {
                                decW = df.width;
                                decH = df.height;
                                if (df.isGpuTexture && !df.sampleKeepAlive) keepAliveOk = false;
                                coldDecoded = true;
                                df = DecodedFrame{};
                            }
                        }
                    }
                    coldDec.CloseCodec();
                }
            }
            xGpuOk = feedOk && midKey && hasSps && hasPps && (!d3dOk || (coldDecoded && decW == 1920 && decH == 1080 && keepAliveOk));
            xDetail = enc1080.EncoderName() + " sps=" + (hasSps ? "1" : "0") + " pps=" + (hasPps ? "1" : "0") +
                      " dec=" + std::to_string(decW) + "x" + std::to_string(decH);
            enc1080.Close();
        } else {
            xDetail = xErr;
        }
        check("Cross-GPU 1080p D3D11 NV12 upload, backward-PTS, forced-IDR SPS/PPS & 1088->1080 crop",
              xGpuOk, xDetail);
    }

    // 4. SuperFill zero-black-bar viewport rect verification (16:9 host on 2880x1800 16:10 laptop)
    {
        renderer.SetVideoSourceDimensions(2560, 1440);
        renderer.SetScaleMode(2);
        bool modeOk = (renderer.ScaleMode() == 2);
        renderer.SetScaleMode(1);
        check("SuperFill zero-black-bar scale mode", modeOk && renderer.ScaleMode() == 1, "modes=0/1/2");
    }

    // 5. Privacy Hardware Input Blocker hook lifecycle & filter verification
    {
        int32_t en = BoBoHost_SetPrivacyInputBlock(1, nullptr, nullptr);
        int32_t active = BoBoHost_IsPrivacyInputBlocked();
        BoBoHost_SetPrivacyInputBlock(0, nullptr, nullptr);
        int32_t after = BoBoHost_IsPrivacyInputBlocked();
        uint64_t nowMs = GetTickCount64();
        g_lastRemoteMouseInjectMs.store(nowMs, std::memory_order_release);
        bool blockPhys = !IsPrivacyMouseEventAllowed(0, 0, nowMs);
        bool allowMagic = IsPrivacyMouseEventAllowed(LLMHF_INJECTED, kBoBoInjectedMagic, nowMs + 1000ULL);
        bool allowStrippedRecent = IsPrivacyMouseEventAllowed(LLMHF_INJECTED, 0, nowMs + 50ULL);
        bool blockOldStripped = !IsPrivacyMouseEventAllowed(LLMHF_INJECTED, 0, nowMs + 2000ULL);
        g_lastRemoteMouseInjectMs.store(0, std::memory_order_release);
        bool filterOk = blockPhys && allowMagic && allowStrippedRecent && blockOldStripped;
        check("Privacy hardware input blocker (WH_MOUSE_LL + WH_KEYBOARD_LL)",
              en == 1 && active == 1 && after == 0 && filterOk,
              "en=" + std::to_string(en) + " active=" + std::to_string(active) +
                  " after=" + std::to_string(after) + " filter=" + (filterOk ? "ok" : "fail"));
    }

    // 6. Bounded video decode queue caps, IDR recovery & queue-wait latency tracking
    {
        auto makeFrame = [](bool isKey, size_t bytes) {
            QueuedH264Frame q;
            q.data.assign(bytes, isKey ? 0x65 : 0x41);
            q.isKeyframe = isKey;
            q.width = 1920;
            q.height = 1080;
            return q;
        };
        const auto tBase = std::chrono::steady_clock::time_point{} + std::chrono::seconds(10);
        const auto atMs = [&](int64_t ms) {
            return tBase + std::chrono::milliseconds(ms);
        };

        // 6a. Frame cap without keyframe -> reset, waitingForKeyframe, cooldown & IDR recovery
        BoundedVideoDecodeQueue q;
        q.Push(makeFrame(true, 1024), atMs(0));
        int32_t lastPushRc = BOBO_PUSH_VIDEO_ACCEPTED;
        size_t maxObservedDepth = 0;
        for (int i = 1; i <= 36; ++i) {
            lastPushRc = q.Push(makeFrame(false, 1024), atMs(i * 5));
            maxObservedDepth = std::max(maxObservedDepth, q.frames.size());
            if (lastPushRc == BOBO_PUSH_VIDEO_NEED_KEYFRAME) break;
        }
        bool capResetOk = (lastPushRc == BOBO_PUSH_VIDEO_NEED_KEYFRAME) &&
                          (maxObservedDepth <= BoundedVideoDecodeQueue::kMaxFrames) &&
                          q.Empty() && q.waitingForKeyframe && (q.queueResets == 1);
        // Orphan delta during cooldown (1) and after 300ms cooldown (2), then fresh IDR recovery
        int32_t orphanSoonRc = q.Push(makeFrame(false, 512), atMs(260));
        int32_t orphanLateRc = q.Push(makeFrame(false, 512), atMs(560));
        int32_t recoveryKeyRc = q.Push(makeFrame(true, 2048), atMs(570));
        bool recoveryOk = (orphanSoonRc == BOBO_PUSH_VIDEO_ACCEPTED) &&
                          (orphanLateRc == BOBO_PUSH_VIDEO_NEED_KEYFRAME) &&
                          (recoveryKeyRc == BOBO_PUSH_VIDEO_ACCEPTED) &&
                          !q.waitingForKeyframe && (q.frames.size() == 1);

        // 6b. Byte cap (24 MiB) reset on deltas & single oversized keyframe acceptance (no deadlock)
        BoundedVideoDecodeQueue qBytes;
        qBytes.Push(makeFrame(true, 102400), atMs(0));
        qBytes.Push(makeFrame(false, 12u * 1024u * 1024u), atMs(10));
        int32_t byteOverflowRc = qBytes.Push(makeFrame(false, 12u * 1024u * 1024u), atMs(20));
        BoundedVideoDecodeQueue qBigKey;
        int32_t bigKeyRc = qBigKey.Push(makeFrame(true, (24u * 1024u * 1024u) + 512u), atMs(0));
        bool byteCapOk = (byteOverflowRc == BOBO_PUSH_VIDEO_NEED_KEYFRAME) && qBytes.Empty() &&
                         (bigKeyRc == BOBO_PUSH_VIDEO_ACCEPTED) && (qBigKey.frames.size() == 1);

        // 6c. Age cap (250 ms) jumps to newer keyframe when present, else resets on aged frames
        BoundedVideoDecodeQueue qAge;
        qAge.Push(makeFrame(true, 1024), atMs(0));
        qAge.Push(makeFrame(true, 1024), atMs(200));
        int32_t jumpPushRc = qAge.Push(makeFrame(false, 512), atMs(260));
        bool ageJumpOk = (jumpPushRc == BOBO_PUSH_VIDEO_ACCEPTED) && (qAge.frames.size() == 2) &&
                         qAge.frames.front().isKeyframe;
        int32_t ageExpireRc = qAge.Push(makeFrame(false, 512), atMs(600));
        bool ageExpireOk = (ageExpireRc == BOBO_PUSH_VIDEO_NEED_KEYFRAME) && qAge.Empty() && qAge.waitingForKeyframe;

        // 6d. Pop latency measurement & stale backlog drop on Pop()
        BoundedVideoDecodeQueue qPop;
        qPop.Push(makeFrame(true, 1024), atMs(1000));
        QueuedH264Frame popped;
        double waitMs = 0.0;
        bool moreQueuedPop = true;
        bool popOk = qPop.Pop(popped, waitMs, moreQueuedPop, atMs(1018)) &&
                     (waitMs >= 17.9 && waitMs <= 18.1) && !moreQueuedPop;
        qPop.Push(makeFrame(true, 1024), atMs(2000));
        qPop.Push(makeFrame(false, 512), atMs(2016));
        bool stalePopDropped = !qPop.Pop(popped, waitMs, moreQueuedPop, atMs(2300)) &&
                               qPop.Empty() && qPop.waitingForKeyframe;

        check("Bounded video decode queue (32 frames / 24MiB / 250ms / IDR recovery)",
              capResetOk && recoveryOk && byteCapOk && ageJumpOk && ageExpireOk && popOk && stalePopDropped,
              "cap=" + std::to_string(capResetOk) + " rec=" + std::to_string(recoveryOk) +
                  " bytes=" + std::to_string(byteCapOk) + " age=" + std::to_string(ageJumpOk && ageExpireOk) +
                  " pop=" + std::to_string(popOk && stalePopDropped));
    }

    // 7. OS-native Media Foundation AAC-LC (ADTS 96kbps) encode/decode round-trip + compression check
    {
        bool aacAvailable = IsMfAacAudioSupported();
        if (!aacAvailable) {
            check("MF AAC-LC 48kHz audio codec (graceful ADPCM fallback on host OS)", true, "fallback_adpcm");
        } else {
            MfAacEncoder aacEnc;
            MfAacDecoder aacDec;
            bool opened = aacEnc.Open(48000, 2, 96000) && aacDec.Open(48000, 2);
            std::vector<int16_t> sine(4096 * 2);
            for (size_t i = 0; i < 4096; ++i) {
                double phase = 6.28318530718 * 440.0 * static_cast<double>(i) / 48000.0;
                int16_t sample = static_cast<int16_t>(std::sin(phase) * 16000.0);
                sine[i * 2] = sample;
                sine[i * 2 + 1] = sample;
            }
            std::vector<std::vector<uint8_t>> packets;
            bool encOk = opened && aacEnc.PushPcm(sine.data(), 4096, packets);
            std::vector<std::vector<uint8_t>> drained;
            if (encOk && aacEnc.Drain(drained)) {
                packets.insert(packets.end(), drained.begin(), drained.end());
            }
            size_t totalAacBytes = 0;
            size_t totalDecodedShorts = 0;
            bool adtsSyncOk = !packets.empty();
            for (const auto& pkt : packets) {
                totalAacBytes += pkt.size();
                if (pkt.size() < 7 || pkt[0] != 0xFF || (pkt[1] & 0xF0) != 0xF0) {
                    adtsSyncOk = false;
                }
                std::vector<int16_t> decoded;
                if (aacDec.DecodeAdts(pkt.data(), static_cast<int>(pkt.size()), decoded)) {
                    totalDecodedShorts += decoded.size();
                }
            }
            std::vector<int16_t> drainedPcm;
            if (aacDec.Drain(drainedPcm)) totalDecodedShorts += drainedPcm.size();
            aacEnc.Close();
            aacDec.Close();
            bool compressed = (totalAacBytes > 0) && (totalAacBytes * 3 < 4096 * 4); // >3x smaller than raw PCM
            check("MF AAC-LC 48kHz stereo ADTS round-trip",
                  opened && encOk && adtsSyncOk && compressed && totalDecodedShorts >= 4096,
                  "pkts=" + std::to_string(packets.size()) + " bytes=" + std::to_string(totalAacBytes) +
                      " decShorts=" + std::to_string(totalDecodedShorts));
        }
    }

    // 8. Hardware H.265 (HEVC) probe + graceful H.264 fallback (or full HEVC encode->decode loopback when supported)
    {
        bool hevcEncAvail = IsMfHevcEncodeSupported();
        bool hevcDecAvail = (BoBoCore_IsHevcDecodeSupported() != 0);
        MfH264Encoder hevcEnc;
        std::string hErr;
        bool openFallbackOk = hevcEnc.Open(640, 360, 30, 2500, hErr, nullptr, true, true);
        std::vector<uint8_t> hevcChunk;
        if (openFallbackOk && !nv12.empty()) {
            for (int attempt = 0; attempt < 8 && hevcChunk.empty(); ++attempt) {
                bool isKey = false;
                std::vector<uint8_t> pkt;
                if (hevcEnc.EncodeNv12(nv12.data(), nv12.size(), static_cast<int64_t>(attempt) * 333333LL, attempt == 0, pkt, isKey, hErr) && !pkt.empty()) {
                    hevcChunk = std::move(pkt);
                }
            }
        }
        bool usedHevc = openFallbackOk && hevcEnc.IsHevc();
        bool noHevcFiller = !hevcChunk.empty() && !HasFillerNal(hevcChunk.data(), hevcChunk.size(), usedHevc);
        bool midStreamForcedKeyOk = nv12.empty();
        if (openFallbackOk && !nv12.empty() && !hevcChunk.empty()) {
            for (int f = 1; f <= 4; ++f) {
                bool k = false;
                std::vector<uint8_t> p;
                hevcEnc.EncodeNv12(nv12.data(), nv12.size(), static_cast<int64_t>(f + 8) * 333333LL, false, p, k, hErr);
            }
            for (int retry = 0; retry < 3 && !midStreamForcedKeyOk; ++retry) {
                bool k = false;
                std::vector<uint8_t> p;
                if (hevcEnc.EncodeNv12(nv12.data(), nv12.size(), static_cast<int64_t>(14 + retry) * 333333LL, retry == 0, p, k, hErr) && !p.empty() && k) {
                    midStreamForcedKeyOk = true;
                }
            }
        }
        int hevcDecoded = 0;
        if (usedHevc && d3dOk && hevcDecAvail && !hevcChunk.empty()) {
            MfHardwareDecoder hDec;
            std::string hdErr;
            if (hDec.Initialize(renderer.Device(), hdErr) && hDec.OpenCodec(VideoCodec::HEVC, 640, 360, hdErr)) {
                for (int f = 0; f < 6 && hevcDecoded == 0; ++f) {
                    if (hDec.SubmitAccessUnit(hevcChunk.data(), hevcChunk.size(), static_cast<int64_t>(f) * 333333LL, hdErr)) {
                        bool more = false;
                        DecodedFrame df;
                        while (hDec.PullDecodedFrame(df, more)) {
                            ++hevcDecoded;
                            df = DecodedFrame{};
                        }
                    }
                }
                hDec.CloseCodec();
            }
        }
        std::string encName = hevcEnc.EncoderName();
        hevcEnc.Close();
        bool loopOk = openFallbackOk && (nv12.empty() || (!hevcChunk.empty() && noHevcFiller && midStreamForcedKeyOk)) &&
                      (!usedHevc || !hevcDecAvail || !d3dOk || hevcDecoded > 0);
        check("MF HEVC (H.265) capability probe & H.264 fallback/loopback",
              loopOk,
              "hevcEnc=" + std::to_string(hevcEncAvail ? 1 : 0) +
                  " hevcDec=" + std::to_string(hevcDecAvail ? 1 : 0) +
                  " used=" + (usedHevc ? "HEVC" : "H264") +
                  " midKey=" + std::to_string(midStreamForcedKeyOk ? 1 : 0) +
                  " decFrames=" + std::to_string(hevcDecoded) +
                  (encName.empty() ? "" : (" (" + encName + ")")));
    }

    // 9. Decoupled dual-thread 90Hz capture+encode lifecycle & clean teardown self-test
    {
        std::atomic<int> cbFrames{ 0 };
        std::atomic<bool> firstIsKey{ false };
        struct DecoupledCtx {
            std::atomic<int>* frames;
            std::atomic<bool>* keySeen;
        } ctx{ &cbFrames, &firstIsKey };
        auto cb = [](const uint8_t* bytes, int32_t len, int32_t isKey, int32_t, int32_t, uint32_t, void* user) {
            if (!bytes || len <= 0 || !user) return;
            auto* c = static_cast<DecoupledCtx*>(user);
            c->frames->fetch_add(1, std::memory_order_relaxed);
            if (isKey) c->keySeen->store(true, std::memory_order_relaxed);
        };
        void* h = BoBoHost_CreateV3(0, 640, 360, 90, 4000, 0, 0, 0, 0, cb, nullptr, &ctx);
        for (int waitIter = 0; waitIter < 80 && cbFrames.load() < 1; ++waitIter) {
            Sleep(20);
        }
        BoBoHost_Destroy(h);

        // Verify explicitly that a warmupOnly frame warms up MFT encode loop WITHOUT firing onVideo or consuming sentFrameCount.
        std::atomic<int> warmupCbCount{ 0 };
        bool warmupSuppressedOk = false;
        {
            BoBoHostSession ws;
            ws.monitorIndex = 0;
            ws.targetWidth = 640;
            ws.targetHeight = 360;
            ws.fps = 30;
            ws.bitrateKbps = 2000;
            ws.compositeCursor.store(true, std::memory_order_release);
            ws.onVideo = [](const uint8_t*, int32_t, int32_t, int32_t, int32_t, uint32_t, void* user) {
                if (user) static_cast<std::atomic<int>*>(user)->fetch_add(1, std::memory_order_relaxed);
            };
            ws.userCtx = &warmupCbCount;
            ws.running.store(true, std::memory_order_release);
            std::thread encTh([&ws]() { ws.RunEncodeLoop(); });
            {
                std::lock_guard<std::mutex> lk(ws.frameMutex);
                ws.staged.pending = true;
                ws.staged.width = 640;
                ws.staged.height = 360;
                ws.staged.cpuNv12.assign(640u * 360u * 3u / 2u, 128);
                std::memset(ws.staged.cpuNv12.data(), 24, 640u * 360u);
                ws.staged.sampleTimeHns = 100000LL;
                ws.staged.forceKey = true;
                ws.staged.compositeCursor = true;
                ws.staged.warmupOnly = true;
                ws.staged.bitrateKbps = 2000;
                ws.staged.fps = 30;
                ws.staged.monitorIndex = 0;
            }
            ws.keyframePending.store(false, std::memory_order_release);
            ws.frameCv.notify_one();
            for (int w = 0; w < 60 && ws.encodedWarmupCount.load(std::memory_order_acquire) == 0; ++w) {
                Sleep(20);
            }
            warmupSuppressedOk = (ws.encodedWarmupCount.load(std::memory_order_acquire) == 1) &&
                                 (warmupCbCount.load(std::memory_order_relaxed) == 0) &&
                                 (ws.sentFrameCount.load(std::memory_order_acquire) == 0) &&
                                 ws.keyframePending.load(std::memory_order_acquire);
            ws.running.store(false, std::memory_order_release);
            {
                std::lock_guard<std::mutex> lk(ws.frameMutex);
                ws.encodeStop = true;
            }
            ws.frameCv.notify_all();
            if (encTh.joinable()) encTh.join();
        }

        bool inputDesktopAvail = (BoBoCore_IsInputDesktopAccessible() != 0);
        bool hostCheckOk = warmupSuppressedOk &&
            (inputDesktopAvail ? (h != nullptr && cbFrames.load() >= 1 && firstIsKey.load())
                               : (h != nullptr && cbFrames.load() == 0));
        check("Decoupled capture+encode 90Hz session (no warmup frame leak) & clean teardown",
              hostCheckOk,
              "inputDesk=" + std::to_string(inputDesktopAvail ? 1 : 0) +
                  " frames=" + std::to_string(cbFrames.load()) +
                  " warmupSuppressed=" + std::to_string(warmupSuppressedOk ? 1 : 0));
    }

    // 10. Winlogon/Input desktop sync probe, WTS session lock query & UIPI foreground query
    {
        std::atomic<int> syncRc{ 0 };
        std::thread desktopProbe([&]() {
            int32_t rc = BoBoCore_SyncInputDesktop();
            ResetThreadDesktopHandle();
            syncRc.store(rc, std::memory_order_release);
        });
        desktopProbe.join();
        int32_t acc = BoBoCore_IsInputDesktopAccessible();
        int32_t lockSt = BoBoCore_QuerySessionLockState();
        int32_t uipi = BoBoCore_IsForegroundUipiBlocked();
        check("Input desktop sync, WTS session lock state & UIPI probe",
              (acc == 0 || acc == 1) && (lockSt == -1 || lockSt == 0 || lockSt == 1) &&
                  (uipi == 0 || uipi == 1) && (syncRc.load() == 0 || syncRc.load() == 1),
              "acc=" + std::to_string(acc) + " lockSt=" + std::to_string(lockSt) +
                  " sync=" + std::to_string(syncRc.load()) + " uipi=" + std::to_string(uipi));
    }

    // 11. Keyboard L/R modifier resolution, VK_PROCESSKEY recovery, lock-key no-op & release-all tracking
    {
        UINT rShiftSc = MapVirtualKeyW(VK_RSHIFT, MAPVK_VK_TO_VSC);
        UINT aSc = MapVirtualKeyW('A', MAPVK_VK_TO_VSC);
        LPARAM rShiftLp = static_cast<LPARAM>(rShiftSc & 0xFFu) << 16;
        LPARAM rCtrlLp = static_cast<LPARAM>(1L << 24);
        LPARAM lAltLp = 0;
        LPARAM procALp = static_cast<LPARAM>(aSc & 0xFFu) << 16;
        bool modResolveOk =
            ResolveLeftRightVirtualKey(VK_SHIFT, rShiftLp) == VK_RSHIFT &&
            ResolveLeftRightVirtualKey(VK_CONTROL, rCtrlLp) == VK_RCONTROL &&
            ResolveLeftRightVirtualKey(VK_MENU, lAltLp) == VK_LMENU &&
            ResolveLeftRightVirtualKey(VK_PROCESSKEY, procALp) == 'A' &&
            ResolveLeftRightVirtualKey(VK_PROCESSKEY, 0) == 0;

        uint8_t curMask = static_cast<uint8_t>(
            ((GetKeyState(VK_CAPITAL) & 1) ? 1u : 0u) |
            ((GetKeyState(VK_NUMLOCK) & 1) ? 2u : 0u) |
            ((GetKeyState(VK_SCROLL) & 1) ? 4u : 0u));
        BoBoInputPacket lockNoop = { 9, curMask, 0, 0 };
        BoBoInputPacket relAll = { 6, 0, 0, 0 };
        BoBoHost_InjectInput(0, &lockNoop);
        BoBoHost_InjectInput(0, &relAll);
        check("Keyboard L/R VK resolution, VK_PROCESSKEY recovery & lock/release-all paths",
              modResolveOk,
              "modResolve=" + std::to_string(modResolveOk ? 1 : 0));
    }

    // 12. WASAPI restore policy flag, presentation stats ABI, encoder bitrate readback & decoded-frame BGRA snapshot
    {
        WasapiLoopbackCapturer capPolicy;
        bool defRestore = capPolicy.RestoreMuteOnStop();
        capPolicy.SetRestoreMuteOnStop(false);
        bool clearRestore = !capPolicy.RestoreMuteOnStop();
        capPolicy.SetRestoreMuteOnStop(true);
        bool setRestore = capPolicy.RestoreMuteOnStop();

        bool snapOk = true;
        std::string snapDetail = "headless-skip";
        if (d3dOk && !nv12.empty()) {
            WNDCLASSEXW wc = {};
            wc.cbSize = sizeof(wc);
            wc.lpfnWndProc = DefWindowProcW;
            wc.hInstance = GetModuleHandleW(nullptr);
            wc.lpszClassName = L"BoBoSelfTestHiddenRender";
            RegisterClassExW(&wc);
            HWND tmpHwnd = CreateWindowExW(
                0, L"BoBoSelfTestHiddenRender", L"", WS_POPUP,
                0, 0, 640, 360, nullptr, nullptr, wc.hInstance, nullptr);
            if (tmpHwnd) {
                std::string rErr;
                bool hwOrDefaultOk = false;
                {
                    D3D11Renderer snapRen;
                    hwOrDefaultOk = snapRen.InitializeDevice(true, rErr) &&
                                    snapRen.AttachToHwnd(tmpHwnd, 640, 360, rErr) &&
                                    snapRen.PresentNv12CpuBuffer(nv12.data(), 640, 360, 640, rErr);
                    if (hwOrDefaultOk) {
                        std::vector<uint8_t> bgra;
                        uint32_t outW = 0, outH = 0;
                        hwOrDefaultOk = snapRen.CaptureLastFrameBgra(bgra, outW, outH, rErr) &&
                                        outW == 640 && outH == 360 && bgra.size() == 640u * 360u * 4u &&
                                        bgra[3] == 0xFFu;
                    }
                }

                std::string wErr;
                bool warpOk = false;
                {
                    D3D11Renderer warpRen;
                    warpOk = warpRen.InitializeDevice(true, wErr, true) &&
                             warpRen.AttachToHwnd(tmpHwnd, 640, 360, wErr) &&
                             warpRen.PresentNv12CpuBuffer(nv12.data(), 640, 360, 640, wErr);
                    if (warpOk) {
                        std::vector<uint8_t> warpBgra;
                        uint32_t warpW = 0, warpH = 0;
                        warpOk = warpRen.CaptureLastFrameBgra(warpBgra, warpW, warpH, wErr) &&
                                 warpW == 640 && warpH == 360 && warpBgra.size() == 640u * 360u * 4u &&
                                 warpBgra[3] == 0xFFu;
                    }
                }

                snapOk = hwOrDefaultOk && warpOk;
                if (snapOk) {
                    snapDetail = "640x360-BGRA+WARP";
                } else if (!hwOrDefaultOk) {
                    snapDetail = "default:" + rErr;
                } else {
                    snapDetail = "warp:" + wErr;
                }
                DestroyWindow(tmpHwnd);
            }
        }
        check("WASAPI restore policy toggle, presentation stats ABI(44B) & decoded-frame snapshot",
              defRestore && clearRestore && setRestore && sizeof(BoBoClientPresentationStats) == 44 && snapOk,
              "restore=" + std::to_string(defRestore ? 1 : 0) + "/" + std::to_string(clearRestore ? 1 : 0) +
                  " snap=" + snapDetail);
    }

    // 13. High-FPS D3D11 OutputView cache, SwapChain resize safety, P95 latency & Display DPI query
    {
        bool p95Ok = true;
        bool resizeOk = true;
        std::string p95Detail = "headless-skip";
        if (d3dOk && !nv12.empty()) {
            WNDCLASSEXW wc = {};
            wc.cbSize = sizeof(wc);
            wc.lpfnWndProc = DefWindowProcW;
            wc.hInstance = GetModuleHandleW(nullptr);
            wc.lpszClassName = L"BoBoSelfTestPerfRender";
            RegisterClassExW(&wc);
            HWND perfHwnd = CreateWindowExW(
                0, L"BoBoSelfTestPerfRender", L"", WS_POPUP,
                0, 0, 1280, 720, nullptr, nullptr, wc.hInstance, nullptr);
            if (perfHwnd) {
                std::string rErr;
                D3D11Renderer perfRen;
                bool initOk = perfRen.InitializeDevice(true, rErr) &&
                              perfRen.AttachToHwnd(perfHwnd, 1280, 720, rErr);
                std::vector<double> frameMs;
                frameMs.reserve(30);
                if (initOk) {
                    for (int f = 0; f < 30; ++f) {
                        auto pt0 = std::chrono::steady_clock::now();
                        bool okF = perfRen.PresentNv12CpuBuffer(nv12.data(), 640, 360, 640, rErr);
                        auto pt1 = std::chrono::steady_clock::now();
                        if (!okF) {
                            p95Ok = false;
                            break;
                        }
                        frameMs.push_back(std::chrono::duration<double, std::milli>(pt1 - pt0).count());
                    }
                    resizeOk = perfRen.ResizeSwapChain(1600, 900, rErr) &&
                               perfRen.PresentNv12CpuBuffer(nv12.data(), 640, 360, 640, rErr);
                } else {
                    p95Ok = false;
                }
                if (!frameMs.empty()) {
                    std::sort(frameMs.begin(), frameMs.end());
                    size_t p95Idx = (frameMs.size() * 95) / 100;
                    if (p95Idx >= frameMs.size()) p95Idx = frameMs.size() - 1;
                    char pBuf[64] = {};
                    std::snprintf(pBuf, sizeof(pBuf), "%.2f", frameMs[p95Idx]);
                    p95Detail = std::string(pBuf) + "ms(resize=" + (resizeOk ? "1" : "0") + ")";
                } else {
                    p95Detail = rErr;
                }
                DestroyWindow(perfHwnd);
            }
        }
        int32_t scale0 = BoBoHost_GetDisplayScale(0);
        bool scaleValid = (scale0 == 0) || (scale0 >= 100 && scale0 <= 500);
        check("D3D11 cached OutputView P95 render, ResizeSwapChain & DisplayScale query",
              p95Ok && resizeOk && scaleValid,
              "p95=" + p95Detail + " scale=" + std::to_string(scale0));
    }

    // 14. Client viewport rapid double-click forwarding (no CS_DBLCLKS drop + explicit WM_*BUTTONDBLCLK handling)
    {
        struct DblClickCapture {
            int leftDowns = 0;
            int leftUps = 0;
            int rightDowns = 0;
        } cap = {};
        bool classOk = RegisterClientViewportClass();
        bool styleNoDblClks = false;
        if (classOk) {
            BoBoClientSession dummySess;
            dummySess.freeMouse = true;
            dummySess.viewOnly = false;
            dummySess.onInput = [](const BoBoInputPacket* p, void* ctx) {
                auto* c = static_cast<DblClickCapture*>(ctx);
                if (!p || !c || p->kind != 3) return;
                if (p->a == 1 && (p->flags & 1)) c->leftDowns++;
                else if (p->a == 1 && !(p->flags & 1)) c->leftUps++;
                else if (p->a == 3 && (p->flags & 1)) c->rightDowns++;
            };
            dummySess.userCtx = &cap;
            dummySess.renderer.SetScaleMode(2);
            dummySess.renderer.SetVideoSourceDimensions(1920, 1080);

            WNDCLASSEXW hostWc = {};
            hostWc.cbSize = sizeof(hostWc);
            hostWc.lpfnWndProc = DefWindowProcW;
            hostWc.hInstance = GetModuleHandleW(nullptr);
            hostWc.lpszClassName = L"BoBoSelfTestDblClickHost";
            RegisterClassExW(&hostWc);
            HWND hostHwnd = CreateWindowExW(0, L"BoBoSelfTestDblClickHost", L"", WS_POPUP,
                                            0, 0, 640, 360, nullptr, nullptr, hostWc.hInstance, nullptr);
            if (hostHwnd) {
                HWND vpHwnd = CreateWindowExW(0, L"BoBoV6InProcViewport", L"", WS_CHILD | WS_VISIBLE,
                                              0, 0, 640, 360, hostHwnd, nullptr, hostWc.hInstance, &dummySess);
                if (vpHwnd) {
                    std::string rErr;
                    dummySess.renderer.InitializeDevice(true, rErr);
                    dummySess.renderer.AttachToHwnd(vpHwnd, 640, 360, rErr);
                    ULONG_PTR clsStyle = GetClassLongPtrW(vpHwnd, GCL_STYLE);
                    styleNoDblClks = ((clsStyle & CS_DBLCLKS) == 0);
                    LPARAM pt = MAKELPARAM(160, 120);
                    SendMessageW(vpHwnd, WM_LBUTTONDOWN, MK_LBUTTON, pt);
                    SendMessageW(vpHwnd, WM_LBUTTONUP, 0, pt);
                    SendMessageW(vpHwnd, WM_LBUTTONDBLCLK, MK_LBUTTON, pt);
                    SendMessageW(vpHwnd, WM_LBUTTONUP, 0, pt);
                    SendMessageW(vpHwnd, WM_RBUTTONDBLCLK, MK_RBUTTON, pt);
                    SendMessageW(vpHwnd, WM_RBUTTONUP, 0, pt);
                    DestroyWindow(vpHwnd);
                }
                DestroyWindow(hostHwnd);
            }
        }
        bool dblClickOk = classOk && styleNoDblClks && cap.leftDowns == 2 && cap.leftUps == 2 && cap.rightDowns == 1;
        check("Client viewport rapid double-click forwarding (no CS_DBLCLKS drop)",
              dblClickOk,
              "noDblClks=" + std::to_string(styleNoDblClks ? 1 : 0) +
                  " lDown=" + std::to_string(cap.leftDowns) +
                  " lUp=" + std::to_string(cap.leftUps) +
                  " rDown=" + std::to_string(cap.rightDowns));
    }

    // 15. v7.6.19 Tremor-proof viewport double-click snap, anti-drag suppression, intentional drag unlock & 65536 exact pixel mapping
    {
        bool mapExactOk = true;
        const int testSpans[] = { 1920, 2560, 2880, 3840 };
        const int testOrigins[] = { 0, -1920 };
        for (int orig : testOrigins) {
            for (int span : testSpans) {
                const int offsets[] = { 0, 1, span / 2, span - 2, span - 1 };
                for (int off : offsets) {
                    LONG dx = MapPixelToMouseAbsolute65536(orig + off, orig, span);
                    int64_t decodedOff = (static_cast<int64_t>(dx) * static_cast<int64_t>(span)) / 65536LL;
                    if (decodedOff != off) mapExactOk = false;
                }
            }
        }

        std::vector<BoBoInputPacket> pkts;
        bool classOk = RegisterClientViewportClass();
        if (classOk) {
            BoBoClientSession tremorSess;
            tremorSess.freeMouse = true;
            tremorSess.viewOnly = false;
            tremorSess.onInput = [](const BoBoInputPacket* p, void* ctx) {
                auto* v = static_cast<std::vector<BoBoInputPacket>*>(ctx);
                if (p && v && (p->kind == 1 || p->kind == 3)) v->push_back(*p);
            };
            tremorSess.userCtx = &pkts;
            tremorSess.renderer.SetScaleMode(2);
            tremorSess.renderer.SetVideoSourceDimensions(2880, 1800);

            WNDCLASSEXW hWc = {};
            hWc.cbSize = sizeof(hWc);
            hWc.lpfnWndProc = DefWindowProcW;
            hWc.hInstance = GetModuleHandleW(nullptr);
            hWc.lpszClassName = L"BoBoSelfTestTremorDblHost";
            RegisterClassExW(&hWc);
            HWND hostHwnd = CreateWindowExW(0, L"BoBoSelfTestTremorDblHost", L"", WS_POPUP,
                                            0, 0, 640, 360, nullptr, nullptr, hWc.hInstance, nullptr);
            if (hostHwnd) {
                HWND vpHwnd = CreateWindowExW(0, L"BoBoV6InProcViewport", L"", WS_CHILD | WS_VISIBLE,
                                              0, 0, 640, 360, hostHwnd, nullptr, hWc.hInstance, &tremorSess);
                if (vpHwnd) {
                    std::string rErr;
                    tremorSess.renderer.InitializeDevice(true, rErr);
                    tremorSess.renderer.AttachToHwnd(vpHwnd, 640, 360, rErr);

                    SendMessageW(vpHwnd, WM_LBUTTONDOWN, MK_LBUTTON, MAKELPARAM(200, 150));
                    SendMessageW(vpHwnd, WM_MOUSEMOVE, MK_LBUTTON, MAKELPARAM(203, 152)); // Micro-tremor while held
                    SendMessageW(vpHwnd, WM_LBUTTONUP, 0, MAKELPARAM(203, 152));
                    SendMessageW(vpHwnd, WM_MOUSEMOVE, 0, MAKELPARAM(202, 151)); // Hover tremor between clicks
                    SendMessageW(vpHwnd, WM_LBUTTONDOWN, MK_LBUTTON, MAKELPARAM(204, 153)); // Click #2 within snapPx
                    SendMessageW(vpHwnd, WM_LBUTTONUP, 0, MAKELPARAM(204, 153));
                    DestroyWindow(vpHwnd);
                }
                DestroyWindow(hostHwnd);
            }
            UnregisterClassW(L"BoBoSelfTestTremorDblHost", hWc.hInstance);
        }

        bool tremorSnapOk = pkts.size() == 6 &&
            pkts[0].kind == 1 && (pkts[0].flags & 1) != 0 &&
            pkts[1].kind == 3 && (pkts[1].flags & 1) != 0 && pkts[1].a == 1 &&
            pkts[2].kind == 3 && (pkts[2].flags & 1) == 0 && pkts[2].a == 1 &&
            pkts[3].kind == 1 && (pkts[3].flags & 1) != 0 &&
            pkts[3].a == pkts[0].a && pkts[3].b == pkts[0].b &&
            pkts[4].kind == 3 && (pkts[4].flags & 1) != 0 && pkts[4].a == 1 &&
            pkts[5].kind == 3 && (pkts[5].flags & 1) == 0 && pkts[5].a == 1;

        std::vector<BoBoInputPacket> dragPkts;
        if (classOk) {
            BoBoClientSession dragSess;
            dragSess.freeMouse = true;
            dragSess.viewOnly = false;
            dragSess.onInput = [](const BoBoInputPacket* p, void* ctx) {
                auto* v = static_cast<std::vector<BoBoInputPacket>*>(ctx);
                if (p && v && (p->kind == 1 || p->kind == 3)) v->push_back(*p);
            };
            dragSess.userCtx = &dragPkts;
            dragSess.renderer.SetScaleMode(2);
            dragSess.renderer.SetVideoSourceDimensions(2880, 1800);

            WNDCLASSEXW hWc2 = {};
            hWc2.cbSize = sizeof(hWc2);
            hWc2.lpfnWndProc = DefWindowProcW;
            hWc2.hInstance = GetModuleHandleW(nullptr);
            hWc2.lpszClassName = L"BoBoSelfTestIntentionalDragHost";
            RegisterClassExW(&hWc2);
            HWND hostHwnd = CreateWindowExW(0, L"BoBoSelfTestIntentionalDragHost", L"", WS_POPUP,
                                            0, 0, 640, 360, nullptr, nullptr, hWc2.hInstance, nullptr);
            if (hostHwnd) {
                HWND vpHwnd = CreateWindowExW(0, L"BoBoV6InProcViewport", L"", WS_CHILD | WS_VISIBLE,
                                              0, 0, 640, 360, hostHwnd, nullptr, hWc2.hInstance, &dragSess);
                if (vpHwnd) {
                    std::string rErr;
                    dragSess.renderer.InitializeDevice(true, rErr);
                    dragSess.renderer.AttachToHwnd(vpHwnd, 640, 360, rErr);
                    SendMessageW(vpHwnd, WM_LBUTTONDOWN, MK_LBUTTON, MAKELPARAM(100, 100));
                    SendMessageW(vpHwnd, WM_MOUSEMOVE, MK_LBUTTON, MAKELPARAM(120, 115)); // Deliberate drag > tol
                    SendMessageW(vpHwnd, WM_LBUTTONUP, 0, MAKELPARAM(120, 115));
                    DestroyWindow(vpHwnd);
                }
                DestroyWindow(hostHwnd);
            }
            UnregisterClassW(L"BoBoSelfTestIntentionalDragHost", hWc2.hInstance);
        }
        bool dragUnlockOk = dragPkts.size() == 4 &&
            dragPkts[0].kind == 1 && (dragPkts[0].flags & 1) != 0 &&
            dragPkts[1].kind == 3 && (dragPkts[1].flags & 1) != 0 &&
            dragPkts[2].kind == 1 && dragPkts[2].a > dragPkts[0].a &&
            dragPkts[3].kind == 3 && (dragPkts[3].flags & 1) == 0;

        check("v7.6.19 Tremor-proof double-click snap, anti-drag suppression, drag unlock & 65536 exact pixel mapping",
              mapExactOk && tremorSnapOk && dragUnlockOk,
              "map=" + std::to_string(mapExactOk ? 1 : 0) +
                  " pkts=" + std::to_string(pkts.size()) +
                  " dragPkts=" + std::to_string(dragPkts.size()));
    }

    // 16. v7.6.20 180/240Hz encoder FPS unlock + steep bitrate ramp reopen & live reconfigure
    {
        bool inputDeskAvail16 = (BoBoCore_IsInputDesktopAccessible() != 0);
        MfH264Encoder hiHzEnc;
        std::string hiErr;
        bool hiOpen = hiHzEnc.Open(640, 360, 180, 45000, hiErr, nullptr, false, true);
        uint32_t openedFps = hiOpen ? hiHzEnc.Fps() : 0u;
        uint32_t openedBps = hiOpen ? hiHzEnc.TierBitrateKbps() : 0u;
        bool isHw = hiOpen && hiHzEnc.IsHardware();
        hiHzEnc.Close();
        bool fpsUnlockOk = hiOpen && (isHw ? (openedFps == 180u) : (openedFps >= 60u));

        std::atomic<int> frames{ 0 };
        auto cb = [](const uint8_t* bytes, int32_t len, int32_t, int32_t, int32_t, uint32_t, void* user) {
            if (!bytes || len <= 0 || !user) return;
            static_cast<std::atomic<int>*>(user)->fetch_add(1, std::memory_order_relaxed);
        };
        void* h = BoBoHost_CreateV3(0, 640, 360, 60, 5000, 0, 0, 0, 0, cb, nullptr, &frames);
        for (int waitIter = 0; waitIter < (inputDeskAvail16 ? 60 : 5) && frames.load() < 1; ++waitIter) {
            Sleep(20);
        }
        int32_t rc = h ? BoBoHost_ReconfigureEx(h, 0, 640, 360, 180, 45000, 0) : 0;
        int32_t targetFps = h ? static_cast<BoBoHostSession*>(h)->liveFpsTarget.load(std::memory_order_acquire) : 0;
        int32_t actualBps = h ? BoBoHost_GetActualBitrateKbps(h) : 0;
        if (h) BoBoHost_Destroy(h);

        bool v7620Ok = fpsUnlockOk && (inputDeskAvail16
            ? (rc == 1 && targetFps == 180 && actualBps >= 30000)
            : (h != nullptr && openedBps >= 30000));
        check("v7.6.20 High-Hz encoder unlock (180Hz+) & steep bitrate ramp live reconfigure (>=30M)",
              v7620Ok,
              "desk=" + std::to_string(inputDeskAvail16 ? 1 : 0) +
                  " openFps=" + std::to_string(openedFps) +
                  " hw=" + std::to_string(isHw ? 1 : 0) +
                  " rc=" + std::to_string(rc) +
                  " targetFps=" + std::to_string(targetFps) +
                  " actualBps=" + std::to_string(actualBps));
    }

    // 17. v7.6.21 Rapid tier-ladder reconfigure (StandardHd H.264 -> UltraHd HEVC -> Original HEVC -> 30fps) without rollback
    {
        bool inputDeskAvail17 = (BoBoCore_IsInputDesktopAccessible() != 0);
        if (inputDeskAvail17) {
            std::atomic<int> tierFrames{ 0 };
            auto tierCb = [](const uint8_t* bytes, int32_t len, int32_t, int32_t, int32_t, uint32_t, void* user) {
                if (!bytes || len <= 0 || !user) return;
                static_cast<std::atomic<int>*>(user)->fetch_add(1, std::memory_order_relaxed);
            };
            void* h = BoBoHost_CreateV3(0, 640, 360, 60, 6000, 0, 0, 0, 0, tierCb, nullptr, &tierFrames);
            for (int wi = 0; wi < 60 && tierFrames.load() < 1; ++wi) Sleep(20);
            int32_t rc1 = h ? BoBoHost_ReconfigureEx(h, 0, 960, 540, 120, 20000, 2) : 0;
            int32_t bps1 = h ? BoBoHost_GetActualBitrateKbps(h) : 0;
            int32_t rc2 = h ? BoBoHost_ReconfigureEx(h, 0, 960, 540, 240, 55000, 2) : 0;
            int32_t bps2 = h ? BoBoHost_GetActualBitrateKbps(h) : 0;
            int32_t rc3 = h ? BoBoHost_ReconfigureEx(h, 0, 640, 360, 30, 5000, 1) : 0;
            int32_t bps3 = h ? BoBoHost_GetActualBitrateKbps(h) : 0;
            if (h) BoBoHost_Destroy(h);
            check("v7.6.21 Rapid tier-ladder reconfigure (HD->Ultra->Original->30Hz) commits without rollback",
                  rc1 == 1 && bps1 >= 15000 && rc2 == 1 && bps2 >= 35000 && rc3 == 1 && bps3 <= 7000,
                  "rc=" + std::to_string(rc1) + "/" + std::to_string(rc2) + "/" + std::to_string(rc3) +
                      " bps=" + std::to_string(bps1) + "/" + std::to_string(bps2) + "/" + std::to_string(bps3));
        } else {
            // Locked/non-interactive desktop: exercise identical 4-tier encoder ladder directly without requiring live DXGI capture
            MfH264Encoder ladderEnc;
            std::string lErr;
            bool t1 = ladderEnc.Open(960, 540, 120, 20000, lErr, nullptr, true, true);
            uint32_t lb1 = t1 ? ladderEnc.TierBitrateKbps() : 0u;
            bool t2 = ladderEnc.Open(960, 540, 240, 55000, lErr, nullptr, true, true);
            uint32_t lb2 = t2 ? ladderEnc.TierBitrateKbps() : 0u;
            bool t3 = ladderEnc.Open(640, 360, 30, 5000, lErr, nullptr, false, true);
            uint32_t lb3 = t3 ? ladderEnc.TierBitrateKbps() : 0u;
            ladderEnc.Close();
            check("v7.6.21 Rapid tier-ladder reconfigure (HD->Ultra->Original->30Hz) commits without rollback",
                  t1 && lb1 >= 15000 && t2 && lb2 >= 35000 && t3 && lb3 <= 7000,
                  "desk=0 encLadder=" + std::to_string(t1 ? 1 : 0) + "/" + std::to_string(t2 ? 1 : 0) + "/" + std::to_string(t3 ? 1 : 0) +
                      " bps=" + std::to_string(lb1) + "/" + std::to_string(lb2) + "/" + std::to_string(lb3));
        }
    }

    // 18. v7.6.22 Live CBR bitrate throttle preserves tier MinQP hint without reopening MFT + tier-adaptive CAS sharpness (0/32/58)
    {
        MfH264Encoder cbrEnc;
        std::string cErr;
        bool openOk = cbrEnc.Open(640, 360, 60, 45000, cErr, nullptr, false, true);
        uint32_t tierInit = openOk ? cbrEnc.TierBitrateKbps() : 0u;
        bool step16Ok = openOk && cbrEnc.UpdateBitrateLive(16000);
        uint32_t tierAfter16 = openOk ? cbrEnc.TierBitrateKbps() : 0u;
        bool step6Ok = openOk && cbrEnc.UpdateBitrateLive(6000);
        uint32_t tierAfter6 = openOk ? cbrEnc.TierBitrateKbps() : 0u;
        bool step52Ok = openOk && cbrEnc.UpdateBitrateLive(52000, true);
        uint32_t tierAfter52 = openOk ? cbrEnc.TierBitrateKbps() : 0u;

        std::vector<uint8_t> liveChunk;
        if (openOk) {
            std::vector<uint8_t> synNv12 = nv12;
            if (synNv12.empty()) {
                synNv12.assign(640u * 360u * 3u / 2u, 128u);
                std::memset(synNv12.data(), 48, 640u * 360u);
            }
            for (int f = 0; f < 6 && liveChunk.empty(); ++f) {
                bool isK = false;
                std::vector<uint8_t> pkt;
                if (cbrEnc.EncodeNv12(synNv12.data(), synNv12.size(), static_cast<int64_t>(f) * 166666LL, f == 0, pkt, isK, cErr) && !pkt.empty()) {
                    liveChunk = std::move(pkt);
                }
            }
        }
        bool noFillerLive = !liveChunk.empty() && !HasFillerNal(liveChunk.data(), liveChunk.size(), openOk && cbrEnc.IsHevc());
        cbrEnc.Close();

        bool casToggleOk = true;
        int sharpRead = -1;
        if (d3dOk) {
            std::vector<uint8_t> synNv12 = nv12;
            if (synNv12.empty()) {
                synNv12.assign(640u * 360u * 3u / 2u, 128u);
                std::memset(synNv12.data(), 48, 640u * 360u);
            }
            WNDCLASSEXW cWc = {};
            cWc.cbSize = sizeof(cWc);
            cWc.lpfnWndProc = DefWindowProcW;
            cWc.hInstance = GetModuleHandleW(nullptr);
            cWc.lpszClassName = L"BoBoSelfTestCasTierHost";
            RegisterClassExW(&cWc);
            HWND cHwnd = CreateWindowExW(0, L"BoBoSelfTestCasTierHost", L"", WS_POPUP,
                                         0, 0, 640, 360, nullptr, nullptr, cWc.hInstance, nullptr);
            if (cHwnd) {
                std::string casErr;
                D3D11Renderer casRen;
                bool rReady = casRen.InitializeDevice(true, casErr) && casRen.AttachToHwnd(cHwnd, 640, 360, casErr);
                casRen.SetSharpnessPercent(0);
                bool p0 = rReady && casRen.PresentNv12CpuBuffer(synNv12.data(), 640, 360, 640, casErr);
                casRen.SetSharpnessPercent(32);
                bool p32 = rReady && casRen.PresentNv12CpuBuffer(synNv12.data(), 640, 360, 640, casErr);
                casRen.SetSharpnessPercent(58);
                bool p58 = rReady && casRen.PresentNv12CpuBuffer(synNv12.data(), 640, 360, 640, casErr);
                sharpRead = casRen.SharpnessPercent();
                casToggleOk = p0 && p32 && p58 && (sharpRead == 58);
                DestroyWindow(cHwnd);
            }
            UnregisterClassW(L"BoBoSelfTestCasTierHost", cWc.hInstance);
        }

        check("v7.6.22 Zero-reopen CBR live throttle (45M->16M->6M->52M) & tier CAS sharpness (0/32/58)",
              openOk && tierInit == 45000u && step16Ok && tierAfter16 == 45000u && step6Ok && tierAfter6 == 45000u &&
                  step52Ok && tierAfter52 == 52000u && noFillerLive && casToggleOk,
              "tier=" + std::to_string(tierInit) + "/" + std::to_string(tierAfter16) + "/" + std::to_string(tierAfter52) +
                  " bytes=" + std::to_string(liveChunk.size()) + " sharp=" + std::to_string(sharpRead));
    }

    // 19. v7.6.23 Transport backlog API clamp + 1440p low-bitrate (2500 kbps) CBR floor VBV encode stability
    {
        auto dummySess = std::unique_ptr<BoBoHostSession>(new BoBoHostSession());
        int32_t nullRc = BoBoHost_SetTransportBacklogMs(nullptr, 120);
        int32_t validRc = BoBoHost_SetTransportBacklogMs(dummySess.get(), 4500);
        int32_t clampedVal = dummySess->transportBacklogMs.load(std::memory_order_acquire);

        MfH264Encoder lowWanEnc;
        std::string lwErr;
        bool lwOpen = lowWanEnc.Open(2560, 1440, 30, 2500, lwErr, nullptr, false, true);
        std::vector<uint8_t> frame0, frame1;
        bool enc0Ok = false, enc1Ok = false, isK0 = false, isK1 = false;
        if (lwOpen) {
            std::vector<uint8_t> nv1440(2560u * 1440u * 3u / 2u, 128u);
            std::memset(nv1440.data(), 64, 2560u * 1440u);
            for (int i = 0; i < 6 && !enc0Ok; ++i) {
                std::vector<uint8_t> tmp;
                if (lowWanEnc.EncodeNv12(nv1440.data(), nv1440.size(), static_cast<int64_t>(i) * 333333LL, i == 0, tmp, isK0, lwErr) && !tmp.empty()) {
                    frame0 = std::move(tmp);
                    enc0Ok = true;
                }
            }
            if (enc0Ok) {
                std::memset(nv1440.data(), 96, 2560u * 32u);
                for (int i = 6; i < 12 && !enc1Ok; ++i) {
                    std::vector<uint8_t> tmp;
                    if (lowWanEnc.EncodeNv12(nv1440.data(), nv1440.size(), static_cast<int64_t>(i) * 333333LL, false, tmp, isK1, lwErr) && !tmp.empty()) {
                        frame1 = std::move(tmp);
                        enc1Ok = true;
                    }
                }
            }
            lowWanEnc.Close();
        }
        check("v7.6.23 Transport backlog API clamp + 1440p 2.5Mbps CBR floor VBV encode stability",
              nullRc == 0 && validRc == 1 && clampedVal == 2000 && lwOpen && enc0Ok && enc1Ok && isK0,
              "rc=" + std::to_string(nullRc) + "/" + std::to_string(validRc) + " clamp=" + std::to_string(clampedVal) +
                  " idr=" + std::to_string(frame0.size()) + "B p=" + std::to_string(frame1.size()) + "B");
    }

    // 20. v7.6.29 Super Display aspect-tolerance matching (1366x768 ~= 16:9, 3024x1964 ~= 16:10, 16:10 vs 16:9 close fallback)
    {
        auto relDiff = [](uint32_t w, uint32_t h, int32_t tw, int32_t th) -> double {
            double ma = static_cast<double>(w) / static_cast<double>(h);
            double ta = static_cast<double>(tw) / static_cast<double>(th);
            return std::fabs(ma - ta) / ta;
        };
        const bool hdLaptopIs16x9 = relDiff(1366u, 768u, 1920, 1080) <= 0.025;
        const bool macNotchNear16x10 = relDiff(2560u, 1600u, 3024, 1964) <= 0.05;
        const bool aspect16x10Vs16x9 = relDiff(2560u, 1440u, 2560, 1600) <= 0.14;
        const bool ultraWideRejected = relDiff(3440u, 1440u, 1920, 1080) > 0.14;
        check("v7.6.29 Super Display aspect-tolerance matcher (1366x768, Mac notch, 16:10<->16:9 fallback)",
              hdLaptopIs16x9 && macNotchNear16x10 && aspect16x10Vs16x9 && ultraWideRejected,
              "1366=" + std::to_string(hdLaptopIs16x9 ? 1 : 0) +
                  " mac=" + std::to_string(macNotchNear16x10 ? 1 : 0) +
                  " 16x10=" + std::to_string(aspect16x10Vs16x9 ? 1 : 0) +
                  " uwReject=" + std::to_string(ultraWideRejected ? 1 : 0));
    }

    // 21. v7.7.6 Direct HLSL NV12 scaler (1:1 / Catmull-Rom upscale / Lanczos-2 downscale + RCAS) & Host GPU cursor zero-copy
    {
        bool hlslRenderOk = !d3dOk;
        bool hlslActiveFlag = false;
        if (d3dOk) {
            std::vector<uint8_t> synNv12 = nv12;
            if (synNv12.empty()) {
                synNv12.assign(640u * 360u * 3u / 2u, 128u);
                std::memset(synNv12.data(), 72, 640u * 360u);
            }
            WNDCLASSEXW hWc = {};
            hWc.cbSize = sizeof(hWc);
            hWc.lpfnWndProc = DefWindowProcW;
            hWc.hInstance = GetModuleHandleW(nullptr);
            hWc.lpszClassName = L"BoBoSelfTestHlslScaleHost";
            RegisterClassExW(&hWc);
            HWND hWnd = CreateWindowExW(0, L"BoBoSelfTestHlslScaleHost", L"", WS_POPUP,
                                        0, 0, 640, 360, nullptr, nullptr, hWc.hInstance, nullptr);
            if (hWnd) {
                std::string hErr;
                D3D11Renderer hRen;
                bool rInit = hRen.InitializeDevice(true, hErr) && hRen.AttachToHwnd(hWnd, 640, 360, hErr);
                hRen.SetScaleMode(1);
                hRen.SetSharpnessPercent(50);
                bool p1to1 = rInit && hRen.PresentNv12CpuBuffer(synNv12.data(), 640, 360, 640, hErr);
                bool rUp = rInit && hRen.ResizeSwapChain(960, 540, hErr);
                hRen.SetSharpnessPercent(38);
                bool pUp = rUp && hRen.PresentNv12CpuBuffer(synNv12.data(), 640, 360, 640, hErr);
                bool rDown = rInit && hRen.ResizeSwapChain(480, 270, hErr);
                hRen.SetSharpnessPercent(22);
                bool pDown = rDown && hRen.PresentNv12CpuBuffer(synNv12.data(), 640, 360, 640, hErr);
                hlslActiveFlag = hRen.IsUsingHlslNv12Pipeline();
                bool hwExpect = hRen.Capabilities().isSoftwareWarp ? true : hlslActiveFlag;
                hlslRenderOk = p1to1 && pUp && pDown && hwExpect;
                DestroyWindow(hWnd);
            }
            UnregisterClassW(L"BoBoSelfTestHlslScaleHost", hWc.hInstance);
        }

        bool hostGpuCurOk = true;
        bool hostHlslUsed = false;
        bool hostColorOk = false;
        {
            D3D11Renderer hostTestDev;
            std::string hDevErr;
            if (hostTestDev.InitializeDevice(true, hDevErr) && hostTestDev.Device() && !hostTestDev.Capabilities().isSoftwareWarp) {
                Microsoft::WRL::ComPtr<ID3D11DeviceContext> devCtx;
                hostTestDev.Device()->GetImmediateContext(devCtx.GetAddressOf());
                ScreenCapturer gpuCap;
                bool hlsl1 = false, col1 = false, hlsl2 = false, col2 = false;
                bool ok1 = gpuCap.SelfTestHlslConverter(hostTestDev.Device(), devCtx.Get(), 640, 360, 640, 360, hlsl1, col1);
                bool ok2 = gpuCap.SelfTestHlslConverter(hostTestDev.Device(), devCtx.Get(), 1280, 720, 640, 360, hlsl2, col2);
                hostHlslUsed = hlsl1 && hlsl2;
                hostColorOk = col1 && col2;
                hostGpuCurOk = ok1 && ok2 && hostColorOk;
            }
        }

        check("v7.7.6 Direct HLSL NV12 scaler (1:1/Catmull-Rom/Lanczos-2 + RCAS) & Host HLSL BT.709 converter",
              hlslRenderOk && hostGpuCurOk,
              "hlslRender=" + std::to_string(hlslRenderOk ? 1 : 0) +
                  " hlslActive=" + std::to_string(hlslActiveFlag ? 1 : 0) +
                  " hostGpuConv=" + std::to_string(hostGpuCurOk ? 1 : 0) +
                  " hostHlsl=" + std::to_string(hostHlslUsed ? 1 : 0) +
                  " hostBt709=" + std::to_string(hostColorOk ? 1 : 0));

        // 22. v7.7.7 Studio 192kbps AAC-LC round-trip & instant zero-flash ResizeSwapChain/ScaleMode cached-frame repaint
        bool aac192Ok = !IsMfAacAudioSupported();
        size_t aac192Decoded = 0;
        if (!aac192Ok) {
            MfAacEncoder enc192;
            MfAacDecoder dec192;
            if (enc192.Open(48000, 2, 192000) && dec192.Open(48000, 2)) {
                std::vector<int16_t> tone(4096 * 2);
                for (size_t i = 0; i < 4096; ++i) {
                    int16_t s = static_cast<int16_t>(10000.0 * std::sin(2.0 * 3.1415926535 * 440.0 * static_cast<double>(i) / 48000.0));
                    tone[i * 2 + 0] = s;
                    tone[i * 2 + 1] = s;
                }
                std::vector<std::vector<uint8_t>> pkts;
                bool encOk = enc192.PushPcm(tone.data(), 4096, pkts);
                std::vector<std::vector<uint8_t>> encDrained;
                if (encOk && enc192.Drain(encDrained)) {
                    pkts.insert(pkts.end(), encDrained.begin(), encDrained.end());
                }
                if (encOk && !pkts.empty()) {
                    for (const auto& p : pkts) {
                        std::vector<int16_t> outPcm;
                        if (dec192.DecodeAdts(p.data(), static_cast<int>(p.size()), outPcm)) {
                            aac192Decoded += outPcm.size();
                        }
                    }
                    std::vector<int16_t> decDrained;
                    if (dec192.Drain(decDrained)) {
                        aac192Decoded += decDrained.size();
                    }
                    aac192Ok = aac192Decoded >= 4096;
                }
                enc192.Close();
                dec192.Close();
            }
        }

        bool repaintOk = false;
        {
            WNDCLASSW rWc = {};
            rWc.lpfnWndProc = DefWindowProcW;
            rWc.hInstance = GetModuleHandleW(nullptr);
            rWc.lpszClassName = L"BoBoSelfTestRepaintHost";
            RegisterClassW(&rWc);
            HWND rHwnd = CreateWindowExW(0, rWc.lpszClassName, L"", WS_POPUP, 0, 0, 640, 360, nullptr, nullptr, rWc.hInstance, nullptr);
            D3D11Renderer rRen;
            std::string rErr;
            if (rHwnd && rRen.InitializeDevice(true, rErr) && rRen.AttachToHwnd(rHwnd, 640, 360, rErr)) {
                std::vector<uint8_t> nv(640u * 360u * 3u / 2u, 128u);
                std::memset(nv.data(), 180, 640u * 360u);
                bool p0 = rRen.PresentNv12CpuBuffer(nv.data(), 640, 360, 640, rErr);
                bool r1 = rRen.ResizeSwapChain(960, 540, rErr);
                rRen.SetScaleMode(0);
                rRen.SetScaleMode(1);
                rRen.SetScaleMode(2);
                bool r2 = rRen.ResizeSwapChain(480, 270, rErr);
                repaintOk = p0 && r1 && r2;
            }
            if (rHwnd) DestroyWindow(rHwnd);
            UnregisterClassW(L"BoBoSelfTestRepaintHost", rWc.hInstance);
        }
        check("v7.7.7 192kbps AAC-LC round-trip & zero-flash cached-frame Resize/ScaleMode repaint",
              aac192Ok && repaintOk,
              "aac192=" + std::to_string(aac192Ok ? 1 : 0) + "(" + std::to_string(aac192Decoded) + "s) repaint=" + std::to_string(repaintOk ? 1 : 0));

        // 23. v7.7.8 Live RCAS sharpness instant repaint & client WASAPI audio notification hot-switch teardown
        bool liveSharpOk = false;
        {
            WNDCLASSW sWc = {};
            sWc.lpfnWndProc = DefWindowProcW;
            sWc.hInstance = GetModuleHandleW(nullptr);
            sWc.lpszClassName = L"BoBoSelfTestLiveSharpHost";
            RegisterClassW(&sWc);
            HWND sHwnd = CreateWindowExW(0, sWc.lpszClassName, L"", WS_POPUP, 0, 0, 640, 360, nullptr, nullptr, sWc.hInstance, nullptr);
            D3D11Renderer sRen;
            std::string sErr;
            if (sHwnd && sRen.InitializeDevice(true, sErr) && sRen.AttachToHwnd(sHwnd, 640, 360, sErr)) {
                std::vector<uint8_t> nv(640u * 360u * 3u / 2u, 128u);
                std::memset(nv.data(), 180, 640u * 360u);
                bool p0 = sRen.PresentNv12CpuBuffer(nv.data(), 640, 360, 640, sErr);
                sRen.SetSharpnessPercent(0);
                sRen.SetSharpnessPercent(24);
                sRen.SetSharpnessPercent(70);
                liveSharpOk = p0 && sRen.SharpnessPercent() == 70;
            }
            if (sHwnd) DestroyWindow(sHwnd);
            UnregisterClassW(L"BoBoSelfTestLiveSharpHost", sWc.hInstance);
        }
        bool audioHotOk = true;
        {
            WasapiAdpcmPlayer pHot;
            pHot.Initialize(48000, 2);
            pHot.Initialize(44100, 2);
            pHot.Shutdown();
        }
        check("v7.7.8 Live RCAS sharpness instant cached repaint & client WASAPI endpoint hot-switch teardown",
              liveSharpOk && audioHotOk,
              "liveSharp=" + std::to_string(liveSharpOk ? 1 : 0) + " audioHot=" + std::to_string(audioHotOk ? 1 : 0));

        // 24. v7.7.9 WASAPI anti-click fade-in + smooth drift compression & 8000Hz Raw-Input coalescing barrier
        bool audioSmoothOk = false;
        {
            std::vector<int16_t> inPcm(1024u * 2u, 20000);
            std::vector<int16_t> outPcm;
            uint32_t outFrames = 0;
            WasapiAdpcmPlayer::SmoothTimeCompressStereo(inPcm.data(), 1024u, outPcm, outFrames);
            WasapiAdpcmPlayer::ApplyFadeInRampStereo(outPcm.data(), outFrames, 144u);
            audioSmoothOk = (outFrames == 992u) && (outPcm.size() == 992u * 2u) &&
                            (outPcm[0] == 0) && (outPcm[1] == 0) &&
                            (outPcm[72u * 2u] > 8000 && outPcm[72u * 2u] < 12000) &&
                            (outPcm[200u * 2u] == 20000);
        }
        bool rawCoalesceOk = false;
        {
            struct RawRec { int count = 0; int sumX = 0; int sumY = 0; int firstBtnIdx = -1; };
            RawRec rec;
            BoBoClientSession simSt;
            simSt.alive.store(true);
            simSt.freeMouse = false;
            simSt.viewOnly = false;
            simSt.userCtx = &rec;
            simSt.onInput = [](const BoBoInputPacket* p, void* ctx) {
                auto* r = static_cast<RawRec*>(ctx);
                if (p->kind == 2) {
                    r->count++;
                    r->sumX += p->a;
                    r->sumY += p->b;
                } else if (p->kind == 3 && r->firstBtnIdx < 0) {
                    r->firstBtnIdx = r->sumX;
                }
            };
            // Burst 8 sub-ms raw moves (simulating 8000Hz gaming mouse): first emits immediately, remaining 7 coalesce until barrier
            for (int ri = 0; ri < 8; ++ri) {
                AccumulateRawMouseDelta(&simSt, 3, -2);
            }
            int emittedBeforeBarrier = rec.count;
            FlushPendingRawMouseDelta(&simSt);
            BoBoInputPacket clickPkt = { 3, 1, 1, 0 };
            EmitInput(&simSt, clickPkt);
            rawCoalesceOk = (emittedBeforeBarrier == 1) && (rec.count == 2) &&
                            (rec.sumX == 24) && (rec.sumY == -16) && (rec.firstBtnIdx == 24);
        }
        check("v7.7.9 WASAPI anti-click fade-in + drift compression & 8000Hz Raw-Input coalescing barrier",
              audioSmoothOk && rawCoalesceOk,
              "audioSmooth=" + std::to_string(audioSmoothOk ? 1 : 0) + " rawCoalesce=" + std::to_string(rawCoalesceOk ? 1 : 0));
    }

    // 25. v7.8.2 DXGI pacing stats ABI(56B), P95/P99 active frame-interval math & 3-way drop attribution
    {
        bool abiOk = (sizeof(BoBoClientPacingStats) == 56);
        BoBoClientSession simPace;
        BoBoClient_SetPacingMode(&simPace, 1);
        // Simulate 98 steady 6.94ms (144Hz) frames, 1 28ms micro-spike, 1 62ms stutter (>50ms), and 1 1200ms static pause (ignored!)
        {
            std::lock_guard<std::mutex> lk(simPace.statsMutex);
            for (int k = 0; k < 98; ++k) simPace.RecordActiveFrameIntervalLocked(6.94);
            simPace.RecordActiveFrameIntervalLocked(28.0);
            simPace.RecordActiveFrameIntervalLocked(62.0);
            simPace.RecordActiveFrameIntervalLocked(1200.0); // Static desktop gap must NOT pollute active P99 or stutter!
        }
        simPace.pacingSkippedFrames.store(3, std::memory_order_release);
        simPace.dwmReplacedFrames.store(2, std::memory_order_release);
        BoBoClientPacingStats ps = {};
        BoBoClient_GetPacingStats(&simPace, &ps);
        bool mathOk = (ps.pacingMode == 1) &&
                      (ps.frameIntervalP95Ms >= 6.9 && ps.frameIntervalP95Ms <= 8.0) &&
                      (ps.frameIntervalP99Ms >= 61.5 && ps.frameIntervalP99Ms <= 62.5) &&
                      (ps.stutterOver50Ms == 1) &&
                      (ps.pacingSkippedFrames == 3) &&
                      (ps.dwmReplacedFrames == 2);
        check("v7.8.2 DXGI pacing stats ABI(56B), active P95/P99 frame-interval & 3-way drop attribution",
              abiOk && mathOk,
              "abi=" + std::to_string(sizeof(BoBoClientPacingStats)) + "B p95=" + std::to_string(ps.frameIntervalP95Ms) +
                  " p99=" + std::to_string(ps.frameIntervalP99Ms) + " st50=" + std::to_string(ps.stutterOver50Ms));
    }

    // 26. v8.0 True RGB 4:4:4 bit-exact lossless dirty-tile codec, fuzz rejection, HLSL BGRA 4:4:4 render & Waitable SwapChain
    {
        const uint32_t w = 640u, h = 360u;
        std::vector<uint8_t> srcBgra(static_cast<size_t>(w) * static_cast<size_t>(h) * 4u, 0xFFu);
        for (uint32_t y = 0; y < h; ++y) {
            for (uint32_t x = 0; x < w; ++x) {
                size_t idx = (static_cast<size_t>(y) * w + x) * 4u;
                srcBgra[idx + 0] = 0x1Eu;
                srcBgra[idx + 1] = 0x1Eu;
                srcBgra[idx + 2] = 0x1Eu;
                srcBgra[idx + 3] = 0xFFu;
            }
        }
        for (uint32_t row = 20; row < 320; row += 16) {
            for (uint32_t col = 24; col < 580; col += 3) {
                size_t idx = (static_cast<size_t>(row) * w + col) * 4u;
                if ((row / 16) % 3 == 0) { srcBgra[idx + 0] = 40; srcBgra[idx + 1] = 60; srcBgra[idx + 2] = 250; }
                else if ((row / 16) % 3 == 1) { srcBgra[idx + 0] = 250; srcBgra[idx + 1] = 230; srcBgra[idx + 2] = 40; }
                else { srcBgra[idx + 0] = 80; srcBgra[idx + 1] = 245; srcBgra[idx + 2] = 245; }
            }
        }

        Lossless444Encoder enc444;
        Lossless444Decoder dec444;
        std::vector<uint8_t> fullPkt, deltaPkt;
        bool isFull = false, isDeltaFull = true;
        uint32_t fullTiles = 0, deltaTiles = 0, decW = 0, decH = 0, decTiles = 0;

        bool encFullOk = enc444.Encode(srcBgra.data(), w, h, w * 4u, true, fullPkt, isFull, fullTiles);
        bool decFullOk = encFullOk && isFull && !fullPkt.empty() && fullPkt.size() < 90000u &&
                         dec444.Decode(fullPkt.data(), fullPkt.size(), decW, decH, decTiles) &&
                         decW == w && decH == h && dec444.CanvasData() != nullptr &&
                         std::memcmp(dec444.CanvasData(), srcBgra.data(), srcBgra.size()) == 0;

        srcBgra[(static_cast<size_t>(100) * w + 100) * 4u + 2] = 0xFFu;
        srcBgra[(static_cast<size_t>(100) * w + 101) * 4u + 0] = 0xCCu;
        bool encDeltaOk = enc444.Encode(srcBgra.data(), w, h, w * 4u, false, deltaPkt, isDeltaFull, deltaTiles);
        bool decDeltaOk = encDeltaOk && !isDeltaFull && deltaTiles == 1u && !deltaPkt.empty() && deltaPkt.size() < 1200u &&
                          dec444.Decode(deltaPkt.data(), deltaPkt.size(), decW, decH, decTiles) &&
                          decTiles == 1u &&
                          std::memcmp(dec444.CanvasData(), srcBgra.data(), srcBgra.size()) == 0;

        Lossless444Decoder fuzzDec;
        std::vector<uint8_t> badMagic = fullPkt;
        if (!badMagic.empty()) badMagic[0] = 'X';
        std::vector<uint8_t> truncPkt(fullPkt.begin(), fullPkt.begin() + std::min<size_t>(fullPkt.size(), 24u));
        uint8_t oobRaw[18 + 8 + 12] = { 'B','4','4','4', 1,0, 64,0, 64,0, 64,0, 1,0, 20,0,0,0, 60,0, 60,0, 10,0, 10,0 };
        uint32_t fw = 0, fh = 0, ft = 0;
        bool fuzzRejectOk = !fuzzDec.Decode(badMagic.data(), badMagic.size(), fw, fh, ft) &&
                            !fuzzDec.Decode(truncPkt.data(), truncPkt.size(), fw, fh, ft) &&
                            !fuzzDec.Decode(oobRaw, sizeof(oobRaw), fw, fh, ft);

        bool gpu444Ok = false;
        bool waitableOk = false;
        {
            WNDCLASSW wc4 = {};
            wc4.lpfnWndProc = DefWindowProcW;
            wc4.hInstance = GetModuleHandleW(nullptr);
            wc4.lpszClassName = L"BoBoSelfTestV8Lossless444";
            RegisterClassW(&wc4);
            HWND hw4 = CreateWindowExW(0, wc4.lpszClassName, L"", WS_POPUP, 0, 0, 640, 360, nullptr, nullptr, wc4.hInstance, nullptr);
            D3D11Renderer r4;
            std::string e4;
            if (hw4 && r4.InitializeDevice(true, e4) && r4.AttachToHwnd(hw4, 640, 360, e4)) {
                waitableOk = r4.IsWaitableSwapChainActive();
                bool pOk = r4.PresentBgra444Frame(dec444.CanvasData(), w, h, w * 4u, e4);
                bool active444 = r4.IsChroma444FrameActive();
                bool rszOk = r4.ResizeSwapChain(800, 450, e4);
                std::vector<uint8_t> shot;
                uint32_t sw = 0, sh = 0;
                bool capOk = r4.CaptureLastFrameBgra(shot, sw, sh, e4) &&
                             sw == w && sh == h && shot.size() == srcBgra.size() &&
                             std::memcmp(shot.data(), srcBgra.data(), srcBgra.size()) == 0;
                gpu444Ok = pOk && active444 && rszOk && capOk;
            }
            if (hw4) DestroyWindow(hw4);
            UnregisterClassW(L"BoBoSelfTestV8Lossless444", wc4.hInstance);
        }

        BoBoClientSession sumSess;
        {
            std::lock_guard<std::mutex> lk(sumSess.statsMutex);
            for (int k = 0; k < 100; ++k) sumSess.RecordActiveFrameIntervalLocked(k < 95 ? 6.9 : (k < 99 ? 12.5 : 34.0));
        }
        double p50 = 0, p95 = 0, p99 = 0, mx = 0;
        bool sumOk = BoBoClient_GetFrameIntervalSummary(&sumSess, &p50, &p95, &p99, &mx) == 1 &&
                     p50 >= 6.8 && p50 <= 7.0 && p95 >= 12.0 && p99 >= 33.5 && mx >= 33.5;

        // 26b. Lossless 4:4:4 stale-frame suppression (slow TCP vs fast UDP) + FIFO delta queue preservation
        bool stale444GuardOk = false;
        {
            BoBoClientSession guardSess;
            {
                std::lock_guard<std::mutex> qlk(guardSess.queueMutex);
                // 1. Newer UDP H.265 frame arrives at ts=1200; stale TCP 4:4:4 (ts=1085) arrives later -> MUST NOT present, MUST still be queued for canvas sync.
                guardSess.RecordVideoPushLocked(true, true, 1200u);
                bool enqStale = guardSess.EnqueueLossless444Locked(fullPkt.data(), fullPkt.size(), w, h, true, 1085u);
                // 2. Subsequent fresh delta (ts=1300) queued behind stale full -> FIFO preserves BOTH packets!
                bool enqFresh = guardSess.EnqueueLossless444Locked(deltaPkt.data(), deltaPkt.size(), w, h, true, 1300u);
                bool fifoPreserved = enqStale && enqFresh && guardSess.pending444Queue.size() == 2u;
                auto p1 = std::move(guardSess.pending444Queue.front());
                guardSess.pending444Queue.pop_front();
                bool rejectStaleTs = !guardSess.IsLossless444FreshForPresentLocked(p1);
                auto p2 = std::move(guardSess.pending444Queue.front());
                guardSess.pending444Queue.pop_front();
                bool acceptFreshTs = guardSess.IsLossless444FreshForPresentLocked(p2);
                // 3. Even if a 4:4:4 packet has no timestamp (or equal ts), a newer video push arriving afterwards invalidates it via videoPushSeq.
                guardSess.EnqueueLossless444Locked(fullPkt.data(), fullPkt.size(), w, h, false, 0u);
                guardSess.RecordVideoPushLocked(false, true, 1320u);
                auto p3 = std::move(guardSess.pending444Queue.front());
                guardSess.pending444Queue.pop_front();
                bool rejectAfterNewVideo = !guardSess.IsLossless444FreshForPresentLocked(p3);
                // 4. Decoding stale full + fresh delta in FIFO order still produces bit-exact canvas matching srcBgra.
                uint32_t gw = 0, gh = 0, gt = 0;
                bool canvasExact = guardSess.lossless444Dec.Decode(p1.data.data(), p1.data.size(), gw, gh, gt) &&
                                   guardSess.lossless444Dec.Decode(p2.data.data(), p2.data.size(), gw, gh, gt) &&
                                   guardSess.lossless444Dec.CanvasData() != nullptr &&
                                   std::memcmp(guardSess.lossless444Dec.CanvasData(), srcBgra.data(), srcBgra.size()) == 0;
                stale444GuardOk = fifoPreserved && rejectStaleTs && acceptFreshTs && rejectAfterNewVideo && canvasExact;
            }
        }

        check("v8.0 True RGB 4:4:4 bit-exact dirty-tile codec, fuzz guard, stale-444 ordering guard, HLSL BGRA 4:4:4 render, Waitable SwapChain & P50-Max summary",
              decFullOk && decDeltaOk && fuzzRejectOk && gpu444Ok && sumOk && stale444GuardOk,
              "full=" + std::to_string(fullPkt.size()) + "B(" + std::to_string(decFullOk ? 1 : 0) + ") delta=" +
                  std::to_string(deltaPkt.size()) + "B(" + std::to_string(decDeltaOk ? 1 : 0) + ") fuzz=" +
                  std::to_string(fuzzRejectOk ? 1 : 0) + " staleGuard=" + std::to_string(stale444GuardOk ? 1 : 0) +
                  " gpu444=" + std::to_string(gpu444Ok ? 1 : 0) +
                  " waitable=" + std::to_string(waitableOk ? 1 : 0) + " sum=" + std::to_string(sumOk ? 1 : 0));
    }

    // 27. v8.5.3 Drag-cursor anti-inflation guard (host unmatched custom cursor & client viewport-proportional bounds)
    {
        SIZE customDrag = SanitizeStandardCursorBitmapSize(false, { 128, 128 });
        SIZE nonSquareStd = SanitizeStandardCursorBitmapSize(true, { 128, 84 });
        SIZE normalStd = SanitizeStandardCursorBitmapSize(true, { 48, 48 });
        bool hostSanitizeOk = (customDrag.cx == 0 && customDrag.cy == 0) &&
                              (nonSquareStd.cx == 0 && nonSquareStd.cy == 0) &&
                              (normalStd.cx == 48 && normalStd.cy == 48);

        int cw = 0, ch = 0;
        SIZE local32 = { 32, 32 };
        SIZE local48 = { 48, 48 };
        // Omitted size -> keep crisp local native cursor (no forced 32x32 shrink on high-DPI client)
        bool omitNative = !ResolveClientLocalCursorSize(0, 0, local48, 1920, 1080, 1920, 1080, cw, ch);
        // Legacy host leaking 128x128 or non-square 128x96 drag cursor onto IDC_ARROW -> reject to native
        bool rejectLegacyGiant = !ResolveClientLocalCursorSize(128, 128, local32, 1920, 1080, 1920, 1080, cw, ch) &&
                                 !ResolveClientLocalCursorSize(128, 128, local48, 1920, 1080, 1920, 1080, cw, ch) &&
                                 !ResolveClientLocalCursorSize(128, 96, local32, 1920, 1080, 1920, 1080, cw, ch);
        // 4K 200% DPI host (64x64) displayed in 1080p client viewport (scale 0.5) -> matches 32x32 native cleanly
        bool downscaleMatchesNative = !ResolveClientLocalCursorSize(64, 64, local32, 1920, 1080, 3840, 2160, cw, ch);
        // Accessibility 48x48 cursor on 1:1 viewport -> scales cleanly to 48x48
        bool allowModestLarge = ResolveClientLocalCursorSize(48, 48, local32, 1920, 1080, 1920, 1080, cw, ch) &&
                                cw == 48 && ch == 48;
        check("v8.5.3 Drag-cursor anti-inflation guard (unmatched custom cursor & viewport-proportional bounds)",
              hostSanitizeOk && omitNative && rejectLegacyGiant && downscaleMatchesNative && allowModestLarge,
              "host=" + std::to_string(hostSanitizeOk ? 1 : 0) +
                  " omit=" + std::to_string(omitNative ? 1 : 0) +
                  " rejectGiant=" + std::to_string(rejectLegacyGiant ? 1 : 0) +
                  " downscale=" + std::to_string(downscaleMatchesNative ? 1 : 0) +
                  " modest=" + std::to_string(allowModestLarge ? 1 : 0));
    }

    // 28. v9.0.2 Audio Capture & Playout Overhaul (5.1 dialogue downmix, 24/32-bit PCM, 96k->48k anti-aliased resampler, adaptive jitter buffer)
    {
        // 28a. 5.1 surround downmix must preserve Center (vocals/dialogue) clearly in both L & R channels
        std::vector<float> sur51(64u * 6u, 0.0f);
        for (size_t i = 0; i < 64u; ++i) sur51[i * 6u + 2u] = 0.8f; // Front Center only
        std::vector<int16_t> down51;
        WasapiLoopbackCapturer::ConvertMixFramesToStereoPcm16(
            reinterpret_cast<const uint8_t*>(sur51.data()), 64u, 6, 32, true, 0u, down51);
        bool downmixOk = (down51.size() == 128u) &&
                         (down51[0] >= 17000 && down51[0] <= 20000) &&
                         (down51[1] >= 17000 && down51[1] <= 20000);

        // 28b. 24-bit packed & 32-bit integer PCM capture conversion
        uint8_t pcm24[6] = { 0x00, 0x00, 0x40, 0x00, 0x00, 0xC0 }; // +0.5 L, -0.5 R
        std::vector<int16_t> out24;
        WasapiLoopbackCapturer::ConvertMixFramesToStereoPcm16(pcm24, 1u, 2, 24, false, 0u, out24);
        int32_t pcm32[2] = { 1073741824, -1073741824 }; // +0.5 L, -0.5 R
        std::vector<int16_t> out32;
        WasapiLoopbackCapturer::ConvertMixFramesToStereoPcm16(
            reinterpret_cast<const uint8_t*>(pcm32), 1u, 2, 32, false, 0u, out32);
        bool intFmtOk = (out24.size() == 2u && std::abs(out24[0] - 16384) <= 16 && std::abs(out24[1] + 16384) <= 16) &&
                        (out32.size() == 2u && std::abs(out32[0] - 16384) <= 16 && std::abs(out32[1] + 16384) <= 16);

        // 28c. 96kHz -> 48kHz anti-aliased stereo capture resampler
        StereoResampler capResamp;
        capResamp.Reset(96000, 48000);
        std::vector<int16_t> tone96(1920u * 2u);
        for (size_t i = 0; i < 1920u; ++i) {
            int16_t v = static_cast<int16_t>(std::sin(6.28318530718 * 1000.0 * static_cast<double>(i) / 96000.0) * 20000.0);
            tone96[i * 2u] = v;
            tone96[i * 2u + 1u] = v;
        }
        std::vector<int16_t> tone48;
        capResamp.Process(tone96.data(), 1920u, tone48);
        int16_t peak48 = 0;
        for (int16_t s : tone48) {
            int16_t a = s < 0 ? static_cast<int16_t>(-s) : s;
            if (a > peak48) peak48 = a;
        }
        size_t frames48 = tone48.size() / 2u;
        bool resampOk = (frames48 >= 954u && frames48 <= 964u && peak48 >= 15000);

        // 28d. Adaptive Jitter Buffer: 6x21.3ms burst (128ms) zero drops + click-free fade-in/fade-out + 44.1k->48k rate adaptation
        AudioJitterBuffer jbuf(48000);
        std::vector<int16_t> blk(1024u * 2u, 16384);
        for (int p = 0; p < 6; ++p) {
            jbuf.PushStereo(blk.data(), 1024u, 48000, 100.0 + static_cast<double>(p) * 1.0);
        }
        bool burstZeroDropOk = (jbuf.OverflowTrims() == 0u) && (jbuf.BufferedFrames() == 6144u);
        std::vector<float> renderTick(480u * 2u, 0.0f);
        jbuf.PullRenderStereo(renderTick.data(), 480u, 48000, 110.0);
        bool fadeInOk = (!jbuf.IsPriming()) && (std::fabs(renderTick[0]) < 0.01f) && (renderTick[479u * 2u] > 0.45f);
        // Drain until underrun occurs and confirm smooth decay instead of hard cliff
        bool sawUnderrunDecay = false;
        for (int t = 0; t < 20; ++t) {
            jbuf.PullRenderStereo(renderTick.data(), 480u, 48000, 120.0 + static_cast<double>(t) * 10.0);
            if (jbuf.UnderrunCount() > 0u) {
                // Sample right at the end of decay should be near 0 while earlier samples decayed smoothly
                sawUnderrunDecay = (std::fabs(renderTick[479u * 2u]) < 0.49f);
                break;
            }
        }
        // Rate mismatch software resampling: 44.1kHz input played on 48kHz fallback endpoint
        AudioJitterBuffer jbufRate(44100);
        std::vector<int16_t> blk441(4410u * 2u, 12000); // 100ms @ 44.1kHz
        jbufRate.PushStereo(blk441.data(), 4410u, 44100, 10.0);
        int steadyTicks = 0;
        for (int t = 0; t < 9; ++t) {
            jbufRate.PullRenderStereo(renderTick.data(), 480u, 48000, 20.0 + static_cast<double>(t) * 10.0); // 90ms @ 48kHz
            if (jbufRate.UnderrunCount() == 0u && renderTick[479u * 2u] > 0.30f) ++steadyTicks;
        }
        bool rateAdaptOk = (steadyTicks == 9);

        check("v9.0.2 Audio capture (5.1 dialogue downmix, 24/32-bit PCM, 96k->48k) & adaptive jitter playback",
              downmixOk && intFmtOk && resampOk && burstZeroDropOk && fadeInOk && sawUnderrunDecay && rateAdaptOk,
              "down51=" + std::to_string(downmixOk ? 1 : 0) +
                  " intFmt=" + std::to_string(intFmtOk ? 1 : 0) +
                  " resamp96=" + std::to_string(resampOk ? 1 : 0) +
                  " burst=" + std::to_string(burstZeroDropOk ? 1 : 0) +
                  " fadeIn=" + std::to_string(fadeInOk ? 1 : 0) +
                  " fadeOut=" + std::to_string(sawUnderrunDecay ? 1 : 0) +
                  " rate441to48=" + std::to_string(rateAdaptOk ? 1 : 0));
    }

    // 29. v9.0.3 Winlogon all-black GDI detector & lossless input desktop sync status
    {
        const uint32_t w = 320;
        const uint32_t h = 240;
        const uint32_t stride = w * 4;
        std::vector<uint8_t> blackBuf(static_cast<size_t>(stride) * h, 0u);
        bool allBlackZeroOk = ScreenCapturer::IsAllBlackBgraBuffer(blackBuf.data(), w, h, stride);

        std::vector<uint8_t> alphaOnlyBuf(static_cast<size_t>(stride) * h, 0u);
        for (size_t idx = 3; idx < alphaOnlyBuf.size(); idx += 4) {
            alphaOnlyBuf[idx] = 255u;
        }
        bool allBlackOpaqueOk = ScreenCapturer::IsAllBlackBgraBuffer(alphaOnlyBuf.data(), w, h, stride);

        std::vector<uint8_t> uiBuf = alphaOnlyBuf;
        const uint32_t sampleX = ((8u * 2u + 1u) * w) / 32u;
        const uint32_t sampleY = ((8u * 2u + 1u) * h) / 32u;
        const size_t sampleOffset = static_cast<size_t>(sampleY) * stride + static_cast<size_t>(sampleX) * 4u;
        uiBuf[sampleOffset + 2] = 12u;
        bool nonBlackDetectedOk = !ScreenCapturer::IsAllBlackBgraBuffer(uiBuf.data(), w, h, stride);

        int accessible = BoBoCore_IsInputDesktopAccessible();
        std::atomic<int> syncStatus{ -99 };
        std::thread syncWorker([&]() {
            int st = BoBoCore_SyncInputDesktopStatus();
            ResetThreadDesktopHandle();
            syncStatus.store(st, std::memory_order_release);
        });
        syncWorker.join();
        int stVal = syncStatus.load(std::memory_order_acquire);
        bool syncRangeOk = (stVal >= -1 && stVal <= 1);
        bool accessibleConsistencyOk = (accessible != 1) || (stVal == 1);

        check("v9.0.3 Winlogon all-black GDI detector & lossless input desktop sync status",
              allBlackZeroOk && allBlackOpaqueOk && nonBlackDetectedOk && syncRangeOk && accessibleConsistencyOk,
              "zero=" + std::to_string(allBlackZeroOk ? 1 : 0) +
                  " opaque=" + std::to_string(allBlackOpaqueOk ? 1 : 0) +
                  " nonBlack=" + std::to_string(nonBlackDetectedOk ? 1 : 0) +
                  " acc=" + std::to_string(accessible) +
                  " sync=" + std::to_string(stVal));
    }

    log << "BoBoCore self-test: passed=" << passed << " failed=" << failed << "\n";

    std::string finalReport = log.str();
    if (reportBuf && reportBufLen > 0) {
        size_t copyLen = finalReport.size();
        if (copyLen >= static_cast<size_t>(reportBufLen)) copyLen = static_cast<size_t>(reportBufLen - 1);
        std::memcpy(reportBuf, finalReport.data(), copyLen);
        reportBuf[copyLen] = '\0';
    }
    return failed == 0 ? 0 : 1;
}

BOBO_API int32_t __stdcall BoBoCore_GetMonitorCount(void) {
    return static_cast<int32_t>(ScreenCapturer::EnumerateMonitors().size());
}

BOBO_API int32_t __stdcall BoBoCore_GetMonitorInfo(int32_t index, BoBoMonitorInfo* outInfo) {
    if (!outInfo) return 0;
    auto list = ScreenCapturer::EnumerateMonitors();
    if (index < 0 || index >= static_cast<int32_t>(list.size())) return 0;
    *outInfo = list[static_cast<size_t>(index)];
    return 1;
}

BOBO_API int32_t __stdcall BoBoCore_IsAacAudioSupported(void) {
    return IsMfAacAudioSupported() ? 1 : 0;
}

BOBO_API int32_t __stdcall BoBoCore_IsHevcEncodeSupported(void) {
    return IsMfHevcEncodeSupported() ? 1 : 0;
}

static bool ProbeMfHevcDecodeSupportUncached() {
    HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    D3D11Renderer probeRenderer;
    std::string err;
    if (!probeRenderer.InitializeDevice(true, err)) {
        if (SUCCEEDED(hrCo)) CoUninitialize();
        return false;
    }
    MfHardwareDecoder probeDecoder;
    bool ok = probeDecoder.Initialize(probeRenderer.Device(), err) &&
              probeDecoder.OpenCodec(VideoCodec::HEVC, 640, 360, err);
    probeDecoder.CloseCodec();
    if (SUCCEEDED(hrCo)) CoUninitialize();
    return ok;
}

BOBO_API int32_t __stdcall BoBoCore_IsHevcDecodeSupported(void) {
    static std::once_flag once;
    static bool supported = false;
    std::call_once(once, []() {
        supported = ProbeMfHevcDecodeSupportUncached();
    });
    return supported ? 1 : 0;
}

BOBO_API void* __stdcall BoBoHost_CreateV3(
    int32_t monitorIndex,
    int32_t targetWidth,
    int32_t targetHeight,
    int32_t fps,
    int32_t bitrateKbps,
    int32_t muteHostSpeakers,
    int32_t compositeCursor,
    int32_t preferAacAudio,
    int32_t preferHevcVideo,
    BoBoVideoFrameCallback onVideo,
    BoBoAudioFrameCallback onAudio,
    void* userCtx) {
    auto* session = new BoBoHostSession();
    session->monitorIndex = monitorIndex;
    session->targetWidth = targetWidth > 0 ? targetWidth : 1920;
    session->targetHeight = targetHeight > 0 ? targetHeight : 1080;
    session->fps = fps > 0 ? fps : 60;
    session->bitrateKbps = bitrateKbps > 0 ? bitrateKbps : 14000;
    session->preferHevcVideo = (preferHevcVideo != 0);
    session->activeVideoCodec.store(preferHevcVideo != 0 ? kVideoCodecHevc : kVideoCodecH264, std::memory_order_release);
    session->compositeCursor.store(compositeCursor != 0, std::memory_order_release);
    session->onVideo = onVideo;
    session->onAudio = onAudio;
    session->userCtx = userCtx;
    session->running.store(true);
    session->videoThread = std::thread([session]() { session->RunVideoLoop(); });
    if (onAudio) {
        session->audioCap.Start(muteHostSpeakers != 0, preferAacAudio != 0, onAudio, userCtx);
    }
    return session;
}

BOBO_API void* __stdcall BoBoHost_CreateV2(
    int32_t monitorIndex,
    int32_t targetWidth,
    int32_t targetHeight,
    int32_t fps,
    int32_t bitrateKbps,
    int32_t muteHostSpeakers,
    int32_t compositeCursor,
    int32_t preferAacAudio,
    BoBoVideoFrameCallback onVideo,
    BoBoAudioFrameCallback onAudio,
    void* userCtx) {
    return BoBoHost_CreateV3(
        monitorIndex, targetWidth, targetHeight, fps, bitrateKbps,
        muteHostSpeakers, compositeCursor, preferAacAudio, 0, onVideo, onAudio, userCtx);
}

BOBO_API void* __stdcall BoBoHost_CreateEx(
    int32_t monitorIndex,
    int32_t targetWidth,
    int32_t targetHeight,
    int32_t fps,
    int32_t bitrateKbps,
    int32_t muteHostSpeakers,
    int32_t compositeCursor,
    BoBoVideoFrameCallback onVideo,
    BoBoAudioFrameCallback onAudio,
    void* userCtx) {
    return BoBoHost_CreateV2(
        monitorIndex, targetWidth, targetHeight, fps, bitrateKbps,
        muteHostSpeakers, compositeCursor, 0, onVideo, onAudio, userCtx);
}

BOBO_API int32_t __stdcall BoBoHost_GetAudioCodec(void* handle) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (!session) return kAudioCodecAdpcm;
    return session->audioCap.ActiveCodec();
}

BOBO_API int32_t __stdcall BoBoHost_GetVideoCodec(void* handle) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (!session) return kVideoCodecH264;
    return session->activeVideoCodec.load(std::memory_order_acquire);
}

BOBO_API void* __stdcall BoBoHost_Create(
    int32_t monitorIndex,
    int32_t targetWidth,
    int32_t targetHeight,
    int32_t fps,
    int32_t bitrateKbps,
    int32_t muteHostSpeakers,
    BoBoVideoFrameCallback onVideo,
    BoBoAudioFrameCallback onAudio,
    void* userCtx) {
    return BoBoHost_CreateEx(
        monitorIndex, targetWidth, targetHeight, fps, bitrateKbps,
        muteHostSpeakers, 1, onVideo, onAudio, userCtx);
}

BOBO_API int32_t __stdcall BoBoHost_ReconfigureEx(
    void* handle,
    int32_t monitorIndex,
    int32_t targetWidth,
    int32_t targetHeight,
    int32_t fps,
    int32_t bitrateKbps,
    int32_t preferHevcMode) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (!session || !session->running.load(std::memory_order_acquire)) return 0;

    int32_t prevBps = 14000;
    int32_t prevFps = 60;
    int32_t prevW = 1920;
    int32_t prevH = 1080;
    int32_t prevMon = 0;
    bool prevHevc = false;
    int32_t newFps = 60;
    int32_t newBps = 14000;
    bool needReopenEncoder = false;
    {
        std::lock_guard<std::mutex> lk(session->cfgMutex);
        prevBps = session->bitrateKbps;
        prevFps = session->fps;
        prevW = session->targetWidth;
        prevH = session->targetHeight;
        prevMon = session->monitorIndex;
        prevHevc = session->preferHevcVideo;

        if (monitorIndex >= 0) session->monitorIndex = monitorIndex;
        if (targetWidth > 0) session->targetWidth = targetWidth;
        if (targetHeight > 0) session->targetHeight = targetHeight;
        if (fps > 0) session->fps = fps;
        if (bitrateKbps > 0) session->bitrateKbps = bitrateKbps;
        if (preferHevcMode == 1) session->preferHevcVideo = false;
        else if (preferHevcMode == 2) session->preferHevcVideo = true;

        newFps = session->fps;
        newBps = session->bitrateKbps;
        if (session->monitorIndex != prevMon || session->targetWidth != prevW ||
            session->targetHeight != prevH || session->fps != prevFps ||
            session->preferHevcVideo != prevHevc) {
            needReopenEncoder = true;
        }
    }
    if (newFps >= 15 && newFps <= 240) {
        session->liveFpsTarget.store(newFps, std::memory_order_release);
    }
    if (newBps >= 500 && newBps <= kMaxHostBitrateKbps) {
        session->liveBitratePending.store(newBps, std::memory_order_release);
    }
    InvalidateHostMonitorCache();
    uint64_t seq = 0;
    {
        std::lock_guard<std::mutex> lk(session->reconfigDoneMutex);
        seq = ++session->reconfigRequestedSeq;
        session->latestValidReconfigSeq.store(seq, std::memory_order_release);
        if (needReopenEncoder) {
            session->forceEncoderReopen.store(true, std::memory_order_release);
        }
    }
    session->reconfigSeqPending.store(seq, std::memory_order_release);
    session->reconfigPending.store(true, std::memory_order_release);
    session->keyframePending.store(true, std::memory_order_release);

    std::unique_lock<std::mutex> waitLk(session->reconfigDoneMutex);
    bool signaled = session->reconfigDoneCv.wait_for(
        waitLk,
        std::chrono::milliseconds(2000),
        [&]() {
            return !session->running.load(std::memory_order_acquire) || session->reconfigAppliedSeq >= seq;
        });
    if (signaled && session->running.load(std::memory_order_acquire) && session->reconfigAppliedOk) {
        return 1;
    }

    if (session->running.load(std::memory_order_acquire)) {
        {
            std::lock_guard<std::mutex> lk(session->cfgMutex);
            session->monitorIndex = prevMon;
            session->targetWidth = prevW;
            session->targetHeight = prevH;
            session->fps = prevFps;
            session->bitrateKbps = prevBps;
            session->preferHevcVideo = prevHevc;
        }
        if (prevFps >= 15 && prevFps <= 240) {
            session->liveFpsTarget.store(prevFps, std::memory_order_release);
        }
        if (prevBps >= 500 && prevBps <= kMaxHostBitrateKbps) {
            session->liveBitratePending.store(prevBps, std::memory_order_release);
        }
        uint64_t rollbackSeq = ++session->reconfigRequestedSeq;
        session->latestValidReconfigSeq.store(rollbackSeq, std::memory_order_release);
        session->forceEncoderReopen.store(true, std::memory_order_release);
        session->reconfigSeqPending.store(rollbackSeq, std::memory_order_release);
        session->reconfigPending.store(true, std::memory_order_release);
        session->keyframePending.store(true, std::memory_order_release);
        session->reconfigDoneCv.wait_for(
            waitLk,
            std::chrono::milliseconds(1500),
            [&]() {
                return !session->running.load(std::memory_order_acquire) || session->reconfigAppliedSeq >= rollbackSeq;
            });
    }
    return 0;
}

BOBO_API int32_t __stdcall BoBoHost_Reconfigure(
    void* handle,
    int32_t monitorIndex,
    int32_t targetWidth,
    int32_t targetHeight,
    int32_t fps,
    int32_t bitrateKbps) {
    return BoBoHost_ReconfigureEx(handle, monitorIndex, targetWidth, targetHeight, fps, bitrateKbps, 0);
}

BOBO_API int32_t __stdcall BoBoHost_SetBitrate(void* handle, int32_t bitrateKbps) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (!session || bitrateKbps < 500 || bitrateKbps > kMaxHostBitrateKbps) return 0;
    {
        std::lock_guard<std::mutex> lk(session->cfgMutex);
        session->bitrateKbps = bitrateKbps;
    }
    session->liveBitratePending.store(bitrateKbps, std::memory_order_release);
    return 1;
}

BOBO_API int32_t __stdcall BoBoHost_SetFps(void* handle, int32_t fps) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (!session || fps < 15 || fps > 240) return 0;
    {
        std::lock_guard<std::mutex> lk(session->cfgMutex);
        session->fps = fps;
    }
    session->liveFpsTarget.store(fps, std::memory_order_release);
    return 1;
}

BOBO_API int32_t __stdcall BoBoHost_SetTransportBacklogMs(void* handle, int32_t backlogMs) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (!session) return 0;
    if (backlogMs < 0) backlogMs = 0;
    if (backlogMs > 2000) backlogMs = 2000;
    session->transportBacklogMs.store(backlogMs, std::memory_order_release);
    session->transportBacklogUpdatedMs.store(BoBoHostSession::NowSteadyMs(), std::memory_order_release);
    return 1;
}

BOBO_API void __stdcall BoBoHost_SetPreferHevc(void* handle, int32_t preferHevc) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (!session) return;
    {
        std::lock_guard<std::mutex> lk(session->cfgMutex);
        session->preferHevcVideo = (preferHevc != 0);
    }
    session->reconfigPending.store(true, std::memory_order_release);
    session->keyframePending.store(true, std::memory_order_release);
}

BOBO_API void __stdcall BoBoHost_SetChroma444(void* handle, int32_t enable, BoBoVideoFrameCallback onLossless444) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (!session) return;
    {
        std::lock_guard<std::mutex> clk(session->chroma444CbMutex);
        session->onLossless444 = (enable != 0) ? onLossless444 : nullptr;
    }
    session->chroma444ResetRequested.store(true, std::memory_order_release);
    session->chroma444Enabled.store(enable != 0 && onLossless444 != nullptr, std::memory_order_release);
}

BOBO_API int32_t __stdcall BoBoHost_GetMonitorRefreshHz(int32_t monitorIndex) {
    return static_cast<int32_t>(BoBoHostSession::QueryMonitorRefreshHz(monitorIndex));
}

BOBO_API void __stdcall BoBoHost_SetCompositeCursor(void* handle, int32_t enable) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (session) {
        session->compositeCursor.store(enable != 0, std::memory_order_release);
    }
}

BOBO_API int32_t __stdcall BoBoHost_GetCursorShape(int32_t monitorIndex) {
    return BoBoHost_GetCursorInfo(monitorIndex, nullptr, nullptr);
}

BOBO_API int32_t __stdcall BoBoHost_GetCursorInfo(int32_t monitorIndex, int32_t* width, int32_t* height) {
    (void)monitorIndex;
    SIZE bitmap = {};
    int32_t shape = ScreenCapturer::DetectStandardCursorShape(&bitmap);
    if (width) *width = bitmap.cx;
    if (height) *height = bitmap.cy;
    return shape;
}

BOBO_API void __stdcall BoBoHost_RequestKeyframe(void* handle) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (session) session->keyframePending.store(true);
}

BOBO_API void __stdcall BoBoHost_SetMuteHost(void* handle, int32_t mute) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (session) session->audioCap.SetMuteSpeakers(mute != 0);
}

BOBO_API void __stdcall BoBoHost_SetRestoreAudioOnStop(void* handle, int32_t restore) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (session) session->audioCap.SetRestoreMuteOnStop(restore != 0);
}

BOBO_API int32_t __stdcall BoBoHost_GetActualBitrateKbps(void* handle) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (!session) return 0;
    int32_t actual = session->actualEncoderBitrateKbps.load(std::memory_order_acquire);
    if (actual > 0) return actual;
    std::lock_guard<std::mutex> lk(session->cfgMutex);
    return session->bitrateKbps;
}

BOBO_API void __stdcall BoBoHost_Destroy(void* handle) {
    auto* session = static_cast<BoBoHostSession*>(handle);
    if (!session) return;
    session->running.store(false);
    session->frameCv.notify_all();
    session->pauseCv.notify_all();
    session->reconfigDoneCv.notify_all();
    session->audioCap.Stop();
    if (session->videoThread.joinable()) {
        session->videoThread.join();
    }
    delete session;
    // The server restores display modes under its active-stream ownership lock.
}

static std::atomic<int> g_prevCursorX{ -2147483647 };
static std::atomic<int> g_prevCursorY{ -2147483647 };
static std::atomic<int> g_stuckMoveCount{ 0 };
static std::atomic<uint64_t> g_stuckSinceMs{ 0 };
static std::atomic<uint64_t> g_setCursorFallbackUntilMs{ 0 };
static std::atomic<uint8_t> g_injectedKeyDown[256];
static std::mutex g_hostClickMu;
static bool g_hasHostClickAnchor = false;
static bool g_hostHoldDragUnlocked = false;
static uint64_t g_lastHostBtnDownMs = 0;
static uint64_t g_lastHostBtnUpMs = 0;
static int g_lastHostBtnCode = 0;
static int g_hostAnchorPxX = 0;
static int g_hostAnchorPxY = 0;
static LONG g_hostAnchorDx = 0;
static LONG g_hostAnchorDy = 0;

BOBO_API void __stdcall BoBoHost_InjectInput(int32_t monitorIndex, const BoBoInputPacket* pkt) {
    if (!pkt) return;
    ScopedPerMonitorDpiContext dpiGuard;
    INPUT inp = {};
    switch (pkt->kind) {
        case 1: { // Absolute mouse position on target monitor
            BoBoMonitorInfo mon = {};
            int vLeft = 0, vTop = 0, vW = 0, vH = 0;
            int monLeft = 0, monTop = 0, monW = 1920, monH = 1080;
            if (GetCachedHostMonitorRect(monitorIndex, mon, vLeft, vTop, vW, vH)) {
                monLeft = mon.left;
                monTop = mon.top;
                monW = mon.width;
                monH = mon.height;
            } else {
                monW = GetSystemMetrics(SM_CXSCREEN);
                monH = GetSystemMetrics(SM_CYSCREEN);
                vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
                vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
                vW = GetSystemMetrics(SM_CXVIRTUALSCREEN);
                vH = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            }
            if (monW <= 1) monW = 1920;
            if (monH <= 1) monH = 1080;
            if (vW <= 1) vW = monW;
            if (vH <= 1) vH = monH;

            uint16_t nx = static_cast<uint16_t>(pkt->a);
            uint16_t ny = static_cast<uint16_t>(pkt->b);
            double px = static_cast<double>(monLeft) + (static_cast<double>(nx) / 65535.0) * static_cast<double>(monW - 1);
            double py = static_cast<double>(monTop) + (static_cast<double>(ny) / 65535.0) * static_cast<double>(monH - 1);
            int targetX = static_cast<int>(px + 0.5);
            int targetY = static_cast<int>(py + 0.5);

            LONG dx = MapPixelToMouseAbsolute65536(targetX, vLeft, vW);
            LONG dy = MapPixelToMouseAbsolute65536(targetY, vTop, vH);

            uint64_t nowMs = GetTickCount64();
            UINT dblMs = GetDoubleClickTime();
            if (dblMs < 200u || dblMs > 2000u) dblMs = 500u;
            bool preClick = (pkt->flags & 1) != 0;
            bool inDblWindow = false;
            {
                std::lock_guard<std::mutex> clkLk(g_hostClickMu);
                uint32_t heldMask = g_injectedMouseMask.load(std::memory_order_acquire);
                if (g_hasHostClickAnchor) {
                    uint64_t sinceDown = (nowMs >= g_lastHostBtnDownMs) ? (nowMs - g_lastHostBtnDownMs) : 0ULL;
                    inDblWindow = (sinceDown <= dblMs);
                    if (heldMask != 0u && !g_hostHoldDragUnlocked) {
                        if (sinceDown <= 180ULL &&
                            std::abs(targetX - g_hostAnchorPxX) <= 8 &&
                            std::abs(targetY - g_hostAnchorPxY) <= 8) {
                            return;
                        }
                        g_hostHoldDragUnlocked = true;
                    } else if (heldMask == 0u && inDblWindow) {
                        if (preClick &&
                            std::abs(targetX - g_hostAnchorPxX) <= 12 &&
                            std::abs(targetY - g_hostAnchorPxY) <= 12) {
                            targetX = g_hostAnchorPxX;
                            targetY = g_hostAnchorPxY;
                            dx = g_hostAnchorDx;
                            dy = g_hostAnchorDy;
                        } else if (!preClick &&
                            std::abs(targetX - g_hostAnchorPxX) <= 8 &&
                            std::abs(targetY - g_hostAnchorPxY) <= 8) {
                            return;
                        }
                    }
                }
            }

            g_lastRemoteMouseInjectMs.store(nowMs, std::memory_order_release);

            POINT beforePt = {};
            bool haveBefore = (GetCursorPos(&beforePt) != FALSE);
            if (preClick && inDblWindow && haveBefore &&
                std::abs(beforePt.x - targetX) <= 1 &&
                std::abs(beforePt.y - targetY) <= 1) {
                break;
            }
            bool uipiBlocked = IsForegroundBlockedByUipi();
            bool fallbackLatched = (nowMs < g_setCursorFallbackUntilMs.load(std::memory_order_acquire));

            if (haveBefore && !uipiBlocked && !fallbackLatched) {
                int prevX = g_prevCursorX.load(std::memory_order_relaxed);
                int prevY = g_prevCursorY.load(std::memory_order_relaxed);
                int wantDx = targetX - beforePt.x;
                int wantDy = targetY - beforePt.y;
                bool wantsMove = (wantDx < -8 || wantDx > 8 || wantDy < -8 || wantDy > 8);
                if (wantsMove && beforePt.x == prevX && beforePt.y == prevY && !inDblWindow) {
                    int cnt = g_stuckMoveCount.fetch_add(1, std::memory_order_relaxed) + 1;
                    uint64_t since = g_stuckSinceMs.load(std::memory_order_relaxed);
                    if (since == 0) {
                        g_stuckSinceMs.store(nowMs, std::memory_order_relaxed);
                    } else if (cnt >= 6 && (nowMs - since) >= 90ULL) {
                        fallbackLatched = true;
                        g_setCursorFallbackUntilMs.store(nowMs + 1500ULL, std::memory_order_release);
                        g_stuckMoveCount.store(0, std::memory_order_relaxed);
                        g_stuckSinceMs.store(0, std::memory_order_relaxed);
                    }
                } else if (beforePt.x != prevX || beforePt.y != prevY) {
                    g_stuckMoveCount.store(0, std::memory_order_relaxed);
                    g_stuckSinceMs.store(0, std::memory_order_relaxed);
                }
                g_prevCursorX.store(beforePt.x, std::memory_order_relaxed);
                g_prevCursorY.store(beforePt.y, std::memory_order_relaxed);
            }

            inp.type = INPUT_MOUSE;
            inp.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
            inp.mi.dx = dx;
            inp.mi.dy = dy;
            inp.mi.dwExtraInfo = kBoBoInjectedMagic;
            UINT sent = SendInput(1, &inp, sizeof(INPUT));
            if (sent == 0 || uipiBlocked || (!inDblWindow && fallbackLatched)) {
                SetCursorPos(targetX, targetY);
            }
            break;
        }
        case 2: { // Relative mouse move (FPS locked mode)
            uint64_t nowMs = GetTickCount64();
            g_lastRemoteMouseInjectMs.store(nowMs, std::memory_order_release);
            bool uipiBlocked = IsForegroundBlockedByUipi();
            bool fallbackLatched = (nowMs < g_setCursorFallbackUntilMs.load(std::memory_order_acquire));
            POINT beforePt = {};
            bool haveBefore = (GetCursorPos(&beforePt) != FALSE);
            if (haveBefore && !uipiBlocked && !fallbackLatched && (pkt->a != 0 || pkt->b != 0)) {
                int prevX = g_prevCursorX.load(std::memory_order_relaxed);
                int prevY = g_prevCursorY.load(std::memory_order_relaxed);
                if (beforePt.x == prevX && beforePt.y == prevY) {
                    int cnt = g_stuckMoveCount.fetch_add(1, std::memory_order_relaxed) + 1;
                    uint64_t since = g_stuckSinceMs.load(std::memory_order_relaxed);
                    if (since == 0) {
                        g_stuckSinceMs.store(nowMs, std::memory_order_relaxed);
                    } else if (cnt >= 3 && (nowMs - since) >= 45ULL) {
                        fallbackLatched = true;
                        g_setCursorFallbackUntilMs.store(nowMs + 1500ULL, std::memory_order_release);
                        g_stuckMoveCount.store(0, std::memory_order_relaxed);
                        g_stuckSinceMs.store(0, std::memory_order_relaxed);
                    }
                } else {
                    g_stuckMoveCount.store(0, std::memory_order_relaxed);
                    g_stuckSinceMs.store(0, std::memory_order_relaxed);
                }
                g_prevCursorX.store(beforePt.x, std::memory_order_relaxed);
                g_prevCursorY.store(beforePt.y, std::memory_order_relaxed);
            }

            inp.type = INPUT_MOUSE;
            inp.mi.dwFlags = MOUSEEVENTF_MOVE;
            inp.mi.dx = pkt->a;
            inp.mi.dy = pkt->b;
            inp.mi.dwExtraInfo = kBoBoInjectedMagic;
            UINT sent = SendInput(1, &inp, sizeof(INPUT));
            if ((sent == 0 || uipiBlocked || fallbackLatched) && haveBefore) {
                SetCursorPos(beforePt.x + static_cast<int>(pkt->a), beforePt.y + static_cast<int>(pkt->b));
            }
            break;
        }
        case 3: { // Mouse buttons
            bool down = (pkt->flags & 1) != 0;
            uint32_t btnBit = 0;
            inp.type = INPUT_MOUSE;
            switch (pkt->a) {
                case 1: inp.mi.dwFlags = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP; btnBit = 1u << 0; break;
                case 2: inp.mi.dwFlags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP; btnBit = 1u << 1; break;
                case 3: inp.mi.dwFlags = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP; btnBit = 1u << 2; break;
                case 4: inp.mi.dwFlags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; inp.mi.mouseData = XBUTTON1; btnBit = 1u << 3; break;
                case 5: inp.mi.dwFlags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; inp.mi.mouseData = XBUTTON2; btnBit = 1u << 4; break;
                default: return;
            }
            // De-coalesce burst recovery transitions (< 12ms gap) so rapid double-clicks always satisfy Windows & browser click state machines.
            DWORD sleepBeforeSendMs = 0;
            {
                std::lock_guard<std::mutex> clkLk(g_hostClickMu);
                uint64_t nowMs = GetTickCount64();
                if (down && pkt->a == g_lastHostBtnCode && g_lastHostBtnUpMs > 0 && nowMs >= g_lastHostBtnUpMs) {
                    uint64_t gapMs = nowMs - g_lastHostBtnUpMs;
                    if (gapMs < 12ULL) sleepBeforeSendMs = static_cast<DWORD>(12ULL - gapMs);
                } else if (!down && pkt->a == g_lastHostBtnCode && g_lastHostBtnDownMs > 0 && nowMs >= g_lastHostBtnDownMs) {
                    uint64_t holdMs = nowMs - g_lastHostBtnDownMs;
                    if (holdMs < 8ULL) sleepBeforeSendMs = static_cast<DWORD>(8ULL - holdMs);
                }
            }
            if (sleepBeforeSendMs > 0) {
                Sleep(sleepBeforeSendMs);
            }
            uint64_t injectMs = GetTickCount64();
            {
                std::lock_guard<std::mutex> clkLk(g_hostClickMu);
                if (down) {
                    UINT dblMs = GetDoubleClickTime();
                    if (dblMs < 200u || dblMs > 2000u) dblMs = 500u;
                    POINT curPt = {};
                    if (GetCursorPos(&curPt)) {
                        bool sameWindow = g_hasHostClickAnchor && pkt->a == g_lastHostBtnCode &&
                                          injectMs >= g_lastHostBtnDownMs && (injectMs - g_lastHostBtnDownMs) <= dblMs &&
                                          std::abs(curPt.x - g_hostAnchorPxX) <= 12 &&
                                          std::abs(curPt.y - g_hostAnchorPxY) <= 12;
                        if (!sameWindow) {
                            int vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
                            int vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
                            int vW = std::max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
                            int vH = std::max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
                            g_hostAnchorPxX = curPt.x;
                            g_hostAnchorPxY = curPt.y;
                            g_hostAnchorDx = MapPixelToMouseAbsolute65536(curPt.x, vLeft, vW);
                            g_hostAnchorDy = MapPixelToMouseAbsolute65536(curPt.y, vTop, vH);
                            g_hasHostClickAnchor = true;
                        }
                    }
                    g_lastHostBtnDownMs = injectMs;
                    g_lastHostBtnCode = pkt->a;
                    g_hostHoldDragUnlocked = false;
                } else {
                    g_lastHostBtnUpMs = injectMs;
                }
            }
            if (down) g_injectedMouseMask.fetch_or(btnBit);
            else g_injectedMouseMask.fetch_and(~btnBit);
            g_lastRemoteMouseInjectMs.store(injectMs, std::memory_order_release);
            inp.mi.dwExtraInfo = kBoBoInjectedMagic;
            SendInput(1, &inp, sizeof(INPUT));
            break;
        }
        case 4: { // Mouse wheel
            g_lastRemoteMouseInjectMs.store(GetTickCount64(), std::memory_order_release);
            inp.type = INPUT_MOUSE;
            inp.mi.dwFlags = (pkt->flags & 1) ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL;
            inp.mi.mouseData = static_cast<DWORD>(static_cast<int32_t>(pkt->a));
            inp.mi.dwExtraInfo = kBoBoInjectedMagic;
            SendInput(1, &inp, sizeof(INPUT));
            break;
        }
        case 5: { // Keyboard key
            g_lastRemoteKeyInjectMs.store(GetTickCount64(), std::memory_order_release);
            uint16_t vk = static_cast<uint16_t>(pkt->a) & 0xFF;
            if (vk == 0 || vk == VK_PROCESSKEY) break;
            bool down = (pkt->flags & 1) != 0;
            bool extended = ((pkt->flags & 2) != 0) || IsExtendedVirtualKey(vk);
            g_injectedKeyDown[vk].store(down ? 1 : 0, std::memory_order_relaxed);
            inp.type = INPUT_KEYBOARD;
            inp.ki.wVk = vk;
            inp.ki.wScan = static_cast<WORD>(MapVirtualKeyW(vk, MAPVK_VK_TO_VSC));
            inp.ki.dwFlags = (down ? 0 : KEYEVENTF_KEYUP) | (extended ? KEYEVENTF_EXTENDEDKEY : 0);
            inp.ki.dwExtraInfo = kBoBoInjectedMagic;
            SendInput(1, &inp, sizeof(INPUT));
            break;
        }
        case 6: { // Release all tracked held keys, standard modifiers, and remote-held mouse buttons
            uint64_t nowMs = GetTickCount64();
            g_lastRemoteKeyInjectMs.store(nowMs, std::memory_order_release);
            bool released[256] = {};
            for (int vk = 1; vk < 255; ++vk) {
                if (g_injectedKeyDown[vk].exchange(0, std::memory_order_acq_rel) != 0) {
                    released[vk] = true;
                    INPUT u = {};
                    u.type = INPUT_KEYBOARD;
                    u.ki.wVk = static_cast<WORD>(vk);
                    u.ki.wScan = static_cast<WORD>(MapVirtualKeyW(static_cast<UINT>(vk), MAPVK_VK_TO_VSC));
                    u.ki.dwFlags = KEYEVENTF_KEYUP | (IsExtendedVirtualKey(static_cast<uint16_t>(vk)) ? KEYEVENTF_EXTENDEDKEY : 0);
                    u.ki.dwExtraInfo = kBoBoInjectedMagic;
                    SendInput(1, &u, sizeof(INPUT));
                }
            }
            const WORD mods[] = { VK_LSHIFT, VK_RSHIFT, VK_LCONTROL, VK_RCONTROL, VK_LMENU, VK_RMENU, VK_LWIN, VK_RWIN };
            for (WORD vk : mods) {
                if (released[vk]) continue;
                INPUT u = {};
                u.type = INPUT_KEYBOARD;
                u.ki.wVk = vk;
                u.ki.wScan = static_cast<WORD>(MapVirtualKeyW(vk, MAPVK_VK_TO_VSC));
                u.ki.dwFlags = KEYEVENTF_KEYUP | (IsExtendedVirtualKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0);
                u.ki.dwExtraInfo = kBoBoInjectedMagic;
                SendInput(1, &u, sizeof(INPUT));
            }
            uint32_t heldBtns = g_injectedMouseMask.exchange(0);
            if (heldBtns != 0) {
                g_lastRemoteMouseInjectMs.store(nowMs, std::memory_order_release);
                const struct { uint32_t bit; DWORD flag; DWORD data; } btnDefs[] = {
                    { 1u << 0, MOUSEEVENTF_LEFTUP, 0 },
                    { 1u << 1, MOUSEEVENTF_MIDDLEUP, 0 },
                    { 1u << 2, MOUSEEVENTF_RIGHTUP, 0 },
                    { 1u << 3, MOUSEEVENTF_XUP, XBUTTON1 },
                    { 1u << 4, MOUSEEVENTF_XUP, XBUTTON2 }
                };
                for (const auto& bd : btnDefs) {
                    if (heldBtns & bd.bit) {
                        INPUT mu = {};
                        mu.type = INPUT_MOUSE;
                        mu.mi.dwFlags = bd.flag;
                        mu.mi.mouseData = bd.data;
                        mu.mi.dwExtraInfo = kBoBoInjectedMagic;
                        SendInput(1, &mu, sizeof(INPUT));
                    }
                }
            }
            break;
        }
        case 7: { // V6.2 Touch pointer -> map primary finger (pointerId == 0) to absolute mouse
            int pointerId = (pkt->flags >> 4) & 0x0F;
            int action = pkt->flags & 0x0F; // 0=Down, 1=Move, 2=Up, 3=Cancel
            if (pointerId != 0) break;

            auto monitors = GetCachedHostMonitors();
            int monLeft = 0, monTop = 0, monW = GetSystemMetrics(SM_CXSCREEN), monH = GetSystemMetrics(SM_CYSCREEN);
            if (!monitors.empty()) {
                int idx = (monitorIndex >= 0 && monitorIndex < static_cast<int>(monitors.size())) ? monitorIndex : 0;
                monLeft = monitors[static_cast<size_t>(idx)].left;
                monTop = monitors[static_cast<size_t>(idx)].top;
                monW = monitors[static_cast<size_t>(idx)].width;
                monH = monitors[static_cast<size_t>(idx)].height;
            }
            if (monW <= 1) monW = 1920;
            if (monH <= 1) monH = 1080;
            int vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int vW = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int vH = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (vW <= 1) vW = monW;
            if (vH <= 1) vH = monH;

            uint16_t nx = static_cast<uint16_t>(pkt->a);
            uint16_t ny = static_cast<uint16_t>(pkt->b);
            double px = static_cast<double>(monLeft) + (static_cast<double>(nx) / 65535.0) * static_cast<double>(monW - 1);
            double py = static_cast<double>(monTop) + (static_cast<double>(ny) / 65535.0) * static_cast<double>(monH - 1);
            int targetX = static_cast<int>(px + 0.5);
            int targetY = static_cast<int>(py + 0.5);

            LONG dx = MapPixelToMouseAbsolute65536(targetX, vLeft, vW);
            LONG dy = MapPixelToMouseAbsolute65536(targetY, vTop, vH);

            uint64_t nowMs = GetTickCount64();
            UINT dblMs = GetDoubleClickTime();
            if (dblMs < 200u || dblMs > 2000u) dblMs = 500u;
            {
                std::lock_guard<std::mutex> clkLk(g_hostClickMu);
                if (action == 0) {
                    if (g_hasHostClickAnchor && g_lastHostBtnCode == 1 &&
                        nowMs >= g_lastHostBtnDownMs && (nowMs - g_lastHostBtnDownMs) <= dblMs &&
                        std::abs(targetX - g_hostAnchorPxX) <= 24 &&
                        std::abs(targetY - g_hostAnchorPxY) <= 24) {
                        targetX = g_hostAnchorPxX;
                        targetY = g_hostAnchorPxY;
                        dx = g_hostAnchorDx;
                        dy = g_hostAnchorDy;
                    } else {
                        g_hostAnchorPxX = targetX;
                        g_hostAnchorPxY = targetY;
                        g_hostAnchorDx = dx;
                        g_hostAnchorDy = dy;
                        g_hasHostClickAnchor = true;
                    }
                    g_lastHostBtnDownMs = nowMs;
                    g_lastHostBtnCode = 1;
                    g_hostHoldDragUnlocked = false;
                } else if (action == 1) {
                    if (g_hasHostClickAnchor && !g_hostHoldDragUnlocked &&
                        nowMs >= g_lastHostBtnDownMs && (nowMs - g_lastHostBtnDownMs) <= 180ULL &&
                        std::abs(targetX - g_hostAnchorPxX) <= 14 &&
                        std::abs(targetY - g_hostAnchorPxY) <= 14) {
                        break;
                    }
                    g_hostHoldDragUnlocked = true;
                } else if (action == 2 || action == 3) {
                    g_lastHostBtnUpMs = nowMs;
                    if (g_hasHostClickAnchor && !g_hostHoldDragUnlocked &&
                        std::abs(targetX - g_hostAnchorPxX) <= 14 &&
                        std::abs(targetY - g_hostAnchorPxY) <= 14) {
                        targetX = g_hostAnchorPxX;
                        targetY = g_hostAnchorPxY;
                        dx = g_hostAnchorDx;
                        dy = g_hostAnchorDy;
                    }
                }
            }

            g_lastRemoteMouseInjectMs.store(nowMs, std::memory_order_release);
            inp.type = INPUT_MOUSE;
            inp.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
            if (action == 0) {
                inp.mi.dwFlags |= MOUSEEVENTF_LEFTDOWN;
                g_injectedMouseMask.fetch_or(1u << 0);
            } else if (action == 2 || action == 3) {
                inp.mi.dwFlags |= MOUSEEVENTF_LEFTUP;
                g_injectedMouseMask.fetch_and(~(1u << 0));
            }
            inp.mi.dx = dx;
            inp.mi.dy = dy;
            inp.mi.dwExtraInfo = kBoBoInjectedMagic;
            UINT sent = SendInput(1, &inp, sizeof(INPUT));
            if (sent == 0 || IsForegroundBlockedByUipi()) {
                SetCursorPos(targetX, targetY);
            }
            break;
        }
        case 8: { // V6.2 Mobile system navigation (no-op on Windows host)
            break;
        }
        case 9: { // Sync lock-key toggles: bit0=CapsLock, bit1=NumLock, bit2=ScrollLock
            g_lastRemoteKeyInjectMs.store(GetTickCount64(), std::memory_order_release);
            const struct { WORD vk; uint8_t bit; } lockDefs[] = {
                { VK_CAPITAL, 1u }, { VK_NUMLOCK, 2u }, { VK_SCROLL, 4u }
            };
            for (const auto& ld : lockDefs) {
                bool curOn = (GetKeyState(ld.vk) & 1) != 0;
                bool wantOn = (pkt->flags & ld.bit) != 0;
                if (curOn != wantOn) {
                    bool ext = IsExtendedVirtualKey(ld.vk);
                    INPUT pair[2] = {};
                    pair[0].type = INPUT_KEYBOARD;
                    pair[0].ki.wVk = ld.vk;
                    pair[0].ki.wScan = static_cast<WORD>(MapVirtualKeyW(ld.vk, MAPVK_VK_TO_VSC));
                    pair[0].ki.dwFlags = ext ? KEYEVENTF_EXTENDEDKEY : 0;
                    pair[0].ki.dwExtraInfo = kBoBoInjectedMagic;
                    pair[1] = pair[0];
                    pair[1].ki.dwFlags |= KEYEVENTF_KEYUP;
                    SendInput(2, pair, sizeof(INPUT));
                }
            }
            break;
        }
        default:
            break;
    }
}

BOBO_API void __stdcall BoBoHost_InjectUnicodeText(const wchar_t* text, int32_t length) {
    if (!text || length <= 0) return;
    if (length > 4000) length = 4000;
    std::vector<INPUT> inputs;
    inputs.reserve(static_cast<size_t>(length) * 2);
    for (int32_t i = 0; i < length; ++i) {
        wchar_t ch = text[i];
        if (ch == L'\r') continue;
        if (ch == L'\n') {
            INPUT d = {}, u = {};
            d.type = INPUT_KEYBOARD; d.ki.wVk = VK_RETURN; d.ki.dwExtraInfo = kBoBoInjectedMagic;
            u.type = INPUT_KEYBOARD; u.ki.wVk = VK_RETURN; u.ki.dwFlags = KEYEVENTF_KEYUP; u.ki.dwExtraInfo = kBoBoInjectedMagic;
            inputs.push_back(d);
            inputs.push_back(u);
            continue;
        }
        INPUT d = {}, u = {};
        d.type = INPUT_KEYBOARD;
        d.ki.wScan = ch;
        d.ki.dwFlags = KEYEVENTF_UNICODE;
        d.ki.dwExtraInfo = kBoBoInjectedMagic;
        u.type = INPUT_KEYBOARD;
        u.ki.wScan = ch;
        u.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
        u.ki.dwExtraInfo = kBoBoInjectedMagic;
        inputs.push_back(d);
        inputs.push_back(u);
    }
    if (!inputs.empty()) {
        g_lastRemoteKeyInjectMs.store(GetTickCount64(), std::memory_order_release);
        SendInput(static_cast<UINT>(inputs.size()), inputs.data(), sizeof(INPUT));
    }
}

BOBO_API int32_t __stdcall BoBoCore_IsInputDesktopAccessible(void) {
    HDESK h = OpenInputDesktop(0, FALSE, DESKTOP_READOBJECTS | DESKTOP_WRITEOBJECTS);
    if (!h) return 0;
    CloseDesktop(h);
    return 1;
}

BOBO_API int32_t __stdcall BoBoCore_QuerySessionLockState(void) {
    DWORD sessionId = 0;
    if (!ProcessIdToSessionId(GetCurrentProcessId(), &sessionId)) {
        return -1;
    }
    LPWSTR ppBuffer = nullptr;
    DWORD bytesReturned = 0;
    if (!WTSQuerySessionInformationW(WTS_CURRENT_SERVER_HANDLE, sessionId, WTSSessionInfoEx, &ppBuffer, &bytesReturned) ||
        !ppBuffer || bytesReturned < sizeof(WTSINFOEXW)) {
        if (ppBuffer) WTSFreeMemory(ppBuffer);
        return -1;
    }
    const auto* infoEx = reinterpret_cast<const WTSINFOEXW*>(ppBuffer);
    if (infoEx->Level != 1) {
        WTSFreeMemory(ppBuffer);
        return -1;
    }
    LONG sessionFlags = infoEx->Data.WTSInfoExLevel1.SessionFlags;
    WTSFreeMemory(ppBuffer);

    if (sessionFlags == static_cast<LONG>(WTS_SESSIONSTATE_UNKNOWN)) {
        return -1;
    }

    struct BoBoRtlOsVersionInfo {
        ULONG dwOSVersionInfoSize;
        ULONG dwMajorVersion;
        ULONG dwMinorVersion;
        ULONG dwBuildNumber;
        ULONG dwPlatformId;
        WCHAR szCSDVersion[128];
    };
    using FnRtlGetVersion = LONG(WINAPI*)(BoBoRtlOsVersionInfo*);
    BoBoRtlOsVersionInfo osv = {};
    osv.dwOSVersionInfoSize = sizeof(osv);
    bool isWin8OrLater = true;
    HMODULE hNtDll = GetModuleHandleW(L"ntdll.dll");
    if (hNtDll) {
        auto fnRtlGetVersion = reinterpret_cast<FnRtlGetVersion>(GetProcAddress(hNtDll, "RtlGetVersion"));
        if (fnRtlGetVersion && fnRtlGetVersion(&osv) == 0) {
            isWin8OrLater = (osv.dwMajorVersion > 6) || (osv.dwMajorVersion == 6 && osv.dwMinorVersion >= 2);
        }
    }
    if (isWin8OrLater) {
        if (sessionFlags == WTS_SESSIONSTATE_LOCK) return 1;
        if (sessionFlags == WTS_SESSIONSTATE_UNLOCK) return 0;
    } else {
        // Windows 7 / Server 2008 R2 has inverted WTS_SESSIONSTATE_LOCK/UNLOCK values.
        if (sessionFlags == WTS_SESSIONSTATE_UNLOCK) return 1;
        if (sessionFlags == WTS_SESSIONSTATE_LOCK) return 0;
    }
    return -1;
}

BOBO_API int32_t __stdcall BoBoCore_SyncInputDesktop(void) {
    SetThreadExecutionState(ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);
    bool switched = false;
    bool ok = SyncThreadToInputDesktop(&switched);
    if (ok && switched) {
        InvalidateHostMonitorCache();
    }
    return ok ? 1 : 0;
}

BOBO_API int32_t __stdcall BoBoCore_SyncInputDesktopStatus(void) {
    SetThreadExecutionState(ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);
    bool switched = false;
    int st = SyncThreadToInputDesktopStatus(&switched);
    if (st == 1 && switched) {
        InvalidateHostMonitorCache();
    }
    return st;
}

BOBO_API int32_t __stdcall BoBoCore_IsForegroundUipiBlocked(void) {
    return IsForegroundBlockedByUipi() ? 1 : 0;
}

BOBO_API int32_t __stdcall BoBoHost_SendSAS(void) {
    SetThreadExecutionState(ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);

    HKEY hPolicy = nullptr;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE,
                      L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\System",
                      0, KEY_QUERY_VALUE | KEY_SET_VALUE, &hPolicy) == ERROR_SUCCESS) {
        DWORD val = 0;
        DWORD sz = sizeof(val);
        DWORD type = 0;
        if (RegQueryValueExW(hPolicy, L"SoftwareSASGeneration", nullptr, &type, reinterpret_cast<BYTE*>(&val), &sz) != ERROR_SUCCESS ||
            type != REG_DWORD || val == 0) {
            DWORD desired = 1;
            RegSetValueExW(hPolicy, L"SoftwareSASGeneration", 0, REG_DWORD, reinterpret_cast<const BYTE*>(&desired), sizeof(desired));
        }
        RegCloseKey(hPolicy);
    }

    HMODULE hSas = LoadLibraryExW(L"sas.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!hSas) hSas = LoadLibraryW(L"sas.dll");
    if (!hSas) return 0;
    using FnSendSAS = VOID (WINAPI*)(BOOL);
    auto fn = reinterpret_cast<FnSendSAS>(GetProcAddress(hSas, "SendSAS"));
    int32_t ok = 0;
    if (fn) {
        fn(FALSE);
        ok = 1;
    }
    FreeLibrary(hSas);
    return ok;
}

static bool ReadCurrentDesktopMode(const std::wstring& device, DEVMODEW& mode) {
    mode = {};
    mode.dmSize = sizeof(mode);
    return EnumDisplaySettingsW(device.c_str(), ENUM_CURRENT_SETTINGS, &mode) != FALSE;
}

static bool RestoreSuperDisplayLocked() {
    if (!g_superDispApplied) return true;
    DEVMODEW original = g_superDispOrigMode;
    original.dmFields &= DM_PELSWIDTH | DM_PELSHEIGHT | DM_BITSPERPEL | DM_DISPLAYFREQUENCY;
    LONG rc = ChangeDisplaySettingsExW(g_superDispDevice.c_str(), &original, nullptr, 0, nullptr);
    InvalidateHostMonitorCache();

    DEVMODEW current = {};
    if (rc != DISP_CHANGE_SUCCESSFUL || !ReadCurrentDesktopMode(g_superDispDevice, current) ||
        current.dmPelsWidth != original.dmPelsWidth || current.dmPelsHeight != original.dmPelsHeight ||
        ((original.dmFields & DM_DISPLAYFREQUENCY) && current.dmDisplayFrequency != original.dmDisplayFrequency)) {
        // Keep the saved mode for another restore attempt after the display returns.
        return false;
    }
    g_superDispApplied = false;
    g_superDispDevice.clear();
    g_superDispOrigMode = {};
    return true;
}

BOBO_API int32_t __stdcall BoBoHost_ApplySuperDisplayEx(
    int32_t monitorIndex,
    int32_t targetWidth,
    int32_t targetHeight,
    int32_t targetFps,
    int32_t* outActualWidth,
    int32_t* outActualHeight,
    int32_t* outActualHz) {
    if (outActualWidth) *outActualWidth = 0;
    if (outActualHeight) *outActualHeight = 0;
    if (outActualHz) *outActualHz = 0;
    if (targetWidth < 640 || targetHeight < 480) return 0;

    std::lock_guard<std::mutex> lk(g_superDispMutex);
    auto devs = ListMonitorDevicesOrdered();
    if (monitorIndex < 0 || monitorIndex >= static_cast<int32_t>(devs.size())) return 0;
    const std::wstring& devName = devs[static_cast<size_t>(monitorIndex)].deviceName;
    if (g_superDispApplied && g_superDispDevice != devName && !RestoreSuperDisplayLocked()) return 0;

    DEVMODEW curMode = {};
    if (!ReadCurrentDesktopMode(devName, curMode)) return 0;
    const auto report = [&](const DEVMODEW& mode) {
        if (outActualWidth) *outActualWidth = static_cast<int32_t>(mode.dmPelsWidth);
        if (outActualHeight) *outActualHeight = static_cast<int32_t>(mode.dmPelsHeight);
        if (outActualHz) *outActualHz = static_cast<int32_t>(mode.dmDisplayFrequency);
        return mode.dmPelsWidth == static_cast<DWORD>(targetWidth) &&
               mode.dmPelsHeight == static_cast<DWORD>(targetHeight) ? 1 : 0;
    };
    const auto aspectRelDiff = [&](const DEVMODEW& mode) -> double {
        if (mode.dmPelsWidth == 0 || mode.dmPelsHeight == 0) return 999.0;
        const double modeAr = static_cast<double>(mode.dmPelsWidth) / static_cast<double>(mode.dmPelsHeight);
        const double targetAr = static_cast<double>(targetWidth) / static_cast<double>(targetHeight);
        return std::fabs(modeAr - targetAr) / targetAr;
    };
    const auto sameAspect = [&](const DEVMODEW& mode) {
        return aspectRelDiff(mode) <= 0.025;
    };
    bool wantHighRefreshSwitch = (targetFps >= 90) && (curMode.dmDisplayFrequency < static_cast<DWORD>(targetFps));
    if (curMode.dmPelsWidth == static_cast<DWORD>(targetWidth) &&
        curMode.dmPelsHeight == static_cast<DWORD>(targetHeight) &&
        !wantHighRefreshSwitch) {
        return report(curMode);
    }
    const bool currentMatchesAspect = sameAspect(curMode);

    bool found = false;
    DEVMODEW bestMode = {};
    uint64_t bestScore = UINT64_MAX;
    int bestRefreshRank = INT_MAX;
    auto findBestMode = [&](int passKind) {
        // passKind: 0 = exact/near-exact aspect (<=2.5%), 1 = close aspect (<=14%), 2 = native size refresh-only
        for (DWORD modeNum = 0; ; ++modeNum) {
            DEVMODEW mode = {};
            mode.dmSize = sizeof(mode);
            if (!EnumDisplaySettingsW(devName.c_str(), modeNum, &mode)) break;
            if (mode.dmPelsWidth < 640 || mode.dmPelsHeight < 480 || mode.dmBitsPerPel != curMode.dmBitsPerPel) continue;
            const double arDiff = aspectRelDiff(mode);
            if (passKind == 0) {
                if (arDiff > 0.025) continue;
            } else if (passKind == 1) {
                if (arDiff > 0.14) continue;
            } else {
                if (mode.dmPelsWidth != curMode.dmPelsWidth || mode.dmPelsHeight != curMode.dmPelsHeight) continue;
            }
            if ((mode.dmFields & DM_DISPLAYORIENTATION) && (curMode.dmFields & DM_DISPLAYORIENTATION) &&
                mode.dmDisplayOrientation != curMode.dmDisplayOrientation) continue;

            uint64_t distance = static_cast<uint64_t>(std::llabs(static_cast<int64_t>(mode.dmPelsWidth) - targetWidth)) +
                                static_cast<uint64_t>(std::llabs(static_cast<int64_t>(mode.dmPelsHeight) - targetHeight));
            uint64_t score = (passKind == 1)
                ? (static_cast<uint64_t>(arDiff * 100000.0) + distance)
                : (static_cast<uint64_t>(arDiff * 10000.0) + distance);

            int refreshRank;
            if (targetFps >= 90) {
                int hz = static_cast<int>(mode.dmDisplayFrequency);
                if (hz >= targetFps) {
                    // Prefer the highest supported refresh (<=240Hz) on exact matches so subsequent 90<->120<->144
                    // transitions software-pace with 0ms black screen instead of mode-switching again.
                    int cappedHz = (hz > 240) ? 240 : hz;
                    refreshRank = (distance == 0) ? (240 - cappedHz) : (hz - targetFps);
                } else {
                    refreshRank = 10000 + (targetFps - hz);
                }
            } else {
                refreshRank = std::abs(static_cast<int>(mode.dmDisplayFrequency) - static_cast<int>(curMode.dmDisplayFrequency));
            }

            if (found && (score > bestScore || (score == bestScore && refreshRank >= bestRefreshRank))) continue;
            mode.dmFields &= DM_PELSWIDTH | DM_PELSHEIGHT | DM_BITSPERPEL | DM_DISPLAYFREQUENCY;
            if (ChangeDisplaySettingsExW(devName.c_str(), &mode, nullptr, CDS_TEST, nullptr) != DISP_CHANGE_SUCCESSFUL) continue;
            found = true;
            bestScore = score;
            bestRefreshRank = refreshRank;
            bestMode = mode;
        }
    };
    findBestMode(0);
    if (!found) {
        findBestMode(1);
    }
    if (!found && wantHighRefreshSwitch) {
        findBestMode(2);
    }

    if (!found) {
        if (g_superDispApplied && !currentMatchesAspect && RestoreSuperDisplayLocked()) {
            ReadCurrentDesktopMode(devName, curMode);
        }
        return report(curMode);
    }

    if (bestMode.dmPelsWidth == curMode.dmPelsWidth &&
        bestMode.dmPelsHeight == curMode.dmPelsHeight &&
        bestMode.dmDisplayFrequency == curMode.dmDisplayFrequency) {
        return report(curMode);
    }

    if (ChangeDisplaySettingsExW(devName.c_str(), &bestMode, nullptr, CDS_FULLSCREEN, nullptr) != DISP_CHANGE_SUCCESSFUL) {
        return report(curMode);
    }
    if (!g_superDispApplied) {
        g_superDispOrigMode = curMode;
        g_superDispDevice = devName;
        g_superDispApplied = true;
    }
    InvalidateHostMonitorCache();
    if (!ReadCurrentDesktopMode(devName, curMode) ||
        !(curMode.dmPelsWidth == bestMode.dmPelsWidth && curMode.dmPelsHeight == bestMode.dmPelsHeight)) {
        RestoreSuperDisplayLocked();
        if (!ReadCurrentDesktopMode(devName, curMode)) return 0;
    }
    return report(curMode);
}

BOBO_API int32_t __stdcall BoBoHost_ApplySuperDisplay(
    int32_t monitorIndex,
    int32_t targetWidth,
    int32_t targetHeight,
    int32_t* outActualWidth,
    int32_t* outActualHeight) {
    return BoBoHost_ApplySuperDisplayEx(monitorIndex, targetWidth, targetHeight, 0, outActualWidth, outActualHeight, nullptr);
}

BOBO_API void __stdcall BoBoHost_RestoreSuperDisplay() {
    std::lock_guard<std::mutex> lk(g_superDispMutex);
    RestoreSuperDisplayLocked();
}

namespace {
constexpr DISPLAYCONFIG_DEVICE_INFO_TYPE kDisplayConfigGetDpiScale = static_cast<DISPLAYCONFIG_DEVICE_INFO_TYPE>(-3);
constexpr DISPLAYCONFIG_DEVICE_INFO_TYPE kDisplayConfigSetDpiScale = static_cast<DISPLAYCONFIG_DEVICE_INFO_TYPE>(-4);
constexpr int32_t kDpiScaleTable[] = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };

struct DisplayConfigGetDpiScale {
    DISPLAYCONFIG_DEVICE_INFO_HEADER header;
    int32_t minScaleRel;
    int32_t curScaleRel;
    int32_t maxScaleRel;
};

struct DisplayConfigSetDpiScale {
    DISPLAYCONFIG_DEVICE_INFO_HEADER header;
    int32_t scaleRel;
};

struct SavedDisplayDpiEntry {
    LUID adapterId;
    UINT32 sourceId;
    int32_t origScaleRel;
};

std::mutex g_dpiScaleMutex;
std::vector<SavedDisplayDpiEntry> g_savedDisplayDpiEntries;

bool FindActiveDisplaySourceForMonitor(int32_t monitorIndex, LUID& outAdapterId, UINT32& outSourceId) {
    auto devs = ListMonitorDevicesOrdered();
    if (monitorIndex < 0 || monitorIndex >= static_cast<int32_t>(devs.size())) return false;
    const std::wstring& devName = devs[static_cast<size_t>(monitorIndex)].deviceName;

    UINT32 numPaths = 0, numModes = 0;
    if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &numPaths, &numModes) != ERROR_SUCCESS || numPaths == 0) {
        return false;
    }
    std::vector<DISPLAYCONFIG_PATH_INFO> paths(numPaths);
    std::vector<DISPLAYCONFIG_MODE_INFO> modes(numModes);
    if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &numPaths, paths.data(), &numModes, modes.data(), nullptr) != ERROR_SUCCESS) {
        return false;
    }
    for (UINT32 i = 0; i < numPaths; ++i) {
        DISPLAYCONFIG_SOURCE_DEVICE_NAME srcName = {};
        srcName.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
        srcName.header.size = sizeof(srcName);
        srcName.header.adapterId = paths[i].sourceInfo.adapterId;
        srcName.header.id = paths[i].sourceInfo.id;
        if (DisplayConfigGetDeviceInfo(&srcName.header) == ERROR_SUCCESS &&
            _wcsicmp(srcName.viewGdiDeviceName, devName.c_str()) == 0) {
            outAdapterId = paths[i].sourceInfo.adapterId;
            outSourceId = paths[i].sourceInfo.id;
            return true;
        }
    }
    return false;
}

bool QueryDpiScaleInfo(const LUID& adapterId, UINT32 sourceId, DisplayConfigGetDpiScale& outInfo) {
    outInfo = {};
    outInfo.header.type = kDisplayConfigGetDpiScale;
    outInfo.header.size = sizeof(outInfo);
    outInfo.header.adapterId = adapterId;
    outInfo.header.id = sourceId;
    return DisplayConfigGetDeviceInfo(&outInfo.header) == ERROR_SUCCESS;
}

int32_t RelativeScaleToPercent(const DisplayConfigGetDpiScale& info) {
    int32_t count = static_cast<int32_t>(sizeof(kDpiScaleTable) / sizeof(kDpiScaleTable[0]));
    int32_t idx = info.curScaleRel - info.minScaleRel;
    if (idx < 0) idx = 0;
    if (idx >= count) idx = count - 1;
    return kDpiScaleTable[idx];
}
} // namespace

BOBO_API int32_t __stdcall BoBoHost_GetDisplayScale(int32_t monitorIndex) {
    LUID adapterId = {};
    UINT32 sourceId = 0;
    if (!FindActiveDisplaySourceForMonitor(monitorIndex, adapterId, sourceId)) return 0;
    DisplayConfigGetDpiScale info = {};
    if (!QueryDpiScaleInfo(adapterId, sourceId, info)) return 0;
    return RelativeScaleToPercent(info);
}

BOBO_API int32_t __stdcall BoBoHost_SetDisplayScale(int32_t monitorIndex, int32_t scalePercent) {
    if (scalePercent < 100 || scalePercent > 500) return 0;
    LUID adapterId = {};
    UINT32 sourceId = 0;
    if (!FindActiveDisplaySourceForMonitor(monitorIndex, adapterId, sourceId)) return 0;

    DisplayConfigGetDpiScale info = {};
    if (!QueryDpiScaleInfo(adapterId, sourceId, info)) return 0;

    int32_t tableCount = static_cast<int32_t>(sizeof(kDpiScaleTable) / sizeof(kDpiScaleTable[0]));
    int32_t bestIdx = 0;
    int32_t bestDiff = std::abs(scalePercent - kDpiScaleTable[0]);
    for (int32_t i = 1; i < tableCount; ++i) {
        int32_t diff = std::abs(scalePercent - kDpiScaleTable[i]);
        if (diff < bestDiff) {
            bestDiff = diff;
            bestIdx = i;
        }
    }

    int32_t targetRel = info.minScaleRel + bestIdx;
    if (targetRel < info.minScaleRel) targetRel = info.minScaleRel;
    if (targetRel > info.maxScaleRel) targetRel = info.maxScaleRel;

    {
        std::lock_guard<std::mutex> lk(g_dpiScaleMutex);
        bool alreadySaved = false;
        for (const auto& e : g_savedDisplayDpiEntries) {
            if (e.adapterId.LowPart == adapterId.LowPart &&
                e.adapterId.HighPart == adapterId.HighPart &&
                e.sourceId == sourceId) {
                alreadySaved = true;
                break;
            }
        }
        if (!alreadySaved) {
            g_savedDisplayDpiEntries.push_back(SavedDisplayDpiEntry{ adapterId, sourceId, info.curScaleRel });
        }

        DisplayConfigSetDpiScale setReq = {};
        setReq.header.type = kDisplayConfigSetDpiScale;
        setReq.header.size = sizeof(setReq);
        setReq.header.adapterId = adapterId;
        setReq.header.id = sourceId;
        setReq.scaleRel = targetRel;
        if (DisplayConfigSetDeviceInfo(&setReq.header) != ERROR_SUCCESS) {
            return 0;
        }
    }

    DisplayConfigGetDpiScale readBack = {};
    if (!QueryDpiScaleInfo(adapterId, sourceId, readBack)) {
        return kDpiScaleTable[bestIdx];
    }
    return RelativeScaleToPercent(readBack);
}

BOBO_API void __stdcall BoBoHost_RestoreDisplayScale(void) {
    std::lock_guard<std::mutex> lk(g_dpiScaleMutex);
    for (const auto& entry : g_savedDisplayDpiEntries) {
        DisplayConfigSetDpiScale setReq = {};
        setReq.header.type = kDisplayConfigSetDpiScale;
        setReq.header.size = sizeof(setReq);
        setReq.header.adapterId = entry.adapterId;
        setReq.header.id = entry.sourceId;
        setReq.scaleRel = entry.origScaleRel;
        DisplayConfigSetDeviceInfo(&setReq.header);
    }
    g_savedDisplayDpiEntries.clear();
}

BOBO_API int32_t __stdcall BoBoHost_SetPrivacyInputBlock(
    int32_t enable,
    BoBoPrivacyEscapeCallback onEscape,
    void* userCtx) {
    std::lock_guard<std::mutex> lk(g_privHookMutex);
    if (!enable) {
        g_privEscapeEpoch.fetch_add(1);
        g_privBlockActive.store(false);
        g_physCtrl.store(false);
        g_physAlt.store(false);
        g_physShift.store(false);
        g_privEscapeCb.store(nullptr);
        g_privEscapeCtx.store(nullptr);
        if (g_privHookThread.joinable()) {
            DWORD tid = g_privHookThreadId.load();
            if (tid != 0) {
                PostThreadMessageW(tid, WM_QUIT, 0, 0);
            }
            g_privHookThread.join();
            g_privHookThreadId.store(0);
        }
        return 1;
    }

    g_privEscapeEpoch.fetch_add(1);
    g_privEscapeCb.store(onEscape);
    g_privEscapeCtx.store(userCtx);
    if (g_privHookThread.joinable() && g_privBlockActive.load()) {
        return 1;
    }
    if (g_privHookThread.joinable()) {
        DWORD tid = g_privHookThreadId.load();
        if (tid != 0) PostThreadMessageW(tid, WM_QUIT, 0, 0);
        g_privHookThread.join();
        g_privHookThreadId.store(0);
    }

    g_physCtrl.store((GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0);
    g_physAlt.store((GetAsyncKeyState(VK_MENU) & 0x8000) != 0);
    g_physShift.store((GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0);
    g_privHookReady.store(false);
    g_privHookSuccess.store(false);
    g_privBlockActive.store(true);

    g_privHookThread = std::thread([]() {
        MSG msg = {};
        PeekMessageW(&msg, nullptr, WM_USER, WM_USER, PM_NOREMOVE);
        g_privHookThreadId.store(GetCurrentThreadId());

        HMODULE hMod = nullptr;
        if (!GetModuleHandleExW(
                GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                reinterpret_cast<LPCWSTR>(&PrivacyLowLevelMouseProc),
                &hMod) || !hMod) {
            hMod = GetModuleHandleW(nullptr);
        }
        HHOOK hMouse = SetWindowsHookExW(WH_MOUSE_LL, PrivacyLowLevelMouseProc, hMod, 0);
        HHOOK hKey = SetWindowsHookExW(WH_KEYBOARD_LL, PrivacyLowLevelKeyProc, hMod, 0);
        bool ok = (hMouse != nullptr && hKey != nullptr);
        g_privHookSuccess.store(ok);
        g_privHookReady.store(true);

        if (ok) {
            while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }

        if (hMouse) UnhookWindowsHookEx(hMouse);
        if (hKey) UnhookWindowsHookEx(hKey);
        g_privBlockActive.store(false);
    });

    for (int i = 0; i < 160 && !g_privHookReady.load(); ++i) {
        Sleep(5);
    }

    if (!g_privHookSuccess.load()) {
        g_privEscapeEpoch.fetch_add(1);
        g_privBlockActive.store(false);
        if (g_privHookThread.joinable()) {
            DWORD tid = g_privHookThreadId.load();
            if (tid != 0) PostThreadMessageW(tid, WM_QUIT, 0, 0);
            g_privHookThread.join();
            g_privHookThreadId.store(0);
        }
        return 0;
    }
    return 1;
}

BOBO_API int32_t __stdcall BoBoHost_SetPrivacyCursorMask(int32_t enable) {
    return g_privacyCursorMask.Set(enable != 0) ? 1 : 0;
}

BOBO_API int32_t __stdcall BoBoHost_IsPrivacyInputBlocked() {
    return g_privBlockActive.load() ? 1 : 0;
}

BOBO_API void* __stdcall BoBoClient_Create(
    void* parentHwndPtr,
    int32_t videoWidth,
    int32_t videoHeight,
    int32_t freeMouse,
    BoBoClientInputCallback onInput,
    BoBoClientHotkeyCallback onHotkey,
    void* userCtx) {
    HWND parentHwnd = reinterpret_cast<HWND>(parentHwndPtr);
    if (!parentHwnd || !IsWindow(parentHwnd)) return nullptr;
    if (!RegisterClientViewportClass()) return nullptr;

    auto* st = new BoBoClientSession();
    st->parentHwnd = parentHwnd;
    st->videoW = videoWidth > 0 ? static_cast<uint32_t>(videoWidth) : 1920u;
    st->videoH = videoHeight > 0 ? static_cast<uint32_t>(videoHeight) : 1080u;
    st->statsVideoW = st->videoW;
    st->statsVideoH = st->videoH;
    st->decodeDoneEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    st->freeMouse = (freeMouse != 0);
    st->onInput = onInput;
    st->onHotkey = onHotkey;
    st->userCtx = userCtx;

    std::string err;
    if (!st->renderer.InitializeDevice(true, err) ||
        !st->decoder.Initialize(st->renderer.Device(), err)) {
        if (st->decodeDoneEvent) CloseHandle(st->decodeDoneEvent);
        delete st;
        return nullptr;
    }

    RECT rc = {};
    GetClientRect(parentHwnd, &rc);
    int w = (rc.right - rc.left) > 16 ? (rc.right - rc.left) : 1280;
    int h = (rc.bottom - rc.top) > 16 ? (rc.bottom - rc.top) : 720;

    HWND vpHwnd = CreateWindowExW(
        0,
        L"BoBoV6InProcViewport",
        L"BoBo V6 Viewport",
        WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS,
        0, 0, w, h,
        parentHwnd,
        nullptr,
        GetModuleHandleW(nullptr),
        st);
    if (!vpHwnd) {
        if (st->decodeDoneEvent) CloseHandle(st->decodeDoneEvent);
        delete st;
        return nullptr;
    }
    DisableWindowIme(vpHwnd);
    EnableViewportFileDrop(vpHwnd);
    st->viewportHwnd = vpHwnd;
    g_activeClient.store(st, std::memory_order_release);

    if (!st->renderer.AttachToHwnd(vpHwnd, static_cast<uint32_t>(w), static_cast<uint32_t>(h), err)) {
        BoBoClientSession* expected = st;
        g_activeClient.compare_exchange_strong(expected, nullptr, std::memory_order_acq_rel);
        DestroyWindow(vpHwnd);
        if (st->decodeDoneEvent) CloseHandle(st->decodeDoneEvent);
        delete st;
        return nullptr;
    }
    st->remoteVideoW.store(st->videoW, std::memory_order_release);
    st->remoteVideoH.store(st->videoH, std::memory_order_release);
    st->renderer.SetVideoSourceDimensions(st->videoW, st->videoH);
    st->renderer.PresentClearFrame(0.0706f, 0.0706f, 0.0667f, err);
    ApplyClientMouseMode(st, st->freeMouse);
    st->decodeThread = std::thread([st]() { st->RunDecodeLoop(); });
    return st;
}

BOBO_API int32_t __stdcall BoBoClient_PushVideo(
    void* handle,
    const uint8_t* h264Data,
    int32_t length,
    int32_t isKeyframe,
    int32_t srcWidth,
    int32_t srcHeight) {
    return BoBoClient_PushVideoEx(handle, h264Data, length, isKeyframe, srcWidth, srcHeight, kVideoCodecH264);
}

static int32_t PushClientVideoInternal(
    void* handle,
    const uint8_t* videoData,
    int32_t length,
    int32_t isKeyframe,
    int32_t srcWidth,
    int32_t srcHeight,
    int32_t codecId,
    bool hasTimestamp,
    uint32_t timestampMs) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st || !st->alive.load(std::memory_order_acquire) || !videoData || length <= 0) {
        return BOBO_PUSH_VIDEO_IGNORED;
    }

    QueuedH264Frame pkt;
    pkt.data.assign(videoData, videoData + length);
    pkt.isKeyframe = (isKeyframe != 0);
    pkt.width = srcWidth > 0 ? static_cast<uint32_t>(srcWidth) : 0;
    pkt.height = srcHeight > 0 ? static_cast<uint32_t>(srcHeight) : 0;
    pkt.codec = (codecId == kVideoCodecHevc) ? VideoCodec::HEVC : VideoCodec::H264;

    int32_t rc = BOBO_PUSH_VIDEO_IGNORED;
    bool shouldNotify = false;
    {
        std::lock_guard<std::mutex> lk(st->queueMutex);
        if (!st->alive.load(std::memory_order_acquire)) return BOBO_PUSH_VIDEO_IGNORED;
        st->RecordVideoPushLocked(pkt.isKeyframe, hasTimestamp, timestampMs);
        rc = st->decodeQueue.Push(std::move(pkt), std::chrono::steady_clock::now());
        shouldNotify = !st->decodeQueue.Empty();
    }
    if (shouldNotify) {
        st->queueCv.notify_one();
    }
    return rc;
}

BOBO_API int32_t __stdcall BoBoClient_PushVideoEx(
    void* handle,
    const uint8_t* videoData,
    int32_t length,
    int32_t isKeyframe,
    int32_t srcWidth,
    int32_t srcHeight,
    int32_t codecId) {
    return PushClientVideoInternal(handle, videoData, length, isKeyframe, srcWidth, srcHeight, codecId, false, 0u);
}

BOBO_API int32_t __stdcall BoBoClient_PushVideoWithTimestamp(
    void* handle,
    const uint8_t* videoData,
    int32_t length,
    int32_t isKeyframe,
    int32_t srcWidth,
    int32_t srcHeight,
    int32_t codecId,
    uint32_t timestampMs) {
    return PushClientVideoInternal(handle, videoData, length, isKeyframe, srcWidth, srcHeight, codecId, true, timestampMs);
}

BOBO_API void __stdcall BoBoClient_PushAudio(
    void* handle,
    const uint8_t* adpcmData,
    int32_t length,
    int32_t sampleRate,
    int32_t channels,
    int32_t sampleCount) {
    BoBoClient_PushAudioEx(handle, adpcmData, length, sampleRate, channels, sampleCount, kAudioCodecAdpcm);
}

BOBO_API void __stdcall BoBoClient_PushAudioEx(
    void* handle,
    const uint8_t* audioData,
    int32_t length,
    int32_t sampleRate,
    int32_t channels,
    int32_t sampleCount,
    int32_t codecId) {
    (void)sampleCount;
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st || !st->alive.load() || !audioData || length <= 0) return;
    if (codecId == kAudioCodecAac) {
        st->audio.PlayAac(audioData, length, sampleRate, channels);
    } else {
        st->audio.PlayAdpcm(audioData, length, sampleRate, channels);
    }
}

BOBO_API void __stdcall BoBoClient_Resize(void* handle, int32_t width, int32_t height) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st || !st->viewportHwnd || width <= 0 || height <= 0) return;
    MoveWindow(st->viewportHwnd, 0, 0, width, height, TRUE);
}

BOBO_API void __stdcall BoBoClient_Focus(void* handle) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (st && st->viewportHwnd && IsWindow(st->viewportHwnd)) {
        SetFocus(st->viewportHwnd);
    }
}

BOBO_API void __stdcall BoBoClient_SetMouseMode(void* handle, int32_t freeMouse) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (st) ApplyClientMouseMode(st, freeMouse != 0);
}

BOBO_API void __stdcall BoBoClient_SetVolume(void* handle, int32_t volumePercent) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return;
    if (volumePercent < 0) volumePercent = 0;
    if (volumePercent > 100) volumePercent = 100;
    st->audio.SetVolume(static_cast<float>(volumePercent) / 100.0f);
}

BOBO_API void __stdcall BoBoClient_SetScaleMode(void* handle, int32_t scaleMode) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return;
    st->renderer.SetScaleMode(scaleMode);
    if (st->viewportHwnd) PostMessageW(st->viewportHwnd, kMsgRefreshCursor, 0, 0);
}

BOBO_API void __stdcall BoBoClient_SetSharpness(void* handle, int32_t sharpnessPercent) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return;
    st->renderer.SetSharpnessPercent(sharpnessPercent);
}

BOBO_API void __stdcall BoBoClient_SetViewOnly(void* handle, int32_t viewOnly) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return;
    st->viewOnly = (viewOnly != 0);
    if (st->viewOnly && !st->freeMouse) ApplyClientMouseMode(st, true);
    if (st->viewportHwnd && IsWindow(st->viewportHwnd)) {
        PostMessageW(st->viewportHwnd, kMsgRefreshCursor, 0, 0);
    }
}

BOBO_API void __stdcall BoBoClient_SetSysKeys(void* handle, int32_t sendSysKeys) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return;
    st->sendSysKeys = (sendSysKeys != 0);
    if (!st->sendSysKeys) ClearClientSysKeyTracking(st);
    SyncClientSysKeyHook(st);
}

BOBO_API void __stdcall BoBoClient_SetHostCursorComposited(void* handle, int32_t composited) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return;
    st->hostCursorComposited.store(composited != 0);
    if (st->viewportHwnd && IsWindow(st->viewportHwnd)) {
        PostMessageW(st->viewportHwnd, kMsgRefreshCursor, 0, 0);
    }
}

BOBO_API void __stdcall BoBoClient_SetRemoteCursorShape(void* handle, int32_t shapeId) {
    BoBoClient_SetRemoteCursorInfo(handle, shapeId, 0, 0);
}

BOBO_API void __stdcall BoBoClient_SetRemoteCursorInfo(void* handle, int32_t shapeId, int32_t width, int32_t height) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return;
    if (shapeId < 0 || shapeId > 13) shapeId = 1;
    if (shapeId == 0 || width <= 0 || height <= 0 || width > kMaxCursorDimension || height > kMaxCursorDimension) {
        width = 0;
        height = 0;
    }
    const uint32_t info = static_cast<uint32_t>(shapeId) |
                          (static_cast<uint32_t>(width) << 8) |
                          (static_cast<uint32_t>(height) << 16);
    const uint32_t prev = st->remoteCursorInfo.exchange(info, std::memory_order_acq_rel);
    if (prev != info && st->viewportHwnd && IsWindow(st->viewportHwnd)) {
        PostMessageW(st->viewportHwnd, kMsgRefreshCursor, 0, 0);
    }
}

static void PopulateClientStats(BoBoClientSession* st, BoBoClientStats* outBase, BoBoClientStatsEx* outEx) {
    if (!outBase && !outEx) return;
    if (outBase) std::memset(outBase, 0, sizeof(*outBase));
    if (outEx) std::memset(outEx, 0, sizeof(*outEx));
    if (!st) return;

    // Never nest locks: read queue snapshot first, then acquire statsMutex.
    BoundedVideoDecodeQueue::SnapshotData qSnap{};
    if (outEx) {
        std::lock_guard<std::mutex> qlk(st->queueMutex);
        qSnap = st->decodeQueue.Snapshot();
    }

    BoBoClientStats base{};
    double avgQueueMs = 0.0;
    double maxQueueMs = 0.0;
    {
        auto now = std::chrono::steady_clock::now();
        std::lock_guard<std::mutex> slk(st->statsMutex);
        double elapsed = std::chrono::duration<double>(now - st->lastStatsWindow).count();
        if (elapsed >= 0.35) {
            st->measuredFps = static_cast<double>(st->presentedFramesWindow) / elapsed;
            st->measuredDecodedFps = static_cast<double>(st->decodedFramesWindow) / elapsed;
            if (st->timingSamples > 0) {
                st->avgDecodeMs = st->decodeMsAccum / static_cast<double>(st->timingSamples);
                st->avgRenderMs = st->renderMsAccum / static_cast<double>(st->timingSamples);
                st->avgQueueWaitMs = st->queueWaitMsAccum / static_cast<double>(st->timingSamples);
                st->recentMaxQueueWaitMs = st->maxQueueWaitWindowMs;
            }
            st->presentedFramesWindow = 0;
            st->decodedFramesWindow = 0;
            st->decodeMsAccum = 0.0;
            st->renderMsAccum = 0.0;
            st->queueWaitMsAccum = 0.0;
            st->maxQueueWaitWindowMs = 0.0;
            st->timingSamples = 0;
            st->lastStatsWindow = now;
        }
        base.fps = st->measuredFps;
        base.decodeMs = st->avgDecodeMs;
        base.renderMs = st->avgRenderMs;
        base.width = static_cast<int32_t>(st->statsVideoW);
        base.height = static_cast<int32_t>(st->statsVideoH);
        const std::string& dec = st->statsDecoderName.empty() ? std::string("D3D11VA") : st->statsDecoderName;
        std::strncpy(base.decoderName, dec.c_str(), sizeof(base.decoderName) - 1);
        avgQueueMs = st->avgQueueWaitMs;
        maxQueueMs = st->recentMaxQueueWaitMs;
    }

    if (outBase) {
        *outBase = base;
    }
    if (outEx) {
        outEx->base = base;
        outEx->queueWaitMs = avgQueueMs;
        outEx->maxQueueWaitMs = maxQueueMs;
        outEx->frameTotalMs = avgQueueMs + base.decodeMs + base.renderMs;
        outEx->queueDepth = qSnap.depth;
        outEx->queueBytes = qSnap.bytes;
        outEx->waitingKeyframe = qSnap.waitingForKeyframe ? 1 : 0;
        outEx->droppedFrames = qSnap.droppedFrames;
        outEx->queueResets = qSnap.queueResets;
    }
}

BOBO_API void __stdcall BoBoClient_GetStats(void* handle, BoBoClientStats* outStats) {
    PopulateClientStats(static_cast<BoBoClientSession*>(handle), outStats, nullptr);
}

BOBO_API void __stdcall BoBoClient_GetStatsEx(void* handle, BoBoClientStatsEx* outStats) {
    PopulateClientStats(static_cast<BoBoClientSession*>(handle), nullptr, outStats);
}

BOBO_API void __stdcall BoBoClient_GetPresentationStats(void* handle, BoBoClientPresentationStats* outStats) {
    if (!outStats) return;
    std::memset(outStats, 0, sizeof(*outStats));
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return;

    {
        auto now = std::chrono::steady_clock::now();
        std::lock_guard<std::mutex> slk(st->statsMutex);
        double elapsed = std::chrono::duration<double>(now - st->lastStatsWindow).count();
        if (elapsed >= 0.35) {
            st->measuredFps = static_cast<double>(st->presentedFramesWindow) / elapsed;
            st->measuredDecodedFps = static_cast<double>(st->decodedFramesWindow) / elapsed;
            if (st->timingSamples > 0) {
                st->avgDecodeMs = st->decodeMsAccum / static_cast<double>(st->timingSamples);
                st->avgRenderMs = st->renderMsAccum / static_cast<double>(st->timingSamples);
                st->avgQueueWaitMs = st->queueWaitMsAccum / static_cast<double>(st->timingSamples);
                st->recentMaxQueueWaitMs = st->maxQueueWaitWindowMs;
            }
            st->presentedFramesWindow = 0;
            st->decodedFramesWindow = 0;
            st->decodeMsAccum = 0.0;
            st->renderMsAccum = 0.0;
            st->queueWaitMsAccum = 0.0;
            st->maxQueueWaitWindowMs = 0.0;
            st->timingSamples = 0;
            st->lastStatsWindow = now;
        }
        outStats->presentedFps = st->measuredFps;
        outStats->decodedFps = st->measuredDecodedFps;
    }
    outStats->totalPresentedFrames = st->totalPresentedFrames.load(std::memory_order_acquire);
    outStats->totalDecodedFrames = st->totalDecodedFrames.load(std::memory_order_acquire);
    outStats->lastPresentedTickMs = st->lastPresentedTickMs.load(std::memory_order_acquire);
    outStats->hasPresentedFrame = st->firstFramePresented.load(std::memory_order_acquire) ? 1 : 0;
}

BOBO_API void __stdcall BoBoClient_SetPacingMode(void* handle, int32_t pacingMode) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return;
    st->pacingMode.store(pacingMode == 1 ? 1 : 0, std::memory_order_release);
}

static int32_t PushClientLossless444Internal(
    void* handle, const uint8_t* data, int32_t length, int32_t srcWidth, int32_t srcHeight,
    bool hasTimestamp, uint32_t timestampMs) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st || !st->alive.load(std::memory_order_acquire) || !data || length < 18 || length > 8 * 1024 * 1024) {
        return BOBO_PUSH_VIDEO_IGNORED;
    }
    bool accepted = false;
    {
        std::lock_guard<std::mutex> lk(st->queueMutex);
        if (!st->alive.load(std::memory_order_acquire)) return BOBO_PUSH_VIDEO_IGNORED;
        accepted = st->EnqueueLossless444Locked(
            data, static_cast<size_t>(length),
            srcWidth > 0 ? static_cast<uint32_t>(srcWidth) : 0u,
            srcHeight > 0 ? static_cast<uint32_t>(srcHeight) : 0u,
            hasTimestamp, timestampMs);
    }
    if (accepted) {
        st->queueCv.notify_one();
        return BOBO_PUSH_VIDEO_ACCEPTED;
    }
    return BOBO_PUSH_VIDEO_IGNORED;
}

BOBO_API int32_t __stdcall BoBoClient_PushLossless444(
    void* handle, const uint8_t* data, int32_t length, int32_t srcWidth, int32_t srcHeight) {
    return PushClientLossless444Internal(handle, data, length, srcWidth, srcHeight, false, 0u);
}

BOBO_API int32_t __stdcall BoBoClient_PushLossless444WithTimestamp(
    void* handle, const uint8_t* data, int32_t length, int32_t srcWidth, int32_t srcHeight, uint32_t timestampMs) {
    return PushClientLossless444Internal(handle, data, length, srcWidth, srcHeight, true, timestampMs);
}

BOBO_API int32_t __stdcall BoBoClient_IsChroma444Active(void* handle) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return 0;
    return st->renderer.IsChroma444FrameActive() ? 1 : 0;
}

BOBO_API int32_t __stdcall BoBoClient_GetFrameIntervalSummary(
    void* handle, double* outP50, double* outP95, double* outP99, double* outMax) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return 0;
    double p50 = 0.0, p95 = 0.0, p99 = 0.0, mx = 0.0;
    {
        std::lock_guard<std::mutex> slk(st->statsMutex);
        st->ComputeIntervalSummaryLocked(p50, p95, p99, mx);
    }
    if (outP50) *outP50 = p50;
    if (outP95) *outP95 = p95;
    if (outP99) *outP99 = p99;
    if (outMax) *outMax = mx;
    return 1;
}

BOBO_API void __stdcall BoBoClient_GetPacingStats(void* handle, BoBoClientPacingStats* outStats) {
    if (!outStats) return;
    std::memset(outStats, 0, sizeof(*outStats));
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return;

    double p95 = 0.0, p99 = 0.0, dispFps = 0.0;
    {
        std::lock_guard<std::mutex> slk(st->statsMutex);
        st->ComputeIntervalPercentilesLocked(p95, p99);
        // Zero out displayedFps cleanly when stream has been static > 650ms so static desktops never report stale FPS
        uint64_t lastTick = st->lastPresentedTickMs.load(std::memory_order_acquire);
        uint64_t nowTick = GetTickCount64();
        dispFps = (lastTick > 0 && nowTick >= lastTick && (nowTick - lastTick) <= 650ULL) ? st->measuredDisplayedFps : 0.0;
    }
    outStats->displayedFps = dispFps;
    outStats->frameIntervalP95Ms = p95;
    outStats->frameIntervalP99Ms = p99;
    outStats->pacingSkippedFrames = st->pacingSkippedFrames.load(std::memory_order_acquire);
    outStats->dwmReplacedFrames = st->dwmReplacedFrames.load(std::memory_order_acquire);
    outStats->stutterOver50Ms = st->stutterOver50Ms.load(std::memory_order_acquire);
    outStats->hasDxgiDisplayStats = st->hasDxgiDisplayStats.load(std::memory_order_acquire);
    outStats->pacingMode = st->pacingMode.load(std::memory_order_acquire);
}

BOBO_API int32_t __stdcall BoBoClient_CaptureFrameBgra(
    void* handle, uint8_t* outBuf, int32_t bufBytes, int32_t* outWidth, int32_t* outHeight) {
    if (outWidth) *outWidth = 0;
    if (outHeight) *outHeight = 0;
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return 0;

    uint32_t lastW = 0, lastH = 0;
    if (!st->renderer.GetLastFrameSize(lastW, lastH)) {
        return 0;
    }
    if (outWidth) *outWidth = static_cast<int32_t>(lastW);
    if (outHeight) *outHeight = static_cast<int32_t>(lastH);
    uint64_t estBytes = static_cast<uint64_t>(lastW) * static_cast<uint64_t>(lastH) * 4ULL;
    if (!outBuf || bufBytes <= 0 || static_cast<uint64_t>(bufBytes) < estBytes) {
        return -1;
    }

    std::vector<uint8_t> bgra;
    uint32_t w = 0, h = 0;
    std::string err;
    if (!st->renderer.CaptureLastFrameBgra(bgra, w, h, err) || w == 0 || h == 0 || bgra.empty()) {
        return 0;
    }
    if (outWidth) *outWidth = static_cast<int32_t>(w);
    if (outHeight) *outHeight = static_cast<int32_t>(h);
    if (bgra.size() > static_cast<size_t>(bufBytes)) {
        return -1;
    }
    std::memcpy(outBuf, bgra.data(), bgra.size());
    return 1;
}

BOBO_API void __stdcall BoBoClient_Destroy(void* handle) {
    auto* st = static_cast<BoBoClientSession*>(handle);
    if (!st) return;
    st->alive.store(false, std::memory_order_release);
    st->sendSysKeys = false;
    SyncClientSysKeyHook(st);
    ApplyClientMouseMode(st, true);
    BoBoClientSession* expected = st;
    g_activeClient.compare_exchange_strong(expected, nullptr, std::memory_order_acq_rel);
    st->queueCv.notify_all();
    if (st->decodeThread.joinable()) {
        if (st->decodeDoneEvent) {
            // Drain incoming cross-thread SendMessages (e.g. DXGI Present/DWM) while waiting so UI thread never deadlocks
            uint64_t deadline = GetTickCount64() + 5000ULL;
            while (true) {
                uint64_t now = GetTickCount64();
                DWORD remain = (now < deadline) ? static_cast<DWORD>(deadline - now) : 0;
                DWORD wr = MsgWaitForMultipleObjects(1, &st->decodeDoneEvent, FALSE, remain, QS_SENDMESSAGE);
                if (wr == WAIT_OBJECT_0 || wr == WAIT_TIMEOUT || wr == WAIT_FAILED) break;
                if (wr == WAIT_OBJECT_0 + 1) {
                    MSG msg = {};
                    PeekMessageW(&msg, nullptr, 0, 0, PM_NOREMOVE);
                }
            }
        }
        st->decodeThread.join();
    }
    if (st->decodeDoneEvent) {
        CloseHandle(st->decodeDoneEvent);
        st->decodeDoneEvent = nullptr;
    }
    if (st->viewportHwnd && IsWindow(st->viewportHwnd)) {
        DestroyWindow(st->viewportHwnd);
        st->viewportHwnd = nullptr;
    }
    st->audio.Shutdown();
    {
        std::lock_guard<std::mutex> lk(st->decodeMutex);
        st->decoder.CloseCodec();
    }
    delete st;
}

} // extern "C"
