// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Rec = FrooxEngine.Store.Record;

namespace InventoryPlus;

public enum Sort { OldestFirst, NewestFirst, Name, Size, Type, BestMatch, Mine }
public enum FolderOrder { AtoZ, ZtoA, NewestFirst, OldestFirst, Mine }
public enum SharedPlace { Bottom, Top, Mixed }
internal enum Tab { All, Avatars, Worlds, Tools, Media, Other }

/// <summary>One saved item, with what the screen needs worked out once. The object stays the same when the item is moved, renamed or read again.</summary>
internal sealed class Item
{
    public Rec Record { get; private set; }
    public Folder In;
    public string Plain = "", Label = "", Kind = "";
    public Tab Tab;
    public long? Size;                         // folder lists come without it; null until asked for
    public DateTime Saved;
    public Uri? Picture;
    private string? _name, _asset;

    public string Id => Record.RecordId;

    public Item(Rec r, Folder f) { In = f; Record = r; Take(r); }

    /// <summary>Takes over a newer copy of the same record, or a new name on the same one.</summary>
    public void Take(Rec r)
    {
        Record = r;
        if (_asset != (r.AssetURI ?? "")) Size = r.AssetManifest?.Sum(a => a.Bytes);
        _name = r.Name;
        _asset = r.AssetURI ?? "";
        Plain = Logic.Plain(r.Name);
        Label = Logic.Label(r.Name);
        (Kind, Tab) = Logic.Classify(r.Tags, Plain);
        Saved = r.CreationTime ?? r.LastModificationTime;
        Uri.TryCreate(r.ThumbnailURI, UriKind.Absolute, out Picture);
    }

    public bool Differs(Rec r) => !ReferenceEquals(r, Record) || _name != r.Name;
}

/// <summary>One saved change of one item: where it was and is to be, and its name before and after.</summary>
internal sealed record Edit(string Owner, string Id, string From, string To, string OldName, string NewName)
{
    public Edit Back() => new(Owner, Id, To, From, NewName, OldName);
}

/// <summary>What the game (or this PC's stored copy) says is in a folder.</summary>
internal readonly record struct Sub(string Name, bool Link, Rec? Entry, FrooxEngine.RecordDirectory? Dir);

/// <summary>A folder as the screen sees it. The object stays the same while its contents are refreshed, so open and selected folders keep working.</summary>
internal sealed class Folder
{
    public string Name = "", Plain = "", Label = "";
    public string? Owner;
    public Folder? Parent;
    public bool Link, Shared, Open, Loaded, Stale, Gone;
    public bool Moving;                        // being moved in the cloud right now: locked until that is done
    public string? Path;                       // where its contents say they are; unknown for a link until it is loaded
    public FrooxEngine.RecordDirectory? Dir;
    public (int, int) Seen;
    public List<Folder> Subs = new();
    public List<Item> Items = new();
    public float Scroll;
    public DateTime Made;

    /// <summary>
    /// The game's folder object that took the place of an older one. Saving an item takes a while, and at the end the game puts it into the object it started with:
    /// if that folder was moved or deleted meanwhile, the item would end up at a path where there is no folder, and nobody would ever see it again.
    /// </summary>
    public static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrooxEngine.RecordDirectory, FrooxEngine.RecordDirectory> Now = new();

    /// <summary>What this folder is called in a saved order.</summary>
    public string Key => (Link ? "link:" : "") + Name;
    public string OrderKey => Owner + "/" + Path;

    /// <summary>True for a link to a folder and everything seen through one.</summary>
    public bool InLink { get { for (var f = this; f != null; f = f.Parent) if (f.Link) return true; return false; } }
    public bool InMove { get { for (var f = this; f != null; f = f.Parent) if (f.Moving) return true; return false; } }
    /// <summary>May things in here be moved, renamed or deleted? Never through a link: the same folder then shows up twice.</summary>
    public bool CanChange => Loaded && !Stale && !Gone && !InLink && !InMove && (Dir?.CanWrite ?? true);

    public Folder Root { get { var f = this; while (f.Parent != null) f = f.Parent; return f; } }
    public int Depth { get { int n = 0; for (var f = Parent; f != null; f = f.Parent) n++; return n; } }

    public void Rename(string name) { Name = name; Plain = Logic.Plain(name); Label = Logic.Label(name); }

