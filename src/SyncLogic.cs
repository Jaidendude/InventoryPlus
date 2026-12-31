// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
// Adapted from SyncMonitor 1.0.0 and SyncDetails 1.0.0 by Josey.
using System.Text;
using System.Text.RegularExpressions;
using Rec = FrooxEngine.Store.Record;

namespace InventoryPlus;

/// <summary>One upload that ended. "Raw" is the game's own reason for a failure.</summary>
internal sealed record Upload(DateTime Time, string Owner, string Id, string Name, string Type, string? Path, bool Ok, string Raw);

/// <summary>What was uploaded since the start, and which items are still not in the cloud. Uploads end on other threads, so everything here locks.</summary>
internal sealed class UploadHistory
{
    public const int Max = 60;

    private readonly object _lock = new();
    private readonly LinkedList<Upload> _all = new();
    private readonly Dictionary<(string, string), Upload> _failed = new();

    public void Add(Upload u)
    {
        lock (_lock)
        {
            _all.AddFirst(u);
            while (_all.Count > Max) _all.RemoveLast();
            if (u.Ok) _failed.Remove((u.Owner, u.Id)); else _failed[(u.Owner, u.Id)] = u;    // kept however much is uploaded after it
        }
    }

    /// <summary>Newest first.</summary>
    public List<Upload> All { get { lock (_lock) return _all.ToList(); } }
    /// <summary>Items whose last upload did not work.</summary>
    public List<Upload> Failed { get { lock (_lock) return _failed.Values.OrderByDescending(f => f.Time).ToList(); } }
    /// <summary>There is nothing left to upload for this item.</summary>
    public void Settle(string owner, string id) { lock (_lock) _failed.Remove((owner, id)); }
    public void Clear() { lock (_lock) { _all.Clear(); _failed.Clear(); } }
}

/// <summary>One item or world with the files it uses.</summary>
internal sealed record Stored(string Owner, string Id, string Name, string Type, string? Path, List<(string Hash, long Bytes)> Files);
/// <summary>"Frees" = the files nothing else uses, so what deleting just this one gives back.</summary>
internal sealed record Uses(Stored What, long Total, long Frees);

/// <summary>While the game is closing: whether to keep it open a moment longer, and whether to warn that not everything can be saved now.</summary>
internal sealed class ExitWatch
{
    public const double Stall = 8, Read = 10, Most = 60, Good = 30;    // seconds without any progress before it warns; seconds a warning can be read at least; seconds after the first warning when it stops waiting; seconds without a warning after which all is well again

    private (int uploads, float progress, long step) _sign;
    private DateTime? _since, _warned;
    private DateTime? _first, _last;    // warning, since the connection was last good
    public bool Warn { get; private set; }

    /// <param name="ready">The game has saved everything on this PC and is only waiting for uploads.</param>
    /// <param name="busy">Changes of ours are being saved, and there is a point in waiting for them.</param>
    /// <param name="left">Something is not in the cloud yet.</param>
    /// <param name="sign">Anything in here that changes is progress.</param>
    /// <returns>True to keep the game open.</returns>
    public bool Step(DateTime now, bool ready, bool busy, bool offline, bool left, (int uploads, float progress, long step) sign)
    {
        if (!ready) { _since = _warned = null; return Warn = false; }
        if (_since == null || sign != _sign) (_sign, _since) = (sign, now);
        bool closing = !busy && sign.uploads == 0;    // the game would close this moment
        bool bad = left && (offline || closing || (now - _since.Value).TotalSeconds > Stall);
        if (bad) _warned ??= now;
        else if (!left || _warned != null && (now - _warned.Value).TotalSeconds > Read) _warned = null;    // it goes on after all; but no flickering
        Warn = _warned != null;
        if (Warn) (_first, _last) = (_first ?? now, now);
        else if (_last != null && (now - _last.Value).TotalSeconds > Good) _first = _last = null;
        return busy && (_first == null || (now - _first.Value).TotalSeconds < Most) || Warn && (now - _warned!.Value).TotalSeconds < Read;
    }
}

/// <summary>Texts and sums for the Sync tab and the exit screen; needs no running game.</summary>
internal static class SyncLogic
{
    public const string Cancelled = "Record upload task cancelled", Conflict = "Conflict";

    /// <summary>Trying again does not help if the cloud has a newer copy.</summary>
    public static bool CanRetry(string raw) => raw != Conflict;

    /// <summary>Failures that are about the connection or a cloud that is busy, not about the item: the same upload may well work a moment later.</summary>
    public static bool Passing(string? raw) => raw != null && (raw.StartsWith("Exception during sync") || Regex.IsMatch(raw, @"(^|[:\s])(0|RequestTimeout|TooManyRequests|InternalServerError|BadGateway|ServiceUnavailable|GatewayTimeout|522)(\s|$)"));

    /// <summary>The game's reason for a failed upload in plain words.</summary>
    /// <param name="solved">The same thing was uploaded well afterwards.</param>
    public static string Reason(string? raw, bool solved = false)
    {
        raw = Regex.Replace(raw ?? "", @"\s+", " ").Trim();
        string text =
            raw.Length == 0 ? "No reason given" :
            raw == Conflict ? "It was also changed somewhere else, so the cloud has another copy" + (solved ? "" : ". Trying again will not fix this") :
            raw.StartsWith("Could not locate main asset") ? "A file it needs is missing on this PC" :
            raw.StartsWith("Exception loading the object graph") ? "Its file on this PC could not be read" :
            Regex.Match(raw, "^Couldn't upload asset [^:]*: (.*)$") is { Success: true } file ? "A file could not be uploaded: " + file.Groups[1].Value.Trim(' ', '-') :
            Regex.Match(raw, "^UpsertResult State: (.*?) ?Content: ?(.*)$") is { Success: true } no ? "The cloud refused it: " + (no.Groups[1].Value + " " + no.Groups[2].Value).Trim() :
            Regex.Match(raw, "Fail Reason: (.+)$") is { Success: true } check ? "The cloud refused it: " + check.Groups[1].Value : raw;
        return Logic.Plain((solved ? "Solved since: " : "") + Logic.Cut(text, 200));
    }

