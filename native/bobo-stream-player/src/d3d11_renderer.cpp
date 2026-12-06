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

struct Nv12RenderConstantBuffer {
    float srcRect[4];   // left, top, drawW, drawH (luma texels)
    float dstRect[4];   // left, top, drawW, drawH (output pixels)
    float texDims[4];   // yTexW, yTexH, uvTexW, uvTexH
    float modeParams[4]; // scaleKind (0=1:1, 1=upscale, 2=downscale), scaleX, scaleY, pad
    float srcClamp[4];  // minX, minY, maxX, maxY (inclusive integer luma bounds)
};
static_assert(sizeof(Nv12RenderConstantBuffer) == 80, "Nv12RenderConstantBuffer must be 80 bytes");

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
float4 PSMain(VSOut i) : SV_Target {
    int maxX = max(0, (int)texW - 1);
    int maxY = max(0, (int)texH - 1);
    int2 p = int2(clamp((int)i.pos.x, 0, maxX), clamp((int)i.pos.y, 0, maxY));
    float3 e = srcTex.Load(int3(p, 0)).rgb;
    float3 b = srcTex.Load(int3(p.x, max(0, p.y - 1), 0)).rgb;
    float3 h = srcTex.Load(int3(p.x, min(maxY, p.y + 1), 0)).rgb;
    float3 d = srcTex.Load(int3(max(0, p.x - 1), p.y, 0)).rgb;
    float3 f = srcTex.Load(int3(min(maxX, p.x + 1), p.y, 0)).rgb;

    // FidelityFX RCAS perceptual luminance + noise-floor suppression (keeps flat/compressed regions clean while snapping text edges)
    float bL = b.g * 0.5f + (b.r + b.b) * 0.25f;
    float dL = d.g * 0.5f + (d.r + d.b) * 0.25f;
    float eL = e.g * 0.5f + (e.r + e.b) * 0.25f;
    float fL = f.g * 0.5f + (f.r + f.b) * 0.25f;
    float hL = h.g * 0.5f + (h.r + h.b) * 0.25f;
    float mnL = min(eL, min(min(bL, hL), min(dL, fL)));
    float mxL = max(eL, max(max(bL, hL), max(dL, fL)));
    float nz = 0.25f * (bL + dL + fL + hL) - eL;
    nz = saturate(abs(nz) / max(mxL - mnL, 1e-4f));
    nz = -0.45f * nz + 1.0f;

    float3 mn4 = min(min(b, h), min(d, f));
    float3 mx4 = max(max(b, h), max(d, f));
    float3 hitMin = min(mn4, e) / max(4.0f * mx4, float3(1e-4f, 1e-4f, 1e-4f));
    float3 hitMax = (1.0f - max(mx4, e)) / min(4.0f * mn4 - 4.0f, float3(-1e-4f, -1e-4f, -1e-4f));
    float3 lobeRGB = max(-hitMin, hitMax);
    float maxLobe = lerp(0.0f, -0.1875f, saturate(sharpness));
    float lobe = max(maxLobe, min(max(lobeRGB.r, max(lobeRGB.g, lobeRGB.b)), 0.0f)) * nz;
    float3 outRgb = saturate((lobe * (b + d + f + h) + e) / (4.0f * lobe + 1.0f));
    return float4(outRgb, 1.0f);
}
)";

static constexpr char kNv12RenderHlsl[] = R"(
cbuffer Nv12Params : register(b0) {
    float4 srcRect;    // left, top, drawW, drawH
    float4 dstRect;    // left, top, drawW, drawH
    float4 texDims;    // yTexW, yTexH, uvTexW, uvTexH
    float4 modeParams; // scaleKind (0=1:1, 1=upscale, 2=downscale), scaleX, scaleY, pad
    float4 srcClamp;   // minX, minY, maxX, maxY (inclusive integer luma bounds)
};
Texture2D<float> yTex : register(t0);
Texture2D<float2> uvTex : register(t1);
SamplerState linClamp : register(s0);

