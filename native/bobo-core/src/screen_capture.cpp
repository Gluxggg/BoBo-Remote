#include "screen_capture.h"

#include <algorithm>
#include <cstdio>
#include <cstring>

namespace bobo {

static std::string WideToUtf8Short(const wchar_t* wstr) {
    if (!wstr || !*wstr) return std::string();
    int len = WideCharToMultiByte(CP_UTF8, 0, wstr, -1, nullptr, 0, nullptr, nullptr);
    if (len <= 1) return std::string();
    std::string out(static_cast<size_t>(len - 1), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wstr, -1, &out[0], len, nullptr, nullptr);
    return out;
}

static BOOL CALLBACK MonitorEnumCallback(HMONITOR hMon, HDC, LPRECT, LPARAM lParam) {
    auto* list = reinterpret_cast<std::vector<BoBoMonitorInfo>*>(lParam);
    MONITORINFOEXW mi = {};
    mi.cbSize = sizeof(mi);
    if (!GetMonitorInfoW(hMon, &mi)) return TRUE;

    BoBoMonitorInfo info = {};
    info.index = static_cast<int32_t>(list->size());
    info.left = mi.rcMonitor.left;
    info.top = mi.rcMonitor.top;
    info.width = mi.rcMonitor.right - mi.rcMonitor.left;
    info.height = mi.rcMonitor.bottom - mi.rcMonitor.top;
    info.isPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) ? 1 : 0;

    std::string devName = WideToUtf8Short(mi.szDevice);
    if (devName.rfind("\\\\.\\", 0) == 0) devName = devName.substr(4);
    char label[64] = {};
    std::snprintf(label, sizeof(label), "%s (%dx%d)",
                  devName.empty() ? "Display" : devName.c_str(), info.width, info.height);
    std::strncpy(info.name, label, sizeof(info.name) - 1);
    list->push_back(info);
    return TRUE;
}

std::vector<BoBoMonitorInfo> ScreenCapturer::EnumerateMonitors() {
    std::vector<BoBoMonitorInfo> list;
    EnumDisplayMonitors(nullptr, nullptr, MonitorEnumCallback, reinterpret_cast<LPARAM>(&list));
    std::stable_sort(list.begin(), list.end(), [](const BoBoMonitorInfo& a, const BoBoMonitorInfo& b) {
        return a.isPrimary > b.isPrimary;
    });
    for (size_t i = 0; i < list.size(); ++i) {
        list[i].index = static_cast<int32_t>(i);
    }
    return list;
}

HCURSOR LoadStandardCursor(int32_t shapeId) {
    switch (shapeId) {
        case 0:  return nullptr;
        case 2:  return LoadCursorW(nullptr, IDC_IBEAM);
        case 3:  return LoadCursorW(nullptr, IDC_HAND);
        case 4:  return LoadCursorW(nullptr, IDC_WAIT);
        case 5:  return LoadCursorW(nullptr, IDC_APPSTARTING);
        case 6:  return LoadCursorW(nullptr, IDC_CROSS);
        case 7:  return LoadCursorW(nullptr, IDC_SIZENS);
        case 8:  return LoadCursorW(nullptr, IDC_SIZEWE);
        case 9:  return LoadCursorW(nullptr, IDC_SIZENWSE);
        case 10: return LoadCursorW(nullptr, IDC_SIZENESW);
        case 11: return LoadCursorW(nullptr, IDC_SIZEALL);
        case 12: return LoadCursorW(nullptr, IDC_NO);
        case 13: return LoadCursorW(nullptr, IDC_HELP);
        default: return LoadCursorW(nullptr, IDC_ARROW);
    }
}

bool GetCursorBitmapSize(HCURSOR cursor, SIZE& size, POINT* hotspot) {
    ICONINFO info = {};
    if (!cursor || !GetIconInfo(cursor, &info)) return false;
    BITMAP bitmap = {};
    const bool monochrome = !info.hbmColor;
    HBITMAP image = monochrome ? info.hbmMask : info.hbmColor;
    bool valid = image && GetObjectW(image, sizeof(bitmap), &bitmap) > 0;
    if (info.hbmMask) DeleteObject(info.hbmMask);
    if (info.hbmColor) DeleteObject(info.hbmColor);
    if (!valid) return false;

    // Monochrome cursors store the AND and XOR masks in a double-height bitmap.
    size.cx = bitmap.bmWidth;
    size.cy = monochrome ? bitmap.bmHeight / 2 : bitmap.bmHeight;
    if (hotspot) {
        hotspot->x = static_cast<LONG>(info.xHotspot);
        hotspot->y = static_cast<LONG>(info.yHotspot);
    }
    return size.cx > 0 && size.cy > 0;
}

static HCURSOR ReadHostCursor(POINT& position) {
    CURSORINFO info = {};
    info.cbSize = sizeof(info);
    const bool haveInfo = GetCursorInfo(&info) != FALSE;
    const bool masked = IsPrivacyCursorMasked();
    if (haveInfo) {
        position = info.ptScreenPos;
        if (info.hCursor && ((info.flags & CURSOR_SHOWING) != 0 || masked)) {
            return info.hCursor;
        }
    }

    const uint64_t lastRemote = GetLastRemoteMouseInjectMs();
    // A headless output or a masked hardware cursor can have no cursor handle.
    if ((masked || (lastRemote != 0 && GetTickCount64() - lastRemote <= 10000ULL)) &&
        GetCursorPos(&position)) {
        return LoadStandardCursor(1);
    }
    return nullptr;
}

int32_t ScreenCapturer::DetectStandardCursorShape(SIZE* bitmapSize) {
    POINT position = {};
    HCURSOR cursor = ReadHostCursor(position);
    if (!cursor) {
        if (bitmapSize) *bitmapSize = {};
        return 0;
    }

    // Monitor layout/theme changes can resize a shared cursor without replacing its handle.
    struct CursorSnapshot {
        HCURSOR handle = nullptr;
        uint64_t sampledAt = 0;
        SIZE size = {};
        int32_t shape = 1;
    };
    thread_local CursorSnapshot snapshot;
    uint64_t now = GetTickCount64();
    if (snapshot.handle != cursor || now - snapshot.sampledAt >= 500) {
        snapshot.handle = cursor;
        snapshot.sampledAt = now;
        snapshot.size = {};
        snapshot.shape = 1;
        for (int32_t id = 1; id <= 13; ++id) {
            if (cursor == LoadStandardCursor(id)) {
                snapshot.shape = id;
                break;
            }
        }
        SIZE size = {};
        if (GetCursorBitmapSize(cursor, size)) {
            LONG largest = std::max(size.cx, size.cy);
            if (largest > kMaxCursorDimension) {
                size.cx = std::max<LONG>(1, MulDiv(size.cx, kMaxCursorDimension, largest));
                size.cy = std::max<LONG>(1, MulDiv(size.cy, kMaxCursorDimension, largest));
            }
            snapshot.size = size;
        }
    }
    if (bitmapSize) *bitmapSize = snapshot.size;
    return snapshot.shape;
}

ScreenCapturer::~ScreenCapturer() {
    Shutdown();
}

namespace {
thread_local HDESK t_ownedDesktop = nullptr;
thread_local HDESK t_initialDesktop = nullptr;
thread_local wchar_t t_lastDeskName[64] = {};

bool QueryDesktopNameLower(HDESK hDesk, wchar_t (&outName)[64]) {
    outName[0] = L'\0';
    if (!hDesk) return false;
    DWORD needed = 0;
    if (!GetUserObjectInformationW(hDesk, UOI_NAME, outName, sizeof(outName), &needed)) {
        outName[0] = L'\0';
        return false;
    }
    outName[63] = L'\0';
    return outName[0] != L'\0';
}
} // namespace

