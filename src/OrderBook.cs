// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InventoryPlus;

/// <summary>
/// The orders you made yourself, of items and of folders. Every order carries the time it was made, so two copies (this PC and the account, or two PCs)
/// can be put together without either losing anything: per folder the newest one counts. Needs no running game.
/// </summary>
internal sealed class OrderBook
{
    /// <summary>No ids: this order was removed at that time.</summary>
    public sealed record Entry([property: JsonPropertyName("ids"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<string>? Ids, [property: JsonPropertyName("time")] long Time);

    private sealed record Page([property: JsonPropertyName("version")] int Version, [property: JsonPropertyName("items")] SortedDictionary<string, Entry>? Items, [property: JsonPropertyName("folders")] SortedDictionary<string, Entry>? Folders);

    private const int Version = 1;
    private const long KeepRemoved = 180L * 24 * 3600 * 1000;    // how long a removed order is remembered, so another PC cannot bring it back

    private readonly SortedDictionary<string, Entry> _items, _folders;

    public OrderBook() : this(new(StringComparer.Ordinal), new(StringComparer.Ordinal)) { }
    private OrderBook(SortedDictionary<string, Entry> items, SortedDictionary<string, Entry> folders) => (_items, _folders) = (items, folders);

    private SortedDictionary<string, Entry> Part(bool folders) => folders ? _folders : _items;
    public int Count => _items.Values.Concat(_folders.Values).Count(e => e.Ids != null);
    public bool Empty => _items.Count + _folders.Count == 0;

    /// <summary>Folder names are used as they are in the keys: "owner/path".</summary>
    public List<string>? Get(bool folders, string key) => Part(folders).GetValueOrDefault(key)?.Ids?.ToList();

    /// <summary>Always newer than what was there, also if the clock of another PC runs ahead.</summary>
    public void Set(bool folders, string key, List<string>? ids, long now)
    {
        var all = Part(folders);
        var old = all.GetValueOrDefault(key);
        if (ids == null && old?.Ids == null) return;
        all[key] = new Entry(ids?.ToList(), Math.Max(now, (old?.Time ?? 0) + 1));
    }

    /// <summary>A folder has another path now: the orders of it and of everything below go along.</summary>
    public bool Rekey(string owner, string from, string to, long now)
    {
        string top = owner + "/" + from;
        bool any = false;
        foreach (bool folders in new[] { false, true })
            foreach (string key in Part(folders).Where(p => p.Value.Ids != null && Logic.Inside(p.Key, top)).Select(p => p.Key).ToList())
            {
                var ids = Get(folders, key);
                Set(folders, key, null, now);
                Set(folders, Logic.Swap(key, top, owner + "/" + to), ids, now);
                any = true;
            }
        return any;
    }

    /// <summary>A folder was deleted: forgets its orders and those of everything below.</summary>
    public bool Forget(string owner, string path, long now)
    {
        bool any = false;
        foreach (bool folders in new[] { false, true })
            foreach (string key in Part(folders).Where(p => p.Value.Ids != null && Logic.Inside(p.Key, owner + "/" + path)).Select(p => p.Key).ToList()) { Set(folders, key, null, now); any = true; }
        return any;
    }

    /// <summary>Takes over whatever is newer in the other copy. True if anything changed here.</summary>
    public bool Merge(OrderBook other)
    {
        bool changed = false;
        foreach (bool folders in new[] { false, true })
            foreach (var (key, theirs) in other.Part(folders))
            {
                var ours = Part(folders).GetValueOrDefault(key);
                if (ours != null && (ours.Time > theirs.Time || ours.Time == theirs.Time && string.CompareOrdinal(Text(ours), Text(theirs)) >= 0)) continue;    // made at the same moment: every PC picks the same one
                Part(folders)[key] = theirs;
                changed = true;
            }
        return changed;
    }

    private static string Text(Entry e) => e.Ids == null ? "" : string.Join("\n", e.Ids);

    public bool Same(OrderBook other) => new[] { false, true }.All(f => Part(f).Count == other.Part(f).Count && Part(f).All(p => other.Part(f).GetValueOrDefault(p.Key) is { } e && e.Time == p.Value.Time && Text(e) == Text(p.Value)));

    /// <summary>Lets go of orders that were removed long ago.</summary>
    public void Tidy(long now)
    {
        foreach (var part in new[] { _items, _folders })
            foreach (string key in part.Where(p => p.Value.Ids == null && now - p.Value.Time > KeepRemoved).Select(p => p.Key).ToList()) part.Remove(key);
    }

    public string Write() => JsonSerializer.Serialize(new Page(Version, _items, _folders));

    /// <summary>Null if this is not an order book, or one of a later version of the mod: then it must be left alone.</summary>
    public static OrderBook? Read(string? json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json) || JsonSerializer.Deserialize<Page>(json) is not { Version: Version } page) return null;
            SortedDictionary<string, Entry> Sound(SortedDictionary<string, Entry>? part) => new((part ?? new()).Where(p => p.Value != null && p.Value.Ids?.Contains(null!) != true).ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal);
            return new(Sound(page.Items), Sound(page.Folders));
        }
        catch (JsonException) { return null; }
    }

    /// <summary>From the two lists of version 0.4 and earlier, which knew no times.</summary>
    public static OrderBook FromOld(Dictionary<string, List<string>> items, Dictionary<string, List<string>> folders, string user, long time)
    {
        var book = new OrderBook();
        foreach (var (old, isFolders) in new[] { (items, false), (folders, true) })
            foreach (var (key, ids) in old) if (ids != null && (key.StartsWith(user + "/", StringComparison.Ordinal) || key.StartsWith("G-", StringComparison.Ordinal))) book.Set(isFolders, key, ids, time);
        return book;
    }
}
