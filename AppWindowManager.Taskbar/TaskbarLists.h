#pragma once

#include <windows.h>
#include <string>

// Explorer's own lists behind the taskbar, found by following pointers from the task list window's object until the
// window being looked for turns up, instead of from a table of offsets for each Windows version:
//
//   task list (MSTaskListWClass) object
//     -> list of button groups, one per app's button
//        -> a group's list of buttons, one per window
//           -> a button's task item, which holds the window's handle
//        -> the group's task group, whose list of task items is the windows in order
//   thumbnail preview (TaskListThumbnailWnd) object, while it's open
//     -> list of thumbnails, each with its task item
//
// Run on the taskbar's thread only.
namespace TaskbarLists
{
    // Finds the lists the window is in and describes them as "key=value" lines, changing nothing.
    std::wstring Describe(HWND taskList, HWND window);
}

namespace TaskbarLists
{
    // Moves the window within its group: in the group's list of windows, its buttons, and the open preview's
    // thumbnails, before `before` (another window of the group), or last when that's null. Returns "key=value" lines.
    std::wstring Move(HWND taskList, HWND window, HWND before);
}

namespace TaskbarLists
{
    // The windows of the window's group, in the order of its buttons and thumbnails: "order=" and their handles.
    std::wstring Order(HWND taskList, HWND window);

    // The windows the open preview shows, in its order: "preview=" and their handles. `anyWindow` is any window with a
    // button, for where task items keep their windows. Its thumbnails count only when they're exactly one group's.
    std::wstring Preview(HWND taskList, HWND anyWindow);

    // Puts sliding thumbnails in their places at once, before the DLL is unloaded.
    void StopAnimations();
}
