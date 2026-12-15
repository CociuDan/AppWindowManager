#include <windows.h>
#include <string>

#include "Protocol.h"
#include "TaskbarLists.h"

namespace
{
    UINT g_describe = 0;
    UINT g_connect = 0;
    UINT g_move = 0;
    UINT g_drag = 0;
    UINT g_order = 0;
    UINT g_preview = 0;
    HWND g_replyTo = nullptr; // the app's window, from Connect
    ULONGLONG g_dragSince = 0; // when a drag began, or 0

    constexpr ULONGLONG DragLimit = 60 * 1000;

    bool IsMouseMessage(UINT message)
    {
        return (message >= WM_MOUSEFIRST && message <= WM_MOUSELAST) || (message >= WM_NCMOUSEMOVE && message <= WM_NCXBUTTONDBLCLK)
            || message == WM_MOUSEHOVER || message == WM_MOUSELEAVE || message == WM_NCMOUSEHOVER || message == WM_NCMOUSELEAVE;
    }

    // Whether the window is the thumbnail preview, or one of its own.
    bool IsPreview(HWND hwnd)
    {
        for (HWND at = hwnd; at; at = GetWindow(at, GW_OWNER))
        {
            HWND root = GetAncestor(at, GA_ROOT);
            wchar_t name[64];
            if (root && GetClassNameW(root, name, ARRAYSIZE(name))
                && (wcscmp(name, L"TaskListThumbnailWnd") == 0 || wcscmp(name, L"TaskListOverlayWnd") == 0)) return true;
            if (root != at) at = root;
        }
        return false;
    }

    void Reply(HWND to, ULONG_PTR kind, const std::wstring& text)
    {
        if (!IsWindow(to)) return;
        COPYDATASTRUCT data{};
        data.dwData = kind;
        data.cbData = static_cast<DWORD>((text.size() + 1) * sizeof(wchar_t));
        data.lpData = const_cast<wchar_t*>(text.c_str());
        // Never left waiting on the app: the taskbar would stop responding meanwhile.
        DWORD_PTR result = 0;
        SendMessageTimeoutW(to, WM_COPYDATA, 0, reinterpret_cast<LPARAM>(&data), SMTO_ABORTIFHUNG | SMTO_BLOCK, 1000, &result);
    }

    bool IsTaskList(HWND hwnd)
    {
        wchar_t name[64];
        return hwnd && GetClassNameW(hwnd, name, ARRAYSIZE(name)) && wcscmp(name, L"MSTaskListWClass") == 0;
    }
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        DisableThreadLibraryCalls(module);
        g_describe = RegisterWindowMessageW(AWM_MESSAGE_DESCRIBE);
        g_connect = RegisterWindowMessageW(AWM_MESSAGE_CONNECT);
        g_move = RegisterWindowMessageW(AWM_MESSAGE_MOVE);
        g_drag = RegisterWindowMessageW(AWM_MESSAGE_DRAG);
        g_order = RegisterWindowMessageW(AWM_MESSAGE_ORDER);
        g_preview = RegisterWindowMessageW(AWM_MESSAGE_PREVIEW);
    }
    else if (reason == DLL_PROCESS_DETACH)
    {
        TaskbarLists::StopAnimations(); // its timer would call into the DLL once it's gone
    }
    return TRUE;
}

// The WH_GETMESSAGE hook the app sets on the taskbar's thread: sees the app's messages to the task list as the
// taskbar takes them from its queue, acts on them there, and turns them into WM_NULL so the taskbar ignores them.
extern "C" LRESULT CALLBACK GetMsgProc(int code, WPARAM wParam, LPARAM lParam)
{
    if (code == HC_ACTION && wParam == PM_REMOVE)
    {
        auto* message = reinterpret_cast<MSG*>(lParam);
        UINT kind = message->message;

        // While a thumbnail is dragged, the preview doesn't see the mouse.
        if (g_dragSince != 0 && GetTickCount64() - g_dragSince > DragLimit) g_dragSince = 0;
        if (g_dragSince != 0 && IsMouseMessage(kind) && IsPreview(message->hwnd))
        {
            message->message = WM_NULL;
            return CallNextHookEx(nullptr, code, wParam, lParam);
        }

        if (kind != 0 && (kind == g_describe || kind == g_connect || kind == g_move || kind == g_drag || kind == g_order
                || kind == g_preview)
            && IsTaskList(message->hwnd))
        {
            message->message = WM_NULL;
            if (kind == g_preview)
                Reply(reinterpret_cast<HWND>(message->wParam), AWM_REPLY_PREVIEW,
                    TaskbarLists::Preview(message->hwnd, reinterpret_cast<HWND>(message->lParam)));
            else if (kind == g_order)
                Reply(reinterpret_cast<HWND>(message->wParam), AWM_REPLY_ORDER,
                    TaskbarLists::Order(message->hwnd, reinterpret_cast<HWND>(message->lParam)));
            else if (kind == g_drag)
                g_dragSince = message->wParam ? GetTickCount64() : 0;
            else if (kind == g_describe)
                Reply(reinterpret_cast<HWND>(message->wParam), AWM_REPLY_DESCRIBE,
                    TaskbarLists::Describe(message->hwnd, reinterpret_cast<HWND>(message->lParam)));
            else if (kind == g_connect)
                g_replyTo = reinterpret_cast<HWND>(message->wParam);
            else
            {
                std::wstring result = TaskbarLists::Move(message->hwnd,
                    reinterpret_cast<HWND>(message->wParam), reinterpret_cast<HWND>(message->lParam));
                Reply(g_replyTo, AWM_REPLY_MOVE, result);
            }
        }
    }
    return CallNextHookEx(nullptr, code, wParam, lParam);
}
