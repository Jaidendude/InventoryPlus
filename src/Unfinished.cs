// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using System.Text.Json;
using Rec = FrooxEngine.Store.Record;

namespace InventoryPlus;

internal static partial class Store
{
    private static WishList? _wishes;
    private static string WishFile => Path.Combine(Dir, "unfinished changes.json");

    private static WishList Wishes
    {
        get
        {
            if (_wishes != null) return _wishes;
            if (!File.Exists(WishFile)) return _wishes = new();
            _wishes = WishList.Read(File.ReadAllText(WishFile));
            if (_wishes == null) { File.Copy(WishFile, WishFile + ".unreadable", true); InventoryPlus.Note("Could not read the unfinished changes; kept a copy"); }
            return _wishes ??= new();
        }
    }

    /// <summary>A fault here must not stop the change itself: this list is only for when something goes wrong later.</summary>
    private static void Wishing(Func<WishList, bool> change)
    {
        try { lock (Lock) if (change(Wishes)) Save(WishFile, Wishes.Write(Readable)); }
        catch (Exception e) { InventoryPlus.Problem("Could not write down the unfinished changes", e); }
    }

    public static void Want(IReadOnlyCollection<Edit> edits) => Wishing(w => { foreach (var e in edits) w.Add(e.Owner, e.Id, new(e.From, e.OldName), new(e.To, e.NewName)); return edits.Count > 0; });
    public static void WantGone(IReadOnlyCollection<Rec> records) => Wishing(w => { foreach (var r in records) w.Add(r.OwnerId, r.RecordId, new(r.Path, r.Name), new(r.Path, r.Name), gone: true); return records.Count > 0; });
    public static void Settled(IEnumerable<(string owner, string id)> what) => Wishing(w => what.ToList().Count(x => w.Settle(x.owner, x.id)) > 0);
    public static void Drop(Wish wish) => Wishing(w => w.Drop(wish));
    public static void Abandon() => Wishing(w => { w.Abandon(); return false; });
    public static List<Wish> LeftOver(string owner) { var list = new List<Wish>(); Wishing(w => { list = w.Idle(owner); return false; }); return list; }

    /// <summary>Is there anything of this account that was not finished last time?</summary>
    public static bool Unfinished(string owner) => Jobs.Any(j => j.Owner == owner) || LeftOver(owner).Count > 0;

    /// <summary>The same for any account.</summary>
    public static bool AnyUnfinished { get { bool any = false; Wishing(w => { any = w.All.Count > 0; return false; }); return any || Jobs.Count > 0; } }

    /// <summary>Whole or not at all, also if the power goes this moment.</summary>
    private static void Save(string file, string text)
    {
        using (var o = new FileStream(file + ".tmp", FileMode.Create, FileAccess.Write))
        {
            o.Write(System.Text.Encoding.UTF8.GetBytes(text));
            o.Flush(true);
        }
        File.Move(file + ".tmp", file, true);
    }
}
