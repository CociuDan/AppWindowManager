using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using Microsoft.Win32;
using AppWindowManager.Shared;

namespace AppWindowManager.Installer.Services;

/// <summary>
/// Installs the app from the package carried inside the installer, and adds the shortcuts and the Installed apps entry.
/// Installing again over an installed copy replaces it.
/// </summary>
internal static class AppInstaller
{
    private const string PackageResource = "AppPackage.zip";

    /// <summary>Whether this copy carries the package. Only the pipeline's builds do.</summary>
    public static bool HasPackage => Assembly.GetExecutingAssembly().GetManifestResourceInfo(PackageResource) is not null;

    /// <summary>The installer's version, which is the package's, such as 0.0.3.</summary>
    public static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>The package carried inside the installer: the app, zipped.</summary>
    public static Stream OpenPackage() =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(PackageResource)
        ?? throw new InvalidOperationException("This copy of the installer has nothing to install.");

    /// <param name="progress">Told the share done, from 0 to 1.</param>
    public static void Install(string installFolder, IProgress<double> progress)
    {
        installFolder = Path.GetFullPath(installFolder);

        // A copy already installed closes first, wherever it is, so its files can be replaced. It only arranges taskbar
        // buttons, and saves the order as it changes, so closing it loses nothing.
        progress.Report(0.02);
        var previous = InstallLayout.InstallFolder;
        RunningApp.CloseEverywhere(previous);
        RunningApp.CloseEverywhere(installFolder);
        if (previous is not null
            && !string.Equals(Path.GetFullPath(previous), installFolder, StringComparison.OrdinalIgnoreCase))
        {
            InstalledFiles.Remove(previous);
        }

        // Emptied first, waiting a little for files a closing program hasn't let go of yet.
        InstalledFiles.DeleteFolder(InstallLayout.AppFolder(installFolder));

        // Only administrators and Windows may change it, as it starts for everyone who signs in. Program Files is
        // already like that, but another folder chosen to install in may not be.
        SecureFolder.Ensure(installFolder);

        progress.Report(0.05);
        using (var package = OpenPackage())
        using (var archive = new ZipArchive(package, ZipArchiveMode.Read))
        {
            PackageArchive.ExtractFolder(archive, InstallLayout.AppFolderName, InstallLayout.AppFolder(installFolder),
                share => progress.Report(0.05 + 0.8 * share));
        }

        // This installer, copied in, is the uninstaller.
        File.Copy(Environment.ProcessPath!, Path.Combine(installFolder, InstallLayout.UninstallerName), overwrite: true);

        progress.Report(0.9);
        Register(installFolder);
        Shortcuts.Create(installFolder);
        progress.Report(1);
    }

    /// <summary>
    /// Opens the installed app as the person signed in, without the installer's administrator rights,
    /// by asking Windows' shell to open it. Opened by hand, it shows its window.
    /// </summary>
    public static void OpenApp(string installFolder)
    {
        try
        {
            var appExe = Path.Combine(InstallLayout.AppFolder(Path.GetFullPath(installFolder)), InstallLayout.AppExeName);
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{appExe}\""))?.Dispose();
        }
        catch (Exception)
        {
            // It's in the Start menu.
        }
    }

    /// <summary>Writes the app's own key, read by the app, and its entry in Installed apps, for this version.</summary>
    public static void Register(string installFolder)
    {
        using var machine = InstallLayout.OpenMachineKey();
        using (var key = machine.CreateSubKey(InstallLayout.RegistryKeyPath))
        {
            key.SetValue(InstallLayout.InstallFolderValue, installFolder);
            key.SetValue(InstallLayout.VersionValue, Version);
        }

        var appExe = Path.Combine(InstallLayout.AppFolder(installFolder), InstallLayout.AppExeName);
        var uninstaller = Path.Combine(installFolder, InstallLayout.UninstallerName);

        using var entry = machine.CreateSubKey(InstallLayout.UninstallKeyPath);
        entry.SetValue("DisplayName", InstallLayout.ProductName);
        entry.SetValue("DisplayVersion", Version);
        entry.SetValue("DisplayIcon", $"\"{appExe}\",0");
        entry.SetValue("InstallLocation", installFolder);
        entry.SetValue("UninstallString", $"\"{uninstaller}\" {App.UninstallArgument}");
        entry.SetValue("NoModify", 1, RegistryValueKind.DWord);
        entry.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        entry.SetValue("EstimatedSize", (int)(FolderSize(installFolder) / 1024), RegistryValueKind.DWord);
    }

    private static long FolderSize(string folder) =>
        new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
}
