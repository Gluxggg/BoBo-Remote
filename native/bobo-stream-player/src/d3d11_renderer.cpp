#include "d3d11_renderer.h"

#include <dxgi1_5.h>
#include <algorithm>
#include <cstdio>
#include <cstring>

namespace bobo {

static std::string WideToUtf8(const wchar_t* wstr) {
    if (!wstr || !*wstr) return std::string();
    int len = WideCharToMultiByte(CP_UTF8, 0, wstr, -1, nullptr, 0, nullptr, nullptr);
    if (len <= 1) return std::string();
    std::string result(static_cast<size_t>(len - 1), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wstr, -1, &result[0], len, nullptr, nullptr);
    return result;
}

static std::string FormatHr(const char* label, HRESULT hr) {
    char buf[160];
    std::snprintf(buf, sizeof(buf), "%s (HRESULT=0x%08lX)", label, static_cast<unsigned long>(hr));
    return std::string(buf);
}

namespace {
struct CasConstantBuffer {
    float texW;
    float texH;
    float sharpness;
    float pad0;
};
static_assert(sizeof(CasConstantBuffer) == 16, "CasConstantBuffer must be 16 bytes");

#ifndef LOAD_LIBRARY_SEARCH_SYSTEM32
#define LOAD_LIBRARY_SEARCH_SYSTEM32 0x00000800
#endif

using FnD3DCompile = HRESULT(WINAPI*)(
    LPCVOID pSrcData, SIZE_T SrcDataSize, LPCSTR pSourceName,
    const D3D_SHADER_MACRO* pDefines, ID3DInclude* pInclude,
    LPCSTR pEntrypoint, LPCSTR pTarget, UINT Flags1, UINT Flags2,
    ID3DBlob** ppCode, ID3DBlob** ppErrorMsgs);

static FnD3DCompile LoadD3DCompileProc() {
    static std::once_flag once;
    static FnD3DCompile proc = nullptr;
    std::call_once(once, []() {
        HMODULE mod = LoadLibraryExW(L"d3dcompiler_47.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!mod) {
            mod = LoadLibraryW(L"d3dcompiler_47.dll");
        }
        if (mod) {
            proc = reinterpret_cast<FnD3DCompile>(GetProcAddress(mod, "D3DCompile"));
        }
    });
    return proc;
}

static constexpr char kCasShaderHlsl[] = R"(
cbuffer CasParams : register(b0) {
    float texW;
    float texH;
    float sharpness;
    float pad0;
};
Texture2D<float4> srcTex : register(t0);
struct VSOut { float4 pos : SV_Position; };
VSOut VSMain(uint id : SV_VertexID) {
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(uv * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
    return o;
}
float Luma(float3 c) { return dot(c, float3(0.2126f, 0.7152f, 0.0722f)); }
float4 PSMain(VSOut i) : SV_Target {
    int maxX = max(0, (int)texW - 1);
    int maxY = max(0, (int)texH - 1);
    int2 p = int2(clamp((int)i.pos.x, 0, maxX), clamp((int)i.pos.y, 0, maxY));
    float3 e = srcTex.Load(int3(p, 0)).rgb;
    float3 n = srcTex.Load(int3(p.x, max(0, p.y - 1), 0)).rgb;
    float3 s = srcTex.Load(int3(p.x, min(maxY, p.y + 1), 0)).rgb;
    float3 w = srcTex.Load(int3(max(0, p.x - 1), p.y, 0)).rgb;
    float3 r = srcTex.Load(int3(min(maxX, p.x + 1), p.y, 0)).rgb;
    float3 mn = min(min(n, s), min(w, r));
    float3 mx = max(max(n, s), max(w, r));
    mn = min(mn, e);
    mx = max(mx, e);
    float mnL = min(Luma(e), min(min(Luma(n), Luma(s)), min(Luma(w), Luma(r))));
    float mxL = max(Luma(e), max(max(Luma(n), Luma(s)), max(Luma(w), Luma(r))));
    float amp = saturate(min(mnL, max(0.0f, 1.0f - mxL)) / max(mxL, 1e-4f));
    float sClamped = saturate(sharpness);
    float peak = -1.0f / lerp(12.0f, 5.2f, sClamped);
    float weight = sqrt(amp) * peak * saturate(sClamped / 0.85f);
    float3 outRgb = clamp((e + weight * (n + s + w + r)) / (1.0f + 4.0f * weight), mn, mx);
    return float4(outRgb, 1.0f);
}
)";
} // namespace

void D3D11Renderer::ResetCasSurfaceResourcesLocked() {
    cachedBackBufferRtvs_.clear();
    casSceneOutView_.Reset();
    casSceneOutViewVpEnum_ = nullptr;
    casSceneSrv_.Reset();
    casSceneTex_.Reset();
    casTexW_ = 0;
    casTexH_ = 0;
}

D3D11Renderer::~D3D11Renderer() {
    std::lock_guard<std::mutex> lock(mutex_);
    ResetResourcesLocked();
}

void D3D11Renderer::ResetResourcesLocked() {
    cachedOutViews_.clear();
    cachedOutViewsVpEnum_ = nullptr;
    cachedInViews_.clear();
    cachedInViewsVpEnum_ = nullptr;
    gpuCopyInView_.Reset();
    gpuCopyInViewVpEnum_ = nullptr;
    ResetCasSurfaceResourcesLocked();
    casRs_.Reset();
    casCb_.Reset();
    casPs_.Reset();
    casVs_.Reset();
    casCompileAttempted_ = false;
    casDisabledFallback_ = false;
    lastPresentTickMs_ = 0;
    lastSnapshotTickMs_ = 0;
    lastFrameNv12_.Reset();
    lastFrameCpuBgra_.clear();
    swBgraTex_.Reset();
    cpuUploadNv12_.Reset();
    gpuCopyNv12_.Reset();
    videoProcessor_.Reset();
    vpEnum_.Reset();
    swapChain_.Reset();
    videoContext_.Reset();
    videoDevice_.Reset();
    context_.Reset();
    device_.Reset();
    caps_ = GpuCapabilities{};
    vpSrcW_ = 0;
    vpSrcH_ = 0;
    vpDstW_ = 0;
    vpDstH_ = 0;
    gpuCopyW_ = 0;
    gpuCopyH_ = 0;
    cpuUploadW_ = 0;
    cpuUploadH_ = 0;
    swBgraW_ = 0;
    swBgraH_ = 0;
    lastFrameTexW_ = 0;
    lastFrameTexH_ = 0;
    lastFrameVisW_ = 0;
    lastFrameVisH_ = 0;
    hasLastFrame_ = false;
    hwVpFailedFallback_ = false;
    allowTearing_ = false;
}

static void ConvertNv12Bt709StudioToBgra(
    const uint8_t* yPlane, uint32_t yPitch,
    const uint8_t* uvPlane, uint32_t uvPitch,
    uint32_t w, uint32_t h,
    std::vector<uint8_t>& outBgra);

RECT D3D11Renderer::ComputeAspectFitRect(uint32_t srcW, uint32_t srcH, uint32_t dstW, uint32_t dstH) {
    RECT r = { 0, 0, static_cast<LONG>(dstW), static_cast<LONG>(dstH) };
    if (srcW == 0 || srcH == 0 || dstW == 0 || dstH == 0) return r;
    double scaleX = static_cast<double>(dstW) / static_cast<double>(srcW);
    double scaleY = static_cast<double>(dstH) / static_cast<double>(srcH);
    double s = (scaleX < scaleY) ? scaleX : scaleY;
    LONG fitW = static_cast<LONG>(srcW * s + 0.5);
    LONG fitH = static_cast<LONG>(srcH * s + 0.5);
    if (fitW < 1) fitW = 1;
    if (fitH < 1) fitH = 1;
    if (fitW > static_cast<LONG>(dstW)) fitW = static_cast<LONG>(dstW);
    if (fitH > static_cast<LONG>(dstH)) fitH = static_cast<LONG>(dstH);
    r.left = (static_cast<LONG>(dstW) - fitW) / 2;
    r.top = (static_cast<LONG>(dstH) - fitH) / 2;
    r.right = r.left + fitW;
    r.bottom = r.top + fitH;
    return r;
}

void D3D11Renderer::UpdateCachedViewportRectLocked() {
    RECT r = { 0, 0, static_cast<LONG>(swapW_), static_cast<LONG>(swapH_) };
    if (scaleMode_ == 2) {
        r = { 0, 0, static_cast<LONG>(swapW_), static_cast<LONG>(swapH_) };
    } else if (scaleMode_ == 1) {
        r = ComputeAspectFitRect(videoW_, videoH_, swapW_, swapH_);
    } else {
        LONG left = (static_cast<LONG>(swapW_) - static_cast<LONG>(videoW_)) / 2;
        LONG top = (static_cast<LONG>(swapH_) - static_cast<LONG>(videoH_)) / 2;
        r = { left, top, left + static_cast<LONG>(videoW_), top + static_cast<LONG>(videoH_) };
    }
    cachedVpLeft_.store(r.left, std::memory_order_relaxed);
    cachedVpTop_.store(r.top, std::memory_order_relaxed);
    cachedVpRight_.store(r.right, std::memory_order_relaxed);
    cachedVpBottom_.store(r.bottom, std::memory_order_relaxed);
    cachedScaleMode_.store(scaleMode_, std::memory_order_release);
}

void D3D11Renderer::InvalidateInputViewCache() {
    std::lock_guard<std::mutex> lock(mutex_);
    cachedInViews_.clear();
    cachedInViewsVpEnum_ = nullptr;
    gpuCopyInView_.Reset();
    gpuCopyInViewVpEnum_ = nullptr;
}

void D3D11Renderer::SetVideoSourceDimensions(uint32_t videoW, uint32_t videoH) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (videoW > 0 && videoH > 0) {
        videoW_ = videoW;
        videoH_ = videoH;
        UpdateCachedViewportRectLocked();
    }
}

