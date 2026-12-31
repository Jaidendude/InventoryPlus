// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;
using SkyFrost.Base;

namespace InventoryPlus;

// What the buttons do, and the two lines at the bottom that hold them.
internal sealed partial class InventoryScreen
{
    // ---- messages ----

    private string _note = "";
    private double _noteUntil;
    private bool _holding;

    private void Say(string what, bool bad = false)
    {
        _note = bad ? "<color=#ff7676>" + what + "</color>" : what;
        _noteUntil = _world.Time.WorldTime + (bad ? 12 : 7);
        Refresh(Part.Status);
    }

    // ---- moving, ordering, renaming ----

    /// <summary>One step that can be undone. The orders are those of before the step.</summary>
    private sealed record Past(string What, List<Edit> Edits, Dictionary<string, List<string>?> Orders, Edit? Link = null, Job? Job = null);    // Link and Job: a link or a folder that was moved
    private readonly Stack<Past> _past = new();

    /// <summary>Why nothing can be changed right now, or null.</summary>
    private string? NotNow(IEnumerable<Item> items)
    {
        if (E.RecordManager.ReadOnly) return "Resonite is not saving anything right now";
        foreach (var lib in items.Select(i => LibraryOf(i.In)).Distinct())
        {
            if (lib == null) return "That inventory is not open any more";
            if (!lib.Finished) return $"One moment: still reading your folders ({lib.Read:N0} of {lib.Known:N0})";
            if (_rereading == lib) return "One moment: reading your folders once more";
            if (!lib.Noted) return "The safety list of your items could not be written, so nothing was changed";
        }
        return null;
    }

    private void Move(List<Item> items, Folder to, bool placed = false, string? before = null)
    {
        items = items.Where(i => !i.In.Gone && i.In.Items.Contains(i)).ToList();
        if (items.Count == 0) return;
        if ((Logic.WhyNot(items, to) ?? NotNow(items)) is { } why) { Say(why, bad: true); return; }
        var moving = items.Where(i => i.In != to).ToList();
        var past = new Past(moving.Count > 0 ? "move" : "order", moving.Select(i => new Edit(i.Record.OwnerId, i.Id, i.In.Path!, to.Path!, i.Record.Name, i.Record.Name)).ToList(), new());
        if (placed || moving.Count > 0 && Store.Order(to.OrderKey) != null)
        {
            var old = Store.Order(to.OrderKey);
            var now = Logic.PlaceIn(Logic.Order(to.Items, Sort.Mine, Array.Empty<string>(), old).Select(i => i.Id), items.Select(i => i.Id).ToList(), placed ? before : null);
            if (moving.Count == 0 && old != null && now.SequenceEqual(old)) return;
            past.Orders[to.OrderKey] = old;
            Store.SetOrder(to.OrderKey, now);
        }
        else if (moving.Count == 0) return;
        _past.Push(past);
        string text = moving.Count == 0 ? "Order saved" : $"Moved {Logic.Names(moving)} into {Logic.Cut(to.Plain, 40)}";
        if (moving.Count > 0 && to.Dir?.EntryRecord?.IsPublic == true && moving.Any(i => !i.Record.IsPublic)) text += ". That folder is shared, but what you moved in stays private";
        Apply(past.Edits, text);
    }

    private void Undo()
    {
        if (!_past.TryPeek(out var past)) return;
        if (past.Link != null || past.Job != null) { UndoFolder(past); return; }
        var back = past.Edits.Select(e => e.Back()).ToList();
        foreach (var e in back)
            if (Libraries.FirstOrDefault(l => l.Owner == e.Owner)?.At(e.To) is not { CanChange: true }) { _past.Pop(); Say("The folder it came from is not there any more, so this cannot be undone", bad: true); return; }
        _past.Pop();
        foreach (var (key, order) in past.Orders) Store.SetOrder(key, order);
        Apply(back, past.What switch { "move" => "Move undone", "name" => "Old name is back", _ => "Order put back" });
    }

    /// <summary>Shows the changes at once, then saves them in the background. Whatever could not be saved goes back to where it was.</summary>
    private void Apply(List<Edit> edits, string text)
    {
        foreach (var e in edits) Carry(e);
        foreach (var s in _shelves) s.Deselect();
        Say(text);
        Refresh(Part.All);
        if (edits.Count == 0) return;
        _pending.AddRange(edits);
        _changes.Do(edits, Renew,
            failed =>
            {
                foreach (var e in edits) _pending.Remove(e);
                var gone = failed.Where(f => f.Item2 == Changes.NotThere).ToList();
                foreach (var (e, _) in gone) if (Find(e.Owner, e.Id) is { } i) Library.Show(i, false);
                failed = failed.Except(gone).ToList();
                foreach (var (e, _) in failed) if (Find(e.Owner, e.Id) is { } i ? i.In.Path == e.To && i.Record.Name == e.NewName : LinkFolder(e.Owner, e.Id) is { } l && l.Parent!.Path == e.To && l.Name == e.NewName) Carry(e.Back());
                if (gone.Count > 0) Say($"{(gone.Count == 1 ? Logic.Cut(Logic.Plain(gone[0].Item1.OldName), 40) + " does" : Logic.Count(gone.Count, "item") + " do")} not exist any more, so it was taken off the page. It was deleted somewhere else", bad: true);
                if (failed.Count > 0) Say($"Not saved, put back: {(failed.Count == 1 ? Logic.Cut(Logic.Plain(failed[0].Item1.OldName), 40) : Logic.Count(failed.Count, "item"))}: {failed[0].Item2}", bad: true);
                RefreshOldScreen(edits.SelectMany(e => new[] { e.From, e.To }));
                Refresh(Part.All);
            });
    }