bool NeedsInputDesktopSwitch() {
    HDESK curDesk = GetThreadDesktop(GetCurrentThreadId());
    HDESK hInput = OpenInputDesktop(0, FALSE, GENERIC_ALL);
    if (!hInput) {
        hInput = OpenInputDesktop(
            0, FALSE,
            DESKTOP_READOBJECTS | DESKTOP_WRITEOBJECTS | DESKTOP_SWITCHDESKTOP |
                DESKTOP_CREATEWINDOW | DESKTOP_CREATEMENU | DESKTOP_HOOKCONTROL | DESKTOP_JOURNALPLAYBACK);
    }
    if (!hInput) {
        hInput = OpenInputDesktop(0, FALSE, DESKTOP_READOBJECTS | DESKTOP_WRITEOBJECTS);
    }
    if (!hInput) return false;

    wchar_t curName[64] = {};
    wchar_t inName[64] = {};
    QueryDesktopNameLower(curDesk, curName);
    QueryDesktopNameLower(hInput, inName);
    CloseDesktop(hInput);
    if (inName[0] == L'\0') return false;
    return curName[0] == L'\0' || _wcsicmp(curName, inName) != 0;
}

bool SyncThreadToInputDesktop(bool* outSwitched) {
    if (outSwitched) *outSwitched = false;
    HDESK curDesk = GetThreadDesktop(GetCurrentThreadId());
    if (!t_initialDesktop && curDesk) {
        t_initialDesktop = curDesk;
    }

    HDESK hInput = OpenInputDesktop(0, FALSE, GENERIC_ALL);
    if (!hInput) {
        hInput = OpenInputDesktop(
            0, FALSE,
            DESKTOP_READOBJECTS | DESKTOP_WRITEOBJECTS | DESKTOP_SWITCHDESKTOP |
                DESKTOP_CREATEWINDOW | DESKTOP_CREATEMENU | DESKTOP_HOOKCONTROL | DESKTOP_JOURNALPLAYBACK);
    }
    if (!hInput) {
        hInput = OpenInputDesktop(0, FALSE, DESKTOP_READOBJECTS | DESKTOP_WRITEOBJECTS);
    }
    if (!hInput) return false;

    wchar_t curName[64] = {};
    wchar_t inName[64] = {};
    QueryDesktopNameLower(curDesk, curName);
    QueryDesktopNameLower(hInput, inName);

    if (inName[0] != L'\0' && curName[0] != L'\0' && _wcsicmp(curName, inName) == 0) {
        if (t_lastDeskName[0] == L'\0') {
            wcsncpy(t_lastDeskName, inName, 63);
            t_lastDeskName[63] = L'\0';
        }
        CloseDesktop(hInput);
        return true;
    }

    if (!SetThreadDesktop(hInput)) {
        CloseDesktop(hInput);
        return false;
    }

    if (t_ownedDesktop && t_ownedDesktop != hInput && t_ownedDesktop != t_initialDesktop) {
        CloseDesktop(t_ownedDesktop);
    }
    t_ownedDesktop = hInput;

    bool switched = false;
    if (curName[0] != L'\0' && inName[0] != L'\0' && _wcsicmp(curName, inName) != 0) {
        switched = true;
    } else if (t_lastDeskName[0] != L'\0' && inName[0] != L'\0' && _wcsicmp(t_lastDeskName, inName) != 0) {
        switched = true;
    }
    if (inName[0] != L'\0') {
        wcsncpy(t_lastDeskName, inName, 63);
        t_lastDeskName[63] = L'\0';
    }
    if (outSwitched) *outSwitched = switched;
    return true;
}

void ResetThreadDesktopHandle() {
    if (t_ownedDesktop) {
        if (t_initialDesktop && t_initialDesktop != t_ownedDesktop) {
            SetThreadDesktop(t_initialDesktop);
        }
        CloseDesktop(t_ownedDesktop);
        t_ownedDesktop = nullptr;
    }
    t_lastDeskName[0] = L'\0';
}

bool ScreenCapturer::Initialize(int monitorIndex, uint32_t outWidth, uint32_t outHeight, std::string& outError) {
    Shutdown();

    auto monitors = EnumerateMonitors();
    if (monitors.empty()) {
        outError = "No active desktop monitors detected";
        return false;
    }
    if (monitorIndex < 0 || monitorIndex >= static_cast<int>(monitors.size())) {
        monitorIndex = 0;
    }
    monitorIndex_ = monitorIndex;
    activeMonitor_ = monitors[static_cast<size_t>(monitorIndex)];

    uint32_t targetW = (outWidth >= 320 && outWidth <= 4096) ? outWidth : static_cast<uint32_t>(activeMonitor_.width);
    uint32_t targetH = (outHeight >= 240 && outHeight <= 2560) ? outHeight : static_cast<uint32_t>(activeMonitor_.height);
    // Align to 16x8 so hardware H.265/H.264 encoders never pad unaligned right/bottom edges with green chroma (U=0,V=0)
    outW_ = targetW & ~15u;
    outH_ = targetH & ~7u;
    if (outW_ < 320) outW_ = 320;
    if (outH_ < 240) outH_ = 240;

    dxgiReady_ = InitDxgiForMonitor(activeMonitor_);
    return true;
}

bool ScreenCapturer::InitDxgiForMonitor(const BoBoMonitorInfo& mon) {
    lastInitDxgiHr_ = S_OK;
    Microsoft::WRL::ComPtr<IDXGIFactory1> factory;
    HRESULT fhr = CreateDXGIFactory1(__uuidof(IDXGIFactory1), reinterpret_cast<void**>(factory.GetAddressOf()));
    if (FAILED(fhr)) {
        lastInitDxgiHr_ = fhr;
        return false;
    }

    // Two passes: pass 0 matches exact coordinates, pass 1 falls back to nth attached output (handles non-DPI-aware callers)
    for (int pass = 0; pass < 2; ++pass) {
        int attachedIdx = 0;
        for (UINT aIdx = 0;; ++aIdx) {
            Microsoft::WRL::ComPtr<IDXGIAdapter1> adapter;
            if (factory->EnumAdapters1(aIdx, adapter.GetAddressOf()) == DXGI_ERROR_NOT_FOUND) break;

            for (UINT oIdx = 0;; ++oIdx) {
                Microsoft::WRL::ComPtr<IDXGIOutput> output;
                if (adapter->EnumOutputs(oIdx, output.GetAddressOf()) == DXGI_ERROR_NOT_FOUND) break;

                DXGI_OUTPUT_DESC od = {};
                if (FAILED(output->GetDesc(&od)) || !od.AttachedToDesktop) continue;
                int curAttached = attachedIdx++;
                if (pass == 0) {
                    if (od.DesktopCoordinates.left != mon.left || od.DesktopCoordinates.top != mon.top) continue;
                } else {
                    if (curAttached != monitorIndex_ && monitorIndex_ != 0) continue;
                    if (monitorIndex_ == 0 && curAttached != 0) continue;
                }

                Microsoft::WRL::ComPtr<IDXGIOutput1> output1;
                if (FAILED(output.As(&output1))) continue;

                const D3D_FEATURE_LEVEL levels[] = {
                    D3D_FEATURE_LEVEL_11_1,
                    D3D_FEATURE_LEVEL_11_0,
                    D3D_FEATURE_LEVEL_10_1,
                    D3D_FEATURE_LEVEL_10_0
                };
                D3D_FEATURE_LEVEL chosen = D3D_FEATURE_LEVEL_11_0;
                UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT;
                HRESULT hr = D3D11CreateDevice(
                    adapter.Get(),
                    D3D_DRIVER_TYPE_UNKNOWN,
                    nullptr,
                    flags,
                    levels,
                    static_cast<UINT>(sizeof(levels) / sizeof(levels[0])),
                    D3D11_SDK_VERSION,
                    device_.ReleaseAndGetAddressOf(),
                    &chosen,
                    context_.ReleaseAndGetAddressOf());
                if (FAILED(hr)) {
                    flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
                    hr = D3D11CreateDevice(
                        adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, flags,
                        levels, static_cast<UINT>(sizeof(levels) / sizeof(levels[0])),
                        D3D11_SDK_VERSION, device_.ReleaseAndGetAddressOf(), &chosen, context_.ReleaseAndGetAddressOf());
                }
                if (FAILED(hr)) {
                    lastInitDxgiHr_ = hr;
                    continue;
                }

                hr = output1->DuplicateOutput(device_.Get(), duplication_.ReleaseAndGetAddressOf());
                if (FAILED(hr)) {
                    lastInitDxgiHr_ = hr;
                    device_.Reset();
                    context_.Reset();
                    continue;
                }

                device_.As(&videoDevice_);
                context_.As(&videoContext_);
                Microsoft::WRL::ComPtr<ID3D10Multithread> mt;
                if (SUCCEEDED(device_.As(&mt)) && mt) {
                    mt->SetMultithreadProtected(TRUE);
                }
                ++deviceGen_;
                return true;
            }
        }
    }
    return false;
}

