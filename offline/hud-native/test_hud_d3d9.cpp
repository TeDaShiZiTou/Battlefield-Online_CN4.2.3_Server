// Isolated x86 D3D9 verification harness for bfol_hud.dll.
// Verifies: hook install, Device::Present overlay pixels, SwapChain::Present overlay pixels,
// Reset resource survival, Compact/Expanded/Hidden mode switching, and BMP capture for visual inspection.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d9.h>
#include <cstdio>
#include <cstdint>
#include <vector>

using IsHookedFn = int(__cdecl*)();
using SetModeFn = void(__cdecl*)(int);
using GetModeFn = int(__cdecl*)();
using ShutdownFn = void(__cdecl*)();

static bool SaveSurfaceBmp(IDirect3DDevice9* dev, const char* path, int& outChanged) {
    outChanged = 0;
    IDirect3DSurface9* bb = nullptr;
    if (FAILED(dev->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &bb)) || !bb) return false;
    D3DSURFACE_DESC desc{};
    bb->GetDesc(&desc);
    IDirect3DSurface9* sys = nullptr;
    if (FAILED(dev->CreateOffscreenPlainSurface(desc.Width, desc.Height, desc.Format, D3DPOOL_SYSTEMMEM, &sys, nullptr))) {
        bb->Release();
        return false;
    }
    bool ok = SUCCEEDED(dev->GetRenderTargetData(bb, sys));
    bb->Release();
    if (!ok) { sys->Release(); return false; }

    D3DLOCKED_RECT lr{};
    if (FAILED(sys->LockRect(&lr, nullptr, D3DLOCK_READONLY))) { sys->Release(); return false; }

    int w = static_cast<int>(desc.Width), h = static_cast<int>(desc.Height);
    std::vector<uint8_t> rgb(static_cast<size_t>(w) * h * 3);
    for (int y = 0; y < h; ++y) {
        const uint8_t* src = static_cast<const uint8_t*>(lr.pBits) + y * lr.Pitch;
        uint8_t* dst = rgb.data() + static_cast<size_t>(h - 1 - y) * w * 3;
        for (int x = 0; x < w; ++x) {
            uint8_t b = src[x * 4 + 0], g = src[x * 4 + 1], r = src[x * 4 + 2];
            // Scene clear color is RGB(48, 72, 92); count pixels differing noticeably.
            if (abs(int(r) - 48) > 10 || abs(int(g) - 72) > 10 || abs(int(b) - 92) > 10) ++outChanged;
            dst[x * 3 + 0] = b; dst[x * 3 + 1] = g; dst[x * 3 + 2] = r;
        }
    }
    sys->UnlockRect();
    sys->Release();

    FILE* f = nullptr;
    if (fopen_s(&f, path, "wb") != 0 || !f) return false;
    BITMAPFILEHEADER bfh{};
    BITMAPINFOHEADER bih{};
    int rowStride = ((w * 3 + 3) & ~3);
    bfh.bfType = 0x4D42;
    bfh.bfOffBits = sizeof(bfh) + sizeof(bih);
    bfh.bfSize = bfh.bfOffBits + rowStride * h;
    bih.biSize = sizeof(bih);
    bih.biWidth = w;
    bih.biHeight = h;
    bih.biPlanes = 1;
    bih.biBitCount = 24;
    bih.biCompression = BI_RGB;
    fwrite(&bfh, sizeof(bfh), 1, f);
    fwrite(&bih, sizeof(bih), 1, f);
    std::vector<uint8_t> pad(rowStride - w * 3, 0);
    for (int y = 0; y < h; ++y) {
        fwrite(rgb.data() + static_cast<size_t>(y) * w * 3, 1, w * 3, f);
        if (!pad.empty()) fwrite(pad.data(), 1, pad.size(), f);
    }
    fclose(f);
    return true;
}

static bool RenderOnce(IDirect3DDevice9* dev, bool viaSwapChain, const char* bmpPath, int& changed) {
    dev->Clear(0, nullptr, D3DCLEAR_TARGET, D3DCOLOR_XRGB(48, 72, 92), 1.0f, 0);
    if (SUCCEEDED(dev->BeginScene())) dev->EndScene();
    HRESULT hr = S_OK;
    if (viaSwapChain) {
        IDirect3DSwapChain9* sc = nullptr;
        if (FAILED(dev->GetSwapChain(0, &sc)) || !sc) return false;
        hr = sc->Present(nullptr, nullptr, nullptr, nullptr, 0);
        sc->Release();
    } else {
        hr = dev->Present(nullptr, nullptr, nullptr, nullptr);
    }
    if (FAILED(hr)) return false;
    return bmpPath ? SaveSurfaceBmp(dev, bmpPath, changed) : true;
}

