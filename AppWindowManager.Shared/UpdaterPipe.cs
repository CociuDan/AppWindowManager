using System.IO.Pipes;
using System.Text;

namespace AppWindowManager.Shared;

/// <summary>
/// How the app talks to the updater service: one line asked, one line answered, over a local named pipe.
/// The app can only ask for the status, a check, the install or dismissal of what the updater downloaded and checked
/// itself, release notes, or whether it checks by itself, so nothing can use the updater to run files of its own choosing.
/// </summary>
public static class UpdaterPipe
{
    public const string PipeName = "AppWindowManager.Updater";

    /// <summary>Answers with the status, including whether a new version is being prepared for install.</summary>
    public const string StatusCommand = "status";

    /// <summary>Checks GitHub now, downloads any update, then answers with the status.</summary>
    public const string CheckCommand = "check";

    /// <summary>Reads the latest release notes from GitHub.</summary>
    public const string ReleaseNotesCommand = "release-notes";

    /// <summary>Installs the ready update once the app closes, then opens it again. Answers ok, or with the status if nothing is ready.</summary>
    public const string InstallCommand = "install";


    /// <summary>
    /// Followed by a version, dismisses it: deletes its downloaded and unpacked files, and doesn't download or offer it
    /// again by itself, only when the app asks for a check. Answers ok.
    /// </summary>
    public const string DismissCommand = "dismiss";

    /// <summary>
    /// Alone, answers whether the updater checks for updates by itself: on or off.
    /// Followed by on or off, changes it for everyone on the PC, and answers ok.
    /// </summary>
    public const string AutomaticCommand = "automatic";


    public const string OnOption = "on";
    public const string OffOption = "off";

    public const string OkReply = "ok";
    public const string ReleaseNotesUnavailableReply = "unavailable";

    private const string NoneReply = "none";
    private const string ReadyReply = "ready";
    private const string FailedReply = "failed";
    private const string PreparingReply = "preparing";

    // Older updaters reported downloading on its own, before preparing. Read as preparing, in case one answers.
    private const string DownloadingReply = "downloading";

    public static string Format(UpdateStatus status)
    {
        return status.State switch
        {
            UpdateState.Ready when status.Version is { } version && status.Notes is { } notes =>
                $"{ReadyReply} {FormatReleaseNotes(version, notes)}",
            UpdateState.Ready when status.Version is { } version => $"{ReadyReply} {version}",
            UpdateState.Ready => FailedReply,
            UpdateState.Preparing when status.Version is { } version => $"{PreparingReply} {version}",
            UpdateState.None => NoneReply,
            _ => FailedReply,
        };
    }

    public static UpdateStatus Parse(string? reply)
    {
        var parts = (reply ?? "").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts is [ReadyReply, var readyData])
        {
            if (ParseReleaseNotes(readyData) is { } release)
            {
                return new UpdateStatus(UpdateState.Ready, release.Version, release.Notes);
            }

            return new UpdateStatus(UpdateState.Ready, readyData);
        }

        return parts switch
        {
            [PreparingReply or DownloadingReply, var version] => new UpdateStatus(UpdateState.Preparing, version),
            [NoneReply] => new UpdateStatus(UpdateState.None),
            _ => new UpdateStatus(UpdateState.Failed),
        };
    }

    public static string FormatReleaseNotes(string version, string notes) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{version}\n{notes}"));

    public static (string Version, string Notes)? ParseReleaseNotes(string? reply)
    {
        if (string.IsNullOrEmpty(reply) || reply == ReleaseNotesUnavailableReply)
        {
            return null;
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(reply));
            var separator = decoded.IndexOf('\n');
            return separator > 0 ? (decoded[..separator], decoded[(separator + 1)..]) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Sends one line to the updater and returns its answer, or null if the updater isn't there or doesn't answer in time.</summary>
    public static async Task<string?> SendAsync(string line, TimeSpan timeout)
    {
        using var cancel = new CancellationTokenSource(timeout);
        try
        {
            await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(cancel.Token);

            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(line.AsMemory(), cancel.Token);
            return await reader.ReadLineAsync(cancel.Token);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