void D3D11Renderer::SetAspectFit(bool fit) {
    std::lock_guard<std::mutex> lock(mutex_);
    scaleMode_ = fit ? 1 : 0;
    UpdateCachedViewportRectLocked();
}

bool D3D11Renderer::IsAspectFit() const {
    return cachedScaleMode_.load(std::memory_order_acquire) != 0;
}

void D3D11Renderer::SetScaleMode(int scaleMode) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (scaleMode < 0 || scaleMode > 2) scaleMode = 1;
    scaleMode_ = scaleMode;
    UpdateCachedViewportRectLocked();
}

int D3D11Renderer::ScaleMode() const {
    return cachedScaleMode_.load(std::memory_order_acquire);
}

void D3D11Renderer::SetSharpnessPercent(int sharpnessPct) {
    if (sharpnessPct < 0) sharpnessPct = 0;
    if (sharpnessPct > 100) sharpnessPct = 100;
    sharpnessPct_.store(sharpnessPct, std::memory_order_release);
}

int D3D11Renderer::SharpnessPercent() const {
    return sharpnessPct_.load(std::memory_order_acquire);
}

RECT D3D11Renderer::GetVideoViewportRect() const {
    // Lock-free atomic read: UI thread WM_MOUSEMOVE NEVER contends with video Present()!
    (void)cachedScaleMode_.load(std::memory_order_acquire);
    RECT r = {
        cachedVpLeft_.load(std::memory_order_relaxed),
        cachedVpTop_.load(std::memory_order_relaxed),
        cachedVpRight_.load(std::memory_order_relaxed),
        cachedVpBottom_.load(std::memory_order_relaxed)
    };
    return r;
}

bool D3D11Renderer::InitializeDevice(bool allowWarpFallback, std::string& outError, bool forceWarp) {
    std::lock_guard<std::mutex> lock(mutex_);
    allowWarpFallback_ = allowWarpFallback;
    return InitializeDeviceLocked(allowWarpFallback, outError, forceWarp);
}

bool D3D11Renderer::InitializeDeviceLocked(bool allowWarpFallback, std::string& outError, bool forceWarp) {
    ResetResourcesLocked();

    const D3D_FEATURE_LEVEL levels[] = {
        D3D_FEATURE_LEVEL_11_1,
        D3D_FEATURE_LEVEL_11_0,
        D3D_FEATURE_LEVEL_10_1,
        D3D_FEATURE_LEVEL_10_0
    };

    HRESULT hr = E_FAIL;
    if (!forceWarp) {
        UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT;
        hr = D3D11CreateDevice(
            nullptr,
            D3D_DRIVER_TYPE_HARDWARE,
            nullptr,
            flags,
            levels,
            static_cast<UINT>(sizeof(levels) / sizeof(levels[0])),
            D3D11_SDK_VERSION,
            device_.ReleaseAndGetAddressOf(),
            &caps_.featureLevel,
            context_.ReleaseAndGetAddressOf());
    }

    if (FAILED(hr) && (allowWarpFallback || forceWarp)) {
        caps_.isSoftwareWarp = true;
        UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
        hr = D3D11CreateDevice(
            nullptr,
            D3D_DRIVER_TYPE_WARP,
            nullptr,
            flags,
            levels,
            static_cast<UINT>(sizeof(levels) / sizeof(levels[0])),
            D3D11_SDK_VERSION,
            device_.ReleaseAndGetAddressOf(),
            &caps_.featureLevel,
            context_.ReleaseAndGetAddressOf());
    }

    if (FAILED(hr)) {
        outError = FormatHr("D3D11CreateDevice failed", hr);
        return false;
    }

    Microsoft::WRL::ComPtr<ID3D10Multithread> mt;
    if (SUCCEEDED(device_.As(&mt)) && mt) {
        mt->SetMultithreadProtected(TRUE);
    }

    Microsoft::WRL::ComPtr<IDXGIDevice> dxgiDev;
    if (SUCCEEDED(device_.As(&dxgiDev)) && dxgiDev) {
        Microsoft::WRL::ComPtr<IDXGIAdapter> adapter;
        if (SUCCEEDED(dxgiDev->GetAdapter(adapter.GetAddressOf())) && adapter) {
            Microsoft::WRL::ComPtr<IDXGIAdapter1> adapter1;
            if (SUCCEEDED(adapter.As(&adapter1)) && adapter1) {
                DXGI_ADAPTER_DESC1 desc = {};
                if (SUCCEEDED(adapter1->GetDesc1(&desc))) {
                    caps_.adapterName = WideToUtf8(desc.Description);
                    caps_.vendorId = desc.VendorId;
                    caps_.deviceId = desc.DeviceId;
                    if ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0 || desc.VendorId == 0x1414) {
                        caps_.isSoftwareWarp = true;
                    }
                }
            }
        }
    }

    if (!forceWarp && SUCCEEDED(device_.As(&videoDevice_)) && SUCCEEDED(context_.As(&videoContext_))) {
        caps_.hasVideoDevice = true;
        std::string vpErr;
        if (EnsureVideoProcessorLocked(1920, 1080, 1920, 1080, vpErr)) {
            caps_.supportsNv12ToBgra = true;
        }
    }

    return true;
}

bool D3D11Renderer::AttachToHwnd(HWND targetHwnd, uint32_t width, uint32_t height, std::string& outError) {
    std::lock_guard<std::mutex> lock(mutex_);
    attachedHwnd_ = targetHwnd;
    return AttachToHwndLocked(targetHwnd, width, height, outError);
}

bool D3D11Renderer::AttachToHwndLocked(HWND targetHwnd, uint32_t width, uint32_t height, std::string& outError) {
    if (!device_) {
        outError = "D3D11 device not initialized";
        return false;
    }
    if (!targetHwnd || !IsWindow(targetHwnd)) {
        outError = "Invalid target HWND";
        return false;
    }

    Microsoft::WRL::ComPtr<IDXGIDevice1> dxgiDev;
    HRESULT hr = device_.As(&dxgiDev);
    if (FAILED(hr)) { outError = FormatHr("QI IDXGIDevice1 failed", hr); return false; }
    // Reduce D3D11 GPU command queue from default 3 frames down to 1 frame (saves ~33-50ms display lag)
    dxgiDev->SetMaximumFrameLatency(1);

    Microsoft::WRL::ComPtr<IDXGIAdapter> adapter;
    hr = dxgiDev->GetAdapter(adapter.GetAddressOf());
    if (FAILED(hr)) { outError = FormatHr("GetAdapter failed", hr); return false; }

    Microsoft::WRL::ComPtr<IDXGIFactory2> factory;
    hr = adapter->GetParent(IID_PPV_ARGS(factory.GetAddressOf()));
    if (FAILED(hr)) { outError = FormatHr("GetParent IDXGIFactory2 failed", hr); return false; }

    BOOL tearingSupported = FALSE;
    Microsoft::WRL::ComPtr<IDXGIFactory5> factory5;
    if (SUCCEEDED(factory.As(&factory5)) && factory5) {
        if (FAILED(factory5->CheckFeatureSupport(DXGI_FEATURE_PRESENT_ALLOW_TEARING, &tearingSupported, sizeof(tearingSupported)))) {
            tearingSupported = FALSE;
        }
    }

    DXGI_SWAP_CHAIN_DESC1 scDesc = {};
    scDesc.Width = width > 0 ? width : 1280;
    scDesc.Height = height > 0 ? height : 720;
    scDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    scDesc.SampleDesc.Count = 1;
    scDesc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    scDesc.BufferCount = 3;
    scDesc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
    scDesc.Scaling = DXGI_SCALING_STRETCH;
    scDesc.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
    scDesc.Flags = tearingSupported ? DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0u;

    allowTearing_ = false;
    cachedOutViews_.clear();
    cachedOutViewsVpEnum_ = nullptr;
    hr = factory->CreateSwapChainForHwnd(device_.Get(), targetHwnd, &scDesc, nullptr, nullptr, swapChain_.ReleaseAndGetAddressOf());
    if (FAILED(hr) && scDesc.Flags != 0u) {
        scDesc.Flags = 0u;
        hr = factory->CreateSwapChainForHwnd(device_.Get(), targetHwnd, &scDesc, nullptr, nullptr, swapChain_.ReleaseAndGetAddressOf());
    }
    if (FAILED(hr)) {
        scDesc.BufferCount = 2;
        scDesc.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
        scDesc.Scaling = DXGI_SCALING_NONE;
        scDesc.Flags = 0u;
        hr = factory->CreateSwapChainForHwnd(device_.Get(), targetHwnd, &scDesc, nullptr, nullptr, swapChain_.ReleaseAndGetAddressOf());
    } else if (scDesc.SwapEffect == DXGI_SWAP_EFFECT_FLIP_DISCARD && (scDesc.Flags & DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING) != 0u) {
        allowTearing_ = true;
    }
    if (FAILED(hr)) {
        outError = FormatHr("CreateSwapChainForHwnd failed", hr);
        return false;
    }

    factory->MakeWindowAssociation(targetHwnd, DXGI_MWA_NO_ALT_ENTER);
    swapW_ = scDesc.Width;
    swapH_ = scDesc.Height;
    UpdateCachedViewportRectLocked();
    return true;
}

