// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using ResoniteModLoader;
using SkyFrost.Base;

namespace InventoryPlus;

/// <summary>The dash screen. All of it runs on the private dash world's thread; only reading and saving happen elsewhere.</summary>
internal sealed partial class InventoryScreen
{
    private enum Kind { Folder, Recent, Favourites }
    private sealed record View(Kind Kind, Folder? Folder, string Query);
    [Flags] private enum Part { None = 0, Top = 1, Tree = 2, Items = 4, Bar = 8, Status = 16, All = 31 }

    private const float H = 1080, Edge = 20, TreeW = 350, MainY = 156, MainH = 720, ActsY = 884, ActsH = 56, BarH = 112, Pad = 14, SearchW = 430, ToolsW = 1150;
    private const float TwoY = 88, TwoActsY = H - Edge - ActsH, TwoH = TwoActsY - 8 - TwoY, TwoHead = 58;
    private const int RecentCount = 100, MakePerUpdate = 8;

    private readonly RadiantDash _dash;
    private readonly RadiantDashScreen _screen;
    private readonly World _world;
    private readonly Parts _p;
    private readonly Changes _changes;
    private readonly Changes.OrderAccount _orderAccount;

    // Fixed pieces of the page
    private readonly Slot _crumbs, _scope, _tabs, _tools, _bar, _popup, _barThumb, _searchBox, _acts, _actsRow;
    private readonly Slot _landing, _ghost;
    private readonly Text _status, _ghostName;
    private readonly TextField _search;
    private readonly Slot _clear;
    private readonly Image _searchRing;
    private readonly Pane _tree;
    private readonly CellPool<TreeCell> _treeCells;
    private readonly Shelf[] _shelves;
    private int _on;

    // What is being looked at
    private Library? _mine;
    private readonly List<Library> _groups = new();
    private object? _account;
    private Tab _tab;
    private List<TreeRow> _rows = new();
    private float _treeHeight;
    private HashSet<Uri> _favourites = new();
    private readonly HashSet<Picture> _loading = new();

    private Part _todo;
    private bool _queued, _shown, _ticking, _scrollQueued, _everShown;
    private int _ticks, _typed;
    private object? _lastPressed;
    private double _lastPress;

    private static Engine E => Engine.Current;
    private bool ListView => InventoryPlus.Get(InventoryPlus.ListView);
    private bool Two => InventoryPlus.Get(InventoryPlus.TwoFolders);
    private ModConfigurationKey<int> SizeKey => ListView ? InventoryPlus.ListSize : InventoryPlus.TileSize;
    private int Size => Math.Clamp(InventoryPlus.Get(SizeKey), 1, Plan.Sizes);
    private static FolderOrder FoldersBy => InventoryPlus.Get(InventoryPlus.FoldersBy);
    private static SharedPlace Shared => InventoryPlus.Get(InventoryPlus.SharedFolders);
    private bool Everything => InventoryPlus.Get(InventoryPlus.SearchEverything);

    /// <summary>The folder view last used; the search box and the buttons work on this one.</summary>
    private Shelf A => _shelves[_on];
    private IEnumerable<Shelf> Seen => Two ? _shelves : _shelves.Take(1);
    private float PageW => _screen.ScreenCanvas.Size.Value.x;

    public bool BelongsTo(RadiantDash dash) => _dash == dash && !_screen.IsDestroyed;
    public bool Owns(Canvas canvas) => !_screen.IsDestroyed && canvas == _screen.ScreenCanvas;
    public bool Alive => !_screen.IsDestroyed;
    public RadiantDash Dash => _dash;

    public InventoryScreen(RadiantDash dash)
    {
        _dash = dash;
        _world = dash.World;
        _changes = new Changes(a => _world.RunSynchronously(() => { try { a(); } catch (Exception e) { InventoryPlus.Problem("Could not show a change", e); } }));
        _orderAccount = new Changes.OrderAccount(() => _world.RunSynchronously(() => Refresh(Part.All)));    // leaves an open window alone: somebody may be typing a name in it
        Store.OrderChanged = _orderAccount.Edited;
        _screen = dash.AttachScreen("Inventory Plus", RadiantUI_Constants.Hero.CYAN, OfficialAssets.Graphics.Icons.Dash.Inventory);
        _screen.Label.Value = "<nobr>Inventory Plus</nobr>";    // on two lines it would cover the icon
        _screen.Slot.PersistentSelf = false;
        _screen.Slot.OrderOffset = 21;    // straight after the old inventory
        _p = new Parts(_screen.Slot.AddSlot("Pictures"));

        var root = _screen.ScreenCanvas.Slot;
        _p.Fill(Parts.Box(root, "Back"), Parts.Back, round: false);

        var top = Own(Parts.Strip(root, "Top", 0, MainY, 0, 0));
        _crumbs = Parts.Strip(top, "Path", 20, 56, Edge, Edge + SearchW + 330);
        Parts.Row(_crumbs, 10, Alignment.MiddleLeft);
        _scope = Parts.Fixed(top, "Where to search", new float2(1, 1), -Edge - 310, -76, 310, 56);
        Parts.Row(_scope, 4, Alignment.MiddleRight);
        _tabs = Parts.Strip(top, "Kinds", 88, 56, Edge, Edge + ToolsW);
        Parts.Row(_tabs, 10, Alignment.MiddleLeft);
        _tools = Parts.Fixed(top, "Tools", new float2(1, 1), -Edge - ToolsW, -144, ToolsW, 56);
        Parts.Row(_tools, 10, Alignment.MiddleRight);

        var box = _searchBox = Own(Parts.Fixed(root, "Search", new float2(0, 1), 0, -76, SearchW, 56));
        _searchRing = _p.Fill(Parts.Box(box, "Ring"), RadiantUI_Constants.Neutrals.DARKLIGHT);
        _search = Field(Parts.Box(box, "Field", 2, 2, 2, 2), "Search…");
        _search.Text.RectTransform.OffsetMin.Value = new float2(52, 4);
        _search.Text.RectTransform.OffsetMax.Value = new float2(-52, -4);
        _search.Editor.Target.LocalEditingChanged += _ => Typed();
        _search.Editor.Target.LocalEditingFinished += _ => Typed();
        _p.Icon(Parts.Fixed(box, "Icon", new float2(0, 0.5f), 16, -13, 26, 26), OfficialAssets.Common.Icons.Search).InteractionTarget.Value = false;
        _clear = Parts.Fixed(box, "Clear search", new float2(1, 0.5f), -50, -22, 44, 44);
        Parts.Press(_clear, _p.Fill(Parts.Box(_clear, "Fill"), Parts.Dark), ClearSearch);
        Parts.Label(Parts.Box(_clear, "Text"), "✕", 22, Parts.Light, Alignment.MiddleCenter);
        _clear.ActiveSelf = false;

        _tree = new Pane(_p, root.AddSlot("Folders"), Pad);
        _shelves = new[] { new Shelf(this, root, "Items"), new Shelf(this, root, "Second folder") };

        _acts = Own(Parts.Strip(root, "Actions", ActsY, ActsH, Edge, Edge));
        _status = Parts.Label(Parts.Box(_acts, "Count", 2, 0, 760, 0), "", 22, Parts.Dim, Alignment.MiddleLeft, shrinkTo: 14);
        _actsRow = Parts.Fixed(_acts, "Buttons", new float2(1, 0), -860, 0, 860, ActsH);
        Parts.Row(_actsRow, 10, Alignment.MiddleRight);
        _bar = Own(Parts.Strip(root, "Details", H - Edge - BarH, BarH, Edge, Edge));
        _p.Fill(Parts.Box(_bar, "Fill"), RadiantUI_Constants.Dark.CYAN);
        _barThumb = Parts.Box(_bar, "Content");
        _popup = Own(Parts.Box(root, "Menu"));
        _popup.ActiveSelf = false;

        _landing = _tree.Content.AddSlot("Lands here");
        _landing.AttachComponent<RectTransform>();
        _landing.OrderOffset = 1000;
        _p.Fill(_landing, RadiantUI_Constants.Hero.GREEN, round: false).InteractionTarget.Value = false;
        _landing.ActiveSelf = false;
        _ghost = Own(Parts.Fixed(root, "Being dragged", new float2(0, 1), 0, 0, 300, 46));
        _p.Fill(Parts.Box(_ghost, "Fill"), RadiantUI_Constants.Sub.GREEN).InteractionTarget.Value = false;
        _ghostName = Parts.Label(Parts.Box(_ghost, "Name", 16, 0, 12, 0), "", 20, colorX.White, Alignment.MiddleLeft, shrinkTo: 12);
        _ghostName.InteractionTarget.Value = false;
        _ghost.ActiveSelf = false;
        _card = new Card(this, root);

        _treeCells = new(() => new TreeCell(this, _tree.Content));
        _tree.Scroll.NormalizedPosition.Changed += _ => Scrolled();
        _screen.ScreenCanvas.Size.Changed += _ => Refresh(Part.All);
        _screen.ScreenRoot.ActiveSelf_Field.Changed += _ => CheckShown();
        _dash.Open.Changed += _ => CheckShown();
        _dash.CurrentScreen.Changed += _ => _world.RunInUpdates(1, () => { try { if (!_screen.IsDestroyed) Tabs.Arrange(_dash); } catch (Exception e) { InventoryPlus.Problem("Could not hide a tab", e); } });
        LayOut();
        CheckShown();
        _changes.Told = () => Refresh(Part.Status);
        _changes.Idle = () => { Reread(); foreach (var lib in Libraries.ToList()) LookFor(lib); };
        _world.RunInSeconds(5, Watch);
    }

