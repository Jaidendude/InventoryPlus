// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using ResoniteModLoader;
using SkyFrost.Base;

namespace InventoryPlus;

// One folder on the page, with its own place, history and ticks. There are two; the second shows only in the two-folder view.
internal sealed partial class InventoryScreen
{
    private sealed class Shelf
    {
        public readonly InventoryScreen S;
        public readonly Pane Pane;
        private readonly Slot _head, _crumbs;
        public readonly Text Empty;
        public readonly CellPool<FolderCell> FolderCells;
        public readonly CellPool<ItemCell> TileCells, RowCells;

        public View View = new(Kind.Folder, null, "");
        public readonly Stack<View> Back = new();
        public Item? Item;
        public Folder? Folder;
        public readonly List<Item> Ticked = new();
        public List<Folder> Folders = new();
        public List<Item> Items = new();
        public Plan Plan = new(1, 0, 0, false, 3);
        public Sort SearchSort = Sort.BestMatch;
        public readonly List<(Slot Slot, Folder Folder)> Path = new();    // the folders along the top; things can be dropped on them
        private object? _crumbKey;

        public Shelf(InventoryScreen s, Slot root, string name)
        {
            S = s;
            Pane = new Pane(s._p, root.AddSlot(name), Pad);
            _crumbs = Parts.Strip(Pane.Frame, "Path", 10, 52, Pad, Pad);
            Parts.Row(_crumbs, 8, Alignment.MiddleLeft);
            _head = Pane.Content.AddSlot("Headings");
            _head.AttachComponent<RectTransform>();
            Empty = Parts.Label(Parts.Box(Pane.Frame, "Message", 40, 60, 40, 40), "", 26, Parts.Dim, Alignment.MiddleCenter);
            Empty.InteractionTarget.Value = false;
            FolderCells = new(() => new FolderCell(this, Pane.Content));
            TileCells = new(() => new ItemCell(this, Pane.Content, list: false));
            RowCells = new(() => new ItemCell(this, Pane.Content, list: true));
            Pane.Scroll.NormalizedPosition.Changed += _ => s.Scrolled();
            Pane.OnEmpty(() => s.PressNothing(this));
        }

        public bool Wide => S.Everything && !S.Two && View.Query.Length > 0;
        public bool ShowWhere => Wide || View.Kind != Kind.Folder;
        public Sort Order => View.Query.Length > 0 ? SearchSort : View.Kind == Kind.Recent ? Sort.NewestFirst : InventoryPlus.Get(InventoryPlus.SortBy) is var s && s == Sort.BestMatch ? Sort.OldestFirst : InventoryPlus.Get(InventoryPlus.SortBy);
        /// <summary>Can items be put in a place of your own here? Only when that order is what is being shown.</summary>
        public bool Arranging => Order == Sort.Mine && View is { Kind: Kind.Folder, Folder.CanChange: true, Query: "" };

        /// <summary>What the buttons work on: the ticked items, or else the one picked.</summary>
        public List<Item> Chosen => Ticked.Count > 0 ? Ticked.ToList() : Item != null ? new() { Item } : new();

        public void Deselect() { Item = null; Folder = null; Ticked.Clear(); }

        /// <summary>Drops what is no longer there from the selection.</summary>
        public void Check()
        {
            if (View.Folder is { Gone: true } gone)
            {
                var up = gone;
                while (up.Gone && up.Parent != null) up = up.Parent;
                View = View with { Folder = up };
            }
            static bool There(Item i) => !i.In.Gone && i.In.Items.Contains(i);
            if (Item != null && !There(Item)) Item = null;
            Ticked.RemoveAll(i => !There(i));
            if (Folder?.Gone == true) Folder = null;
        }

        public void Tick(Item i) { if (!Ticked.Remove(i)) Ticked.Add(i); Item = null; Folder = null; }

        // ---- finding and drawing ----