    public static string Kind(string? type) => type switch { "object" => "Item", "world" => "World", "directory" => "Folder", "link" => "Link to a folder", "texture" => "Picture", "audio" => "Sound", "inventoryorder" => "Your own order", null or "" => "", _ => char.ToUpperInvariant(type[0]) + type[1..] };

    public static string Bytes(long b) => b <= 0 ? "0 B" : b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB" : Logic.Size(b);

    /// <summary>Joins the parts that are there.</summary>
    public static string Line(params string?[] parts) => string.Join("  ·  ", parts.Where(p => !string.IsNullOrEmpty(p)));

    public static string Where(string? path) => string.IsNullOrEmpty(path) ? "" : string.Join(" › ", path.Split('\\').Select(Logic.Plain));

    /// <summary>How far an upload is: "43%  ·  3.1 MB of 7.2 MB  ·  2 of 5 files".</summary>
    public static string Progress(float part, long done, long bytes, long filesDone, long files) =>
        Line((Math.Clamp(part, 0, 1) * 100).ToString("0") + "%", bytes > 0 ? $"{Bytes(done)} of {Bytes(bytes)}" : null, files > 0 ? $"{filesDone:N0} of {Logic.Count((int)Math.Min(files, int.MaxValue), "file")}" : null);

    /// <summary>What everything takes, biggest gain first. A file used twice by the same item counts once; the total counts every file once.</summary>
    public static (List<Uses> all, long total) Sum(IEnumerable<Stored> things)
    {
        var list = things.Select(t => (t, files: t.Files.DistinctBy(f => f.Hash).ToList())).ToList();
        var used = new Dictionary<string, (int times, long bytes)>();
        foreach (var (_, files) in list) foreach (var (hash, bytes) in files) used[hash] = (used.GetValueOrDefault(hash).times + 1, bytes);
        return (list.Select(x => new Uses(x.t, x.files.Sum(f => f.Bytes), x.files.Where(f => used[f.Hash].times == 1).Sum(f => f.Bytes))).OrderByDescending(u => u.Frees).ThenByDescending(u => u.Total).ToList(), used.Values.Sum(u => u.bytes));
    }

    /// <summary>A name for the exit screen, which understands formatting: tags in the name are shown as they are typed, not obeyed.</summary>
    public static string Guard(string s) => s.Replace("<", "<noparse><</noparse>");

    /// <summary>What the exit screen shows below the game's own line. "Most" = how many waiting items to list.</summary>
    public static string ExitText(List<(Rec what, string progress, string? stage)> running, List<Rec> waiting, int most, bool exit, int changes = 0)
    {
        var sb = new StringBuilder();
        // The game counts a line break into the height of the line it ends, so the breaks are small ones of their own; a gap is one more of them
        void Row(int size, string text) => sb.Append("<size=10%><br></size><size=").Append(size).Append("%>").Append(text).Append("</size>");
        void Gap() => sb.Append("<size=10%><br></size><size=24%><br></size>");
        foreach (var (what, progress, stage) in running)
        {
            Gap();
            Row(50, Describe(what));
            Row(40, progress + (string.IsNullOrEmpty(stage) ? "" : "  ·  " + Guard(Logic.Cut(stage, 60))));
        }
        if (waiting.Count > 0 && most > 0)
        {
            Gap();
            Row(40, "<alpha=#AA>Waiting:<alpha=#FF>");
            foreach (var w in waiting.Take(most)) Row(40, Describe(w));
            if (waiting.Count > most) Row(40, $"<alpha=#AA>and {waiting.Count - most:N0} more<alpha=#FF>");
        }
        if (changes > 0) { Gap(); Row(40, "Saving " + Logic.Count(changes, "change") + " to your inventory"); }
        Gap();
        Row(32, "<alpha=#88>Press Escape 10 times to " + (exit ? "quit" : "log out") + " now<alpha=#FF>");
        return sb.ToString();
    }

    /// <summary>Under the game's own line when there is no connection, or a bad one.</summary>
    public static string ExitWarning(bool exit)
    {
        string Row(string text) => "<size=10%><br></size><size=72%><color=#ffb347>" + text + "</color></size>";
        return "<size=10%><br></size><size=24%><br></size>" + Row("No connection to the cloud, or a bad one. " + (exit ? "Resonite will close anyway." : "You will be logged out anyway.")) +
            Row("Your changes are kept on this PC. " + (exit ? "Start Resonite" : "Log in") + " once while you are online,") + Row("so that they are saved to the cloud.");
    }

    private static string Describe(Rec r) => Guard(Logic.Cut(Logic.Plain(Name(r)), 60)) + (Mine(r) ? "" : "<alpha=#AA>  ·  " + Guard(Kind(r.RecordType) + (string.IsNullOrEmpty(r.Path) ? "" : " in " + Logic.Cut(Where(r.Path), 70))) + "<alpha=#FF>");

    /// <summary>The record in which the game keeps the user's settings. It goes along at every exit and is called "U-… Settings", which says little.</summary>
    private static bool Mine(Rec r) => r.RecordId == "R-SettingsData";

    public static string Name(Rec r) => Mine(r) ? "Your Resonite settings" : r.Name ?? "";
    public static string Type(Rec r) => Mine(r) ? "" : r.RecordType ?? "";
}
