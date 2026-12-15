using System.Runtime.InteropServices;

namespace AppWindowManager.Shared.Interop;

/// <summary>Windows' PROCESS_INFORMATION, filled in when the app is started in a user's session.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct ProcessInformation
{
    public IntPtr Process;
    public IntPtr Thread;
    public int ProcessId;
    public int ThreadId;
}
