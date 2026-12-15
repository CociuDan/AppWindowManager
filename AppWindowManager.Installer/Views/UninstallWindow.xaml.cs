using System.Windows;
using AppWindowManager.Shared;
using System.Windows.Input;
using AppWindowManager.Installer.Services;

namespace AppWindowManager.Installer.Views;

/// <summary>The uninstaller's first page. Uninstall shows the progress page, which closes once everything's removed.</summary>
public partial class UninstallWindow : Window
{
    public UninstallWindow()
    {
        InitializeComponent();
    }

    private void Uninstall_Click(object sender, RoutedEventArgs e) =>
        BackgroundWork.Start(UninstallAsync, exception =>
        {
            MessageBox.Show($"App Window Manager couldn't be fully removed: {exception.Message}",
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
            Application.Current.Shutdown();
        });

    private async Task UninstallAsync()
    {
        var progress = new ProgressWindow("Uninstalling App Window Manager");
        Hide();
        progress.Show();

        Exception? failure = null;
        try
        {
            await Task.Run(() => AppUninstaller.Uninstall(progress.Progress));
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        progress.Close();
        if (failure is not null)
        {
            MessageBox.Show($"App Window Manager couldn't be fully removed: {failure.Message}",
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }

        AppUninstaller.DeleteSelfLater();
        Application.Current.Shutdown();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        AppUninstaller.DeleteSelfLater();
        Application.Current.Shutdown();
    }

    // The page has no title bar, so any empty part of it drags it.
    private void Page_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();
}