bool ScreenCapturer::EnsureColorConverter(uint32_t srcW, uint32_t srcH) {
    if (!device_ || !context_ || !videoDevice_ || !videoContext_) return false;
    bool allSlotsReady = (vp_ != nullptr && nv12StagingTex_ != nullptr && vpSrcW_ == srcW && vpSrcH_ == srcH);
    if (allSlotsReady) {
        for (int s = 0; s < kGpuNv12Slots; ++s) {
            if (!nv12GpuTex_[s]) { allSlotsReady = false; break; }
        }
        if (allSlotsReady) return true;
    }

    vp_.Reset();
    vpEnum_.Reset();
    vpInView_.Reset();
    vpInViewSrcTex_ = nullptr;
    for (int s = 0; s < kGpuNv12Slots; ++s) {
        vpOutViews_[s].Reset();
        nv12GpuTex_[s].Reset();
    }
    lastProducedGpuTex_ = nullptr;
    lastProducedGpuSlot_ = -1;
    nv12StagingTex_.Reset();

    D3D11_VIDEO_PROCESSOR_CONTENT_DESC desc = {};
    desc.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
    desc.InputWidth = srcW;
    desc.InputHeight = srcH;
    desc.OutputWidth = outW_;
    desc.OutputHeight = outH_;
    bool scaling = (srcW != outW_ || srcH != outH_);
    desc.Usage = scaling ? D3D11_VIDEO_USAGE_OPTIMAL_QUALITY : D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;

    HRESULT hrEnum = videoDevice_->CreateVideoProcessorEnumerator(&desc, vpEnum_.GetAddressOf());
    if (FAILED(hrEnum) && desc.Usage != D3D11_VIDEO_USAGE_PLAYBACK_NORMAL) {
        desc.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
        hrEnum = videoDevice_->CreateVideoProcessorEnumerator(&desc, vpEnum_.GetAddressOf());
    }
    if (FAILED(hrEnum)) return false;

    UINT nv12Support = 0;
    if (FAILED(vpEnum_->CheckVideoProcessorFormat(DXGI_FORMAT_NV12, &nv12Support)) ||
        (nv12Support & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT) == 0) {
        return false;
    }

    if (FAILED(videoDevice_->CreateVideoProcessor(vpEnum_.Get(), 0, vp_.GetAddressOf()))) return false;

    D3D11_VIDEO_PROCESSOR_COLOR_SPACE inCs = {};
    inCs.Usage = 0;
    inCs.RGB_Range = 0; // Full 0-255
    inCs.YCbCr_Matrix = 1; // BT.709
    inCs.Nominal_Range = 2;
    videoContext_->VideoProcessorSetStreamColorSpace(vp_.Get(), 0, &inCs);

    D3D11_VIDEO_PROCESSOR_COLOR_SPACE outCs = {};
    outCs.Usage = 0;
    outCs.RGB_Range = 0;
    outCs.YCbCr_Matrix = 1; // BT.709
    outCs.Nominal_Range = 1; // Studio 16-235
    videoContext_->VideoProcessorSetOutputColorSpace(vp_.Get(), &outCs);
    videoContext_->VideoProcessorSetStreamAutoProcessingMode(vp_.Get(), 0, FALSE);

    D3D11_TEXTURE2D_DESC td = {};
    td.Width = outW_;
    td.Height = outH_;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = DXGI_FORMAT_NV12;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    for (int s = 0; s < kGpuNv12Slots; ++s) {
        if (FAILED(device_->CreateTexture2D(&td, nullptr, nv12GpuTex_[s].GetAddressOf()))) {
            td.BindFlags = D3D11_BIND_RENDER_TARGET;
            if (FAILED(device_->CreateTexture2D(&td, nullptr, nv12GpuTex_[s].GetAddressOf()))) return false;
        }
        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC outDesc = {};
        outDesc.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
        if (FAILED(videoDevice_->CreateVideoProcessorOutputView(nv12GpuTex_[s].Get(), vpEnum_.Get(), &outDesc, vpOutViews_[s].ReleaseAndGetAddressOf()))) {
            return false;
        }
    }

    RECT srcRect = { 0, 0, static_cast<LONG>(srcW), static_cast<LONG>(srcH) };
    RECT dstRect = { 0, 0, static_cast<LONG>(outW_), static_cast<LONG>(outH_) };
    videoContext_->VideoProcessorSetStreamSourceRect(vp_.Get(), 0, TRUE, &srcRect);
    videoContext_->VideoProcessorSetStreamDestRect(vp_.Get(), 0, TRUE, &dstRect);
    videoContext_->VideoProcessorSetOutputTargetRect(vp_.Get(), TRUE, &dstRect);

    D3D11_TEXTURE2D_DESC sd = td;
    sd.Usage = D3D11_USAGE_STAGING;
    sd.BindFlags = 0;
    sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    if (FAILED(device_->CreateTexture2D(&sd, nullptr, nv12StagingTex_.GetAddressOf()))) return false;

    vpSrcW_ = srcW;
    vpSrcH_ = srcH;
    gpuSlot_ = 0;
    lastProducedGpuSlot_ = -1;
    return true;
}