struct VSOut { float4 pos : SV_Position; };
VSOut VSMain(uint id : SV_VertexID) {
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(uv * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
    return o;
}

float4 CatmullRomWeights(float t) {
    float t2 = t * t;
    float t3 = t2 * t;
    return float4(
        -0.5f * t + t2 - 0.5f * t3,
        1.0f - 2.5f * t2 + 1.5f * t3,
        0.5f * t + 2.0f * t2 - 1.5f * t3,
        -0.5f * t2 + 0.5f * t3);
}

float Lanczos2Weight(float x) {
    float ax = abs(x);
    if (ax < 1e-4f) return 1.0f;
    if (ax >= 2.0f) return 0.0f;
    float px = 3.14159265f * ax;
    float px2 = 0.5f * px;
    return (sin(px) * sin(px2)) / (px * px2);
}

float LoadYClamped(int2 c, int2 lo, int2 hi) {
    return yTex.Load(int3(clamp(c, lo, hi), 0));
}

float2 LoadUVClamped(int2 c, int2 lo, int2 hi) {
    return uvTex.Load(int3(clamp(c, lo, hi), 0));
}

float SampleYCatmullRom(float2 sPos, int2 lo, int2 hi) {
    float2 tc = sPos - 0.5f;
    int2 base = int2(floor(tc));
    float2 f = tc - float2(base);
    float4 wx = CatmullRomWeights(f.x);
    float4 wy = CatmullRomWeights(f.y);

    float p11 = LoadYClamped(base + int2(0, 0), lo, hi);
    float p21 = LoadYClamped(base + int2(1, 0), lo, hi);
    float p12 = LoadYClamped(base + int2(0, 1), lo, hi);
    float p22 = LoadYClamped(base + int2(1, 1), lo, hi);
    float mn = min(min(p11, p21), min(p12, p22));
    float mx = max(max(p11, p21), max(p12, p22));

    float sum = 0.0f;
    [unroll]
    for (int j = -1; j <= 2; ++j) {
        float rowSum =
            LoadYClamped(base + int2(-1, j), lo, hi) * wx.x +
            LoadYClamped(base + int2( 0, j), lo, hi) * wx.y +
            LoadYClamped(base + int2( 1, j), lo, hi) * wx.z +
            LoadYClamped(base + int2( 2, j), lo, hi) * wx.w;
        float wyj = (j == -1) ? wy.x : ((j == 0) ? wy.y : ((j == 1) ? wy.z : wy.w));
        sum += rowSum * wyj;
    }
    return clamp(sum, max(0.0f, mn - 0.015f), min(1.0f, mx + 0.015f));
}

float SampleYLanczosDown(float2 sPos, float2 scaleRatio) {
    float2 stepPx = clamp(scaleRatio * 0.55f, 1.0f, 2.25f);
    float2 minUv = (srcClamp.xy + 0.5f) / texDims.xy;
    float2 maxUv = (srcClamp.zw + 0.5f) / texDims.xy;
    float2 tc = sPos - 0.5f;
    float2 f = frac(tc);
    float2 centerBase = floor(tc) + 0.5f;

    float4 wx = float4(
        Lanczos2Weight(-1.0f - f.x / stepPx.x),
        Lanczos2Weight( 0.0f - f.x / stepPx.x),
        Lanczos2Weight( 1.0f - f.x / stepPx.x),
        Lanczos2Weight( 2.0f - f.x / stepPx.x));
    float4 wy = float4(
        Lanczos2Weight(-1.0f - f.y / stepPx.y),
        Lanczos2Weight( 0.0f - f.y / stepPx.y),
        Lanczos2Weight( 1.0f - f.y / stepPx.y),
        Lanczos2Weight( 2.0f - f.y / stepPx.y));
    wx /= max(dot(wx, float4(1.0f, 1.0f, 1.0f, 1.0f)), 1e-4f);
    wy /= max(dot(wy, float4(1.0f, 1.0f, 1.0f, 1.0f)), 1e-4f);

    float sum = 0.0f;
    [unroll]
    for (int j = -1; j <= 2; ++j) {
        float yCoord = centerBase.y + (float)j * stepPx.y;
        float wyj = (j == -1) ? wy.x : ((j == 0) ? wy.y : ((j == 1) ? wy.z : wy.w));
        float rowSum = 0.0f;
        rowSum += yTex.SampleLevel(linClamp, clamp(float2(centerBase.x - 1.0f * stepPx.x, yCoord) / texDims.xy, minUv, maxUv), 0) * wx.x;
        rowSum += yTex.SampleLevel(linClamp, clamp(float2(centerBase.x + 0.0f * stepPx.x, yCoord) / texDims.xy, minUv, maxUv), 0) * wx.y;
        rowSum += yTex.SampleLevel(linClamp, clamp(float2(centerBase.x + 1.0f * stepPx.x, yCoord) / texDims.xy, minUv, maxUv), 0) * wx.z;
        rowSum += yTex.SampleLevel(linClamp, clamp(float2(centerBase.x + 2.0f * stepPx.x, yCoord) / texDims.xy, minUv, maxUv), 0) * wx.w;
        sum += rowSum * wyj;
    }
    return saturate(sum);
}

float2 SampleUVCatmullRom(float2 cPos, int2 uvLo, int2 uvHi) {
    float2 tc = cPos - 0.5f;
    int2 base = int2(floor(tc));
    float2 f = tc - float2(base);
    float4 wx = CatmullRomWeights(f.x);
    float4 wy = CatmullRomWeights(f.y);

    float2 p11 = LoadUVClamped(base + int2(0, 0), uvLo, uvHi);
    float2 p21 = LoadUVClamped(base + int2(1, 0), uvLo, uvHi);
    float2 p12 = LoadUVClamped(base + int2(0, 1), uvLo, uvHi);
    float2 p22 = LoadUVClamped(base + int2(1, 1), uvLo, uvHi);
    float2 mn = min(min(p11, p21), min(p12, p22));
    float2 mx = max(max(p11, p21), max(p12, p22));

    float2 sum = float2(0.0f, 0.0f);
    [unroll]
    for (int j = -1; j <= 2; ++j) {
        float2 rowSum =
            LoadUVClamped(base + int2(-1, j), uvLo, uvHi) * wx.x +
            LoadUVClamped(base + int2( 0, j), uvLo, uvHi) * wx.y +
            LoadUVClamped(base + int2( 1, j), uvLo, uvHi) * wx.z +
            LoadUVClamped(base + int2( 2, j), uvLo, uvHi) * wx.w;
        float wyj = (j == -1) ? wy.x : ((j == 0) ? wy.y : ((j == 1) ? wy.z : wy.w));
        sum += rowSum * wyj;
    }
    return clamp(sum, mn, mx);
}

float4 PSMain(VSOut i) : SV_Target {
    float2 p = i.pos.xy;
    if (p.x < dstRect.x || p.y < dstRect.y ||
        p.x >= dstRect.x + dstRect.z || p.y >= dstRect.y + dstRect.w) {
        return float4(0.0706f, 0.0706f, 0.0667f, 1.0f); // Neutral studio backdrop #121211
    }

    float2 norm = (p - dstRect.xy) / max(dstRect.zw, float2(1.0f, 1.0f));
    float2 sPos = srcRect.xy + norm * srcRect.zw;
    int2 lo = int2((int)srcClamp.x, (int)srcClamp.y);
    int2 hi = int2((int)srcClamp.z, (int)srcClamp.w);
    int2 uvLo = lo / 2;
    int2 uvHi = hi / 2;

    // Exact MPEG-2 / H.264 / HEVC type-0 chroma siting (horizontally left-aligned, vertically centered)
    float2 cPos = float2(sPos.x * 0.5f + 0.25f, sPos.y * 0.5f);

    float yRaw;
    float2 uvRaw;
    if (modeParams.x < 0.5f) {
        // 1:1 native pixel-perfect path: untouched luma + anti-ringing Catmull-Rom chroma reconstruction
        yRaw = LoadYClamped(int2(sPos), lo, hi);
        uvRaw = SampleUVCatmullRom(cPos, uvLo, uvHi);
    } else if (modeParams.x < 1.5f) {
        // Upscale path: 16-tap anti-ringing Catmull-Rom luma & chroma
        yRaw = SampleYCatmullRom(sPos, lo, hi);
        uvRaw = SampleUVCatmullRom(cPos, uvLo, uvHi);
    } else {
        // Downscale path: super-sampled Lanczos-2 luma + clamped bilinear chroma
        yRaw = SampleYLanczosDown(sPos, modeParams.yz);
        float2 uvMin = (float2(uvLo) + 0.5f) / texDims.zw;
        float2 uvMax = (float2(uvHi) + 0.5f) / texDims.zw;
        uvRaw = uvTex.SampleLevel(linClamp, clamp(cPos / texDims.zw, uvMin, uvMax), 0);
    }

    // Exact ITU-R BT.709 Studio (16-235 / 16-240) -> Full RGB (0-255)
    float y  = (yRaw  - (16.0f  / 255.0f)) * (255.0f / 219.0f);
    float cb = (uvRaw.x - (128.0f / 255.0f)) * (255.0f / 224.0f);
    float cr = (uvRaw.y - (128.0f / 255.0f)) * (255.0f / 224.0f);
    float r = y + 1.5748f * cr;
    float g = y - 0.187324f * cb - 0.468124f * cr;
    float b = y + 1.8556f * cb;
    return float4(saturate(float3(r, g, b)), 1.0f);
}
)";

// Direct HLSL BGRA 4:4:4 Bit-Exact Pass-Through / Anti-Ringing Catmull-Rom / Lanczos-2 Shader (V8 Lossless 4:4:4)
static const char* kBgra444PsHlsl = R"(
Texture2D<float4> bgraTex : register(t0);
SamplerState linClamp : register(s0);

cbuffer Nv12Cb : register(b0) {
    float4 srcRect;
    float4 dstRect;
    float4 texDims;
    float4 modeParams;
    float4 srcClamp;
};

struct VSOut {
    float4 pos : SV_Position;
    float2 uv  : TEXCOORD0;
};

float4 CatmullRomWeights(float f) {
    float f2 = f * f;
    float f3 = f2 * f;
    return float4(
        -0.5f * f + f2 - 0.5f * f3,
         1.0f - 2.5f * f2 + 1.5f * f3,
         0.5f * f + 2.0f * f2 - 1.5f * f3,
        -0.5f * f2 + 0.5f * f3);
}

