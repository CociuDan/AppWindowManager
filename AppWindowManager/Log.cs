namespace AppWindowManager;

/// <summary>Appends to %LOCALAPPDATA%\AppWindowManager\app.log, kept under about 1 MB.</summary>
internal static class Log
{
    private const long MaxBytes = 1_000_000;
    private static readonly Lock Gate = new();

    /// <summary>Tests point this elsewhere, so they never write to the real log.</summary>
    public static string FilePath { get; internal set; } = Path.Combine(AppPaths.DataFolder, "app.log");

    static Log()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var file = new FileInfo(FilePath);
            if (file.Exists && file.Length > MaxBytes)
                file.Delete();
        }
        catch (Exception)
        {
            // Logging must never stop the app.
        }
    }

    public static void Info(string message) => Write("INFO ", message);

    public static void Error(string message) => Write("ERROR", message);

    /// <summary>
    /// Starts asynchronous work from an event handler, which can't await it, logging it as <paramref name="what"/>
    /// should it fail. Never async void, whose failures would take the app down.
    /// </summary>
    public static void Start(Func<Task> work, string what) =>
        AppWindowManager.Shared.BackgroundWork.Start(work, exception => Error($"{what} failed: {exception}"));

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                File.AppendAllText(FilePath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // Logging must never stop the app.
        }
    }
}

internal static class AppPaths
{
    public static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppWindowManager");
}