bool ScreenCapturer::ConvertBgraTextureToGpuNv12(ID3D11Texture2D* bgraTex, ID3D11Texture2D** outGpuNv12,
                                                 int targetGpuSlot, int* outUsedGpuSlot) {
    if (outGpuNv12) *outGpuNv12 = nullptr;
    if (outUsedGpuSlot) *outUsedGpuSlot = -1;
    if (!bgraTex || !device_ || !context_) return false;
    D3D11_TEXTURE2D_DESC srcDesc = {};
    bgraTex->GetDesc(&srcDesc);

    if (!EnsureColorConverter(srcDesc.Width, srcDesc.Height)) return false;

    ID3D11Texture2D* vpSrcTex = lastDesktopTex_ ? lastDesktopTex_.Get() : bgraTex;
    int slot = (targetGpuSlot >= 0 && targetGpuSlot < kGpuNv12Slots) ? targetGpuSlot : gpuSlot_;
    ID3D11Texture2D* targetTex = nv12GpuTex_[slot].Get();
    ID3D11VideoProcessorOutputView* outViewPtr = vpOutViews_[slot].Get();
    if (!targetTex || !outViewPtr) return false;

    Microsoft::WRL::ComPtr<ID3D11VideoProcessorInputView> tempInView;
    ID3D11VideoProcessorInputView* inViewPtr = nullptr;
    if (lastDesktopTex_ && vpSrcTex == lastDesktopTex_.Get()) {
        if (!vpInView_ || vpInViewSrcTex_ != vpSrcTex) {
            vpInView_.Reset();
            vpInViewSrcTex_ = nullptr;
            D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC inDesc = {};
            inDesc.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
            if (FAILED(videoDevice_->CreateVideoProcessorInputView(vpSrcTex, vpEnum_.Get(), &inDesc, vpInView_.GetAddressOf()))) {
                vp_.Reset();
                vpEnum_.Reset();
                vpInView_.Reset();
                for (int s = 0; s < kGpuNv12Slots; ++s) vpOutViews_[s].Reset();
                videoContext_.Reset();
                videoDevice_.Reset();
                return false;
            }
            vpInViewSrcTex_ = vpSrcTex;
        }
        inViewPtr = vpInView_.Get();
    } else {
        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC inDesc = {};
        inDesc.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
        if (FAILED(videoDevice_->CreateVideoProcessorInputView(vpSrcTex, vpEnum_.Get(), &inDesc, tempInView.GetAddressOf()))) {
            vp_.Reset();
            vpEnum_.Reset();
            vpInView_.Reset();
            vpInViewSrcTex_ = nullptr;
            for (int s = 0; s < kGpuNv12Slots; ++s) vpOutViews_[s].Reset();
            videoContext_.Reset();
            videoDevice_.Reset();
            return false;
        }
        inViewPtr = tempInView.Get();
    }

    D3D11_VIDEO_PROCESSOR_STREAM stream = {};
    stream.Enable = TRUE;
    stream.pInputSurface = inViewPtr;
    if (FAILED(videoContext_->VideoProcessorBlt(vp_.Get(), outViewPtr, 0, 1, &stream))) {
        vp_.Reset();
        vpEnum_.Reset();
        vpInView_.Reset();
        vpInViewSrcTex_ = nullptr;
        for (int s = 0; s < kGpuNv12Slots; ++s) vpOutViews_[s].Reset();
        videoContext_.Reset();
        videoDevice_.Reset();
        return false;
    }

    context_->Flush();
    if (targetGpuSlot < 0 || targetGpuSlot >= kGpuNv12Slots) {
        gpuSlot_ = (slot + 1) % kGpuNv12Slots;
    }
    lastProducedGpuTex_ = targetTex;
    lastProducedGpuSlot_ = slot;
    if (outGpuNv12) *outGpuNv12 = targetTex;
    if (outUsedGpuSlot) *outUsedGpuSlot = slot;
    return true;
}

bool ScreenCapturer::ConvertBgraTextureToCpuNv12(ID3D11Texture2D* bgraTex, std::vector<uint8_t>& outNv12) {
    if (!bgraTex || !device_ || !context_) return false;
    D3D11_TEXTURE2D_DESC srcDesc = {};
    bgraTex->GetDesc(&srcDesc);

    ID3D11Texture2D* gpuNv12 = nullptr;
    if (ConvertBgraTextureToGpuNv12(bgraTex, &gpuNv12) && gpuNv12 && nv12StagingTex_) {
        context_->CopyResource(nv12StagingTex_.Get(), gpuNv12);
        D3D11_MAPPED_SUBRESOURCE mapped = {};
        if (SUCCEEDED(context_->Map(nv12StagingTex_.Get(), 0, D3D11_MAP_READ, 0, &mapped))) {
            outNv12.resize(static_cast<size_t>(outW_) * static_cast<size_t>(outH_) * 3 / 2);
            const uint8_t* srcY = static_cast<const uint8_t*>(mapped.pData);
            uint8_t* dstY = outNv12.data();
            for (uint32_t row = 0; row < outH_; ++row) {
                std::memcpy(dstY + row * outW_, srcY + row * mapped.RowPitch, outW_);
            }
            const uint8_t* srcUv = srcY + mapped.RowPitch * outH_;
            uint8_t* dstUv = dstY + outW_ * outH_;
            uint32_t uvRows = outH_ / 2;
            for (uint32_t row = 0; row < uvRows; ++row) {
                std::memcpy(dstUv + row * outW_, srcUv + row * mapped.RowPitch, outW_);
            }
            context_->Unmap(nv12StagingTex_.Get(), 0);
            return true;
        }
    }

    // GPU VideoProcessor NV12 output unsupported -> reuse cached BGRA staging texture and convert on CPU
    if (!bgraStagingTex_ || bgraStageW_ != srcDesc.Width || bgraStageH_ != srcDesc.Height) {
        bgraStagingTex_.Reset();
        D3D11_TEXTURE2D_DESC sd = srcDesc;
        sd.Usage = D3D11_USAGE_STAGING;
        sd.BindFlags = 0;
        sd.MiscFlags = 0;
        sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (FAILED(device_->CreateTexture2D(&sd, nullptr, bgraStagingTex_.GetAddressOf()))) return false;
        bgraStageW_ = srcDesc.Width;
        bgraStageH_ = srcDesc.Height;
    }
    context_->CopyResource(bgraStagingTex_.Get(), bgraTex);

    D3D11_MAPPED_SUBRESOURCE mapped = {};
    if (FAILED(context_->Map(bgraStagingTex_.Get(), 0, D3D11_MAP_READ, 0, &mapped))) return false;
    outNv12.resize(static_cast<size_t>(outW_) * static_cast<size_t>(outH_) * 3 / 2);
    BgraBufferToNv12(static_cast<const uint8_t*>(mapped.pData), srcDesc.Width, srcDesc.Height, mapped.RowPitch,
                     outNv12.data(), outW_, outH_);
    context_->Unmap(bgraStagingTex_.Get(), 0);
    return true;
}

bool ScreenCapturer::HasCursorMovedOrChanged(bool& outVisible, POINT& outPt, HCURSOR& outHandle) const {
    outPt = POINT{ -99999, -99999 };
    outHandle = ReadHostCursor(outPt);
    outVisible = outHandle != nullptr;
    return outVisible != lastCursorVisible_ ||
           (outVisible && (outHandle != lastCursorHandle_ ||
                           outPt.x != lastCursorPos_.x || outPt.y != lastCursorPos_.y));
}

bool ScreenCapturer::CaptureNv12Frame(int timeoutMs, std::vector<uint8_t>& outNv12, bool& outChanged, std::string& outError) {
    ID3D11Texture2D* ignoredGpu = nullptr;
    return CaptureFrame(timeoutMs, false, true, true, &ignoredGpu, outNv12, outChanged, outError);
}