        public void FindItems()
        {
            string[] terms = Logic.Terms(View.Query);
            IEnumerable<Folder> folders = Array.Empty<Folder>();
            IEnumerable<Item> items = Array.Empty<Item>();
            var mine = S._mine?.Root;
            var root = View.Folder?.Root ?? mine;
            if (Wide && root != null)
            {
                var all = root.All().ToList();
                folders = S._tab == Tab.All ? all.Where(f => f != root) : folders;
                items = all.SelectMany(f => f.Items);
            }
            else if (View.Kind == Kind.Folder && View.Folder != null) (folders, items) = (Arranged(View.Folder), View.Folder.Items);
            else if (View.Kind == Kind.Recent && mine != null) items = mine.All().SelectMany(f => f.Items).OrderByDescending(i => i.Saved).Take(RecentCount);
            else if (View.Kind == Kind.Favourites && mine != null) items = mine.All().SelectMany(f => f.Items).Where(S.IsFavourite);
            if (S._tab != Tab.All) items = items.Where(i => i.Tab == S._tab);
            if (terms.Length > 0)
            {
                folders = folders.Select(f => (f, m: Logic.Match(f.Plain, terms))).Where(x => x.m >= 0).OrderBy(x => x.m).ThenBy(x => x.f.Plain, StringComparer.CurrentCultureIgnoreCase).Select(x => x.f);
                items = items.Where(i => Logic.Match(i.Plain, terms) >= 0);
            }
            Folders = folders.ToList();
            Items = Logic.Order(items, Order, terms, Order == Sort.Mine && View.Kind == Kind.Folder && View.Folder != null ? Store.Order(View.Folder.OrderKey) : null);
            if (Order == Sort.Size) foreach (var i in Items) S.NeedSize(i);
            Plan = new Plan(Math.Max(300, Pane.W - Pad * 2), Folders.Count, Items.Count, S.ListView, S.Size);
            Pane.SetHeight(Plan.Height);
        }

        public void DrawItems(bool rebind)
        {
            float top = Pane.Top, bottom = top + Pane.ViewH;
            int budget = MakePerUpdate;
            var terms = Logic.Terms(View.Query);
            var (f0, f1) = Plan.FoldersIn(top, bottom);
            bool all = FolderCells.Show(f0, f1, rebind, Plan.FolderAt, (c, i) => c.Bind(Folders[i], terms), ref budget);
            var (i0, i1) = Plan.ItemsIn(top, bottom);
            var use = Plan.List ? RowCells : TileCells;
            var other = Plan.List ? TileCells : RowCells;
            int none = 0;
            other.Show(0, 0, false, Plan.ItemAt, (_, _) => { }, ref none);
            all &= use.Show(i0, i1, rebind, Plan.ItemAt, (c, i) => c.Bind(Items[i], i, terms), ref budget);
            Pane.DrawBar();
            if (rebind) DrawHead();
            if (!all) S.Scrolled();
            if (!rebind) return;
            Empty.Content.Value =
                S._mine == null ? "Sign in to see your inventory" :
                Folders.Count + Items.Count > 0 ? "" :
                View.Kind == Kind.Folder && !Wide && View.Folder is { Loaded: false, Stale: false } ? "Loading…" :
                View.Folder is { Stale: true, Loaded: false } && !Wide ? "Could not reach this folder" :
                View.Query.Length > 0 ? (Wide && S.LibraryOf(View.Folder) is { Finished: false } ? "Still looking…" : "Nothing found") :
                S._tab != Tab.All ? "Nothing of this kind here" : View.Kind == Kind.Favourites ? "No favourites set" : "This folder is empty";
        }

