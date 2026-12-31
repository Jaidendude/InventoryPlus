// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;

namespace InventoryPlus;

// Grabbing items and dropping them somewhere else. The hand holds an invisible stand-in; what you see is drawn on the page.
internal sealed partial class InventoryScreen
{
    private sealed record Load(List<Item> Items, Folder? Folder, Component Hand, Slot? StandIn);    // no stand-in: dragged with the left mouse button

    /// <summary>Where the pointer is: the folder it would go into, and in front of which item (null = at the end) if that can be chosen.</summary>
    private readonly record struct Aim(Folder? To, bool Placed, string? Before, string Hint, bool Good);

    private static readonly AccessTools.FieldRef<Canvas, Dictionary<Component, Canvas.InteractionData>> Pointers = AccessTools.FieldRefAccess<Canvas, Dictionary<Component, Canvas.InteractionData>>("_currentInteractions");

    private const double OpenAfter = 1.0;    // seconds of holding still over a folder before it opens

    private Load? _carry;
    private Aim _aim;
    private object? _over;
    private double _overSince;
    private readonly Card _card;

    /// <summary>A folder in the hand or being moved is drawn paler.</summary>
    private bool Faded(Folder? f) => f != null && (f.Moving || _carry?.Folder == f);

    /// <summary>The pointer's place on the page, from the top left; null if it is not on the page.</summary>
    private (float x, float y)? PointerOf(Component hand)
    {
        if (!Pointers(_screen.ScreenCanvas).TryGetValue(hand, out var data)) return null;
        var size = _screen.ScreenCanvas.Size.Value;
        return (data.position.x + size.x / 2, size.y / 2 - data.position.y);
    }

    /// <summary>Called when a hand or the mouse grabs on our page. Gives it a stand-in to hold if there is an item there.</summary>
    public IGrabbable? TakeHold(Component hand)
    {
        if (_carry != null || !_shown || _popup.ActiveSelf || PointerOf(hand) is not { } at) return null;
        if (!Two && _tree.Over(at.x, at.y) && at.x < _tree.X + TreeW) return RowAt(at.x, at.y) is { Folder: { Parent: not null } row } ? Give(A, null, row) : null;
        foreach (var s in Seen)
        {
            if (!s.Pane.Over(at.x, at.y)) continue;
            var (x, y) = s.Pane.Inside(at.x, at.y);
            int n = s.Plan.ItemUnder(x, y), m = s.Plan.FolderUnder(x, y);
            if (n >= 0 && n < s.Items.Count) return Give(s, s.Items[n], null);
            return m >= 0 && m < s.Folders.Count && s.Folders[m].Parent != null ? Give(s, null, s.Folders[m]) : null;
        }
        return null;

        IGrabbable Give(Shelf s, Item? item, Folder? folder)
        {
            _pull = null;
            var stand = _world.LocalUserSpace.AddSlot("Inventory item");
            stand.PersistentSelf = false;
            stand.AttachComponent<GrabbableSaveBlock>();    // it is only a stand-in: "save to inventory" must not work on it
            stand.AttachComponent<DestroyBlock>();          // "Destroy" and "Duplicate" in the hand menu neither
            stand.AttachComponent<DuplicateBlock>();
            var g = stand.AttachComponent<Grabbable>();
            g.DestroyOnRelease.Value = true;
            g.Receivable.Value = false;
            g.OnLocalReleased += _ => LetGo(true);
            Lift(s, item, folder, hand, stand);
            return g;
        }
    }

    private TreeRow? RowAt(float x, float y)
    {
        float at = _tree.Inside(x, y).y;
        int n = _rows.FindIndex(r => !r.Line && at >= r.Y && at < r.Y + 54);
        return n < 0 ? null : _rows[n];
    }

    private void Lift(Shelf s, Item? item, Folder? folder, Component hand, Slot? stand)
    {
        // A ticked item takes all ticked ones along, in the order they are shown
        var items = item == null ? new List<Item>() : s.Ticked.Contains(item) ? s.Items.Where(s.Ticked.Contains).Concat(s.Ticked.Except(s.Items)).ToList() : new List<Item> { item };
        Use(s);
        _carry = new Load(items, folder, hand, stand);
        _aim = default;
        _over = null;
        _lostAt = null;
        _card.Fill(items, folder);
        Refresh(Part.Items | Part.Tree);
        _world.RunInUpdates(1, Carrying);
    }

