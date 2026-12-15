using Microsoft.Win32;

namespace AppWindowManager.Shared;

/// <summary>
/// Where the installed app keeps its parts. The install folder, such as C:\Program Files\AppWindowManager, holds the
/// app in a folder of its own and the uninstaller. Only administrators can change it. Each person's saved order and log
/// are in their own %LocalAppData%\AppWindowManager.
/// </summary>
public static class InstallLayout
{
    public const string ProductName = "App Window Manager";
    public const string DefaultFolderName = "AppWindowManager";
    public const string AppFolderName = "app";
    public const string AppExeName = "AppWindowManager.exe";
    public const string AppProcessName = "AppWindowManager";
    public const string UninstallerName = "Uninstall.exe";

    /// <summary>The release's one file: the installer.</summary>
    public const string SetupFileName = "AppWindowManager-Setup.exe";

    /// <summary>Starts the app hidden in the tray, as when starting with Windows.</summary>
    public const string StartupArgument = "--startup";

    /// <summary>Where Windows looks for programs to start at sign-in, under HKEY_CURRENT_USER for one person.</summary>
    public const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>
    /// Where Task Manager's Startup apps tab, and Settings' Startup page, record a Run entry turned off or on. Windows
    /// doesn't document it, but it has worked this way since Windows 8. Only cleaned up on uninstall.
    /// </summary>
    public const string StartupApprovedKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// <summary>The app's value in the Run keys.</summary>
    public const string RunValueName = "AppWindowManager";

    /// <summary>Each person's own key, under HKEY_CURRENT_USER, such as whether they've chosen about starting with Windows.</summary>
    public const string UserKeyPath = @"SOFTWARE\AppWindowManager";

    /// <summary>The app's own key, under HKEY_LOCAL_MACHINE, with the install folder and version.</summary>
    public const string RegistryKeyPath = @"SOFTWARE\AppWindowManager";

    /// <summary>Its entry in Installed apps, under HKEY_LOCAL_MACHINE.</summary>
    public const string UninstallKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AppWindowManager";

    public const string InstallFolderValue = "InstallFolder";
    public const string VersionValue = "Version";

    /// <summary>The install folder, or null when the app isn't installed.</summary>
    public static string? InstallFolder => ReadValue(InstallFolderValue);

    /// <summary>The installed version, such as 0.0.3, or null when the app isn't installed.</summary>
    public static string? InstalledVersion => ReadValue(VersionValue);

    public static string AppFolder(string installFolder) => Path.Combine(installFolder, AppFolderName);

    /// <summary>Whether this process is the installed app, rather than a build run from the code.</summary>
    public static bool IsInstalledApp() =>
        InstallFolder is { } folder
        && string.Equals(
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
            Path.TrimEndingDirectorySeparator(AppFolder(folder)),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>HKEY_LOCAL_MACHINE, in its 64-bit view, where the app's keys are.</summary>
    public static RegistryKey OpenMachineKey() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    private static string? ReadValue(string name)
    {
        try
        {
            using var machine = OpenMachineKey();
            using var key = machine.OpenSubKey(RegistryKeyPath);
            return key?.GetValue(name) as string;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