    public IEnumerable<Folder> Chain()
    {
        var list = new List<Folder>();
        for (Folder? f = this; f != null; f = f.Parent) list.Add(f);
        list.Reverse();
        return list;
    }

    public string Where => string.Join(" › ", Chain().Select(f => f.Plain));

    /// <summary>This folder and every folder below it.</summary>
    public IEnumerable<Folder> All()
    {
        var todo = new Stack<Folder>();
        todo.Push(this);
        while (todo.Count > 0)
        {
            var f = todo.Pop();
            yield return f;
            foreach (var s in f.Subs) todo.Push(s);
        }
    }

    public void Fill(IEnumerable<Sub> subs, IEnumerable<Rec> items)
    {
        var old = Subs;
        var now = new List<Folder>();
        foreach (var s in subs)
        {
            var f = old.Find(o => o.Name == s.Name && o.Link == s.Link && !now.Contains(o)) ?? new Folder { Parent = this, Link = s.Link };
            f.Rename(s.Name);
            f.Shared = s.Entry?.IsPublic == true;
            f.Made = s.Entry?.CreationTime ?? s.Entry?.LastModificationTime ?? default;
            f.Owner = s.Dir?.OwnerId ?? (s.Link ? null : s.Entry?.OwnerId ?? Owner);
            f.Path = s.Link ? null : Path + "\\" + s.Name;
            if (s.Dir != null && f.Dir != s.Dir) { if (f.Dir != null) Now.AddOrUpdate(f.Dir, s.Dir); f.Dir = s.Dir; f.Loaded = false; }
            now.Add(f);
        }
        foreach (var f in old) if (!now.Contains(f)) foreach (var g in f.All()) g.Gone = true;
        now.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Plain, b.Plain));
        Subs = now;
        var had = new Dictionary<string, Item>();
        foreach (var i in Items) had[i.Id] = i;
        Items = items.Select(r =>
        {
            if (!had.Remove(r.RecordId, out var i)) return new Item(r, this);
            if (i.Differs(r)) i.Take(r);
            return i;
        }).ToList();
    }
}

