using System.Diagnostics;
using System.IO;
using System.Windows;
using AppWindowManager.Installer.Views;
using AppWindowManager.Shared;

namespace AppWindowManager.Installer;

/// <summary>Installs the app, or uninstalls it when started with --uninstall, as Installed apps and the Start menu shortcut do.</summary>
public partial class App : Application
{
    public const string UninstallArgument = "--uninstall";

    /// <summary>The name the uninstaller's temporary copy starts with.</summary>
    public const string TemporaryUninstallerPrefix = "AppWindowManager-Uninstall-";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (!e.Args.Contains(UninstallArgument))
        {
            new MainWindow().Show();
            return;
        }

        // The uninstaller removes its own folder, which it can't while running from it, so it runs from a temporary copy.
        if (IsInInstallFolder())
        {
            var copy = Path.Combine(Path.GetTempPath(), $"{TemporaryUninstallerPrefix}{Guid.NewGuid():N}.exe");
            File.Copy(Environment.ProcessPath!, copy);
            Process.Start(new ProcessStartInfo(copy, UninstallArgument) { UseShellExecute = false })?.Dispose();
            Shutdown();
            return;
        }

        new UninstallWindow().Show();
    }

    private static bool IsInInstallFolder() =>
        InstallLayout.InstallFolder is { } folder
        && string.Equals(
            Path.GetDirectoryName(Environment.ProcessPath),
            Path.TrimEndingDirectorySeparator(folder),
            StringComparison.OrdinalIgnoreCase);
}