    private Item? Find(string owner, string id) => Libraries.Where(l => l.Owner == owner).SelectMany(l => l.Root.All()).Where(f => !f.InLink).SelectMany(f => f.Items).FirstOrDefault(i => i.Id == id);

    /// <summary>Makes one change on the page only.</summary>
    private void Carry(Edit e)
    {
        if (Libraries.FirstOrDefault(l => l.Owner == e.Owner)?.At(e.To) is not { } to) return;
        if (Find(e.Owner, e.Id) is not { } i)
        {
            if (LinkFolder(e.Owner, e.Id) is { } link && (link.Parent != to || link.Name != e.NewName)) Place(link, to, e.NewName);
            return;
        }
        i.Record.Path = e.To;
        i.Record.Name = e.NewName;
        Library.Shift(i, to);
        i.Take(i.Record);
    }

    private void Rename(Item i)
    {
        if ((NotNow(new[] { i }) ?? (i.In.CanChange ? null : "You may not change items in this folder")) is { } why) { Say(why, bad: true); return; }
        Ask("New name for " + Logic.Cut(i.Plain, 40), i.Record.Name, "Rename", name =>
        {
            if (Logic.BadItemName(name) is { } bad) return bad;
            name = name.Trim();
            if (name == i.Record.Name || i.In.Gone) return null;
            var past = new Past("name", new() { new Edit(i.Record.OwnerId, i.Id, i.In.Path!, i.In.Path!, i.Record.Name, name) }, new());
            _past.Push(past);
            Apply(past.Edits, "Renamed to " + Logic.Cut(Logic.Plain(name), 50));
            A.Item = i;
            return null;
        });
    }

    // ---- folders and saving ----

    /// <summary>The folder that "New folder" and saving put things in, if that is possible.</summary>
    private Folder? Here(out string why)
    {
        why = A.View.Kind != Kind.Folder || A.Wide ? "Open a folder first" : E.RecordManager.ReadOnly ? "Resonite is not saving anything right now" : A.View.Folder is not { Loaded: true } ? "This folder is still loading" : A.View.Folder.CanChange && A.View.Folder.Owner != E.Cloud.Platform.GroupId ? "" : "You cannot save in this folder";
        return why.Length == 0 ? A.View.Folder : null;
    }

    private void NewFolder()
    {
        if (Here(out string why) is not { Dir: { } dir } f) { Say(why, bad: true); return; }
        Ask("New folder in " + Logic.Cut(f.Plain, 40), "", "Make folder", name =>
        {
            name = name.Trim();
            if (Logic.BadFolderName(name, dir.Subdirectories.Select(d => d.Name)) is { } bad) return bad;
            if (InUse(f.Owner, f.Path + "\\" + name)) return "A folder with that name is still being moved. One moment";
            Store.Log(new { newFolder = name, path = f.Path, owner = f.Owner });
            _changes.WaitFor(dir.AddSubdirectory(name).DirectoryRecord);
            Library.Refill(f);
            if (f.Subs.Find(s => s.Name == name && !s.Link) is { } made) _ = Read(made);    // the game only saves into folders it has read
            f.Open = true;
            Say("Made the folder " + Logic.Cut(Logic.Plain(name), 50));
            Refresh(Part.All);
            return null;
        });
    }

    private static readonly System.Reflection.MethodInfo? AddItem = AccessTools.Method(typeof(InventoryBrowser), "AddItem", new[] { typeof(Slot), typeof(bool), typeof(RecordDirectory) }),
        SaveActiveAvatar = AccessTools.Method(typeof(InventoryBrowser), "SaveActiveAvatar"), SpawnRecord = AccessTools.Method(typeof(InventoryBrowser), "Spawn"),
        SpawnItem = AccessTools.Method(typeof(InventoryBrowser), "SpawnItem"), ShowOld = AccessTools.Method(typeof(LegacyRadiantScreenWrapper<InventoryBrowser>), "OnShow");
    private static readonly AccessTools.FieldRef<InventoryBrowser, Sync<string>> OldOwner = AccessTools.FieldRefAccess<InventoryBrowser, Sync<string>>("_currentOwnerId");

    /// <summary>The old inventory screen does the saving and spawning, so that works exactly as it always did.</summary>
    private InventoryBrowser? Old
    {
        get
        {
            MakeOld();
            var old = InventoryBrowser.CurrentUserspaceInventory;
            if (old is { IsRemoved: false }) return old;
            Say("The game's own inventory is not ready yet. Open its tab once", bad: true);
            return null;
        }
    }

    /// <summary>The game makes its own screen when its tab is first shown. This does the same step without showing it. True if it was made just now.</summary>
    private bool MakeOld()
    {
        if (InventoryBrowser.CurrentUserspaceInventory is { IsRemoved: false }) return false;
        if (_dash.GetScreen<LegacyRadiantScreenWrapper<InventoryBrowser>>() is not { } tab) return false;
        try { ShowOld!.Invoke(tab, null); } catch (Exception e) { InventoryPlus.Problem("Could not make the game's own inventory", e); }
        return InventoryBrowser.CurrentUserspaceInventory is { IsRemoved: false };
    }

    private void SaveHeld()
    {
        if (Here(out string why) is not { Dir: { } dir } f) { Say(why, bad: true); return; }
        var hand = _world.GetLocalUserGrabberWithItems();
        if (hand == null) { Say("Hold something in your hand, then press Save held"); return; }
        if (hand.IsHoldingInteractionBlock<IGrabbableSaveBlock>()) { Say("This item may not be saved", bad: true); return; }
        if (Old is not { } old) return;
        var outside = hand.LocalExternallyHeldItem;
        int had = dir.Records.Count + dir.Subdirectories.Count;
        Say("Saving into " + Logic.Cut(f.Plain, 40) + "…");
        old.StartTask(async () =>
        {
            await (Task)AddItem!.Invoke(old, new object[] { outside ?? hand.HolderSlot, outside != null, dir })!;
            _world.RunSynchronously(() => { if (dir.Records.Count + dir.Subdirectories.Count > had) Say("Saved into " + Logic.Cut(f.Plain, 40)); else Say("Nothing was saved", bad: true); });
        });
    }