bool D3D11Renderer::ResizeSwapChain(uint32_t width, uint32_t height, std::string& outError) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!swapChain_ || width == 0 || height == 0) return true;
    if (swapW_ == width && swapH_ == height) return true;

    bool hadCachedViews = !cachedOutViews_.empty() || !cachedInViews_.empty() ||
                          (gpuCopyInView_ != nullptr) || (casSceneTex_ != nullptr) || !cachedBackBufferRtvs_.empty();
    cachedOutViews_.clear();
    cachedOutViewsVpEnum_ = nullptr;
    cachedInViews_.clear();
    cachedInViewsVpEnum_ = nullptr;
    gpuCopyInView_.Reset();
    gpuCopyInViewVpEnum_ = nullptr;
    ResetCasSurfaceResourcesLocked();
    context_->ClearState();
    if (hadCachedViews) {
        context_->Flush();
    }
    UINT flags = allowTearing_ ? DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0u;
    HRESULT hr = swapChain_->ResizeBuffers(0, width, height, DXGI_FORMAT_UNKNOWN, flags);
    if (FAILED(hr) && flags != 0u) {
        allowTearing_ = false;
        hr = swapChain_->ResizeBuffers(0, width, height, DXGI_FORMAT_UNKNOWN, 0);
    }
    if (FAILED(hr)) {
        outError = FormatHr("ResizeBuffers failed", hr);
        return false;
    }
    swapW_ = width;
    swapH_ = height;
    UpdateCachedViewportRectLocked();
    return true;
}

bool D3D11Renderer::EnsureVideoProcessor(uint32_t srcW, uint32_t srcH, uint32_t dstW, uint32_t dstH, std::string& outError) {
    std::lock_guard<std::mutex> lock(mutex_);
    return EnsureVideoProcessorLocked(srcW, srcH, dstW, dstH, outError);
}

bool D3D11Renderer::EnsureVideoProcessorLocked(uint32_t srcW, uint32_t srcH, uint32_t dstW, uint32_t dstH, std::string& outError) {
    if (!videoDevice_ || !videoContext_) {
        outError = "ID3D11VideoDevice unavailable";
        return false;
    }
    if (videoProcessor_ && vpEnum_ && vpSrcW_ == srcW && vpSrcH_ == srcH && vpDstW_ == dstW && vpDstH_ == dstH) {
        return true;
    }

    D3D11_VIDEO_PROCESSOR_CONTENT_DESC desc = {};
    desc.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
    desc.InputWidth = srcW;
    desc.InputHeight = srcH;
    desc.OutputWidth = dstW;
    desc.OutputHeight = dstH;
    desc.Usage = D3D11_VIDEO_USAGE_OPTIMAL_QUALITY;

    cachedOutViews_.clear();
    cachedOutViewsVpEnum_ = nullptr;
    cachedInViews_.clear();
    cachedInViewsVpEnum_ = nullptr;
    gpuCopyInView_.Reset();
    gpuCopyInViewVpEnum_ = nullptr;
    casSceneOutView_.Reset();
    casSceneOutViewVpEnum_ = nullptr;
    HRESULT hr = videoDevice_->CreateVideoProcessorEnumerator(&desc, vpEnum_.ReleaseAndGetAddressOf());
    if (FAILED(hr)) {
        desc.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
        hr = videoDevice_->CreateVideoProcessorEnumerator(&desc, vpEnum_.ReleaseAndGetAddressOf());
    }
    if (FAILED(hr)) {
        outError = FormatHr("CreateVideoProcessorEnumerator failed", hr);
        return false;
    }

    UINT supportFlags = 0;
    hr = vpEnum_->CheckVideoProcessorFormat(DXGI_FORMAT_NV12, &supportFlags);
    if (FAILED(hr) || (supportFlags & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT) == 0) {
        outError = "GPU VideoProcessor does not report NV12 input support";
        return false;
    }

    hr = videoDevice_->CreateVideoProcessor(vpEnum_.Get(), 0, videoProcessor_.ReleaseAndGetAddressOf());
    if (FAILED(hr)) {
        outError = FormatHr("CreateVideoProcessor failed", hr);
        return false;
    }

    D3D11_VIDEO_COLOR black = {};
    black.RGBA.R = 0.04f;
    black.RGBA.G = 0.06f;
    black.RGBA.B = 0.09f;
    black.RGBA.A = 1.0f;
    videoContext_->VideoProcessorSetOutputBackgroundColor(videoProcessor_.Get(), FALSE, &black);

    D3D11_VIDEO_PROCESSOR_COLOR_SPACE inCs = {};
    inCs.Usage = 0; // Playback
    inCs.RGB_Range = 0; // Full range
    inCs.YCbCr_Matrix = 1; // BT.709 (matches COLORSPACE_REC_709)
    inCs.YCbCr_xvYCC = 0;
    inCs.Nominal_Range = 1; // Studio 16-235 (matches COLOR_RANGE_LIMITED)
    videoContext_->VideoProcessorSetStreamColorSpace(videoProcessor_.Get(), 0, &inCs);

    D3D11_VIDEO_PROCESSOR_COLOR_SPACE outCs = {};
    outCs.Usage = 0;
    outCs.RGB_Range = 0; // Full range RGB output to swapchain
    outCs.Nominal_Range = 2; // 0-255
    videoContext_->VideoProcessorSetOutputColorSpace(videoProcessor_.Get(), &outCs);
    videoContext_->VideoProcessorSetStreamAutoProcessingMode(videoProcessor_.Get(), 0, FALSE);

    vpSrcW_ = srcW;
    vpSrcH_ = srcH;
    vpDstW_ = dstW;
    vpDstH_ = dstH;
    return true;
}

bool D3D11Renderer::EnsureCasResourcesLocked(uint32_t w, uint32_t h) {
    if (caps_.isSoftwareWarp || casDisabledFallback_ || !device_ || !context_ || !videoDevice_ || !vpEnum_ || w == 0 || h == 0) {
        return false;
    }
    if (!casCompileAttempted_) {
        casCompileAttempted_ = true;
        FnD3DCompile compileProc = LoadD3DCompileProc();
        if (!compileProc) {
            casDisabledFallback_ = true;
            return false;
        }
        Microsoft::WRL::ComPtr<ID3DBlob> vsBlob;
        Microsoft::WRL::ComPtr<ID3DBlob> psBlob;
        Microsoft::WRL::ComPtr<ID3DBlob> errBlob;
        const SIZE_T srcLen = sizeof(kCasShaderHlsl) - 1u;
        HRESULT hrVs = compileProc(kCasShaderHlsl, srcLen, "cas.hlsl", nullptr, nullptr, "VSMain", "vs_4_0", 1u << 15, 0, vsBlob.GetAddressOf(), errBlob.ReleaseAndGetAddressOf());
        HRESULT hrPs = compileProc(kCasShaderHlsl, srcLen, "cas.hlsl", nullptr, nullptr, "PSMain", "ps_4_0", 1u << 15, 0, psBlob.GetAddressOf(), errBlob.ReleaseAndGetAddressOf());
        if (FAILED(hrVs) || FAILED(hrPs) || !vsBlob || !psBlob ||
            FAILED(device_->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, casVs_.ReleaseAndGetAddressOf())) ||
            FAILED(device_->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, casPs_.ReleaseAndGetAddressOf()))) {
            casDisabledFallback_ = true;
            return false;
        }
        D3D11_BUFFER_DESC cbDesc = {};
        cbDesc.ByteWidth = sizeof(CasConstantBuffer);
        cbDesc.Usage = D3D11_USAGE_DEFAULT;
        cbDesc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        if (FAILED(device_->CreateBuffer(&cbDesc, nullptr, casCb_.ReleaseAndGetAddressOf()))) {
            casDisabledFallback_ = true;
            return false;
        }
        D3D11_RASTERIZER_DESC rsDesc = {};
        rsDesc.FillMode = D3D11_FILL_SOLID;
        rsDesc.CullMode = D3D11_CULL_NONE;
        rsDesc.DepthClipEnable = FALSE;
        if (FAILED(device_->CreateRasterizerState(&rsDesc, casRs_.ReleaseAndGetAddressOf()))) {
            casDisabledFallback_ = true;
            return false;
        }
    }
    if (!casVs_ || !casPs_ || !casCb_ || !casRs_) {
        return false;
    }
    if (!casSceneTex_ || !casSceneSrv_ || !casSceneOutView_ ||
        casTexW_ != w || casTexH_ != h || casSceneOutViewVpEnum_ != vpEnum_.Get()) {
        casSceneOutView_.Reset();
        casSceneOutViewVpEnum_ = nullptr;
        casSceneSrv_.Reset();
        casSceneTex_.Reset();
        casTexW_ = 0;
        casTexH_ = 0;

        D3D11_TEXTURE2D_DESC td = {};
        td.Width = w;
        td.Height = h;
        td.MipLevels = 1;
        td.ArraySize = 1;
        td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        td.SampleDesc.Count = 1;
        td.Usage = D3D11_USAGE_DEFAULT;
        td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        if (FAILED(device_->CreateTexture2D(&td, nullptr, casSceneTex_.GetAddressOf())) || !casSceneTex_) {
            casDisabledFallback_ = true;
            return false;
        }
        if (FAILED(device_->CreateShaderResourceView(casSceneTex_.Get(), nullptr, casSceneSrv_.GetAddressOf())) || !casSceneSrv_) {
            ResetCasSurfaceResourcesLocked();
            casDisabledFallback_ = true;
            return false;
        }
        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC outDesc = {};
        outDesc.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
        if (FAILED(videoDevice_->CreateVideoProcessorOutputView(casSceneTex_.Get(), vpEnum_.Get(), &outDesc, casSceneOutView_.GetAddressOf())) || !casSceneOutView_) {
            ResetCasSurfaceResourcesLocked();
            casDisabledFallback_ = true;
            return false;
        }
        casSceneOutViewVpEnum_ = vpEnum_.Get();
        casTexW_ = w;
        casTexH_ = h;
    }
    return true;
}

