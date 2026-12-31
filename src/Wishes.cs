// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using System.Text.Json;

namespace InventoryPlus;

/// <summary>Where something may be, and what it may be called there.</summary>
internal sealed record Spot(string Path, string Name);

/// <summary>An item (or link) you moved, renamed or deleted while the cloud does not have that yet: what it is to be, and every place it may still be found in.</summary>
internal sealed record Wish(string Owner, string Id, string Path, string Name, List<Spot> Maybe, bool Gone = false);

internal enum Left { Done, ToDo, Elsewhere }

/// <summary>
/// What you did on the page and the cloud does not have yet. It is on disk before the page shows it, so a crash, a killed game or a lost connection
/// cannot make the page have lied: whatever is left is done at the next start. Needs no running game.
/// </summary>
internal sealed class WishList
{
    private readonly List<Wish> _all;
    private readonly Dictionary<(string, string), int> _open = new();    // how many changes of each are being worked on; not on disk

    public WishList(List<Wish>? all = null) => _all = all ?? new();

    public IReadOnlyList<Wish> All => _all;

    /// <summary>One more change. Several of the same thing become one wish: only where it ends up counts.</summary>
    public void Add(string owner, string id, Spot from, Spot to, bool gone = false)
    {
        var maybe = _all.Find(w => w.Owner == owner && w.Id == id)?.Maybe.ToList() ?? new();
        if (!maybe.Contains(from)) maybe.Add(from);
        _all.RemoveAll(w => w.Owner == owner && w.Id == id);
        _all.Add(new Wish(owner, id, to.Path, to.Name, maybe, gone));
        _open[(owner, id)] = _open.GetValueOrDefault((owner, id)) + 1;
    }

    /// <summary>One change has ended, well or not. True if there is nothing left to do for this thing, so that it is off the list.</summary>
    public bool Settle(string owner, string id)
    {
        int left = _open.GetValueOrDefault((owner, id)) - 1;
        if (left > 0) { _open[(owner, id)] = left; return false; }
        _open.Remove((owner, id));
        return _all.RemoveAll(w => w.Owner == owner && w.Id == id) > 0;
    }

    public bool Drop(Wish w) => _all.RemoveAll(o => o.Owner == w.Owner && o.Id == w.Id) > 0;

    /// <summary>Nobody works on them any more (signed out): they wait for the next time.</summary>
    public void Abandon() => _open.Clear();

    /// <summary>Those nobody works on.</summary>
    public List<Wish> Idle(string owner) => _all.Where(w => w.Owner == owner && !_open.ContainsKey((w.Owner, w.Id))).ToList();

    /// <summary>What is left to do for a wish, going by where the thing is now. If it is in a place we never knew of, somebody moved it since: then it is left alone.</summary>
    public static Left Judge(Wish w, Spot now) => !w.Gone && now == new Spot(w.Path, w.Name) ? Left.Done : w.Maybe.Contains(now) ? Left.ToDo : Left.Elsewhere;

    public string Write(JsonSerializerOptions? how = null) => JsonSerializer.Serialize(_all, how);

    /// <summary>Null if this cannot be read.</summary>
    public static WishList? Read(string json)
    {
        try { return new(JsonSerializer.Deserialize<List<Wish>>(json)?.Where(w => w is { Owner: not null, Id: not null, Path: not null, Name: not null, Maybe: not null }).ToList()); }
        catch (JsonException) { return null; }
    }
}