/// <summary>Everything that needs no running game, so the test program can check it.</summary>
internal static class Logic
{
    private static readonly Regex Tags = new(@"</?[a-zA-Z][^<>]*>|<#[0-9a-fA-F]+>", RegexOptions.Compiled);
    private static readonly Regex Keep = new(@"^</?(color|b|i)\b[^<>]*>$|^<#[0-9a-fA-F]+>$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;

    public static bool IsFolder(Rec r) => r.RecordType is "directory" or "link";

    /// <summary>Folders in the chosen order. In your own order, folders it does not know yet come last, by name.</summary>
    public static List<Folder> Arrange(IEnumerable<Folder> folders, FolderOrder order, SharedPlace shared, List<string>? mine)
    {
        var name = StringComparer.CurrentCultureIgnoreCase;
        int Place(Folder f) { int at = mine?.IndexOf(f.Key) ?? -1; return at < 0 ? int.MaxValue : at; }
        int Group(Folder f) => shared == SharedPlace.Mixed ? 0 : f.Link == (shared == SharedPlace.Bottom) ? 1 : 0;
        var g = folders.OrderBy(Group);
        return (order switch
        {
            FolderOrder.ZtoA => g.ThenByDescending(f => f.Plain, name),
            FolderOrder.NewestFirst => g.ThenByDescending(f => f.Made).ThenBy(f => f.Plain, name),
            FolderOrder.OldestFirst => g.ThenBy(f => f.Made).ThenBy(f => f.Plain, name),
            FolderOrder.Mine => g.ThenBy(Place).ThenBy(f => f.Plain, name),
            _ => g.ThenBy(f => f.Plain, name),
        }).ToList();
    }

    /// <summary>Where a dragged folder lands: before folder number "to" of its neighbours as shown. Kept inside its own group when shared folders are apart.</summary>
    public static int Landing(List<Folder> shown, Folder dragged, int to, SharedPlace shared)
    {
        if (shared == SharedPlace.Mixed) return Math.Clamp(to, 0, shown.Count);
        int first = shown.FindIndex(f => f.Link == dragged.Link), last = shown.FindLastIndex(f => f.Link == dragged.Link);
        return Math.Clamp(to, first, last + 1);
    }

    /// <summary>The new order after dropping, as names to save.</summary>
    public static List<string> Moved(List<Folder> shown, Folder dragged, int to)
    {
        int from = shown.IndexOf(dragged);
        var now = shown.ToList();
        now.RemoveAt(from);
        now.Insert(to > from ? to - 1 : to, dragged);
        return now.Select(f => f.Key).ToList();
    }

    // ---- items: moving and your own order ----

    /// <summary>Why these items cannot go into this folder, or null if they can.</summary>
    public static string? WhyNot(IReadOnlyCollection<Item> items, Folder to)
    {
        if (to.Gone) return "That folder is not there any more";
        if (to.InLink) return "That is a link to a shared folder. Use the folder itself";
        if (items.Any(i => i.In.InLink)) return "This is a shared folder seen through a link, so its items stay there";
        if (to.InMove) return "That folder is still being moved. One moment";
        if (items.Any(i => i.In.InMove)) return "The folder these are in is still being moved. One moment";
        if (items.Any(i => i.Record.OwnerId != to.Owner)) return "Items cannot move between your inventory and a group's";
        if (!to.CanChange) return !to.Loaded || to.Stale ? "That folder could not be read, so nothing can go in" : "You may not change that folder";
        if (items.Any(i => !i.In.CanChange)) return "You may not take items out of this folder";
        return null;
    }

    // ---- folders: moving and renaming ----

    public static bool Inside(string? path, string top) => path == top || path?.StartsWith(top + "\\", StringComparison.Ordinal) == true;
    public static string Swap(string path, string from, string to) => to + path[from.Length..];
    public static (string up, string name) Split(string path) { int at = path.LastIndexOf('\\'); return at < 0 ? ("", path) : (path[..at], path[(at + 1)..]); }

    /// <summary>Why this folder cannot go into that one under this name, or null if it can. The same folder as now is fine: that is a rename.</summary>
    public static string? WhyNot(Folder f, Folder to, string name)
    {
        if (f.Gone || to.Gone) return "That folder is not there any more";
        if (f.Parent == null) return "This is the top folder, it stays where it is";
        if (f.Parent.InLink) return "This is inside a shared folder seen through a link, so it stays there";
        if (to.InLink) return to == f ? "A folder cannot go into itself" : "That is a link to a shared folder. Use the folder itself";
        if (f.InMove || f.All().Any(g => g.Moving)) return "This folder is still being moved. One moment";
        if (to.InMove) return "That folder is still being moved. One moment";
        if (f.Root != to.Root) return "Folders cannot move between your inventory and a group's";
        for (var g = to; g != null; g = g.Parent) if (g == f) return "A folder cannot go into itself";
        if (!to.CanChange) return !to.Loaded || to.Stale ? "That folder could not be read, so nothing can go in" : "You may not change that folder";
        if (!f.Parent.CanChange) return "You may not take folders out of this folder";
        if (!f.Link && f.All().Any(g => !g.InLink && !g.CanChange)) return "Some folders inside could not be read, so nothing was moved";
        return to.Subs.Any(s => s != f && s.Name == name) ? "There is already a folder with that name there" : null;
    }


    /// <summary>A renamed folder keeps its place. The old name stays in the list, unused, so that undoing finds its place again.</summary>
    public static List<string> Renamed(List<string> order, string old, string now)
    {
        var list = order.Where(k => k != now).ToList();
        int at = list.IndexOf(old);
        if (at >= 0) list.Insert(at, now);
        return list;
    }

    /// <summary>The game saves photos into a folder by its name. What that setting must become after a move; null if it has nothing to do with it. "Sure" is false if the name has a date or the like in it.</summary>
    public static (string? setting, bool sure)? PhotoPath(string? setting, string from, string to)
    {
        if (string.IsNullOrWhiteSpace(setting)) return null;
        string[] have = setting.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries), old = from.Split('\\').Skip(1).ToArray();
        if (old.Length == 0 || have.Length < old.Length) return null;
        bool sure = true;
        for (int i = 0; i < old.Length; i++)
        {
            if (have[i] == old[i]) continue;
            if (!have[i].Contains('%') || !Regex.IsMatch(old[i], "^" + Regex.Replace(Regex.Escape(have[i]), "%[^%]*%", ".*") + "$")) return null;
            sure = false;
        }
        return sure ? (string.Join("\\", to.Split('\\').Skip(1).Concat(have.Skip(old.Length))), true) : (null, false);
    }