    // ---- desktop: hold the left mouse button and move. (There "grab" is the right button, which works too. In VR the trigger scrolls and the grip grabs.) ----

    private sealed record Pull(Shelf Shelf, Item? Item, Folder? Folder, Component Hand, float2 From, Action? Click);    // Click: what to do if it turns out to be no drag
    private Pull? _pull;
    private double? _lostAt;
    private static bool Desktop => !E.InputInterface.VR_Active;
    private static bool Down(Canvas.InteractionData d) => d.touch is EventState.Begin or EventState.Stay;

    /// <summary>An item or folder was pressed: it may become a drag. False if it cannot (VR, or not a real pointer).</summary>
    private bool MayPull(Shelf s, Item? i, Folder? f, Action? click)
    {
        if (!Desktop || _carry != null) return false;
        foreach (var (hand, d) in Pointers(_screen.ScreenCanvas))
        {
            if (!Down(d)) continue;
            _pull = new Pull(s, i, f, hand, d.position, click);
            _world.RunInUpdates(1, Pulling);
            return true;
        }
        return false;
    }

    private void Pulling()
    {
        if (_pull is not { } p) return;
        if (!_shown || _screen.IsDestroyed || !Pointers(_screen.ScreenCanvas).TryGetValue(p.Hand, out var d)) { _pull = null; return; }
        if (!Down(d))
        {
            _pull = null;
            p.Click?.Invoke();    // only pressed, not dragged
            return;
        }
        if (MathX.Distance(d.position, p.From) < 14) { _world.RunInUpdates(1, Pulling); return; }
        _pull = null;
        if (p.Folder is { Gone: false, Parent: not null } || p.Item != null && p.Shelf.Items.Contains(p.Item)) Lift(p.Shelf, p.Item, p.Folder, p.Hand, null);
    }

    /// <summary>Every update while something is held.</summary>
    private void Carrying()
    {
        if (_carry is not { } c) return;
        if (!_shown || _screen.IsDestroyed || c.StandIn?.IsDestroyed == true) { LetGo(false); return; }
        try { Follow(c); } catch (Exception e) { InventoryPlus.Problem("Dragging failed", e); LetGo(false); return; }
        if (_carry == c) _world.RunInUpdates(1, Carrying);
    }

    private void Follow(Load c)
    {
        _tree.Mark(null);
        foreach (var s in _shelves) s.Pane.Mark(null);
        if (PointerOf(c.Hand) is not { } at) 
        {
            _aim = default; _over = null; _card.Hide();
            // The mouse left the page: it may come back with the button still down, otherwise nothing is moved
            _lostAt ??= _world.Time.WorldTime;
            if (c.StandIn == null && _world.Time.WorldTime - _lostAt > 1.5) LetGo(false);
            return;
        }
        bool up = c.StandIn == null && !Down(Pointers(_screen.ScreenCanvas)[c.Hand]);
        if (up && _lostAt != null) { LetGo(false); return; }
        _lostAt = null;
        _aim = AimAt(c, at.x, at.y);
        _card.Show(at.x, at.y, _aim.Hint, _aim.Good, PageW);
        if (up) LetGo(true);
    }

    /// <summary>True once, after the pointer has stayed on the same thing for a moment.</summary>
    private bool Lingered(object what)
    {
        double now = _world.Time.WorldTime;
        if (!ReferenceEquals(_over, what)) { _over = what; _overSince = now; return false; }
        if (now - _overSince < OpenAfter) return false;
        _overSince = double.MaxValue;
        return true;
    }

