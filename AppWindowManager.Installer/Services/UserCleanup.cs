using System.IO;
using Microsoft.Win32;
using AppWindowManager.Shared;

namespace AppWindowManager.Installer.Services;

/// <summary>
/// Removes what the app keeps for each person on the PC: their saved order and log, and their Start with Windows
/// entry. People who aren't signed in have their registry files opened to reach theirs.
/// </summary>
internal static class UserCleanup
{
    private const string ProfileListPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

    // Local accounts and Microsoft accounts. Others, such as Windows' own service accounts, never run the app.
    private const string PersonSidPrefix = "S-1-5-21-";

    public static void RemoveForEveryone()
    {
        foreach (var (sid, profile) in Profiles())
        {
            try
            {
                RemoveFor(sid, profile);
            }
            catch (Exception)
            {
                // One person's files that can't be reached don't stop the others being cleaned.
            }
        }
    }

    private static IEnumerable<(string Sid, string Folder)> Profiles()
    {
        using var machine = InstallLayout.OpenMachineKey();
        using var list = machine.OpenSubKey(ProfileListPath);
        if (list is null)
        {
            yield break;
        }

        foreach (var sid in list.GetSubKeyNames().Where(sid => sid.StartsWith(PersonSidPrefix, StringComparison.Ordinal)))
        {
            using var profile = list.OpenSubKey(sid);
            if (profile?.GetValue("ProfileImagePath") is string path
                && Environment.ExpandEnvironmentVariables(path) is var folder
                && Directory.Exists(folder))
            {
                yield return (sid, folder);
            }
        }
    }

    private static void RemoveFor(string sid, string profile)
    {
        // The saved order and the log.
        InstalledFiles.DeleteFolder(Path.Combine(profile, "AppData", "Local", InstallLayout.DefaultFolderName));

        using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
        using var signedIn = users.OpenSubKey(sid, writable: true);
        if (signedIn is not null)
        {
            RemoveSettings(signedIn);
            return;
        }

        // Someone who isn't signed in: their registry is in their NTUSER.DAT.
        using var hive = UserHive.Open(Path.Combine(profile, "NTUSER.DAT"), $"AppWindowManager_{sid}");
        if (hive is not null)
        {
            RemoveSettings(hive.Root);
        }
    }

    private static void RemoveSettings(RegistryKey user)
    {
        using (var run = user.OpenSubKey(InstallLayout.RunKeyPath, writable: true))
        {
            run?.DeleteValue(InstallLayout.RunValueName, throwOnMissingValue: false);
        }

        // What Task Manager's Startup apps tab recorded for it.
        using (var approved = user.OpenSubKey(InstallLayout.StartupApprovedKeyPath, writable: true))
        {
            approved?.DeleteValue(InstallLayout.RunValueName, throwOnMissingValue: false);
        }

        user.DeleteSubKeyTree(InstallLayout.UserKeyPath, throwOnMissingSubKey: false);
    }
}
