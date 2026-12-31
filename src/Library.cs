// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using System.Net;
using FrooxEngine;
using HarmonyLib;
using SkyFrost.Base;
using Rec = FrooxEngine.Store.Record;

namespace InventoryPlus;

/// <summary>One inventory (your own or a group's): its folders, and the reading of them. Folders are only changed on the private dash world's thread. Writes nothing to the cloud; that is Changes.</summary>
internal sealed class Library
{
    public readonly string Owner;
    public readonly Folder Root;
    public int Read, Known;           // progress of the background reading
    public bool Reading, Finished;
    public bool Noted;                // a list of where everything is has been written, so changes are allowed
    private static readonly AccessTools.FieldRef<RecordDirectory, List<Rec>> Records = AccessTools.FieldRefAccess<RecordDirectory, List<Rec>>("records");
    private static readonly AccessTools.FieldRef<RecordDirectory, List<RecordDirectory>> Subs = AccessTools.FieldRefAccess<RecordDirectory, List<RecordDirectory>>("subdirectories");
    private static readonly AccessTools.FieldRef<RecordDirectory, Task?> Loading = AccessTools.FieldRefAccess<RecordDirectory, Task?>("_loadTask");
    private static readonly AccessTools.FieldRef<RecordDirectory, RecordDirectory.LoadState> State = AccessTools.FieldRefAccess<RecordDirectory, RecordDirectory.LoadState>("<CurrentLoadState>k__BackingField");
    private static readonly AccessTools.FieldRef<RecordDirectory, Rec> DirectoryRecord = AccessTools.FieldRefAccess<RecordDirectory, Rec>("<DirectoryRecord>k__BackingField"), LinkRecord = AccessTools.FieldRefAccess<RecordDirectory, Rec>("<LinkRecord>k__BackingField");
    private readonly Action _changed;
    private bool _dropped;

    private static Engine E => Engine.Current;

    public Library(string owner, string name, RecordDirectory dir, Action changed)
    {
        Owner = owner;
        _changed = changed;
        Root = new Folder { Owner = owner, Path = "Inventory", Dir = dir, Open = true };
        Root.Rename(name);
    }

    public void Drop() => _dropped = true;