bool D3D11Renderer::PresentNv12Texture(ID3D11Texture2D* nv12Tex, uint32_t subresourceIndex, std::string& outError) {
    return PresentNv12Texture(nv12Tex, subresourceIndex, 0, 0, outError);
}

bool D3D11Renderer::PresentNv12Texture(ID3D11Texture2D* nv12Tex, uint32_t subresourceIndex,
                                       uint32_t visibleWidth, uint32_t visibleHeight, std::string& outError) {
    std::lock_guard<std::mutex> lock(mutex_);
    return PresentNv12TextureLocked(nv12Tex, subresourceIndex, visibleWidth, visibleHeight, outError);
}

bool D3D11Renderer::PresentNv12CpuSoftwareLocked(const uint8_t* yPlane, uint32_t yPitch,
                                                 const uint8_t* uvPlane, uint32_t uvPitch,
                                                 uint32_t visW, uint32_t visH, std::string& outError) {
    if (!device_ || !context_ || !swapChain_ || !yPlane || !uvPlane || visW == 0 || visH == 0 || swapW_ == 0 || swapH_ == 0) {
        outError = "Software NV12 presentation not ready";
        return false;
    }

    if (videoW_ != visW || videoH_ != visH) {
        videoW_ = visW;
        videoH_ = visH;
        UpdateCachedViewportRectLocked();
    }

    ConvertNv12Bt709StudioToBgra(yPlane, yPitch, uvPlane, uvPitch, visW, visH, lastFrameCpuBgra_);
    lastFrameNv12_.Reset();
    lastFrameTexW_ = 0;
    lastFrameTexH_ = 0;
    lastFrameVisW_ = visW;
    lastFrameVisH_ = visH;
    hasLastFrame_ = true;

    Microsoft::WRL::ComPtr<ID3D11Texture2D> backBuffer;
    HRESULT hr = swapChain_->GetBuffer(0, IID_PPV_ARGS(backBuffer.GetAddressOf()));
    if (FAILED(hr)) {
        outError = FormatHr("GetBuffer failed", hr);
        return false;
    }

    if (!swBgraTex_ || swBgraW_ != swapW_ || swBgraH_ != swapH_) {
        swBgraTex_.Reset();
        swBgraW_ = 0;
        swBgraH_ = 0;
        D3D11_TEXTURE2D_DESC sd = {};
        sd.Width = swapW_;
        sd.Height = swapH_;
        sd.MipLevels = 1;
        sd.ArraySize = 1;
        sd.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        sd.SampleDesc.Count = 1;
        sd.Usage = D3D11_USAGE_STAGING;
        sd.BindFlags = 0;
        sd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
        hr = device_->CreateTexture2D(&sd, nullptr, swBgraTex_.GetAddressOf());
        if (FAILED(hr) || !swBgraTex_) {
            outError = FormatHr("CreateTexture2D software BGRA staging failed", hr);
            return false;
        }
        swBgraW_ = swapW_;
        swBgraH_ = swapH_;
    }

    D3D11_MAPPED_SUBRESOURCE mapped = {};
    hr = context_->Map(swBgraTex_.Get(), 0, D3D11_MAP_WRITE, 0, &mapped);
    if (FAILED(hr)) {
        outError = FormatHr("Map software BGRA staging failed", hr);
        return false;
    }

    RECT srcRect = { 0, 0, static_cast<LONG>(visW), static_cast<LONG>(visH) };
    RECT dstRect = {};
    if (scaleMode_ == 2) {
        dstRect = { 0, 0, static_cast<LONG>(swapW_), static_cast<LONG>(swapH_) };
    } else if (scaleMode_ == 1) {
        dstRect = ComputeAspectFitRect(visW, visH, swapW_, swapH_);
    } else {
        LONG drawW = static_cast<LONG>(visW < swapW_ ? visW : swapW_);
        LONG drawH = static_cast<LONG>(visH < swapH_ ? visH : swapH_);
        LONG srcX = (static_cast<LONG>(visW) - drawW) / 2;
        LONG srcY = (static_cast<LONG>(visH) - drawH) / 2;
        LONG dstX = (static_cast<LONG>(swapW_) - drawW) / 2;
        LONG dstY = (static_cast<LONG>(swapH_) - drawH) / 2;
        srcRect = { srcX, srcY, srcX + drawW, srcY + drawH };
        dstRect = { dstX, dstY, dstX + drawW, dstY + drawH };
    }

    const uint32_t dstLeft = dstRect.left > 0 ? static_cast<uint32_t>(dstRect.left) : 0u;
    const uint32_t dstTop = dstRect.top > 0 ? static_cast<uint32_t>(dstRect.top) : 0u;
    const uint32_t dstRight = (dstRect.right > 0 && static_cast<uint32_t>(dstRect.right) <= swapW_)
        ? static_cast<uint32_t>(dstRect.right) : swapW_;
    const uint32_t dstBottom = (dstRect.bottom > 0 && static_cast<uint32_t>(dstRect.bottom) <= swapH_)
        ? static_cast<uint32_t>(dstRect.bottom) : swapH_;
    const uint32_t dstDrawW = dstRight > dstLeft ? (dstRight - dstLeft) : 0u;
    const uint32_t dstDrawH = dstBottom > dstTop ? (dstBottom - dstTop) : 0u;

    const uint32_t srcLeft = srcRect.left > 0 ? static_cast<uint32_t>(srcRect.left) : 0u;
    const uint32_t srcTop = srcRect.top > 0 ? static_cast<uint32_t>(srcRect.top) : 0u;
    const uint32_t srcRight = (srcRect.right > 0 && static_cast<uint32_t>(srcRect.right) <= visW)
        ? static_cast<uint32_t>(srcRect.right) : visW;
    const uint32_t srcBottom = (srcRect.bottom > 0 && static_cast<uint32_t>(srcRect.bottom) <= visH)
        ? static_cast<uint32_t>(srcRect.bottom) : visH;
    const uint32_t srcDrawW = srcRight > srcLeft ? (srcRight - srcLeft) : visW;
    const uint32_t srcDrawH = srcBottom > srcTop ? (srcBottom - srcTop) : visH;

    const bool fullCover = (dstLeft == 0u && dstTop == 0u && dstRight == swapW_ && dstBottom == swapH_);
    const uint32_t bgPixel = 0xFF0A0F17u; // BGRA: {23, 15, 10, 255}
    uint8_t* dstBase = static_cast<uint8_t*>(mapped.pData);
    const uint32_t* srcBase = reinterpret_cast<const uint32_t*>(lastFrameCpuBgra_.data());

    if (!fullCover) {
        for (uint32_t y = 0; y < swapH_; ++y) {
            uint32_t* row = reinterpret_cast<uint32_t*>(dstBase + static_cast<size_t>(y) * mapped.RowPitch);
            for (uint32_t x = 0; x < swapW_; ++x) {
                row[x] = bgPixel;
            }
        }
    }

    if (dstDrawW > 0 && dstDrawH > 0) {
        for (uint32_t dy = 0; dy < dstDrawH; ++dy) {
            uint32_t sy = srcTop + static_cast<uint32_t>((static_cast<uint64_t>(dy) * srcDrawH) / dstDrawH);
            if (sy >= visH) sy = visH - 1u;
            const uint32_t* srcRow = srcBase + static_cast<size_t>(sy) * visW;
            uint32_t* dstRow = reinterpret_cast<uint32_t*>(dstBase + static_cast<size_t>(dstTop + dy) * mapped.RowPitch);
            if (srcDrawW == dstDrawW) {
                std::memcpy(dstRow + dstLeft, srcRow + srcLeft, static_cast<size_t>(dstDrawW) * 4u);
            } else {
                for (uint32_t dx = 0; dx < dstDrawW; ++dx) {
                    uint32_t sx = srcLeft + static_cast<uint32_t>((static_cast<uint64_t>(dx) * srcDrawW) / dstDrawW);
                    if (sx >= visW) sx = visW - 1u;
                    dstRow[dstLeft + dx] = srcRow[sx];
                }
            }
        }
    }

    context_->Unmap(swBgraTex_.Get(), 0);
    context_->CopyResource(backBuffer.Get(), swBgraTex_.Get());
    UINT presentFlags = allowTearing_ ? DXGI_PRESENT_ALLOW_TEARING : 0u;
    hr = swapChain_->Present(0, presentFlags);
    if (hr == DXGI_ERROR_INVALID_CALL && allowTearing_) {
        allowTearing_ = false;
        hr = swapChain_->Present(0, 0);
    }
    if (FAILED(hr)) {
        outError = FormatHr("Present failed", hr);
        return false;
    }
    return true;
}

