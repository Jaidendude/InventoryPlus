// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;
using SkyFrost.Base;
using Rec = FrooxEngine.Store.Record;

namespace InventoryPlus;

// Moving and renaming whole folders: shown at once, done in the background, carried on after a restart.
internal sealed partial class InventoryScreen
{
    /// <summary>A folder move that is running, waiting or stopped. "Shown" = the page has the folder in its new place already.</summary>
    private sealed class Moving
    {
        public Job Job;
        public bool Done;    // in the cloud, but the page has yet to read it
        public bool Shown, Again = true;
        public string? Stopped;
        public Moving(Job job, bool shown) { Job = job; Shown = shown; }
        public bool Touches(string owner, string? path) => Job.Owner == owner && (Logic.Inside(path, Job.From) || Logic.Inside(path, Job.To));
        public bool Under(string owner, string path) => Job.Owner == owner && (Logic.Inside(Job.From, path) || Logic.Inside(Job.To, path));
    }

    private readonly List<Moving> _moving = new();
    private readonly List<Edit> _pending = new();    // item changes that are not saved yet

    private Folder? LinkFolder(string owner, string id) => Libraries.FirstOrDefault(l => l.Owner == owner)?.Root.All().FirstOrDefault(g => g.Link && g.Parent?.InLink == false && g.Dir?.LinkRecord?.RecordId == id);

    private Moving? Stopped => _moving.Find(m => m.Stopped != null);

    /// <summary>Is a folder move busy with this folder or with something in it?</summary>
    private bool InUse(string? owner, string? path) => owner != null && path != null && _moving.Any(m => m.Under(owner, path) || m.Touches(owner, path));

    private string? NotNow(Folder f, Folder to, string name)
    {
        if (E.RecordManager.ReadOnly) return "Resonite is not saving anything right now";
        if (LibraryOf(f) is not { } lib) return "That inventory is not open any more";
        if (!lib.Finished) return $"One moment: still reading your folders ({lib.Read:N0} of {lib.Known:N0})";
        if (_rereading == lib) return "One moment: reading your folders once more";
        if (!lib.Noted) return "The safety list of your items could not be written, so nothing was changed";
        string from = f.Parent!.Path + "\\" + f.Name, there = to.Path + "\\" + name;
        if (InUse(f.Owner ?? lib.Owner, from) || InUse(lib.Owner, there)) return "Another folder move is still busy there. One moment";
        if (_pending.Any(e => e.Owner == lib.Owner && (Logic.Inside(e.From, from) || Logic.Inside(e.To, from)))) return "Things in this folder are still being saved. One moment";
        return null;
    }

    /// <summary>Moves or renames a folder, after asking if somebody or something counts on where it is now.</summary>
    private void Relocate(Folder f, Folder to, string name)
    {
        if ((Logic.WhyNot(f, to, name) ?? NotNow(f, to, name)) is { } why) { Say(why, bad: true); return; }
        if (f.Parent == to && f.Name == name) return;
        var notes = new List<string>();
        if (!f.Link)
        {
            var own = f.All().Where(g => !g.InLink).ToList();
            if (own.Any(g => g.Shared)) notes.Add((f.Shared ? "This folder is shared" : "A folder in it is shared") + ". Links to it that others have will stop working; share it again to give them a new one.");
            var urls = own.Select(LinkOf).Where(u => u != null).Select(u => u!.ToString()).ToHashSet();
            var links = Libraries.SelectMany(l => l.Root.All()).Where(g => g.Link && g.Dir?.LinkRecord?.AssetURI is { } u && urls.Contains(u)).Select(g => g.Plain).ToList();
            if (links.Count > 0) notes.Add("Your own link " + Logic.Cut(string.Join(", ", links), 60) + " points to it and will stop working.");
            if (Photos(f.Path!, to.Path + "\\" + name) is { } photo)
                notes.Add(photo.sure ? "Resonite saves your photos in it. That setting is changed along with it." : "Resonite may save your photos in it. Check \"Photo autosave path\" in the settings afterwards.");
        }
        if (notes.Count == 0) Relocate(f, to, name, null);
        else Confirm((f.Parent == to ? "Rename " : "Move ") + Logic.Cut(f.Plain, 40) + "?", notes, f.Parent == to ? "Rename" : "Move", () => Relocate(f, to, name, null));
    }

