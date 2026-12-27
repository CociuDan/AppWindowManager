#pragma once

// How the app talks to this DLL inside Explorer. The app hooks the taskbar's thread (WH_GETMESSAGE) with GetMsgProc,
// which loads this DLL into Explorer, then posts these registered messages to the taskbar's task list window
// (MSTaskListWClass). They're handled on the taskbar's own thread, the only one that may touch its lists, and the
// answer is sent back to the app's window with WM_COPYDATA. Keep in step with TaskbarHook.cs in the app.

// "Describe": find the lists the window is in and report them, changing nothing.
//   wParam: the app's window, for the answer.  lParam: a window whose button is on the taskbar.
#define AWM_MESSAGE_DESCRIBE L"AppWindowManager.Taskbar.Describe"

// The answer's WM_COPYDATA dwData; lpData is UTF-16 text, one "key=value" per line.
#define AWM_REPLY_DESCRIBE 0x41574D01

// "Connect": where to send the answers to Move. wParam: the app's window.
#define AWM_MESSAGE_CONNECT L"AppWindowManager.Taskbar.Connect"

// "Move": moves a window within its group, as a thumbnail dragged in 7+ Taskbar Tweaker does.
//   wParam: the window.  lParam: the window to put it before, or 0 for last.
#define AWM_MESSAGE_MOVE L"AppWindowManager.Taskbar.Move"
#define AWM_REPLY_MOVE 0x41574D02

// "Drag": a thumbnail is being dragged (wParam 1) or no longer is (wParam 0). Meanwhile the preview gets no mouse
// messages, so it neither hot-tracks the thumbnail under the pointer nor starts Peek on it, and stays open. Ends by
// itself after a minute, should the app never say.
#define AWM_MESSAGE_DRAG L"AppWindowManager.Taskbar.Drag"

// "Order": the windows of the window's group, in the order Explorer shows them.
//   wParam: the app's window, for the answer.  lParam: one of the group's windows.
// Answered "order=" and the windows' handles in hex, separated by commas, or "error=" and why.
#define AWM_MESSAGE_ORDER L"AppWindowManager.Taskbar.Order"
#define AWM_REPLY_ORDER 0x41574D03

// "Preview": the windows the open thumbnail preview shows, in its order, whichever button it's of.
//   wParam: the app's window, for the answer.  lParam: any window with a taskbar button, to learn where task items
//   keep their windows.
// Answered "preview=" and the windows' handles in hex, separated by commas, then, when it could be read, a line "places="
// with each one's left, top, right and bottom in TaskListOverlayWnd, separated by semicolons; "preview=closed" when none is open,
// "preview=unknown" when its thumbnails couldn't be told; or "error=" and why.
#define AWM_MESSAGE_PREVIEW L"AppWindowManager.Taskbar.Preview"
#define AWM_REPLY_PREVIEW 0x41574D04