float Lanczos2Weight(float x) {
    float ax = abs(x);
    if (ax < 1e-4f) return 1.0f;
    if (ax >= 2.0f) return 0.0f;
    const float kPi = 3.14159265f;
    float px = kPi * ax;
    return (sin(px) / px) * (sin(px * 0.5f) / (px * 0.5f));
}

float3 LoadBgraClamped(int2 c, int2 lo, int2 hi) {
    return bgraTex.Load(int3(clamp(c, lo, hi), 0)).rgb;
}

float3 SampleBgraCatmullRom(float2 sPos, int2 lo, int2 hi) {
    float2 tc = sPos - 0.5f;
    int2 base = int2(floor(tc));
    float2 f = tc - float2(base);
    float4 wx = CatmullRomWeights(f.x);
    float4 wy = CatmullRomWeights(f.y);
    float3 p11 = LoadBgraClamped(base + int2(0, 0), lo, hi);
    float3 p21 = LoadBgraClamped(base + int2(1, 0), lo, hi);
    float3 p12 = LoadBgraClamped(base + int2(0, 1), lo, hi);
    float3 p22 = LoadBgraClamped(base + int2(1, 1), lo, hi);
    float3 mn = min(min(p11, p21), min(p12, p22));
    float3 mx = max(max(p11, p21), max(p12, p22));
    float3 sum = float3(0.0f, 0.0f, 0.0f);
    [unroll]
    for (int j = -1; j <= 2; ++j) {
        float3 rowSum =
            LoadBgraClamped(base + int2(-1, j), lo, hi) * wx.x +
            LoadBgraClamped(base + int2( 0, j), lo, hi) * wx.y +
            LoadBgraClamped(base + int2( 1, j), lo, hi) * wx.z +
            LoadBgraClamped(base + int2( 2, j), lo, hi) * wx.w;
        float wyj = (j == -1) ? wy.x : ((j == 0) ? wy.y : ((j == 1) ? wy.z : wy.w));
        sum += rowSum * wyj;
    }
    return clamp(sum, mn, mx);
}

float3 SampleBgraLanczosDown(float2 sPos, float2 scaleRatio) {
    float2 stepPx = clamp(scaleRatio * 0.55f, 1.0f, 2.25f);
    float2 minUv = (srcClamp.xy + 0.5f) / texDims.xy;
    float2 maxUv = (srcClamp.zw + 0.5f) / texDims.xy;
    float2 tc = sPos - 0.5f;
    float2 f = frac(tc);
    float2 centerBase = floor(tc) + 0.5f;
    float4 wx = float4(
        Lanczos2Weight(-1.0f - f.x / stepPx.x),
        Lanczos2Weight( 0.0f - f.x / stepPx.x),
        Lanczos2Weight( 1.0f - f.x / stepPx.x),
        Lanczos2Weight( 2.0f - f.x / stepPx.x));
    float4 wy = float4(
        Lanczos2Weight(-1.0f - f.y / stepPx.y),
        Lanczos2Weight( 0.0f - f.y / stepPx.y),
        Lanczos2Weight( 1.0f - f.y / stepPx.y),
        Lanczos2Weight( 2.0f - f.y / stepPx.y));
    wx /= max(dot(wx, float4(1.0f, 1.0f, 1.0f, 1.0f)), 1e-4f);
    wy /= max(dot(wy, float4(1.0f, 1.0f, 1.0f, 1.0f)), 1e-4f);
    float3 sum = float3(0.0f, 0.0f, 0.0f);
    [unroll]
    for (int j = -1; j <= 2; ++j) {
        float yCoord = centerBase.y + (float)j * stepPx.y;
        float wyj = (j == -1) ? wy.x : ((j == 0) ? wy.y : ((j == 1) ? wy.z : wy.w));
        float3 rowSum =
            bgraTex.SampleLevel(linClamp, clamp(float2(centerBase.x - 1.0f * stepPx.x, yCoord) / texDims.xy, minUv, maxUv), 0).rgb * wx.x +
            bgraTex.SampleLevel(linClamp, clamp(float2(centerBase.x + 0.0f * stepPx.x, yCoord) / texDims.xy, minUv, maxUv), 0).rgb * wx.y +
            bgraTex.SampleLevel(linClamp, clamp(float2(centerBase.x + 1.0f * stepPx.x, yCoord) / texDims.xy, minUv, maxUv), 0).rgb * wx.z +
            bgraTex.SampleLevel(linClamp, clamp(float2(centerBase.x + 2.0f * stepPx.x, yCoord) / texDims.xy, minUv, maxUv), 0).rgb * wx.w;
        sum += rowSum * wyj;
    }
    return saturate(sum);
}

float4 PSMain(VSOut i) : SV_Target {
    float2 p = i.pos.xy;
    if (p.x < dstRect.x || p.y < dstRect.y ||
        p.x >= dstRect.x + dstRect.z || p.y >= dstRect.y + dstRect.w) {
        return float4(0.0706f, 0.0706f, 0.0667f, 1.0f);
    }
    float2 norm = (p - dstRect.xy) / max(dstRect.zw, float2(1.0f, 1.0f));
    float2 sPos = srcRect.xy + norm * srcRect.zw;
    int2 lo = int2((int)srcClamp.x, (int)srcClamp.y);
    int2 hi = int2((int)srcClamp.z, (int)srcClamp.w);
    if (modeParams.x < 0.5f) {
        return float4(LoadBgraClamped(int2(sPos), lo, hi), 1.0f);
    } else if (modeParams.x < 1.5f) {
        return float4(SampleBgraCatmullRom(sPos, lo, hi), 1.0f);
    }
    return float4(SampleBgraLanczosDown(sPos, modeParams.yz), 1.0f);
}
)";
} // namespace

void D3D11Renderer::ResetCasSurfaceResourcesLocked() {
    cachedBackBufferRtvs_.clear();
    casSceneOutView_.Reset();
    casSceneOutViewVpEnum_ = nullptr;
    casSceneRtv_.Reset();
    casSceneSrv_.Reset();
    casSceneTex_.Reset();
    casTexW_ = 0;
    casTexH_ = 0;
}

void D3D11Renderer::ResetNv12ShaderSurfaceLocked() {
    shaderNv12YSrv_.Reset();
    shaderNv12UvSrv_.Reset();
    shaderNv12Tex_.Reset();
    shaderNv12W_ = 0;
    shaderNv12H_ = 0;
}

void D3D11Renderer::ResetBgra444SurfaceLocked() {
    bgra444Srv_.Reset();
    bgra444Tex_.Reset();
    bgra444TexW_ = 0;
    bgra444TexH_ = 0;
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
    ResetNv12ShaderSurfaceLocked();
    ResetBgra444SurfaceLocked();
    bgra444Ps_.Reset();
    bgra444ShaderCompileAttempted_ = false;
    bgra444ShaderDisabledFallback_ = false;
    lastFrameWasBgra444_.store(false, std::memory_order_release);
    if (frameLatencyWaitable_) {
        CloseHandle(frameLatencyWaitable_);
        frameLatencyWaitable_ = nullptr;
    }
    swapChainFlags_ = 0;
    nv12Rs_.Reset();
    nv12LinearSampler_.Reset();
    nv12Cb_.Reset();
    nv12Ps_.Reset();
    nv12Vs_.Reset();
    nv12ShaderCompileAttempted_ = false;
    nv12ShaderDisabledFallback_ = false;
    hlslNv12Active_.store(false, std::memory_order_release);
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
    RepaintLastFrameLocked();
}