        private void DrawHead()
        {
            bool show = Plan.List && Items.Count > 0;
            _head.ActiveSelf = show;
            if (!show) return;
            Parts.Place(_head.GetComponent<RectTransform>(), (0, Plan.ItemsTop - Plan.L.HeadH - Plan.RowGap, Plan.Width, Plan.L.HeadH));
            _head.DestroyChildren();
            var order = Order;
            foreach (var c in Columns(Plan, ShowWhere))
            {
                var s = Parts.Fixed(_head, "Column: " + c.Name, new float2(0, 0), c.X, 0, c.W, Plan.L.HeadH);
                Sort? sort = c.Name switch { "Name" => Sort.Name, "Type" => Sort.Type, "Size" => Sort.Size, "Saved" => order == Sort.NewestFirst ? Sort.OldestFirst : Sort.NewestFirst, _ => null };
                bool on = c.Name == "Saved" ? order is Sort.NewestFirst or Sort.OldestFirst : sort == order;
                string mark = !on ? "" : order is Sort.Name or Sort.Type or Sort.OldestFirst ? "  ▲" : "  ▼";
                var fill = S._p.Fill(Parts.Box(s, "Fill", -8, 2, 0, 2), Parts.Dark);
                if (sort != null && View.Kind != Kind.Recent) Parts.Press(s, fill, () => { S.Use(this); S.SetSort(sort.Value); }, inScroll: true);
                Parts.Label(Parts.Box(s, "Text"), c.Name + mark, Plan.L.RowFont, RadiantUI_Constants.Hero.YELLOW, Alignment.MiddleLeft);
            }
        }

        /// <summary>The way back and the folders above this one: on the top line of the page, or on top of the pane when there are two.</summary>
        public void DrawPath()
        {
            var row = S.Two ? _crumbs : S._crumbs;
            _crumbs.ActiveSelf = S.Two;
            float width = S.PageW, room = S.Two ? Pane.W - Pad * 2 - 90 : width - Edge * 2 - SearchW - 330 - 130;
            var key = (View, Wide, S.Two, width, S.Two && S.A == this, string.Join("|", View.Folder?.Chain().Select(f => f.Plain) ?? Array.Empty<string>()));
            if (Equals(key, _crumbKey)) return;    // so it does not flicker while folders are being read
            _crumbKey = key;
            row.DestroyChildren();
            Path.Clear();
            S._p.Pill(row, "Back", S.Two ? "◀" : "◀  Back", RadiantUI_Constants.Sub.RED, RadiantUI_Constants.Hero.RED, () => S.GoBack(this));
            void Title(string t) => S._p.Pill(row, t, t, Parts.Mid, Parts.Light, () => S.Use(this), on: true);
            if (Wide) { Title("Search results"); return; }
            if (View.Kind != Kind.Folder) { Title(View.Kind.ToString()); return; }
            if (View.Folder == null) return;
            // Keep as many of the last folders as fit
            var chain = View.Folder.Chain().ToList();
            int from = chain.Count - 1;
            float used = Width(chain[from]);
            while (from > 0 && used + Width(chain[from - 1]) < room - 60) used += Width(chain[--from]);
            void Add(Folder f, string name, string text, bool on) => Path.Add((S._p.Pill(row, name, text, Parts.Mid, RadiantUI_Constants.Hero.YELLOW, () => S.OpenFolder(f, this), on).Slot, f));
            if (from > 0) Add(chain[from - 1], "Folder above", "…", false);
            for (int i = from; i < chain.Count; i++)
            {
                if (i > 0) { var s = row.AddSlot("Then"); s.AttachComponent<RectTransform>(); Parts.Label(s, "›", 26, Parts.Dim, Alignment.MiddleCenter); }
                Add(chain[i], "Path: " + chain[i].Plain, Logic.Cut(chain[i].Plain, 26), i == chain.Count - 1);
            }
            static float Width(Folder f) => Math.Min(26, f.Plain.Length) * 13 + 70;
        }

        public void ForgetPath() => _crumbKey = null;

        public void ScrollTo(int index)
        {
            if (index < 0) return;
            var (_, y, _, h) = Plan.ItemAt(index);
            Pane.ScrollTo(y + h / 2 - Pane.ViewH / 2);
        }
    }

