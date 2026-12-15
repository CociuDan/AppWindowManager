namespace AppWindowManager.Shared;

/// <summary>
/// Starts asynchronous work from where it can't be awaited, such as an event handler, without async void: a failure is
/// handed to the caller to report, rather than taking the process down from wherever the work happened to resume.
/// </summary>
public static class BackgroundWork
{
    /// <summary>
    /// Starts the work on this thread, so it carries on there after each await, as a UI thread's event handler would.
    /// </summary>
    /// <param name="failed">Told the exception, should the work throw one.</param>
    public static void Start(Func<Task> work, Action<Exception> failed) => _ = RunAsync(work, failed);

    private static async Task RunAsync(Func<Task> work, Action<Exception> failed)
    {
        try
        {
            await work();
        }
        catch (Exception exception)
        {
            failed(exception);
        }
    }
}
