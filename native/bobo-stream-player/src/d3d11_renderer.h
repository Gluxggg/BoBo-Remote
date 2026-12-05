#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <wrl/client.h>

#include <atomic>
#include <cstdint>
#include <mutex>
#include <string>
#include <vector>

namespace bobo {

struct GpuCapabilities {
    std::string adapterName;
    uint32_t vendorId = 0;
    uint32_t deviceId = 0;
    D3D_FEATURE_LEVEL featureLevel = D3D_FEATURE_LEVEL_11_0;
    bool isSoftwareWarp = false;
    bool hasVideoDevice = false;
    bool supportsNv12ToBgra = false;
};

class D3D11Renderer {
public:
    D3D11Renderer() = default;
    ~D3D11Renderer();

    bool InitializeDevice(bool allowWarpFallback, std::string& outError, bool forceWarp = false);
    bool AttachToHwnd(HWND targetHwnd, uint32_t width, uint32_t height, std::string& outError);
    bool ResizeSwapChain(uint32_t width, uint32_t height, std::string& outError);
    bool EnsureVideoProcessor(uint32_t srcW, uint32_t srcH, uint32_t dstW, uint32_t dstH, std::string& outError);
    bool PresentNv12Texture(ID3D11Texture2D* nv12Tex, uint32_t subresourceIndex,
                            uint32_t visibleWidth, uint32_t visibleHeight, std::string& outError);
    bool PresentNv12Texture(ID3D11Texture2D* nv12Tex, uint32_t subresourceIndex, std::string& outError);
    bool PresentNv12CpuBuffer(const uint8_t* nv12Data, uint32_t width, uint32_t height, uint32_t stride, std::string& outError);
    bool PresentNv12CpuBuffer(const uint8_t* nv12Data, uint32_t width, uint32_t height, uint32_t stride,
                              uint32_t surfaceHeight, std::string& outError);
    bool PresentBgra444Frame(const uint8_t* bgraData, uint32_t width, uint32_t height, uint32_t stride, std::string& outError);
    bool WaitForFrameLatencySlot(uint32_t timeoutMs);
    bool IsWaitableSwapChainActive() const { return frameLatencyWaitable_ != nullptr; }
    bool IsChroma444FrameActive() const { return lastFrameWasBgra444_.load(std::memory_order_acquire); }
    bool PresentClearFrame(float r, float g, float b, std::string& outError);
    bool IsDeviceRemoved() const;
    bool RecoverDevice(std::string& outError);
    void InvalidateInputViewCache();

    void SetVideoSourceDimensions(uint32_t videoW, uint32_t videoH);
    void SetAspectFit(bool fit);
    bool IsAspectFit() const;
    // scaleMode: 0 = OneToOne (1:1), 1 = AspectFit (letterbox), 2 = SuperFill (edge-to-edge full screen, zero black bars)
    void SetScaleMode(int scaleMode);
    int ScaleMode() const;
    void SetSharpnessPercent(int sharpnessPct);
    int SharpnessPercent() const;
    bool IsUsingHlslNv12Pipeline() const { return hlslNv12Active_.load(std::memory_order_acquire); }
    RECT GetVideoViewportRect() const;
    bool GetLastFrameSize(uint32_t& outW, uint32_t& outH) const;
    bool CaptureLastFrameBgra(std::vector<uint8_t>& outBgra, uint32_t& outW, uint32_t& outH, std::string& outError);
    bool QueryDxgiFrameStatistics(uint32_t& outPresentCount, uint32_t& outSyncRefreshCount, int64_t& outSyncQpcTime) const;

