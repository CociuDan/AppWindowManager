using System.Runtime.InteropServices;

namespace AppWindowManager;

/// <summary>What the preview probe needs from Windows: processes' tokens and windows' DPI.</summary>
internal static partial class NativeMethods
{
    public const uint TOKEN_QUERY = 0x0008;
    public const int TokenSessionId = 12;
    public const int TokenElevation = 20;
    public const int TokenIntegrityLevel = 25;
    public const int TokenUIAccess = 26;

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);

    [DllImport("advapi32.dll")]
    public static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);

    [DllImport("advapi32.dll")]
    public static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);
}