bool ScreenCapturer::CaptureFrame(int timeoutMs, bool preferGpuNv12, bool compositeCursor, bool forceProduce,
                                  ID3D11Texture2D** outGpuNv12, std::vector<uint8_t>& outCpuNv12,
                                  bool& outChanged, std::string& outError,
                                  int targetGpuSlot, int* outGpuSlot,
                                  bool* outDeviceResetRequested) {
    if (outGpuNv12) *outGpuNv12 = nullptr;
    if (outGpuSlot) *outGpuSlot = -1;
    if (outDeviceResetRequested) *outDeviceResetRequested = false;
    outChanged = false;
    HRESULT lastDxgiHr = S_OK;

    if (dxgiReady_ && duplication_) {
        DXGI_OUTDUPL_FRAME_INFO frameInfo = {};
        Microsoft::WRL::ComPtr<IDXGIResource> desktopRes;
        HRESULT hr = duplication_->AcquireNextFrame(static_cast<UINT>(timeoutMs > 0 ? timeoutMs : 0),
                                                    &frameInfo, desktopRes.GetAddressOf());
        lastDxgiHr = hr;
        if (SUCCEEDED(hr)) {
            bool desktopDirty = (!hasFirstFrame_) ||
                                (frameInfo.LastPresentTime.QuadPart != 0) ||
                                (frameInfo.AccumulatedFrames > 0);
            bool ok = false;
            if (desktopDirty) {
                Microsoft::WRL::ComPtr<ID3D11Texture2D> desktopTex;
                if (SUCCEEDED(desktopRes.As(&desktopTex)) && desktopTex) {
                    D3D11_TEXTURE2D_DESC td = {};
                    desktopTex->GetDesc(&td);
                    if (!lastDesktopTex_ || lastDesktopW_ != td.Width || lastDesktopH_ != td.Height) {
                        vpInView_.Reset();
                        vpInViewSrcTex_ = nullptr;
                        lastDesktopTex_.Reset();
                        lastDesktopW_ = 0;
                        lastDesktopH_ = 0;
                        D3D11_TEXTURE2D_DESC copyDesc = td;
                        copyDesc.Usage = D3D11_USAGE_DEFAULT;
                        copyDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
                        copyDesc.CPUAccessFlags = 0;
                        copyDesc.MiscFlags = 0;
                        if (FAILED(device_->CreateTexture2D(&copyDesc, nullptr, lastDesktopTex_.ReleaseAndGetAddressOf()))) {
                            copyDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
                            device_->CreateTexture2D(&copyDesc, nullptr, lastDesktopTex_.ReleaseAndGetAddressOf());
                        }
                        if (lastDesktopTex_) {
                            lastDesktopW_ = td.Width;
                            lastDesktopH_ = td.Height;
                        }
                    }
                    if (lastDesktopTex_) {
                        context_->CopyResource(lastDesktopTex_.Get(), desktopTex.Get());
                    }

                    if (preferGpuNv12 && !compositeCursor) {
                        ID3D11Texture2D* gpuTex = nullptr;
                        int usedSlot = -1;
                        if (ConvertBgraTextureToGpuNv12(desktopTex.Get(), &gpuTex, targetGpuSlot, &usedSlot) && gpuTex) {
                            if (outGpuNv12) *outGpuNv12 = gpuTex;
                            if (outGpuSlot) *outGpuSlot = usedSlot;
                            hasFirstFrame_ = true;
                            outChanged = true;
                            ok = true;
                        }
                    }
                    if (!ok) {
                        ok = ConvertBgraTextureToCpuNv12(desktopTex.Get(), lastCleanNv12_);
                        if (ok) {
                            outCpuNv12 = lastCleanNv12_;
                            if (compositeCursor) {
                                CompositeHostCursorIntoNv12(outCpuNv12);
                            }
                            hasFirstFrame_ = true;
                            outChanged = true;
                        }
                    }
                }
                duplication_->ReleaseFrame();
                if (ok) return true;
            } else {
                // Pointer-only DXGI update: zero desktop pixels changed!
                duplication_->ReleaseFrame();
                if (preferGpuNv12 && !compositeCursor && lastProducedGpuTex_) {
                    if (forceProduce) {
                        if (targetGpuSlot < 0 || lastProducedGpuSlot_ == targetGpuSlot) {
                            if (outGpuNv12) *outGpuNv12 = lastProducedGpuTex_;
                            if (outGpuSlot) *outGpuSlot = lastProducedGpuSlot_;
                        } else if (lastDesktopTex_) {
                            ID3D11Texture2D* gpuTex = nullptr;
                            int usedSlot = -1;
                            if (ConvertBgraTextureToGpuNv12(lastDesktopTex_.Get(), &gpuTex, targetGpuSlot, &usedSlot) && gpuTex) {
                                if (outGpuNv12) *outGpuNv12 = gpuTex;
                                if (outGpuSlot) *outGpuSlot = usedSlot;
                            }
                        }
                    }
                    outChanged = false;
                    return true;
                }
                if (compositeCursor && !lastCleanNv12_.empty()) {
                    bool vis = false; POINT pt = {}; HCURSOR hc = nullptr;
                    bool curMoved = HasCursorMovedOrChanged(vis, pt, hc);
                    if (curMoved || forceProduce) {
                        outCpuNv12 = lastCleanNv12_;
                        CompositeHostCursorIntoNv12(outCpuNv12);
                        outChanged = curMoved;
                    }
                    return true;
                }
                if (lastDesktopTex_ && forceProduce) {
                    if (preferGpuNv12 && !compositeCursor) {
                        ID3D11Texture2D* gpuTex = nullptr;
                        int usedSlot = -1;
                        if (ConvertBgraTextureToGpuNv12(lastDesktopTex_.Get(), &gpuTex, targetGpuSlot, &usedSlot) && gpuTex) {
                            if (outGpuNv12) *outGpuNv12 = gpuTex;
                            if (outGpuSlot) *outGpuSlot = usedSlot;
                            return true;
                        }
                    }
                    if (ConvertBgraTextureToCpuNv12(lastDesktopTex_.Get(), lastCleanNv12_)) {
                        outCpuNv12 = lastCleanNv12_;
                        if (compositeCursor) CompositeHostCursorIntoNv12(outCpuNv12);
                        return true;
                    }
                }
                if (hasFirstFrame_) return true;
            }
        } else if (hr == DXGI_ERROR_WAIT_TIMEOUT) {
            if (hasFirstFrame_) {
                if (preferGpuNv12 && !compositeCursor && lastProducedGpuTex_) {
                    if (forceProduce) {
                        if (targetGpuSlot < 0 || lastProducedGpuSlot_ == targetGpuSlot) {
                            if (outGpuNv12) *outGpuNv12 = lastProducedGpuTex_;
                            if (outGpuSlot) *outGpuSlot = lastProducedGpuSlot_;
                        } else if (lastDesktopTex_) {
                            ID3D11Texture2D* gpuTex = nullptr;
                            int usedSlot = -1;
                            if (ConvertBgraTextureToGpuNv12(lastDesktopTex_.Get(), &gpuTex, targetGpuSlot, &usedSlot) && gpuTex) {
                                if (outGpuNv12) *outGpuNv12 = gpuTex;
                                if (outGpuSlot) *outGpuSlot = usedSlot;
                            }
                        }
                    }
                    outChanged = false;
                    return true;
                }
                if (compositeCursor) {
                    bool vis = false; POINT pt = {}; HCURSOR hc = nullptr;
                    bool curMoved = HasCursorMovedOrChanged(vis, pt, hc);
                    if (!curMoved && !forceProduce) {
                        outChanged = false;
                        return true;
                    }
                    if (!lastCleanNv12_.empty()) {
                        outCpuNv12 = lastCleanNv12_;
                        CompositeHostCursorIntoNv12(outCpuNv12);
                        outChanged = curMoved;
                        return true;
                    }
                }
                if (lastDesktopTex_) {
                    if (!forceProduce) {
                        outChanged = false;
                        return true;
                    }
                    if (preferGpuNv12 && !compositeCursor) {
                        ID3D11Texture2D* gpuTex = nullptr;
                        int usedSlot = -1;
                        if (ConvertBgraTextureToGpuNv12(lastDesktopTex_.Get(), &gpuTex, targetGpuSlot, &usedSlot) && gpuTex) {
                            if (outGpuNv12) *outGpuNv12 = gpuTex;
                            if (outGpuSlot) *outGpuSlot = usedSlot;
                            return true;
                        }
                    }
                    if (ConvertBgraTextureToCpuNv12(lastDesktopTex_.Get(), lastCleanNv12_)) {
                        outCpuNv12 = lastCleanNv12_;
                        if (compositeCursor) CompositeHostCursorIntoNv12(outCpuNv12);
                        return true;
                    }
                }
            }
            // No first DXGI frame yet -> grab via GDI for immediate first frame
            if (CaptureViaGdi(lastCleanNv12_)) {
                outCpuNv12 = lastCleanNv12_;
                if (compositeCursor) CompositeHostCursorIntoNv12(outCpuNv12);
                hasFirstFrame_ = true;
                outChanged = true;
                return true;
            }
            char diag[160];
            std::snprintf(diag, sizeof(diag), "DXGI timeout (0x%08lX) and GDI BitBlt failed (gle=%lu)",
                          static_cast<unsigned long>(hr), static_cast<unsigned long>(GetLastError()));
            outError = diag;
            return false;
        } else if (hr == DXGI_ERROR_ACCESS_LOST || hr == DXGI_ERROR_INVALID_CALL) {
            if (outDeviceResetRequested) {
                duplication_.Reset();
                *outDeviceResetRequested = true;
                outError = "DXGI_ACCESS_LOST_REINIT";
                return false;
            }
            duplication_.Reset();
            lastDesktopTex_.Reset();
            lastDesktopW_ = 0;
            lastDesktopH_ = 0;
            vp_.Reset();
            vpEnum_.Reset();
            vpInView_.Reset();
    vpInViewSrcTex_ = nullptr;
    for (int s = 0; s < kGpuNv12Slots; ++s) {
        vpOutViews_[s].Reset();
        nv12GpuTex_[s].Reset();
    }
            lastProducedGpuTex_ = nullptr;
            lastProducedGpuSlot_ = -1;
            nv12StagingTex_.Reset();
            bgraStagingTex_.Reset();
            bgraStageW_ = 0;
            bgraStageH_ = 0;
            vpSrcW_ = 0;
            vpSrcH_ = 0;
            auto freshMonitors = EnumerateMonitors();
            if (!freshMonitors.empty()) {
                int idx = (monitorIndex_ >= 0 && monitorIndex_ < static_cast<int>(freshMonitors.size()))
                    ? monitorIndex_ : 0;
                activeMonitor_ = freshMonitors[static_cast<size_t>(idx)];
            }
            dxgiReady_ = InitDxgiForMonitor(activeMonitor_);
        }
    }

    // Reliable GDI fallback (covers UAC/hybrid GPU/RDP transitions cleanly)
    if (CaptureViaGdi(lastCleanNv12_)) {
        outCpuNv12 = lastCleanNv12_;
        if (compositeCursor) CompositeHostCursorIntoNv12(outCpuNv12);
        hasFirstFrame_ = true;
        outChanged = true;
        return true;
    }
    char diag[224];
    std::snprintf(diag, sizeof(diag), "DXGI (ready=%d initHr=0x%08lX acqHr=0x%08lX) and GDI BitBlt failed (gle=%lu)",
                  dxgiReady_ ? 1 : 0, static_cast<unsigned long>(lastInitDxgiHr_),
                  static_cast<unsigned long>(lastDxgiHr), static_cast<unsigned long>(GetLastError()));
    outError = diag;
    return false;
}