    private Aim AimAt(Load c, float x, float y)
    {
        // The folder list on the left
        if (!Two && x >= _tree.X && x < _tree.X + TreeW && y >= _tree.Y && y < _tree.Y + MainH)
        {
            _tree.EdgeScroll(y, _world.Time.Delta);
            if (RowAt(x, y) is not { Folder: { } f } row) { _over = null; return new(null, false, null, "Drop on a folder", false); }
            if (Lingered(f) && f != c.Folder && !f.Open && f.Subs.Count > 0) { f.Open = true; Refresh(Part.Tree); }
            var aim = Into(c, f);
            if (aim.Good) _tree.Mark((0, row.Y, TreeW - Pad * 2, 50));
            return aim;
        }
        foreach (var s in Seen)
        {
            // The folders in the path above
            var middle = new float2(x - PageW / 2, H / 2 - y);
            foreach (var (slot, f) in s.Path)
            {
                if (slot.IsDestroyed) continue;
                var r = slot.GetComponent<RectTransform>().ComputeGlobalComputeRect();
                if (middle.x < r.xmin || middle.x > r.xmax || middle.y < r.ymin || middle.y > r.ymax) continue;
                if (Lingered(f) && s.View.Folder != f && f != c.Folder) OpenFolder(f, s);
                return Into(c, f);
            }
            if (!s.Pane.Over(x, y)) continue;
            s.Pane.EdgeScroll(y, _world.Time.Delta);
            var (px, py) = s.Pane.Inside(x, y);
            int n = s.Plan.FolderUnder(px, py);
            if (n >= 0 && n < s.Folders.Count)
            {
                var f = s.Folders[n];
                if (Lingered(f) && f != c.Folder) OpenFolder(f, s);
                var aim = Into(c, f);
                if (aim.Good) s.Pane.Mark(s.Plan.FolderAt(n));
                return aim;
            }
            _over = null;
            if (s.View.Kind != Kind.Folder || s.Wide || s.View.Folder is not { } here) return new(null, false, null, "Drop on a folder", false);
            bool same = c.Folder != null ? c.Folder.Parent == here : c.Items.All(i => i.In == here);
            if (c.Folder != null) return same ? new(null, false, null, FoldersBy == FolderOrder.Mine ? "Drop on a folder (to arrange folders, use the handles on the left)" : "Drop on a folder", false) : Into(c, here);
            if (s.Arranging && Logic.WhyNot(c.Items, here) == null)
            {
                var (at, gx, gy, gw, gh) = s.Plan.Gap(px, py);
                s.Pane.Mark((gx, gy, gw, gh), line: true);
                return new(here, true, Logic.Anchor(s.Items, at, c.Items), same ? "Let go to put it here" : "Let go to move " + Logic.Names(c.Items) + " here", true);
            }
            if (same) return new(null, false, null, s.View.Query.Length > 0 ? "Drop on a folder" : s.Order == Sort.Mine ? "Drop on a folder" : "Drop on a folder, or pick \"Sort: My order\" to arrange", false);
            return Into(c, here);
        }
        _over = null;
        return new(null, false, null, "Let go to leave it where it was", false);
    }

    private static Aim Into(Load c, Folder f)
    {
        if (c.Folder is { } held)
        {
            if (f == held) return new(null, false, null, "Drop on another folder", false);
            if (f == held.Parent) return new(null, false, null, "Already in " + Logic.Cut(f.Plain, 30), false);
            return Logic.WhyNot(held, f, held.Name) is { } no ? new(null, false, null, no, false) : new(f, false, null, "Let go to move into " + Logic.Cut(f.Plain, 30), true);
        }
        if (Logic.WhyNot(c.Items, f) is { } why) return new(null, false, null, why, false);
        return c.Items.All(i => i.In == f) ? new(null, false, null, "Already in " + Logic.Cut(f.Plain, 30), false) : new(f, false, null, "Let go to move into " + Logic.Cut(f.Plain, 30), true);
    }

    /// <summary>The hand let go, or the drag is off (keep = false): then everything stays where it was.</summary>
    private void LetGo(bool keep)
    {
        if (_carry is not { } c) return;
        _carry = null;
        var aim = _aim;
        _aim = default;
        _over = null;
        _card.Hide();
        _tree.Mark(null);
        foreach (var s in _shelves) s.Pane.Mark(null);
        if (c.StandIn is { IsDestroyed: false } stand) _world.RunInUpdates(1, () => { if (!stand.IsDestroyed) stand.Destroy(); });
        Refresh(Part.Items | Part.Tree);
        if (!keep) return;
        if (aim is { Good: true, To: { } into } && c.Folder is { } f) Relocate(f, into, f.Name);
        else if (aim is { Good: true, To: { } to }) Move(c.Items, to, aim.Placed, aim.Before);
        else if (aim.Hint is { Length: > 0 } why && !why.StartsWith("Let go") && !why.StartsWith("Drop on") && !why.StartsWith("Already in")) Say(why, bad: true);
    }

