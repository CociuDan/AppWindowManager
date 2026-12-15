using System.IO.Compression;

namespace AppWindowManager.Shared;

/// <summary>
/// A release package: a zip with the app in its app folder,
/// as the installer installs it.
/// </summary>
public static class PackageArchive
{
    /// <summary>
    /// Extracts one of the package's folders, such as app, into the destination, which is emptied first.
    /// Entries that would land outside it are refused.
    /// </summary>
    /// <param name="progress">Called with the share of the folder done so far, from 0 to 1.</param>
    public static void ExtractFolder(ZipArchive archive, string folderName, string destination, Action<double>? progress = null)
    {
        Empty(destination);
        Directory.CreateDirectory(destination);

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)) + Path.DirectorySeparatorChar;
        var prefix = folderName + "/";
        var entries = archive.Entries
            .Where(entry => entry.FullName.Replace('\\', '/').StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (entries.Count == 0)
            throw new InvalidDataException($"The package has no {folderName} folder.");

        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            var relative = entry.FullName.Replace('\\', '/')[prefix.Length..];
            var target = Path.GetFullPath(Path.Combine(root, relative));

            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The package has a file outside its {folderName} folder.");

            // Folders are listed with a trailing slash and no data.
            if (relative.Length == 0 || relative.EndsWith('/'))
                Directory.CreateDirectory(target);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }

            progress?.Invoke((index + 1) / (double)entries.Count);
        }
    }

    // What a file still in use is renamed to, next to the destination folder, to be deleted when it's no longer used.
    private const string SetAsideExtension = ".old";

    /// <summary>
    /// Deletes the folder and everything in it. A file still in use is renamed out of the way instead, as a program
    /// can't delete it but can rename it: the app's DLL, which Explorer keeps loaded for a moment after the app closes.
    /// Files set aside by an earlier time are deleted, if they're no longer in use.
    /// </summary>
    private static void Empty(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var parent = Path.GetDirectoryName(full)!;
        if (Directory.Exists(parent))
        {
            foreach (var old in Directory.EnumerateFiles(parent, "*" + SetAsideExtension))
            {
                try
                {
                    File.Delete(old);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        if (!Directory.Exists(full))
            return;
        foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                    break;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    if (attempt < 6)
                    {
                        Thread.Sleep(500);
                        continue;
                    }
                    File.Move(file, Path.Combine(parent, $"{Path.GetFileName(file)}.{Guid.NewGuid():N}{SetAsideExtension}"));
                    break;
                }
            }
        }
        Directory.Delete(full, recursive: true);
    }
}
