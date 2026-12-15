using AppWindowManager.Shared;

namespace AppWindowManager;

/// <summary>
/// App Window Manager: keeps every app's windows in a fixed order on the Windows taskbar. Lives in the notification
/// area with no window of its own; started a second time, the running copy says it's running.
/// </summary>
internal static class Program
{
    private const string InstanceName = @"Local\AppWindowManager";
    private const string AnnounceEventName = @"Local\AppWindowManager.Announce";

    [STAThread]
    private static int Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, InstanceName, out var first);
        if (!first)
        {
            // Already running: ask it to say so.
            if (EventWaitHandle.TryOpenExisting(AnnounceEventName, out var announce))
            {
                using (announce)
                {
                    announce.Set();
                }
            }
            return 0;
        }

        var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        Log.Info($"Version {version} started with arguments: {string.Join(' ', args)}");

        try
        {
            ApplicationConfiguration.Initialize();
            using var announceRequests = new EventWaitHandle(false, EventResetMode.AutoReset, AnnounceEventName);
            // Not when Windows starts it, nor when the updater opens it again after an update: it was running already.
            var openedByHand = !args.Contains(Startup.Argument, StringComparer.OrdinalIgnoreCase)
                && !args.Contains(InstallLayout.UpdatedArgument, StringComparer.OrdinalIgnoreCase);
            using var context = new TrayContext(openedByHand, announceRequests);
            Application.Run(context);
            Log.Info("Exited.");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error($"Fatal: {ex}");
            return 1;
        }
    }
}