bool D3D11Renderer::PresentNv12TextureLocked(ID3D11Texture2D* nv12Tex, uint32_t subresourceIndex,
                                             uint32_t visibleWidth, uint32_t visibleHeight, std::string& outError) {
    if (!swapChain_ || !nv12Tex || !device_ || !context_) {
        outError = "Renderer not ready for NV12 presentation";
        return false;
    }

    D3D11_TEXTURE2D_DESC srcDesc = {};
    nv12Tex->GetDesc(&srcDesc);
    uint32_t visW = (visibleWidth > 0 && visibleWidth <= srcDesc.Width) ? visibleWidth : srcDesc.Width;
    uint32_t visH = (visibleHeight > 0 && visibleHeight <= srcDesc.Height) ? visibleHeight : srcDesc.Height;
    if (videoW_ != visW || videoH_ != visH) {
        videoW_ = visW;
        videoH_ = visH;
        UpdateCachedViewportRectLocked();
    }

    std::string vpErr;
    const bool vpReady = !hwVpFailedFallback_ && videoDevice_ && videoContext_ &&
                         EnsureVideoProcessorLocked(srcDesc.Width, srcDesc.Height, swapW_, swapH_, vpErr);
    if (!vpReady) {
        if (!PresentNv12TextureViaSoftwareStagingLocked(nv12Tex, subresourceIndex, srcDesc, visW, visH, outError)) {
            if (outError.empty() && !vpErr.empty()) outError = vpErr;
            return false;
        }
        return true;
    }

    RECT srcRect = { 0, 0, static_cast<LONG>(visW), static_cast<LONG>(visH) };
    RECT dstRect = {};
    if (scaleMode_ == 2) {
        // SuperFill: fill entire swapchain edge-to-edge (zero top/bottom/side black bars)
        dstRect = { 0, 0, static_cast<LONG>(swapW_), static_cast<LONG>(swapH_) };
    } else if (scaleMode_ == 1) {
        dstRect = ComputeAspectFitRect(visW, visH, swapW_, swapH_);
    } else {
        // 1:1 pixel mapping centered in swapchain (crop symmetrically if window is smaller than stream)
        LONG drawW = static_cast<LONG>(visW < swapW_ ? visW : swapW_);
        LONG drawH = static_cast<LONG>(visH < swapH_ ? visH : swapH_);
        LONG srcX = (static_cast<LONG>(visW) - drawW) / 2;
        LONG srcY = (static_cast<LONG>(visH) - drawH) / 2;
        LONG dstX = (static_cast<LONG>(swapW_) - drawW) / 2;
        LONG dstY = (static_cast<LONG>(swapH_) - drawH) / 2;
        srcRect = { srcX, srcY, srcX + drawW, srcY + drawH };
        dstRect = { dstX, dstY, dstX + drawW, dstY + drawH };
    }
    RECT targetRect = { 0, 0, static_cast<LONG>(swapW_), static_cast<LONG>(swapH_) };
    videoContext_->VideoProcessorSetStreamSourceRect(videoProcessor_.Get(), 0, TRUE, &srcRect);
    videoContext_->VideoProcessorSetStreamDestRect(videoProcessor_.Get(), 0, TRUE, &dstRect);
    videoContext_->VideoProcessorSetOutputTargetRect(videoProcessor_.Get(), TRUE, &targetRect);

    auto trySoftwareFallbackOnVpFailure = [&](const char* stage, HRESULT failHr) -> bool {
        cachedInViews_.clear();
        cachedInViewsVpEnum_ = nullptr;
        gpuCopyInView_.Reset();
        gpuCopyInViewVpEnum_ = nullptr;
        if (SUCCEEDED(device_->GetDeviceRemovedReason())) {
            hwVpFailedFallback_ = true;
            videoProcessor_.Reset();
            vpEnum_.Reset();
            std::string swErr;
            if (PresentNv12TextureViaSoftwareStagingLocked(nv12Tex, subresourceIndex, srcDesc, visW, visH, swErr)) {
                return true;
            }
            outError = swErr.empty() ? FormatHr(stage, failHr) : swErr;
            return false;
        }
        outError = FormatHr(stage, failHr);
        return false;
    };

    Microsoft::WRL::ComPtr<ID3D11Texture2D> backBuffer;
    HRESULT hr = swapChain_->GetBuffer(0, IID_PPV_ARGS(backBuffer.GetAddressOf()));
    if (FAILED(hr)) { outError = FormatHr("GetBuffer failed", hr); return false; }

    if (cachedInViewsVpEnum_ != vpEnum_.Get()) {
        cachedInViews_.clear();
        cachedInViewsVpEnum_ = vpEnum_.Get();
    }
    if (gpuCopyInViewVpEnum_ != vpEnum_.Get()) {
        gpuCopyInView_.Reset();
        gpuCopyInViewVpEnum_ = vpEnum_.Get();
    }

    Microsoft::WRL::ComPtr<ID3D11VideoProcessorInputView> tempInView;
    ID3D11VideoProcessorInputView* inViewPtr = nullptr;
    const bool cacheableArray = (srcDesc.ArraySize > 1u);
    if (cacheableArray) {
        for (size_t i = 0; i < cachedInViews_.size(); ++i) {
            if (cachedInViews_[i].texRaw == nv12Tex && cachedInViews_[i].arraySlice == subresourceIndex) {
                inViewPtr = cachedInViews_[i].inView.Get();
                break;
            }
        }
    }

    if (!inViewPtr) {
        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC inDesc = {};
        inDesc.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
        inDesc.Texture2D.ArraySlice = subresourceIndex;
        hr = videoDevice_->CreateVideoProcessorInputView(nv12Tex, vpEnum_.Get(), &inDesc, tempInView.GetAddressOf());
        if (SUCCEEDED(hr) && tempInView) {
            if (cacheableArray) {
                if (cachedInViews_.size() >= 32) {
                    cachedInViews_.clear();
                }
                cachedInViews_.push_back(CachedDecodedInView{ nv12Tex, subresourceIndex, tempInView });
            }
            inViewPtr = tempInView.Get();
        } else {
            // Fallback when NVIDIA/hybrid D3D11VA returns BIND_DECODER-only Texture2DArrays that reject direct VideoProcessor views
            if (!gpuCopyNv12_ || gpuCopyW_ != srcDesc.Width || gpuCopyH_ != srcDesc.Height) {
                gpuCopyInView_.Reset();
                gpuCopyNv12_.Reset();
                gpuCopyW_ = 0;
                gpuCopyH_ = 0;
                D3D11_TEXTURE2D_DESC cd = {};
                cd.Width = srcDesc.Width;
                cd.Height = srcDesc.Height;
                cd.MipLevels = 1;
                cd.ArraySize = 1;
                cd.Format = DXGI_FORMAT_NV12;
                cd.SampleDesc.Count = 1;
                cd.Usage = D3D11_USAGE_DEFAULT;
                const UINT bindTry[] = {
                    D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE,
                    D3D11_BIND_SHADER_RESOURCE,
                    D3D11_BIND_DECODER
                };
                for (UINT bf : bindTry) {
                    cd.BindFlags = bf;
                    if (SUCCEEDED(device_->CreateTexture2D(&cd, nullptr, gpuCopyNv12_.ReleaseAndGetAddressOf())) && gpuCopyNv12_) {
                        gpuCopyW_ = srcDesc.Width;
                        gpuCopyH_ = srcDesc.Height;
                        break;
                    }
                }
            }
            if (gpuCopyNv12_) {
                context_->CopySubresourceRegion(gpuCopyNv12_.Get(), 0, 0, 0, 0, nv12Tex, subresourceIndex, nullptr);
                if (!gpuCopyInView_) {
                    inDesc.Texture2D.ArraySlice = 0;
                    hr = videoDevice_->CreateVideoProcessorInputView(gpuCopyNv12_.Get(), vpEnum_.Get(), &inDesc, gpuCopyInView_.GetAddressOf());
                    if (SUCCEEDED(hr) && gpuCopyInView_) {
                        gpuCopyInViewVpEnum_ = vpEnum_.Get();
                    }
                } else {
                    hr = S_OK;
                }
                inViewPtr = gpuCopyInView_.Get();
            }
            if (!inViewPtr || FAILED(hr)) {
                return trySoftwareFallbackOnVpFailure("CreateVideoProcessorInputView failed", hr);
            }
        }
    }

    D3D11_VIDEO_PROCESSOR_STREAM stream = {};
    stream.Enable = TRUE;
    stream.pInputSurface = inViewPtr;

    const int sharpPct = std::max(0, std::min(100, sharpnessPct_.load(std::memory_order_acquire)));
    bool casDrawn = false;
    if (sharpPct > 0 && EnsureCasResourcesLocked(swapW_, swapH_)) {
        ID3D11RenderTargetView* bbRtvPtr = nullptr;
        for (size_t ri = 0; ri < cachedBackBufferRtvs_.size(); ++ri) {
            if (cachedBackBufferRtvs_[ri].backBufferRaw == backBuffer.Get()) {
                bbRtvPtr = cachedBackBufferRtvs_[ri].rtv.Get();
                break;
            }
        }
        if (!bbRtvPtr) {
            Microsoft::WRL::ComPtr<ID3D11RenderTargetView> createdRtv;
            if (SUCCEEDED(device_->CreateRenderTargetView(backBuffer.Get(), nullptr, createdRtv.GetAddressOf())) && createdRtv) {
                if (cachedBackBufferRtvs_.size() >= 8) cachedBackBufferRtvs_.clear();
                cachedBackBufferRtvs_.push_back(CachedBackBufferRtv{ backBuffer.Get(), createdRtv });
                bbRtvPtr = createdRtv.Get();
            }
        }
        if (bbRtvPtr) {
            ID3D11ShaderResourceView* nullSrv = nullptr;
            context_->PSSetShaderResources(0, 1, &nullSrv);
            HRESULT hrCasVp = videoContext_->VideoProcessorBlt(videoProcessor_.Get(), casSceneOutView_.Get(), 0, 1, &stream);
            if (SUCCEEDED(hrCasVp)) {
                const LONG dstW = dstRect.right - dstRect.left;
                const LONG dstH = dstRect.bottom - dstRect.top;
                const bool oneToOne = (dstW == static_cast<LONG>(visW)) && (dstH == static_cast<LONG>(visH));
                const bool downscaling = (dstW < static_cast<LONG>(visW)) || (dstH < static_cast<LONG>(visH));
                const float baseSharp = static_cast<float>(sharpPct) / 100.0f;
                CasConstantBuffer cb = {};
                cb.texW = static_cast<float>(swapW_);
                cb.texH = static_cast<float>(swapH_);
                cb.sharpness = oneToOne
                    ? baseSharp
                    : (downscaling ? std::min(0.60f, baseSharp * 1.10f) : std::min(0.65f, baseSharp * 1.15f));
                cb.pad0 = 0.0f;
                context_->UpdateSubresource(casCb_.Get(), 0, nullptr, &cb, 0, 0);

                D3D11_VIEWPORT vp = { 0.0f, 0.0f, static_cast<float>(swapW_), static_cast<float>(swapH_), 0.0f, 1.0f };
                context_->IASetInputLayout(nullptr);
                context_->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
                context_->RSSetState(casRs_.Get());
                context_->RSSetViewports(1, &vp);
                context_->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFFu);
                context_->OMSetDepthStencilState(nullptr, 0);
                context_->OMSetRenderTargets(1, &bbRtvPtr, nullptr);
                context_->VSSetShader(casVs_.Get(), nullptr, 0);
                context_->PSSetShader(casPs_.Get(), nullptr, 0);
                ID3D11Buffer* cbRaw = casCb_.Get();
                context_->PSSetConstantBuffers(0, 1, &cbRaw);
                ID3D11ShaderResourceView* srvRaw = casSceneSrv_.Get();
                context_->PSSetShaderResources(0, 1, &srvRaw);
                context_->Draw(3, 0);
                ID3D11RenderTargetView* nullRtv = nullptr;
                context_->OMSetRenderTargets(1, &nullRtv, nullptr);
                context_->PSSetShaderResources(0, 1, &nullSrv);
                casDrawn = true;
            } else {
                ResetCasSurfaceResourcesLocked();
                casDisabledFallback_ = true;
            }
        }
    }

    if (!casDrawn) {
        if (cachedOutViewsVpEnum_ != vpEnum_.Get()) {
            cachedOutViews_.clear();
            cachedOutViewsVpEnum_ = vpEnum_.Get();
        }
        ID3D11VideoProcessorOutputView* cachedOutViewPtr = nullptr;
        for (size_t vi = 0; vi < cachedOutViews_.size(); ++vi) {
            if (cachedOutViews_[vi].backBufferRaw == backBuffer.Get()) {
                cachedOutViewPtr = cachedOutViews_[vi].outView.Get();
                break;
            }
        }
        if (!cachedOutViewPtr) {
            D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC outDesc = {};
            outDesc.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
            Microsoft::WRL::ComPtr<ID3D11VideoProcessorOutputView> createdOutView;
            hr = videoDevice_->CreateVideoProcessorOutputView(backBuffer.Get(), vpEnum_.Get(), &outDesc, createdOutView.GetAddressOf());
            if (FAILED(hr)) {
                return trySoftwareFallbackOnVpFailure("CreateVideoProcessorOutputView failed", hr);
            }
            if (cachedOutViews_.size() >= 8) {
                cachedOutViews_.clear();
            }
            cachedOutViews_.push_back(CachedBackBufferOutView{ backBuffer.Get(), createdOutView });
            cachedOutViewPtr = createdOutView.Get();
        }

        hr = videoContext_->VideoProcessorBlt(videoProcessor_.Get(), cachedOutViewPtr, 0, 1, &stream);
        if (FAILED(hr)) {
            cachedOutViews_.clear();
            cachedInViews_.clear();
            gpuCopyInView_.Reset();
            return trySoftwareFallbackOnVpFailure("VideoProcessorBlt failed", hr);
        }
    }

    UINT presentFlags = allowTearing_ ? DXGI_PRESENT_ALLOW_TEARING : 0u;
    hr = swapChain_->Present(0, presentFlags);
    if (hr == DXGI_ERROR_INVALID_CALL && allowTearing_) {
        allowTearing_ = false;
        hr = swapChain_->Present(0, 0);
    }
    if (FAILED(hr)) { outError = FormatHr("Present failed", hr); return false; }

    // Retain the latest decoded NV12 texture for clean screenshots while avoiding frequent full-frame VRAM copies during active motion.
    uint64_t nowTick = GetTickCount64();
    uint64_t sincePrevPresent = (lastPresentTickMs_ > 0 && nowTick >= lastPresentTickMs_) ? (nowTick - lastPresentTickMs_) : 1000ULL;
    lastPresentTickMs_ = nowTick;
    bool sizeChanged = !hasLastFrame_ || lastFrameTexW_ != srcDesc.Width || lastFrameTexH_ != srcDesc.Height ||
                       lastFrameVisW_ != visW || lastFrameVisH_ != visH;
    bool needSnapshotCopy = sizeChanged ||
                            screenshotRequested_.exchange(false, std::memory_order_acq_rel) ||
                            (sincePrevPresent >= 120ULL) ||
                            (lastSnapshotTickMs_ == 0 || nowTick < lastSnapshotTickMs_ || (nowTick - lastSnapshotTickMs_) >= 2000ULL);
    if (needSnapshotCopy) {
        if (!lastFrameNv12_ || lastFrameTexW_ != srcDesc.Width || lastFrameTexH_ != srcDesc.Height) {
            lastFrameNv12_.Reset();
            lastFrameTexW_ = 0;
            lastFrameTexH_ = 0;
            D3D11_TEXTURE2D_DESC sd = {};
            sd.Width = srcDesc.Width;
            sd.Height = srcDesc.Height;
            sd.MipLevels = 1;
            sd.ArraySize = 1;
            sd.Format = DXGI_FORMAT_NV12;
            sd.SampleDesc.Count = 1;
            sd.Usage = D3D11_USAGE_DEFAULT;
            const UINT tryBinds[] = {
                D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE,
                D3D11_BIND_SHADER_RESOURCE,
                D3D11_BIND_DECODER,
                0u
            };
            for (UINT bf : tryBinds) {
                sd.BindFlags = bf;
                if (SUCCEEDED(device_->CreateTexture2D(&sd, nullptr, lastFrameNv12_.ReleaseAndGetAddressOf())) && lastFrameNv12_) {
                    lastFrameTexW_ = srcDesc.Width;
                    lastFrameTexH_ = srcDesc.Height;
                    break;
                }
            }
        }
        if (lastFrameNv12_) {
            context_->CopySubresourceRegion(lastFrameNv12_.Get(), 0, 0, 0, 0, nv12Tex, subresourceIndex, nullptr);
            lastFrameCpuBgra_.clear();
            lastFrameVisW_ = visW;
            lastFrameVisH_ = visH;
            hasLastFrame_ = true;
            lastSnapshotTickMs_ = nowTick;
        }
    }
    return true;
}