    private int _waited;
    private bool _silent;

    /// <summary>Is there something the game should not close over? Safe on any thread.</summary>
    public bool HoldsExit => _changes.HoldsExit;
    public bool Offline => _changes.Offline;
    public long Step => _changes.Step;
    public int Waiting => Math.Max(0, _changes.All - _changes.Done);

    /// <summary>Every few seconds while the page is closed: signing in and out, and whether something of last time is left to do. Else nothing is read before you open the page.</summary>
    private void Watch()
    {
        if (_screen.IsDestroyed) return;
        try
        {
            var dir = E.Cloud.InventoryRootDirectory;
            if (dir == null) _waited = 0;
            // Not right after signing in: the game is busy with its own list then
            if (!_shown && !ReferenceEquals(dir, _account) && (_account != null || ++_waited > 4 && Store.Unfinished(dir!.OwnerId))) CheckAccount();
        }
        catch (Exception e) { InventoryPlus.Problem("Could not look for unfinished changes", e); }
        _world.RunInSeconds(5, Watch);
    }

    /// <summary>Gives a piece of the page its own drawing part, so that changing it does not redraw the rest.</summary>
    private static Slot Own(Slot s) { s.AttachComponent<GraphicChunkRoot>(); return s; }

    private TextField Field(Slot place, string hint)
    {
        var ui = new UIBuilder(place);
        RadiantUI_Constants.SetupDefaultStyle(ui);
        ui.Style.ButtonColor = Parts.Dark;
        ui.Style.TextFieldSprite = _p.Round;
        ui.Style.TextAutoSizeMax = 22;
        ui.Style.TextAutoSizeMin = 14;
        ui.Style.ButtonTextAlignment = Alignment.MiddleLeft;
        return ui.TextField(null!, undo: false, undoDescription: null!, parseRTF: false, promptText: hint);
    }

    private (bool, float) _laidOut;

    /// <summary>Places the big pieces, for one folder with the tree beside it or for two folders.</summary>
    private void LayOut()
    {
        float w = PageW;
        if (_laidOut == (Two, w)) return;
        _laidOut = (Two, w);
        bool two = Two;
        _tree.Put(Edge, MainY, TreeW, MainH, 0);
        float half = (w - Edge * 2 - 12) / 2;
        if (two)
        {
            _shelves[0].Pane.Put(Edge, TwoY, half, TwoH, TwoHead);
            _shelves[1].Pane.Put(Edge + half + 12, TwoY, half, TwoH, TwoHead);
        }
        else _shelves[0].Pane.Put(Edge + TreeW + 12, MainY, w - Edge * 2 - TreeW - 12, MainH, 0);
        _tree.Frame.ActiveSelf = _bar.ActiveSelf = _crumbs.ActiveSelf = _scope.ActiveSelf = !two;
        _shelves[1].Pane.Frame.ActiveSelf = two;
        static void Down(Slot s, float y, float h) { var r = s.GetComponent<RectTransform>(); r.OffsetMin.Value = new float2(r.OffsetMin.Value.x, -y - h); r.OffsetMax.Value = new float2(r.OffsetMax.Value.x, -y); }
        Down(_tabs, two ? 20 : 88, 56);
        Down(_tools, two ? 20 : 88, 56);
        Down(_acts, two ? TwoActsY : ActsY, ActsH);
        Parts.Place(_searchBox.GetComponent<RectTransform>(), two ? (Edge + 670, 20, 250, 56) : (w - Edge - 320 - SearchW, 20, SearchW, 56));
        foreach (var s in _shelves) s.ForgetPath();
    }

    // ---- coming and going ----

    private void CheckShown()
    {
        if (_screen.IsDestroyed) return;
        bool now = _dash.Open.Value && _screen.ScreenRoot.ActiveSelf;
        if (now == _shown) return;
        _shown = now;
        if (!now) { Drop(false); LetGo(false); TellOldScreen(); _orderAccount.Finish(); return; }
        _everShown = true;
        CheckAccount();
        _orderAccount.Look();
        foreach (var lib in Libraries) foreach (var f in lib.Root.All().ToList()) Library.CatchUp(f);
        foreach (var s in _shelves) s.Check();
        Refresh(Part.All);
        if (!_ticking) { _ticking = true; _world.RunInSeconds(0.1f, Tick); }
    }

