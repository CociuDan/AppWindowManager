using Microsoft.Win32;

namespace AppWindowManager.Shared;

/// <summary>
/// Where the installed app keeps its parts. The install folder, such as C:\Program Files\AppWindowManager, holds the
/// app and the updater in folders of their own, the uninstaller, and the latest version's installer in a hidden folder.
/// The updater's settings and log are in C:\ProgramData\AppWindowManager. Only administrators can change either. Each
/// person's saved order and log are in their own %LocalAppData%\AppWindowManager.
/// </summary>
public static class InstallLayout
{
    public const string ProductName = "App Window Manager";
    public const string DefaultFolderName = "AppWindowManager";
    public const string AppFolderName = "app";
    public const string UpdaterFolderName = "updater";
    public const string AppExeName = "AppWindowManager.exe";
    public const string AppProcessName = "AppWindowManager";
    public const string UpdaterExeName = "AppWindowManager.Updater.exe";
    public const string UninstallerName = "Uninstall.exe";
    public const string ServiceName = "AppWindowManagerUpdater";
    public const string ServiceDisplayName = "App Window Manager Updater";
    public const string SettingsFileName = "updater.json";

    /// <summary>The release's one file: the installer, which the updater also downloads and runs to update.</summary>
    public const string SetupFileName = "AppWindowManager-Setup.exe";

    /// <summary>The hidden folder in the install folder where the updater keeps the latest version's installer.</summary>
    public const string UpdateFolderName = ".update";

    /// <summary>Runs the installer without pages, to update the installed app, as the updater does.</summary>
    public const string UpdateArgument = "--update";

    /// <summary>
    /// Runs the downloaded installer in the background to unpack the new app into the hidden .update folder, as the
    /// updater does after each download, so updating only has to swap folders.
    /// </summary>
    public const string PrepareArgument = "--prepare";

    /// <summary>
    /// Runs the installer after the updater swapped in the prepared app and opened it: it replaces the updater, records
    /// the new version and starts the updater again, all while the app is already open.
    /// </summary>
    public const string FinishArgument = "--finish";

    /// <summary>Opens the app after an update, which then doesn't say it's running, as it was already.</summary>
    public const string UpdatedArgument = "--updated";

    /// <summary>The folder in .update where the next version's app is unpacked ahead of time.</summary>
    public const string StagedFolderName = "staged";

    /// <summary>The file in the staged folder, written last, naming the version unpacked there.</summary>
    public const string StagedVersionFileName = "version.txt";

    /// <summary>The name the replaced app folder has for a moment during an update, also left if one was interrupted.</summary>
    public const string OldFolderSuffix = ".old";

    /// <summary>Followed by a Windows session number: the session to open the app in after updating.</summary>
    public const string SessionOption = "--session";

    /// <summary>A version that failed to install, so the updater doesn't offer it again.</summary>
    public const string FailedVersionValue = "FailedVersion";

    /// <summary>A version dismissed from the app, so the updater doesn't download or offer it again by itself.</summary>
    public const string DismissedVersionValue = "DismissedVersion";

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

    /// <summary>C:\ProgramData\AppWindowManager: the updater's settings and log.</summary>
    public static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), DefaultFolderName);

    public static string SettingsPath => Path.Combine(DataFolder, SettingsFileName);

    public static string AppFolder(string installFolder) => Path.Combine(installFolder, AppFolderName);

    public static string UpdaterFolder(string installFolder) => Path.Combine(installFolder, UpdaterFolderName);

    public static string UpdateFolder(string installFolder) => Path.Combine(installFolder, UpdateFolderName);

    public static string StagedFolder(string installFolder) => Path.Combine(UpdateFolder(installFolder), StagedFolderName);

    public static string StagedAppFolder(string installFolder) => Path.Combine(StagedFolder(installFolder), AppFolderName);

    /// <summary>The version unpacked and ready to swap in, or null if none is complete.</summary>
    public static string? StagedVersion(string installFolder)
    {
        try
        {
            var versionFile = Path.Combine(StagedFolder(installFolder), StagedVersionFileName);
            return File.Exists(versionFile) && Directory.Exists(StagedAppFolder(installFolder))
                ? File.ReadAllText(versionFile).Trim()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The version that last failed to install, or null if none has.</summary>
    public static string? FailedVersion => ReadValue(FailedVersionValue);

    /// <summary>The version last dismissed from the app, or null if none has been.</summary>
    public static string? DismissedVersion => ReadValue(DismissedVersionValue);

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