bool D3D11Renderer::IsAspectFit() const {
    return cachedScaleMode_.load(std::memory_order_acquire) != 0;
}

void D3D11Renderer::SetScaleMode(int scaleMode) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (scaleMode < 0 || scaleMode > 2) scaleMode = 1;
    scaleMode_ = scaleMode;
    UpdateCachedViewportRectLocked();
    RepaintLastFrameLocked();
}

int D3D11Renderer::ScaleMode() const {
    return cachedScaleMode_.load(std::memory_order_acquire);
}

void D3D11Renderer::SetSharpnessPercent(int sharpnessPct) {
    if (sharpnessPct < 0) sharpnessPct = 0;
    if (sharpnessPct > 100) sharpnessPct = 100;
    int prev = sharpnessPct_.exchange(sharpnessPct, std::memory_order_acq_rel);
    if (prev != sharpnessPct) {
        std::lock_guard<std::mutex> lock(mutex_);
        if (hasLastFrame_ && swapChain_) {
            RepaintLastFrameLocked();
        }
    }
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
    scDesc.Flags = (tearingSupported ? DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0u) |
                   DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;

    allowTearing_ = false;
    swapChainFlags_ = 0;
    if (frameLatencyWaitable_) {
        CloseHandle(frameLatencyWaitable_);
        frameLatencyWaitable_ = nullptr;
    }
    cachedOutViews_.clear();
    cachedOutViewsVpEnum_ = nullptr;
    hr = factory->CreateSwapChainForHwnd(device_.Get(), targetHwnd, &scDesc, nullptr, nullptr, swapChain_.ReleaseAndGetAddressOf());
    if (FAILED(hr) && (scDesc.Flags & DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT) != 0u) {
        scDesc.Flags &= ~DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;
        hr = factory->CreateSwapChainForHwnd(device_.Get(), targetHwnd, &scDesc, nullptr, nullptr, swapChain_.ReleaseAndGetAddressOf());
    }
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
    } else if (scDesc.SwapEffect == DXGI_SWAP_EFFECT_FLIP_DISCARD) {
        swapChainFlags_ = scDesc.Flags;
        if ((scDesc.Flags & DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING) != 0u) {
            allowTearing_ = true;
        }
        if ((scDesc.Flags & DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT) != 0u) {
            Microsoft::WRL::ComPtr<IDXGISwapChain2> sc2;
            if (SUCCEEDED(swapChain_.As(&sc2)) && sc2) {
                sc2->SetMaximumFrameLatency(1);
                frameLatencyWaitable_ = sc2->GetFrameLatencyWaitableObject();
            }
        }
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
    UINT flags = swapChainFlags_;
    if (!allowTearing_) flags &= ~DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;
    HRESULT hr = swapChain_->ResizeBuffers(0, width, height, DXGI_FORMAT_UNKNOWN, flags);
    if (FAILED(hr) && allowTearing_) {
        allowTearing_ = false;
        flags &= ~DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;
        swapChainFlags_ = flags;
        hr = swapChain_->ResizeBuffers(0, width, height, DXGI_FORMAT_UNKNOWN, flags);
    }
    if (FAILED(hr)) {
        outError = FormatHr("ResizeBuffers failed", hr);
        return false;
    }
    swapW_ = width;
    swapH_ = height;
    UpdateCachedViewportRectLocked();
    RepaintLastFrameLocked();
    return true;
}

void D3D11Renderer::RepaintLastFrameLocked() {
    if (!swapChain_ || !device_ || !context_ || !hasLastFrame_ || swapW_ == 0u || swapH_ == 0u) return;
    std::string ignoredErr;
    if (lastFrameWasBgra444_.load(std::memory_order_acquire) &&
        !lastFrameCpuBgra_.empty() && lastFrameVisW_ > 0u && lastFrameVisH_ > 0u &&
        lastFrameCpuBgra_.size() == static_cast<size_t>(lastFrameVisW_) * static_cast<size_t>(lastFrameVisH_) * 4u) {
        PresentBgra444FrameLocked(lastFrameCpuBgra_.data(), lastFrameVisW_, lastFrameVisH_, lastFrameVisW_ * 4u, ignoredErr);
    } else if (shaderNv12Tex_ && hlslNv12Active_.load(std::memory_order_acquire) && videoW_ > 0u && videoH_ > 0u) {
        PresentNv12TextureLocked(shaderNv12Tex_.Get(), 0u, videoW_, videoH_, ignoredErr);
    } else if (lastFrameNv12_ && lastFrameVisW_ > 0u && lastFrameVisH_ > 0u) {
        PresentNv12TextureLocked(lastFrameNv12_.Get(), 0u, lastFrameVisW_, lastFrameVisH_, ignoredErr);
    }
}

bool D3D11Renderer::WaitForFrameLatencySlot(uint32_t timeoutMs) {
    HANDLE h = nullptr;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        h = frameLatencyWaitable_;
    }
    if (!h) return true;
    DWORD wr = WaitForSingleObjectEx(h, timeoutMs, TRUE);
    return wr == WAIT_OBJECT_0;
}

bool D3D11Renderer::EnsureBgra444PipelineLocked(uint32_t w, uint32_t h) {
    if (bgra444ShaderDisabledFallback_ || !device_ || w == 0u || h == 0u) return false;
    if (!nv12Vs_ || !nv12Cb_ || !nv12LinearSampler_ || !nv12Rs_) {
        // Ensure shared VS/CB/sampler/RS compiled via EnsureNv12ShaderPipelineLocked
        if (!EnsureNv12ShaderPipelineLocked(std::max<uint32_t>(2u, (w + 1u) & ~1u), std::max<uint32_t>(2u, (h + 1u) & ~1u))) {
            bgra444ShaderDisabledFallback_ = true;
            return false;
        }
    }
    if (!bgra444ShaderCompileAttempted_) {
        bgra444ShaderCompileAttempted_ = true;
        FnD3DCompile compileProc = LoadD3DCompileProc();
        if (!compileProc) {
            bgra444ShaderDisabledFallback_ = true;
            return false;
        }
        Microsoft::WRL::ComPtr<ID3DBlob> psBlob;
        Microsoft::WRL::ComPtr<ID3DBlob> errBlob;
        HRESULT hrPs = compileProc(kBgra444PsHlsl, std::strlen(kBgra444PsHlsl), "bgra444_render.hlsl", nullptr, nullptr, "PSMain", "ps_4_0", 1u << 15, 0, psBlob.GetAddressOf(), errBlob.ReleaseAndGetAddressOf());
        if (FAILED(hrPs) || !psBlob ||
            FAILED(device_->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, bgra444Ps_.ReleaseAndGetAddressOf()))) {
            bgra444ShaderDisabledFallback_ = true;
            return false;
        }
    }
    if (!bgra444Ps_) return false;
    if (!bgra444Tex_ || !bgra444Srv_ || bgra444TexW_ != w || bgra444TexH_ != h) {
        ResetBgra444SurfaceLocked();
        D3D11_TEXTURE2D_DESC td = {};
        td.Width = w;
        td.Height = h;
        td.MipLevels = 1;
        td.ArraySize = 1;
        td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        td.SampleDesc.Count = 1;
        td.Usage = D3D11_USAGE_DEFAULT;
        td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        if (FAILED(device_->CreateTexture2D(&td, nullptr, bgra444Tex_.GetAddressOf())) || !bgra444Tex_ ||
            FAILED(device_->CreateShaderResourceView(bgra444Tex_.Get(), nullptr, bgra444Srv_.GetAddressOf())) || !bgra444Srv_) {
            ResetBgra444SurfaceLocked();
            bgra444ShaderDisabledFallback_ = true;
            return false;
        }
        bgra444TexW_ = w;
        bgra444TexH_ = h;
    }
    return true;
}