    /// <summary>"Undone" is what to say when this puts back an earlier step; null for a new one.</summary>
    private void Relocate(Folder f, Folder to, string name, string? undone)
    {
        if ((Logic.WhyNot(f, to, name) ?? NotNow(f, to, name)) is { } why) { Say(why, bad: true); return; }
        var from = f.Parent!;
        bool rename = from == to;
        string owner = LibraryOf(f)!.Owner, old = f.Name, id = f.Dir!.EntryRecord.RecordId;
        string text = undone ?? (rename ? "Renamed to " + Logic.Cut(Logic.Plain(name), 50) : $"Moved {Logic.Cut(f.Plain, 40)} into {Logic.Cut(to.Plain, 40)}");
        if (!rename && undone == null && to.Shared && !f.Shared && !f.Link) text += ". That folder is shared, but what you moved in stays private";

        if (f.Link)    // one single record, like an item
        {
            var edit = new Edit(owner, id, from.Path!, to.Path!, old, name);
            if (undone == null) _past.Push(new Past(rename ? "name" : "move", new(), new(), edit));
            if (rename) KeepPlace(to, "link:" + old, "link:" + name);
            Place(f, to, name);
            foreach (var s in _shelves) s.Deselect();
            Say(text);
            Refresh(Part.All);
            _pending.Add(edit);
            _changes.Do(new() { edit }, Renew, failed =>
            {
                _pending.Remove(edit);
                if (failed.Count > 0)
                {
                    if (!f.Gone && !from.Gone && f.Parent == to && f.Name == name) Place(f, from, old);
                    Say($"Not saved, put back: {Logic.Cut(f.Plain, 40)}: {failed[0].Item2}", bad: true);
                }
                Refresh(Part.All);
            });
            return;
        }

        var job = new Job(owner, f.Path!, to.Path + "\\" + name, id, from.Dir!.DirectoryRecord?.RecordId, to.Dir!.DirectoryRecord?.RecordId, false);
        int count = f.All().Where(g => !g.InLink).Sum(g => 1 + g.Items.Count + g.Subs.Count(s => s.Link));
        try { Store.Keep(job); }
        catch (Exception e) { InventoryPlus.Problem("Could not write down the folder move", e); Say("Could not write the safety note for this, so nothing was changed", bad: true); return; }
        if (undone == null) _past.Push(new Past(rename ? "name" : "move", new(), new(), null, job));
        Show(f, to, name, job);
        foreach (var s in _shelves) s.Deselect();
        Say(text + (count > 15 ? ". This takes a while; you can go on using the inventory" : ""));
        var m = new Moving(job, true);
        _moving.Add(m);
        Start(m, count);
    }

    /// <summary>The page, the saved orders and the photo setting, as they are after the move.</summary>
    private void Show(Folder f, Folder to, string name, Job job)
    {
        var from = f.Parent!;
        if (Photos(job.From, job.To) is { sure: true, setting: { } photo }) Settings.UpdateActiveSetting<PhotoCaptureSettings>(s => s.PhotoAutosavePath.Value = photo);
        try { Store.Rekey(job.Owner, job.From, job.To); } catch (Exception e) { InventoryPlus.Problem("Could not save the order of the items", e); }
        if (from == to) KeepPlace(to, f.Name, name);
        Place(f, to, name);
    }

    /// <summary>A folder or link with another name keeps its place in your own folder order.</summary>
    private static void KeepPlace(Folder f, string old, string now)
    {
        try { if (Store.FolderOrder(f.OrderKey) is { } mine && Logic.Renamed(mine, old, now) is var list && !list.SequenceEqual(mine)) Store.SetFolderOrder(f.OrderKey, list); }
        catch (Exception e) { InventoryPlus.Problem("Could not save the order of the folders", e); }
    }

    private static (string? setting, bool sure)? Photos(string from, string to) => Logic.PhotoPath(Settings.GetActiveSetting<PhotoCaptureSettings>()?.PhotoAutosavePath.Value, from, to);