bool D3D11Renderer::PresentNv12TextureViaSoftwareStagingLocked(
    ID3D11Texture2D* nv12Tex, uint32_t subresourceIndex,
    const D3D11_TEXTURE2D_DESC& srcDesc, uint32_t visW, uint32_t visH, std::string& outError) {
    D3D11_TEXTURE2D_DESC stDesc = {};
    stDesc.Width = srcDesc.Width;
    stDesc.Height = srcDesc.Height;
    stDesc.MipLevels = 1;
    stDesc.ArraySize = 1;
    stDesc.Format = DXGI_FORMAT_NV12;
    stDesc.SampleDesc.Count = 1;
    stDesc.Usage = D3D11_USAGE_STAGING;
    stDesc.BindFlags = 0;
    stDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;

    Microsoft::WRL::ComPtr<ID3D11Texture2D> nvStaging;
    HRESULT hrSt = device_->CreateTexture2D(&stDesc, nullptr, nvStaging.GetAddressOf());
    if (FAILED(hrSt) || !nvStaging) {
        outError = FormatHr("CreateTexture2D NV12 staging fallback failed", hrSt);
        return false;
    }
    context_->CopySubresourceRegion(nvStaging.Get(), 0, 0, 0, 0, nv12Tex, subresourceIndex, nullptr);
    D3D11_MAPPED_SUBRESOURCE mapped = {};
    hrSt = context_->Map(nvStaging.Get(), 0, D3D11_MAP_READ, 0, &mapped);
    if (FAILED(hrSt)) {
        outError = FormatHr("Map NV12 staging fallback failed", hrSt);
        return false;
    }
    const uint8_t* yPlane = static_cast<const uint8_t*>(mapped.pData);
    const uint8_t* uvPlane = yPlane + static_cast<size_t>(mapped.RowPitch) * srcDesc.Height;
    bool okSw = PresentNv12CpuSoftwareLocked(yPlane, mapped.RowPitch, uvPlane, mapped.RowPitch, visW, visH, outError);
    context_->Unmap(nvStaging.Get(), 0);
    return okSw;
}

