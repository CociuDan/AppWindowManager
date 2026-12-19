namespace AppWindowManager;

/// <summary>Recognises reopened windows as remembered entries.</summary>
internal static class Matching
{
    /// <summary>
    /// Pairs windows with entries, each used once. A window can only be an entry of the same app (exe). Among those,
    /// the same title counts most, then a similar title, the same window class and a similar place on the screen, so an
    /// app with several windows gets each back in its own slot. An app's window whose title changed still takes that
    /// app's free slot, unless <paramref name="allow"/> says it may not. Between slots that fit equally, as an app's
    /// maximised windows with new titles fit all its slots, the one whose window was open most recently wins: the
    /// windows an app restores after a restart are the ones open before it, not ones closed days ago.
    /// Before that, a window keeps the slot it has in <paramref name="current"/>, so windows that fit each other's
    /// slots as well as their own don't change places each time they're matched again.
    /// </summary>
    public static Dictionary<IntPtr, string> MatchWindowsToEntries(
        IEnumerable<AppWindow> windows, IEnumerable<Entry> entries, Func<AppWindow, Entry, bool>? allow = null,
        IReadOnlyDictionary<IntPtr, string?>? current = null)
    {
        var candidates = entries.ToList();
        var lastSeen = candidates.ToDictionary(e => e.Id, e => e.LastSeen);
        var pairs = new List<(IntPtr Window, string Entry, double Score)>();
        foreach (var window in windows)
        {
            foreach (var entry in candidates)
            {
                if (allow is not null && !allow(window, entry))
                    continue;
                var score = Score(window, entry);
                if (score > 0)
                    pairs.Add((window.Handle, entry.Id, score));
            }
        }

        bool IsCurrent(IntPtr window, string entry) => current is not null && current.GetValueOrDefault(window) == entry;

        // Greedy one-to-one assignment: best-scoring pairs first, then the slots windows have already, then the most
        // recently open ones. A stable sort keeps the rest in the given order.
        var result = new Dictionary<IntPtr, string>();
        var usedEntries = new HashSet<string>();
        var best = pairs.OrderByDescending(p => p.Score)
            .ThenByDescending(p => IsCurrent(p.Window, p.Entry))
            .ThenByDescending(p => lastSeen[p.Entry]);
        foreach (var pair in best)
        {
            if (result.ContainsKey(pair.Window) || usedEntries.Contains(pair.Entry))
                continue;
            result[pair.Window] = pair.Entry;
            usedEntries.Add(pair.Entry);
        }
        return result;
    }

    /// <summary>How well the title fits the slot's: 1 for the same title, otherwise <see cref="WordSimilarity"/>.</summary>
    public static double TitleStrength(string title, Entry entry) =>
        title == entry.Title ? 1 : WordSimilarity(title, entry.Title);

    /// <summary>A title at least this similar to a slot's counts as that slot's window, not just another of its app's.</summary>
    public const double StrongTitle = 0.5;

    // What browsers call an empty window's page.
    private static readonly HashSet<string> EmptyPages = new(StringComparer.OrdinalIgnoreCase)
    {
        "New Tab", "New Private Tab", "New Incognito Tab", "New InPrivate Tab", "InPrivate", "Private Browsing",
        "Start Page", "Speed Dial", "New Window", "Untitled",
    };

    // What Office calls a document not saved yet.
    private static readonly System.Text.RegularExpressions.Regex NewDocument =
        new(@"^(Document|Book|Presentation) ?\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Whether the title says nothing about which of its app's windows it is: an empty browser window's ("New Tab -
    /// Brave"), a new document's ("Document1 - Word"), or just the app's name (<paramref name="appName"/>, its name for
    /// itself), as a window shows while it loads. Every empty window has the same one.
    /// </summary>
    public static bool IsPlaceholder(string title, string? appName = null)
    {
        var core = Core(title, AppNameOf(title) ?? appName).Trim();
        return core.Length == 0 || EmptyPages.Contains(core) || NewDocument.IsMatch(core);
    }

    /// <summary>The last part of a title such as "Report.docx - Word": by Windows' convention, the app's name.</summary>
    internal static string? AppNameOf(string title)
    {
        var parts = Markers.Replace(title, "").Split(Separators, StringSplitOptions.TrimEntries);
        return parts.Length >= 2 && parts[^1].Length > 0 ? parts[^1] : null;
    }

    /// <summary>How well a window fits an entry; 0 when it can't be that entry (another app).</summary>
    internal static double Score(AppWindow window, Entry entry)
    {
        if (!string.Equals(window.ExePath, entry.ExePath, StringComparison.OrdinalIgnoreCase))
            return 0;

        var score = 200.0;
        if (window.ClassName == entry.ClassName)
            score += 100;

        if (window.Title == entry.Title)
            score += 1000;
        else
            score += 600 * WordSimilarity(window.Title, entry.Title);

        var distance = Math.Abs(window.Left - entry.Left) + Math.Abs(window.Top - entry.Top) +
                       Math.Abs(window.Width - entry.Width) + Math.Abs(window.Height - entry.Height);
        score += Math.Max(0, 400 - distance) / 4.0; // up to 100

        return score;
    }

    /// <summary>
    /// How alike two window titles are, from 0 to 1: the share of words they have in common (Jaccard), comparing what
    /// names the document or page, not the app. So the app's name at the end ("Report.docx - Word"), file extensions
    /// (".docx") and Office's bracketed markers ("[AutoRecovered]", "[Compatibility Mode]") are left out, and a title
    /// that's only the app's name ("Word", on its start screen) is like no document's. Case is ignored.
    /// </summary>
    internal static double WordSimilarity(string a, string b)
    {
        var appName = AppNameOf(a) ?? AppNameOf(b);
        HashSet<string> wordsA = Words(Core(a, appName)), wordsB = Words(Core(b, appName));
        if (wordsA.Count == 0 || wordsB.Count == 0)
            return 0;
        var shared = wordsA.Count(wordsB.Contains);
        return (double)shared / (wordsA.Count + wordsB.Count - shared);
    }

    private static readonly System.Text.RegularExpressions.Regex Markers = new(@"\[[^\]]*\]");
    private static readonly System.Text.RegularExpressions.Regex Extensions = new(@"(?<=\w)\.[A-Za-z][A-Za-z0-9]{0,4}\b");
    private static readonly string[] Separators = [" - ", " — ", " – "];

    /// <summary>The title without markers and without the app's name, at the end or as the whole title.</summary>
    private static string Core(string title, string? appName)
    {
        var text = Markers.Replace(title, "").Trim();
        if (appName is null)
            return text;
        if (text.Equals(appName, StringComparison.OrdinalIgnoreCase))
            return "";
        foreach (var separator in Separators)
        {
            var tail = separator + appName;
            if (text.EndsWith(tail, StringComparison.OrdinalIgnoreCase))
                return text[..^tail.Length];
        }
        return text;
    }

    private static HashSet<string> Words(string text) =>
        System.Text.RegularExpressions.Regex.Split(Extensions.Replace(text, ""), @"[^\p{L}\p{Nd}]+")
            .Where(w => w.Length > 0)
            .Select(w => w.ToLowerInvariant())
            .ToHashSet();
}