    /// <summary>Ten times a second, only while the screen is in view.</summary>
    private void Tick()
    {
        if (!_shown || _screen.IsDestroyed) { _ticking = false; return; }
        try
        {
            if (_loading.Count > 0) foreach (var p in _loading.ToList()) if (p.Check()) _loading.Remove(p);
            if (_dragged != null && !_dragCell!.Held) Drop(false);    // let go somewhere the game did not tell us about
            if (_typed > 0 && --_typed == 0) Search(_search.TargetString);
            if (_sure != null && _world.Time.WorldTime > _sureUntil) { _sure = null; Refresh(Part.Bar | Part.Status); }
            if (_note.Length > 0 && _world.Time.WorldTime > _noteUntil) { _note = ""; Refresh(Part.Status); }
            if (_ticks % 2 == 0) FitStatus();
            if (++_ticks % 5 == 0)
            {
                if (_sizesCame) { _sizesCame = false; if (ListView || Seen.Any(s => s.Order == Sort.Size)) Refresh(Part.Items); }
                bool holding = _carry == null && _world.GetLocalUserGrabberWithItems() != null;
                if (holding != _holding) { _holding = holding; Refresh(Part.Status); }
            }
            if (_ticks % 10 == 0)
            {
                if (_changes.Silent != _silent) { _silent = !_silent; Refresh(Part.Status); }
                CheckAccount();
                foreach (var s in Seen) if (s.View.Folder != null && Library.CatchUp(s.View.Folder)) { s.Check(); Refresh(Part.All); }
                if (ReadFavourites()) Refresh(Part.Items | Part.Tree | Part.Bar);
            }
        }
        catch (Exception e) { InventoryPlus.Problem("Update failed", e); }
        _world.RunInSeconds(0.1f, Tick);
    }

    private IEnumerable<Library> Libraries => _mine == null ? _groups : _groups.Prepend(_mine);
    private Library? LibraryOf(Folder? f) => f == null ? _mine : Libraries.FirstOrDefault(l => l.Root == f.Root);

    private void CheckAccount()
    {
        var dir = E.Cloud.InventoryRootDirectory;
        if (!ReferenceEquals(dir, _account))
        {
            foreach (var l in Libraries) l.Drop();
            LetGo(false);
            ClosePopup();
            _changes.Forget();
            _looking = false;
            _arrived.Clear();
            _again.Clear();
            _rereading = null;
            _deleting.Clear();
            _past.Clear();
            _moving.Clear();
            _pending.Clear();
            _groups.Clear();
            _account = dir;
            _mine = dir == null ? null : new Library(dir.OwnerId, "Inventory", dir, LibraryChanged);
            try { Store.OpenOrders(dir?.OwnerId); } catch (Exception e) { InventoryPlus.Problem("Could not read your own order", e); }
            _orderAccount.Use(dir?.OwnerId);
            foreach (var s in _shelves) { s.Back.Clear(); s.Deselect(); s.View = new View(Kind.Folder, _mine?.Root, ""); }
            _search.TargetString = null!;
            if (_mine != null) { _ = _mine.Start(); }
            Refresh(Part.All);
        }
        if (_mine == null) return;
        var groups = E.Cloud.Groups.CurrentUserMemberships.ToList();
        if (groups.Count == _groups.Count && groups.All(g => _groups.Any(l => l.Owner == g.GroupId))) return;
        foreach (var l in _groups.Where(l => groups.All(g => g.GroupId != l.Owner)).ToList())
        {
            l.Drop();
            _groups.Remove(l);
            foreach (var s in _shelves) if (s.View.Folder?.Root == l.Root) Go(new View(Kind.Folder, _mine.Root, ""), remember: false, on: s);
        }
        foreach (var g in groups.Where(g => _groups.All(l => l.Owner != g.GroupId)))
            _groups.Add(new Library(g.GroupId, g.GroupName, new RecordDirectory(g.GroupId, "Inventory", E), LibraryChanged) { Root = { Open = false } });
        Refresh(Part.Tree);
    }

    private void LibraryChanged()
    {
        foreach (var lib in Libraries) if (lib is { Finished: true, Noted: false }) { IncludeWaiting(lib); NoteDown(lib); }
        Lock();
        foreach (var lib in Libraries.ToList()) if (lib is { Finished: true, Noted: true }) { CarryOnOld(lib); CarryOnChanges(lib); }
        foreach (var lib in _groups) if (!lib.Reading && !lib.Finished && _mine is { Finished: true } && Store.Unfinished(lib.Owner)) _ = lib.Start();
        foreach (var s in _shelves) s.Check();
        ReadFavourites();
        Refresh(Part.All);
        GoToWanted();
    }

    /// <summary>Writes a list of where everything is, once per start, before anything may be changed.</summary>
    private static void NoteDown(Library lib)
    {
        try
        {
            Store.Note(lib.Owner, lib.Root.All().Where(f => !f.InLink).SelectMany(f => f.Subs.Where(s => s.Dir?.EntryRecord != null).Select(s => s.Dir!.EntryRecord).Concat(f.Items.Select(i => i.Record))).Select(r => (r.RecordId, r.Path, r.Name)).ToList());
            lib.Noted = true;
        }
        catch (Exception e) { InventoryPlus.Problem("Could not write the list of items; nothing can be moved until that works", e); }
    }

    private bool ReadFavourites()
    {
        var now = new HashSet<Uri>();
        foreach (var kind in Enum.GetValues<FavoriteEntity>()) if (E.Cloud.Profile.GetCurrentFavorite(kind) is { } url) now.Add(url);
        if (now.SetEquals(_favourites)) return false;
        _favourites = now;
        return true;
    }

    private bool IsFavourite(Item i)
    {
        if (_favourites.Count == 0) return false;
        if (i.Record.GetUrl(E.Cloud.Platform) is { } url && _favourites.Contains(url)) return true;
        return i.Tab == Tab.Worlds && WorldOf(i) is { } world && _favourites.Contains(world);
    }

    private static Uri? WorldOf(Item i) => Uri.TryCreate(RecordTags.GetCorrespondingWorldUrl(i.Record.Tags), UriKind.Absolute, out var world) ? world : null;

    private int FavouriteCount => _mine == null ? 0 : _mine.Root.All().Sum(f => f.Items.Count(IsFavourite));

    // ---- moving around ----

    /// <summary>Makes this folder view the one that the search box and the buttons work on.</summary>
    private void Use(Shelf s)
    {
        if (A == s) return;
        _on = Array.IndexOf(_shelves, s);
        ShowQuery();
        Refresh(Part.Top | Part.Bar | Part.Status);
    }

    private void ShowQuery()
    {
        _typed = 0;
        if ((_search.TargetString ?? "") != A.View.Query) _search.TargetString = A.View.Query.Length > 0 ? A.View.Query : null!;    // only null shows the hint
    }