    private readonly record struct Column(string Name, float X, float W);

    private static IEnumerable<Column> Columns(Plan plan, bool where)
    {
        float x = plan.Width - Pad, scale = plan.L.RowFont / 22, name0 = plan.TickW + plan.L.RowH * 1.24f + 14;
        bool narrow = plan.Width < 1100;    // two folders side by side
        var right = where && !narrow ? new[] { ("Saved", 150f), ("Size", 110f), ("Type", 150f), ("Where it is", 330f) } : where ? new[] { ("Saved", 150f), ("Where it is", 250f) } : new[] { ("Saved", narrow ? 150f : 170f), ("Size", narrow ? 100f : 130f), ("Type", narrow ? 140f : 170f) };
        foreach (var (name, w) in right) { x -= w * scale; yield return new Column(name, x, w * scale); x -= Pad * scale; }
        yield return new Column("Name", name0, x - name0);
    }

    /// <summary>A rounded panel that scrolls, with a thin bar showing the place.</summary>
    internal sealed class Pane
    {
        public readonly Slot Frame, Content;
        public readonly ScrollRect Scroll;
        public float X, Y, W, ViewH, ViewY;
        private readonly float _pad;
        private readonly RectTransform _frame, _view, _place, _rect, _thumb;
        private readonly Slot _mark;
        private readonly Image _markFill;
        private float _height;
        private RectTransform? _ground;

        public Pane(Parts p, Slot frame, float pad)
        {
            Frame = frame;
            _pad = pad;
            _frame = frame.GetComponentOrAttach<RectTransform>();
            Own(frame);
            p.Fill(Parts.Box(frame, "Fill"), Parts.Dark);
            var view = Parts.Box(frame, "View", pad, pad, pad, pad);
            _view = view.GetComponent<RectTransform>();
            Scroll = ScrollRect.CreateScrollRect<Image>(view, out Content, out var mask, out var graphic);
            mask.ShowMaskGraphic.Value = false;
            _rect = Content.GetComponentOrAttach<RectTransform>();
            _rect.AnchorMin.Value = new float2(0, 1);
            _rect.AnchorMax.Value = new float2(1, 1);
            Scroll.Alignment = Alignment.TopLeft;
            var bar = Own(Parts.Box(frame, "Place", 0, pad, 0, pad));
            _place = bar.GetComponent<RectTransform>();
            var thumb = bar.AddSlot("Thumb");
            _thumb = thumb.AttachComponent<RectTransform>();
            p.Fill(thumb, RadiantUI_Constants.Neutrals.DARKLIGHT).InteractionTarget.Value = false;
            _thumb.OffsetMin.Value = new float2(-11, 0);
            _thumb.OffsetMax.Value = new float2(-4, 0);
            _mark = Content.AddSlot("Lands here");
            _mark.AttachComponent<RectTransform>();
            _mark.OrderOffset = 1000;
            _markFill = p.Fill(_mark, RadiantUI_Constants.Hero.GREEN);
            _markFill.InteractionTarget.Value = false;
            _mark.ActiveSelf = false;
        }

        /// <summary>Calls "act" for a click on the empty space between and below the contents. Holding and moving there still scrolls.</summary>
        public void OnEmpty(Action act)
        {
            var ground = Content.AddSlot("Empty space");
            ground.OrderOffset = -1000;
            _ground = ground.AttachComponent<RectTransform>();
            ground.AttachComponent<Image>().Tint.Value = colorX.Clear;
            var b = ground.AttachComponent<Button>();
            b.ColorDrivers.Clear();    // never lights up
            b.HoverVibrate.Value = b.PressVibrate.Value = VibratePreset.None;
            b.PassThroughHorizontalMovement.Value = b.PassThroughVerticalMovement.Value = true;
            float2? from = null;
            b.LocalPressed += (_, e) => from = e.localPoint;
            b.LocalReleased += (_, e) =>
            {
                bool click = from is { } f && MathX.Distance(f, e.localPoint) < 14;
                from = null;
                if (!click) return;
                try { act(); } catch (Exception x) { InventoryPlus.Problem("A click on empty space failed", x); }
            };
        }