static void ConvertNv12Bt709StudioToBgra(
    const uint8_t* yPlane, uint32_t yPitch,
    const uint8_t* uvPlane, uint32_t uvPitch,
    uint32_t w, uint32_t h,
    std::vector<uint8_t>& outBgra) {
    outBgra.resize(static_cast<size_t>(w) * static_cast<size_t>(h) * 4u);
    auto clampU8 = [](int v) -> uint8_t {
        if (v < 0) return 0;
        if (v > 255) return 255;
        return static_cast<uint8_t>(v);
    };
    for (uint32_t y = 0; y < h; ++y) {
        const uint8_t* yRow = yPlane + static_cast<size_t>(y) * yPitch;
        const uint8_t* uvRow = uvPlane + static_cast<size_t>(y / 2u) * uvPitch;
        uint8_t* dstRow = outBgra.data() + static_cast<size_t>(y) * w * 4u;
        for (uint32_t x = 0; x < w; ++x) {
            uint32_t uvIdx = (x & ~1u);
            int c = static_cast<int>(yRow[x]) - 16;
            int d = static_cast<int>(uvRow[uvIdx]) - 128;
            int e = static_cast<int>(uvRow[uvIdx + 1u]) - 128;
            if (c < 0) c = 0;
            // Integer BT.709 studio [16..235] -> full [0..255]
            int yScaled = 298 * c;
            int r = (yScaled + 459 * e + 128) >> 8;
            int g = (yScaled - 55 * d - 136 * e + 128) >> 8;
            int b = (yScaled + 541 * d + 128) >> 8;
            dstRow[x * 4u + 0u] = clampU8(b);
            dstRow[x * 4u + 1u] = clampU8(g);
            dstRow[x * 4u + 2u] = clampU8(r);
            dstRow[x * 4u + 3u] = 0xFFu;
        }
    }
}

bool D3D11Renderer::GetLastFrameSize(uint32_t& outW, uint32_t& outH) const {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!hasLastFrame_ || lastFrameVisW_ == 0 || lastFrameVisH_ == 0) {
        outW = 0;
        outH = 0;
        return false;
    }
    outW = lastFrameVisW_;
    outH = lastFrameVisH_;
    return true;
}

bool D3D11Renderer::CaptureLastFrameBgra(std::vector<uint8_t>& outBgra, uint32_t& outW, uint32_t& outH, std::string& outError) {
    outBgra.clear();
    outW = 0;
    outH = 0;
    screenshotRequested_.store(true, std::memory_order_release);
    std::lock_guard<std::mutex> lock(mutex_);
    if (!device_ || !context_ || !hasLastFrame_ || lastFrameVisW_ == 0 || lastFrameVisH_ == 0) {
        outError = "No decoded remote frame available";
        return false;
    }

    const uint32_t w = lastFrameVisW_;
    const uint32_t h = lastFrameVisH_;
    if (!lastFrameNv12_) {
        if (lastFrameCpuBgra_.size() == static_cast<size_t>(w) * static_cast<size_t>(h) * 4u) {
            outBgra = lastFrameCpuBgra_;
            outW = w;
            outH = h;
            return true;
        }
        outError = "No decoded remote frame available";
        return false;
    }

    // Path A: Exact GPU VideoProcessor NV12 -> BGRA blit at native remote resolution (preserves full sharpness, zero overlay)
    if (videoDevice_ && videoContext_) {
        D3D11_VIDEO_PROCESSOR_CONTENT_DESC vpDesc = {};
        vpDesc.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        vpDesc.InputWidth = lastFrameTexW_;
        vpDesc.InputHeight = lastFrameTexH_;
        vpDesc.OutputWidth = w;
        vpDesc.OutputHeight = h;
        vpDesc.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;

        Microsoft::WRL::ComPtr<ID3D11VideoProcessorEnumerator> capEnum;
        Microsoft::WRL::ComPtr<ID3D11VideoProcessor> capVp;
        if (SUCCEEDED(videoDevice_->CreateVideoProcessorEnumerator(&vpDesc, capEnum.GetAddressOf())) && capEnum &&
            SUCCEEDED(videoDevice_->CreateVideoProcessor(capEnum.Get(), 0, capVp.GetAddressOf())) && capVp) {
            D3D11_TEXTURE2D_DESC rtDesc = {};
            rtDesc.Width = w;
            rtDesc.Height = h;
            rtDesc.MipLevels = 1;
            rtDesc.ArraySize = 1;
            rtDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            rtDesc.SampleDesc.Count = 1;
            rtDesc.Usage = D3D11_USAGE_DEFAULT;
            rtDesc.BindFlags = D3D11_BIND_RENDER_TARGET;

            D3D11_TEXTURE2D_DESC stDesc = rtDesc;
            stDesc.Usage = D3D11_USAGE_STAGING;
            stDesc.BindFlags = 0;
            stDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;

            Microsoft::WRL::ComPtr<ID3D11Texture2D> rtTex;
            Microsoft::WRL::ComPtr<ID3D11Texture2D> stagingTex;
            if (SUCCEEDED(device_->CreateTexture2D(&rtDesc, nullptr, rtTex.GetAddressOf())) && rtTex &&
                SUCCEEDED(device_->CreateTexture2D(&stDesc, nullptr, stagingTex.GetAddressOf())) && stagingTex) {
                D3D11_VIDEO_PROCESSOR_COLOR_SPACE inCs = {};
                inCs.Usage = 0;
                inCs.RGB_Range = 0;
                inCs.YCbCr_Matrix = 1;
                inCs.Nominal_Range = 1;
                videoContext_->VideoProcessorSetStreamColorSpace(capVp.Get(), 0, &inCs);

                D3D11_VIDEO_PROCESSOR_COLOR_SPACE outCs = {};
                outCs.Usage = 0;
                outCs.RGB_Range = 0;
                outCs.Nominal_Range = 2;
                videoContext_->VideoProcessorSetOutputColorSpace(capVp.Get(), &outCs);

                RECT srcRect = { 0, 0, static_cast<LONG>(w), static_cast<LONG>(h) };
                RECT dstRect = { 0, 0, static_cast<LONG>(w), static_cast<LONG>(h) };
                videoContext_->VideoProcessorSetStreamSourceRect(capVp.Get(), 0, TRUE, &srcRect);
                videoContext_->VideoProcessorSetStreamDestRect(capVp.Get(), 0, TRUE, &dstRect);
                videoContext_->VideoProcessorSetOutputTargetRect(capVp.Get(), TRUE, &dstRect);

                D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC inViewDesc = {};
                inViewDesc.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
                inViewDesc.Texture2D.ArraySlice = 0;
                D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC outViewDesc = {};
                outViewDesc.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;

                Microsoft::WRL::ComPtr<ID3D11VideoProcessorInputView> inView;
                Microsoft::WRL::ComPtr<ID3D11VideoProcessorOutputView> outView;
                if (SUCCEEDED(videoDevice_->CreateVideoProcessorInputView(lastFrameNv12_.Get(), capEnum.Get(), &inViewDesc, inView.GetAddressOf())) &&
                    SUCCEEDED(videoDevice_->CreateVideoProcessorOutputView(rtTex.Get(), capEnum.Get(), &outViewDesc, outView.GetAddressOf()))) {
                    D3D11_VIDEO_PROCESSOR_STREAM stream = {};
                    stream.Enable = TRUE;
                    stream.pInputSurface = inView.Get();
                    if (SUCCEEDED(videoContext_->VideoProcessorBlt(capVp.Get(), outView.Get(), 0, 1, &stream))) {
                        context_->CopyResource(stagingTex.Get(), rtTex.Get());
                        D3D11_MAPPED_SUBRESOURCE mapped = {};
                        if (SUCCEEDED(context_->Map(stagingTex.Get(), 0, D3D11_MAP_READ, 0, &mapped))) {
                            outBgra.resize(static_cast<size_t>(w) * static_cast<size_t>(h) * 4u);
                            const size_t rowBytes = static_cast<size_t>(w) * 4u;
                            for (uint32_t row = 0; row < h; ++row) {
                                const uint8_t* src = static_cast<const uint8_t*>(mapped.pData) + static_cast<size_t>(row) * mapped.RowPitch;
                                uint8_t* dst = outBgra.data() + static_cast<size_t>(row) * rowBytes;
                                std::memcpy(dst, src, rowBytes);
                                for (uint32_t x = 0; x < w; ++x) {
                                    dst[x * 4u + 3u] = 0xFFu;
                                }
                            }
                            context_->Unmap(stagingTex.Get(), 0);
                            outW = w;
                            outH = h;
                            return true;
                        }
                    }
                }
            }
        }
    }

    // Path B: CPU staging NV12 fallback (e.g. WARP or drivers refusing VideoProcessor views)
    D3D11_TEXTURE2D_DESC nvDesc = {};
    nvDesc.Width = lastFrameTexW_;
    nvDesc.Height = lastFrameTexH_;
    nvDesc.MipLevels = 1;
    nvDesc.ArraySize = 1;
    nvDesc.Format = DXGI_FORMAT_NV12;
    nvDesc.SampleDesc.Count = 1;
    nvDesc.Usage = D3D11_USAGE_STAGING;
    nvDesc.BindFlags = 0;
    nvDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;

    Microsoft::WRL::ComPtr<ID3D11Texture2D> nvStaging;
    HRESULT hr = device_->CreateTexture2D(&nvDesc, nullptr, nvStaging.GetAddressOf());
    if (FAILED(hr) || !nvStaging) {
        outError = FormatHr("CreateTexture2D NV12 staging failed", hr);
        return false;
    }
    context_->CopyResource(nvStaging.Get(), lastFrameNv12_.Get());
    D3D11_MAPPED_SUBRESOURCE mapped = {};
    hr = context_->Map(nvStaging.Get(), 0, D3D11_MAP_READ, 0, &mapped);
    if (FAILED(hr)) {
        outError = FormatHr("Map NV12 staging failed", hr);
        return false;
    }
    const uint8_t* yPlane = static_cast<const uint8_t*>(mapped.pData);
    const uint8_t* uvPlane = yPlane + static_cast<size_t>(mapped.RowPitch) * lastFrameTexH_;
    ConvertNv12Bt709StudioToBgra(yPlane, mapped.RowPitch, uvPlane, mapped.RowPitch, w, h, outBgra);
    context_->Unmap(nvStaging.Get(), 0);
    outW = w;
    outH = h;
    return true;
}