bool ScreenCapturer::CaptureViaGdi(std::vector<uint8_t>& outNv12) {
    uint32_t w = static_cast<uint32_t>(activeMonitor_.width > 0 ? activeMonitor_.width : GetSystemMetrics(SM_CXSCREEN));
    uint32_t h = static_cast<uint32_t>(activeMonitor_.height > 0 ? activeMonitor_.height : GetSystemMetrics(SM_CYSCREEN));
    if (w < 16 || h < 16) return false;

    HDC screenDc = GetDC(nullptr);
    if (!screenDc) return false;

    if (!memDc_ || !dibBmp_ || dibW_ != w || dibH_ != h) {
        if (dibBmp_) { DeleteObject(dibBmp_); dibBmp_ = nullptr; }
        if (memDc_) { DeleteDC(memDc_); memDc_ = nullptr; }
        memDc_ = CreateCompatibleDC(screenDc);
        BITMAPINFO bmi = {};
        bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        bmi.bmiHeader.biWidth = static_cast<LONG>(w);
        bmi.bmiHeader.biHeight = -static_cast<LONG>(h); // top-down DIB
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = BI_RGB;
        void* bits = nullptr;
        dibBmp_ = CreateDIBSection(screenDc, &bmi, DIB_RGB_COLORS, &bits, nullptr, 0);
        dibBits_ = static_cast<uint8_t*>(bits);
        dibW_ = w;
        dibH_ = h;
    }

    bool ok = false;
    if (memDc_ && dibBmp_ && dibBits_) {
        HGDIOBJ oldObj = SelectObject(memDc_, dibBmp_);
        if (BitBlt(memDc_, 0, 0, static_cast<int>(w), static_cast<int>(h),
                   screenDc, activeMonitor_.left, activeMonitor_.top, SRCCOPY)) {
            outNv12.resize(static_cast<size_t>(outW_) * static_cast<size_t>(outH_) * 3 / 2);
            BgraBufferToNv12(dibBits_, w, h, w * 4, outNv12.data(), outW_, outH_);
            ok = true;
        }
        SelectObject(memDc_, oldObj);
    }

    ReleaseDC(nullptr, screenDc);
    return ok;
}

void ScreenCapturer::BgraBufferToNv12(const uint8_t* bgra, uint32_t srcW, uint32_t srcH, uint32_t srcStride,
                                      uint8_t* nv12Out, uint32_t dstW, uint32_t dstH) {
    uint8_t* dstY = nv12Out;
    uint8_t* dstUv = nv12Out + static_cast<size_t>(dstW) * static_cast<size_t>(dstH);

    // Precompute X byte-offset table to eliminate inner-loop 64-bit divisions (~6x faster!)
    std::vector<uint32_t> xOff(dstW);
    if (srcW == dstW) {
        for (uint32_t x = 0; x < dstW; ++x) xOff[x] = x * 4u;
    } else {
        for (uint32_t x = 0; x < dstW; ++x) {
            uint32_t sx = static_cast<uint32_t>((static_cast<uint64_t>(x) * srcW) / dstW);
            if (sx >= srcW) sx = srcW - 1;
            xOff[x] = sx * 4u;
        }
    }
    const uint32_t* xOffPtr = xOff.data();

    for (uint32_t y = 0; y < dstH; ++y) {
        uint32_t sy = (srcH == dstH) ? y : static_cast<uint32_t>((static_cast<uint64_t>(y) * srcH) / dstH);
        if (sy >= srcH) sy = srcH - 1;
        const uint8_t* row = bgra + static_cast<size_t>(sy) * srcStride;
        uint8_t* yRow = dstY + static_cast<size_t>(y) * dstW;
        bool writeUv = ((y & 1u) == 0u);
        uint8_t* uvRow = writeUv ? (dstUv + static_cast<size_t>(y >> 1) * dstW) : nullptr;

        if (writeUv) {
            for (uint32_t x = 0; x < dstW; x += 2) {
                const uint8_t* p0 = row + xOffPtr[x];
                int b0 = p0[0], g0 = p0[1], r0 = p0[2];
                int y0 = ((47 * r0 + 157 * g0 + 16 * b0 + 128) >> 8) + 16;
                yRow[x] = static_cast<uint8_t>(y0 < 16 ? 16 : (y0 > 235 ? 235 : y0));

                int uVal = ((-26 * r0 - 87 * g0 + 112 * b0 + 128) >> 8) + 128;
                int vVal = ((112 * r0 - 102 * g0 - 10 * b0 + 128) >> 8) + 128;
                uvRow[x] = static_cast<uint8_t>(uVal < 16 ? 16 : (uVal > 240 ? 240 : uVal));
                uvRow[x + 1] = static_cast<uint8_t>(vVal < 16 ? 16 : (vVal > 240 ? 240 : vVal));

                const uint8_t* p1 = row + xOffPtr[x + 1];
                int y1 = ((47 * p1[2] + 157 * p1[1] + 16 * p1[0] + 128) >> 8) + 16;
                yRow[x + 1] = static_cast<uint8_t>(y1 < 16 ? 16 : (y1 > 235 ? 235 : y1));
            }
        } else {
            for (uint32_t x = 0; x < dstW; ++x) {
                const uint8_t* px = row + xOffPtr[x];
                int yVal = ((47 * px[2] + 157 * px[1] + 16 * px[0] + 128) >> 8) + 16;
                yRow[x] = static_cast<uint8_t>(yVal < 16 ? 16 : (yVal > 235 ? 235 : yVal));
            }
        }
    }
}