    /// <summary>The question belongs to one folder: after going to another one it is asked again.</summary>
    private static string AvatarKey(Folder f) => "save avatar " + f.Owner + " " + f.Path;

    private void SaveAvatar()
    {
        if (Here(out string why) is not { Dir: { } dir } f) { Say(why, bad: true); return; }
        if (Old is not { } old) return;
        Say("Saving the avatar you are wearing into " + Logic.Cut(f.Plain, 40) + "…");
        old.StartCoroutine((IEnumerator<Context>)SaveActiveAvatar!.Invoke(old, new object[] { dir })!);
    }

    // ---- using an item ----

    private void Spawn(Item i)
    {
        if (Old is not { } old) return;
        SpawnRecord!.Invoke(old, new object[] { i.Record });
        Say("Spawning " + Logic.Cut(i.Plain, 50));
    }

    private void SpawnFacet(Item i)
    {
        if (Old is { } old) SpawnItem!.Invoke(old, new object[] { old.World, i.Record });
    }

    private void Equip(Item i)
    {
        E.WorldManager.FocusedWorld?.TryEquipAvatar(i.Record);
        Say("Putting on " + Logic.Cut(i.Plain, 50));
    }

    private void OpenWorld(Item i)
    {
        if (WorldOf(i) is { } url) _ = Userspace.OpenWorld(new WorldStartSettings(url) { GetExisting = true, FetchedWorldName = i.Record.Name });
    }

    private void CopyLink(Uri? url)
    {
        if (url == null || E.InputInterface.Clipboard == null) { Say("There is no link to copy", bad: true); return; }
        E.InputInterface.Clipboard.SetText(url.ToString());
        Say("Link copied");
    }

    private static Uri? LinkOf(Folder f) => f.Dir is not { } dir ? null : dir.IsLink ? Uri.TryCreate(dir.LinkRecord.AssetURI, UriKind.Absolute, out var url) ? url : null : dir.EntryRecord?.GetUrl(E.Cloud.Platform);

    /// <summary>Which favourite an item can be. The same kinds, in the same order, as in the old screen.</summary>
    private static (FavoriteEntity Kind, string Name)? FavouriteKind(Item i)
    {
        if (i.Record.Tags is not { } t) return null;
        if (t.Contains(RecordTags.CommonAvatar)) return (FavoriteEntity.Avatar, "avatar");
        if (t.Contains(RecordTags.Facet)) return null;
        if (t.Contains(RecordTags.WorldOrb)) return WorldOf(i) is { } url && E.Cloud.Records.ExtractRecordID(url, out string owner, out _) && E.RecordManager.CanModify(owner) ? (FavoriteEntity.Home, "home world") : null;
        if (t.Contains(RecordTags.VirtualKeyboard)) return i.Record.OwnerId == E.Cloud.CurrentUserID || i.Record.OwnerId == E.Cloud.Platform.GroupId ? (FavoriteEntity.Keyboard, "keyboard") : null;
        foreach (var (tag, kind, name) in new[]
        {
            (RecordTags.InteractiveCamera, FavoriteEntity.Camera, "camera"), (RecordTags.AudioPlayer, FavoriteEntity.AudioPlayer, "audio player"), (RecordTags.VideoPlayer, FavoriteEntity.VideoPlayer, "video player"),
            (RecordTags.TextDisplay, FavoriteEntity.TextDisplay, "text display"), (RecordTags.UrlDisplay, FavoriteEntity.UrlDisplay, "web link display"), (RecordTags.DocumentDisplay, FavoriteEntity.DocumentDisplay, "document display"),
            (RecordTags.AudioStreamInterface, FavoriteEntity.AudioStreamController, "audio stream panel"), (RecordTags.ProgressBar, FavoriteEntity.ProgressBar, "progress bar"),
            (RecordTags.WorldLoadingProgress, FavoriteEntity.WorldLoadingIndicator, "loading display"), (RecordTags.ColorDialog, FavoriteEntity.ColorDialog, "colour picker"),
        }) if (t.Contains(tag)) return (kind, name);
        return null;
    }

    private void OpenMore(Slot button, Item i) => OpenMenu(button, 400, MoreFor(i));

    /// <summary>What the "More" button offers for this item; it is only shown when there is something.</summary>
    private List<Choice> MoreFor(Item i)
    {
        var list = new List<Choice>();
        if (FavouriteKind(i) is { } fav)
        {
            var url = fav.Kind == FavoriteEntity.Home ? WorldOf(i) : i.Record.GetUrl(E.Cloud.Platform);
            bool on = E.Cloud.Profile.GetCurrentFavorite(fav.Kind) == url;
            list.Add(new("Favourite", on ? "Is your " + fav.Name + ": undo" : "Use as your " + fav.Name, on, () =>
            {
                ClosePopup();
                E.Cloud.Profile.SetFavorite(fav.Kind, on ? null! : url!);
                Say(on ? "No longer your " + fav.Name : Logic.Cut(i.Plain, 40) + " is now your " + fav.Name);
                ReadFavourites();
                Refresh(Part.Items | Part.Tree | Part.Bar);
            }));
        }
        if (i.Record.Tags?.Contains(RecordTags.Facet) == true && (i.Record.OwnerId == E.Cloud.CurrentUserID || i.Record.OwnerId == E.Cloud.Platform.GroupId))
            list.Add(new("Spawn facet", "Take out as a dash facet", false, () => { ClosePopup(); SpawnFacet(i); }));
        if (i.Tab == Tab.Avatars || i.Tab == Tab.Worlds) list.Add(new("Spawn as object", i.Tab == Tab.Avatars ? "Spawn without wearing it" : "Spawn the world orb", false, () => { ClosePopup(); Spawn(i); }));
        if (A.ShowWhere) list.Add(new("Go to folder", "Go to its folder", false, () => { ClosePopup(); ShowInFolder(i); }));
        return list;
    }