        /// <summary>Puts the panel on the page. "Head" is room kept free at its top.</summary>
        public void Put(float x, float y, float w, float h, float head)
        {
            (X, Y, W) = (x, y, w);
            ViewY = y + _pad + head;
            ViewH = h - _pad * 2 - head;
            Parts.Place(_frame, (x, y, w, h));
            _view.OffsetMax.Value = _place.OffsetMax.Value = new float2(0, -_pad - head);
            _view.OffsetMax.Value = new float2(-_pad, -_pad - head);
        }

        public float Top => Math.Max(0, _height - ViewH) * MathX.Clamp01(Scroll.NormalizedPosition.Value.y);

        /// <summary>Is this place on the page over what scrolls (or its edge)?</summary>
        public bool Over(float x, float y) => x >= X && x < X + W && y >= ViewY - _pad && y < ViewY + ViewH + _pad;

        /// <summary>From a place on the page to one in the contents.</summary>
        public (float x, float y) Inside(float x, float y) => (x - X - _pad, Math.Clamp(y - ViewY, 0, ViewH) + Top);

        /// <summary>While something is dragged near the top or bottom edge the contents scroll along, faster further out.</summary>
        public void EdgeScroll(float y, float delta)
        {
            float inView = y - ViewY, past = inView < 45 ? inView - 45 : inView > ViewH - 45 ? inView - ViewH + 45 : 0;
            if (past != 0) ScrollTo(Math.Max(0, Top + Math.Clamp(past * 10, -900, 900) * Math.Min(0.1f, delta)));
        }

        /// <summary>Shows where something lands: a solid line, or a green veil over the folder it goes into.</summary>
        public void Mark((float, float, float, float)? where, bool line = false)
        {
            if (_mark.ActiveSelf != where.HasValue) _mark.ActiveSelf = where.HasValue;
            if (where == null) return;
            Parts.Place(_mark.GetComponent<RectTransform>(), where.Value);
            _markFill.Tint.Value = RadiantUI_Constants.Hero.GREEN.SetA(line ? 1f : 0.35f);
        }

        public void SetHeight(float h)
        {
            _height = h;
            _rect.OffsetMin.Value = new float2(0, -Math.Max(h, 1));
            _rect.OffsetMax.Value = float2.Zero;
            if (_ground != null) Parts.Place(_ground, (0, 0, W - _pad * 2, Math.Max(h, ViewH)));
            if (h <= ViewH) Scroll.NormalizedPosition.Value = float2.Zero;
        }

        public void ScrollTo(float top) => Scroll.NormalizedPosition.Value = new float2(0, _height <= ViewH ? 0 : MathX.Clamp01(top / (_height - ViewH)));

        public void DrawBar()
        {
            bool need = _height > ViewH + 1;
            _thumb.Slot.ActiveSelf = need;
            if (!need) return;
            float size = Math.Max(0.06f, ViewH / _height), at = (1 - size) * MathX.Clamp01(Scroll.NormalizedPosition.Value.y);
            _thumb.AnchorMin.Value = new float2(1, 1 - at - size);
            _thumb.AnchorMax.Value = new float2(1, 1 - at);
        }
    }

    private sealed class FolderCell : Cell
    {
        private readonly Shelf _h;
        private readonly InventoryScreen _s;
        private readonly Slot _frame, _veil;
        private readonly RectTransform _fillRect;
        private readonly Button _button;
        private readonly Image _icon;
        private readonly Text _name;
        private readonly RectTransform _iconRect;
        private int _size;
        private Folder? _folder;