    private void Go(View to, bool remember = true, Shelf? on = null)
    {
        _wanted = null;
        ClosePopup();
        var s = on ?? A;
        Use(s);
        if (s.View.Folder != null) s.View.Folder.Scroll = s.Pane.Scroll.NormalizedPosition.Value.y;
        if (remember && s.View != to) s.Back.Push(s.View);
        if (s.View.Query.Length == 0 && to.Query.Length > 0) s.SearchSort = Sort.BestMatch;
        bool moved = s.View.Kind != to.Kind || s.View.Folder != to.Folder;
        s.View = to;
        if (moved) s.Deselect();
        ShowQuery();
        for (var f = to.Folder?.Parent; f != null; f = f.Parent) f.Open = true;
        Refresh(Part.All);
        s.Pane.Scroll.NormalizedPosition.Value = new float2(0, to.Folder != null && to.Query.Length == 0 && moved ? to.Folder.Scroll : 0f);
        if (to.Folder is { Loaded: false } unread) _ = Read(unread);
    }

    private void OpenFolder(Folder f, Shelf? on = null) => Go(new View(Kind.Folder, f, ""), on: on);

    private async Task Read(Folder f)
    {
        bool there = false;
        try
        {
            there = await Library.Load(f);
            if (Libraries.FirstOrDefault(l => l.Root == f.Root) is { Reading: false, Finished: false } lib) _ = lib.Start();
        }
        catch (Exception e) { InventoryPlus.Problem("Could not read a folder", e); f.Stale = true; there = true; }
        _world.RunSynchronously(() =>
        {
            if (!there) f.Gone = true;
            LibraryChanged();
        });
    }

    private void GoBack(Shelf s)
    {
        Use(s);
        while (s.Back.TryPop(out var v)) if (v.Folder?.Gone != true) { Go(v, remember: false); return; }
        if (s.View.Query.Length > 0) ClearSearch();
        else if (s.View.Kind != Kind.Folder) Go(new View(Kind.Folder, _mine?.Root, ""), remember: false);
        else if (s.View.Folder?.Parent != null) Go(new View(Kind.Folder, s.View.Folder.Parent, ""), remember: false);
    }

    private void Typed()
    {
        _clear.ActiveSelf = !string.IsNullOrEmpty(_search.TargetString);
        _typed = 2;    // look a moment after the last key
    }

    private void Search(string? text)
    {
        var s = A;
        text = string.Join(' ', Logic.Terms(text));
        if (text == s.View.Query) return;
        // One step in the history per search, not one per letter
        bool started = s.View.Query.Length == 0;
        if (started) s.Back.Push(s.View);
        if (started) s.SearchSort = Sort.BestMatch;
        if (text.Length == 0 && s.Back.TryPeek(out var before) && before.Kind == s.View.Kind && before.Folder == s.View.Folder && before.Query.Length == 0) s.Back.Pop();
        s.View = s.View with { Query = text };
        s.Deselect();
        s.Pane.Scroll.NormalizedPosition.Value = float2.Zero;
        Refresh(Part.All);
    }

    private void ClearSearch()
    {
        _search.TargetString = null!;
        _clear.ActiveSelf = false;
        _typed = 0;
        Search("");
    }

    /// <summary>One press picks, a second one soon after opens.</summary>
    private bool Twice(object what)
    {
        bool twice = ReferenceEquals(_lastPressed, what) && _world.Time.WorldTime - _lastPress <= InteractionHandler.DoubleClickInterval;
        _lastPressed = twice ? null : what;
        _lastPress = _world.Time.WorldTime;
        return twice;
    }

    private void PressItem(Shelf s, Item i)
    {
        if (_carry != null) return;
        Use(s);
        if (Twice(i)) { _pull = null; Spawn(i); return; }
        bool ticked = s.Ticked.Contains(i);
        if (!MayPull(s, i, null, ticked ? () => Select(s, i) : null) || !ticked) Select(s, i);    // a ticked item keeps the ticks until it is clear that it is not dragged
    }

    private void Select(Shelf s, Item i)
    {
        if (s.Item == i && s.Ticked.Count == 0) return;
        s.Deselect();
        s.Item = i;
        Refresh(Part.Items | Part.Bar | Part.Status);
    }

    /// <summary>A click on empty space: nothing is ticked or picked any more.</summary>
    private void PressNothing(Shelf s)
    {
        if (_carry != null) return;
        Use(s);
        if (s.Item == null && s.Folder == null && s.Ticked.Count == 0) return;
        s.Deselect();
        Refresh(Part.Items | Part.Bar | Part.Status);
    }

    private void PressTick(Shelf s, Item i)
    {
        if (_carry != null) return;
        Use(s);
        s.Tick(i);
        Refresh(Part.Items | Part.Bar | Part.Status);
    }

    private void PressFolder(Shelf s, Folder f)
    {
        if (_carry != null) return;
        Use(s);
        if (Twice(f)) { _pull = null; OpenFolder(f); return; }
        MayPull(s, null, f, null);
        s.Deselect();
        s.Folder = f;
        Refresh(Part.Items | Part.Bar | Part.Status);
    }

    private void ShowInFolder(Item i)
    {
        var s = A;
        Go(new View(Kind.Folder, i.In, ""));
        s.Item = i;
        Refresh(Part.All, () =>
        {
            int at = s.Items.IndexOf(i);
            if (at < 0) { _tab = Tab.All; Refresh(Part.All, () => s.ScrollTo(s.Items.IndexOf(i))); }
            else s.ScrollTo(at);
        });
    }

    // ---- asked for from elsewhere: a folder by the game's photo settings, an item by the Sync tab ----

    private (string path, string? id)? _wanted;

    /// <summary>Brings this page to the front.</summary>
    public void Open()
    {
        _dash.Open.Value = true;
        _dash.CurrentScreen.Target = _screen;
    }

    /// <summary>A folder by its path below the top one, as the game writes it.</summary>
    public void OpenPath(string path) => Want("Inventory" + (path.Trim('\\', '/', ' ') is { Length: > 0 } p ? "\\" + p.Replace('/', '\\') : ""), null);

    public void OpenItem(string folder, string id) => Want(folder, id);

    private void Want(string path, string? id)
    {
        Open();
        CheckAccount();
        _wanted = (path, id);
        _world.RunInUpdates(3, () =>
        {
            GoToWanted();
            if (_wanted != null) Say("Looking for it. One moment: still reading your folders");
        });
    }

    private void GoToWanted()
    {
        if (_wanted is not var (path, id) || _mine is not { } lib) return;
        if (id != null && Find(lib.Owner, id) is { } item) { _wanted = null; ShowInFolder(item); return; }
        var folder = lib.At(path);
        if (id == null && folder != null) { _wanted = null; OpenFolder(folder); return; }
        if (!lib.Finished) return;    // it is looked for again whenever more has been read
        _wanted = null;
        if (folder != null) OpenFolder(folder);
        Say(id != null ? "That item is not in your inventory any more" : "There is no folder " + Logic.Cut(Logic.Plain(Logic.Split(path).name), 40) + " yet", bad: true);
    }