    /// <summary>Puts a folder somewhere else on the page and in the game's own lists.</summary>
    private void Place(Folder f, Folder to, string name)
    {
        var swapped = Library.Place(f, to, name);
        // The game's own screen may be looking at one of these; "Save to inventory" would save into the old place
        var old = InventoryBrowser.CurrentUserspaceInventory;
        if (old is { IsRemoved: false } && old.CurrentDirectory is { } dir && swapped.TryGetValue(dir, out var now))
            try { old.Open(now, SlideSwapRegion.Slide.None); } catch (Exception e) { InventoryPlus.Problem("Could not open the folder in the old screen", e); }
        _told = null;
    }

    private void Start(Moving m, int count)
    {
        m.Stopped = null;
        Lock();
        Refresh(Part.All);
        _changes.MoveFolder(m.Job, count, !m.Shown, Renew, (why, again, job) => Ended(m, why, again, job));
    }

    private void Ended(Moving m, string? why, bool again, Job job)
    {
        m.Job = job;
        string name = Logic.Cut(Logic.Plain(job.Name), 40);
        if (why != null && job.Begun)
        {
            (m.Stopped, m.Again) = (why, again);
            Lock();
            Refresh(Part.All);
            return;
        }
        if (why == null && !m.Shown) m.Done = true; else _moving.Remove(m);
        Lock();
        if (why != null)
        {
            // Nothing was changed in the cloud yet, so only the page has to go back
            var lib = Libraries.FirstOrDefault(l => l.Owner == job.Owner);
            var (up, was) = Logic.Split(job.From);
            if (m.Shown && lib?.At(job.To) is { Parent: not null } f && lib.At(up) is { } from)
            {
                foreach (var g in f.All()) if (!g.InLink) Library.CatchUp(g);
                Show(f, from, was, new Job(job.Owner, job.To, job.From, null, null, null, false));
                // What was saved into it meanwhile went to the new place, where there is no folder now
                var strays = f.All().Where(g => !g.InLink).SelectMany(g => g.Items).Where(i => Changes.SavedHere.TryGetValue(i.Id, out var at) && Logic.Inside(at, job.To))
                    .Select(i => new Edit(job.Owner, i.Id, Changes.SavedHere[i.Id], i.In.Path!, i.Record.Name, i.Record.Name)).ToList();
                if (strays.Count > 0) Apply(strays, "");
                if (_past.TryPeek(out var last) && last.Job?.Same(job) == true) _past.Pop();
            }
            Say($"Not moved, put back: {name}: {why}", bad: true);
        }
        else if (!m.Shown) { Say("Finished moving " + name); if (Libraries.FirstOrDefault(l => l.Owner == job.Owner) is { } own) ReadAgain(own, Logic.Split(job.From).up, Logic.Split(job.To).up); }
        if (Libraries.FirstOrDefault(l => l.Owner == job.Owner && l.Finished) is { } all) IncludeWaiting(all);
        RefreshOldScreen(new[] { Logic.Split(job.From).up, Logic.Split(job.To).up });
        Refresh(Part.All);
    }

    // ---- reading again what the page did not follow: a move carried on after a restart, a folder that could only partly be deleted ----

    private readonly List<string> _again = new();
    private Library? _rereading;

    private void ReadAgain(Library lib, params string[] paths) { foreach (string p in paths) _again.Add(lib.Owner + "/" + p); Reread(); }

    /// <summary>Only when nothing is being changed: the cloud would still say where things were before, and the page would believe it. Nothing can be changed until it is done.</summary>
    private void Reread()
    {
        if (_rereading != null || _again.Count == 0 || !_changes.Resting || _pending.Count > 0) return;
        var lib = Libraries.FirstOrDefault(l => l.Finished && _again.Any(p => p.StartsWith(l.Owner + "/", StringComparison.Ordinal)));
        if (lib == null) { _again.Clear(); return; }
        var paths = _again.Where(p => p.StartsWith(lib.Owner + "/", StringComparison.Ordinal)).Select(p => p[(lib.Owner.Length + 1)..]).Distinct().ToList();
        _again.RemoveAll(p => p.StartsWith(lib.Owner + "/", StringComparison.Ordinal));
        var tops = paths.Where(p => !paths.Any(o => o != p && Logic.Inside(p, o))).Select(lib.At).Where(f => f != null).ToList();
        _rereading = lib;
        foreach (var m in _moving) if (m.Job.Owner == lib.Owner) m.Shown = false;    // a stopped one: the page now shows how far it got
        Refresh(Part.Status);
        _ = Go();
        async Task Go()
        {
            try { foreach (var f in tops) await Library.Reread(f!); }
            catch (Exception e) { InventoryPlus.Problem("Could not read the folders again", e); }
            _world.RunSynchronously(() =>
            {
                if (_rereading != lib) return;    // signed out meanwhile
                _rereading = null;
                _moving.RemoveAll(m => m.Done && m.Job.Owner == lib.Owner);
                IncludeWaiting(lib);
                _told = null;
                LibraryChanged();
                Reread();
            });
        }
    }