    // ---- sharing, deleting and saving the avatar: all ask once more ----

    private string? _sure;
    private double _sureAt, _sureUntil;

    /// <summary>The first press asks, a second one within four seconds does it. Two quick presses in a row count as one.</summary>
    private void Sure(string key, Action act)
    {
        double now = _world.Time.WorldTime;
        if (_sure != key || now > _sureUntil) { _sure = key; _sureAt = now; _sureUntil = now + 4; Refresh(Part.Bar | Part.Status); return; }
        if (now - _sureAt < 0.4) return;
        _sure = null;
        act();
        Refresh(Part.Bar | Part.Status);
    }

    private void Delete(List<Item> items)
    {
        if ((NotNow(items) ?? (items.All(i => i.In.CanChange) ? null : "You may not delete from this folder")) is { } why) { Say(why, bad: true); return; }
        foreach (var i in items) { Library.Show(i, false); _deleting.Add(i.Id); }
        foreach (var s in _shelves) s.Deselect();
        Say("Deleted " + Logic.Names(items));
        Refresh(Part.All);
        _changes.Delete(items.Select(i => i.Record).ToList(), failed =>
        {
            foreach (var i in items) _deleting.Remove(i.Id);
            foreach (var i in items.Where(i => failed.Any(f => f.Item1.RecordId == i.Id))) if (!i.In.Gone) Library.Show(i, true);
            if (failed.Count > 0) Say($"Could not delete {Logic.Count(failed.Count, "item")}: {failed[0].Item2}", bad: true);
            RefreshOldScreen(items.Select(i => i.In.Path ?? ""));
            Refresh(Part.All);
        });
    }

    private void Delete(Folder f)
    {
        if (f.Parent is not { Dir: { } above } parent || f.Dir is not { } dir) return;
        var inside = f.Link ? new List<Folder>() : f.All().ToList();
        // Links inside are only taken away; what they point at is never touched
        string? why = !parent.CanChange ? "You may not delete from this folder" : E.RecordManager.ReadOnly ? "Resonite is not saving anything right now" :
            !f.Link && InUse(f.Owner, f.Path) ? "A folder move is still busy with this folder" :
            LibraryOf(f) is not { Finished: true, Noted: true } || _rereading == LibraryOf(f) ? "One moment: still reading your folders" :
            inside.Any(g => !g.InLink && !g.CanChange) ? "Some folders inside could not be read, so nothing was deleted" : null;
        if (why != null) { Say(why, bad: true); return; }
        string owner = dir.EntryRecord.OwnerId;
        foreach (var g in inside) if (!g.InLink) Library.CatchUp(g);    // something may have been saved into it this very second
        var held = inside.Where(g => !g.InLink).SelectMany(g => g.Items.Select(i => i.Record).Concat(g.Subs.Where(s => s.Dir != null).Select(s => s.Dir!.EntryRecord))).ToList();
        Say(f.Link ? "Link removed" : "Deleting " + Logic.Cut(f.Plain, 40) + "…");
        A.Folder = null;
        Library.Show(f, parent, false);
        var ids = held.Append(dir.EntryRecord).Select(r => r.RecordId).ToHashSet();
        _deleting.UnionWith(ids);
        foreach (var s in _shelves) s.Check();
        Refresh(Part.All);
        Store.Log(new { deleteFolder = dir.EntryRecord, holds = held });
        _changes.DeleteFolder(dir.EntryRecord, f.Link ? null : f.Path, ids, failed =>
        {
            _deleting.ExceptWith(ids);
            if (failed != null)
            {
                Say("Could not delete " + Logic.Cut(f.Plain, 40) + ": " + failed, bad: true);
                if (!parent.Gone) { Library.Show(f, parent, true); if (!f.Link && LibraryOf(parent) is { } own) ReadAgain(own, f.Path!); }    // some of it may be gone already
            }
            else if (!f.Link)
            {
                Say("Deleted the folder " + Logic.Cut(f.Plain, 40));
                try { if (f.Path != null) Store.ForgetOrders(owner, f.Path); } catch (Exception e) { InventoryPlus.Problem("Could not save the order of the items", e); }
            }
            RefreshOldScreen(new[] { parent.Path ?? "" });
            Refresh(Part.All);
        });
    }

    /// <summary>As the old screen does it: makes the folder public with everything in it, and puts a link to it in front of you in the world.</summary>
    private void Share(Folder f)
    {
        if (f.Dir is not { } dir || LinkOf(f) is not { } url) return;
        if (!f.Link) SetShared(f, dir, true);
        Say(f.Link ? "The link is in front of you" : "Shared. The link is in front of you");
        var world = E.WorldManager.FocusedWorld;
        string name = dir.Name;
        world?.RunSynchronously(() =>
        {
            if (!world.CanSpawnObjects()) { NotificationMessage.SpawnTextMessage("Permissions.NotAllowedToSpawn".AsLocaleKey(), colorX.Red); return; }
            var slot = world.LocalUser.Root.Slot.Parent.AddSlot("Inventory link to " + name);
            var link = slot.AttachComponent<InventoryLink>();
            link.TargetName.Value = name;
            link.Target.Value = url;
            slot.PositionInFrontOfUser(float3.Backward);
        });
    }

    private void SetShared(Folder f, RecordDirectory dir, bool on)
    {
        Store.Log(new { share = on, folder = f.Path, owner = f.Owner });
        _changes.Then(() => dir.SetPublicRecursively(on), failed =>
        {
            if (failed != null) Say("Could not change the sharing: " + failed, bad: true);
            if (f.Parent is { Gone: false } parent) Library.Refill(parent);
            Refresh(Part.All);
        });
    }