        public FolderCell(Shelf h, Slot parent) : base(parent, "Folder")
        {
            _h = h;
            _s = h.S;
            _frame = Parts.Box(Slot, "Frame");
            _s._p.Fill(_frame, RadiantUI_Constants.Hero.GREEN);
            var fill = Parts.Box(Slot, "Fill");
            _fillRect = fill.GetComponent<RectTransform>();
            _button = Parts.Press(Slot, _s._p.Fill(fill, RadiantUI_Constants.Sub.YELLOW), () => { if (_folder != null) _s.PressFolder(_h, _folder); }, inScroll: true);
            _icon = _s._p.Icon(Parts.Fixed(Slot, "Icon", new float2(0, 0.5f), 16, -14, 28, 28), OfficialAssets.Common.Icons.Folder);
            _iconRect = _icon.Slot.GetComponent<RectTransform>();
            _name = Parts.Label(Parts.Box(Slot, "Name", 56, 5, 12, 5), "", 22, Parts.Light, Alignment.MiddleLeft, shrinkTo: 13);
            _veil = Parts.Box(Slot, "Veil");
            _s._p.Fill(_veil, Parts.Dark.SetA(0.6f)).InteractionTarget.Value = false;
        }

        public void Bind(Folder f, string[] terms)
        {
            _folder = f;
            var look = _h.Plan.L;
            float icon = look.FolderFont * 1.27f, edge = look.FolderFont * 0.7f, text0 = edge + icon + look.FolderFont * 0.5f;
            if (_size != _h.Plan.Size)
            {
                _size = _h.Plan.Size;
                _iconRect.OffsetMin.Value = new float2(edge, -icon / 2);
                _iconRect.OffsetMax.Value = new float2(edge + icon, icon / 2);
                Parts.Resize(_name, look.FolderFont, new float2(text0, 2), new float2(-edge * 0.7f, -2));
            }
            Slot.Name = "Open: " + f.Plain;
            _button.PassThroughVerticalMovement.Value = !Desktop;
            _veil.ActiveSelf = _s.Faded(f);
            bool on = _h.Folder == f;
            _frame.ActiveSelf = on;
            Inset(_fillRect, on ? 3 : 0);
            colorX text = on ? RadiantUI_Constants.Hero.GREEN : f.Link ? RadiantUI_Constants.Hero.CYAN : RadiantUI_Constants.Hero.YELLOW;
            _button.ColorDrivers[0].SetColors(on ? RadiantUI_Constants.Sub.GREEN : f.Link ? RadiantUI_Constants.Sub.CYAN : RadiantUI_Constants.Sub.YELLOW);
            _icon.Sprite.Target = _s._p.Icon(f.Link ? OfficialAssets.Graphics.Icons.General.Chainlink : OfficialAssets.Common.Icons.Folder);
            _icon.Tint.Value = text;
            _name.Color.Value = text;
            int fits = Math.Max(9, (int)((_h.Plan.FolderW - text0 - edge * 0.7f) / (look.FolderFont * 0.42f)));
            string wrapped = Logic.Wrap(f.Plain, fits, 2);
            _name.Content.Value = OwnLines(terms.Length > 0 ? Logic.Highlight(wrapped, terms, 200, "<color=#ffffff>", "</color>") : f.Plain.Length > fits ? wrapped : f.Label.Trim());
        }
    }

    /// <summary>Keeps the game from breaking a one-line name itself, which leaves it crooked. Not on names with our own breaks: the game would shrink those as if they were one line.</summary>
    private static string OwnLines(string s) => s.Contains('\n') ? s : "<nobr>" + s + "</nobr>";

    private static void Inset(RectTransform r, float by) { r.OffsetMin.Value = new float2(by, by); r.OffsetMax.Value = new float2(-by, -by); }

    private sealed class ItemCell : Cell
    {
        private readonly Shelf _h;
        private readonly InventoryScreen _s;
        private readonly bool _list;
        private readonly Slot _frame, _star, _tick, _mark, _veil;
        private readonly RectTransform _fillRect, _picRect, _starRect, _tickRect, _boxRect;
        private readonly Button _button, _tickButton;
        private readonly Text _markText;
        private int _size;
        private readonly Picture _picture;
        private readonly Text _name;
        private readonly Dictionary<string, Text> _columns = new();
        private Item? _item;

