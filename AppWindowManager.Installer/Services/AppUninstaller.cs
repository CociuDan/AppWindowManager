using System.IO;
using AppWindowManager.Installer.Interop;
using AppWindowManager.Shared;

namespace AppWindowManager.Installer.Services;

/// <summary>
/// Removes everything the app installed or kept, for everyone on the PC. The apps whose windows it ordered are left as
/// they are, and their taskbar buttons stay where they are.
/// </summary>
internal static class AppUninstaller
{
    /// <param name="progress">Told the share done, from 0 to 1.</param>
    public static void Uninstall(IProgress<double> progress)
    {
        var installFolder = InstallLayout.InstallFolder;

        progress.Report(0.05);
        RunningApp.CloseEverywhere(installFolder);
        UpdaterService.Remove();

        progress.Report(0.15);
        UserCleanup.RemoveForEveryone();

        progress.Report(0.6);
        Shortcuts.Remove();
        using (var machine = InstallLayout.OpenMachineKey())
        {
            machine.DeleteSubKeyTree(InstallLayout.UninstallKeyPath, throwOnMissingSubKey: false);
            machine.DeleteSubKeyTree(InstallLayout.RegistryKeyPath, throwOnMissingSubKey: false);
        }

        progress.Report(0.7);
        InstalledFiles.DeleteFolder(InstallLayout.DataFolder);

        progress.Report(0.8);
        if (installFolder is not null)
        {
            InstalledFiles.Remove(installFolder);
        }

        progress.Report(1);
    }

    /// <summary>
    /// Has Windows delete this copy of the uninstaller when it next restarts, as it can't delete itself while running.
    /// Only a temporary copy, never the installer someone downloaded.
    /// </summary>
    public static void DeleteSelfLater()
    {
        var self = Environment.ProcessPath;
        if (self is not null
            && Path.GetFileName(self).StartsWith(App.TemporaryUninstallerPrefix, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetDirectoryName(self), Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
        {
            NativeMethods.MoveFileEx(self, null, NativeMethods.MoveFileDelayUntilReboot);
        }
    }
}