    // ---- the old screen: kept on the same folder, because "Save to inventory" in the hand menu saves where that one is ----

    private Folder? _told;

    private void TellOldScreen()
    {
        if (A.View is not { Kind: Kind.Folder, Folder: { Loaded: true, Gone: false, Dir: { } dir } f } || f == _told) return;
        if (_told == null && f.Parent == null) { _told = f; return; }    // nothing was opened yet
        _told = f;
        // A new one first opens the top folder by itself, so it is told a moment later
        if (MakeOld()) _world.RunInSeconds(1.5f, Tell); else Tell();
        void Tell()
        {
            var old = InventoryBrowser.CurrentUserspaceInventory;
            if (old is not { IsRemoved: false } || f.Gone || _told != f || old.CurrentDirectory == dir) return;
            try { OldOwner(old).Value = f.Root.Owner!; old.Open(dir, SlideSwapRegion.Slide.None); } catch (Exception e) { InventoryPlus.Problem("Could not open the folder in the old screen", e); }
        }
    }

    private static void RefreshOldScreen(IEnumerable<string> paths)
    {
        var old = InventoryBrowser.CurrentUserspaceInventory;
        if (old is { IsRemoved: false } && old.CurrentDirectory is { } dir && paths.Contains(dir.ChildRecordPath)) old.Open(dir, SlideSwapRegion.Slide.None);
    }

    // ---- windows on the page ----

    /// <summary>Asks for a name. "Try" gives back what is wrong with it, or null if it is done.</summary>
    private void Ask(string title, string start, string button, Func<string, string?> act)
    {
        OpenSheet(0.55f);
        var panel = Parts.Fixed(_popup, "Window", new float2(0.5f, 1), -360, -500, 720, 260);
        _p.Fill(Parts.Box(panel, "Ring"), RadiantUI_Constants.Hero.PURPLE);
        _p.Fill(Parts.Box(panel, "Fill", 2, 2, 2, 2), Parts.Mid);
        Parts.Label(Parts.Strip(panel, "Title", 16, 40, 28, 28), title, 26, Parts.Light, Alignment.MiddleLeft, shrinkTo: 16);
        var box = Parts.Strip(panel, "Name", 66, 60, 28, 28);
        _p.Fill(Parts.Box(box, "Ring"), RadiantUI_Constants.Neutrals.DARKLIGHT);
        var field = Field(Parts.Box(box, "Field", 2, 2, 2, 2), "Name…");
        field.Text.RectTransform.OffsetMin.Value = new float2(16, 4);
        field.TargetString = start.Length > 0 ? start : null!;
        var wrong = Parts.Label(Parts.Strip(panel, "Wrong", 130, 40, 28, 28), "", 20, RadiantUI_Constants.Hero.RED, Alignment.MiddleLeft, shrinkTo: 13);
        var row = Parts.Strip(panel, "Buttons", 178, 56, 28, 28);
        Parts.Row(row, 12, Alignment.MiddleRight);
        void Try()
        {
            string? bad = act(field.TargetString ?? "");
            if (bad == null) ClosePopup(); else wrong.Content.Value = bad;
        }
        _p.Pill(row, "Cancel", "Cancel", RadiantUI_Constants.Sub.RED, RadiantUI_Constants.Hero.RED, ClosePopup);
        _p.Pill(row, "Confirm", button, RadiantUI_Constants.Sub.GREEN, RadiantUI_Constants.Hero.GREEN, Try);
        field.Editor.Target.LocalSubmitPressed += _ => { try { Try(); } catch (Exception e) { InventoryPlus.Problem("Could not use the name", e); } };
        _world.RunInUpdates(2, () => { if (!field.IsRemoved) field.Editor.Target.Focus(); });
        // The old name is selected, so typing replaces it; typing starts an update or two after the focus
        if (start.Length > 0) _world.RunInUpdates(6, () => { if (!field.IsRemoved && field.Editor.Target.IsEditing) field.Editor.Target.SelectAll(); });
    }

    /// <summary>A list of all folders to move the items into, for those who would rather not drag.</summary>
    private void MoveTo(List<Item> items)
    {
        if (items.Count == 0) return;
        if (NotNow(items) is { } why) { Say(why, bad: true); return; }
        PickFolder(Logic.Names(items), items[0].In, f => Logic.WhyNot(items, f) == null && items.Any(i => i.In != f), f => Move(items, f));
    }