bool D3D11Renderer::PresentBgra444Frame(const uint8_t* bgraData, uint32_t width, uint32_t height, uint32_t stride, std::string& outError) {
    std::lock_guard<std::mutex> lock(mutex_);
    return PresentBgra444FrameLocked(bgraData, width, height, stride, outError);
}

bool D3D11Renderer::PresentBgra444FrameLocked(const uint8_t* bgraData, uint32_t width, uint32_t height, uint32_t stride, std::string& outError) {
    if (!swapChain_ || !device_ || !context_ || !bgraData || width < 16u || height < 16u || stride < width * 4u) {
        outError = "Renderer not ready for BGRA 4:4:4 presentation";
        return false;
    }
    if (videoW_ != width || videoH_ != height) {
        videoW_ = width;
        videoH_ = height;
        UpdateCachedViewportRectLocked();
    }

    RECT srcRect = { 0, 0, static_cast<LONG>(width), static_cast<LONG>(height) };
    RECT dstRect = {};
    if (scaleMode_ == 2) {
        dstRect = { 0, 0, static_cast<LONG>(swapW_), static_cast<LONG>(swapH_) };
    } else if (scaleMode_ == 1) {
        dstRect = ComputeAspectFitRect(width, height, swapW_, swapH_);
    } else {
        LONG drawW = static_cast<LONG>(width < swapW_ ? width : swapW_);
        LONG drawH = static_cast<LONG>(height < swapH_ ? height : swapH_);
        LONG srcX = (static_cast<LONG>(width) - drawW) / 2;
        LONG srcY = (static_cast<LONG>(height) - drawH) / 2;
        LONG dstX = (static_cast<LONG>(swapW_) - drawW) / 2;
        LONG dstY = (static_cast<LONG>(swapH_) - drawH) / 2;
        srcRect = { srcX, srcY, srcX + drawW, srcY + drawH };
        dstRect = { dstX, dstY, dstX + drawW, dstY + drawH };
    }

    // Cache lossless BGRA frame for instant zero-flash resize/ScaleMode repaints & bit-exact screenshots
    const size_t needBytes = static_cast<size_t>(width) * static_cast<size_t>(height) * 4u;
    if (bgraData != lastFrameCpuBgra_.data()) {
        lastFrameCpuBgra_.resize(needBytes);
        if (stride == width * 4u) {
            std::memcpy(lastFrameCpuBgra_.data(), bgraData, needBytes);
        } else {
            const size_t rowB = static_cast<size_t>(width) * 4u;
            for (uint32_t y = 0; y < height; ++y) {
                std::memcpy(lastFrameCpuBgra_.data() + static_cast<size_t>(y) * rowB,
                            bgraData + static_cast<size_t>(y) * stride, rowB);
            }
        }
    }
    lastFrameVisW_ = width;
    lastFrameVisH_ = height;
    hasLastFrame_ = true;
    lastFrameWasBgra444_.store(true, std::memory_order_release);

    Microsoft::WRL::ComPtr<ID3D11Texture2D> backBuffer;
    HRESULT hr = swapChain_->GetBuffer(0, IID_PPV_ARGS(backBuffer.GetAddressOf()));
    if (FAILED(hr)) { outError = FormatHr("GetBuffer failed", hr); return false; }

    bool drawn = false;
    if (EnsureBgra444PipelineLocked(width, height)) {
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
            context_->UpdateSubresource(bgra444Tex_.Get(), 0, nullptr, bgraData, stride, 0);

            const LONG srcDrawW = std::max<LONG>(1, srcRect.right - srcRect.left);
            const LONG srcDrawH = std::max<LONG>(1, srcRect.bottom - srcRect.top);
            const LONG dstDrawW = std::max<LONG>(1, dstRect.right - dstRect.left);
            const LONG dstDrawH = std::max<LONG>(1, dstRect.bottom - dstRect.top);
            const bool oneToOne = (dstDrawW == srcDrawW) && (dstDrawH == srcDrawH);
            const bool downscaling = (dstDrawW < srcDrawW) || (dstDrawH < srcDrawH);

            Nv12RenderConstantBuffer cb = {};
            cb.srcRect[0] = static_cast<float>(srcRect.left);
            cb.srcRect[1] = static_cast<float>(srcRect.top);
            cb.srcRect[2] = static_cast<float>(srcDrawW);
            cb.srcRect[3] = static_cast<float>(srcDrawH);
            cb.dstRect[0] = static_cast<float>(dstRect.left);
            cb.dstRect[1] = static_cast<float>(dstRect.top);
            cb.dstRect[2] = static_cast<float>(dstDrawW);
            cb.dstRect[3] = static_cast<float>(dstDrawH);
            cb.texDims[0] = static_cast<float>(width);
            cb.texDims[1] = static_cast<float>(height);
            cb.texDims[2] = static_cast<float>(width);
            cb.texDims[3] = static_cast<float>(height);
            cb.modeParams[0] = oneToOne ? 0.0f : (downscaling ? 2.0f : 1.0f);
            cb.modeParams[1] = static_cast<float>(srcDrawW) / static_cast<float>(dstDrawW);
            cb.modeParams[2] = static_cast<float>(srcDrawH) / static_cast<float>(dstDrawH);
            cb.modeParams[3] = 0.0f;
            cb.srcClamp[0] = static_cast<float>(srcRect.left);
            cb.srcClamp[1] = static_cast<float>(srcRect.top);
            cb.srcClamp[2] = static_cast<float>(std::max<LONG>(srcRect.left, srcRect.right - 1));
            cb.srcClamp[3] = static_cast<float>(std::max<LONG>(srcRect.top, srcRect.bottom - 1));
            context_->UpdateSubresource(nv12Cb_.Get(), 0, nullptr, &cb, 0, 0);

            D3D11_VIEWPORT vp = { 0.0f, 0.0f, static_cast<float>(swapW_), static_cast<float>(swapH_), 0.0f, 1.0f };
            context_->IASetInputLayout(nullptr);
            context_->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            context_->RSSetState(nv12Rs_.Get());
            context_->RSSetViewports(1, &vp);
            context_->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFFu);
            context_->OMSetDepthStencilState(nullptr, 0);
            context_->OMSetRenderTargets(1, &bbRtvPtr, nullptr);
            context_->VSSetShader(nv12Vs_.Get(), nullptr, 0);
            context_->PSSetShader(bgra444Ps_.Get(), nullptr, 0);
            ID3D11Buffer* cbRaw = nv12Cb_.Get();
            context_->PSSetConstantBuffers(0, 1, &cbRaw);
            ID3D11SamplerState* sampRaw = nv12LinearSampler_.Get();
            context_->PSSetSamplers(0, 1, &sampRaw);
            ID3D11ShaderResourceView* srvRaw = bgra444Srv_.Get();
            context_->PSSetShaderResources(0, 1, &srvRaw);
            context_->Draw(3, 0);
            ID3D11RenderTargetView* nullRtv = nullptr;
            context_->OMSetRenderTargets(1, &nullRtv, nullptr);
            context_->PSSetShaderResources(0, 1, &nullSrv);
            drawn = true;
        }
    }

    if (!drawn) {
        // Software staging copy fallback if HLSL unavailable
        if (!swBgraTex_ || swBgraW_ != swapW_ || swBgraH_ != swapH_) {
            swBgraTex_.Reset();
            D3D11_TEXTURE2D_DESC sd = {};
            sd.Width = swapW_;
            sd.Height = swapH_;
            sd.MipLevels = 1;
            sd.ArraySize = 1;
            sd.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            sd.SampleDesc.Count = 1;
            sd.Usage = D3D11_USAGE_STAGING;
            sd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
            if (FAILED(device_->CreateTexture2D(&sd, nullptr, swBgraTex_.GetAddressOf())) || !swBgraTex_) {
                outError = "BGRA 4:4:4 fallback staging texture failed";
                return false;
            }
            swBgraW_ = swapW_;
            swBgraH_ = swapH_;
        }
        D3D11_MAPPED_SUBRESOURCE mapped = {};
        if (FAILED(context_->Map(swBgraTex_.Get(), 0, D3D11_MAP_WRITE, 0, &mapped))) return false;
        uint8_t* dstBase = static_cast<uint8_t*>(mapped.pData);
        const uint32_t copyW = std::min(width, swapW_);
        const uint32_t copyH = std::min(height, swapH_);
        for (uint32_t y = 0; y < copyH; ++y) {
            std::memcpy(dstBase + static_cast<size_t>(y) * mapped.RowPitch,
                        lastFrameCpuBgra_.data() + static_cast<size_t>(y) * width * 4u,
                        static_cast<size_t>(copyW) * 4u);
        }
        context_->Unmap(swBgraTex_.Get(), 0);
        context_->CopyResource(backBuffer.Get(), swBgraTex_.Get());
    }

    UINT presentFlags = allowTearing_ ? DXGI_PRESENT_ALLOW_TEARING : 0u;
    hr = swapChain_->Present(0, presentFlags);
    if (hr == DXGI_ERROR_INVALID_CALL && allowTearing_) {
        allowTearing_ = false;
        hr = swapChain_->Present(0, 0);
    }
    if (FAILED(hr)) {
        outError = FormatHr("BGRA 4:4:4 Present failed", hr);
        return false;
    }
    lastPresentTickMs_ = GetTickCount64();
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
    black.RGBA.R = 0.0706f;
    black.RGBA.G = 0.0706f;
    black.RGBA.B = 0.0667f;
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
    if (caps_.isSoftwareWarp || casDisabledFallback_ || !device_ || !context_ || w == 0 || h == 0) {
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
    if (!casSceneTex_ || !casSceneSrv_ || !casSceneRtv_ || casTexW_ != w || casTexH_ != h) {
        casSceneOutView_.Reset();
        casSceneOutViewVpEnum_ = nullptr;
        casSceneRtv_.Reset();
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
        if (FAILED(device_->CreateShaderResourceView(casSceneTex_.Get(), nullptr, casSceneSrv_.GetAddressOf())) || !casSceneSrv_ ||
            FAILED(device_->CreateRenderTargetView(casSceneTex_.Get(), nullptr, casSceneRtv_.GetAddressOf())) || !casSceneRtv_) {
            ResetCasSurfaceResourcesLocked();
            casDisabledFallback_ = true;
            return false;
        }
        casTexW_ = w;
        casTexH_ = h;
    }
    if (videoDevice_ && vpEnum_ && (!casSceneOutView_ || casSceneOutViewVpEnum_ != vpEnum_.Get())) {
        casSceneOutView_.Reset();
        casSceneOutViewVpEnum_ = nullptr;
        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC outDesc = {};
        outDesc.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
        if (SUCCEEDED(videoDevice_->CreateVideoProcessorOutputView(casSceneTex_.Get(), vpEnum_.Get(), &outDesc, casSceneOutView_.GetAddressOf())) && casSceneOutView_) {
            casSceneOutViewVpEnum_ = vpEnum_.Get();
        }
    }
    return true;
}

