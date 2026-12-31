// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using Renderite.Shared;

namespace InventoryPlus;

/// <summary>Small building blocks for the screen: boxes, texts and buttons, in the dash's own colours.</summary>
internal sealed class Parts
{
    public static readonly colorX Dark = RadiantUI_Constants.Neutrals.DARK, Mid = RadiantUI_Constants.Neutrals.MID, Light = RadiantUI_Constants.Neutrals.LIGHT, Dim = colorX.FromHexCode("#9a9c9f"),
        Back = colorX.FromHexCode("#07090d").SetA(0.965f), RowA = colorX.FromHexCode("#1b2028"), RowB = colorX.FromHexCode("#20252d");

    public readonly SpriteProvider Round;
    private readonly Slot _assets;

    public Parts(Slot assets)
    {
        _assets = assets;
        Round = assets.AttachComponent<SpriteProvider>();
        Round.Texture.Target = assets.AttachTexture(OfficialAssets.Graphics.UI.Circle.Circle_, getExisting: true, uncompressed: false, directLoad: false, evenNull: false, TextureWrapMode.Clamp);
        Round.Borders.Value = float4.One * 0.5f;
        Round.FixedSize.Value = 24f;
    }

    public SpriteProvider Icon(Uri uri) => _assets.AttachSprite(uri);

    /// <summary>A box stretched over its parent, with the given distances from the edges.</summary>
    public static Slot Box(Slot parent, string name, float left = 0, float top = 0, float right = 0, float bottom = 0)
    {
        var s = parent.AddSlot(name);
        var r = s.AttachComponent<RectTransform>();
        r.OffsetMin.Value = new float2(left, bottom);
        r.OffsetMax.Value = new float2(-right, -top);
        return s;
    }

    /// <summary>A strip across the top of its parent: y down from the top, height h.</summary>
    public static Slot Strip(Slot parent, string name, float y, float h, float left, float right)
    {
        var s = parent.AddSlot(name);
        var r = s.AttachComponent<RectTransform>();
        r.AnchorMin.Value = new float2(0f, 1f);
        r.AnchorMax.Value = new float2(1f, 1f);
        r.OffsetMin.Value = new float2(left, -(y + h));
        r.OffsetMax.Value = new float2(-right, -y);
        return s;
    }

    /// <summary>A box of fixed size, x and y counted from a corner or edge given by the anchor (0,1 = top left).</summary>
    public static Slot Fixed(Slot parent, string name, float2 anchor, float x, float y, float w, float h)
    {
        var s = parent.AddSlot(name);
        var r = s.AttachComponent<RectTransform>();
        r.AnchorMin.Value = anchor;
        r.AnchorMax.Value = anchor;
        r.OffsetMin.Value = new float2(x, y);
        r.OffsetMax.Value = new float2(x + w, y + h);
        return s;
    }

    public static void Place(RectTransform r, (float x, float y, float w, float h) p)
    {
        r.AnchorMin.Value = new float2(0f, 1f);
        r.AnchorMax.Value = new float2(0f, 1f);
        r.OffsetMin.Value = new float2(p.x, -(p.y + p.h));
        r.OffsetMax.Value = new float2(p.x + p.w, -p.y);
    }

    public Image Fill(Slot s, colorX color, bool round = true)
    {
        var i = s.AttachComponent<Image>();
        i.Tint.Value = color;
        i.PreserveAspect.Value = false;
        if (round) { i.Sprite.Target = Round; i.NineSliceSizing.Value = NineSliceSizing.FixedSize; }
        return i;
    }

    public Image Icon(Slot s, Uri uri, colorX? tint = null)
    {
        var i = s.AttachComponent<Image>();
        i.Tint.Value = tint ?? colorX.White;
        i.Sprite.Target = Icon(uri);
        i.PreserveAspect.Value = true;
        return i;
    }

    public static Text Label(Slot s, string text, float size, colorX color, Alignment align, float shrinkTo = 0f)
    {
        var t = s.AttachComponent<Text>();
        t.Content.Value = text;
        t.Color.Value = color;
        t.Align = align;
        t.LineHeight.Value = 0.8f;
        t.AlignmentMode.Value = Elements.Assets.AlignmentMode.LineBased;    // otherwise names with and without a tail (g, y) sit at different heights
        t.Size.Value = size;
        // Centring by line leaves the letters a little low
        if (s.GetComponent<RectTransform>() is { } r) { r.OffsetMin.Value += new float2(0, size * 0.14f); r.OffsetMax.Value += new float2(0, size * 0.14f); }
        t.AutoSize = shrinkTo > 0f;
        t.AutoSizeMax.Value = size;
        t.AutoSizeMin.Value = shrinkTo > 0f ? shrinkTo : size;
        return t;
    }