    private void PickFolder(string what, Folder near, Func<Folder, bool> fits, Action<Folder> act)
    {
        var lib = LibraryOf(near)!;
        var rows = new List<(Folder Folder, int Depth)>();
        void Add(Folder f, int depth) { rows.Add((f, depth)); foreach (var s in Arranged(f)) if (!s.Link) Add(s, depth + 1); }
        Add(lib.Root, 0);
        OpenSheet(0.55f);
        const float W = 640, High = 800, Row = 52;
        var panel = Parts.Fixed(_popup, "Window", new float2(0.5f, 1), -W / 2, -120 - High, W, High);
        _p.Fill(Parts.Box(panel, "Ring"), RadiantUI_Constants.Hero.PURPLE);
        _p.Fill(Parts.Box(panel, "Fill", 2, 2, 2, 2), Parts.Mid);
        Parts.Label(Parts.Strip(panel, "Title", 14, 44, 24, 150), "Move " + what + " to…", 26, Parts.Light, Alignment.MiddleLeft, shrinkTo: 14);
        var row = Parts.Strip(panel, "Buttons", 10, 52, W - 150, 14);
        Parts.Row(row, 0, Alignment.MiddleRight);
        _p.Pill(row, "Cancel", "Cancel", RadiantUI_Constants.Sub.RED, RadiantUI_Constants.Hero.RED, ClosePopup);
        var pane = new Pane(_p, panel.AddSlot("Folders to choose"), Pad);
        pane.Put(10, 72, W - 20, High - 82, 0);
        pane.SetHeight(rows.Count * Row);
        var cells = new CellPool<PickCell>(() => new PickCell(_p, pane.Content));
        bool queued = false;
        void Draw()
        {
            queued = false;
            if (panel.IsDestroyed) return;
            int from = Math.Clamp((int)(pane.Top / Row), 0, rows.Count), to = Math.Clamp((int)((pane.Top + pane.ViewH) / Row) + 1, from, rows.Count), budget = 100;
            cells.Show(from, to, false, n => (0, n * Row, W - 20 - Pad * 2, Row - 4), (c, n) =>
            {
                var (f, depth) = rows[n];
                bool ok = fits(f);
                c.Bind(f, depth, ok, f == near, () => { if (!ok) return; ClosePopup(); act(f); });
            }, ref budget);
            pane.DrawBar();
        }
        pane.Scroll.NormalizedPosition.Changed += _ => { if (!queued) { queued = true; _world.RunInUpdates(0, Draw); } };
        // Start at the folder the items are in: the ones near it are the most likely
        pane.ScrollTo(Math.Max(0, rows.FindIndex(r => r.Folder == near) * Row - Row * 3));
        Draw();
    }

    private sealed class PickCell : Cell
    {
        private readonly Button _button;
        private readonly RectTransform _shift;
        private readonly Text _name;
        private readonly Image _icon;
        private Action? _act;

        public PickCell(Parts p, Slot parent) : base(parent, "Into")
        {
            _button = Parts.Press(Slot, p.Fill(Parts.Box(Slot, "Fill"), Parts.Dark), () => _act?.Invoke(), inScroll: true);
            var shift = Parts.Box(Slot, "Shift");
            _shift = shift.GetComponent<RectTransform>();
            _icon = p.Icon(Parts.Fixed(shift, "Icon", new float2(0, 0.5f), 12, -13, 26, 26), OfficialAssets.Common.Icons.Folder);
            _name = Parts.Label(Parts.Box(shift, "Name", 50, 2, 12, 2), "", 22, Parts.Light, Alignment.MiddleLeft, shrinkTo: 13);
        }

        public void Bind(Folder f, int depth, bool ok, bool here, Action act)
        {
            _act = act;
            Slot.Name = "Into: " + f.Plain;
            _shift.OffsetMin.Value = new float2(Math.Min(depth, 8) * 28, 0);
            _name.Content.Value = "<nobr>" + f.Label.Trim() + "</nobr>" + (here && !ok ? "  <color=#9a9c9f>(already here)</color>" : "");
            _name.Color.Value = ok ? Parts.Light : Parts.Dim;
            _icon.Tint.Value = ok ? RadiantUI_Constants.Hero.YELLOW : Parts.Dim;
        }
    }

    // ---- the line with the count and the page's own buttons ----

    private void DrawStatus()
    {
        if (_mine == null) { _status.Content.Value = ""; return; }
        string text;
        if (_note.Length > 0) text = _note;
        else if (Stopped is { } m) text = $"<color=#ff7676>{Logic.Cut(Logic.Plain(m.Job.Name), 30)} is only partly moved: {Logic.Cut(m.Stopped!, 70)}. Nothing is lost</color>";
        else
        {
            var s = A;
            var parts = new List<string>();
            if (s.Folders.Count > 0) parts.Add(Logic.Count(s.Folders.Count, "folder"));
            parts.Add(Logic.Count(s.Items.Count, "item"));
            text = string.Join("  ·  ", parts);
            if (Two && s.View.Folder != null) text = Logic.Cut(s.View.Folder.Plain, 40) + ":  " + text;
            if (s.View.Query.Length > 0) text += s.Wide ? " found in the whole inventory" : " found here";
            else if (Everything && !Two && !_silent && !_changes.Offline) text += "  ·  type to search the whole inventory";
            if (s.Chosen.Count > 0 || s.Folder != null) text += $"  ·  {Math.Max(1, s.Chosen.Count)} selected";
            if (s.View.Folder is { Stale: true, Loaded: false } && !s.Wide) text += "  ·  showing what this PC remembers";
            var lib = LibraryOf(s.View.Folder) ?? _mine;
            if (_rereading == lib) text += "  ·  reading the folders once more";
            if (lib.Reading) text += $"  ·  reading folders: {lib.Read:N0} of {lib.Known:N0}";
        }
        if (_changes.Busy && _changes.Offline) text += $"  ·  <color=#ff7676>no internet: {Logic.Count(Math.Max(1, _changes.All - _changes.Done), "change")} will be saved when it is back</color>";
        else if (_silent) text += $"  ·  <color=#ffb347>no answer from the cloud yet: {Logic.Count(Math.Max(1, _changes.All - _changes.Done), "change")} will be saved when it is back</color>";
        else if (_changes.Busy) text += $"  ·  saving {Math.Min(_changes.Done + 1, _changes.All):N0} of {_changes.All:N0}…";
        _status.Content.Value = text;
    }

    private float _beside = 760;

    /// <summary>The line ends just before the first button, however wide the buttons are: their width is only known once the game has laid them out.</summary>
    private void FitStatus()
    {
        float w = 14;
        foreach (var b in _actsRow.Children) if (b.GetComponent<RectTransform>() is { } r) w += r.LocalComputeRect.width + 10;
        if (w < 60 || Math.Abs(w - _beside) < 1) return;
        _beside = w;
        var edge = _status.RectTransform.OffsetMax;
        edge.Value = new float2(-w, edge.Value.y);
    }