        public ItemCell(Shelf h, Slot parent, bool list) : base(parent, "Item")
        {
            _h = h;
            _s = h.S;
            _list = list;
            var p = _s._p;
            _frame = Parts.Box(Slot, "Frame");
            p.Fill(_frame, RadiantUI_Constants.Hero.GREEN);
            var fill = Parts.Box(Slot, "Fill");
            _fillRect = fill.GetComponent<RectTransform>();
            _button = Parts.Press(Slot, p.Fill(fill, Parts.Mid), () => { if (_item != null) _s.PressItem(_h, _item); }, inScroll: true);
            var pic = Slot.AddSlot("Picture");
            _picRect = pic.AttachComponent<RectTransform>();
            p.Fill(pic, Parts.Dark);
            _picture = new Picture(pic, 0);
            if (list)
            {
                _name = Parts.Label(Slot.AddSlot("Name"), "", 22, Parts.Light, Alignment.MiddleLeft, shrinkTo: 14);
                foreach (string c in new[] { "Where it is", "Type", "Size", "Saved" }) _columns[c] = Parts.Label(Slot.AddSlot(c), "", 22, c == "Where it is" ? RadiantUI_Constants.Hero.YELLOW : Parts.Dim, Alignment.MiddleLeft, shrinkTo: 12);
                _star = Parts.Fixed(Slot, "Favourite", new float2(0, 0.5f), 56, 3, 26, 26);
            }
            else
            {
                var name = Slot.AddSlot("Name");
                var r = name.AttachComponent<RectTransform>();
                r.AnchorMax.Value = new float2(1, 0);
                r.OffsetMin.Value = new float2(8, 6);
                r.OffsetMax.Value = new float2(-8, 58);
                _name = Parts.Label(name, "", 20, Parts.Light, Alignment.MiddleCenter, shrinkTo: 12);
                _star = Parts.Fixed(Slot, "Favourite", new float2(1, 1), -14 - 32, -14 - 32, 32, 32);
            }
            _starRect = _star.GetComponent<RectTransform>();
            p.Fill(_star, RadiantUI_Constants.Sub.PURPLE).InteractionTarget.Value = false;
            p.Icon(Parts.Box(_star, "Icon", 5, 5, 5, 5), OfficialAssets.Common.Icons.Star).InteractionTarget.Value = false;

            // The veil fades items that are being dragged; the tick box stays easy to hit because the clear area around it counts too
            _veil = Parts.Box(Slot, "Veil");
            p.Fill(_veil, Parts.Dark.SetA(0.7f)).InteractionTarget.Value = false;
            _tick = Slot.AddSlot("Tick");
            _tickRect = _tick.AttachComponent<RectTransform>();
            p.Fill(_tick, colorX.Clear, round: false);
            var box = _tick.AddSlot("Box");
            _boxRect = box.AttachComponent<RectTransform>();
            p.Fill(box, Parts.Light);
            var inner = p.Fill(Parts.Box(box, "Fill", 2, 2, 2, 2), Parts.Dark);
            _tickButton = Parts.Press(_tick, inner, () => { if (_item != null) _s.PressTick(_h, _item); }, inScroll: true);
            _mark = Parts.Box(box, "Mark");
            _markText = Parts.Label(_mark, "✓", 20, colorX.White, Alignment.MiddleCenter);
            _markText.InteractionTarget.Value = false;
        }