    ID3D11Device* Device() const { return device_.Get(); }
    ID3D11DeviceContext* Context() const { return context_.Get(); }
    const GpuCapabilities& Capabilities() const { return caps_; }

private:
    static RECT ComputeAspectFitRect(uint32_t srcW, uint32_t srcH, uint32_t dstW, uint32_t dstH);
    void ResetResourcesLocked();
    bool InitializeDeviceLocked(bool allowWarpFallback, std::string& outError, bool forceWarp);
    bool AttachToHwndLocked(HWND targetHwnd, uint32_t width, uint32_t height, std::string& outError);
    bool PresentNv12CpuBufferLocked(const uint8_t* nv12Data, uint32_t width, uint32_t height, uint32_t stride,
                                    uint32_t surfaceHeight, std::string& outError);
    void UpdateCachedViewportRectLocked();
    bool EnsureVideoProcessorLocked(uint32_t srcW, uint32_t srcH, uint32_t dstW, uint32_t dstH, std::string& outError);
    bool PresentNv12TextureLocked(ID3D11Texture2D* nv12Tex, uint32_t subresourceIndex,
                                  uint32_t visibleWidth, uint32_t visibleHeight, std::string& outError);
    bool PresentNv12TextureViaSoftwareStagingLocked(ID3D11Texture2D* nv12Tex, uint32_t subresourceIndex,
                                                    const D3D11_TEXTURE2D_DESC& srcDesc,
                                                    uint32_t visW, uint32_t visH, std::string& outError);
    bool PresentNv12CpuSoftwareLocked(const uint8_t* yPlane, uint32_t yPitch,
                                      const uint8_t* uvPlane, uint32_t uvPitch,
                                      uint32_t visW, uint32_t visH, std::string& outError);
    bool EnsureCasResourcesLocked(uint32_t w, uint32_t h);
    void ResetCasSurfaceResourcesLocked();
    bool EnsureNv12ShaderPipelineLocked(uint32_t texW, uint32_t texH);
    void ResetNv12ShaderSurfaceLocked();
    bool RenderNv12ViaHlslLocked(ID3D11Texture2D* nv12Tex, uint32_t subresourceIndex,
                                 const D3D11_TEXTURE2D_DESC& srcDesc,
                                 const RECT& srcRect, const RECT& dstRect,
                                 ID3D11Texture2D* backBuffer, int sharpPct);
    bool EnsureBgra444PipelineLocked(uint32_t w, uint32_t h);
    void ResetBgra444SurfaceLocked();
    bool PresentBgra444FrameLocked(const uint8_t* bgraData, uint32_t width, uint32_t height, uint32_t stride, std::string& outError);
    void RepaintLastFrameLocked();

    mutable std::mutex mutex_;
    bool allowWarpFallback_ = true;
    bool hwVpFailedFallback_ = false;
    bool allowTearing_ = false;
    UINT swapChainFlags_ = 0;
    HANDLE frameLatencyWaitable_ = nullptr;
    std::atomic<bool> lastFrameWasBgra444_{ false };
    HWND attachedHwnd_ = nullptr;
    std::atomic<LONG> cachedVpLeft_{ 0 };
    std::atomic<LONG> cachedVpTop_{ 0 };
    std::atomic<LONG> cachedVpRight_{ 0 };
    std::atomic<LONG> cachedVpBottom_{ 0 };
    std::atomic<int> cachedScaleMode_{ 2 };
    std::atomic<int> sharpnessPct_{ 38 };
    std::atomic<bool> hlslNv12Active_{ false };
    Microsoft::WRL::ComPtr<ID3D11Device> device_;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> context_;
    Microsoft::WRL::ComPtr<ID3D11VideoDevice> videoDevice_;
    Microsoft::WRL::ComPtr<ID3D11VideoContext> videoContext_;
    Microsoft::WRL::ComPtr<ID3D11VideoProcessorEnumerator> vpEnum_;
    Microsoft::WRL::ComPtr<ID3D11VideoProcessor> videoProcessor_;
    Microsoft::WRL::ComPtr<IDXGISwapChain1> swapChain_;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> gpuCopyNv12_;
    uint32_t gpuCopyW_ = 0;
    uint32_t gpuCopyH_ = 0;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> cpuUploadNv12_;
    uint32_t cpuUploadW_ = 0;
    uint32_t cpuUploadH_ = 0;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> swBgraTex_;
    uint32_t swBgraW_ = 0;
    uint32_t swBgraH_ = 0;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> lastFrameNv12_;
    std::vector<uint8_t> lastFrameCpuBgra_;
    uint32_t lastFrameTexW_ = 0;
    uint32_t lastFrameTexH_ = 0;
    uint32_t lastFrameVisW_ = 0;
    uint32_t lastFrameVisH_ = 0;
    bool hasLastFrame_ = false;

