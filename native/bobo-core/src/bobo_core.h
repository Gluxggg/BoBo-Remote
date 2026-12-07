#pragma once

#include <stdint.h>

#ifdef BOBOCORE_EXPORTS
#define BOBO_API __declspec(dllexport)
#else
#define BOBO_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

#pragma pack(push, 1)

typedef struct BoBoMonitorInfo {
    int32_t index;
    int32_t left;
    int32_t top;
    int32_t width;
    int32_t height;
    int32_t isPrimary;
    char name[64];
} BoBoMonitorInfo;

typedef struct BoBoClientStats {
    double fps;
    double decodeMs;
    double renderMs;
    int32_t width;
    int32_t height;
    char decoderName[64];
} BoBoClientStats;

typedef struct BoBoClientStatsEx {
    BoBoClientStats base;
    double queueWaitMs;
    double maxQueueWaitMs;
    double frameTotalMs;
    int32_t queueDepth;
    int32_t queueBytes;
    int32_t waitingKeyframe;
    uint64_t droppedFrames;
    uint64_t queueResets;
} BoBoClientStatsEx;

typedef struct BoBoClientPresentationStats {
    double presentedFps;
    double decodedFps;
    uint64_t totalPresentedFrames;
    uint64_t totalDecodedFrames;
    uint64_t lastPresentedTickMs;
    int32_t hasPresentedFrame;
} BoBoClientPresentationStats;

typedef struct BoBoClientPacingStats {
    double displayedFps;
    double frameIntervalP95Ms;
    double frameIntervalP99Ms;
    uint64_t pacingSkippedFrames;
    uint64_t dwmReplacedFrames;
    uint64_t stutterOver50Ms;
    int32_t hasDxgiDisplayStats;
    int32_t pacingMode;
} BoBoClientPacingStats;

#define BOBO_PUSH_VIDEO_IGNORED 0
#define BOBO_PUSH_VIDEO_ACCEPTED 1
#define BOBO_PUSH_VIDEO_NEED_KEYFRAME 2

typedef struct BoBoInputPacket {
    uint8_t kind;     // 1=MouseAbs, 2=MouseRel, 3=MouseBtn, 4=MouseWheel, 5=Key, 6=ReleaseAll
    uint8_t flags;    // down/extended/horizontal
    int16_t a;        // x(0..65535) / dx / button / delta / vk
    int16_t b;        // y(0..65535) / dy
} BoBoInputPacket;

#pragma pack(pop)

typedef void(__stdcall* BoBoVideoFrameCallback)(
    const uint8_t* data,
    int32_t length,
    int32_t isKeyframe,
    int32_t width,
    int32_t height,
    uint32_t timestampMs,
    void* userCtx);

typedef void(__stdcall* BoBoAudioFrameCallback)(
    const uint8_t* data,
    int32_t length,
    int32_t sampleRate,
    int32_t channels,
    int32_t sampleCount,
    void* userCtx);

typedef void(__stdcall* BoBoClientInputCallback)(
    const BoBoInputPacket* pkt,
    void* userCtx);

typedef void(__stdcall* BoBoClientHotkeyCallback)(
    int32_t hotkeyCode, // 1=ReleaseMouse, 2=Toolbar, 3=ToggleFullscreen, 4=ToggleFloatBall, 5=ToggleMini, 6=NextDisplay, 7=Disconnect, 8=EdgeTop
    int32_t param,
    void* userCtx);

typedef void(__stdcall* BoBoPrivacyEscapeCallback)(void* userCtx);

// ---- Self-Test & Capabilities ----
BOBO_API int32_t __stdcall BoBoCore_SelfTest(char* reportBuf, int32_t reportBufLen);
BOBO_API int32_t __stdcall BoBoCore_GetMonitorCount(void);
BOBO_API int32_t __stdcall BoBoCore_GetMonitorInfo(int32_t index, BoBoMonitorInfo* outInfo);
BOBO_API int32_t __stdcall BoBoCore_IsAacAudioSupported(void);

static constexpr int32_t kVideoCodecH264 = 0;
static constexpr int32_t kVideoCodecHevc = 1;
static constexpr int32_t kVideoCodecLossless444 = 2;

BOBO_API int32_t __stdcall BoBoCore_IsHevcEncodeSupported(void);
BOBO_API int32_t __stdcall BoBoCore_IsHevcDecodeSupported(void);

// ---- Host Engine (In-Process Capture + H.264 Encode + WASAPI Loopback + SendInput) ----
BOBO_API void* __stdcall BoBoHost_Create(
    int32_t monitorIndex,
    int32_t targetWidth,
    int32_t targetHeight,
    int32_t fps,
    int32_t bitrateKbps,
    int32_t muteHostSpeakers,
    BoBoVideoFrameCallback onVideo,
    BoBoAudioFrameCallback onAudio,
    void* userCtx);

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
    void* userCtx);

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
    void* userCtx);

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
    void* userCtx);

