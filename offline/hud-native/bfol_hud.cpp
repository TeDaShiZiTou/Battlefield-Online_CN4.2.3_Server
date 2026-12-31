// BFOL Native D3D9 Performance Overlay (x86, zero third-party deps, /MT).
// Loaded into BFOClient.exe ONLY when the launcher's "显示帧率与负载" option is enabled.
// Hooks IDirect3DDevice9::Reset (16), IDirect3DDevice9::Present (17), and
// IDirect3DSwapChain9::Present (3) via atomic VMT pointer swap on d3d9.dll.
// Renders cached GDI-drawn ARGB8888 texture via single DrawPrimitiveUP quad.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d9.h>
#include <pdh.h>
#include <pdhmsg.h>
#include <psapi.h>
#include <cstdio>
#include <cstdint>
#include <cstring>
#include <cmath>
#include <algorithm>
#include <vector>

#pragma comment(lib, "d3d9.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "pdh.lib")
#pragma comment(lib, "psapi.lib")

namespace {

using ResetFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, D3DPRESENT_PARAMETERS*);
using DevicePresentFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, const RECT*, const RECT*, HWND, const RGNDATA*);
using SwapPresentFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DSwapChain9*, const RECT*, const RECT*, HWND, const RGNDATA*, DWORD);
using CreateDeviceFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3D9*, UINT, D3DDEVTYPE, HWND, DWORD, D3DPRESENT_PARAMETERS*, IDirect3DDevice9**);
using Direct3DCreate9Fn = IDirect3D9*(WINAPI*)(UINT);
using AvSetMmThreadCharFn = HANDLE(WINAPI*)(LPCWSTR, LPDWORD);
using AvRevertMmThreadCharFn = BOOL(WINAPI*)(HANDLE);

constexpr int kModeCompact = 0;
constexpr int kModeExpanded = 1;
constexpr int kModeHidden = 2;

constexpr int kCompactW = 352;
constexpr int kCompactH = 30;
constexpr int kExpandW = 286;
constexpr int kExpandH = 148;

constexpr int kHistCap = 60;
constexpr int kFpsWindow = 120;

struct HudVertex {
    float x, y, z, rhw;
    float u, v;
};
constexpr DWORD kHudFvf = D3DFVF_XYZRHW | D3DFVF_TEX1;

// Global runtime state
HMODULE g_self = nullptr;
ResetFn g_origReset = nullptr;
DevicePresentFn g_origDevPresent = nullptr;
SwapPresentFn g_origSwapPresent = nullptr;
CreateDeviceFn g_origCreateDevice = nullptr;
void** g_d3dVtbl = nullptr;
void** g_devVtbl = nullptr;
void** g_swapVtbl = nullptr;
bool g_devVtblIsStatic = false;
bool g_d3dVtblIsStatic = false;

volatile LONG g_shuttingDown = 0;
volatile LONG g_inHook = 0;
volatile LONG g_mode = kModeCompact;
volatile LONG g_hooked = 0;
DWORD g_pid = 0;
HANDLE g_sampleThread = nullptr;
HANDLE g_initThread = nullptr;
HANDLE g_stopEvent = nullptr;
HMODULE g_avrt = nullptr;
HANDLE g_mmcssHandle = nullptr;
DWORD g_mmcssTaskIdx = 0;
bool g_mmcssTried = false;

CRITICAL_SECTION g_lock;
bool g_lockReady = false;

// Frame timing state (written on Present thread, read on UI/render)
LARGE_INTEGER g_qpcFreq{};
LARGE_INTEGER g_lastFrame{};
bool g_hasLastFrame = false;
float g_frameMsRing[kFpsWindow]{};
int g_frameCount = 0;
int g_frameWrite = 0;
float g_graphMs[kHistCap]{};
int g_graphWrite = 0;
int g_graphCount = 0;

// Sampled telemetry (written by background thread at ~1 Hz)
volatile float g_cpuPct = 0.0f;
volatile float g_gpuPct = -1.0f; // < 0 means unavailable
volatile uint32_t g_ramMb = 0;
volatile float g_displayFps = 0.0f;
volatile float g_displayLow1 = 0.0f;
volatile float g_displayMs = 0.0f;
DWORD g_lastUiRefreshTick = 0;

// D3D9 overlay resources (touched only on render thread)
IDirect3DDevice9* g_curDevice = nullptr;
IDirect3DTexture9* g_tex = nullptr;
IDirect3DStateBlock9* g_stateBlock = nullptr;
int g_texW = 0;
int g_texH = 0;
int g_renderedMode = -1;
DWORD g_lastTexUpdateTick = 0;
bool g_insPrevDown = false;
thread_local bool t_inPresent = false;

// GDI offscreen staging buffer
HDC g_memDc = nullptr;
HBITMAP g_dib = nullptr;
HBITMAP g_oldBmp = nullptr;
uint32_t* g_dibBits = nullptr;
int g_dibW = 0;
int g_dibH = 0;
HFONT g_fontBold = nullptr;
HFONT g_fontReg = nullptr;
HFONT g_fontSmall = nullptr;
HFONT g_fontBig = nullptr;