    private static Task OnDash(Action a)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Userspace.UserspaceWorld.RunSynchronously(() =>
        {
            try { a(); done.SetResult(); } catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    /// <summary>Reads every folder through the game's own folder reader, one at a time.</summary>
    public async Task Start()
    {
        if (Reading || Finished) return;
        Reading = true;
        try
        {
            // Never read the whole local database here: on 2026-12-27 a big read during sign-in coincided with LiteDB reporting corruption (NOTES.md)
            var todo = new Queue<Folder>();
            todo.Enqueue(Root);
            Known = 1;
            DateTime told = DateTime.UtcNow;
            while (todo.Count > 0 && !_dropped)
            {
                var f = todo.Dequeue();
                Folder[] subs = Array.Empty<Folder>();
                try
                {
                    await Load(f);
                    await OnDash(() => subs = f.Gone ? subs : f.Subs.Where(s => !s.Link).ToArray());
                }
                catch (Exception e) { InventoryPlus.Problem("Could not read a folder", e); }
                foreach (var s in subs) todo.Enqueue(s);
                Read++;
                Known = Read + todo.Count;
                if ((DateTime.UtcNow - told).TotalSeconds > 1) { told = DateTime.UtcNow; await OnDash(_changed); }
                await Task.Delay(60);
            }
            Finished = !_dropped;
        }
        catch (Exception e) { InventoryPlus.Problem("Could not read the inventory", e); }
        finally
        {
            Reading = false;
            if (!_dropped) await OnDash(_changed);
        }
    }

    /// <summary>Reads one folder from the cloud, through the game's own folder objects so the old screen shares the result. False if the folder is not there any more.</summary>
    public static async Task<bool> Load(Folder f)
    {
        if (f.Loaded) return true;
        if (f.Dir == null)
        {
            if (f.Parent == null || !await Load(f.Parent) || f.Dir == null) return false;
        }
        var dir = f.Dir;
        await dir.EnsureFullyLoaded();
        if (f.Link && dir.DirectoryRecord == null) { await OnDash(() => f.Stale = true); return true; }

        // The game reports a folder it could not reach as empty. Ask again before believing that.
        List<Rec>? direct = null;
        if (dir.Records.Count == 0 && dir.Subdirectories.Count == 0)
        {
            var r = await E.Cloud.Records.GetRecords<Rec>(dir.OwnerId, null, dir.ChildRecordPath);
            if (!r.IsOK && r.State != HttpStatusCode.NotFound || Changes.Broken(r)) { await OnDash(() => f.Stale = true); return true; }
            if (r.Entity?.Count > 0) direct = r.Entity;
        }
        await OnDash(() =>
        {
            f.Path = dir.ChildRecordPath;
            f.Owner = dir.OwnerId;
            if (direct == null) Refill(f);
            else f.Fill(direct.Where(Logic.IsFolder).DistinctBy(r => r.Name).Select(r => new Sub(r.Name, r.RecordType == "link", r, new RecordDirectory(r, dir, E))), direct.Where(r => !Logic.IsFolder(r)));
            f.Seen = (dir.Records.Count, dir.Subdirectories.Count);
            f.Loaded = true;
            f.Stale = false;
        });
        return true;
    }

    /// <summary>Takes over what the game's own folder object holds now.</summary>
    public static void Refill(Folder f)
    {
        var dir = f.Dir!;
        f.Fill(dir.Subdirectories.Select(d => new Sub(d.Name, d.IsLink, d.EntryRecord, d)).ToList(), dir.Records.Where(r => !Logic.IsFolder(r)).ToList());    // the game also lists a folder as an item after its sharing was changed
        f.Seen = (dir.Records.Count, dir.Subdirectories.Count);
    }

    /// <summary>The folder at a path, never one seen through a link (that may be somebody else's with the same path).</summary>
    public Folder? At(string path) => Root.All().FirstOrDefault(f => f.Path == path && f.Owner == Owner && !f.InLink && !f.Gone);

    /// <summary>Shows an item in another folder, here and in the game's own lists. Saves nothing.</summary>
    public static void Shift(Item i, Folder to)
    {
        var from = i.In;
        if (from == to) return;
        CatchUp(from); CatchUp(to);    // the count below must not hide what the game has just put in
        from.Items.Remove(i);
        if (from.Dir != null) Records(from.Dir).RemoveAll(r => r.RecordId == i.Id);
        i.In = to;
        if (!to.Items.Contains(i)) to.Items.Add(i);
        if (to.Dir != null) { var all = Records(to.Dir); all.RemoveAll(r => r.RecordId == i.Id); all.Add(i.Record); }
        foreach (var f in new[] { from, to }) if (f.Dir != null) f.Seen = (f.Dir.Records.Count, f.Dir.Subdirectories.Count);
    }

    // ---- whole folders ----

    /// <summary>The object that stands for this folder now, as far as something can be put into it.</summary>
    public static RecordDirectory Newest(RecordDirectory dir)
    {
        var best = dir;
        for (int i = 0; i < 200 && Folder.Now.TryGetValue(dir, out var now); i++) { dir = now; if (dir.CurrentLoadState != RecordDirectory.LoadState.NotLoaded) best = dir; }
        return best;
    }

    /// <summary>Takes a folder that is being deleted out of the lists, or puts it back. Things still being saved into it go into the folder above.</summary>
    public static void Show(Folder f, Folder parent, bool there)
    {
        var dir = f.Dir!;
        CatchUp(parent);
        parent.Subs.Remove(f);
        Subs(parent.Dir!).Remove(dir);
        if (there) { parent.Subs.Add(f); parent.Subs.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Plain, b.Plain)); Subs(parent.Dir!).Add(dir); }
        foreach (var g in f.All())
        {
            g.Gone = !there;
            if (g.Dir == null || g.InLink) continue;
            if (there) Folder.Now.Remove(g.Dir); else Folder.Now.AddOrUpdate(g.Dir, parent.Dir!);
        }
        parent.Seen = (parent.Dir!.Records.Count, parent.Dir.Subdirectories.Count);
    }

