#include <windows.h>
#include <dwmapi.h>
#include <dispatcherqueue.h>
#include <windows.ui.composition.interop.h>
#include <winrt/Windows.System.h>
#include <winrt/Windows.UI.Composition.Desktop.h>

using namespace winrt;
using namespace Windows::UI::Composition;

struct BackdropWindow {
    HWND hwnd = CreateWindowExW(WS_EX_NOREDIRECTIONBITMAP | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW |
        WS_EX_NOACTIVATE | WS_EX_TOPMOST, L"STATIC", L"", WS_POPUP, 0, 0, 0, 0,
        nullptr, nullptr, GetModuleHandle(nullptr), nullptr);
    ~BackdropWindow() { if (hwnd) DestroyWindow(hwnd); }
};

struct Glass {
    HWND panel;
    int lastWidth{}, lastHeight{}, lastDiameter{};
    BackdropWindow backdrop;
    Windows::System::DispatcherQueueController queue{nullptr};
    Compositor compositor{nullptr};
    Desktop::DesktopWindowTarget target{nullptr};
    SpriteVisual surface{nullptr};

    explicit Glass(HWND host) : panel(host) {
        HWND window = backdrop.hwnd;
        check_pointer(window);
        if (!Windows::System::DispatcherQueue::GetForCurrentThread()) {
            DispatcherQueueOptions options{sizeof(options), DQTYPE_THREAD_CURRENT, DQTAT_COM_STA};
            check_hresult(CreateDispatcherQueueController(options,
                reinterpret_cast<ABI::Windows::System::IDispatcherQueueController**>(put_abi(queue))));
        }
        BOOL enable = TRUE;
        check_hresult(DwmSetWindowAttribute(window, DWMWA_USE_HOSTBACKDROPBRUSH, &enable, sizeof(enable)));
        compositor = Compositor();
        auto interop = compositor.as<ABI::Windows::UI::Composition::Desktop::ICompositorDesktopInterop>();
        check_hresult(interop->CreateDesktopWindowTarget(window, FALSE,
            reinterpret_cast<ABI::Windows::UI::Composition::Desktop::IDesktopWindowTarget**>(put_abi(target))));
        surface = compositor.CreateSpriteVisual();
        surface.RelativeSizeAdjustment({1,1});
        surface.Brush(compositor.CreateHostBackdropBrush());
        surface.Opacity(0);
        target.Root(surface);
    }
};

extern "C" __declspec(dllexport) HRESULT CreateGlass(HWND window, Glass** result) noexcept {
    try { *result = new Glass(window); return S_OK; }
    catch (...) { return to_hresult(); }
}

extern "C" __declspec(dllexport) HRESULT SetGlass(Glass* glass, float strength) noexcept {
    try {
        HWND window = glass->backdrop.hwnd;
        if (strength <= 0 || !IsWindowVisible(glass->panel)) {
            if (IsWindowVisible(window))
                ShowWindow(window, SW_HIDE);
            return S_OK;
        }
        RECT r{};
        check_bool(GetWindowRect(glass->panel, &r));
        glass->surface.Opacity(strength);
        int width = r.right - r.left, height = r.bottom - r.top;
        int d = MulDiv(16, GetDpiForWindow(glass->panel), 96);
        if (width != glass->lastWidth || height != glass->lastHeight || d != glass->lastDiameter) {
            HRGN clip = CreateRoundRectRgn(0, 0, width + 1, height + 1, d, d);
            if (clip && !SetWindowRgn(window, clip, FALSE)) DeleteObject(clip);
            glass->lastWidth = width;
            glass->lastHeight = height;
            glass->lastDiameter = d;
        }
        RECT current{};
        if (!IsWindowVisible(window) || !GetWindowRect(window, &current) ||
            !EqualRect(&current, &r) || GetWindow(window, GW_HWNDPREV) != glass->panel) {
            check_bool(SetWindowPos(window, glass->panel, r.left, r.top, width, height,
                SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOOWNERZORDER));
        }
        return S_OK;
    }
    catch (...) { return to_hresult(); }
}

extern "C" __declspec(dllexport) void CloseGlass(Glass* glass) noexcept { delete glass; }
