using AppWindowManager;

namespace AppWindowManager.Tests;

internal static class TestWindows
{
    public static AppWindow Window(int handle, string exe, string title, string className = "Main",
        int left = 0, int top = 0, int width = 800, int height = 600) =>
        new(new IntPtr(handle), exe, className, title, left, top, width, height, Minimized: false);

    public static Entry Entry(string id, string exe, string title, string className = "Main",
        int left = 0, int top = 0, int width = 800, int height = 600) =>
        new() { Id = id, ExePath = exe, ClassName = className, Title = title, Left = left, Top = top, Width = width, Height = height };

    public const string Notepad = @"C:\Windows\notepad.exe";
    public const string Code = @"C:\Program Files\Code\Code.exe";
    public const string Explorer = @"C:\Windows\explorer.exe";
}