    private object? _actsKey;

    private void DrawActs()
    {
        string undo = _past.TryPeek(out var past) ? "Undo " + past.What : "Undo";
        var open = _mine != null ? Here(out _) : null;
        bool here = open != null, sureAvatar = open != null && _sure == AvatarKey(open);
        // With two folders there is no details line, so its most used buttons come here while something is picked
        var chosen = Two ? A.Chosen : new();
        string pick = string.Join(",", chosen.Select(i => i.Id));
        var folder = Two && chosen.Count == 0 && A.Folder is { Parent: not null } picked && Logic.WhyNot(picked, picked.Parent, picked.Name) == null ? picked : null;
        var stopped = Stopped;
        var key = (undo, past != null, here, _holding, pick, (_sure, sureAvatar), (folder, stopped, stopped?.Again));
        if (Equals(key, _actsKey)) return;
        _actsKey = key;
        _actsRow.DestroyChildren();
        if (stopped != null)
        {
            if (stopped.Again) _p.Pill(_actsRow, "Carry on", "Carry on", RadiantUI_Constants.Sub.GREEN, RadiantUI_Constants.Hero.GREEN, () => { foreach (var one in _moving.Where(x => x.Stopped != null && x.Again).ToList()) TryAgain(one); });
            _p.Pill(_actsRow, "Put back", "Put it back", RadiantUI_Constants.Sub.YELLOW, RadiantUI_Constants.Hero.YELLOW, () => PutBack(stopped));
        }
        if (folder != null)
        {
            _p.Pill(_actsRow, "Rename", "Rename", Parts.Mid, Parts.Light, () => Rename(folder));
            _p.Pill(_actsRow, "Move to", "Move to…", Parts.Mid, Parts.Light, () => MoveTo(folder));
        }
        if (chosen.Count > 0)
        {
            if (chosen.All(i => i.In.CanChange))
            {
                if (chosen.Count == 1) _p.Pill(_actsRow, "Rename", "Rename", Parts.Mid, Parts.Light, () => Rename(chosen[0]));
                _p.Pill(_actsRow, "Move to", "Move to…", Parts.Mid, Parts.Light, () => MoveTo(chosen));
                DeleteButton(_actsRow, chosen);
            }
        }
        _p.Pill(_actsRow, "Undo", "↶  " + undo, Parts.Mid, past != null ? Parts.Light : Parts.Dim, Undo);
        if (chosen.Count == 0 && folder == null && stopped == null)
        {
            _p.Pill(_actsRow, "New folder", "+  New folder", RadiantUI_Constants.Sub.YELLOW, here ? RadiantUI_Constants.Hero.YELLOW : Parts.Dim, NewFolder);
            // Asks once more. Where it cannot save anyway it says why straight away
            _p.Pill(_actsRow, "Save avatar", sureAvatar ? "Are you sure?" : "Save avatar", sureAvatar ? RadiantUI_Constants.Hero.YELLOW : Parts.Mid, sureAvatar ? Parts.Dark : here ? Parts.Light : Parts.Dim,
                () => { if (Here(out _) is { } f) Sure(AvatarKey(f), SaveAvatar); else SaveAvatar(); });
        }
        _p.Pill(_actsRow, "Save held", "Save held", _holding && here ? RadiantUI_Constants.Sub.GREEN : Parts.Mid, _holding && here ? RadiantUI_Constants.Hero.GREEN : Parts.Dim, SaveHeld);
        { Button b = null!; b = _p.Pill(_actsRow, "Options", "", Parts.Mid, Parts.Light, () => OpenOptions(b.Slot), icon: OfficialAssets.Graphics.Icons.Dash.Settings); }
    }

    private void DeleteButton(Slot row, List<Item> items)
    {
        string key = "delete " + string.Join(",", items.Select(i => i.Id));
        string text = _sure != key ? "Delete" : items.Count == 1 ? "Really delete?" : $"Really delete {items.Count}?";
        _p.Pill(row, "Delete", text, _sure == key ? RadiantUI_Constants.Hero.RED : RadiantUI_Constants.Sub.RED, _sure == key ? colorX.White : RadiantUI_Constants.Hero.RED, () => Sure(key, () => Delete(items)));
    }

    // ---- details ----

    private object? _barKey;