        public void Bind(Item i, int index, string[] terms)
        {
            _item = i;
            var plan = _h.Plan;
            var look = plan.L;
            if (_size != plan.Size)
            {
                _size = plan.Size;
                float star = _list ? look.RowH * 0.42f : look.Pad * 4;
                if (_list) { _starRect.OffsetMin.Value = new float2(plan.TickW + look.RowH * 1.24f + 6 - star, 2); _starRect.OffsetMax.Value = _starRect.OffsetMin.Value + star; }
                else
                {
                    _starRect.OffsetMax.Value = new float2(-look.Pad * 1.75f, -look.Pad * 1.75f);
                    _starRect.OffsetMin.Value = _starRect.OffsetMax.Value - star;
                    Parts.Resize(_name, look.TileFont, new float2(look.Pad, look.Pad - 1), new float2(-look.Pad, look.Pad - 1 + plan.NameH));
                }
                float edge = _list ? look.RowH * 0.56f : Math.Clamp(look.TilePitch * 0.17f, 19, 32), inset = _list ? (look.RowH - edge) / 2 : look.Pad + 4, area = _list ? look.RowH : edge * 1.45f + inset;
                Parts.Place(_tickRect, (0, 0, _list ? plan.TickW + 6 : area, area));
                Parts.Place(_boxRect, (inset, inset, edge, edge));
                _markText.Size.Value = _markText.AutoSizeMax.Value = _markText.AutoSizeMin.Value = edge * 0.72f;
            }
            Slot.Name = "Item: " + i.Plain;
            _button.PassThroughVerticalMovement.Value = !Desktop;    // on desktop a held button drags the item, the wheel scrolls
            _tick.Name = "Tick: " + i.Plain;
            bool ticked = _h.Ticked.Contains(i), on = ticked || _h.Item == i;
            _frame.ActiveSelf = on;
            Inset(_fillRect, on ? 3 : 0);
            _button.ColorDrivers[0].SetColors(on ? RadiantUI_Constants.Sub.GREEN : !_list ? Parts.Mid : index % 2 == 0 ? Parts.RowA : Parts.RowB);
            _tickButton.ColorDrivers[0].SetColors(ticked ? RadiantUI_Constants.Sub.GREEN : Parts.Dark);
            _mark.ActiveSelf = ticked;
            _veil.ActiveSelf = _s._carry?.Items.Contains(i) == true;
            int fits = Math.Max(9, (int)((plan.TileW - look.Pad * 2) / (look.TileFont * 0.47f)));
            bool wrap = !_list && (i.Plain.Length > fits * 2 || i.Plain.Split(' ').Any(w => w.Length > fits));
            string plain = wrap ? Logic.Wrap(i.Plain, fits, 2) : i.Plain;
            string shownName = terms.Length > 0 ? Logic.Highlight(plain, terms) : wrap ? plain : i.Label;
            _name.Content.Value = wrap ? OwnLines(shownName) : shownName;
            _star.ActiveSelf = _s.IsFavourite(i);
            _s.Track(_picture, i.Picture);
            if (!_list) { Parts.Place(_picRect, (look.Pad, look.Pad, plan.TileW - look.Pad * 2, plan.PicH)); return; }
            Parts.Place(_picRect, (plan.TickW + 10, 4, (look.RowH - 8) * 1.24f, look.RowH - 8));
            _s.NeedSize(i);
            var shown = new HashSet<string>();
            foreach (var c in Columns(plan, _h.ShowWhere))
            {
                var t = c.Name == "Name" ? _name : _columns[c.Name];
                Parts.Place(t.Slot.GetComponentOrAttach<RectTransform>(), (c.X, -look.RowFont * 0.14f, c.W, look.RowH));
                t.Size.Value = t.AutoSizeMax.Value = look.RowFont;
                t.AutoSizeMin.Value = Math.Max(9.5f, look.RowFont * 0.6f);
                shown.Add(c.Name);
            }
            foreach (var (name, t) in _columns)
            {
                t.Slot.ActiveSelf = shown.Contains(name);
                t.Content.Value = name switch { "Type" => i.Kind, "Size" => Logic.Size(i.Size), "Saved" => Logic.Date(i.Saved), _ => Logic.Cut(i.In.Where, 70) };
            }
        }
    }
}