bool D3D11Renderer::PresentNv12CpuBuffer(const uint8_t* nv12Data, uint32_t width, uint32_t height, uint32_t stride, std::string& outError) {
    return PresentNv12CpuBuffer(nv12Data, width, height, stride, 0, outError);
}

bool D3D11Renderer::PresentNv12CpuBuffer(const uint8_t* nv12Data, uint32_t width, uint32_t height, uint32_t stride,
                                         uint32_t surfaceHeight, std::string& outError) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (PresentNv12CpuBufferLocked(nv12Data, width, height, stride, surfaceHeight, outError)) {
        return true;
    }

    if (device_ && FAILED(device_->GetDeviceRemovedReason()) && attachedHwnd_ && IsWindow(attachedHwnd_)) {
        const uint32_t prevSwapW = swapW_;
        const uint32_t prevSwapH = swapH_;
        const bool wasSw = caps_.isSoftwareWarp;
        std::string recErr;
        if (!wasSw &&
            InitializeDeviceLocked(allowWarpFallback_, recErr, false) &&
            AttachToHwndLocked(attachedHwnd_, prevSwapW, prevSwapH, recErr) &&
            PresentNv12CpuBufferLocked(nv12Data, width, height, stride, surfaceHeight, recErr)) {
            return true;
        }
        if (allowWarpFallback_ &&
            InitializeDeviceLocked(true, recErr, true) &&
            AttachToHwndLocked(attachedHwnd_, prevSwapW, prevSwapH, recErr) &&
            PresentNv12CpuBufferLocked(nv12Data, width, height, stride, surfaceHeight, recErr)) {
            return true;
        }
    }
    return false;
}

bool D3D11Renderer::PresentNv12CpuBufferLocked(const uint8_t* nv12Data, uint32_t width, uint32_t height, uint32_t stride,
                                               uint32_t surfaceHeight, std::string& outError) {
    if (!device_ || !context_ || !nv12Data || width == 0 || height == 0) {
        outError = "Invalid CPU NV12 buffer";
        return false;
    }

    uint32_t srcStride = stride >= width ? stride : width;
    uint32_t planeH = (surfaceHeight >= height) ? surfaceHeight : height;
    if (hwVpFailedFallback_ || !videoDevice_ || !videoContext_ || !caps_.supportsNv12ToBgra) {
        const uint8_t* srcUv = nv12Data + static_cast<size_t>(srcStride) * planeH;
        return PresentNv12CpuSoftwareLocked(nv12Data, srcStride, srcUv, srcStride, width, height, outError);
    }

    uint32_t alignedW = (width + 1u) & ~1u;
    uint32_t alignedH = (height + 1u) & ~1u;
    if (!cpuUploadNv12_ || cpuUploadW_ != alignedW || cpuUploadH_ != alignedH) {
        D3D11_TEXTURE2D_DESC desc = {};
        desc.Width = alignedW;
        desc.Height = alignedH;
        desc.MipLevels = 1;
        desc.ArraySize = 1;
        desc.Format = DXGI_FORMAT_NV12;
        desc.SampleDesc.Count = 1;
        desc.Usage = D3D11_USAGE_DYNAMIC;
        desc.BindFlags = D3D11_BIND_DECODER;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
        HRESULT hr = device_->CreateTexture2D(&desc, nullptr, cpuUploadNv12_.ReleaseAndGetAddressOf());
        if (FAILED(hr)) {
            desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            hr = device_->CreateTexture2D(&desc, nullptr, cpuUploadNv12_.ReleaseAndGetAddressOf());
        }
        if (FAILED(hr)) {
            outError = FormatHr("CreateTexture2D NV12 upload failed", hr);
            return false;
        }
        cpuUploadW_ = alignedW;
        cpuUploadH_ = alignedH;
    }

    D3D11_MAPPED_SUBRESOURCE mapped = {};
    HRESULT hr = context_->Map(cpuUploadNv12_.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped);
    if (FAILED(hr)) { outError = FormatHr("Map NV12 upload failed", hr); return false; }

    uint8_t* dst = static_cast<uint8_t*>(mapped.pData);
    for (uint32_t row = 0; row < height; ++row) {
        std::memcpy(dst + static_cast<size_t>(row) * mapped.RowPitch, nv12Data + static_cast<size_t>(row) * srcStride, width);
    }
    const uint8_t* srcUv = nv12Data + static_cast<size_t>(srcStride) * planeH;
    uint8_t* dstUv = dst + static_cast<size_t>(mapped.RowPitch) * alignedH;
    uint32_t uvRows = height / 2;
    for (uint32_t row = 0; row < uvRows; ++row) {
        std::memcpy(dstUv + static_cast<size_t>(row) * mapped.RowPitch, srcUv + static_cast<size_t>(row) * srcStride, width);
    }
    context_->Unmap(cpuUploadNv12_.Get(), 0);

    return PresentNv12TextureLocked(cpuUploadNv12_.Get(), 0, width, height, outError);
}

bool D3D11Renderer::PresentClearFrame(float r, float g, float b, std::string& outError) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!swapChain_ || !device_ || !context_) {
        outError = "SwapChain not attached";
        return false;
    }
    Microsoft::WRL::ComPtr<ID3D11Texture2D> backBuffer;
    HRESULT hr = swapChain_->GetBuffer(0, IID_PPV_ARGS(backBuffer.GetAddressOf()));
    if (FAILED(hr)) { outError = FormatHr("GetBuffer failed", hr); return false; }

    Microsoft::WRL::ComPtr<ID3D11RenderTargetView> rtv;
    hr = device_->CreateRenderTargetView(backBuffer.Get(), nullptr, rtv.GetAddressOf());
    if (FAILED(hr)) { outError = FormatHr("CreateRenderTargetView failed", hr); return false; }

    const float clearColor[4] = { r, g, b, 1.0f };
    context_->OMSetRenderTargets(1, rtv.GetAddressOf(), nullptr);
    context_->ClearRenderTargetView(rtv.Get(), clearColor);
    hr = swapChain_->Present(1, 0);
    if (FAILED(hr)) { outError = FormatHr("Present failed", hr); return false; }
    return true;
}

bool D3D11Renderer::IsDeviceRemoved() const {
    std::lock_guard<std::mutex> lock(mutex_);
    return device_ && FAILED(device_->GetDeviceRemovedReason());
}

bool D3D11Renderer::RecoverDevice(std::string& outError) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!attachedHwnd_ || !IsWindow(attachedHwnd_)) {
        outError = "Renderer HWND unavailable for recovery";
        return false;
    }
    const uint32_t prevSwapW = swapW_ > 0 ? swapW_ : 1280u;
    const uint32_t prevSwapH = swapH_ > 0 ? swapH_ : 720u;
    const uint32_t prevVideoW = videoW_;
    const uint32_t prevVideoH = videoH_;
    const int prevScaleMode = scaleMode_;
    const bool wasSw = caps_.isSoftwareWarp;
    std::string recErr;
    bool ok = false;
    if (!wasSw &&
        InitializeDeviceLocked(allowWarpFallback_, recErr, false) &&
        AttachToHwndLocked(attachedHwnd_, prevSwapW, prevSwapH, recErr)) {
        ok = true;
    } else if (allowWarpFallback_ &&
               InitializeDeviceLocked(true, recErr, true) &&
               AttachToHwndLocked(attachedHwnd_, prevSwapW, prevSwapH, recErr)) {
        ok = true;
    }
    if (!ok) {
        outError = recErr.empty() ? "D3D11 device recovery failed" : recErr;
        return false;
    }
    videoW_ = prevVideoW;
    videoH_ = prevVideoH;
    scaleMode_ = prevScaleMode;
    UpdateCachedViewportRectLocked();
    return true;
}

} // namespace bobo