bool D3D11Renderer::EnsureNv12ShaderPipelineLocked(uint32_t texW, uint32_t texH) {
    if (caps_.isSoftwareWarp || nv12ShaderDisabledFallback_ || !device_ || !context_ || texW < 2u || texH < 2u) {
        return false;
    }
    if (!nv12ShaderCompileAttempted_) {
        nv12ShaderCompileAttempted_ = true;
        FnD3DCompile compileProc = LoadD3DCompileProc();
        if (!compileProc) {
            nv12ShaderDisabledFallback_ = true;
            return false;
        }
        Microsoft::WRL::ComPtr<ID3DBlob> vsBlob;
        Microsoft::WRL::ComPtr<ID3DBlob> psBlob;
        Microsoft::WRL::ComPtr<ID3DBlob> errBlob;
        const SIZE_T srcLen = sizeof(kNv12RenderHlsl) - 1u;
        HRESULT hrVs = compileProc(kNv12RenderHlsl, srcLen, "nv12_render.hlsl", nullptr, nullptr, "VSMain", "vs_4_0", 1u << 15, 0, vsBlob.GetAddressOf(), errBlob.ReleaseAndGetAddressOf());
        HRESULT hrPs = compileProc(kNv12RenderHlsl, srcLen, "nv12_render.hlsl", nullptr, nullptr, "PSMain", "ps_4_0", 1u << 15, 0, psBlob.GetAddressOf(), errBlob.ReleaseAndGetAddressOf());
        if (FAILED(hrVs) || FAILED(hrPs) || !vsBlob || !psBlob ||
            FAILED(device_->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, nv12Vs_.ReleaseAndGetAddressOf())) ||
            FAILED(device_->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, nv12Ps_.ReleaseAndGetAddressOf()))) {
            nv12ShaderDisabledFallback_ = true;
            return false;
        }
        D3D11_BUFFER_DESC cbDesc = {};
        cbDesc.ByteWidth = sizeof(Nv12RenderConstantBuffer);
        cbDesc.Usage = D3D11_USAGE_DEFAULT;
        cbDesc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        if (FAILED(device_->CreateBuffer(&cbDesc, nullptr, nv12Cb_.ReleaseAndGetAddressOf()))) {
            nv12ShaderDisabledFallback_ = true;
            return false;
        }
        D3D11_SAMPLER_DESC sampDesc = {};
        sampDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        sampDesc.AddressU = D3D11_TEXTURE_ADDRESS_CLAMP;
        sampDesc.AddressV = D3D11_TEXTURE_ADDRESS_CLAMP;
        sampDesc.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        sampDesc.ComparisonFunc = D3D11_COMPARISON_NEVER;
        sampDesc.MinLOD = 0.0f;
        sampDesc.MaxLOD = D3D11_FLOAT32_MAX;
        if (FAILED(device_->CreateSamplerState(&sampDesc, nv12LinearSampler_.ReleaseAndGetAddressOf()))) {
            nv12ShaderDisabledFallback_ = true;
            return false;
        }
        D3D11_RASTERIZER_DESC rsDesc = {};
        rsDesc.FillMode = D3D11_FILL_SOLID;
        rsDesc.CullMode = D3D11_CULL_NONE;
        rsDesc.DepthClipEnable = FALSE;
        if (FAILED(device_->CreateRasterizerState(&rsDesc, nv12Rs_.ReleaseAndGetAddressOf()))) {
            nv12ShaderDisabledFallback_ = true;
            return false;
        }
    }
    if (!nv12Vs_ || !nv12Ps_ || !nv12Cb_ || !nv12LinearSampler_ || !nv12Rs_) {
        return false;
    }
    if (!shaderNv12Tex_ || !shaderNv12YSrv_ || !shaderNv12UvSrv_ || shaderNv12W_ != texW || shaderNv12H_ != texH) {
        ResetNv12ShaderSurfaceLocked();
        D3D11_TEXTURE2D_DESC td = {};
        td.Width = texW;
        td.Height = texH;
        td.MipLevels = 1;
        td.ArraySize = 1;
        td.Format = DXGI_FORMAT_NV12;
        td.SampleDesc.Count = 1;
        td.Usage = D3D11_USAGE_DEFAULT;
        td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        if (FAILED(device_->CreateTexture2D(&td, nullptr, shaderNv12Tex_.GetAddressOf())) || !shaderNv12Tex_) {
            nv12ShaderDisabledFallback_ = true;
            return false;
        }
        D3D11_SHADER_RESOURCE_VIEW_DESC yDesc = {};
        yDesc.Format = DXGI_FORMAT_R8_UNORM;
        yDesc.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
        yDesc.Texture2D.MostDetailedMip = 0;
        yDesc.Texture2D.MipLevels = 1;
        D3D11_SHADER_RESOURCE_VIEW_DESC uvDesc = {};
        uvDesc.Format = DXGI_FORMAT_R8G8_UNORM;
        uvDesc.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
        uvDesc.Texture2D.MostDetailedMip = 0;
        uvDesc.Texture2D.MipLevels = 1;
        if (FAILED(device_->CreateShaderResourceView(shaderNv12Tex_.Get(), &yDesc, shaderNv12YSrv_.GetAddressOf())) ||
            FAILED(device_->CreateShaderResourceView(shaderNv12Tex_.Get(), &uvDesc, shaderNv12UvSrv_.GetAddressOf())) ||
            !shaderNv12YSrv_ || !shaderNv12UvSrv_) {
            ResetNv12ShaderSurfaceLocked();
            nv12ShaderDisabledFallback_ = true;
            return false;
        }
        shaderNv12W_ = texW;
        shaderNv12H_ = texH;
    }
    return true;
}

