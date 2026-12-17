using System.Collections.Concurrent;
using System.Diagnostics;

namespace AppWindowManager;

/// <summary>The names apps go by in the tray menu.</summary>
internal static class AppNames
{
    // Read once for each exe, as the taskbar is matched to apps by name every few seconds on Windows 11.
    private static readonly ConcurrentDictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The app's own name for itself, its exe's description, such as "Microsoft Word", or else the exe's name without
    /// its extension, as for an app that's no longer installed.
    /// </summary>
    public static string Of(string exePath) => Names.GetOrAdd(exePath, Read);

    private static string Read(string exePath)
    {
        try
        {
            var description = FileVersionInfo.GetVersionInfo(exePath).FileDescription?.Trim();
            if (!string.IsNullOrEmpty(description))
                return description;
        }
        catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException or IOException)
        {
            // Gone, or not ours to read: the file name says enough.
        }
        return Path.GetFileNameWithoutExtension(exePath);
    }
}