    // ---- what was still on its way when the folders were read ----

    private readonly List<Rec> _arrived = new();
    private readonly HashSet<string> _deleting = new();    // must not come back on the page when its upload ends

    /// <summary>An upload has ended. Something saved shortly before a crash is uploaded at the next start, after its folder has been read, so the page does not know it yet.</summary>
    public void Arrived(Rec rec) => _world.RunSynchronously(() =>
    {
        try
        {
            bool fresh = Changes.Fresh.TryRemove(rec.RecordId, out _);
            if (LibraryOf(rec) is not { } lib) return;
            if ((fresh || !lib.Finished) && !rec.IsDeleted && rec.Path != null && !Logic.IsFolder(rec)) _changes.Settle(rec.OwnerId, rec.RecordId);
            if (!lib.Finished) _arrived.Add(rec);
            else if (Include(lib, rec)) { LibraryChanged(); }
        }
        catch (Exception e) { InventoryPlus.Problem("Could not show what was uploaded", e); }
    });

    private Library? LibraryOf(Rec rec) => Libraries.FirstOrDefault(l => l.Owner == rec.OwnerId);

    /// <summary>The same for all that arrived while the folders were being read, and for what still waits in the game's queue.</summary>
    private void IncludeWaiting(Library lib)
    {
        foreach (var r in SyncData.Unsent().Where(r => r.OwnerId == lib.Owner && r.Path != null).OrderBy(r => r.Path.Length)) Include(lib, r);    // a folder before what is in it
        LookFor(lib);
    }

    /// <summary>
    /// What arrived while the page could not take it in. By now it may be gone or somewhere else (a folder that a move had made and that was put back, for one), so the cloud is asked first.
    /// If you change something meanwhile, the answer may be out of date: then it is asked again when that is done.
    /// </summary>
    private void LookFor(Library lib)
    {
        if (!lib.Finished) return;
        var some = _arrived.Where(r => r.OwnerId == lib.Owner).DistinctBy(r => r.RecordId).ToList();
        if (some.Count == 0) return;
        _arrived.RemoveAll(r => r.OwnerId == lib.Owner);
        _changes.Find(some, now =>
        {
            if (!Libraries.Contains(lib)) return;
            if (!_changes.Resting) { _arrived.AddRange(now); return; }
            bool any = false;
            foreach (var r in now.OrderBy(r => r.Path.Length)) any |= Include(lib, r);
            if (any) LibraryChanged();
        });
    }

    private bool Include(Library lib, Rec rec)
    {
        if (rec.IsDeleted || rec.Path == null || _deleting.Contains(rec.RecordId) || lib.At(rec.Path) is not { Loaded: true, Dir: not null } to) return false;
        bool folder = Logic.IsFolder(rec);
        if (_moving.Any(m => m.Touches(rec.OwnerId, folder ? rec.Path + "\\" + rec.Name : rec.Path))) { _arrived.Add(rec); return false; }    // looked at once more when the move is done
        if (folder ? to.Subs.Any(s => s.Name == rec.Name) || LinkFolder(rec.OwnerId, rec.RecordId) != null : Find(rec.OwnerId, rec.RecordId) != null) return false;
        InventoryPlus.Note($"Not on the page yet, now it is: {rec.Name} in {rec.Path}");
        Library.Add(to, rec);
        if (folder && to.Subs.Find(s => s.Name == rec.Name && !s.Link) is { } made) _ = Read(made);
        return true;
    }

    // ---- item changes left over from last time ----

    private bool _looking;