    /// <summary>Sets the text size, and the box around it by its distance from the edges (or, for a strip, its offsets).</summary>
    public static void Resize(Text t, float size, float2 min, float2 max)
    {
        t.Size.Value = t.AutoSizeMax.Value = size;
        t.AutoSizeMin.Value = Math.Max(9.5f, size * 0.6f);
        var r = t.Slot.GetComponentOrAttach<RectTransform>();
        r.OffsetMin.Value = min + new float2(0, size * 0.14f);
        r.OffsetMax.Value = max + new float2(0, size * 0.14f);
    }

    public static Button Press(Slot s, Image fill, Action act, bool inScroll = false)
    {
        var b = s.AttachComponent<Button>();
        if (b.ColorDrivers.Count == 0) b.SetupBackgroundColor(fill.Tint);
        b.PassThroughHorizontalMovement.Value = false;
        b.PassThroughVerticalMovement.Value = inScroll;
        b.LocalPressed += (_, _) =>
        {
            try { act(); } catch (Exception e) { InventoryPlus.Problem("A button failed", e); }
        };
        return b;
    }

    public static HorizontalLayout Row(Slot s, float spacing, Alignment align, float pad = 0f)
    {
        var l = s.AttachComponent<HorizontalLayout>();
        l.Spacing.Value = spacing;
        l.PaddingLeft.Value = l.PaddingRight.Value = pad;
        l.ChildAlignment = align;
        l.ForceExpandWidth.Value = false;
        l.ForceExpandHeight.Value = true;
        return l;
    }

    /// <summary>A button as wide as its text, for use in a row. "On" gives it the purple outline.</summary>
    public Button Pill(Slot row, string name, string text, colorX back, colorX fore, Action act, bool on = false, Uri? icon = null)
    {
        var s = row.AddSlot(name);
        s.AttachComponent<RectTransform>();
        Row(s, 10f, Alignment.MiddleCenter, 20f).PaddingBottom.Value = 6f;
        if (on)
        {
            var ring = Box(s, "Ring");
            ring.AttachComponent<IgnoreLayout>();
            Fill(ring, RadiantUI_Constants.Hero.PURPLE);
            back = RadiantUI_Constants.Sub.PURPLE;
            fore = colorX.White;
        }
        float inset = on ? 2f : 0f;
        var fillSlot = Box(s, "Fill", inset, inset, inset, inset);
        fillSlot.AttachComponent<IgnoreLayout>();
        var fill = Fill(fillSlot, back);
        if (icon != null)
        {
            var i = s.AddSlot("Icon");
            i.AttachComponent<RectTransform>();
            var e = i.AttachComponent<LayoutElement>();
            e.MinWidth.Value = e.PreferredWidth.Value = 26f;
            Icon(i, icon);
        }
        if (text.Length > 0)
        {
            var t = s.AddSlot("Text");
            t.AttachComponent<RectTransform>();
            Label(t, text, 22f, fore, Alignment.MiddleCenter);
        }
        return Press(s, fill, act);
    }
}

/// <summary>One reusable tile, row or folder on the screen.</summary>
internal abstract class Cell
{
    public readonly Slot Slot;
    public readonly RectTransform Rect;
    protected Cell(Slot parent, string name) { Slot = parent.AddSlot(name); Rect = Slot.AttachComponent<RectTransform>(); }
}

/// <summary>Keeps only the cells that can be seen and reuses them while scrolling, so a folder of a thousand items costs no more than a small one.</summary>
internal sealed class CellPool<T> where T : Cell
{
    private readonly Func<T> _make;
    private readonly Dictionary<int, T> _live = new();
    private readonly Stack<T> _free = new();
    private readonly List<int> _gone = new();

    public CellPool(Func<T> make) => _make = make;
    public IEnumerable<T> Live => _live.Values;
    public int Made { get; private set; }
    /// <summary>A cell that has to stay although it is out of sight, because it is being dragged.</summary>
    public T? Keep;

    /// <summary>Shows cells from..to. Makes at most "budget" new ones; returns false if some are still missing.</summary>
    public bool Show(int from, int to, bool rebind, Func<int, (float, float, float, float)> place, Action<T, int> bind, ref int budget)
    {
        _gone.Clear();
        foreach (int i in _live.Keys) if ((i < from || i >= to) && _live[i] != Keep) _gone.Add(i);
        foreach (int i in _gone) { _free.Push(_live[i]); _live.Remove(i); }
        if (rebind) foreach (var (i, c) in _live) { Parts.Place(c.Rect, place(i)); bind(c, i); }
        bool all = true;
        for (int i = from; i < to; i++)
        {
            if (_live.ContainsKey(i)) continue;
            if (!_free.TryPop(out var c))
            {
                if (budget <= 0) { all = false; continue; }
                budget--;
                c = _make();
                Made++;
            }
            _live[i] = c;
            Parts.Place(c.Rect, place(i));
            bind(c, i);
            c.Slot.ActiveSelf = true;
        }
        foreach (var c in _free) c.Slot.ActiveSelf = false;
        return all;
    }
}
