#include "window.h"

#include <windows.h>

#include <d3d11.h>

#include <atomic>
#include <future>
#include <thread>

static const wchar_t kClassName[] = L"SoloModDummyGame";
static const wchar_t kText[] = L"SoloMod hotkey test\n\nPlease click here once and do not type.\nThis window closes by itself. Escape closes it now.";

static std::thread g_thread;
static std::atomic<HWND> g_window{nullptr};
static std::atomic<bool> g_fullscreen{false};
static std::atomic<std::int64_t> g_key_count{0};
static std::atomic<std::uint32_t> g_last_key{0};

static LRESULT CALLBACK WindowProcedure(HWND window, UINT message, WPARAM wparam, LPARAM lparam)
{
    switch (message)
    {
    case WM_KEYDOWN:
        if ((lparam & (1 << 30)) == 0)
        {
            g_last_key = static_cast<std::uint32_t>(wparam);
            ++g_key_count;
        }

        if (wparam == VK_ESCAPE)
        {
            PostQuitMessage(0);
        }

        return 0;

    case WM_CLOSE:
        PostQuitMessage(0);
        return 0;

    case WM_PAINT:
    {
        PAINTSTRUCT paint;
        HDC dc = BeginPaint(window, &paint);
        RECT area;
        GetClientRect(window, &area);
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, RGB(230, 230, 230));
        area.top = area.bottom / 3;
        DrawTextW(dc, kText, -1, &area, DT_CENTER | DT_NOPREFIX);
        EndPaint(window, &paint);
        return 0;
    }

    default:
        return DefWindowProcW(window, message, wparam, lparam);
    }
}

// Presents empty frames in exclusive fullscreen whenever the window is in front.
class Renderer
{
public:
    explicit Renderer(HWND window) : window_(window)
    {
        DXGI_SWAP_CHAIN_DESC description{};
        description.BufferCount = 2;
        description.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        description.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        description.OutputWindow = window;
        description.SampleDesc.Count = 1;
        description.Windowed = TRUE;
        D3D11CreateDeviceAndSwapChain(
            nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &description, &swap_chain_,
            &device_, nullptr, nullptr);
    }

    ~Renderer()
    {
        if (swap_chain_ != nullptr)
        {
            swap_chain_->SetFullscreenState(FALSE, nullptr); // Required before the swap chain is released.
            swap_chain_->Release();
        }

        if (device_ != nullptr)
        {
            device_->Release();
        }

        g_fullscreen = false;
    }

    Renderer(const Renderer&) = delete;
    Renderer& operator=(const Renderer&) = delete;

    void Frame()
    {
        if (swap_chain_ == nullptr)
        {
            return;
        }

        BOOL fullscreen = FALSE;
        swap_chain_->GetFullscreenState(&fullscreen, nullptr);
        if (!fullscreen && GetForegroundWindow() == window_ &&
            SUCCEEDED(swap_chain_->SetFullscreenState(TRUE, nullptr)))
        {
            swap_chain_->ResizeBuffers(0, 0, 0, DXGI_FORMAT_UNKNOWN, 0);
        }

        g_fullscreen = fullscreen != FALSE;
        swap_chain_->Present(1, 0);
    }

private:
    HWND window_;
    IDXGISwapChain* swap_chain_ = nullptr;
    ID3D11Device* device_ = nullptr;
};

static HWND CreateGameWindow()
{
    SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    WNDCLASSW window_class{};
    window_class.lpfnWndProc = WindowProcedure;
    window_class.hInstance = GetModuleHandleW(nullptr);
    window_class.hCursor = LoadCursorW(nullptr, MAKEINTRESOURCEW(32512)); // IDC_ARROW
    window_class.hbrBackground = static_cast<HBRUSH>(GetStockObject(BLACK_BRUSH));
    window_class.lpszClassName = kClassName;
    RegisterClassW(&window_class); // Fails harmlessly the second time.

    // Topmost, so that the user can click it if Windows does not let it come to the front by itself.
    HWND window = CreateWindowExW(
        WS_EX_TOPMOST, kClassName, L"SoloMod hotkey test", WS_POPUP | WS_VISIBLE, 0, 0, GetSystemMetrics(SM_CXSCREEN),
        GetSystemMetrics(SM_CYSCREEN), nullptr, nullptr, window_class.hInstance, nullptr);
    if (window != nullptr)
    {
        SetForegroundWindow(window);
    }

    return window;
}

static void RunWindow(WindowMode mode, std::promise<bool> opened)
{
    HWND window = CreateGameWindow();
    g_window = window;
    opened.set_value(window != nullptr);
    if (window == nullptr)
    {
        return;
    }

    {
        // Only fullscreen needs a renderer.
        Renderer* renderer = mode == WindowMode::Fullscreen ? new Renderer(window) : nullptr;
        MSG message{};
        while (message.message != WM_QUIT)
        {
            if (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
            {
                TranslateMessage(&message);
                DispatchMessageW(&message);
            }
            else if (renderer != nullptr)
            {
                renderer->Frame();
            }
            else
            {
                WaitMessage();
            }
        }

        delete renderer;
    }

    g_window = nullptr;
    DestroyWindow(window);
}

bool OpenGameWindow(WindowMode mode)
{
    if (g_window != nullptr)
    {
        return false;
    }

    CloseGameWindow(); // The user may have closed the last one with Escape.
    std::promise<bool> opened;
    std::future<bool> result = opened.get_future();
    g_thread = std::thread(RunWindow, mode, std::move(opened));
    return result.get();
}

void CloseGameWindow()
{
    HWND window = g_window;
    if (window != nullptr)
    {
        PostMessageW(window, WM_CLOSE, 0, 0);
    }

    if (g_thread.joinable())
    {
        g_thread.join();
    }
}

struct Search
{
    DWORD process_id;
    HWND window;
};

static BOOL CALLBACK FindByProcess(HWND window, LPARAM parameter)
{
    auto* search = reinterpret_cast<Search*>(parameter);
    wchar_t name[64]{};
    DWORD process_id = 0;
    GetWindowThreadProcessId(window, &process_id);
    GetClassNameW(window, name, 64);
    if (process_id == search->process_id && lstrcmpW(name, kClassName) == 0)
    {
        search->window = window;
        return FALSE;
    }

    return TRUE;
}

bool ShowGameWindow(unsigned long process_id)
{
    Search search{process_id, nullptr};
    EnumWindows(FindByProcess, reinterpret_cast<LPARAM>(&search));
    return search.window != nullptr && SetForegroundWindow(search.window);
}

WindowStatus GetWindowStatus()
{
    return {g_fullscreen, g_key_count, g_last_key};
}