BOBO_API int32_t __stdcall BoBoHost_GetAudioCodec(void* handle); // 0=adpcm, 1=aac
BOBO_API int32_t __stdcall BoBoHost_GetVideoCodec(void* handle); // 0=h264, 1=hevc

BOBO_API int32_t __stdcall BoBoHost_Reconfigure(
    void* handle,
    int32_t monitorIndex,
    int32_t targetWidth,
    int32_t targetHeight,
    int32_t fps,
    int32_t bitrateKbps);
BOBO_API int32_t __stdcall BoBoHost_ReconfigureEx(
    void* handle,
    int32_t monitorIndex,
    int32_t targetWidth,
    int32_t targetHeight,
    int32_t fps,
    int32_t bitrateKbps,
    int32_t preferHevcMode); // 0=unchanged, 1=H264, 2=HEVC

BOBO_API int32_t __stdcall BoBoHost_SetBitrate(void* handle, int32_t bitrateKbps);
BOBO_API int32_t __stdcall BoBoHost_SetFps(void* handle, int32_t fps);
BOBO_API int32_t __stdcall BoBoHost_SetTransportBacklogMs(void* handle, int32_t backlogMs);
BOBO_API void __stdcall BoBoHost_SetPreferHevc(void* handle, int32_t preferHevc);
BOBO_API void __stdcall BoBoHost_SetChroma444(void* handle, int32_t enable, BoBoVideoFrameCallback onLossless444);
BOBO_API int32_t __stdcall BoBoHost_GetMonitorRefreshHz(int32_t monitorIndex);
BOBO_API void __stdcall BoBoHost_SetCompositeCursor(void* handle, int32_t enable);
BOBO_API int32_t __stdcall BoBoHost_GetCursorShape(int32_t monitorIndex);
// Returns the logical shape ID and, when available, its desktop bitmap size in pixels.
BOBO_API int32_t __stdcall BoBoHost_GetCursorInfo(int32_t monitorIndex, int32_t* width, int32_t* height);

BOBO_API void __stdcall BoBoHost_RequestKeyframe(void* handle);
BOBO_API void __stdcall BoBoHost_SetMuteHost(void* handle, int32_t mute);
BOBO_API void __stdcall BoBoHost_SetRestoreAudioOnStop(void* handle, int32_t restore);
BOBO_API int32_t __stdcall BoBoHost_GetActualBitrateKbps(void* handle);
BOBO_API void __stdcall BoBoHost_Destroy(void* handle);

BOBO_API void __stdcall BoBoHost_InjectInput(int32_t monitorIndex, const BoBoInputPacket* pkt);
BOBO_API void __stdcall BoBoHost_InjectUnicodeText(const wchar_t* text, int32_t length);
BOBO_API int32_t __stdcall BoBoCore_IsInputDesktopAccessible(void);
BOBO_API int32_t __stdcall BoBoCore_QuerySessionLockState(void);
BOBO_API int32_t __stdcall BoBoCore_SyncInputDesktop(void);
BOBO_API int32_t __stdcall BoBoCore_SyncInputDesktopStatus(void);
BOBO_API int32_t __stdcall BoBoCore_IsForegroundUipiBlocked(void);
BOBO_API int32_t __stdcall BoBoHost_SendSAS(void);

// ---- Host Super Display (Adaptive Aspect Resolution Switch & Safe Auto-Restore) ----
BOBO_API int32_t __stdcall BoBoHost_ApplySuperDisplay(
    int32_t monitorIndex,
    int32_t clientWidth,
    int32_t clientHeight,
    int32_t* outActualWidth,
    int32_t* outActualHeight);
BOBO_API int32_t __stdcall BoBoHost_ApplySuperDisplayEx(
    int32_t monitorIndex,
    int32_t clientWidth,
    int32_t clientHeight,
    int32_t targetFps,
    int32_t* outActualWidth,
    int32_t* outActualHeight,
    int32_t* outActualHz);
BOBO_API void __stdcall BoBoHost_RestoreSuperDisplay(void);

// ---- Host Windows DPI Display Scale Control & Safe Auto-Restore ----
BOBO_API int32_t __stdcall BoBoHost_GetDisplayScale(int32_t monitorIndex);
BOBO_API int32_t __stdcall BoBoHost_SetDisplayScale(int32_t monitorIndex, int32_t scalePercent);
BOBO_API void __stdcall BoBoHost_RestoreDisplayScale(void);

// ---- Host Hardware Physical Input Blocker (Privacy Shield: blocks local mouse/kb, allows tagged remote SendInput & Ctrl+Alt+Shift+P) ----
BOBO_API int32_t __stdcall BoBoHost_SetPrivacyInputBlock(
    int32_t enable,
    BoBoPrivacyEscapeCallback onEscape,
    void* userCtx);