    /// <summary>A setting was changed, here or in the list of mod settings.</summary>
    public void SettingChanged() => _world.RunSynchronously(() =>
    {
        if (_screen.IsDestroyed) return;
        try { Tabs.Arrange(_dash); } catch (Exception e) { InventoryPlus.Problem("Could not hide a tab", e); }
        if (Changes.OrderAccount.On && _shown) _orderAccount.Look(now: true);
    });

    // ---- drawing ----

    private Action? _after;
    private object? _topKey;

    private void Refresh(Part what, Action? after = null)
    {
        _todo |= what;
        if (after != null) _after = after;
        if (_queued || !_everShown) return;
        _queued = true;
        _world.RunInUpdates(1, () =>
        {
            _queued = false;
            if (_screen.IsDestroyed) return;
            var now = _todo;
            var then = _after;
            _todo = Part.None;
            _after = null;
            try
            {
                LayOut();
                if (now.HasFlag(Part.Items)) foreach (var s in Seen) s.FindItems();
                if (now.HasFlag(Part.Tree)) FindRows();
                if (now.HasFlag(Part.Top)) DrawTop();
                if (now.HasFlag(Part.Items)) foreach (var s in Seen) s.DrawItems(true);
                if (now.HasFlag(Part.Tree)) DrawTree(true);
                if (now.HasFlag(Part.Bar)) DrawBar();
                if ((now & (Part.Status | Part.Items | Part.Tree)) != 0) { DrawStatus(); DrawActs(); }
                then?.Invoke();
            }
            catch (Exception e) { InventoryPlus.Problem("Could not draw the screen", e); }
        });
    }

    private void Scrolled()
    {
        if (_scrollQueued) return;
        _scrollQueued = true;
        _world.RunInUpdates(0, () =>
        {
            _scrollQueued = false;
            if (_screen.IsDestroyed) return;
            try { foreach (var s in Seen) s.DrawItems(false); DrawTree(false); } catch (Exception e) { InventoryPlus.Problem("Could not scroll", e); }
        });
    }

    private void DrawTop()
    {
        foreach (var s in Seen) s.DrawPath();
        _searchRing.Tint.Value = A.View.Query.Length > 0 ? RadiantUI_Constants.Hero.PURPLE : RadiantUI_Constants.Neutrals.DARKLIGHT;
        _clear.ActiveSelf = !string.IsNullOrEmpty(_search.TargetString);
        // The rest is drawn again only if something on it is different
        var key = (Everything, _tab, A.Order, A.View.Kind, A.View.Query.Length > 0, (ListView, Size, FoldersBy, Shared), Two);
        if (Equals(key, _topKey)) return;
        _topKey = key;

        _scope.DestroyChildren();
        _p.Pill(_scope, "This folder", "This folder", Parts.Mid, Parts.Light, () => SetScope(false), on: !Everything);
        _p.Pill(_scope, "Everything", "Everything", Parts.Mid, Parts.Light, () => SetScope(true), on: Everything);

        _tabs.DestroyChildren();
        foreach (var t in Enum.GetValues<Tab>()) _p.Pill(_tabs, "Kind: " + t, t.ToString(), Parts.Mid, Parts.Light, () => { _tab = t; ToTop(); Refresh(Part.Top | Part.Items); }, on: _tab == t);

        _tools.DestroyChildren();
        { Button b = null!; b = _p.Pill(_tools, "Arrange folders", (Two ? "Folders" : "Folders: " + Logic.OrderName(FoldersBy)) + "  ▼", Parts.Mid, RadiantUI_Constants.Hero.YELLOW, () => OpenFolderMenu(b.Slot)); }
        if (A.View.Kind != Kind.Recent || A.View.Query.Length > 0) { Button b = null!; b = _p.Pill(_tools, "Sort", (Two ? "" : "Sort: ") + Logic.SortName(A.Order) + "  ▼", Parts.Mid, Parts.Light, () => OpenSort(b.Slot)); }
        Slot Group(string name) { var g = _tools.AddSlot(name); g.AttachComponent<RectTransform>(); Parts.Row(g, 4, Alignment.MiddleRight); return g; }
        var size = Group("Size");
        _p.Pill(size, "Smaller", "−", Parts.Mid, Size > 1 ? Parts.Light : Parts.Dim, () => SetSize(-1));
        var word = size.AddSlot("Text");
        word.AttachComponent<RectTransform>();
        Parts.Row(word, 0, Alignment.MiddleCenter, 8).PaddingBottom.Value = 6f;
        var number = word.AddSlot("Text");
        number.AttachComponent<RectTransform>();
        Parts.Label(number, Two ? Size.ToString() : $"Size {Size}", 20, Parts.Dim, Alignment.MiddleCenter);
        _p.Pill(size, "Bigger", "+", Parts.Mid, Size < Plan.Sizes ? Parts.Light : Parts.Dim, () => SetSize(1));
        var look = Group("Look");
        _p.Pill(look, "Tiles", "Tiles", Parts.Mid, Parts.Light, () => SetList(false), on: !ListView);
        _p.Pill(look, "List", "List", Parts.Mid, Parts.Light, () => SetList(true), on: ListView);
        var many = Group("Folders shown");
        _p.Pill(many, "One folder", "1 folder", Parts.Mid, Parts.Light, () => SetTwo(false), on: !Two);
        _p.Pill(many, "Two folders", "2 folders", Parts.Mid, Parts.Light, () => SetTwo(true), on: Two);
    }

    private void ToTop() { foreach (var s in Seen) s.Pane.Scroll.NormalizedPosition.Value = float2.Zero; }

    private void SetScope(bool all)
    {
        if (all == Everything) return;
        InventoryPlus.Set(InventoryPlus.SearchEverything, all);
        ToTop();
        Refresh(Part.All);
    }

    private void SetList(bool list)
    {
        if (list == ListView) return;
        InventoryPlus.Set(InventoryPlus.ListView, list);
        ToTop();
        Refresh(Part.All);
    }

    private void SetTwo(bool two)
    {
        if (two == Two) return;
        ClosePopup();
        if (!two && _on == 1)    // keep looking at the folder that was used last
        {
            var (a, b) = (_shelves[0], _shelves[1]);
            (a.View, b.View) = (b.View, a.View);
            var back = a.Back.Reverse().ToList();
            a.Back.Clear(); foreach (var v in b.Back.Reverse()) a.Back.Push(v);
            b.Back.Clear(); foreach (var v in back) b.Back.Push(v);
            a.Deselect(); b.Deselect();
            _on = 0;
            ShowQuery();
        }
        InventoryPlus.Set(InventoryPlus.TwoFolders, two);
        if (two && _shelves[1].View.Folder is { Loaded: false } unread) _ = Read(unread);
        Refresh(Part.All);
    }