    /// <summary>The picture that follows the pointer, with the number of items and what letting go would do.</summary>
    private sealed class Card
    {
        private const float W = 150, Pic = 112, High = 152;
        private readonly InventoryScreen _s;
        private readonly Slot _slot, _badge, _hint, _folder;
        private readonly RectTransform _rect, _hintRect;
        private readonly Picture _picture;
        private readonly Text _name, _count, _hintText;
        private readonly Image _hintFill;

        public Card(InventoryScreen s, Slot root)
        {
            _s = s;
            _slot = Own(Parts.Fixed(root, "Held item", new float2(0, 1), 0, 0, W, High));
            _rect = _slot.GetComponent<RectTransform>();
            Image Still(Image i) { i.InteractionTarget.Value = false; return i; }
            Still(s._p.Fill(Parts.Box(_slot, "Frame"), RadiantUI_Constants.Hero.GREEN));
            Still(s._p.Fill(Parts.Box(_slot, "Fill", 3, 3, 3, 3), RadiantUI_Constants.Sub.GREEN));
            _picture = new Picture(Parts.Strip(_slot, "Picture", 8, Pic - 8, 8, 8), 0);
            _folder = Parts.Strip(_slot, "Folder", 22, Pic - 36, 36, 36);
            Still(s._p.Icon(_folder, OfficialAssets.Common.Icons.Folder, RadiantUI_Constants.Hero.YELLOW));
            _name = Parts.Label(Parts.Strip(_slot, "Name", Pic + 2, High - Pic - 6, 8, 8), "", 17, colorX.White, Alignment.MiddleCenter, shrinkTo: 10);
            _name.InteractionTarget.Value = false;
            _badge = Parts.Fixed(_slot, "How many", new float2(1, 1), -26, -20, 44, 44);
            Still(s._p.Fill(_badge, RadiantUI_Constants.Hero.GREEN));
            _count = Parts.Label(Parts.Box(_badge, "Text"), "", 22, Parts.Dark, Alignment.MiddleCenter, shrinkTo: 12);
            _count.InteractionTarget.Value = false;
            _hint = Parts.Strip(_slot, "Hint", High + 8, 44, 0, 0);
            _hintRect = _hint.GetComponent<RectTransform>();
            _hintFill = Still(s._p.Fill(_hint, Parts.Light));
            _hintText = Parts.Label(Parts.Box(_hint, "Text", 12, 0, 12, 0), "", 20, Parts.Dark, Alignment.MiddleCenter, shrinkTo: 12);
            _hintText.InteractionTarget.Value = false;
            _slot.ActiveSelf = false;
        }

        public void Fill(List<Item> items, Folder? folder)
        {
            _s.Track(_picture, folder == null ? items[0].Picture : null);
            _folder.ActiveSelf = folder != null;
            _name.Content.Value = OwnLines(Logic.Wrap(folder?.Plain ?? items[0].Plain, 16, 2));
            _badge.ActiveSelf = items.Count > 1;
            _count.Content.Value = items.Count.ToString();
        }

        public void Show(float x, float y, string hint, bool good, float page)
        {
            float wide = Math.Min(620, hint.Length * 11.5f + 34);
            // Beside the pointer, on the other side near the right and lower edge
            float left = x + 26 + Math.Max(W, wide) > page ? x - 26 - W : x + 26, top = Math.Min(y + 20, H - High - 60);
            _rect.OffsetMin.Value = new float2(left, -top - High);
            _rect.OffsetMax.Value = new float2(left + W, -top);
            bool flip = left < x;
            _hintRect.OffsetMin.Value = new float2(flip ? W - wide : 0, _hintRect.OffsetMin.Value.y);
            _hintRect.OffsetMax.Value = new float2(flip ? 0 : wide - W, _hintRect.OffsetMax.Value.y);
            if (_hintText.Content.Value != hint) _hintText.Content.Value = hint;
            _hintFill.Tint.Value = good ? Parts.Light : Parts.Dim;
            _hint.ActiveSelf = hint.Length > 0;
            _slot.ActiveSelf = true;
        }

        public void Hide() => _slot.ActiveSelf = false;
    }
}