BOBO_API int32_t __stdcall BoBoHost_IsPrivacyInputBlocked(void);
// Temporarily masks the hardware cursor on the host display. Capture's cursor path remains independent.
BOBO_API int32_t __stdcall BoBoHost_SetPrivacyCursorMask(int32_t enable);

// ---- Client Engine (In-Process D3D11VA H.264 Decode + D3D11 Render + WASAPI Audio + Viewport Input) ----
BOBO_API void* __stdcall BoBoClient_Create(
    void* parentHwnd,
    int32_t videoWidth,
    int32_t videoHeight,
    int32_t freeMouse,
    BoBoClientInputCallback onInput,
    BoBoClientHotkeyCallback onHotkey,
    void* userCtx);

BOBO_API int32_t __stdcall BoBoClient_PushVideo(
    void* handle,
    const uint8_t* h264Data,
    int32_t length,
    int32_t isKeyframe,
    int32_t srcWidth,
    int32_t srcHeight);

BOBO_API int32_t __stdcall BoBoClient_PushVideoEx(
    void* handle,
    const uint8_t* videoData,
    int32_t length,
    int32_t isKeyframe,
    int32_t srcWidth,
    int32_t srcHeight,
    int32_t codecId);

BOBO_API int32_t __stdcall BoBoClient_PushVideoWithTimestamp(
    void* handle,
    const uint8_t* videoData,
    int32_t length,
    int32_t isKeyframe,
    int32_t srcWidth,
    int32_t srcHeight,
    int32_t codecId,
    uint32_t timestampMs);

BOBO_API void __stdcall BoBoClient_PushAudio(
    void* handle,
    const uint8_t* adpcmData,
    int32_t length,
    int32_t sampleRate,
    int32_t channels,
    int32_t sampleCount);

BOBO_API void __stdcall BoBoClient_PushAudioEx(
    void* handle,
    const uint8_t* audioData,
    int32_t length,
    int32_t sampleRate,
    int32_t channels,
    int32_t sampleCount,
    int32_t codecId); // 0=adpcm, 1=aac

BOBO_API void __stdcall BoBoClient_Resize(void* handle, int32_t width, int32_t height);
BOBO_API void __stdcall BoBoClient_Focus(void* handle);
BOBO_API void __stdcall BoBoClient_SetMouseMode(void* handle, int32_t freeMouse);
BOBO_API void __stdcall BoBoClient_SetVolume(void* handle, int32_t volumePercent);
BOBO_API void __stdcall BoBoClient_SetScaleMode(void* handle, int32_t scaleMode); // 0=1:1, 1=AspectFit, 2=SuperFill(zero black bars)
BOBO_API void __stdcall BoBoClient_SetSharpness(void* handle, int32_t sharpnessPercent); // 0=off, 1..100 CAS sharpness
BOBO_API void __stdcall BoBoClient_SetViewOnly(void* handle, int32_t viewOnly);
BOBO_API void __stdcall BoBoClient_SetSysKeys(void* handle, int32_t sendSysKeys);
BOBO_API void __stdcall BoBoClient_SetHostCursorComposited(void* handle, int32_t composited);
BOBO_API void __stdcall BoBoClient_SetRemoteCursorShape(void* handle, int32_t shapeId);
BOBO_API void __stdcall BoBoClient_SetRemoteCursorInfo(void* handle, int32_t shapeId, int32_t width, int32_t height);
BOBO_API void __stdcall BoBoClient_GetStats(void* handle, BoBoClientStats* outStats);
BOBO_API void __stdcall BoBoClient_GetStatsEx(void* handle, BoBoClientStatsEx* outStats);
BOBO_API void __stdcall BoBoClient_GetPresentationStats(void* handle, BoBoClientPresentationStats* outStats);
BOBO_API void __stdcall BoBoClient_GetPacingStats(void* handle, BoBoClientPacingStats* outStats);
BOBO_API void __stdcall BoBoClient_SetPacingMode(void* handle, int32_t pacingMode);
BOBO_API int32_t __stdcall BoBoClient_PushLossless444(void* handle, const uint8_t* data, int32_t length, int32_t srcWidth, int32_t srcHeight);
BOBO_API int32_t __stdcall BoBoClient_PushLossless444WithTimestamp(void* handle, const uint8_t* data, int32_t length, int32_t srcWidth, int32_t srcHeight, uint32_t timestampMs);
BOBO_API int32_t __stdcall BoBoClient_IsChroma444Active(void* handle);
BOBO_API int32_t __stdcall BoBoClient_GetFrameIntervalSummary(void* handle, double* outP50, double* outP95, double* outP99, double* outMax);
BOBO_API int32_t __stdcall BoBoClient_CaptureFrameBgra(void* handle, uint8_t* outBuf, int32_t bufBytes, int32_t* outWidth, int32_t* outHeight);
BOBO_API void __stdcall BoBoClient_Destroy(void* handle);

#ifdef __cplusplus
}
#endif