    /// <summary>The order after putting "moving" in front of "before" (null = at the end). All by record ID.</summary>
    public static List<string> PlaceIn(IEnumerable<string> shown, IReadOnlyCollection<string> moving, string? before)
    {
        var set = moving.ToHashSet();
        var now = shown.Where(i => !set.Contains(i)).ToList();
        int at = before == null ? -1 : now.IndexOf(before);
        now.InsertRange(at < 0 ? now.Count : at, moving);
        return now;
    }

    /// <summary>The first item from place "at" on that is not being moved itself; null = the end.</summary>
    public static string? Anchor(IReadOnlyList<Item> shown, int at, ICollection<Item> moving)
    {
        for (int i = Math.Max(0, at); i < shown.Count; i++) if (!moving.Contains(shown[i])) return shown[i].Id;
        return null;
    }

    /// <summary>What is wrong with a name for a new folder, or null. The same rules as the game's own window.</summary>
    public static string? BadFolderName(string? name, IEnumerable<string> there)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Type a name first";
        if (name.Length > 256) return "That name is too long";
        if (name.Any(c => c is '/' or '\\' || System.IO.Path.GetInvalidFileNameChars().Contains(c) || System.IO.Path.GetInvalidPathChars().Contains(c))) return "A folder name cannot have any of these: \\ / : * ? \" < > |";
        return there.Contains(name) ? "There is already a folder with that name here" : null;
    }

    public static string? BadItemName(string? name) => string.IsNullOrWhiteSpace(name) ? "Type a name first" : name.Length > 256 ? "That name is too long" : null;

    public static string Names(IReadOnlyCollection<Item> items) => items.Count == 1 ? items.First().Plain is var n ? Cut(n, 40) : "" : Count(items.Count, "item");

    /// <summary>The way version 0.4 and earlier kept the orders.</summary>
    public static Dictionary<string, List<string>> ReadOrders(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? new() : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json) ?? new(); }
        catch (System.Text.Json.JsonException) { return new(); }
    }


    public static string OrderName(FolderOrder o) => o switch { FolderOrder.ZtoA => "Z to A", FolderOrder.NewestFirst => "Newest first", FolderOrder.OldestFirst => "Oldest first", FolderOrder.Mine => "My order", _ => "A to Z" };
    public static string PlaceName(SharedPlace p) => p switch { SharedPlace.Top => "At the top", SharedPlace.Mixed => "Mixed in", _ => "At the bottom" };

    private static string OneLine(string s) => Regex.Replace(s, @"\s+", " ").Trim();

    /// <summary>A name without formatting tags.</summary>
    public static string Plain(string? name)
    {
        string s = OneLine(Tags.Replace(name ?? "", ""));
        return s.Length > 0 ? s.Replace('<', '‹').Replace('>', '›') : string.IsNullOrWhiteSpace(name) ? "(no name)" : OneLine(name).Replace('<', '‹').Replace('>', '›');
    }

    /// <summary>A name keeping only colour, bold and italic, so sizes and line breaks in it cannot spoil the page. Long names are cut.</summary>
    public static string Label(string? name, int max = 60)
    {
        string plain = Plain(name);
        if (string.IsNullOrWhiteSpace(name) || plain.Length > max || !name.Contains('<')) return Cut(plain, max);
        string s = OneLine(Tags.Replace(name, m => Keep.IsMatch(m.Value) ? m.Value : ""));
        return Tags.Replace(s, "").Trim().Length == 0 ? plain : s;
    }

    /// <summary>Breaks a name into short lines at spaces, else after _ - . or anywhere; what does not fit ends in "…". The game itself shrinks a long word until it cannot be read.</summary>
    public static string Wrap(string s, int width, int lines)
    {
        var done = new List<string>();
        s = s.Trim();
        while (s.Length > width && done.Count < lines - 1)
        {
            int at = s.LastIndexOf(' ', width);
            if (at <= 0) { at = s.LastIndexOfAny(new[] { '_', '-', '.' }, width - 1) + 1; if (at < width / 2) at = width; }
            if (char.IsHighSurrogate(s[at - 1])) at = at > 1 ? at - 1 : at + 1;
            done.Add(s[..at].TrimEnd());
            s = s[at..].TrimStart();
        }
        done.Add(Cut(s, width));
        return string.Join("\n", done);
    }

    public static string Cut(string s, int max)
    {
        if (s.Length <= max) return s;
        int n = max - 1;
        if (char.IsHighSurrogate(s[n - 1])) n--;
        return s[..n].TrimEnd() + "…";
    }

    // First match wins: an avatar with a camera in it is an avatar. Sounds and videos come last because gadgets that contain one carry the same tag.
    private static readonly (string tag, string kind, Tab tab)[] Kinds =
    {
        ("common_avatar", "Avatar", Tab.Avatars), ("world_orb", "World", Tab.Worlds), ("facet", "Dash facet", Tab.Tools), ("virtual_keyboard", "Keyboard", Tab.Tools),
        ("interactive_camera", "Camera", Tab.Tools), ("360_photo", "360° photo", Tab.Media), ("stereo_photo", "3D photo", Tab.Media), ("vr_photo", "Photo", Tab.Media),
        ("camera_photo", "Photo", Tab.Media), ("vr_video", "Video", Tab.Media), ("camera_video", "Video", Tab.Media), ("video_player", "Video player", Tab.Media),
        ("audio_player", "Audio player", Tab.Media), ("video_stream", "Video stream", Tab.Media), ("audio_stream_interface", "Audio stream", Tab.Media),
        ("text_display", "Text", Tab.Media), ("document_display", "Document", Tab.Media), ("url_display", "Web link", Tab.Media), ("raw_file", "File", Tab.Other),
        ("nameplate_template", "Name plate", Tab.Other), ("color_dialog", "Colour picker", Tab.Other), ("progress_bar", "Progress bar", Tab.Other),
        ("world_loading_progress", "Loading display", Tab.Other), ("profile_icon", "Profile icon", Tab.Other), ("common_tool", "Tool", Tab.Tools),
        ("video_clip", "Video", Tab.Media), ("audio_clip", "Sound", Tab.Media),
    };

    private static readonly string[] MediaFiles = { ".ogg", ".wav", ".mp3", ".flac", ".mp4", ".webm", ".mkv", ".mov", ".avi" };

    /// <summary>Any gadget that makes a noise is tagged as a sound too. A real one is a sound file, or looks like the game's own player from the inside (part names end up in the tags).</summary>
    private static bool IsClip(ICollection<string> tags, string plain)
    {
        if (MediaFiles.Any(e => plain.EndsWith(e, StringComparison.OrdinalIgnoreCase))) return true;
        if (tags.Contains("rootnode") || tags.Contains("logix") || tags.Contains("vmdl") || tags.Count(t => t.StartsWith("clip_asset:") || t.StartsWith("video_asset:")) > 1) return false;
        return new[] { "visual", "menu", "items", "length" }.All(tags.Contains) || new[] { "canvas", "horizontal", "layout", "overlapping" }.All(tags.Contains);
    }

    public static (string kind, Tab tab) Classify(ICollection<string>? tags, string plain = "")
    {
        if (tags != null) foreach (var k in Kinds) if (tags.Contains(k.tag) && (k.tag is not ("audio_clip" or "video_clip") || IsClip(tags, plain))) return (k.kind, k.tab);
        return ("Object", Tab.Other);
    }

    public static string[] Terms(string? query) => (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>How well a name fits: 0 the same, 1 starts with it, 2 a word starts with it, 3 contains it, -1 no match. Every word typed must be there.</summary>
    public static int Match(string plain, string[] terms)
    {
        if (terms.Length == 0) return 0;
        int worst = 0;
        foreach (string t in terms)
        {
            int at = Compare.IndexOf(plain, t, Loose);
            if (at < 0) return -1;
            int here = 3;
            for (; at >= 0; at = at + 1 < plain.Length ? Next(plain, t, at + 1) : -1)
            {
                if (at == 0) { here = 1; break; }
                if (!char.IsLetterOrDigit(plain[at - 1])) { here = 2; break; }
            }
            worst = Math.Max(worst, here);
        }
        return Compare.Compare(plain, string.Join(' ', terms), Loose) == 0 ? 0 : worst;
    }

    private static int Next(string s, string t, int from) => Compare.IndexOf(s, t, from, Loose);

    /// <summary>The name with every typed word marked.</summary>
    public static string Highlight(string plain, string[] terms, int max = 60, string open = "<mark=#6a6a22>", string close = "</mark>")
    {
        plain = Cut(plain, max);
        var on = new bool[plain.Length];
        foreach (string t in terms)
            for (int from = 0; from < plain.Length;)
            {
                int at = Compare.IndexOf(plain.AsSpan(from), t, Loose, out int len);
                if (at < 0 || len <= 0) break;
                for (int i = 0; i < len; i++) on[from + at + i] = true;
                from += at + len;
            }
        var sb = new StringBuilder();
        for (int i = 0; i < plain.Length; i++)
        {
            if (on[i] && (i == 0 || !on[i - 1])) sb.Append(open);
            sb.Append(plain[i]);
            if (on[i] && (i == plain.Length - 1 || !on[i + 1])) sb.Append(close);
        }
        return sb.ToString();
    }

    public static List<Item> Order(IEnumerable<Item> items, Sort sort, string[] terms, List<string>? mine = null)
    {
        // In your own order, items it does not know yet come last, oldest first
        var place = new Dictionary<string, int>();
        if (sort == Sort.Mine && mine != null) for (int n = 0; n < mine.Count; n++) place.TryAdd(mine[n], n);
        var name = StringComparer.CurrentCultureIgnoreCase;
        return (sort switch
        {
            Sort.NewestFirst => items.OrderByDescending(i => i.Saved),
            Sort.Name => items.OrderBy(i => i.Plain, name),
            Sort.Size => items.OrderByDescending(i => i.Size ?? 0),
            Sort.Type => items.OrderBy(i => i.Kind, name).ThenBy(i => i.Plain, name),
            Sort.Mine => items.OrderBy(i => place.GetValueOrDefault(i.Id, int.MaxValue)).ThenBy(i => i.Saved),
            Sort.BestMatch => items.OrderBy(i => Match(i.Plain, terms)).ThenBy(i => i.Plain, name),
            _ => items.OrderBy(i => i.Saved),
        }).ToList();
    }

    public static string SortName(Sort s) => s switch { Sort.OldestFirst => "Oldest first", Sort.NewestFirst => "Newest first", Sort.BestMatch => "Best match", Sort.Mine => "My order", _ => s.ToString() };

    public static string Size(long? size) => size is not { } bytes || bytes <= 0 ? "" : bytes < 1024 ? bytes + " B" : bytes < 1 << 20 ? Num(bytes / 1024.0) + " KB" : bytes < 1 << 30 ? Num(bytes / 1048576.0) + " MB" : Num(bytes / 1073741824.0) + " GB";
    private static string Num(double d) => d.ToString(d < 9.95 ? "0.#" : "0", CultureInfo.InvariantCulture);

    public static string Date(DateTime t) => t.Year < 2000 ? "" : (t.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : t).ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    public static string Count(int n, string one) => $"{n:N0} {one}{(n == 1 ? "" : "s")}";
}