    /// <summary>Shows a folder somewhere else, or under another name, here and in the game's own lists. Saves nothing. Gives back which of the game's folder objects took the place of which.</summary>
    public static Dictionary<RecordDirectory, RecordDirectory> Place(Folder f, Folder to, string name)
    {
        var from = f.Parent!;
        var swapped = new Dictionary<RecordDirectory, RecordDirectory>();
        CatchUp(from); CatchUp(to);
        foreach (var g in f.All().ToList()) if (!g.InLink) CatchUp(g);    // something saved into it this very second goes along
        from.Subs.Remove(f);
        Subs(from.Dir!).Remove(f.Dir!);
        f.Parent = to;
        f.Rename(name);
        Build(f, to.Dir!, to.Path!, swapped);
        Subs(to.Dir!).Add(f.Dir!);
        to.Subs.Add(f);
        to.Subs.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Plain, b.Plain));
        foreach (var g in new[] { from, to }) g.Seen = (g.Dir!.Records.Count, g.Dir.Subdirectories.Count);
        foreach (var (old, now) in swapped) Folder.Now.AddOrUpdate(old, now);
        return swapped;
    }

    /// <summary>The game's folder objects cannot be given another path, so new ones are made for the folder and all below it.</summary>
    private static void Build(Folder f, RecordDirectory above, string path, Dictionary<RecordDirectory, RecordDirectory> swapped)
    {
        var old = f.Dir!;
        if (f.Link)
        {
            (old.LinkRecord.Path, old.LinkRecord.Name) = (path, f.Name);
            f.Dir = new RecordDirectory(old.LinkRecord, above, E);
            f.Loaded = false;    // what it points at is read again when it is opened
            swapped[old] = f.Dir;
            return;
        }
        var dir = f.Dir = new RecordDirectory(Changes.FolderLike(path, f.Name, old.DirectoryRecord), above, E);
        swapped[old] = dir;
        f.Path = dir.ChildRecordPath;
        foreach (var i in f.Items) { i.Record.Path = f.Path; Records(dir).Add(i.Record); }
        foreach (var s in f.Subs) { Build(s, dir, f.Path, swapped); Subs(dir).Add(s.Dir!); }
        State(dir) = RecordDirectory.LoadState.FullyLoaded;
        f.Seen = (dir.Records.Count, dir.Subdirectories.Count);
    }

    /// <summary>Swaps the record behind a folder or a link for the copy that was saved.</summary>
    public static void Renew(Folder f, Rec saved)
    {
        if (f.Dir is not { } dir) return;
        (saved.Path, saved.Name) = (dir.EntryRecord.Path, dir.EntryRecord.Name);
        if (f.Link) LinkRecord(dir) = saved; else DirectoryRecord(dir) = saved;
    }

    /// <summary>Forgets what is known about a folder and reads it, and all below it, from the cloud again.</summary>
    public static async Task Reread(Folder top)
    {
        await OnDash(() =>
        {
            if (top.Dir is not { } dir) return;
            Records(dir) = new();
            Subs(dir) = new();
            Loading(dir) = null;
            State(dir) = RecordDirectory.LoadState.NotLoaded;
            top.Loaded = false;
        });
        var todo = new Queue<Folder>();
        todo.Enqueue(top);
        while (todo.TryDequeue(out var f))
        {
            Folder[] subs = Array.Empty<Folder>();
            await Load(f);
            await OnDash(() => subs = f.Subs.Where(s => !s.Link).ToArray());
            foreach (var s in subs) todo.Enqueue(s);
        }
    }

    /// <summary>Shows an item, a folder or a link that was not in the lists when they were read.</summary>
    public static void Add(Folder to, Rec rec)
    {
        if (Logic.IsFolder(rec)) Subs(to.Dir!).Add(new RecordDirectory(rec, to.Dir!, E));
        else if (Records(to.Dir!).All(r => r.RecordId != rec.RecordId)) Records(to.Dir!).Add(rec);
        Refill(to);
    }

    /// <summary>Swaps the record behind an item for the copy that was saved, whose version number is the right one for later changes.</summary>
    public static void Renew(Item i, Rec saved)
    {
        (saved.Path, saved.Name) = (i.Record.Path, i.Record.Name);    // what the screen shows now: a later change may be waiting already
        if (i.In.Dir != null) { var all = Records(i.In.Dir); int at = all.FindIndex(r => r.RecordId == saved.RecordId); if (at >= 0) all[at] = saved; }
        i.Take(saved);
    }

    /// <summary>Takes a deleted item out of the lists, or puts one back that could not be deleted.</summary>
    public static void Show(Item i, bool there)
    {
        CatchUp(i.In);
        i.In.Items.Remove(i);
        if (there) i.In.Items.Add(i);
        if (i.In.Dir is not { } dir) return;
        Records(dir).RemoveAll(r => r.RecordId == i.Id);
        if (there) Records(dir).Add(i.Record);
        i.In.Seen = (dir.Records.Count, dir.Subdirectories.Count);
    }

    /// <summary>True if the old screen (or a save) added or removed something since we last looked.</summary>
    public static bool CatchUp(Folder f)
    {
        if (!f.Loaded || f.Dir == null || f.Seen == (f.Dir.Records.Count, f.Dir.Subdirectories.Count)) return false;
        Refill(f);
        return true;
    }
}