    private void SetSort(Sort s)
    {
        ClosePopup();
        if (A.View.Query.Length > 0) A.SearchSort = s; else InventoryPlus.Set(InventoryPlus.SortBy, s);
        ToTop();
        Refresh(Part.Top | Part.Items);
        if (s == Sort.Mine) Say("My order: drag an item and drop it where you want it");
    }

    private void SetSize(int by)
    {
        int now = Math.Clamp(Size + by, 1, Plan.Sizes);
        if (now == Size) return;
        InventoryPlus.Set(SizeKey, now);
        Refresh(Part.Top | Part.Items);
    }

    private readonly record struct Choice(string Slot, string Text, bool On, Action? Do);    // no action: a heading

    private void OpenSort(Slot button) => OpenMenu(button, 260, new[] { Sort.Mine }.Concat(Enum.GetValues<Sort>().Where(s => s != Sort.Mine && (s != Sort.BestMatch || A.View.Query.Length > 0)))
        .Select(s => new Choice("Sort: " + Logic.SortName(s), Logic.SortName(s), s == A.Order, () => SetSort(s))).ToList());

    private void OpenFolderMenu(Slot button)
    {
        void Set<T>(ModConfigurationKey<T> key, T value) { ClosePopup(); InventoryPlus.Set(key, value); Refresh(Part.All); }
        var list = new List<Choice> { new("", "Order of folders", false, null) };
        list.AddRange(Enum.GetValues<FolderOrder>().Select(o => new Choice("Order: " + Logic.OrderName(o), o == FolderOrder.Mine ? "My order (drag on the left)" : Logic.OrderName(o), o == FoldersBy, () => Set(InventoryPlus.FoldersBy, o))));
        list.Add(new("", "Shared folders", false, null));
        list.AddRange(Enum.GetValues<SharedPlace>().Select(p => new Choice("Shared: " + Logic.PlaceName(p), Logic.PlaceName(p), p == Shared, () => Set(InventoryPlus.SharedFolders, p))));
        OpenMenu(button, 340, list);
    }

    private void OpenOptions(Slot button)
    {
        void Flip(ModConfigurationKey<bool> key) { ClosePopup(); InventoryPlus.Set(key, !InventoryPlus.Get(key)); }
        Choice Switch(string name, ModConfigurationKey<bool> key, bool reverse = false) => new("Option: " + name, name, InventoryPlus.Get(key) != reverse, () => Flip(key));
        var list = new List<Choice>
        {
            new("", "My order of items and folders", false, null),
            Switch("Keep it in my account", InventoryPlus.OrderInAccount),
        };
        if (Changes.OrderAccount.On && _orderAccount.State.Length > 0) list.Add(new("", _orderAccount.State, false, null));
        if (Tabs.Active)
        {
            list.Add(new("", "Tabs on the dash", false, null));
            list.Add(Switch("Old inventory", InventoryPlus.HideOldTab, reverse: true));
            if (Tabs.Sync != null) list.Add(Switch("Sync", InventoryPlus.SyncTab));
        }
        if (ExitDetails.Active)
        {
            list.Add(new("", "When Resonite closes", false, null));
            list.Add(Switch("Show what is still uploading", InventoryPlus.ExitDetails));
        }
        OpenMenu(button, 420, list);
    }

    /// <summary>Clears the menu layer and puts a see-through sheet on it: a press beside the menu closes it.</summary>
    private void OpenSheet(float dark = 0)
    {
        _popup.DestroyChildren();
        var away = Parts.Box(_popup, "Close menu");
        var shade = colorX.Black.SetA(dark);
        var outside = Parts.Press(away, _p.Fill(Parts.Box(away, "Fill"), shade, round: false), ClosePopup);
        // The hover colour the game works out is never see-through: it covered the whole screen in grey
        foreach (var c in outside.ColorDrivers) c.NormalColor.Value = c.HighlightColor.Value = c.PressColor.Value = c.DisabledColor.Value = shade;
        _popup.ActiveSelf = true;
    }

    /// <summary>A list of choices under a button, or above it if the button is low on the page.</summary>
    private void OpenMenu(Slot button, float width, List<Choice> choices)
    {
        OpenSheet();
        // Places count from the middle of the page. Do not measure the menu layer itself: before it is first shown it has no size
        Rect at = button.GetComponent<RectTransform>().ComputeGlobalComputeRect();
        float right = PageW / 2;
        float height = 10 + choices.Sum(c => c.Do == null ? 40f : 58f);
        float y0 = at.ymin > 0 ? H / 2 - at.ymin + 4 : H / 2 - at.ymax - 4 - height;
        var panel = Parts.Fixed(_popup, "Menu panel", new float2(1, 1), Math.Max(at.xmax - right - width, -PageW + Edge), -(y0 + height), width, height);
        _p.Fill(Parts.Box(panel, "Fill"), RadiantUI_Constants.Neutrals.DARKLIGHT);
        float y = 8;
        foreach (var c in choices)
        {
            if (c.Do == null)
            {
                Parts.Label(Parts.Strip(panel, "Heading", y, 34, 18, 8), c.Text, 18, Parts.Dim, Alignment.MiddleLeft, shrinkTo: 11);
                y += 40;
                continue;
            }
            var s = Parts.Strip(panel, c.Slot, y, 52, 8, 8);
            Parts.Press(s, _p.Fill(Parts.Box(s, "Fill"), c.On ? RadiantUI_Constants.Sub.PURPLE : Parts.Mid), c.Do);
            Parts.Label(Parts.Box(s, "Text", 18, 0, 8, 0), c.Text, 22, c.On ? colorX.White : Parts.Light, Alignment.MiddleLeft);
            y += 58;
        }
    }

    // ---- your own folder order ----

    private Folder? _dragged;
    private TreeCell? _dragCell;
    private int _dropAt;

    private static List<Folder> Arranged(Folder f) => Logic.Arrange(f.Subs, FoldersBy, Shared, FoldersBy == FolderOrder.Mine ? Store.FolderOrder(f.OrderKey) : null);

    private void Drag(TreeCell cell, Folder f)
    {
        if (f.Parent == null) return;
        _dragged = f;
        _dragCell = _treeCells.Keep = cell;
        _dropAt = -1;
        _ghostName.Content.Value = "<nobr>" + Logic.Cut(f.Plain, 34) + "</nobr>";
    }