/// <summary>Where things go inside the scrolling pane: folders on top, then either tiles or a heading with rows. Top left is 0,0 and y goes down.</summary>
internal sealed class Plan
{
    /// <summary>Measurements for the five sizes, small to large.</summary>
    internal readonly record struct Look(float FolderPitch, float FolderH, float FolderGap, float FolderFont, float TilePitch, float Gap, float TileFont, float Pad, float RowH, float RowFont, float HeadH);
    private static readonly Look[] Looks =
    {
        new(160, 32, 5, 14, 92, 7, 13, 4, 31, 14.5f, 30),
        new(186, 37, 6, 16, 112, 8, 14.5f, 5, 37, 16, 34),
        new(215, 43, 7, 18, 138, 10, 16, 6, 44, 18, 38),
        new(250, 49, 8, 20, 172, 12, 18, 7, 52, 20, 42),
        new(300, 56, 10, 22, 215, 14, 20, 8, 62, 22, 46),
    };
    public const int Sizes = 5;
    public const float RowGap = 4;
    public readonly Look L;
    public readonly int Size, Folders, Items, FolderCols, Cols;
    public readonly float Width, FolderW, TileW, PicH, NameH, TileH, ItemsTop, Height;
    public readonly bool List;

    public Plan(float width, int folders, int items, bool list, int size)
    {
        Size = Math.Clamp(size, 1, Sizes);
        L = Looks[Size - 1];
        Width = width; Folders = folders; Items = items; List = list;
        FolderCols = Math.Max(1, (int)MathF.Round((width + FolderGap) / L.FolderPitch));
        FolderW = (width - (FolderCols - 1) * FolderGap) / FolderCols;
        Cols = list ? 1 : Math.Max(1, (int)MathF.Round((width + L.Gap) / L.TilePitch));
        TileW = list ? width : (width - (Cols - 1) * L.Gap) / Cols;
        PicH = (TileW - L.Pad * 2) / 1.18f;
        NameH = L.TileFont * 2.6f;
        TileH = list ? L.RowH : PicH + NameH + L.Pad * 2 + 3;
        int fr = Rows(folders, FolderCols), ir = Rows(items, Cols);
        ItemsTop = fr == 0 ? 0 : fr * (FolderH + FolderGap) + 2;
        if (list && items > 0) ItemsTop += L.HeadH + RowGap;
        Height = ItemsTop + (ir == 0 ? 0 : ir * (TileH + VGap) - VGap);
    }