void ScreenCapturer::UpdateCursorShapeCache(HCURSOR hCur) {
    if (!hCur) return;
    if (cachedCursor_ == hCur && !cursorRgba_.empty()) return;

    cachedCursor_ = hCur;
    cursorRgba_.clear();
    cursorXor_.clear();
    cursorW_ = 0;
    cursorH_ = 0;
    cursorHotX_ = 0;
    cursorHotY_ = 0;

    SIZE size = {};
    POINT hotspot = {};
    int cw = kDefaultCursorDimension;
    int ch = kDefaultCursorDimension;
    if (GetCursorBitmapSize(hCur, size, &hotspot)) {
        cw = std::min<int>(size.cx, kMaxCursorDimension);
        ch = std::min<int>(size.cy, kMaxCursorDimension);
        cursorHotX_ = MulDiv(hotspot.x, cw, size.cx);
        cursorHotY_ = MulDiv(hotspot.y, ch, size.cy);
    }

    HDC screenDc = GetDC(nullptr);
    if (!screenDc) return;

    auto renderOnBg = [&](uint8_t bgByte, std::vector<uint8_t>& outBgra) -> bool {
        HDC dc = CreateCompatibleDC(screenDc);
        if (!dc) return false;
        BITMAPINFO bmi = {};
        bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        bmi.bmiHeader.biWidth = cw;
        bmi.bmiHeader.biHeight = -ch;
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = BI_RGB;
        void* bits = nullptr;
        HBITMAP bmp = CreateDIBSection(screenDc, &bmi, DIB_RGB_COLORS, &bits, nullptr, 0);
        bool ok = false;
        if (bmp && bits) {
            std::memset(bits, bgByte, static_cast<size_t>(cw) * static_cast<size_t>(ch) * 4);
            HGDIOBJ old = SelectObject(dc, bmp);
            ok = DrawIconEx(dc, 0, 0, hCur, cw, ch, 0, nullptr, DI_NORMAL) != FALSE;
            if (ok) {
                outBgra.assign(static_cast<const uint8_t*>(bits),
                               static_cast<const uint8_t*>(bits) + static_cast<size_t>(cw) * static_cast<size_t>(ch) * 4);
            }
            SelectObject(dc, old);
        }
        if (bmp) DeleteObject(bmp);
        DeleteDC(dc);
        return ok;
    };

    std::vector<uint8_t> onBlack, onWhite;
    bool okB = renderOnBg(0x00, onBlack);
    bool okW = renderOnBg(0xFF, onWhite);
    ReleaseDC(nullptr, screenDc);

    if (!okB || !okW || onBlack.size() != onWhite.size()) return;

    size_t pxCount = static_cast<size_t>(cw) * static_cast<size_t>(ch);
    cursorRgba_.resize(pxCount * 4, 0);
    cursorXor_.resize(pxCount, 0);
    for (size_t i = 0; i < pxCount; ++i) {
        int bb = onBlack[i * 4 + 0];
        int bg = onBlack[i * 4 + 1];
        int br = onBlack[i * 4 + 2];
        int wb = onWhite[i * 4 + 0];
        int wg = onWhite[i * 4 + 1];
        int wr = onWhite[i * 4 + 2];

        // Classic inverted/XOR monochrome cursor pixel (e.g. text I-Beam): black->255, white->0
        if (br > wr + 20 && bg > wg + 20 && bb > wb + 20) {
            cursorXor_[i] = 1;
            continue;
        }
        int diffR = wr - br;
        int diffG = wg - bg;
        int diffB = wb - bb;
        int avgDiff = (diffR + diffG + diffB) / 3;
        int alpha = 255 - avgDiff;
        if (alpha < 0) alpha = 0;
        if (alpha > 255) alpha = 255;
        if (alpha == 0) continue;

        int r = (br * 255) / alpha;
        int g = (bg * 255) / alpha;
        int b = (bb * 255) / alpha;
        if (r > 255) r = 255;
        if (g > 255) g = 255;
        if (b > 255) b = 255;
        cursorRgba_[i * 4 + 0] = static_cast<uint8_t>(r);
        cursorRgba_[i * 4 + 1] = static_cast<uint8_t>(g);
        cursorRgba_[i * 4 + 2] = static_cast<uint8_t>(b);
        cursorRgba_[i * 4 + 3] = static_cast<uint8_t>(alpha);
    }
    cursorW_ = cw;
    cursorH_ = ch;
}