    /// <summary>Called every update while the handle is held. The place is in canvas units from the middle.</summary>
    private void DragTo(float2 point)
    {
        if (_dragged?.Parent == null || _dragged.Gone) { Drop(false); return; }
        var size = _screen.ScreenCanvas.Size.Value;
        float x = point.x + size.x / 2, y = size.y / 2 - point.y;
        float inView = y - MainY - Pad;
        // Near the top or bottom edge the tree scrolls along, faster further out
        float past = inView < 45 ? inView - 45 : inView > _tree.ViewH - 45 ? inView - _tree.ViewH + 45 : 0;
        if (past != 0) _tree.ScrollTo(Math.Max(0, _tree.Top + Math.Clamp(past * 10, -900, 900) * Math.Min(0.1f, _world.Time.Delta)));
        float at = Math.Clamp(inView, 0, _tree.ViewH) + _tree.Top;

        var shown = Arranged(_dragged.Parent);
        var starts = shown.Select(f => _rows.FindIndex(r => r.Folder == f)).ToList();
        if (starts.Contains(-1)) { Drop(false); return; }
        float End(int row) { int i = row + 1; while (i < _rows.Count && !_rows[i].Line && _rows[i].Depth > _rows[row].Depth) i++; return i < _rows.Count ? _rows[i].Y : _treeHeight; }
        int to = starts.Count(r => (_rows[r].Y + End(r)) / 2 < at);
        _dropAt = Logic.Landing(shown, _dragged, to, Shared);
        float line = _dropAt < starts.Count ? _rows[starts[_dropAt]].Y : End(starts[^1]);
        int own = shown.IndexOf(_dragged);
        bool moves = _dropAt != own && _dropAt != own + 1;
        float left = _rows[starts[0]].Depth * 24 + 6;
        Parts.Place(_landing.GetComponent<RectTransform>(), (left, Math.Max(0, line - 5), TreeW - Pad * 2 - left, 5));
        _landing.ActiveSelf = moves;
        var g = _ghost.GetComponent<RectTransform>();
        g.OffsetMin.Value = new float2(x + 24, -y - 23);
        g.OffsetMax.Value = new float2(x + 324, -y + 23);
        _ghost.ActiveSelf = true;
    }

    private void Drop(bool keep)
    {
        if (_dragged == null) return;
        var f = _dragged;
        _dragged = null;
        _dragCell = _treeCells.Keep = null;
        _landing.ActiveSelf = _ghost.ActiveSelf = false;
        if (keep && _dropAt >= 0 && f is { Gone: false, Parent: not null })
        {
            try { Store.SetFolderOrder(f.Parent.OrderKey, Logic.Moved(Arranged(f.Parent), f, _dropAt)); }
            catch (Exception e) { InventoryPlus.Problem("Could not save the order of the folders", e); Say("Could not save the order", bad: true); }
        }
        Refresh(Part.Tree | Part.Items);
    }

    private void ClosePopup()
    {
        if (!_popup.ActiveSelf) return;
        _popup.ActiveSelf = false;
        _popup.DestroyChildren();
    }

    // ---- the folder tree ----

    private readonly record struct TreeRow(string Name, Uri? Icon, Folder? Folder, Kind Kind, int Depth, float Y, bool Line);

    private void FindRows()
    {
        var rows = new List<TreeRow>();
        float y = 0;
        void Add(string name, Uri? icon, Folder? f, Kind k, int depth) { rows.Add(new TreeRow(name, icon, f, k, depth, y, false)); y += 54; }
        void Line() { rows.Add(new TreeRow("", null, null, Kind.Folder, 0, y, true)); y += 16; }
        void Branch(Folder f, int depth, Uri icon)
        {
            Add(f.Label, icon, f, Kind.Folder, depth);
            if (f.Open) foreach (var s in Arranged(f)) Branch(s, Math.Min(depth + 1, 7), s.Link ? OfficialAssets.Graphics.Icons.General.Chainlink : OfficialAssets.Common.Icons.Folder);
        }
        if (_mine != null)
        {
            Add("Recent", OfficialAssets.Common.Icons.Timer, null, Kind.Recent, 0);
            Add("Favourites", OfficialAssets.Common.Icons.Star, null, Kind.Favourites, 0);
            Line();
            Branch(_mine.Root, 0, OfficialAssets.Common.Icons.Folder);
            if (_groups.Count > 0) Line();
            foreach (var g in _groups) Branch(g.Root, 0, OfficialAssets.Graphics.Icons.Dash.Contacts);
        }
        _rows = rows;
        _treeHeight = y;
        _tree.SetHeight(y);
    }

    private void DrawTree(bool rebind)
    {
        if (Two) return;
        float top = _tree.Top, bottom = top + _tree.ViewH;
        int from = 0, to = _rows.Count;
        while (from < to && _rows[from].Y + 54 < top) from++;
        while (to > from && _rows[to - 1].Y > bottom) to--;
        int budget = MakePerUpdate;
        bool all = _treeCells.Show(from, to, rebind, i => (0, _rows[i].Y, TreeW - Pad * 2, _rows[i].Line ? 12 : 50), (c, i) => c.Bind(_rows[i]), ref budget);
        _tree.DrawBar();
        if (!all) Scrolled();
    }

    // ---- sizes: the game only gives them one item at a time, so they are asked for when needed ----

    private readonly HashSet<Item> _asked = new();
    private readonly Queue<Item> _toAsk = new();
    private int _asking;
    private bool _sizesCame;

    private void NeedSize(Item i)
    {
        if (i.Size != null || !_asked.Add(i)) return;
        _toAsk.Enqueue(i);
        AskSizes();
    }

    private void AskSizes()
    {
        while (_asking < 4 && _toAsk.TryDequeue(out var i))
        {
            _asking++;
            Task.Run(async () =>
            {
                long size = 0;
                try { var r = await E.Cloud.Records.GetRecord<FrooxEngine.Store.Record>(i.Record.OwnerId, i.Record.RecordId); size = r.Entity?.AssetManifest?.Sum(a => a.Bytes) ?? 0; }
                catch (Exception e) { InventoryPlus.Problem("Could not read a size", e); }
                _world.RunSynchronously(() =>
                {
                    _asking--;
                    i.Size = size;
                    _asked.Remove(i);
                    _sizesCame = true;
                    if (i == A.Item) Refresh(Part.Bar);
                    AskSizes();
                });
            });
        }
    }

    private void Track(Picture p, Uri? url)
    {
        if (p.Set(url)) _loading.Add(p); else _loading.Remove(p);
    }

    // ---- pieces ----

    /// <summary>A thumbnail that stays hidden until it has arrived, instead of showing a white square.</summary>
    private sealed class Picture
    {
        private readonly Slot _slot;
        private readonly StaticTexture2D _texture;
        private int _age;

        public Picture(Slot frame, float inset)
        {
            _slot = Parts.Box(frame, "Image", inset, inset, inset, inset);
            _texture = _slot.AttachComponent<StaticTexture2D>();
            var raw = _slot.AttachComponent<RawImage>();
            raw.Texture.Target = _texture;
            raw.PreserveAspect.Value = true;
            raw.InteractionTarget.Value = false;
            raw.Enabled = false;
            Raw = raw;
        }

        private RawImage Raw { get; }

        /// <summary>True if the picture still has to arrive.</summary>
        public bool Set(Uri? url)
        {
            if (_texture.URL.Value == url) return url != null && !Raw.Enabled;
            Raw.Enabled = false;
            _texture.URL.Value = url!;
            _age = 0;
            return url != null;
        }

