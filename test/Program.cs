// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using InventoryPlus;
using Rec = FrooxEngine.Store.Record;

// Offline check: every method of the mod fits the installed game, the patched game methods still exist, and the sorting, searching and layout rules. Contacts nothing.
static class Start
{
    static int Main(string[] args)
    {
        string g = args[1].TrimEnd('\\', '/') + @"\";
        AssemblyLoadContext.Default.Resolving += (ctx, n) =>
        {
            foreach (string d in new[] { g, g + @"Libraries\", g + @"rml_libs\" })
                if (File.Exists(d + n.Name + ".dll")) return ctx.LoadFromAssemblyPath(d + n.Name + ".dll");
            return null;
        };
        return Checks.Run(Path.GetFullPath(args[0]));
    }
}

static class Checks
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    static int bad;
    static void Check(bool ok, string what) { if (!ok) bad++; Console.WriteLine((ok ? "ok   " : "BAD  ") + what); }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(string modPath)
    {
        var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(modPath);
        int n = 0;
        foreach (var t in asm.GetTypes().Where(t => !t.ContainsGenericParameters))
            foreach (var m in t.GetMethods(All).Where(m => !m.IsAbstract && !m.ContainsGenericParameters))
                try { RuntimeHelpers.PrepareMethod(m.MethodHandle); n++; } catch (Exception e) { Check(false, t.Name + "." + m.Name + ": " + e.Message); }
        Check(n > 100, n + " methods fit the installed game");
        var man = typeof(FrooxEngine.UserspaceScreensManager);
        Check(man.GetMethod("SetupDefaults", All) != null, "game method SetupDefaults");
        Check(man.GetMethod("OnLoading", All)?.GetParameters().Any(p => p.Name == "control") == true, "game method OnLoading with its control");
        // Never read the whole local database (NOTES.md, Database repair); only Changes may write, and only through its own queue
        string text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(modPath));
        Check(!text.Contains("FetchRecordsAsync") && !text.Contains("LoadUnsyncedRecords"), "never calls FetchRecordsAsync or LoadUnsyncedRecords");
        // The parts made from Josey's mods, and hiding tabs
        var man2 = typeof(FrooxEngine.RecordManager);
        Check(man2.GetField("_currentUploadTasks", All)?.FieldType == typeof(List<FrooxEngine.RecordManager.RunningUploadTask>) && man2.GetField("recordsToSync", All)?.FieldType == typeof(System.Collections.Concurrent.ConcurrentQueue<FrooxEngine.EngineRecordUploadTask>), "game lists of uploads");
        Check(typeof(SkyFrost.Base.RecordUploadTaskBase<Rec>).GetMethod("Fail", All)?.GetParameters() is [{ Name: "error" } p0] && p0.ParameterType == typeof(string) && typeof(FrooxEngine.EngineRecordUploadTask).GetMethod("StoreSyncedRecord", All) != null, "game methods Fail and StoreSyncedRecord");
        var ender = typeof(FrooxEngine.AppEnder);
        Check(ender.GetMethod("OnCommonUpdate", All) != null && ender.GetField("_text", All)?.FieldType == typeof(FrooxEngine.SyncRef<FrooxEngine.TextRenderer>) && ender.GetField("ChangesSaved", All)?.FieldType == typeof(FrooxEngine.Sync<bool>) && ender.GetField("Initialized", All)?.FieldType == typeof(bool), "game exit screen");
        var dash = typeof(FrooxEngine.RadiantDash);
        Check(dash.GetField("_screenButtons", All)?.FieldType == typeof(Dictionary<FrooxEngine.RadiantDashScreen, FrooxEngine.RadiantDashButton>) && dash.GetMethod("UpdateScreens", All) != null && typeof(FrooxEngine.UserspaceRadiantDash).GetMethod("OpenInventoryAtPath", All)?.GetParameters() is [{ Name: "path" }], "game tabs on the dash");
        var latin = System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(modPath)) + System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(modPath), 1, (int)new FileInfo(modPath).Length - 1);
        Check(latin.Contains("Jaidendude, Josey") && latin.Contains("Sync tools by Josey") && latin.Contains("exit screen (by Josey)"), "Josey is named in the mod, on the tab and in the settings");
        // Private parts of the game that the mod uses by name
        var old = typeof(FrooxEngine.InventoryBrowser);
        Check(old.GetMethod("AddItem", All, new[] { typeof(FrooxEngine.Slot), typeof(bool), typeof(FrooxEngine.RecordDirectory) }) != null, "game method AddItem");
        Check(typeof(FrooxEngine.RecordDirectory).GetMethod("AddItem", All)?.GetParameters().Length > 1 && ender.GetField("changedSavedFrames", All)?.FieldType == typeof(int) && ender.GetField("_exitPressCount", All)?.FieldType == typeof(int) && typeof(FrooxEngine.RecordManager).GetProperty("LastFailReason", All)?.SetMethod != null, "game parts AddItem of a folder, the counters of the exit screen and the last fault");
        Check(old.GetMethod("SaveActiveAvatar", All)?.GetParameters().Single().ParameterType == typeof(FrooxEngine.RecordDirectory), "game method SaveActiveAvatar");
        Check(old.GetMethod("Spawn", All)?.GetParameters().Single().ParameterType == typeof(Rec) && old.GetMethod("SpawnItem", All)?.GetParameters().Length == 2, "game methods Spawn and SpawnItem");
        Check(old.GetMethod("RecordManager_RecordSaved", All)?.GetParameters().Single().Name == "record", "game method RecordManager_RecordSaved");
        Check(typeof(FrooxEngine.LegacyRadiantScreenWrapper<FrooxEngine.InventoryBrowser>).GetMethod("OnShow", All)?.GetParameters().Length == 0, "game method OnShow of the old tab");
        Check(old.GetField("_currentOwnerId", All)?.FieldType == typeof(FrooxEngine.Sync<string>), "game field _currentOwnerId");
        Check(typeof(FrooxEngine.RecordDirectory).GetField("records", All)?.FieldType == typeof(List<Rec>), "game field records");
        Check(typeof(FrooxEngine.UIX.Canvas).GetField("_currentInteractions", All)?.FieldType == typeof(Dictionary<FrooxEngine.Component, FrooxEngine.UIX.Canvas.InteractionData>), "game field _currentInteractions");
        Check(typeof(FrooxEngine.UIX.Canvas).GetMethods(All).Count(m => m.Name == "TryGrab") == 1, "game method TryGrab, once");
        var rd = typeof(FrooxEngine.RecordDirectory);
        Check(rd.GetField("subdirectories", All)?.FieldType == typeof(List<FrooxEngine.RecordDirectory>) && rd.GetField("_loadTask", All)?.FieldType == typeof(Task) && rd.GetField("<CurrentLoadState>k__BackingField", All) != null && rd.GetField("<DirectoryRecord>k__BackingField", All)?.FieldType == typeof(Rec) && rd.GetField("<LinkRecord>k__BackingField", All)?.FieldType == typeof(Rec), "private parts of the game's folder objects");

        Check(Logic.Plain("<color=#f00>Red</color> <size=300%>fox</size>") == "Red fox", "tags are removed");
        Check(Logic.Plain("a < b") == "a ‹ b" && Logic.Plain("  ") == "(no name)" && Logic.Plain(null) == "(no name)" && Logic.Plain("<b></b>") == "‹b›‹/b›", "odd names");
        Check(Logic.Label("<size=300%><color=#f00>Red</color></size>\nfox") == "<color=#f00>Red</color> fox", "labels keep only colour, bold and italic");
        Check(Logic.Label(new string('x', 90)).Length == 60, "long names are cut");
        Check(Logic.Cut("abc😀def", 5) == "abc…", "cutting never splits an emoji");

        string[] T(string q) => Logic.Terms(q);
        Check(Logic.Match("Lamp", T("lamp")) == 0 && Logic.Match("Lamp post", T("lamp")) == 1 && Logic.Match("Desk lamp", T("LAMP")) == 2 && Logic.Match("Clamp", T("lamp")) == 3 && Logic.Match("Chair", T("lamp")) == -1, "search ranks names");
        Check(Logic.Match("Clamp lamp", T("lamp")) == 2, "a later whole word counts");
        Check(Logic.Match("Rainy café world", T("cafe rai")) >= 0 && Logic.Match("Rainy café world", T("cafe sun")) == -1, "accents don't matter, every word must match");
        Check(Logic.Match("aaa", T("[(*")) == -1 && Logic.Match("a+b", T("+")) >= 0, "symbols are plain text");
        Check(Logic.Highlight("Clamp lamp", T("lamp")) == "C<mark=#6a6a22>lamp</mark> <mark=#6a6a22>lamp</mark>", "typed words are marked");
        Check(Logic.Highlight("lampshade", T("lamp amps")) == "<mark=#6a6a22>lamps</mark>hade", "overlapping words are marked once");

        Check(Logic.Classify(new HashSet<string> { "audio_clip", "common_avatar", "common_tool" }) == ("Avatar", Tab.Avatars), "an avatar with tools and sounds is an avatar");
        Check(Logic.Classify(null) == ("Object", Tab.Other) && Logic.Classify(new[] { "camera_photo" }).tab == Tab.Media, "kinds");
        string Clip(string name, params string[] tags) => Logic.Classify(tags.Append("audio_clip").ToHashSet(), name).kind;
        Check(Clip("howl.OGG") == "Sound" && Clip("Recording", "visual", "menu", "items", "length") == "Sound" && Clip("4Hz", "canvas", "horizontal", "layout", "overlapping") == "Sound", "real sounds");
        Check(Clip("DL-44", "rootnode") == "Object" && Clip("Dice", "sound") == "Object" && Clip("Music box", "clip_asset:a", "clip_asset:b", "visual", "menu", "items", "length") == "Object", "gadgets that make a noise are not sounds");
        Check(Logic.Wrap("Short", 20, 2) == "Short" && Logic.Wrap("Community Public Posters", 20, 2) == "Community Public\nPosters", "names wrap at spaces");
        Check(Logic.Wrap("2026-02-19_PinballTable_Space_Cadet", 23, 2) == "2026-02-19_\nPinballTable_Space_Cad…" || Logic.Wrap("2026-02-19_PinballTable_Space_Cadet", 23, 2).Split('\n').All(l => l.Length is > 0 and <= 23), "names without spaces wrap too");
        Check(Logic.Wrap(new string('x', 200), 20, 2).Split('\n').Length == 2 && Logic.Wrap(string.Concat(Enumerable.Repeat("😀", 40)), 21, 2).Split('\n').All(l => !char.IsLowSurrogate(l[0])), "very long names and emoji wrap safely");
        Check(Logic.Size(0) == "" && Logic.Size(null) == "" && Logic.Size(2202010) == "2.1 MB" && Logic.Size(50331648) == "48 MB" && Logic.Size(700) == "700 B", "sizes");
        Check(Logic.Date(new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc)) == "12 Dec 2026" && Logic.Date(default) == "", "dates");

        // Folders
        int id = 0;
        Rec R(string name, string path, string type = "object", int day = 1) => new() { Name = name, Path = path, RecordType = type, RecordId = "R-" + id++, OwnerId = "U-me", CreationTime = new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc) };
        var recs = new List<Rec> { R("B", "Inventory", "directory"), R("a", "Inventory", "directory"), R("Link", "Inventory", "link"), R("Old", "Inventory", day: 1), R("New", "Inventory", day: 9), R("Deep", @"Inventory\B", "directory"), R("In deep", @"Inventory\B\Deep"), R("Stray", @"Inventory\Nowhere") };
        var root = new Folder { Path = "Inventory", Owner = "U-me" };
        root.Rename("Inventory");
        var filling = new Queue<Folder>(new[] { root });
        while (filling.TryDequeue(out var g))
        {
            var here = recs.Where(r => r.Path == g.Path).ToList();
            g.Fill(here.Where(Logic.IsFolder).Select(r => new Sub(r.Name, r.RecordType == "link", r, null)), here.Where(r => !Logic.IsFolder(r)));
            foreach (var s in g.Subs) if (!s.Link) filling.Enqueue(s);
        }
        Check(string.Join(",", root.Subs.Select(f => f.Name)) == "a,B,Link" && root.Items.Count == 2, "folders are sorted by name");
        var deep = root.Subs[1].Subs[0];
        Check(deep.Items.Single().Plain == "In deep" && deep.Where == "Inventory › B › Deep" && deep.Depth == 2, "folders inside folders");
        Check(root.All().Count() == 5, "a folder that is not listed is left out");
        var b = root.Subs[1];
        root.Fill(new[] { new Sub("B", false, null, null), new Sub("C", false, null, null) }, recs.Where(r => r.Name == "Old"));
        Check(root.Subs[0] == b && !b.Gone && b.Subs[0] == deep, "a folder keeps its place when the list is refreshed");
        root.Fill(new[] { new Sub("C", false, null, null) }, Array.Empty<Rec>());
        Check(b.Gone && deep.Gone && root.Items.Count == 0, "a removed folder is marked, with what was in it");

        // Order
        var f2 = new Folder { Path = "Inventory" };
        var x = R("Beta", "Inventory", day: 3); var y = R("alpha", "Inventory", day: 1); var z = R("Alpha lamp", "Inventory", day: 2);
        z.AssetManifest = new() { new SkyFrost.Base.DBAsset { Bytes = 5 }, new SkyFrost.Base.DBAsset { Bytes = 6 } };
        f2.Fill(Array.Empty<Sub>(), new[] { x, y, z });
        string Names(Sort s, string q = "") => string.Join(",", Logic.Order(f2.Items, s, T(q)).Select(i => i.Plain));
        Check(Names(Sort.OldestFirst) == "alpha,Alpha lamp,Beta" && Names(Sort.NewestFirst) == "Beta,Alpha lamp,alpha" && Names(Sort.Name) == "alpha,Alpha lamp,Beta" && Names(Sort.Size).StartsWith("Alpha lamp"), "every order");
        Check(Names(Sort.BestMatch, "a") == "alpha,Alpha lamp,Beta", "best match first");

        // Your own item order, moving and undoing
        var (ix, iy, iz) = (f2.Items.Find(i => i.Record == x), f2.Items.Find(i => i.Record == y), f2.Items.Find(i => i.Record == z));
        string Mine(params string[] ids) => string.Join(",", Logic.Order(f2.Items, Sort.Mine, T(""), ids.ToList()).Select(i => i.Plain));
        Check(Mine() == "alpha,Alpha lamp,Beta" && Mine(ix.Id, "R-gone", iy.Id) == "Beta,alpha,Alpha lamp" && Mine(iz.Id, iz.Id) == "Alpha lamp,alpha,Beta", "own item order, unknown items last, oldest first");
        string Put(string[] moving, string before) => string.Join("", Logic.PlaceIn(new[] { "a", "b", "c", "d" }, moving, before));
        Check(Put(new[] { "d" }, "a") == "dabc" && Put(new[] { "a" }, null) == "bcda" && Put(new[] { "c", "a" }, "d") == "bcad" && Put(new[] { "x" }, "b") == "axbcd" && Put(new[] { "b" }, "gone") == "acdb", "dropping items in a place");
        var line = new List<Item> { iy, iz, ix };
        Check(Logic.Anchor(line, 0, new[] { iy }) == iz.Id && Logic.Anchor(line, 1, new[] { iz, ix }) == null && Logic.Anchor(line, 3, new[] { iy }) == null && Logic.Anchor(line, 2, new[] { iy }) == ix.Id, "the item to drop in front of is never one being moved");
        var edit = new Edit("U-me", "R-1", "Inventory", @"Inventory\B", "old", "new");
        Check(edit.Back() == new Edit("U-me", "R-1", @"Inventory\B", "Inventory", "new", "old") && edit.Back().Back() == edit, "undo is the exact opposite");

        // What may not be done
        Folder G(string n, string owner = "U-me", bool link = false, Folder up = null) { var g = new Folder { Parent = up, Owner = owner, Path = "Inventory\\" + n, Link = link, Loaded = true }; g.Rename(n); return g; }
        var home = G("Home"); home.Items.Add(new Item(R("thing", home.Path), home)); var things = home.Items;
        var shared = G("Shared", link: true); var beyond = G("Beyond", up: shared); beyond.Items.Add(new Item(R("theirs", beyond.Path), beyond));
        var unread = G("Unread"); unread.Loaded = false; var broken = G("Broken"); broken.Stale = true; var lost = G("Lost"); lost.Gone = true;
        Check(Logic.WhyNot(things, G("Away")) == null, "an item may go to another folder of yours");
        Check(new[] { shared, beyond, unread, broken, lost, G("Group", "G-them") }.All(g => Logic.WhyNot(things, g) != null), "not into links, unread or vanished folders, or another owner's");
        Check(Logic.WhyNot(beyond.Items, G("Away")) != null, "not out of a folder seen through a link");
        Check(Logic.BadFolderName("Fine name", new[] { "Other" }) == null && new[] { "", "  ", "a/b", @"a\b", "a:b", "a?", "Other", new string('x', 257) }.All(n => Logic.BadFolderName(n, new[] { "Other" }) != null), "folder names");
        Check(Logic.BadItemName("<color=red>a/b?</color>") == null && Logic.BadItemName(" ") != null, "item names");

        // Folders: what may not be done
        var root2 = new Folder { Owner = "U-me", Path = "Inventory", Loaded = true }; root2.Rename("Inventory");
        Folder In(Folder up, string n, bool link = false) { var g = new Folder { Parent = up, Owner = "U-me", Path = up.Path + "\\" + n, Link = link, Loaded = true }; g.Rename(n); up.Subs.Add(g); return g; }
        var hats = In(root2, "Hats"); var red = In(hats, "Red"); var box2 = In(root2, "Box"); var hats2 = In(box2, "Hats"); var lnk = In(root2, "Friend", true); var far = In(lnk, "Far"); var bag = In(root2, "Bag");
        Check(Logic.WhyNot(hats, bag, "Hats") == null && Logic.WhyNot(hats, root2, "Caps") == null && Logic.WhyNot(red, root2, "Red") == null && Logic.WhyNot(lnk, bag, "Friend") == null, "folders and links may move and get another name");
        Check(Logic.WhyNot(hats, hats, "Hats") != null && Logic.WhyNot(hats, red, "Hats") != null, "not into itself");
        Check(Logic.WhyNot(hats, box2, "Hats") != null && Logic.WhyNot(hats, root2, "Bag") != null, "not where that name is taken");
        Check(Logic.WhyNot(root2, bag, "x") != null && Logic.WhyNot(hats, lnk, "Hats") != null && Logic.WhyNot(hats, far, "Hats") != null && Logic.WhyNot(far, bag, "Far") != null && Logic.WhyNot(hats, G("Theirs", "G-them"), "Hats") != null, "not the top folder, through links or to another owner");
        red.Stale = true; Check(Logic.WhyNot(hats, bag, "Hats") != null, "not if something inside could not be read"); red.Stale = false;
        red.Moving = true; Check(Logic.WhyNot(hats, bag, "Hats") != null && Logic.WhyNot(bag, red, "Bag") != null && !red.CanChange && hats.CanChange, "a folder being moved is locked"); red.Moving = false;
        Check(Logic.Inside(@"Inventory\Hats\Red", @"Inventory\Hats") && !Logic.Inside(@"Inventory\Hats2", @"Inventory\Hats") && Logic.Split(@"Inventory\Hats\Red") == (@"Inventory\Hats", "Red") && Logic.Swap(@"Inventory\Hats\Red", @"Inventory\Hats", @"Inventory\Bag\Caps") == @"Inventory\Bag\Caps\Red", "folder paths");
        Check(string.Join(",", Logic.Renamed(new() { "a", "b", "c" }, "b", "x")) == "a,x,b,c" && string.Join(",", Logic.Renamed(new() { "a", "x", "b" }, "x", "b")) == "a,b,x", "a renamed folder keeps its place, there and back");
        Check(Logic.PhotoPath("Photos/%year%", @"Inventory\Photos", @"Inventory\Media\Pics") is { sure: true, setting: @"Media\Pics\%year%" } && Logic.PhotoPath("Photos", @"Inventory\Hats", @"Inventory\x") == null && Logic.PhotoPath(null, @"Inventory\Photos", @"Inventory\x") == null && Logic.PhotoPath("Photos", @"Inventory\Photos\Old", @"Inventory\x") == null && Logic.PhotoPath(@"Photos\%year%-%month%", @"Inventory\Photos\2026-12", @"Inventory\x") is { sure: false }, "the photo folder setting");
        Closing(); Unfinished(); FolderMoves(); TwoPcs();
        Orders();
        Syncing();

        // The same item object stays when its folder is read again, with the newer record in it
        var f3 = new Folder { Path = "Inventory", Owner = "U-me" }; var r1 = R("One", "Inventory"); f3.Fill(Array.Empty<Sub>(), new[] { r1 }); var it = f3.Items[0]; it.Size = 9;
        var r2 = R("One renamed", "Inventory"); r2.RecordId = r1.RecordId; f3.Fill(Array.Empty<Sub>(), new[] { r2 });
        Check(f3.Items[0] == it && it.Plain == "One renamed" && it.Record == r2 && it.Size == 9, "an item stays itself when read again");

        // Layout: nothing overlaps, and every place that can be seen is asked for
        foreach (bool list in new[] { false, true })
            foreach (int look in new[] { 1, 2, 3, 4, 5 }) foreach (float w in new[] { 1490f, 1831f, 640f })
                foreach (int items in new[] { 0, 1, 15, 1003 })
                    foreach (int folders in new[] { 0, 1, 6, 130 })
                    {
                        var p = new Plan(w, folders, items, list, look);
                        var boxes = Enumerable.Range(0, folders).Select(p.FolderAt).Concat(Enumerable.Range(0, items).Select(p.ItemAt)).ToList();
                        bool ok = boxes.All(r => r.x >= -0.01f && r.x + r.w <= w + 0.01f && r.y >= 0 && r.y + r.h <= p.Height + 0.01f);
                        for (int i = 1; i < boxes.Count && ok; i++) for (int j = Math.Max(0, i - 25); j < i; j++) ok &= !(boxes[i].x < boxes[j].x + boxes[j].w - 0.01f && boxes[j].x < boxes[i].x + boxes[i].w - 0.01f && boxes[i].y < boxes[j].y + boxes[j].h - 0.01f && boxes[j].y < boxes[i].y + boxes[i].h - 0.01f);
                        for (float top = 0; top < p.Height && ok; top += 311)
                        {
                            var (a, c) = p.ItemsIn(top, top + 720); var (d, e) = p.FoldersIn(top, top + 720);
                            ok &= c - a <= 190;
                            for (int i = 0; i < items; i++) { var r = p.ItemAt(i); if (r.y < top + 720 && r.y + r.h > top) ok &= i >= a && i < c; }
                            for (int i = 0; i < folders; i++) { var r = p.FolderAt(i); if (r.y < top + 720 && r.y + r.h > top) ok &= i >= d && i < e; }
                        }
                        // Dropping: each item is found where it is drawn, and the gap left and right of it is in front of and behind it
                        for (int i = 0; i < Math.Min(items, 40) && ok; i++)
                        {
                            var r = p.ItemAt(i);
                            ok &= p.ItemUnder(r.x + r.w / 2, r.y + r.h / 2) == i && p.FolderUnder(r.x + r.w / 2, r.y + r.h / 2) == -1;
                            var g1 = list ? p.Gap(r.x + 5, r.y + r.h * 0.2f) : p.Gap(r.x + r.w * 0.2f, r.y + r.h / 2);
                            var g2 = list ? p.Gap(r.x + 5, r.y + r.h * 0.8f) : p.Gap(r.x + r.w * 0.8f, r.y + r.h / 2);
                            ok &= g1.at == i && g2.at == i + 1 && g1.y >= 0 && g2.x >= 0 && g2.x + g2.w <= w + 0.01f;
                        }
                        for (int i = 0; i < folders && ok; i++) { var r = p.FolderAt(i); ok &= p.FolderUnder(r.x + 3, r.y + 3) == i; }
                        ok &= p.Gap(-50, -500).at == 0 && p.Gap(w + 500, p.Height + 500).at == items;
                        if (!ok) Check(false, $"layout {(list ? "list" : "tiles")} size {look}, width {w}, {folders} folders, {items} items");
                    }
        Check(true, "layouts tried");
        Check(new Plan(1490, 25, 28, false, 3).Height <= 720, "28 items and 25 folders fit on one screen at the middle size");
        Check(Enumerable.Range(1, 4).All(z => new Plan(1490, 25, 200, false, z).Height < new Plan(1490, 25, 200, false, z + 1).Height && new Plan(1490, 25, 200, true, z).Height < new Plan(1490, 25, 200, true, z + 1).Height), "every size shows more than the next one");

        // Folder order
        Folder F(string n, bool link, int day) { var f = new Folder { Link = link, Made = new DateTime(2026, 1, day) }; f.Rename(n); return f; }
        var some = new List<Folder> { F("b", false, 1), F("Shared a", true, 2), F("A", false, 3), F("shared c", true, 4), F("c", false, 5) };
        string Ar(FolderOrder o, SharedPlace sp, params string[] mine) => string.Join(",", Logic.Arrange(some, o, sp, mine.ToList()).Select(f => f.Plain));
        Check(Ar(FolderOrder.AtoZ, SharedPlace.Mixed) == "A,b,c,Shared a,shared c" && Ar(FolderOrder.AtoZ, SharedPlace.Top) == "Shared a,shared c,A,b,c" && Ar(FolderOrder.ZtoA, SharedPlace.Bottom) == "c,b,A,shared c,Shared a", "folders by name, shared ones apart");
        Check(Ar(FolderOrder.NewestFirst, SharedPlace.Mixed) == "c,shared c,A,Shared a,b" && Ar(FolderOrder.OldestFirst, SharedPlace.Bottom) == "b,A,c,Shared a,shared c", "folders by date");
        Check(Ar(FolderOrder.Mine, SharedPlace.Mixed, "c", "link:shared c", "b") == "c,shared c,b,A,Shared a" && Ar(FolderOrder.Mine, SharedPlace.Bottom, "c", "link:shared c", "b") == "c,b,A,shared c,Shared a", "own order, new folders last");
        var row = Logic.Arrange(some, FolderOrder.AtoZ, SharedPlace.Bottom, null);    // A b c | Shared a, shared c
        Check(string.Join(",", Logic.Moved(row, row[0], 3)) == "b,c,A,link:Shared a,link:shared c" && string.Join(",", Logic.Moved(row, row[2], 0)) == "c,A,b,link:Shared a,link:shared c" && string.Join(",", Logic.Moved(row, row[1], 1)) == string.Join(",", Logic.Moved(row, row[1], 2)), "dropping a folder");
        Check(Logic.Landing(row, row[0], 5, SharedPlace.Bottom) == 3 && Logic.Landing(row, row[4], 0, SharedPlace.Bottom) == 3 && Logic.Landing(row, row[0], 5, SharedPlace.Mixed) == 5, "a folder stays on its own side");
        Console.WriteLine(bad == 0 ? "ALL PASSED" : bad + " FAILED");
        return bad;
    }

    // ---- your own orders: one book on this PC, one in the account ----

    static void Orders()
    {
        const string Home = @"U-me/Inventory", Hats = @"U-me/Inventory\Hats";
        List<string> L(params string[] x) => x.ToList();
        string S(OrderBook b, bool folders, string key) => b.Get(folders, key) is { } l ? string.Join(",", l) : "-";
        OrderBook Copy(OrderBook b) => OrderBook.Read(b.Write());

        var a = new OrderBook();
        a.Set(false, Home, L("a \"b\"", "ü", "😀"), 100); a.Set(true, Home, L("x", "link:y"), 100);
        Check(S(Copy(a), false, Home) == "a \"b\",ü,😀" && S(Copy(a), true, Home) == "x,link:y" && Copy(a).Same(a) && a.Count == 2, "orders are saved and read back");
        Check(new[] { "", null, "rubbish{", "[]", "{}", "{\"version\":2,\"items\":{}}", "null", "5" }.All(t => OrderBook.Read(t) == null), "no order book, or one of a later version, is left alone");
        Check(OrderBook.Read("{\"version\":1,\"items\":{\"k\":null,\"l\":{\"ids\":[null],\"time\":3},\"m\":{\"ids\":[\"q\"],\"time\":3}}}") is { } odd && S(odd, false, "m") == "q" && odd.Count == 1, "damaged entries are skipped");
        Check(!Copy(a).Merge(a) && !a.Merge(new OrderBook()) && new OrderBook().Merge(a), "putting the same thing together changes nothing");

        // Two PCs changed different folders, then the same one
        var b = Copy(a);
        a.Set(false, Hats, L("1", "2"), 200); b.Set(true, Hats, L("r"), 210); b.Set(false, Home, L("ü", "a"), 220); a.Set(false, Home, L("late"), 230);
        var ab = Copy(a); ab.Merge(b); var ba = Copy(b); ba.Merge(a);
        Check(ab.Same(ba) && S(ab, false, Hats) == "1,2" && S(ab, true, Hats) == "r" && S(ab, false, Home) == "late", "two PCs: nothing is lost, the newest order of a folder counts");
        var c = new OrderBook(); c.Set(false, Home, L("1"), 5); var d = new OrderBook(); d.Set(false, Home, L("2"), 5);
        var cd = Copy(c); cd.Merge(d); var dc = Copy(d); dc.Merge(c);
        Check(cd.Same(dc), "made in the same moment: every PC picks the same one");
        var ahead = new OrderBook(); ahead.Set(false, Home, L("far"), 9_000_000); ahead.Set(false, Home, L("now"), 300);
        Check(S(ahead, false, Home) == "now" && ahead.Merge(a) && S(ahead, false, Home) == "now", "a clock that is wrong does not block later changes");

        // Folders that move, get another name or go away
        var m = new OrderBook();
        foreach (var (k, v) in new[] { (Hats, "a"), (Hats + @"\Red", "b"), (@"U-me/Inventory\Hats2", "c"), (@"G-x/Inventory\Hats", "d") }) { m.Set(false, k, L(v), 10); m.Set(true, k, L("f" + v), 10); }
        var old = Copy(m);
        Check(m.Rekey("U-me", @"Inventory\Hats", @"Inventory\Bag\Caps", 20) && S(m, false, @"U-me/Inventory\Bag\Caps\Red") == "b" && S(m, true, @"U-me/Inventory\Bag\Caps") == "fa" && S(m, false, Hats) == "-" && S(m, false, @"U-me/Inventory\Hats2") == "c" && S(m, true, @"G-x/Inventory\Hats") == "fd" && m.Count == 8, "orders follow a folder");
        Check(!m.Rekey("U-me", @"Inventory\None", @"Inventory\x", 21), "a folder without an order changes nothing");
        Check(m.Merge(old) == false && S(m, false, Hats) == "-", "an old copy does not bring the old place back");
        m.Rekey("U-me", @"Inventory\Bag\Caps", @"Inventory\Hats", 30);
        Check(S(m, false, Hats) == "a" && S(m, false, Hats + @"\Red") == "b" && S(m, false, @"U-me/Inventory\Bag\Caps") == "-", "and back again");
        Check(m.Forget("U-me", @"Inventory\Hats", 40) && S(m, false, Hats + @"\Red") == "-" && S(m, false, @"U-me/Inventory\Hats2") == "c" && !m.Forget("U-me", @"Inventory\Hats", 41), "a deleted folder is forgotten");
        m.Tidy(40 + 181L * 24 * 3600 * 1000); Check(m.Count == 4 && Copy(m).Same(m) && !m.Write().Contains("Caps"), "removed orders are let go of after half a year");
        m.Set(false, "U-me/nothing", null, 50); Check(!m.Write().Contains("nothing"), "removing what is not there leaves no trace");

        // From version 0.4
        var items = Logic.ReadOrders("{\"U-me/Inventory\":[\"R-1\",\"R-2\"],\"U-else/Inventory\":[\"R-3\"],\"G-x/Inventory\":[\"R-4\"]}");
        var from = OrderBook.FromOld(items, Logic.ReadOrders("{\"U-me/Inventory\":[\"Hats\"]}"), "U-me", 77);
        Check(S(from, false, Home) == "R-1,R-2" && S(from, true, Home) == "Hats" && S(from, false, "G-x/Inventory") == "R-4" && from.Count == 3 && Logic.ReadOrders("rubbish{").Count == 0 && Logic.ReadOrders("").Count == 0, "the orders of version 0.4 are taken over, without those of another account");
        var big = new OrderBook(); for (int i = 0; i < 100; i++) big.Set(false, @"U-me/Inventory\F" + i, Enumerable.Range(0, 100).Select(n => "R-01a0dfd3-2e63-7bf9-9c2d-" + n).ToList(), i);
        Check(big.Write().Length < 600_000 && Copy(big).Same(big), $"ten thousand items in your own order take {big.Write().Length / 1024} KB");
    }

    // ---- the Sync tab and the exit screen ----

    static void Syncing()
    {
        Upload U(string id, bool ok, string raw = "") => new(new DateTime(2026, 1, 1), "U-me", id, "n" + id, "object", "Inventory", ok, raw);
        var h = new UploadHistory();
        h.Add(U("a", false, "Conflict")); h.Add(U("b", false, "x")); h.Add(U("b", false, "y")); h.Add(U("c", true));
        Check(h.All.Count == 4 && h.All[0].Id == "c" && h.Failed.Count == 2 && h.Failed.Single(f => f.Id == "b").Raw == "y", "history: newest first, each failed item once with its last reason");
        for (int i = 0; i < 100; i++) h.Add(U("s" + i, true));
        Check(h.All.Count == UploadHistory.Max && h.Failed.Count == 2, "history: failures are kept however much is uploaded after them");
        h.Add(U("a", true)); h.Settle("U-me", "b"); Check(h.Failed.Count == 0, "history: a later success clears a failure");
        h.Add(U("a", false)); h.Clear(); Check(h.All.Count == 0 && h.Failed.Count == 0, "history: empty for another account");
        Parallel.For(0, 4000, i => { h.Add(U("p" + i % 7, i % 3 == 0)); _ = h.All.Count + h.Failed.Count; }); Check(h.All.Count == UploadHistory.Max, "history: many at the same time");

        string R(string raw) => SyncLogic.Reason(raw);
        Check(SyncLogic.Reason("Conflict", true).StartsWith("Solved since: ") && !SyncLogic.Reason("Conflict", true).Contains("Trying again") && SyncLogic.Reason("Conflict").EndsWith("will not fix this"), "a conflict that solved itself does not say it cannot be fixed");
        Check(R("Conflict").Contains("Trying again will not") && !SyncLogic.CanRetry("Conflict") && SyncLogic.CanRetry("anything else"), "a conflict is explained and not tried again");
        Check(R("UpsertResult State: Forbidden\nContent:\nNo room left") == "The cloud refused it: Forbidden No room left" && R("Couldn't upload asset 01ab: BadRequest - Too big") == "A file could not be uploaded: BadRequest - Too big" && R("Record preprocessing failed. PreprocessId: 1, RecordId:R-1, Fail Reason: Quota") == "The cloud refused it: Quota" && R("Could not locate main asset: local://x") == "A file it needs is missing on this PC" && R(null) == "No reason given" && R("Something\n new") == "Something new" && R(new string('x', 900)).Length <= 200, "reasons in plain words");
        Check(SyncLogic.Kind("object") == "Item" && SyncLogic.Kind("world") == "World" && SyncLogic.Kind("odd") == "Odd" && SyncLogic.Kind(null) == "" && SyncLogic.Where(@"Inventory\<b>Hats</b>") == "Inventory › Hats" && SyncLogic.Where(null) == "" && SyncLogic.Line("a", "", null, "b") == "a  ·  b" && SyncLogic.Bytes(0) == "0 B" && SyncLogic.Bytes(13421772800) == "12.5 GB", "short texts");
        Check(SyncLogic.Progress(0.433f, 1 << 20, 2 << 20, 1, 5) == "43%  ·  1 MB of 2 MB  ·  1 of 5 files" && SyncLogic.Progress(7f, 0, 0, 0, 0) == "100%" && SyncLogic.Progress(0, 0, 0, 0, 1) == "0%  ·  0 of 1 file", "progress of an upload");

        Stored T(string id, params (string, long)[] files) => new("U-me", id, id, "object", "Inventory", files.ToList());
        var (all, total) = SyncLogic.Sum(new[] { T("small", ("a", 10)), T("big", ("b", 50), ("b", 50), ("s", 1000)), T("other", ("s", 1000), ("c", 7)), T("none") });
        string Show(string id) => all.Single(u => u.What.Id == id) is var u ? u.Frees + "/" + u.Total : "";
        Check(total == 1067 && Show("big") == "50/1050" && Show("other") == "7/1007" && Show("small") == "10/10" && Show("none") == "0/0" && string.Join(",", all.Select(u => u.What.Id)) == "big,small,other,none", "storage: shared files free nothing, each file is counted once");
        Check(SyncLogic.Sum(Array.Empty<Stored>()).total == 0, "storage: nothing there");

        Rec Q(string name, string path = null, string type = "object") => new() { Name = name, Path = path, RecordType = type, RecordId = "R-" + name, OwnerId = "U-me" };
        string text = SyncLogic.ExitText(new() { (Q("<size=900%>Lamp</size>", @"Inventory\Hats"), "43%", "Uploading <assets>") }, Enumerable.Range(0, 9).Select(i => Q("w" + i, null, "world")).ToList(), 6, true);
        Check(text.Contains("Lamp<alpha=#AA>  ·  Item in Inventory › Hats") && !text.Contains("900%") && text.Contains("Uploading <noparse><</noparse>assets>") && text.Contains("w5") && !text.Contains("w6") && text.Contains("and 3 more") && text.Contains("quit now"), "exit screen: names, progress and what waits");
        Check(System.Text.RegularExpressions.Regex.Matches(text, "<size").Count == System.Text.RegularExpressions.Regex.Matches(text, "</size").Count, "exit screen: every size is closed again");
        Check(!System.Text.RegularExpressions.Regex.Replace(text, "<size=(10|24)%><br></size>", "").Contains("<br>"), "exit screen: line breaks never stretch the line before them");
        Check(SyncLogic.ExitText(new(), new() { new Rec { Name = "U-me Settings", RecordId = "R-SettingsData", RecordType = "object" } }, 3, true).Contains("Your Resonite settings</size>"), "exit screen: the settings are called by a name that says something");
        string none = SyncLogic.ExitText(new(), new() { Q("w") }, 0, false); Check(!none.Contains("Waiting") && none.Contains("log out now"), "exit screen: the list can be off, and it says so when logging out");
    }

    // ---- closing the game ----

    static void Closing()
    {
        // One step per half second. "At" says for each moment what is going on; gives back when the game closed and from when to when it warned
        (double closed, double from, double to) Run(Func<double, (bool ready, bool busy, bool off, bool left, int uploads, float progress)> at)
        {
            var w = new ExitWatch(); var start = new DateTime(2027, 1, 1); double from = -1, to = -1;
            for (double t = 0; t < 300; t += 0.5)
            {
                var (ready, busy, off, left, uploads, progress) = at(t);
                bool hold = w.Step(start.AddSeconds(t), ready, busy, off, left, (uploads, progress, 0));
                if (w.Warn) { if (from < 0) from = t; to = t; }
                if (ready && !hold && uploads == 0) return (t, from, to);
            }
            return (-1, from, to);
        }
        Check(Run(t => (true, false, false, false, 0, 0)) == (0, -1, -1), "closing: nothing to save, closes at once without a warning");
        Check(Run(t => (true, t < 20, false, t < 20, t < 20 ? 1 : 0, (float)t)) == (20, -1, -1), "closing: a long upload that gets on is waited for, no warning");
        var none = Run(t => (true, true && t < 1, true, true, 0, 0)); Check(none == (ExitWatch.Read, 0, ExitWatch.Read), "closing: no connection: warns at once, long enough to read, then closes: " + none);
        var stuck = Run(t => (true, false, false, true, t < 90 ? 1 : 0, 0)); Check(stuck.closed == 90 && stuck.from is > 8 and < 10 && stuck.to == 90, "closing: an upload that is stuck: warned after a few seconds until the end, no extra waiting: " + stuck);
        var bad = Run(t => (true, true, false, true, t % 20 < 10 ? 1 : 0, 0)); Check(bad.closed is > 60 and < 250 && bad.from is > 8 and < 10, "closing: a connection that keeps failing: closes in the end although there is more to save: " + bad);
        var long1 = Run(t => (true, t < 280, false, t < 280, t < 280 ? 1 : 0, t < 12 ? 0 : (float)t)); Check(long1.closed == 280 && long1.to < 20, "closing: one short loss, then a long upload that gets on: waited for to the end: " + long1);
        var late = Run(t => (true, t < 5, false, true, 0, 0)); Check(late.from == 5 && late.closed == 15, "closing: something is left that nobody works on: warned before it closes: " + late);
        var spotty = Run(t => (true, t < 40, false, t < 40, t < 40 ? 1 : 0, t < 15 ? 0 : (float)t)); Check(spotty.closed == 40 && spotty.from is > 8 and < 10 && spotty.to < 25, "closing: the connection comes back: the warning goes, all is saved: " + spotty);
        Check(Run(t => (t >= 3, false, false, t < 30, 0, 0)) is { closed: 13, from: 3 }, "closing: no warning while worlds are still being saved");
        string x = SyncLogic.ExitWarning(true), o = SyncLogic.ExitWarning(false);
        Check(x.Contains("will close anyway") && x.Contains("Start Resonite once while you are online") && o.Contains("logged out anyway") && System.Text.RegularExpressions.Regex.Matches(x, "<(size|color)").Count == System.Text.RegularExpressions.Regex.Matches(x, "</(size|color)").Count, "closing: the warning says what to do");
        Check(SyncLogic.Passing("Exception during sync.") && SyncLogic.Passing("0 - ") && SyncLogic.Passing("ServiceUnavailable - x") && !SyncLogic.Passing("Conflict") && !SyncLogic.Passing("Forbidden - 10 items") && !SyncLogic.Passing(null), "which failures are about the connection");
    }

    // ---- the list of unfinished changes: the game is killed at random moments, again and again, and a second PC interferes ----

    static void Unfinished()
    {
        var w = new WishList(); Spot S(string p, string n = "n") => new(p, n);
        w.Add("U", "1", S("A"), S("B")); w.Add("U", "1", S("B"), S("C", "new"));
        Check(w.All.Count == 1 && w.All[0].Path == "C" && w.All[0].Name == "new" && w.Idle("U").Count == 0, "unfinished: two changes of one item are one wish");
        Check(!w.Settle("U", "1") && w.All.Count == 1 && w.Settle("U", "1") && w.All.Count == 0, "unfinished: off the list only when the last change has ended");
        w.Add("U", "1", S("A"), S("B")); w.Add("G", "1", S("A"), S("B"), gone: true); var read = WishList.Read(w.Write());
        Check(read != null && read.Idle("U").Count == 1 && read.Idle("G").Single().Gone && !w.Settle("U", "2"), "unfinished: read back from the file, by account");
        Check(WishList.Read("") == null && WishList.Read("[{\"Owner\"") == null && WishList.Read("\0\0\0") == null && WishList.Read("null")!.All.Count == 0 && WishList.Read("[null,{\"Owner\":\"U\"}]")!.All.Count == 0, "unfinished: damaged, empty and half files");
        var wish = read.Idle("U")[0];
        Check(WishList.Judge(wish, S("B")) == Left.Done && WishList.Judge(wish, S("A")) == Left.ToDo && WishList.Judge(wish, S("X")) == Left.Elsewhere && WishList.Judge(wish, S("A", "other")) == Left.Elsewhere, "unfinished: moved elsewhere by another PC is left alone");

        bool alone = true, two = true;
        int kills = 0, carried = 0;
        for (int seed = 0; seed < 4000; seed++)
        {
            var rnd = new Random(seed); bool other = seed % 2 == 1;
            var paths = new[] { "A", "B", "C", "D" }; string[] ids = { "1", "2", "3", "4", "5" };
            var cloud = ids.ToDictionary(i => i, i => S("A")); var page = new Dictionary<string, Spot>(cloud); var touched = new HashSet<string>();
            var list = new WishList(); string disk = list.Write(); var queue = new Queue<(string id, Spot from, Spot to, bool gone)>();
            void Act(string id, Spot to, bool gone) { list.Add("U", id, page[id], to, gone); disk = list.Write(); queue.Enqueue((id, page[id], to, gone)); if (gone) page.Remove(id); else page[id] = to; }
            void Work()
            {
                var (id, from, to, gone) = queue.Dequeue();
                bool there = cloud.TryGetValue(id, out var now);
                if (gone) cloud.Remove(id); else if (there && (now == from || now == to)) cloud[id] = to; else if (there) { if (page.ContainsKey(id)) page[id] = now; } else page.Remove(id);    // as the page does it: what you deleted meanwhile does not come back
                if (rnd.Next(12) == 0) { Kill(); return; }    // the cloud has it, but the game died before it could note that
                if (list.Settle("U", id)) disk = list.Write();
            }
            void Kill()
            {
                kills++; queue.Clear(); page = new(cloud); list = WishList.Read(disk)!;
                foreach (var left in list.Idle("U"))
                {
                    var what = cloud.TryGetValue(left.Id, out var now) ? WishList.Judge(left, now) : Left.Done;
                    if (what != Left.ToDo) { list.Drop(left); disk = list.Write(); continue; }
                    carried++; Act(left.Id, new(left.Path, left.Name), left.Gone);
                }
            }
            var shown = new Dictionary<string, Spot>(page);
            for (int n = 0; n < 60; n++)
            {
                int what = rnd.Next(20);
                if (what < 10 && page.Count > 0) { string id = page.Keys.ElementAt(rnd.Next(page.Count)); bool gone = rnd.Next(25) == 0; Act(id, gone ? page[id] : S(paths[rnd.Next(4)], rnd.Next(4) == 0 ? "n" + rnd.Next(3) : page[id].Name), gone); if (gone) shown.Remove(id); else shown[id] = page[id]; }
                else if (what < 17) { if (queue.Count > 0) Work(); }
                else if (what < 18) Kill();
                else if (other && cloud.Count > 0) { string id = cloud.Keys.ElementAt(rnd.Next(cloud.Count)); cloud[id] = S(paths[rnd.Next(4)]); touched.Add(id); }
            }
            while (queue.Count > 0) Work();
            foreach (var id in ids.Where(i => !touched.Contains(i)))
            {
                bool same = shown.TryGetValue(id, out var want) ? cloud.TryGetValue(id, out var have) && have == want : !cloud.ContainsKey(id);
                if (other) two &= same; else alone &= same;
            }
            if (other && two && !touched.All(i => cloud.ContainsKey(i) || !shown.ContainsKey(i))) Console.WriteLine($"BAD  seed {seed}: lost " + string.Join(",", touched.Where(i => !cloud.ContainsKey(i) && shown.ContainsKey(i))));
            if (other && two && list.All.Count > 0) Console.WriteLine($"BAD  seed {seed}: left on the list");
            if (other) two &= touched.All(i => cloud.ContainsKey(i) || !shown.ContainsKey(i)) && list.All.Count == 0; else alone &= list.All.Count == 0;
        }
        Check(alone, $"unfinished: {kills:N0} kills, {carried:N0} changes carried on: the cloud always ends up as the page showed it");
        Check(two, "unfinished: with a second PC moving things, nothing is lost and what it left alone is as shown");
    }

    // ---- a pretend cloud: every folder move is broken off at every possible moment, then carried on or put back ----

    sealed class Broken : Exception { }

    sealed class Pretend : ICloudFolders
    {
        public Dictionary<string, Rec> All = new();
        public int BreakAt = int.MaxValue, Calls, Lag;
        public string AddLate;
        public bool AfterWrite, Adopt;
        public HashSet<string> SavedHere = new();
        public bool Ours(string id) => Adopt || SavedHere.Contains(id);
        void Step() { if (++Calls == BreakAt) throw new Broken(); }
        public string Id(string path, string name) => "R-" + path + name;    // as the game does it: no gap
        public void Folder(string path, string name) => All[Id(path, name)] = new Rec { OwnerId = "U-me", RecordId = Id(path, name), RecordType = "directory", Path = path, Name = name };
        public void Thing(string id, string path, string type = "object") => All[id] = new Rec { OwnerId = "U-me", RecordId = id, RecordType = type, Path = path, Name = "n" + id };
        public Task<List<Rec>> List(string path) { Step(); return Task.FromResult(All.Values.Where(r => r.Path == path).ToList()); }
        public Task<Rec> Get(string id) { Step(); return Task.FromResult(All.GetValueOrDefault(id)); }
        public Task Make(string path, string name, Rec like) { if (!AfterWrite) Step(); Orphans(path); Folder(path, name); if (AfterWrite) Step(); return Task.CompletedTask; }
        void Orphans(string path) { if (path != "Inventory" && !All.Values.Any(r => r.RecordType == "directory" && r.Path + "\\" + r.Name == path)) throw new Exception("ORPHAN in " + path); }
        public Task<List<string>> Move(List<Edit> edits)
        {
            foreach (var e in edits) { if (!AfterWrite) Step(); Orphans(e.To); var r = All[e.Id]; if (r.Path != e.From && r.Path != e.To) throw new Exception("LOST TRACK"); All[e.Id] = new Rec { OwnerId = r.OwnerId, RecordId = r.RecordId, RecordType = r.RecordType, Path = e.To, Name = r.Name }; if (AfterWrite) Step(); }
            return Task.FromResult(new List<string>());
        }
        public Task Delete(Rec f)
        {
            if (!AfterWrite) Step();
            if (All.Values.Any(r => r.Path == f.Path + "\\" + f.Name)) throw new Exception("DELETED A FULL FOLDER");
            All.Remove(f.RecordId); if (AfterWrite) Step(); return Task.CompletedTask;
        }
        public Task Quiet() { Step(); if (AddLate != null) { Thing("late", AddLate); AddLate = null; } return Task.CompletedTask; }
        public Task Wait(int ms) => Task.CompletedTask;
        public string Picture => string.Join("\n", All.Values.Select(r => r.RecordType + " " + r.Path + "\\" + r.Name).OrderBy(x => x, StringComparer.Ordinal));
    }

    static Pretend World()
    {
        var c = new Pretend();
        foreach (var (p, n) in new[] { ("Inventory", "Hats"), (@"Inventory\Hats", "Red"), (@"Inventory\Hats\Red", "Dark"), (@"Inventory\Hats", "Blue"), ("Inventory", "Bag"), ("Inventory", "Hats2") }) c.Folder(p, n);
        for (int i = 0; i < 45; i++) c.Thing("a" + i, @"Inventory\Hats");
        c.Thing("b", @"Inventory\Hats\Red\Dark"); c.Thing("l", @"Inventory\Hats\Red", "link"); c.Thing("o", @"Inventory\Hats2"); c.Thing("t", "Inventory");
        return c;
    }

    /// <summary>One try. Null = done; "broken" = broke off; else why it was refused. The job is changed the way the file would be.</summary>
    static string Try(Pretend c, ref Job job)
    {
        var now = job;
        try { FolderMove.Run(job, c, () => now = now with { Begun = true }).GetAwaiter().GetResult(); return null; }
        catch (Broken) { return "broken"; }
        catch (Refused x) { return x.Message; }
        finally { job = now; }
    }

    // ---- two PCs on one account, moving folders at the same moment: their steps are shuffled into each other ----

    sealed class Turns
    {
        public readonly List<TaskCompletionSource> Waiting = new();
        public Task Next() { var t = new TaskCompletionSource(); Waiting.Add(t); return t.Task; }
    }

    /// <summary>One PC's view of the shared cloud. As the real one: nothing stops it from deleting a folder into which the other has just put something.</summary>
    sealed class Twin : ICloudFolders
    {
        readonly Pretend _c; readonly Turns _t;
        public Twin(Pretend c, Turns t) { _c = c; _t = t; }
        public bool Adopt;
        public bool Ours(string id) => Adopt;
        public string Id(string path, string name) => _c.Id(path, name);
        public async Task<List<Rec>> List(string path) { await _t.Next(); return _c.All.Values.Where(r => r.Path == path).ToList(); }
        public async Task<Rec> Get(string id) { await _t.Next(); return _c.All.GetValueOrDefault(id); }
        public async Task Make(string path, string name, Rec like) { await _t.Next(); if (!_c.All.ContainsKey(Id(path, name))) _c.Folder(path, name); }
        public async Task<List<string>> Move(List<Edit> edits)
        {
            var failed = new List<string>();
            foreach (var e in edits)
            {
                await _t.Next();
                if (!_c.All.TryGetValue(e.Id, out var r)) { failed.Add("it does not exist any more"); continue; }
                if (r.Path != e.From && r.Path != e.To) { failed.Add("it was moved somewhere else"); continue; }
                _c.Thing(e.Id, e.To, r.RecordType);
            }
            return failed;
        }
        public async Task Delete(Rec f)
        {
            await _t.Next(); if (!_c.All.TryGetValue(f.RecordId, out var now) || now.RecordType != "directory") return;
            if (now.Path != f.Path || now.Name != f.Name) throw new Exception("the old folder was changed meanwhile");
            await _t.Next(); _c.All.Remove(f.RecordId);
        }
        public Task Quiet() => Task.CompletedTask;
        public Task Wait(int ms) => _t.Next();
    }

    static void TwoPcs()
    {
        int lost = 0, astray = 0, done = 0, stopped = 0, refused = 0, first = -1; string example = null;
        int runs = int.TryParse(Environment.GetEnvironmentVariable("RUNS"), out int many) ? many : 6000;
        for (int seed = 0; seed < runs; seed++)
        {
            var rnd = new Random(seed); var c = new Pretend(); var turns = new Turns();
            foreach (var (p, n) in new[] { ("Inventory", "A"), ("Inventory", "B"), ("Inventory", "C"), (@"Inventory\A", "D"), (@"Inventory\B", "E") }) c.Folder(p, n);
            string[] places = { "Inventory", @"Inventory\A", @"Inventory\B", @"Inventory\C", @"Inventory\A\D", @"Inventory\B\E" };
            for (int i = 0; i < 8; i++) c.Thing("i" + i, places[i % 6]);
            var told = new List<string>();
            async Task Pc(int who)
            {
                for (int n = 0; n < 3; n++)
                {
                    // What this PC shows may be a while old
                    var seen = c.All.Values.Where(r => r.RecordType == "directory").ToList(); for (int w = rnd.Next(6); w > 0; w--) await turns.Next();
                    if (seen.Count == 0) return;
                    var f = seen[rnd.Next(seen.Count)]; string from = f.Path + "\\" + f.Name;
                    var into = rnd.Next(4) == 0 ? null : seen[rnd.Next(seen.Count)]; string up = into == null ? "Inventory" : into.Path + "\\" + into.Name;
                    if (Logic.Inside(up, from) || up == from || up == f.Path) continue;
                    var trace = new List<string>(); var job = new Job("U-me", from, up + "\\" + (rnd.Next(3) == 0 ? "N" + rnd.Next(3) : f.Name), f.RecordId, null, into?.RecordId, false);
                    told.Add($"PC{who}: {job.From} -> {job.To}");
                    bool ended = false;
                    for (int round = 0; round < 3 && !ended; round++)    // the user presses "Carry on" or "Put it back" when it stops
                    {
                        for (int go = 0; go < 5 && !ended; go++)
                            try { await FolderMove.Run(job, new Twin(c, turns) { Adopt = job.Begun }, () => job = job with { Begun = true }); ended = true; done++; }
                            catch (Refused x) { ended = true; refused++; trace.Add("refused " + x.Message); }
                            catch (Exception x) { trace.Add(x.Message); }
                        if (!ended && rnd.Next(2) == 0) job = job.Back();
                    }
                    if (!ended) stopped++;
                    told.Add($"PC{who} ended with: " + (trace.Count == 0 ? "done" : string.Join(" / ", trace)));
                }
            }
            var all = Task.WhenAll(Pc(1), Pc(2));
            while (turns.Waiting.Count > 0) { int k = rnd.Next(turns.Waiting.Count); var t = turns.Waiting[k]; turns.Waiting.RemoveAt(k); t.SetResult(); }
            if (!all.IsCompletedSuccessfully) { Check(false, $"two PCs, run {seed}: did not end: " + all.Exception?.InnerException?.Message); return; }
            if (c.All.Values.Count(r => r.RecordType == "object") != 8) lost++;
            var paths = c.All.Values.Where(r => r.RecordType == "directory").Select(r => r.Path + "\\" + r.Name).Append("Inventory").ToHashSet();
            var out1 = c.All.Values.Where(r => !paths.Contains(r.Path)).Select(r => r.Path + "\\" + r.Name).ToList();
            if (out1.Count > 0) { astray++; if (example == null) (first, example) = (seed, string.Join("; ", told) + " => without a folder: " + string.Join(", ", out1)); }
        }
        Check(lost == 0, $"two PCs moving folders at the same moment, {runs:N0} runs ({done:N0} moves done, {refused:N0} refused, {stopped:N0} stopped): no item lost");
        Check(astray == 0, $"two PCs: nothing ends in a place without a folder ({astray} runs; run {first}: {example})");
    }

    static void FolderMoves()
    {
        Job J(string from, string to, string into = null, string outOf = null) => new("U-me", from, to, null, outOf, into, false);
        var before = World().Picture;
        var plain = World(); var j = J(@"Inventory\Hats", @"Inventory\Bag\Caps", "R-InventoryBag");
        Check(Try(plain, ref j) == null && plain.All.Count == World().All.Count, "a folder moves, nothing lost");
        string moved = plain.Picture;
        Check(moved == string.Join("\n", World().All.Values.Select(r => { string w = r.Path + "\\" + r.Name, h = @"Inventory\Hats"; return r.RecordType + " " + (w == h || r.Path == h || r.Path.StartsWith(h + "\\") ? @"Inventory\Bag\Caps" + w[h.Length..] : w); }).OrderBy(x => x, StringComparer.Ordinal)), "all of it is where it belongs, the rest untouched");
        int steps = plain.Calls;
        foreach (bool after in new[] { false, true })
        {
            bool on = true, back = true, twice = true;
            for (int at = 1; at <= steps; at++)
            {
                var c = World(); c.AfterWrite = after; c.BreakAt = at; var job = J(@"Inventory\Hats", @"Inventory\Bag\Caps", "R-InventoryBag");
                on &= Try(c, ref job) == "broken" && c.All.Count >= 55; c.BreakAt = int.MaxValue;
                on &= Try(c, ref job) == null && c.Picture == moved;

                c = World(); c.AfterWrite = after; c.BreakAt = at; job = J(@"Inventory\Hats", @"Inventory\Bag\Caps", "R-InventoryBag");
                Try(c, ref job); c.BreakAt = int.MaxValue;
                if (job.Begun) { job = job.Back(); back &= Try(c, ref job) == null; }
                back &= c.Picture == before;

                c = World(); c.AfterWrite = after; job = J(@"Inventory\Hats", @"Inventory\Bag\Caps", "R-InventoryBag");
                for (int n = 0; n < 200; n++) { c.Calls = 0; c.BreakAt = at + n * 3; if (Try(c, ref job) == null) break; }
                twice &= c.Picture == moved;
            }
            string when = after ? "just after a change" : "before a step";
            Check(on, $"broken off {when}, at each of {steps} moments: carried on to the end"); Check(back, $"broken off {when}: put back exactly"); Check(twice, $"broken off again and again {when}: still finishes");
        }
        // The page shows the folder in its new place before the cloud has it there: what is saved into it then lands at a path without a folder
        foreach (bool restarted in new[] { false, true })
        {
            bool all = true;
            for (int at = 1; at <= steps + 6; at++)
            {
                var c = World(); c.Thing("new", @"Inventory\Bag\Caps\Red"); if (!restarted) c.SavedHere.Add("new");
                var job = J(@"Inventory\Hats", @"Inventory\Bag\Caps", "R-InventoryBag");
                if (restarted) all &= Try(c, ref job) is { } no && no != "broken" && !job.Begun; else { c.BreakAt = at; Try(c, ref job); }
                c.BreakAt = int.MaxValue; c.Adopt = true;    // after a restart nobody knows any more who saved it
                all &= Try(c, ref job) == null && c.All["new"].Path == @"Inventory\Bag\Caps\Red" && c.All.Count == World().All.Count + 1;
            }
            Check(all, "saved into a folder whose move still waits: " + (restarted ? "a stranger there is refused, after a restart it is taken in" : "never lost, wherever it breaks off"));
        }
        var u = World(); j = J(@"Inventory\Hats", @"Inventory\Bag\Caps", "R-InventoryBag"); Try(u, ref j); j = J(@"Inventory\Bag\Caps", @"Inventory\Hats", null, "R-InventoryBag");
        Check(Try(u, ref j) == null && u.Picture == before, "undo is exact");
        var late = World(); late.AddLate = @"Inventory\Hats\Red"; j = J(@"Inventory\Hats", @"Inventory\Caps");
        Check(Try(late, ref j) == null && late.All["late"].Path == @"Inventory\Caps\Red", "something saved into it meanwhile goes along");
        bool Refuses(Action<Pretend> change, Job job) { var c = World(); change(c); string was = c.Picture; var x = job; return Try(c, ref x) is { } why && why != "broken" && !x.Begun && c.Picture == was; }
        Check(Refuses(_ => { }, J(@"Inventory\Hats", @"Inventory\Hats2")) && Refuses(c => c.Thing("x", @"Inventory\Caps\Red"), J(@"Inventory\Hats", @"Inventory\Caps")), "refused before any change: the name is taken, or things are left there");
        // The ID has no gap between path and name: "Inventory\Hats" + "2x" is the same as "Inventory\Hats2" + "x"
        Check(Refuses(c => c.Folder(@"Inventory\Hats2", "x"), J(@"Inventory\Bag", @"Inventory\Hats\2x", "R-InventoryHats")), "refused before any change: the ID belongs to another folder");
        Check(Refuses(_ => { }, J(@"Inventory\Gone", @"Inventory\Caps")) && Refuses(c => c.All.Remove("R-InventoryBag"), J(@"Inventory\Hats", @"Inventory\Bag\Hats", "R-InventoryBag")) && Refuses(_ => { }, J(@"Inventory\Hats", @"Inventory\Hats\Red\Hats")), "refused before any change: it is gone, the new place is gone, or into itself");
    }
}