    /// <summary>Items moved, renamed or deleted last time that the cloud never got to hear of: does it now. First it is asked where each of them is.</summary>
    private void CarryOnChanges(Library lib)
    {
        if (_looking || Store.LeftOver(lib.Owner) is not { Count: > 0 } left) return;
        _looking = true;
        _changes.Look(left, found =>
        {
            _looking = false;
            if (!Libraries.Contains(lib)) return;
            var still = Store.LeftOver(lib.Owner);
            var edits = new List<Edit>();
            var gone = new List<Rec>();
            foreach (var (w, now) in found)
            {
                if (!still.Contains(w)) continue;    // you did something else with it by now
                var what = now == null ? Left.Done : WishList.Judge(w, new(now.Path, now.Name));
                if (what == Left.ToDo && !w.Gone && lib.At(w.Path) == null)
                {
                    if (_moving.Any(m => m.Job.Owner == lib.Owner) || _rereading == lib || lib.Root.All().Any(f => f.Stale && !f.InLink)) continue;    // later
                    what = Left.Elsewhere;
                }
                InventoryPlus.Note($"Left over from last time: {w.Name} to {w.Path}: {what}");
                if (what != Left.ToDo) Store.Drop(w);
                else if (w.Gone) gone.Add(now!);
                else edits.Add(new Edit(w.Owner, w.Id, now!.Path, w.Path, now.Name, w.Name));
            }
            if (gone.Count > 0)
            {
                foreach (var r in gone) _deleting.Add(r.RecordId);
                foreach (var r in gone) if (Find(r.OwnerId, r.RecordId) is { } i) Library.Show(i, false);
                _changes.Delete(gone, failed => { foreach (var r in gone) _deleting.Remove(r.RecordId); foreach (var (r, why) in failed) Say($"Could not delete {Logic.Cut(Logic.Plain(r.Name), 40)}: {why}", bad: true); Refresh(Part.All); });
            }
            if (edits.Count > 0) Apply(edits, "Finishing " + Logic.Count(edits.Count, "change") + " from last time");
            else Refresh(Part.All);
        });
    }

    /// <summary>Marks the folders that are being moved, so that nothing in them can be changed meanwhile.</summary>
    private void Lock()
    {
        foreach (var lib in Libraries) foreach (var f in lib.Root.All())
            f.Moving = _moving.Count > 0 && !f.Link && f.Owner == lib.Owner && _moving.Any(m => m.Job.Owner == lib.Owner && (f.Path == m.Job.From || f.Path == m.Job.To));
    }

    /// <summary>Folder moves left over from last time go on as soon as all folders have been read.</summary>
    private void CarryOnOld(Library lib)
    {
        foreach (var job in Store.Jobs.Where(j => j.Owner == lib.Owner && !_moving.Any(m => m.Job.Same(j))))
        {
            InventoryPlus.Note($"Carrying on with a folder move: {job.From} to {job.To}");
            Say("Carrying on with moving " + Logic.Cut(Logic.Plain(job.Name), 40));
            var m = new Moving(job, false);
            _moving.Add(m);
            Start(m, 1 + (lib.At(job.From)?.All().Where(g => !g.InLink).Sum(g => g.Items.Count + g.Subs.Count) ?? 0));
        }
    }

    private void TryAgain(Moving m)
    {
        if (m.Stopped == null) return;
        Start(m, 1);
    }

    /// <summary>A stopped move goes back to how it was, from however far it got.</summary>
    private void PutBack(Moving m)
    {
        if (m.Stopped == null) return;
        var was = m.Job;
        var back = was.Back();
        var lib = Libraries.FirstOrDefault(l => l.Owner == was.Owner);
        try { Store.Swap(was, back); } catch (Exception e) { InventoryPlus.Problem("Could not write down the folder move", e); Say("Could not write the safety note for this, so nothing was changed", bad: true); return; }
        m.Job = back;
        var (up, name) = Logic.Split(was.From);
        if (m.Shown && lib?.At(was.To) is { Parent: not null } f && lib.At(up) is { } from) Show(f, from, name, back);
        if (_past.TryPeek(out var last) && last.Job?.Same(was) == true) _past.Pop();
        Say("Putting " + Logic.Cut(Logic.Plain(name), 40) + " back");
        Start(m, 1);
    }

