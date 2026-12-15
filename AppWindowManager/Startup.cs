using Microsoft.Win32;
using AppWindowManager.Shared;

namespace AppWindowManager;

/// <summary>
/// Starting with Windows, for the current person, through their own Run key. Each person keeps their own window
/// order, so each chooses for themselves. The installed app turns it on the first time it runs for someone, until they
/// turn it off; a build run from the code leaves it off until turned on.
/// </summary>
internal static class Startup
{
    public const string Argument = InstallLayout.StartupArgument;
    private const string ChosenValue = "StartupChosen";

    private static string Command => $"\"{Environment.ProcessPath}\" {Argument}";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(InstallLayout.RunKeyPath);
            return key?.GetValue(InstallLayout.RunValueName) is string value && value.Length > 0;
        }
    }

    /// <summary>Turns it on or off, and remembers that the person chose.</summary>
    public static void Set(bool enabled)
    {
        Write(enabled);
        using var own = Registry.CurrentUser.CreateSubKey(InstallLayout.UserKeyPath);
        own.SetValue(ChosenValue, 1, RegistryValueKind.DWord);
    }

    /// <summary>
    /// As the app starts: the installed app turns it on for someone who has never chosen, and an entry that's on is
    /// pointed at this exe, in case the app was moved since.
    /// </summary>
    public static void Refresh()
    {
        try
        {
            if (IsEnabled)
            {
                using var key = Registry.CurrentUser.OpenSubKey(InstallLayout.RunKeyPath);
                if (key?.GetValue(InstallLayout.RunValueName) as string != Command)
                    Write(true);
            }
            else if (InstallLayout.IsInstalledApp() && !HasChosen)
                Write(true);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not update the Run entry: {ex.Message}");
        }
    }

    private static bool HasChosen
    {
        get
        {
            using var own = Registry.CurrentUser.OpenSubKey(InstallLayout.UserKeyPath);
            return own?.GetValue(ChosenValue) is not null;
        }
    }

    private static void Write(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(InstallLayout.RunKeyPath);
        if (enabled)
            run.SetValue(InstallLayout.RunValueName, Command);
        else
            run.DeleteValue(InstallLayout.RunValueName, throwOnMissingValue: false);
        Log.Info($"Start with Windows: {(enabled ? "on" : "off")}.");
    }
}