void ScreenCapturer::BlendRgbaCursorToNv12(
    std::vector<uint8_t>& nv12, uint32_t dstW, uint32_t dstH,
    const uint8_t* rgba, const uint8_t* xorMask, int cw, int ch,
    int drawX, int drawY, int drawW, int drawH) {
    if (!rgba || cw <= 0 || ch <= 0 || drawW <= 0 || drawH <= 0) return;
    if (nv12.size() < static_cast<size_t>(dstW) * static_cast<size_t>(dstH) * 3 / 2) return;

    uint8_t* yPlane = nv12.data();
    uint8_t* uvPlane = nv12.data() + static_cast<size_t>(dstW) * static_cast<size_t>(dstH);

    int x0 = drawX < 0 ? 0 : drawX;
    int y0 = drawY < 0 ? 0 : drawY;
    int x1 = (drawX + drawW > static_cast<int>(dstW)) ? static_cast<int>(dstW) : (drawX + drawW);
    int y1 = (drawY + drawH > static_cast<int>(dstH)) ? static_cast<int>(dstH) : (drawY + drawH);

    for (int py = y0; py < y1; ++py) {
        int sy = ((py - drawY) * ch) / drawH;
        if (sy < 0) sy = 0; else if (sy >= ch) sy = ch - 1;
        for (int px = x0; px < x1; ++px) {
            int sx = ((px - drawX) * cw) / drawW;
            if (sx < 0) sx = 0; else if (sx >= cw) sx = cw - 1;
            size_t si = static_cast<size_t>(sy) * static_cast<size_t>(cw) + static_cast<size_t>(sx);

            if (xorMask && xorMask[si]) {
                uint8_t& yRef = yPlane[static_cast<size_t>(py) * dstW + static_cast<size_t>(px)];
                int invY = 251 - static_cast<int>(yRef);
                if (invY < 16) invY = 16;
                else if (invY > 235) invY = 235;
                yRef = static_cast<uint8_t>(invY);
                continue;
            }
            uint8_t a = rgba[si * 4 + 3];
            if (a < 8) continue;

            int r = rgba[si * 4 + 0];
            int g = rgba[si * 4 + 1];
            int b = rgba[si * 4 + 2];
            int cy = ((47 * r + 157 * g + 16 * b + 128) >> 8) + 16;
            if (cy < 16) cy = 16; else if (cy > 235) cy = 235;

            size_t yIdx = static_cast<size_t>(py) * dstW + static_cast<size_t>(px);
            if (a >= 248) {
                yPlane[yIdx] = static_cast<uint8_t>(cy);
            } else {
                yPlane[yIdx] = static_cast<uint8_t>((cy * a + yPlane[yIdx] * (255 - a) + 127) / 255);
            }

            if (((px & 1) == 0) && ((py & 1) == 0)) {
                int cu = ((-26 * r - 87 * g + 112 * b + 128) >> 8) + 128;
                int cv = ((112 * r - 102 * g - 10 * b + 128) >> 8) + 128;
                if (cu < 16) cu = 16; else if (cu > 240) cu = 240;
                if (cv < 16) cv = 16; else if (cv > 240) cv = 240;
                size_t uvIdx = static_cast<size_t>(py / 2) * dstW + static_cast<size_t>(px);
                if (a >= 248) {
                    uvPlane[uvIdx] = static_cast<uint8_t>(cu);
                    uvPlane[uvIdx + 1] = static_cast<uint8_t>(cv);
                } else {
                    uvPlane[uvIdx] = static_cast<uint8_t>((cu * a + uvPlane[uvIdx] * (255 - a) + 127) / 255);
                    uvPlane[uvIdx + 1] = static_cast<uint8_t>((cv * a + uvPlane[uvIdx + 1] * (255 - a) + 127) / 255);
                }
            }
        }
    }
}

void ScreenCapturer::BuildFallbackArrowCursor() {
    // Crisp 18x22 white-fill + black-outline pointer sprite used only if DrawIconEx fails or host has no mouse cursor
    static const char* kArrowRows[22] = {
        "X.................",
        "XX................",
        "XWX...............",
        "XWWX..............",
        "XWWWX.............",
        "XWWWWX............",
        "XWWWWWX...........",
        "XWWWWWWX..........",
        "XWWWWWWWX.........",
        "XWWWWWWWWX........",
        "XWWWWWWWWWX.......",
        "XWWWWWWWWWWX......",
        "XWWWWWWWWWWWX.....",
        "XWWWWWWWXXXXX.....",
        "XWWWXWWX..........",
        "XWWX.XWWX.........",
        "XWX..XWWX.........",
        "XX....XWWX........",
        "X.....XWWX........",
        ".......XWWX.......",
        ".......XWWX.......",
        "........XX........"
    };
    const int cw = 18;
    const int ch = 22;
    cursorW_ = cw;
    cursorH_ = ch;
    cursorHotX_ = 0;
    cursorHotY_ = 0;
    cursorRgba_.assign(static_cast<size_t>(cw) * static_cast<size_t>(ch) * 4u, 0u);
    cursorXor_.assign(static_cast<size_t>(cw) * static_cast<size_t>(ch), 0u);
    for (int y = 0; y < ch; ++y) {
        for (int x = 0; x < cw; ++x) {
            char c = kArrowRows[y][x];
            size_t i = static_cast<size_t>(y) * static_cast<size_t>(cw) + static_cast<size_t>(x);
            if (c == 'X') {
                cursorRgba_[i * 4 + 0] = 16;
                cursorRgba_[i * 4 + 1] = 16;
                cursorRgba_[i * 4 + 2] = 16;
                cursorRgba_[i * 4 + 3] = 255;
            } else if (c == 'W') {
                cursorRgba_[i * 4 + 0] = 255;
                cursorRgba_[i * 4 + 1] = 255;
                cursorRgba_[i * 4 + 2] = 255;
                cursorRgba_[i * 4 + 3] = 255;
            }
        }
    }
}

void ScreenCapturer::CompositeHostCursorIntoNv12(std::vector<uint8_t>& nv12) {
    POINT pt = { -99999, -99999 };
    HCURSOR hCur = ReadHostCursor(pt);
    bool vis = hCur != nullptr;

    lastCursorVisible_ = vis;
    lastCursorPos_ = pt;
    lastCursorHandle_ = hCur;
    if (!vis) return;

    int monW = activeMonitor_.width > 0 ? activeMonitor_.width : 1920;
    int monH = activeMonitor_.height > 0 ? activeMonitor_.height : 1080;
    int relX = pt.x - activeMonitor_.left;
    int relY = pt.y - activeMonitor_.top;
    if (relX < -64 || relY < -64 || relX >= monW + 64 || relY >= monH + 64) return;

    if (hCur) {
        UpdateCursorShapeCache(hCur);
    }
    if (cursorW_ <= 0 || cursorH_ <= 0 || cursorRgba_.empty()) {
        BuildFallbackArrowCursor();
    }
    if (cursorW_ <= 0 || cursorH_ <= 0 || cursorRgba_.empty()) return;

    double sx = static_cast<double>(outW_) / static_cast<double>(monW);
    double sy = static_cast<double>(outH_) / static_cast<double>(monH);
    int drawW = static_cast<int>(cursorW_ * sx + 0.5);
    int drawH = static_cast<int>(cursorH_ * sy + 0.5);
    if (drawW < 12) drawW = 12;
    if (drawH < 12) drawH = 12;
    int drawX = static_cast<int>((relX - cursorHotX_) * sx + 0.5);
    int drawY = static_cast<int>((relY - cursorHotY_) * sy + 0.5);

    BlendRgbaCursorToNv12(nv12, outW_, outH_, cursorRgba_.data(), cursorXor_.data(),
                          cursorW_, cursorH_, drawX, drawY, drawW, drawH);
}

void ScreenCapturer::Shutdown() {
    cachedCursor_ = nullptr;
    cursorRgba_.clear();
    cursorXor_.clear();
    cursorW_ = 0;
    cursorH_ = 0;
    dxgiReady_ = false;
    hasFirstFrame_ = false;
    lastCleanNv12_.clear();
    nv12StagingTex_.Reset();
    bgraStagingTex_.Reset();
    bgraStageW_ = 0;
    bgraStageH_ = 0;
    vpInView_.Reset();
    vpInViewSrcTex_ = nullptr;
    for (int s = 0; s < kGpuNv12Slots; ++s) {
        vpOutViews_[s].Reset();
        nv12GpuTex_[s].Reset();
    }
    lastProducedGpuTex_ = nullptr;
    lastProducedGpuSlot_ = -1;
    gpuSlot_ = 0;
    vp_.Reset();
    vpEnum_.Reset();
    lastDesktopTex_.Reset();
    lastDesktopW_ = 0;
    lastDesktopH_ = 0;
    duplication_.Reset();
    videoContext_.Reset();
    videoDevice_.Reset();
    context_.Reset();
    if (device_) {
        device_.Reset();
        ++deviceGen_;
    }
    vpSrcW_ = 0;
    vpSrcH_ = 0;
    if (dibBmp_) { DeleteObject(dibBmp_); dibBmp_ = nullptr; }
    if (memDc_) { DeleteDC(memDc_); memDc_ = nullptr; }
    dibBits_ = nullptr;
    dibW_ = 0;
    dibH_ = 0;
}

} // namespace bobo