// Optional log path from env BFOL_HUD_LOG
void LogLine(const char* fmt, ...) {
    char path[MAX_PATH]{};
    DWORD n = GetEnvironmentVariableA("BFOL_HUD_LOG", path, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) return;
    HANDLE h = CreateFileA(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    char buf[512]{};
    int prefix = snprintf(buf, sizeof(buf), "[%lu pid=%lu] ", GetTickCount(), g_pid);
    va_list ap;
    va_start(ap, fmt);
    int body = vsnprintf(buf + prefix, sizeof(buf) - prefix - 2, fmt, ap);
    va_end(ap);
    if (body < 0) body = 0;
    size_t len = static_cast<size_t>(prefix + body);
    if (len > sizeof(buf) - 2) len = sizeof(buf) - 2;
    buf[len++] = '\r';
    buf[len++] = '\n';
    DWORD written = 0;
    WriteFile(h, buf, static_cast<DWORD>(len), &written, nullptr);
    CloseHandle(h);
}

void EnsureFonts() {
    if (!g_fontBold) {
        g_fontBold = CreateFontW(-13, 0, 0, 0, FW_BOLD, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Microsoft YaHei UI");
    }
    if (!g_fontReg) {
        g_fontReg = CreateFontW(-12, 0, 0, 0, FW_SEMIBOLD, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Consolas");
    }
    if (!g_fontSmall) {
        g_fontSmall = CreateFontW(-11, 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Microsoft YaHei UI");
    }
    if (!g_fontBig) {
        g_fontBig = CreateFontW(-24, 0, 0, 0, FW_BOLD, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Consolas");
    }
}

void ReleaseDib() {
    if (g_memDc && g_oldBmp) { SelectObject(g_memDc, g_oldBmp); g_oldBmp = nullptr; }
    if (g_dib) { DeleteObject(g_dib); g_dib = nullptr; g_dibBits = nullptr; }
    if (g_memDc) { DeleteDC(g_memDc); g_memDc = nullptr; }
    g_dibW = g_dibH = 0;
}

bool EnsureDib(int w, int h) {
    if (g_memDc && g_dib && g_dibW == w && g_dibH == h) return true;
    ReleaseDib();
    HDC screen = GetDC(nullptr);
    g_memDc = CreateCompatibleDC(screen);
    ReleaseDC(nullptr, screen);
    if (!g_memDc) return false;

    BITMAPINFO bi{};
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = w;
    bi.bmiHeader.biHeight = -h; // top-down
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;

    void* bits = nullptr;
    g_dib = CreateDIBSection(g_memDc, &bi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!g_dib || !bits) { ReleaseDib(); return false; }
    g_dibBits = static_cast<uint32_t*>(bits);
    g_oldBmp = static_cast<HBITMAP>(SelectObject(g_memDc, g_dib));
    g_dibW = w;
    g_dibH = h;
    EnsureFonts();
    return true;
}

void ReleaseD3DResources() {
    if (g_tex) { g_tex->Release(); g_tex = nullptr; }
    if (g_stateBlock) { g_stateBlock->Release(); g_stateBlock = nullptr; }
    g_texW = g_texH = 0;
    g_renderedMode = -1;
}

// Color helpers
static inline uint32_t MakeRgb(int r, int g, int b) {
    return (uint32_t(r) << 16) | (uint32_t(g) << 8) | uint32_t(b);
}

static COLORREF FpsColor(float fps) {
    if (fps >= 60.0f) return RGB(122, 226, 160);   // tactical mint green
    if (fps >= 30.0f) return RGB(242, 192, 92);    // warning amber
    return RGB(242, 108, 108);                     // alert red
}

static void FillRectRgb(int x, int y, int w, int h, uint32_t rgb) {
    int x0 = std::max(0, x), y0 = std::max(0, y);
    int x1 = std::min(g_dibW, x + w), y1 = std::min(g_dibH, y + h);
    for (int py = y0; py < y1; ++py) {
        uint32_t* row = g_dibBits + py * g_dibW;
        for (int px = x0; px < x1; ++px) row[px] = rgb;
    }
}

static void DrawBorder(int x, int y, int w, int h, uint32_t rgb) {
    FillRectRgb(x, y, w, 1, rgb);
    FillRectRgb(x, y + h - 1, w, 1, rgb);
    FillRectRgb(x, y, 1, h, rgb);
    FillRectRgb(x + w - 1, y, 1, h, rgb);
}

// Build alpha channel: panel interior semi-transparent, border & bright text opaque, 2px outer corners cut.
static void ApplyPanelAlpha(int w, int h, uint32_t bgRgb) {
    int br = (bgRgb >> 16) & 0xFF, bg = (bgRgb >> 8) & 0xFF, bb = bgRgb & 0xFF;
    for (int y = 0; y < h; ++y) {
        uint32_t* row = g_dibBits + y * w;
        for (int x = 0; x < w; ++x) {
            bool corner = ((x == 0 || x == w - 1) && (y == 0 || y == h - 1));
            if (corner) { row[x] = 0x00000000u; continue; }
            uint32_t p = row[x];
            int r = (p >> 16) & 0xFF, g = (p >> 8) & 0xFF, b = p & 0xFF;
            int diff = std::max({ std::abs(r - br), std::abs(g - bg), std::abs(b - bb) });
            uint32_t a = (diff > 36) ? 0xFFu : (diff > 10 ? 0xEEu : 0xCCu);
            row[x] = (a << 24) | (p & 0x00FFFFFFu);
        }
    }
}

static void DrawCompactBitmap(float fps, float ms, float cpu, float gpu, uint32_t ramMb) {
    const uint32_t bg = MakeRgb(17, 21, 25);
    FillRectRgb(0, 0, kCompactW, kCompactH, bg);
    // Subtle BFOL gunmetal border + left crimson/green accent bar
    DrawBorder(0, 0, kCompactW, kCompactH, MakeRgb(84, 92, 102));
    COLORREF fc = FpsColor(fps);
    FillRectRgb(1, 2, 3, kCompactH - 4, MakeRgb(GetRValue(fc), GetGValue(fc), GetBValue(fc)));

    SetBkMode(g_memDc, TRANSPARENT);
    wchar_t fpsTxt[32], msTxt[32], cpuTxt[32], gpuTxt[32], ramTxt[32];
    swprintf_s(fpsTxt, L"FPS %.0f", fps);
    swprintf_s(msTxt, L"%.1fms", ms);
    swprintf_s(cpuTxt, L"CPU %.0f%%", cpu);
    if (gpu >= 0.0f) swprintf_s(gpuTxt, L"GPU %.0f%%", gpu);
    else swprintf_s(gpuTxt, L"GPU --");
    swprintf_s(ramTxt, L"%.1fG", ramMb / 1024.0f);

    SelectObject(g_memDc, g_fontReg);
    RECT rc;
    SetTextColor(g_memDc, fc);
    rc = { 10, 0, 82, kCompactH };
    DrawTextW(g_memDc, fpsTxt, -1, &rc, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    SetTextColor(g_memDc, RGB(214, 222, 230));
    rc = { 82, 0, 140, kCompactH };
    DrawTextW(g_memDc, msTxt, -1, &rc, DT_CENTER | DT_VCENTER | DT_SINGLELINE);

    FillRectRgb(141, 7, 1, kCompactH - 14, MakeRgb(62, 70, 78));
    SetTextColor(g_memDc, RGB(194, 214, 240));
    rc = { 146, 0, 214, kCompactH };
    DrawTextW(g_memDc, cpuTxt, -1, &rc, DT_CENTER | DT_VCENTER | DT_SINGLELINE);

    FillRectRgb(215, 7, 1, kCompactH - 14, MakeRgb(62, 70, 78));
    SetTextColor(g_memDc, RGB(236, 206, 152));
    rc = { 220, 0, 290, kCompactH };
    DrawTextW(g_memDc, gpuTxt, -1, &rc, DT_CENTER | DT_VCENTER | DT_SINGLELINE);

    FillRectRgb(291, 7, 1, kCompactH - 14, MakeRgb(62, 70, 78));
    SetTextColor(g_memDc, RGB(180, 190, 200));
    rc = { 296, 0, kCompactW - 6, kCompactH };
    DrawTextW(g_memDc, ramTxt, -1, &rc, DT_CENTER | DT_VCENTER | DT_SINGLELINE);

    GdiFlush();
    ApplyPanelAlpha(kCompactW, kCompactH, bg);
}

static void DrawBar(int x, int y, int w, int h, float pct, uint32_t fillRgb) {
    FillRectRgb(x, y, w, h, MakeRgb(36, 42, 49));
    float clamped = std::max(0.0f, std::min(100.0f, pct));
    int fw = static_cast<int>(std::lround((w - 2) * clamped / 100.0f));
    if (fw > 0) FillRectRgb(x + 1, y + 1, fw, h - 2, fillRgb);
}

static void DrawExpandedBitmap(float fps, float low1, float ms, float cpu, float gpu, uint32_t ramMb,
                               const float* graph, int gCount) {
    const uint32_t bg = MakeRgb(16, 20, 24);
    FillRectRgb(0, 0, kExpandW, kExpandH, bg);
    DrawBorder(0, 0, kExpandW, kExpandH, MakeRgb(92, 100, 110));
    // Header strip (crimson tactical accent matching launcher)
    FillRectRgb(1, 1, kExpandW - 2, 22, MakeRgb(32, 37, 44));
    FillRectRgb(1, 22, kExpandW - 2, 1, MakeRgb(152, 42, 42));

    SetBkMode(g_memDc, TRANSPARENT);
    SelectObject(g_memDc, g_fontBold);
    SetTextColor(g_memDc, RGB(236, 240, 244));
    RECT rc = { 10, 1, 190, 22 };
    DrawTextW(g_memDc, L"BFOL 性能监控", -1, &rc, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    SelectObject(g_memDc, g_fontSmall);
    SetTextColor(g_memDc, RGB(165, 174, 184));
    rc = { 180, 1, kExpandW - 8, 22 };
    DrawTextW(g_memDc, L"[INS 切换]", -1, &rc, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);

    COLORREF fc = FpsColor(fps);
    wchar_t buf[64];
    swprintf_s(buf, L"%.0f", fps);
    SelectObject(g_memDc, g_fontBig);
    SetTextColor(g_memDc, fc);
    rc = { 10, 26, 94, 56 };
    DrawTextW(g_memDc, buf, -1, &rc, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    SelectObject(g_memDc, g_fontSmall);
    SetTextColor(g_memDc, RGB(170, 180, 190));
    rc = { 54, 34, 86, 52 };
    DrawTextW(g_memDc, L"FPS", -1, &rc, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    SelectObject(g_memDc, g_fontReg);
    SetTextColor(g_memDc, RGB(215, 222, 230));
    swprintf_s(buf, L"1%%Low %.0f  |  %.1fms", low1, ms);
    rc = { 96, 36, kExpandW - 10, 56 };
    DrawTextW(g_memDc, buf, -1, &rc, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);

    // Bars
    SelectObject(g_memDc, g_fontReg);
    SetTextColor(g_memDc, RGB(194, 214, 240));
    swprintf_s(buf, L"CPU  %5.1f%%", cpu);
    rc = { 10, 60, 118, 76 };
    DrawTextW(g_memDc, buf, -1, &rc, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    DrawBar(120, 64, kExpandW - 130, 8, cpu, MakeRgb(84, 158, 242));

    SetTextColor(g_memDc, RGB(236, 206, 152));
    if (gpu >= 0.0f) swprintf_s(buf, L"GPU  %5.1f%%", gpu);
    else swprintf_s(buf, L"GPU     --");
    rc = { 10, 78, 118, 94 };
    DrawTextW(g_memDc, buf, -1, &rc, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    DrawBar(120, 82, kExpandW - 130, 8, gpu >= 0.0f ? gpu : 0.0f, MakeRgb(234, 174, 72));

    SetTextColor(g_memDc, RGB(188, 198, 210));
    swprintf_s(buf, L"RAM  %4u MB", ramMb);
    rc = { 10, 96, 140, 112 };
    DrawTextW(g_memDc, buf, -1, &rc, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    // Frametime sparkline box (0..50ms)
    const int gx = 10, gy = 115, gw = kExpandW - 20, gh = 25;
    FillRectRgb(gx, gy, gw, gh, MakeRgb(24, 29, 34));
    DrawBorder(gx, gy, gw, gh, MakeRgb(60, 68, 76));
    // 16.6ms (60fps) reference dashed line
    int y60 = gy + gh - 2 - static_cast<int>((16.67f / 50.0f) * (gh - 4));
    for (int x = gx + 2; x < gx + gw - 2; x += 6) FillRectRgb(x, y60, 3, 1, MakeRgb(72, 92, 78));
    if (gCount > 0) {
        int slotW = std::max(1, (gw - 4) / kHistCap);
        int startX = gx + gw - 2 - gCount * slotW;
        for (int i = 0; i < gCount; ++i) {
            float v = std::max(0.5f, std::min(50.0f, graph[i]));
            int bh = std::max(1, static_cast<int>(std::lround((v / 50.0f) * (gh - 4))));
            uint32_t col = v <= 16.7f ? MakeRgb(108, 216, 148) : (v <= 33.4f ? MakeRgb(236, 184, 82) : MakeRgb(234, 96, 96));
            FillRectRgb(startX + i * slotW, gy + gh - 2 - bh, std::max(1, slotW - 1), bh, col);
        }
    }

    GdiFlush();
    ApplyPanelAlpha(kExpandW, kExpandH, bg);
}

static bool UploadBitmapToTexture(IDirect3DDevice9* dev, int w, int h) {
    if (!g_tex || g_texW != w || g_texH != h) {
        if (g_tex) { g_tex->Release(); g_tex = nullptr; }
        HRESULT hr = dev->CreateTexture(w, h, 1, D3DUSAGE_DYNAMIC, D3DFMT_A8R8G8B8, D3DPOOL_DEFAULT, &g_tex, nullptr);
        if (FAILED(hr) || !g_tex) return false;
        g_texW = w;
        g_texH = h;
    }
    D3DLOCKED_RECT lr{};
    if (FAILED(g_tex->LockRect(0, &lr, nullptr, D3DLOCK_DISCARD))) return false;
    for (int y = 0; y < h; ++y) {
        memcpy(static_cast<uint8_t*>(lr.pBits) + y * lr.Pitch, g_dibBits + y * w, static_cast<size_t>(w) * 4);
    }
    g_tex->UnlockRect(0);
    return true;
}

static void RecordFrameDelta() {
    LARGE_INTEGER now{};
    QueryPerformanceCounter(&now);
    if (!g_hasLastFrame) {
        g_lastFrame = now;
        g_hasLastFrame = true;
        return;
    }
    double ms = (now.QuadPart - g_lastFrame.QuadPart) * 1000.0 / double(g_qpcFreq.QuadPart);
    g_lastFrame = now;
    if (ms <= 0.05 || ms > 5000.0) return;

    float fms = static_cast<float>(ms);
    if (g_lockReady) EnterCriticalSection(&g_lock);
    g_frameMsRing[g_frameWrite] = fms;
    g_frameWrite = (g_frameWrite + 1) % kFpsWindow;
    if (g_frameCount < kFpsWindow) ++g_frameCount;

    g_graphMs[g_graphWrite] = fms;
    g_graphWrite = (g_graphWrite + 1) % kHistCap;
    if (g_graphCount < kHistCap) ++g_graphCount;
    if (g_lockReady) LeaveCriticalSection(&g_lock);

    DWORD tick = GetTickCount();
    if (tick - g_lastUiRefreshTick >= 250) {
        g_lastUiRefreshTick = tick;
        float copy[kFpsWindow];
        int cnt = 0;
        if (g_lockReady) EnterCriticalSection(&g_lock);
        cnt = g_frameCount;
        memcpy(copy, g_frameMsRing, static_cast<size_t>(cnt) * sizeof(float));
        if (g_lockReady) LeaveCriticalSection(&g_lock);
        if (cnt > 0) {
            float sum = 0.0f;
            for (int i = 0; i < cnt; ++i) sum += copy[i];
            float avgMs = sum / cnt;
            g_displayMs = avgMs;
            g_displayFps = avgMs > 0.01f ? (1000.0f / avgMs) : 0.0f;
            std::sort(copy, copy + cnt);
            int lowIdx = std::min(cnt - 1, std::max(0, static_cast<int>(cnt * 0.99f)));
            float p99Ms = copy[lowIdx];
            g_displayLow1 = p99Ms > 0.01f ? (1000.0f / p99Ms) : 0.0f;
        }
    }
}

static void CheckToggleHotkey() {
    HWND fg = GetForegroundWindow();
    DWORD fgPid = 0;
    if (fg) GetWindowThreadProcessId(fg, &fgPid);
    bool down = (fgPid == g_pid) && ((GetAsyncKeyState(VK_INSERT) & 0x8000) != 0);
    if (down && !g_insPrevDown) {
        LONG next = (InterlockedCompareExchange(&g_mode, 0, 0) + 1) % 3;
        InterlockedExchange(&g_mode, next);
    }
    g_insPrevDown = down;
}

static void EnsureRenderThreadMmcss() {
    if (g_mmcssTried) return;
    g_mmcssTried = true;
    g_avrt = LoadLibraryW(L"avrt.dll");
    if (!g_avrt) return;
    auto setFn = reinterpret_cast<AvSetMmThreadCharFn>(GetProcAddress(g_avrt, "AvSetMmThreadCharacteristicsW"));
    if (!setFn) return;
    g_mmcssHandle = setFn(L"Games", &g_mmcssTaskIdx);
    LogLine("MMCSS Games registered=%d taskIdx=%lu", g_mmcssHandle ? 1 : 0, g_mmcssTaskIdx);
}

static void DrawHud(IDirect3DDevice9* dev) {
    if (!dev || InterlockedCompareExchange(&g_shuttingDown, 0, 0)) return;
    EnsureRenderThreadMmcss();
    CheckToggleHotkey();
    RecordFrameDelta();

    LONG mode = InterlockedCompareExchange(&g_mode, 0, 0);
    if (mode == kModeHidden) return;
    if (dev->TestCooperativeLevel() != D3D_OK) return;

    if (g_curDevice != dev) {
        ReleaseD3DResources();
        g_curDevice = dev;
    }

    D3DVIEWPORT9 vp{};
    if (FAILED(dev->GetViewport(&vp)) || vp.Width < 320 || vp.Height < 200) return;
    // Query actual backbuffer size so overlay stays anchored to the real frame even if a viewport is smaller.
    IDirect3DSurface9* bb = nullptr;
    UINT bbW = vp.Width, bbH = vp.Height;
    if (SUCCEEDED(dev->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &bb)) && bb) {
        D3DSURFACE_DESC sd{};
        if (SUCCEEDED(bb->GetDesc(&sd))) { bbW = sd.Width; bbH = sd.Height; }
        bb->Release();
    }
    if (bbW < 320 || bbH < 200) return;

    int w = (mode == kModeExpanded) ? kExpandW : kCompactW;
    int h = (mode == kModeExpanded) ? kExpandH : kCompactH;
    DWORD now = GetTickCount();
    if (!g_tex || g_renderedMode != mode || (now - g_lastTexUpdateTick >= 250)) {
        if (!EnsureDib(w, h)) return;
        float fps = g_displayFps, low1 = g_displayLow1, ms = g_displayMs;
        float cpu = g_cpuPct, gpu = g_gpuPct;
        uint32_t ram = g_ramMb;
        if (mode == kModeExpanded) {
            float ordered[kHistCap]{};
            int gc = 0;
            if (g_lockReady) EnterCriticalSection(&g_lock);
            gc = g_graphCount;
            int start = (g_graphWrite - gc + kHistCap) % kHistCap;
            for (int i = 0; i < gc; ++i) ordered[i] = g_graphMs[(start + i) % kHistCap];
            if (g_lockReady) LeaveCriticalSection(&g_lock);
            DrawExpandedBitmap(fps, low1, ms, cpu, gpu, ram, ordered, gc);
        } else {
            DrawCompactBitmap(fps, ms, cpu, gpu, ram);
        }
        if (!UploadBitmapToTexture(dev, w, h)) return;
        g_renderedMode = static_cast<int>(mode);
        g_lastTexUpdateTick = now;
    }

    if (!g_stateBlock) {
        if (FAILED(dev->CreateStateBlock(D3DSBT_ALL, &g_stateBlock)) || !g_stateBlock) return;
    }
    if (FAILED(g_stateBlock->Capture())) return;

    // Position top-right below BFOL ticket HUD (y=68), or top-left on tiny windows.
    float px = (bbW >= 800) ? float(int(bbW) - w - 14) : 10.0f;
    float py = (bbW >= 800) ? 68.0f : 10.0f;

    // Full-target viewport & clean 2D overlay render state
    D3DVIEWPORT9 fullVp{ 0, 0, bbW, bbH, 0.0f, 1.0f };
    dev->SetViewport(&fullVp);
    dev->SetRenderState(D3DRS_ZENABLE, D3DZB_FALSE);
    dev->SetRenderState(D3DRS_ZWRITEENABLE, FALSE);
    dev->SetRenderState(D3DRS_ALPHATESTENABLE, FALSE);
    dev->SetRenderState(D3DRS_ALPHABLENDENABLE, TRUE);
    dev->SetRenderState(D3DRS_SRCBLEND, D3DBLEND_SRCALPHA);
    dev->SetRenderState(D3DRS_DESTBLEND, D3DBLEND_INVSRCALPHA);
    dev->SetRenderState(D3DRS_SEPARATEALPHABLENDENABLE, FALSE);
    dev->SetRenderState(D3DRS_CULLMODE, D3DCULL_NONE);
    dev->SetRenderState(D3DRS_LIGHTING, FALSE);
    dev->SetRenderState(D3DRS_FOGENABLE, FALSE);
    dev->SetRenderState(D3DRS_SCISSORTESTENABLE, FALSE);
    dev->SetRenderState(D3DRS_STENCILENABLE, FALSE);
    dev->SetRenderState(D3DRS_CLIPPLANEENABLE, 0);
    dev->SetRenderState(D3DRS_SRGBWRITEENABLE, FALSE);
    dev->SetRenderState(D3DRS_COLORWRITEENABLE, 0x0F);

    dev->SetVertexShader(nullptr);
    dev->SetPixelShader(nullptr);
    dev->SetFVF(kHudFvf);
    dev->SetTexture(0, g_tex);
    dev->SetTextureStageState(0, D3DTSS_COLOROP, D3DTOP_SELECTARG1);
    dev->SetTextureStageState(0, D3DTSS_COLORARG1, D3DTA_TEXTURE);
    dev->SetTextureStageState(0, D3DTSS_ALPHAOP, D3DTOP_SELECTARG1);
    dev->SetTextureStageState(0, D3DTSS_ALPHAARG1, D3DTA_TEXTURE);
    dev->SetTextureStageState(1, D3DTSS_COLOROP, D3DTOP_DISABLE);
    dev->SetTextureStageState(1, D3DTSS_ALPHAOP, D3DTOP_DISABLE);
    dev->SetSamplerState(0, D3DSAMP_MINFILTER, D3DTEXF_POINT);
    dev->SetSamplerState(0, D3DSAMP_MAGFILTER, D3DTEXF_POINT);
    dev->SetSamplerState(0, D3DSAMP_SRGBTEXTURE, FALSE);

    const float x0 = px - 0.5f, y0 = py - 0.5f;
    const float x1 = x0 + float(w), y1 = y0 + float(h);
    const HudVertex verts[4] = {
        { x0, y0, 0.0f, 1.0f, 0.0f, 0.0f },
        { x1, y0, 0.0f, 1.0f, 1.0f, 0.0f },
        { x0, y1, 0.0f, 1.0f, 0.0f, 1.0f },
        { x1, y1, 0.0f, 1.0f, 1.0f, 1.0f },
    };

    if (SUCCEEDED(dev->BeginScene())) {
        dev->DrawPrimitiveUP(D3DPT_TRIANGLESTRIP, 2, verts, sizeof(HudVertex));
        dev->EndScene();
    }
    g_stateBlock->Apply();
}

HRESULT STDMETHODCALLTYPE HookReset(IDirect3DDevice9* self, D3DPRESENT_PARAMETERS* params) {
    InterlockedIncrement(&g_inHook);
    if (g_curDevice == self || g_curDevice != nullptr) {
        ReleaseD3DResources();
        g_curDevice = nullptr;
    }
    HRESULT hr = g_origReset(self, params);
    InterlockedDecrement(&g_inHook);
    return hr;
}

HRESULT STDMETHODCALLTYPE HookDevicePresent(IDirect3DDevice9* self, const RECT* src, const RECT* dst,
                                            HWND wnd, const RGNDATA* dirty) {
    InterlockedIncrement(&g_inHook);
    if (!t_inPresent) {
        t_inPresent = true;
        if (!src && !dst) DrawHud(self);
        t_inPresent = false;
    }
    HRESULT hr = g_origDevPresent(self, src, dst, wnd, dirty);
    InterlockedDecrement(&g_inHook);
    return hr;
}

HRESULT STDMETHODCALLTYPE HookSwapPresent(IDirect3DSwapChain9* self, const RECT* src, const RECT* dst,
                                          HWND wnd, const RGNDATA* dirty, DWORD flags) {
    InterlockedIncrement(&g_inHook);
    if (!t_inPresent && !src && !dst) {
        t_inPresent = true;
        IDirect3DDevice9* dev = nullptr;
        if (SUCCEEDED(self->GetDevice(&dev)) && dev) {
            DrawHud(dev);
            dev->Release();
        }
        t_inPresent = false;
    }
    HRESULT hr = g_origSwapPresent(self, src, dst, wnd, dirty, flags);
    InterlockedDecrement(&g_inHook);
    return hr;
}

static uint64_t FileTimeToU64(const FILETIME& ft) {
    return (uint64_t(ft.dwHighDateTime) << 32) | uint64_t(ft.dwLowDateTime);
}

DWORD WINAPI HudSampleThread(LPVOID) {
    SYSTEM_INFO si{};
    GetSystemInfo(&si);
    double numCpus = si.dwNumberOfProcessors > 0 ? double(si.dwNumberOfProcessors) : 1.0;

    FILETIME ftC{}, ftE{}, ftK{}, ftU{};
    uint64_t prevProc = 0, prevWall = 0;
    if (GetProcessTimes(GetCurrentProcess(), &ftC, &ftE, &ftK, &ftU)) {
        prevProc = FileTimeToU64(ftK) + FileTimeToU64(ftU);
    }
    FILETIME ftNow{};
    GetSystemTimeAsFileTime(&ftNow);
    prevWall = FileTimeToU64(ftNow);

    // PDH GPU Engine wildcard query scoped strictly to our PID's 3D engines.
    PDH_HQUERY gpuQuery = nullptr;
    PDH_HCOUNTER gpuCounter = nullptr;
    wchar_t gpuPath[160]{};
    swprintf_s(gpuPath, L"\\GPU Engine(*pid_%lu_*engtype_3D*)\\Utilization Percentage", g_pid);
    bool pdhOk = false;
    auto openPdh = [&]() {
        if (gpuQuery) { PdhCloseQuery(gpuQuery); gpuQuery = nullptr; gpuCounter = nullptr; }
        if (PdhOpenQueryW(nullptr, 0, &gpuQuery) == ERROR_SUCCESS &&
            PdhAddEnglishCounterW(gpuQuery, gpuPath, 0, &gpuCounter) == ERROR_SUCCESS) {
            PdhCollectQueryData(gpuQuery);
            pdhOk = true;
        } else {
            pdhOk = false;
            if (gpuQuery) { PdhCloseQuery(gpuQuery); gpuQuery = nullptr; gpuCounter = nullptr; }
        }
    };
    openPdh();
    int pdhRetry = 0;

    std::vector<BYTE> pdhBuf;
    while (WaitForSingleObject(g_stopEvent, 1000) == WAIT_TIMEOUT) {
        // CPU %
        if (GetProcessTimes(GetCurrentProcess(), &ftC, &ftE, &ftK, &ftU)) {
            uint64_t curProc = FileTimeToU64(ftK) + FileTimeToU64(ftU);
            GetSystemTimeAsFileTime(&ftNow);
            uint64_t curWall = FileTimeToU64(ftNow);
            if (curWall > prevWall) {
                double pct = (double(curProc - prevProc) * 100.0) / (double(curWall - prevWall) * numCpus);
                g_cpuPct = static_cast<float>(std::max(0.0, std::min(100.0, pct)));
            }
            prevProc = curProc;
            prevWall = curWall;
        }
        // RAM MB
        PROCESS_MEMORY_COUNTERS pmc{};
        if (K32GetProcessMemoryInfo(GetCurrentProcess(), &pmc, sizeof(pmc))) {
            g_ramMb = static_cast<uint32_t>(pmc.WorkingSetSize / (1024u * 1024u));
        }
        // GPU 3D %
        if (!pdhOk) {
            if (++pdhRetry >= 5) { pdhRetry = 0; openPdh(); }
            g_gpuPct = -1.0f;
            continue;
        }
        PDH_STATUS st = PdhCollectQueryData(gpuQuery);
        if (st != ERROR_SUCCESS) { pdhOk = false; g_gpuPct = -1.0f; continue; }
        DWORD bufSize = 0, itemCount = 0;
        st = PdhGetFormattedCounterArrayW(gpuCounter, PDH_FMT_DOUBLE, &bufSize, &itemCount, nullptr);
        if (st == PDH_MORE_DATA && bufSize > 0) {
            pdhBuf.resize(bufSize);
            auto* items = reinterpret_cast<PDH_FMT_COUNTERVALUE_ITEM_W*>(pdhBuf.data());
            if (PdhGetFormattedCounterArrayW(gpuCounter, PDH_FMT_DOUBLE, &bufSize, &itemCount, items) == ERROR_SUCCESS) {
                double peak = -1.0;
                for (DWORD i = 0; i < itemCount; ++i) {
                    if (items[i].FmtValue.CStatus == PDH_CSTATUS_VALID_DATA ||
                        items[i].FmtValue.CStatus == PDH_CSTATUS_NEW_DATA) {
                        peak = std::max(peak, items[i].FmtValue.doubleValue);
                    }
                }
                g_gpuPct = peak >= 0.0 ? static_cast<float>(std::min(100.0, peak)) : -1.0f;
            }
        } else if (st != ERROR_SUCCESS) {
            // Re-open periodically in case engine instance wasn't created yet during early boot.
            if (++pdhRetry >= 5) { pdhRetry = 0; openPdh(); }
            g_gpuPct = -1.0f;
        }
    }
    if (gpuQuery) PdhCloseQuery(gpuQuery);
    return 0;
}

static bool IsInModule(const void* addr, const char* modName) {
    HMODULE mod = nullptr;
    if (!GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            static_cast<LPCSTR>(addr), &mod)) return false;
    return mod == GetModuleHandleA(modName);
}

static bool PatchVtblSlot(void** vtbl, int index, void* hookFn, void** outOrig) {
    if (!vtbl) return false;
    DWORD oldProt = 0;
    if (!VirtualProtect(&vtbl[index], sizeof(void*), PAGE_EXECUTE_READWRITE, &oldProt)) {
        LogLine("VirtualProtect failed vtbl=%p idx=%d err=%lu", vtbl, index, GetLastError());
        return false;
    }
    void* prev = InterlockedExchangePointer(&vtbl[index], hookFn);
    DWORD dummy = 0;
    VirtualProtect(&vtbl[index], sizeof(void*), oldProt, &dummy);
    if (outOrig && !*outOrig && prev != hookFn) *outOrig = prev;
    return true;
}

static void PatchDeviceVtbl(IDirect3DDevice9* dev) {
    if (!dev) return;
    void** vtbl = *reinterpret_cast<void***>(dev);
    if (!vtbl) return;
    bool okR = PatchVtblSlot(vtbl, 16, reinterpret_cast<void*>(&HookReset), reinterpret_cast<void**>(&g_origReset));
    bool okP = PatchVtblSlot(vtbl, 17, reinterpret_cast<void*>(&HookDevicePresent), reinterpret_cast<void**>(&g_origDevPresent));
    LogLine("patched live device vtbl=%p static=%d reset=%d present=%d",
        vtbl, IsInModule(vtbl, "d3d9.dll") ? 1 : 0, okR ? 1 : 0, okP ? 1 : 0);
}

HRESULT STDMETHODCALLTYPE HookCreateDevice(IDirect3D9* self, UINT adapter, D3DDEVTYPE devType, HWND focusWnd,
                                           DWORD flags, D3DPRESENT_PARAMETERS* pp, IDirect3DDevice9** outDev) {
    InterlockedIncrement(&g_inHook);
    HRESULT hr = g_origCreateDevice(self, adapter, devType, focusWnd, flags, pp, outDev);
    if (SUCCEEDED(hr) && outDev && *outDev) {
        PatchDeviceVtbl(*outDev);
        IDirect3DSwapChain9* sc = nullptr;
        if (SUCCEEDED((*outDev)->GetSwapChain(0, &sc)) && sc) {
            void** sv = *reinterpret_cast<void***>(sc);
            if (sv && sv != g_swapVtbl && sv[3] != reinterpret_cast<void*>(&HookSwapPresent)) {
                PatchVtblSlot(sv, 3, reinterpret_cast<void*>(&HookSwapPresent), reinterpret_cast<void**>(&g_origSwapPresent));
            }
            sc->Release();
        }
    }
    InterlockedDecrement(&g_inHook);
    return hr;
}

static bool InstallD3D9Hooks() {
    HMODULE d3d9 = GetModuleHandleA("d3d9.dll");
    if (!d3d9) d3d9 = LoadLibraryA("d3d9.dll");
    if (!d3d9) { LogLine("d3d9.dll load failed err=%lu", GetLastError()); return false; }

    auto createFn = reinterpret_cast<Direct3DCreate9Fn>(GetProcAddress(d3d9, "Direct3DCreate9"));
    if (!createFn) { LogLine("Direct3DCreate9 not found"); return false; }

    IDirect3D9* d3d = createFn(D3D_SDK_VERSION);
    if (!d3d) { LogLine("Direct3DCreate9 returned null"); return false; }

    g_d3dVtbl = *reinterpret_cast<void***>(d3d);
    g_d3dVtblIsStatic = g_d3dVtbl && IsInModule(g_d3dVtbl, "d3d9.dll");

    HWND tmpWnd = CreateWindowExA(0, "STATIC", "BFOLHudProbe", WS_POPUP, 0, 0, 16, 16,
        nullptr, nullptr, g_self, nullptr);
    if (!tmpWnd) { d3d->Release(); LogLine("CreateWindowExA failed err=%lu", GetLastError()); return false; }

    D3DPRESENT_PARAMETERS pp{};
    pp.Windowed = TRUE;
    pp.SwapEffect = D3DSWAPEFFECT_DISCARD;
    pp.BackBufferFormat = D3DFMT_UNKNOWN;
    pp.BackBufferWidth = 16;
    pp.BackBufferHeight = 16;
    pp.hDeviceWindow = tmpWnd;

    IDirect3DDevice9* dev = nullptr;
    HRESULT hr = d3d->CreateDevice(D3DADAPTER_DEFAULT, D3DDEVTYPE_HAL, tmpWnd,
        D3DCREATE_HARDWARE_VERTEXPROCESSING | D3DCREATE_DISABLE_DRIVER_MANAGEMENT, &pp, &dev);
    if (FAILED(hr) || !dev) {
        hr = d3d->CreateDevice(D3DADAPTER_DEFAULT, D3DDEVTYPE_HAL, tmpWnd,
            D3DCREATE_SOFTWARE_VERTEXPROCESSING, &pp, &dev);
    }
    if (FAILED(hr) || !dev) {
        DestroyWindow(tmpWnd);
        d3d->Release();
        LogLine("CreateDevice probe failed hr=0x%08lX", hr);
        return false;
    }

    // Inspect vtables BEFORE releasing probe objects.
    void** devVtbl = *reinterpret_cast<void***>(dev);
    g_devVtblIsStatic = devVtbl && IsInModule(devVtbl, "d3d9.dll");
    if (g_devVtblIsStatic) {
        g_devVtbl = devVtbl;
    }
    IDirect3DSwapChain9* sc = nullptr;
    void** swapVtbl = nullptr;
    if (SUCCEEDED(dev->GetSwapChain(0, &sc)) && sc) {
        swapVtbl = *reinterpret_cast<void***>(sc);
        if (swapVtbl && IsInModule(swapVtbl, "d3d9.dll")) g_swapVtbl = swapVtbl;
        sc->Release();
    }

    bool okCreate = false;
    bool okReset = false;
    bool okDevP = false;
    bool okSwapP = false;

    if (g_d3dVtblIsStatic) {
        okCreate = PatchVtblSlot(g_d3dVtbl, 16, reinterpret_cast<void*>(&HookCreateDevice), reinterpret_cast<void**>(&g_origCreateDevice));
    }
    if (g_devVtblIsStatic) {
        okReset = PatchVtblSlot(g_devVtbl, 16, reinterpret_cast<void*>(&HookReset), reinterpret_cast<void**>(&g_origReset));
        okDevP = PatchVtblSlot(g_devVtbl, 17, reinterpret_cast<void*>(&HookDevicePresent), reinterpret_cast<void**>(&g_origDevPresent));
    }
    if (g_swapVtbl) {
        okSwapP = PatchVtblSlot(g_swapVtbl, 3, reinterpret_cast<void*>(&HookSwapPresent), reinterpret_cast<void**>(&g_origSwapPresent));
    }

    dev->Release();
    DestroyWindow(tmpWnd);
    d3d->Release();

    LogLine("hooks installed: d3dVtbl=%p(static=%d) devVtbl=%p(static=%d) swapVtbl=%p create=%d reset=%d devPresent=%d swapPresent=%d",
        g_d3dVtbl, g_d3dVtblIsStatic ? 1 : 0, devVtbl, g_devVtblIsStatic ? 1 : 0, g_swapVtbl,
        okCreate ? 1 : 0, okReset ? 1 : 0, okDevP ? 1 : 0, okSwapP ? 1 : 0);
    return okSwapP || (okReset && okDevP) || okCreate;
}

DWORD WINAPI HudInitThread(LPVOID) {
    if (InterlockedCompareExchange(&g_shuttingDown, 0, 0)) return 0;

    if (!InstallD3D9Hooks()) return 1;
    InterlockedExchange(&g_hooked, 1);

    g_sampleThread = CreateThread(nullptr, 0, HudSampleThread, nullptr, 0, nullptr);
    if (g_sampleThread) SetThreadPriority(g_sampleThread, THREAD_PRIORITY_BELOW_NORMAL);
    return 0;
}

} // namespace

static void ShutdownCore() {
    InterlockedExchange(&g_shuttingDown, 1);
    if (g_stopEvent) SetEvent(g_stopEvent);
    if (g_d3dVtblIsStatic && g_d3dVtbl && g_origCreateDevice) PatchVtblSlot(g_d3dVtbl, 16, reinterpret_cast<void*>(g_origCreateDevice), nullptr);
    if (g_devVtblIsStatic && g_devVtbl && g_origReset) PatchVtblSlot(g_devVtbl, 16, reinterpret_cast<void*>(g_origReset), nullptr);
    if (g_devVtblIsStatic && g_devVtbl && g_origDevPresent) PatchVtblSlot(g_devVtbl, 17, reinterpret_cast<void*>(g_origDevPresent), nullptr);
    if (g_swapVtbl && g_origSwapPresent) PatchVtblSlot(g_swapVtbl, 3, reinterpret_cast<void*>(g_origSwapPresent), nullptr);
    for (int i = 0; i < 50 && InterlockedCompareExchange(&g_inHook, 0, 0) > 0; ++i) Sleep(10);
    if (g_initThread) { WaitForSingleObject(g_initThread, 1500); CloseHandle(g_initThread); g_initThread = nullptr; }
    if (g_sampleThread) { WaitForSingleObject(g_sampleThread, 2000); CloseHandle(g_sampleThread); g_sampleThread = nullptr; }
    ReleaseD3DResources();
    ReleaseDib();
    if (g_fontBold) { DeleteObject(g_fontBold); g_fontBold = nullptr; }
    if (g_fontReg) { DeleteObject(g_fontReg); g_fontReg = nullptr; }
    if (g_fontSmall) { DeleteObject(g_fontSmall); g_fontSmall = nullptr; }
    if (g_fontBig) { DeleteObject(g_fontBig); g_fontBig = nullptr; }
    if (g_mmcssHandle && g_avrt) {
        auto revFn = reinterpret_cast<AvRevertMmThreadCharFn>(GetProcAddress(g_avrt, "AvRevertMmThreadCharacteristics"));
        if (revFn) revFn(g_mmcssHandle);
        g_mmcssHandle = nullptr;
    }
    if (g_stopEvent) { CloseHandle(g_stopEvent); g_stopEvent = nullptr; }
    if (g_lockReady) { DeleteCriticalSection(&g_lock); g_lockReady = false; }
}

// Exported helpers for isolated self-test / explicit clean shutdown before FreeLibrary.
extern "C" __declspec(dllexport) int __cdecl BfolHud_IsHooked() {
    return static_cast<int>(InterlockedCompareExchange(&g_hooked, 0, 0));
}

extern "C" __declspec(dllexport) void __cdecl BfolHud_SetMode(int mode) {
    if (mode >= 0 && mode <= 2) InterlockedExchange(&g_mode, mode);
}

extern "C" __declspec(dllexport) int __cdecl BfolHud_GetMode() {
    return static_cast<int>(InterlockedCompareExchange(&g_mode, 0, 0));
}

extern "C" __declspec(dllexport) void __cdecl BfolHud_Shutdown() {
    ShutdownCore();
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_self = hModule;
        g_pid = GetCurrentProcessId();
        DisableThreadLibraryCalls(hModule);
        QueryPerformanceFrequency(&g_qpcFreq);
        InitializeCriticalSection(&g_lock);
        g_lockReady = true;
        g_stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        g_initThread = CreateThread(nullptr, 0, HudInitThread, nullptr, 0, nullptr);
    } else if (reason == DLL_PROCESS_DETACH) {
        // Never wait on worker threads under the loader lock.
        InterlockedExchange(&g_shuttingDown, 1);
        if (g_stopEvent) SetEvent(g_stopEvent);
    }
    return TRUE;
}