        public bool Check()
        {
            if (_texture.IsDestroyed) return true;
            if (_age++ < 1 || !_texture.IsAssetAvailable) return false;
            Raw.Enabled = true;
            return true;
        }
    }

    private sealed class TreeCell : Cell
    {
        private readonly InventoryScreen _s;
        private readonly Slot _ring, _line, _body, _arrow, _handle;
        private readonly Button _hold;
        private readonly RectTransform _nameRect, _countRect;
        private readonly Button _button;
        private readonly Image _icon;
        private readonly Text _name, _count, _arrowText;
        private readonly RectTransform _shift;
        private TreeRow _row;

        public TreeCell(InventoryScreen s, Slot parent) : base(parent, "Row")
        {
            _s = s;
            _line = Parts.Box(Slot, "Line", 0, 5, 0, 5);
            s._p.Fill(_line, Parts.Mid, round: false).InteractionTarget.Value = false;
            _body = Parts.Box(Slot, "Body");
            _ring = Parts.Box(_body, "Ring");
            s._p.Fill(_ring, RadiantUI_Constants.Hero.PURPLE);
            var fill = s._p.Fill(Parts.Box(_body, "Fill", 2, 2, 2, 2), Parts.Dark);
            _button = Parts.Press(Slot, fill, Press, inScroll: true);
            var shift = Parts.Box(_body, "Shift");
            _shift = shift.GetComponent<RectTransform>();
            _arrow = Parts.Fixed(shift, "Open or close", new float2(0, 0), 4, 3, 38, 44);
            Parts.Press(_arrow, s._p.Fill(Parts.Box(_arrow, "Fill", 0, 4, 0, 4), Parts.Dark), Toggle, inScroll: true);
            _arrowText = Parts.Label(Parts.Box(_arrow, "Text"), "▶", 16, Parts.Light, Alignment.MiddleCenter);
            _icon = s._p.Icon(Parts.Fixed(shift, "Icon", new float2(0, 0.5f), 44, -13, 26, 26), OfficialAssets.Common.Icons.Folder);
            _name = Parts.Label(Parts.Box(shift, "Name", 80, 4, 58, 4), "", 22, Parts.Light, Alignment.MiddleLeft, shrinkTo: 13);
            _count = Parts.Label(Parts.Box(_body, "Count", 200, 0, 12, 0), "", 18, Parts.Dim, Alignment.MiddleRight);
            _nameRect = _name.Slot.GetComponent<RectTransform>();
            _countRect = _count.Slot.GetComponent<RectTransform>();
            _handle = Parts.Fixed(_body, "Drag", new float2(1, 0), -40, 3, 37, 44);
            _hold = Parts.Press(_handle, s._p.Fill(Parts.Box(_handle, "Fill"), Parts.Mid), () => { if (_row.Folder != null) s.Drag(this, _row.Folder); });
            _hold.LocalPressing += (_, e) => { if (s._dragCell == this) Safe(() => s.DragTo(e.localPoint)); };
            _hold.LocalReleased += (_, e) => { if (s._dragCell == this) Safe(() => s.Drop(true)); };
            for (int i = -1; i <= 1; i++) s._p.Fill(Parts.Fixed(_handle, "Bar", new float2(0.5f, 0.5f), -9, i * 7 - 1.5f, 18, 3), Parts.Light, round: false).InteractionTarget.Value = false;
        }

        public bool Held => _hold.IsPressed.Value;

        private static void Safe(Action a) { try { a(); } catch (Exception e) { InventoryPlus.Problem("Dragging failed", e); } }

        public void Bind(TreeRow r)
        {
            _row = r;
            Slot.Name = r.Folder != null ? "Folder: " + r.Folder.Plain : r.Line ? "Line" : r.Name;
            _line.ActiveSelf = r.Line;
            _body.ActiveSelf = !r.Line;
            _button.Enabled = !r.Line;
            if (r.Line) return;
            _button.PassThroughVerticalMovement.Value = !Desktop || r.Folder?.Parent == null;    // on desktop a held button drags the folder, the wheel scrolls
            bool on = !_s.A.Wide && _s.A.View.Kind == r.Kind && _s.A.View.Folder == r.Folder;
            _ring.ActiveSelf = on;
            _button.ColorDrivers[0].SetColors(on ? RadiantUI_Constants.Sub.PURPLE : Parts.Dark);
            _shift.OffsetMin.Value = new float2(r.Depth * 24, 0);
            _arrow.ActiveSelf = r.Folder?.Subs.Count > 0;
            _arrowText.Content.Value = r.Folder?.Open == true ? "▼" : "▶";
            _icon.Sprite.Target = _s._p.Icon(r.Icon!);
            _icon.Tint.Value = r.Folder?.Link == true ? RadiantUI_Constants.Hero.CYAN : r.Folder is { Parent: null } || r.Folder != null ? RadiantUI_Constants.Hero.YELLOW : Parts.Light;
            bool drag = FoldersBy == FolderOrder.Mine && r.Folder?.Parent?.Subs.Count > 1;
            float room = drag ? 32 : 0;
            _handle.ActiveSelf = drag;
            _handle.Name = "Drag: " + r.Name;
            _nameRect.OffsetMax.Value = new float2(-58 - room, _nameRect.OffsetMax.Value.y);
            _countRect.OffsetMax.Value = new float2(-12 - room, _countRect.OffsetMax.Value.y);
            int fits = Math.Max(9, (int)((TreeW - Pad * 2 - 138 - room - r.Depth * 24) / 8.6f));    // letters on a line at a size that is still easy to read
            _name.Content.Value = OwnLines(r.Folder?.Plain.Length > fits ? Logic.Wrap(r.Folder.Plain, fits, 2) : r.Name.Trim());
            _name.Color.Value = _s.Faded(r.Folder) ? Parts.Dim : Parts.Light;
            _count.Content.Value = r.Folder is { Moving: true } ? "…" : r.Folder is { } f && (f.Loaded || f.Items.Count > 0) ? f.Items.Count.ToString() : r.Kind == Kind.Favourites ? _s.FavouriteCount.ToString() : "";
        }

        private void Press()
        {
            if (_row.Line) return;
            if (_s._carry != null) return;
            if (_row.Folder is { } f)
            {
                void Open() { if (!f.Gone && (_s.A.View.Folder != f || _s.A.View.Query.Length > 0)) _s.OpenFolder(f); }
                if (f.Parent == null || !_s.MayPull(_s.A, null, f, Open)) Open();    // with the mouse it opens when let go, because it may be a drag
            }
            else _s.Go(new View(_row.Kind, null, ""));
        }

        private void Toggle()
        {
            if (_row.Folder == null) return;
            _row.Folder.Open = !_row.Folder.Open;
            _s.Refresh(Part.Tree);
        }
    }
}