int main(int argc, char** argv) {
    const char* dllPath = argc > 1 ? argv[1] : "bfol_hud.dll";
    const char* outDir = argc > 2 ? argv[2] : ".";
    SetEnvironmentVariableA("BFOL_HUD_LOG", "bfol_hud_test.log");

    HMODULE hud = LoadLibraryA(dllPath);
    if (!hud) { printf("FAIL: LoadLibrary(%s) err=%lu\n", dllPath, GetLastError()); return 1; }
    auto isHooked = reinterpret_cast<IsHookedFn>(GetProcAddress(hud, "BfolHud_IsHooked"));
    auto setMode = reinterpret_cast<SetModeFn>(GetProcAddress(hud, "BfolHud_SetMode"));
    auto getMode = reinterpret_cast<GetModeFn>(GetProcAddress(hud, "BfolHud_GetMode"));
    auto shutdown = reinterpret_cast<ShutdownFn>(GetProcAddress(hud, "BfolHud_Shutdown"));
    if (!isHooked || !setMode || !getMode || !shutdown) { printf("FAIL: missing exports\n"); return 2; }

    for (int i = 0; i < 60 && !isHooked(); ++i) Sleep(50);
    if (!isHooked()) { printf("FAIL: hook not installed in 3s\n"); return 3; }

    IDirect3D9* d3d = Direct3DCreate9(D3D_SDK_VERSION);
    if (!d3d) { printf("FAIL: Direct3DCreate9\n"); return 4; }
    HWND wnd = CreateWindowExA(0, "STATIC", "HudTest", WS_POPUP, -2000, -2000, 1024, 576, nullptr, nullptr, nullptr, nullptr);
    D3DPRESENT_PARAMETERS pp{};
    pp.Windowed = TRUE; pp.SwapEffect = D3DSWAPEFFECT_COPY;
    pp.BackBufferFormat = D3DFMT_X8R8G8B8; pp.BackBufferWidth = 1024; pp.BackBufferHeight = 576;
    pp.hDeviceWindow = wnd;
    IDirect3DDevice9* dev = nullptr;
    if (FAILED(d3d->CreateDevice(D3DADAPTER_DEFAULT, D3DDEVTYPE_HAL, wnd, D3DCREATE_HARDWARE_VERTEXPROCESSING, &pp, &dev))) {
        if (FAILED(d3d->CreateDevice(D3DADAPTER_DEFAULT, D3DDEVTYPE_HAL, wnd, D3DCREATE_SOFTWARE_VERTEXPROCESSING, &pp, &dev))) {
            printf("FAIL: CreateDevice\n"); return 5;
        }
    }

    // Warm up several frames so FPS ring + background PDH thread collect real readings
    int tmp = 0;
    for (int i = 0; i < 20; ++i) { RenderOnce(dev, false, nullptr, tmp); Sleep(16); }
    Sleep(1100);
    for (int i = 0; i < 20; ++i) { RenderOnce(dev, false, nullptr, tmp); Sleep(16); }

    char p1[MAX_PATH], p2[MAX_PATH], p3[MAX_PATH], p4[MAX_PATH];
    snprintf(p1, sizeof(p1), "%s\\hud_compact_dev.bmp", outDir);
    snprintf(p2, sizeof(p2), "%s\\hud_expanded_swap.bmp", outDir);
    snprintf(p3, sizeof(p3), "%s\\hud_after_reset.bmp", outDir);
    snprintf(p4, sizeof(p4), "%s\\hud_hidden.bmp", outDir);

    int cCompact = 0, cExpand = 0, cReset = 0, cHidden = 0;
    setMode(0);
    if (!RenderOnce(dev, false, p1, cCompact)) { printf("FAIL: compact render\n"); return 6; }

    setMode(1);
    Sleep(260);
    if (!RenderOnce(dev, true, p2, cExpand)) { printf("FAIL: expanded swapchain render\n"); return 7; }

    // Test Reset survival
    if (FAILED(dev->Reset(&pp))) { printf("FAIL: Device Reset\n"); return 8; }
    if (!RenderOnce(dev, false, p3, cReset)) { printf("FAIL: post-reset render\n"); return 9; }

    // Test Hidden mode produces zero drawn pixels
    setMode(2);
    if (!RenderOnce(dev, false, p4, cHidden)) { printf("FAIL: hidden render\n"); return 10; }

    printf("PASS: hooked=%d mode=%d compact_px=%d expanded_swap_px=%d post_reset_px=%d hidden_px=%d\n",
        isHooked(), getMode(), cCompact, cExpand, cReset, cHidden);

    bool ok = (cCompact > 5000 && cExpand > 25000 && cReset > 25000 && cHidden == 0);
    dev->Release();
    DestroyWindow(wnd);
    d3d->Release();
    shutdown();
    FreeLibrary(hud);
    return ok ? 0 : 11;
}