    /// <summary>Takes over a record as the cloud now has it: an item, a link or a folder.</summary>
    private void Renew(Rec saved)
    {
        if (Changes.SavedHere.ContainsKey(saved.RecordId)) Changes.SavedHere[saved.RecordId] = saved.Path;
        if (Logic.IsFolder(saved))
        {
            var f = Libraries.Where(l => l.Owner == saved.OwnerId).SelectMany(l => l.Root.All()).FirstOrDefault(g => g.Dir != null && g.Parent?.InLink != true && g.Dir.EntryRecord?.RecordId == saved.RecordId);
            if (f != null) Library.Renew(f, saved);
        }
        else if (Find(saved.OwnerId, saved.RecordId) is { } i) Library.Renew(i, saved);
        Refresh(Part.Status);
    }

    private void UndoFolder(Past past)
    {
        var (owner, from, to) = past.Job is { } j ? (j.Owner, j.From, j.To) : (past.Link!.Owner, past.Link.From + "\\" + past.Link.OldName, past.Link.To + "\\" + past.Link.NewName);
        var lib = Libraries.FirstOrDefault(l => l.Owner == owner);
        var (up, name) = Logic.Split(from);
        var f = past.Job != null ? lib?.At(to) : LinkFolder(owner, past.Link!.Id);
        if (f == null || lib!.At(up) is not { } back) { _past.Pop(); Say("The folder it came from is not there any more, so this cannot be undone", bad: true); return; }
        if ((Logic.WhyNot(f, back, name) ?? NotNow(f, back, name)) is { } why) { Say(why, bad: true); return; }    // it can be undone later
        _past.Pop();
        Relocate(f, back, name, past.What == "name" ? "Old name is back" : "Move undone");
    }

    private void Rename(Folder f)
    {
        if ((f.Parent == null ? "This is the top folder, it keeps its name" : Logic.WhyNot(f, f.Parent, f.Name) ?? NotNow(f, f.Parent, f.Name)) is { } why) { Say(why, bad: true); return; }
        Ask("New name for " + Logic.Cut(f.Plain, 40), f.Name, "Rename", name =>
        {
            name = name.Trim();
            if (name == f.Name || f.Gone || f.Parent == null) return null;
            if (Logic.BadFolderName(name, f.Parent.Subs.Where(s => s != f).Select(s => s.Name)) is { } bad) return bad;
            _world.RunInUpdates(1, () => Relocate(f, f.Parent, name));    // after this window is gone: there may be a question
            return null;
        });
    }

    private void MoveTo(Folder f)
    {
        if (f.Parent == null) return;
        if (NotNow(f, f.Parent, f.Name) is { } why) { Say(why, bad: true); return; }
        PickFolder(Logic.Cut(f.Plain, 40), f.Parent, to => to != f.Parent && Logic.WhyNot(f, to, f.Name) == null, to => Relocate(f, to, f.Name));
    }

    /// <summary>Says what will happen and asks once more.</summary>
    private void Confirm(string title, List<string> notes, string button, Action act)
    {
        OpenSheet(0.55f);
        float high = 150 + notes.Count * 84;
        var panel = Parts.Fixed(_popup, "Window", new float2(0.5f, 1), -400, -240 - high, 800, high);
        _p.Fill(Parts.Box(panel, "Ring"), RadiantUI_Constants.Hero.PURPLE);
        _p.Fill(Parts.Box(panel, "Fill", 2, 2, 2, 2), Parts.Mid);
        Parts.Label(Parts.Strip(panel, "Title", 16, 40, 28, 28), title, 26, Parts.Light, Alignment.MiddleLeft, shrinkTo: 16);
        for (int i = 0; i < notes.Count; i++) Parts.Label(Parts.Strip(panel, "Note", 64 + i * 84, 78, 28, 28), Logic.Wrap(notes[i], 72, 3), 20, Parts.Light, Alignment.MiddleLeft, shrinkTo: 13);
        var row = Parts.Strip(panel, "Buttons", high - 74, 56, 28, 28);
        Parts.Row(row, 12, Alignment.MiddleRight);
        _p.Pill(row, "Cancel", "Cancel", RadiantUI_Constants.Sub.RED, RadiantUI_Constants.Hero.RED, ClosePopup);
        _p.Pill(row, "Confirm", button, RadiantUI_Constants.Sub.GREEN, RadiantUI_Constants.Hero.GREEN, () => { ClosePopup(); act(); });
    }
}