    private float FolderH => L.FolderH;
    private float FolderGap => L.FolderGap;
    private float VGap => List ? RowGap : L.Gap;
    private static int Rows(int n, int cols) => (n + cols - 1) / cols;

    public (float x, float y, float w, float h) FolderAt(int i) => (i % FolderCols * (FolderW + FolderGap), i / FolderCols * (FolderH + FolderGap), FolderW, FolderH);
    public (float x, float y, float w, float h) ItemAt(int i) => (i % Cols * (TileW + L.Gap), ItemsTop + i / Cols * (TileH + VGap), TileW, TileH);

    /// <summary>Room for the tick box at the start of a row.</summary>
    public float TickW => List ? L.RowH * 0.9f : 0;

    public int FolderUnder(float x, float y) => Under(x, y, FoldersIn(y, y + 1), FolderAt);
    public int ItemUnder(float x, float y) => Under(x, y, ItemsIn(y, y + 1), ItemAt);

    private static int Under(float x, float y, (int from, int to) range, Func<int, (float x, float y, float w, float h)> at)
    {
        for (int i = range.from; i < range.to; i++) { var r = at(i); if (x >= r.x && x < r.x + r.w && y >= r.y && y < r.y + r.h) return i; }
        return -1;
    }

    /// <summary>The gap between items nearest to a point: in front of which item, and where to draw the line.</summary>
    public (int at, float x, float y, float w, float h) Gap(float x, float y)
    {
        const float Thick = 5;
        if (Items == 0) return (0, 0, ItemsTop, List ? Width : Thick, List ? Thick : TileH);
        float pitch = TileH + VGap;
        if (List)
        {
            int n = Math.Clamp((int)MathF.Round((y - ItemsTop) / pitch), 0, Items);
            return (n, 0, Math.Max(0, ItemsTop + n * pitch - (VGap + Thick) / 2), Width, Thick);
        }
        int row = Math.Clamp((int)MathF.Floor((y - ItemsTop + VGap / 2) / pitch), 0, Rows(Items, Cols) - 1);
        int col = Math.Clamp((int)MathF.Round(x / (TileW + L.Gap)), 0, Math.Min(Cols, Items - row * Cols));
        return (row * Cols + col, Math.Clamp(col * (TileW + L.Gap) - (L.Gap + Thick) / 2, 0, Width - Thick), ItemsTop + row * pitch, Thick, TileH);
    }

    /// <summary>First and one past the last folder that touch the stretch from top to bottom.</summary>
    public (int from, int to) FoldersIn(float top, float bottom) => Range(top, bottom, 0, FolderH + FolderGap, FolderCols, Folders);
    public (int from, int to) ItemsIn(float top, float bottom) => Range(top, bottom, ItemsTop, TileH + VGap, Cols, Items);

    private static (int, int) Range(float top, float bottom, float start, float pitch, int cols, int n)
    {
        int a = Math.Clamp((int)MathF.Floor((top - start) / pitch) * cols, 0, n), b = Math.Clamp((int)MathF.Ceiling((bottom - start) / pitch) * cols, 0, n);
        return (a, Math.Max(a, b));
    }
}