    uint32_t vpSrcW_ = 0;
    uint32_t vpSrcH_ = 0;
    uint32_t vpDstW_ = 0;
    uint32_t vpDstH_ = 0;
    uint32_t swapW_ = 0;
    uint32_t swapH_ = 0;
    uint32_t videoW_ = 1920;
    uint32_t videoH_ = 1080;
    int scaleMode_ = 2; // 0=OneToOne, 1=AspectFit, 2=SuperFill (zero black bars)
    struct CachedBackBufferOutView {
        ID3D11Texture2D* backBufferRaw = nullptr;
        Microsoft::WRL::ComPtr<ID3D11VideoProcessorOutputView> outView;
    };
    struct CachedDecodedInView {
        ID3D11Texture2D* texRaw = nullptr;
        UINT arraySlice = 0;
        Microsoft::WRL::ComPtr<ID3D11VideoProcessorInputView> inView;
    };
    std::vector<CachedBackBufferOutView> cachedOutViews_;
    ID3D11VideoProcessorEnumerator* cachedOutViewsVpEnum_ = nullptr;
    std::vector<CachedDecodedInView> cachedInViews_;
    ID3D11VideoProcessorEnumerator* cachedInViewsVpEnum_ = nullptr;
    Microsoft::WRL::ComPtr<ID3D11VideoProcessorInputView> gpuCopyInView_;
    ID3D11VideoProcessorEnumerator* gpuCopyInViewVpEnum_ = nullptr;
    struct CachedBackBufferRtv {
        ID3D11Texture2D* backBufferRaw = nullptr;
        Microsoft::WRL::ComPtr<ID3D11RenderTargetView> rtv;
    };
    bool casCompileAttempted_ = false;
    bool casDisabledFallback_ = false;
    uint32_t casTexW_ = 0;
    uint32_t casTexH_ = 0;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> casSceneTex_;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> casSceneSrv_;
    Microsoft::WRL::ComPtr<ID3D11RenderTargetView> casSceneRtv_;
    Microsoft::WRL::ComPtr<ID3D11VideoProcessorOutputView> casSceneOutView_;
    ID3D11VideoProcessorEnumerator* casSceneOutViewVpEnum_ = nullptr;
    Microsoft::WRL::ComPtr<ID3D11VertexShader> casVs_;
    Microsoft::WRL::ComPtr<ID3D11PixelShader> casPs_;
    Microsoft::WRL::ComPtr<ID3D11Buffer> casCb_;
    Microsoft::WRL::ComPtr<ID3D11RasterizerState> casRs_;
    std::vector<CachedBackBufferRtv> cachedBackBufferRtvs_;

    // Direct HLSL NV12 -> BGRA high-precision scaler (1:1 exact / Catmull-Rom / Lanczos-2 + BT.709 chroma siting)
    bool nv12ShaderCompileAttempted_ = false;
    bool nv12ShaderDisabledFallback_ = false;
    Microsoft::WRL::ComPtr<ID3D11VertexShader> nv12Vs_;
    Microsoft::WRL::ComPtr<ID3D11PixelShader> nv12Ps_;
    Microsoft::WRL::ComPtr<ID3D11Buffer> nv12Cb_;
    Microsoft::WRL::ComPtr<ID3D11SamplerState> nv12LinearSampler_;
    Microsoft::WRL::ComPtr<ID3D11RasterizerState> nv12Rs_;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> shaderNv12Tex_;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> shaderNv12YSrv_;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> shaderNv12UvSrv_;
    uint32_t shaderNv12W_ = 0;
    uint32_t shaderNv12H_ = 0;
    bool bgra444ShaderCompileAttempted_ = false;
    bool bgra444ShaderDisabledFallback_ = false;
    Microsoft::WRL::ComPtr<ID3D11PixelShader> bgra444Ps_;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> bgra444Tex_;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> bgra444Srv_;
    uint32_t bgra444TexW_ = 0;
    uint32_t bgra444TexH_ = 0;
    uint64_t lastPresentTickMs_ = 0;
    uint64_t lastSnapshotTickMs_ = 0;
    std::atomic<bool> screenshotRequested_{ false };
    GpuCapabilities caps_;
};

} // namespace bobo