bool D3D11Renderer::RenderNv12ViaHlslLocked(ID3D11Texture2D* nv12Tex, uint32_t subresourceIndex,
                                            const D3D11_TEXTURE2D_DESC& srcDesc,
                                            const RECT& srcRect, const RECT& dstRect,
                                            ID3D11Texture2D* backBuffer, int sharpPct) {
    if (!EnsureNv12ShaderPipelineLocked(srcDesc.Width, srcDesc.Height) || !backBuffer) {
        return false;
    }

    ID3D11RenderTargetView* bbRtvPtr = nullptr;
    for (size_t ri = 0; ri < cachedBackBufferRtvs_.size(); ++ri) {
        if (cachedBackBufferRtvs_[ri].backBufferRaw == backBuffer) {
            bbRtvPtr = cachedBackBufferRtvs_[ri].rtv.Get();
            break;
        }
    }
    if (!bbRtvPtr) {
        Microsoft::WRL::ComPtr<ID3D11RenderTargetView> createdRtv;
        if (SUCCEEDED(device_->CreateRenderTargetView(backBuffer, nullptr, createdRtv.GetAddressOf())) && createdRtv) {
            if (cachedBackBufferRtvs_.size() >= 8) cachedBackBufferRtvs_.clear();
            cachedBackBufferRtvs_.push_back(CachedBackBufferRtv{ backBuffer, createdRtv });
            bbRtvPtr = createdRtv.Get();
        }
    }
    if (!bbRtvPtr) return false;

    const bool useRcas = (sharpPct > 0) && EnsureCasResourcesLocked(swapW_, swapH_) && (casSceneRtv_ != nullptr);
    ID3D11RenderTargetView* stage1Rtv = useRcas ? casSceneRtv_.Get() : bbRtvPtr;

    // Fast VRAM-only slice copy into persistent SRV-bound NV12 texture (<0.05ms, works universally on all D3D11VA arrays)
    ID3D11ShaderResourceView* nullSrvs[2] = { nullptr, nullptr };
    context_->PSSetShaderResources(0, 2, nullSrvs);
    if (nv12Tex != shaderNv12Tex_.Get() || subresourceIndex != 0u) {
        context_->CopySubresourceRegion(shaderNv12Tex_.Get(), 0, 0, 0, 0, nv12Tex, subresourceIndex, nullptr);
    }

    const LONG srcDrawW = std::max<LONG>(1, srcRect.right - srcRect.left);
    const LONG srcDrawH = std::max<LONG>(1, srcRect.bottom - srcRect.top);
    const LONG dstDrawW = std::max<LONG>(1, dstRect.right - dstRect.left);
    const LONG dstDrawH = std::max<LONG>(1, dstRect.bottom - dstRect.top);
    const bool oneToOne = (dstDrawW == srcDrawW) && (dstDrawH == srcDrawH);
    const bool downscaling = (dstDrawW < srcDrawW) || (dstDrawH < srcDrawH);

    Nv12RenderConstantBuffer cb = {};
    cb.srcRect[0] = static_cast<float>(srcRect.left);
    cb.srcRect[1] = static_cast<float>(srcRect.top);
    cb.srcRect[2] = static_cast<float>(srcDrawW);
    cb.srcRect[3] = static_cast<float>(srcDrawH);
    cb.dstRect[0] = static_cast<float>(dstRect.left);
    cb.dstRect[1] = static_cast<float>(dstRect.top);
    cb.dstRect[2] = static_cast<float>(dstDrawW);
    cb.dstRect[3] = static_cast<float>(dstDrawH);
    cb.texDims[0] = static_cast<float>(srcDesc.Width);
    cb.texDims[1] = static_cast<float>(srcDesc.Height);
    cb.texDims[2] = static_cast<float>(std::max<uint32_t>(1u, srcDesc.Width / 2u));
    cb.texDims[3] = static_cast<float>(std::max<uint32_t>(1u, srcDesc.Height / 2u));
    cb.modeParams[0] = oneToOne ? 0.0f : (downscaling ? 2.0f : 1.0f);
    cb.modeParams[1] = static_cast<float>(srcDrawW) / static_cast<float>(dstDrawW);
    cb.modeParams[2] = static_cast<float>(srcDrawH) / static_cast<float>(dstDrawH);
    cb.modeParams[3] = 0.0f;
    cb.srcClamp[0] = static_cast<float>(srcRect.left);
    cb.srcClamp[1] = static_cast<float>(srcRect.top);
    cb.srcClamp[2] = static_cast<float>(std::max<LONG>(srcRect.left, srcRect.right - 1));
    cb.srcClamp[3] = static_cast<float>(std::max<LONG>(srcRect.top, srcRect.bottom - 1));
    context_->UpdateSubresource(nv12Cb_.Get(), 0, nullptr, &cb, 0, 0);

    D3D11_VIEWPORT vp = { 0.0f, 0.0f, static_cast<float>(swapW_), static_cast<float>(swapH_), 0.0f, 1.0f };
    context_->IASetInputLayout(nullptr);
    context_->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    context_->RSSetState(nv12Rs_.Get());
    context_->RSSetViewports(1, &vp);
    context_->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFFu);
    context_->OMSetDepthStencilState(nullptr, 0);
    context_->OMSetRenderTargets(1, &stage1Rtv, nullptr);
    context_->VSSetShader(nv12Vs_.Get(), nullptr, 0);
    context_->PSSetShader(nv12Ps_.Get(), nullptr, 0);
    ID3D11Buffer* nvCbRaw = nv12Cb_.Get();
    context_->PSSetConstantBuffers(0, 1, &nvCbRaw);
    ID3D11SamplerState* sampRaw = nv12LinearSampler_.Get();
    context_->PSSetSamplers(0, 1, &sampRaw);
    ID3D11ShaderResourceView* srvs[2] = { shaderNv12YSrv_.Get(), shaderNv12UvSrv_.Get() };
    context_->PSSetShaderResources(0, 2, srvs);
    context_->Draw(3, 0);

    context_->PSSetShaderResources(0, 2, nullSrvs);

    if (useRcas) {
        const float baseSharp = static_cast<float>(sharpPct) / 100.0f;
        CasConstantBuffer rcasCb = {};
        rcasCb.texW = static_cast<float>(swapW_);
        rcasCb.texH = static_cast<float>(swapH_);
        rcasCb.sharpness = oneToOne
            ? baseSharp
            : (downscaling ? std::min(0.68f, baseSharp * 1.12f) : std::min(0.76f, baseSharp * 1.18f));
        rcasCb.pad0 = 0.0f;
        context_->UpdateSubresource(casCb_.Get(), 0, nullptr, &rcasCb, 0, 0);

        context_->OMSetRenderTargets(1, &bbRtvPtr, nullptr);
        context_->VSSetShader(casVs_.Get(), nullptr, 0);
        context_->PSSetShader(casPs_.Get(), nullptr, 0);
        ID3D11Buffer* casCbRaw = casCb_.Get();
        context_->PSSetConstantBuffers(0, 1, &casCbRaw);
        ID3D11ShaderResourceView* sceneSrvRaw = casSceneSrv_.Get();
        context_->PSSetShaderResources(0, 1, &sceneSrvRaw);
        context_->Draw(3, 0);
        ID3D11ShaderResourceView* nullOne = nullptr;
        context_->PSSetShaderResources(0, 1, &nullOne);
    }

    ID3D11RenderTargetView* nullRtv = nullptr;
    context_->OMSetRenderTargets(1, &nullRtv, nullptr);
    hlslNv12Active_.store(true, std::memory_order_release);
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
    lastFrameWasBgra444_.store(false, std::memory_order_release);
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
    const uint32_t bgPixel = 0xFF121211u; // BGRA: neutral dark studio backdrop matching Theme.VideoBackdrop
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
    lastFrameWasBgra444_.store(false, std::memory_order_release);

    D3D11_TEXTURE2D_DESC srcDesc = {};
    nv12Tex->GetDesc(&srcDesc);
    uint32_t visW = (visibleWidth > 0 && visibleWidth <= srcDesc.Width) ? visibleWidth : srcDesc.Width;
    uint32_t visH = (visibleHeight > 0 && visibleHeight <= srcDesc.Height) ? visibleHeight : srcDesc.Height;
    if (videoW_ != visW || videoH_ != visH) {
        videoW_ = visW;
        videoH_ = visH;
        UpdateCachedViewportRectLocked();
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

    Microsoft::WRL::ComPtr<ID3D11Texture2D> backBuffer;
    HRESULT hr = swapChain_->GetBuffer(0, IID_PPV_ARGS(backBuffer.GetAddressOf()));
    if (FAILED(hr)) { outError = FormatHr("GetBuffer failed", hr); return false; }

    const int sharpPct = std::max(0, std::min(100, sharpnessPct_.load(std::memory_order_acquire)));
    bool renderedByHlsl = RenderNv12ViaHlslLocked(nv12Tex, subresourceIndex, srcDesc, srcRect, dstRect, backBuffer.Get(), sharpPct);

    if (!renderedByHlsl) {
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

        bool casDrawn = false;
        if (sharpPct > 0 && EnsureCasResourcesLocked(swapW_, swapH_) && casSceneOutView_) {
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
                        : (downscaling ? std::min(0.68f, baseSharp * 1.12f) : std::min(0.76f, baseSharp * 1.18f));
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
                            (sincePrevPresent >= 45ULL) ||
                            (lastSnapshotTickMs_ == 0 || nowTick < lastSnapshotTickMs_ || (nowTick - lastSnapshotTickMs_) >= 500ULL);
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
            if (nv12Tex != lastFrameNv12_.Get() || subresourceIndex != 0u) {
                context_->CopySubresourceRegion(lastFrameNv12_.Get(), 0, 0, 0, 0, nv12Tex, subresourceIndex, nullptr);
            }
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
    if (lastFrameWasBgra444_.load(std::memory_order_acquire) || !lastFrameNv12_) {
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
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
        HRESULT hr = device_->CreateTexture2D(&desc, nullptr, cpuUploadNv12_.ReleaseAndGetAddressOf());
        if (FAILED(hr)) {
            desc.BindFlags = D3D11_BIND_DECODER;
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

bool D3D11Renderer::QueryDxgiFrameStatistics(uint32_t& outPresentCount, uint32_t& outSyncRefreshCount, int64_t& outSyncQpcTime) const {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!swapChain_) return false;
    DXGI_FRAME_STATISTICS fs = {};
    HRESULT hr = swapChain_->GetFrameStatistics(&fs);
    if (FAILED(hr)) return false;
    outPresentCount = fs.PresentCount;
    outSyncRefreshCount = fs.SyncRefreshCount;
    outSyncQpcTime = fs.SyncQPCTime.QuadPart;
    return true;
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