    private void DrawBar()
    {
        if (Two) return;
        var s = A;
        if (s.Item != null) NeedSize(s.Item);
        var item = s.Item;
        var folder = s.Folder;
        string ticks = string.Join(",", s.Ticked.Select(i => i.Id));
        object key = (item, item?.Size, item?.Label, item?.In, item?.Record.IsPublic, folder, (folder?.Items.Count, folder?.Subs.Count, folder?.Loaded, folder?.Shared, folder?.Label, folder?.InMove), (s.ShowWhere, s.Wide, item != null && IsFavourite(item)), (ticks, _sure, s.Items.Count));
        if (Equals(key, _barKey)) return;
        _barKey = key;
        _barThumb.DestroyChildren();
        if (item == null && folder == null && s.Ticked.Count == 0)
        {
            Parts.Label(Parts.Box(_barThumb, "Text", 24, 0, 24, 0), "Press an item to see its details, twice to spawn it. Drag items and folders onto a folder to move them (in VR with the grip); tick several items to move them together", 22, Parts.Dim, Alignment.MiddleLeft, shrinkTo: 14);
            return;
        }
        var row = Parts.Fixed(_barThumb, "Buttons", new float2(1, 0.5f), -16 - 1200, -28, 1200, 56);
        Parts.Row(row, 10, Alignment.MiddleRight);
        float room = 30;
        Button Add(string name, string text, colorX back, colorX fore, Action act) { room += text.Length * 12.5f + 52; return _p.Pill(row, name, text, back, fore, act); }
        void Plain(string name, string text, Action act) => Add(name, text, Parts.Mid, Parts.Light, act);
        void Good(string name, string text, Action act) => Add(name, text, RadiantUI_Constants.Sub.GREEN, RadiantUI_Constants.Hero.GREEN, act);
        void Link(Uri? url) => Add("Copy link", "Copy link", RadiantUI_Constants.Sub.CYAN, RadiantUI_Constants.Hero.CYAN, () => CopyLink(url));

        string label, info;
        if (s.Ticked.Count > 0)
        {
            var items = s.Ticked.ToList();
            label = Logic.Count(items.Count, "item") + " ticked";
            info = Logic.Cut(string.Join(", ", items.Select(i => i.Plain)), 90);
            if (s.Items.Any(i => !s.Ticked.Contains(i))) Plain("Tick all", "Tick all", () => { foreach (var i in s.Items) if (!s.Ticked.Contains(i)) s.Ticked.Add(i); Refresh(Part.Items | Part.Bar | Part.Status); });
            Plain("Untick", "Untick", () => { s.Deselect(); Refresh(Part.Items | Part.Bar | Part.Status); });
            if (items.All(i => i.In.CanChange)) { Good("Move to", "Move to…", () => MoveTo(items)); room += 60; DeleteButton(row, items); room += 160; }
        }
        else if (item is { } i)
        {
            Track(new Picture(Frame(), 0), i.Picture);
            label = i.Label;
            info = string.Join("  ·  ", new[] { i.Kind, Logic.Size(i.Size), Logic.Date(i.Saved), i.Record.IsPublic ? "Shared" : "", s.ShowWhere ? i.In.Where : "" }.Where(x => x.Length > 0));
            if (i.Tab == Tab.Avatars) Good("Equip", "Equip", () => Equip(i));
            else if (i.Tab == Tab.Worlds) Good("Open world", "Open world", () => OpenWorld(i));
            else Good("Spawn", "Spawn", () => Spawn(i));
            if (s.ShowWhere) Add("Go to folder", "Go to folder", RadiantUI_Constants.Sub.YELLOW, RadiantUI_Constants.Hero.YELLOW, () => ShowInFolder(i));
            if (i.In.CanChange) { Plain("Rename", "Rename", () => Rename(i)); Plain("Move to", "Move to…", () => MoveTo(new List<Item> { i })); }
            Link(i.Record.GetUrl(E.Cloud.Platform));
            if (MoreFor(i).Count > 0) { Button b = null!; b = Add("More", "More  ▼", Parts.Mid, Parts.Light, () => OpenMore(b.Slot, i)); }
            if (i.In.CanChange) { DeleteButton(row, new() { i }); room += 210; }
        }
        else
        {
            var f = folder!;
            _p.Icon(Parts.Box(Frame(fill: false), "Icon", 14, 14, 14, 14), f.Link ? OfficialAssets.Graphics.Icons.General.Chainlink : OfficialAssets.Common.Icons.Folder);
            label = f.Label;
            info = string.Join("  ·  ", new[] { f.Link ? "Link to a folder" : "Folder", f.Loaded || f.Items.Count + f.Subs.Count > 0 ? Logic.Count(f.Subs.Count, "folder") + ", " + Logic.Count(f.Items.Count, "item") : "", f.InMove ? "being moved" : "", f.Shared ? "Shared" : "", s.Wide && f.Parent != null ? f.Parent.Where : "" }.Where(x => x.Length > 0));
            Add("Open folder", "Open", RadiantUI_Constants.Sub.YELLOW, RadiantUI_Constants.Hero.YELLOW, () => OpenFolder(f));
            bool mine = f.Parent?.CanChange == true && !f.InMove;
            if (mine) { Plain("Rename", "Rename", () => Rename(f)); Plain("Move to", "Move to…", () => MoveTo(f)); }
            if (f.Link) Plain("Share", "Share", () => Share(f));
            else if (f.CanChange && f.Parent != null)
            {
                string share = "share " + f.OrderKey, stop = "unshare " + f.OrderKey;
                Plain("Share", _sure == share ? "Share it with everyone?" : "Share", () => { if (f.Shared) Share(f); else Sure(share, () => Share(f)); });
                if (f.Shared) Plain("Unshare", _sure == stop ? "Really stop sharing?" : "Stop sharing", () => Sure(stop, () => { if (f.Dir != null) { SetShared(f, f.Dir, false); Say("No longer shared"); } }));
            }
            Link(LinkOf(f));
            if (mine)
            {
                string gone = "delete folder " + f.Root.Owner + f.Where;
                int holds = f.Link ? 0 : f.All().Where(g => !g.InLink).Sum(g => g.Items.Count);
                bool sure = _sure == gone;
                Add("Delete", !sure ? f.Link ? "Remove link" : "Delete" : f.Link ? "Really remove?" : holds == 0 ? "Really delete?" : $"Really delete it and {Logic.Count(holds, "item")}?",
                    sure ? RadiantUI_Constants.Hero.RED : RadiantUI_Constants.Sub.RED, sure ? colorX.White : RadiantUI_Constants.Hero.RED, () => Sure(gone, () => Delete(f)));
            }
        }
        bool picture = s.Ticked.Count == 0;
        Parts.Label(Parts.Strip(_barThumb, "Name", 18, 40, picture ? 136 : 24, room), label, 28, Parts.Light, Alignment.MiddleLeft, shrinkTo: 14);
        Parts.Label(Parts.Strip(_barThumb, "Info", 60, 32, picture ? 136 : 24, room), info, 22, Parts.Dim, Alignment.MiddleLeft, shrinkTo: 12);

        Slot Frame(bool fill = true) { var f = Parts.Fixed(_barThumb, "Picture", new float2(0, 0.5f), 16, -44, 104, 88); if (fill) _p.Fill(f, Parts.Dark); return f; }
    }
}
