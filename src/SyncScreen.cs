// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
// Adapted from SyncMonitor 1.0.0 by Josey.
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;

namespace InventoryPlus;

/// <summary>The "Sync" tab: your storage, what is being uploaded, what was, and what takes the most room. Works only while it is being looked at.</summary>
internal sealed class SyncScreen
{
    private const float H = 1080, Edge = 20, Gap = 12, Pad = 14, CardY = 88, CardH = 132, HeadY = 232, ListY = 284, FootH = 40, ListH = H - Edge - FootH - 6 - ListY, RowH = 78, RowGap = 6;
    private const int QueueMax = 100, ScanMax = 40, MakePerUpdate = 10;

    private readonly RadiantDash _dash;
    private readonly RadiantDashScreen _screen;
    private readonly World _world;
    private readonly Parts _p;
    private readonly Slot _buttons;
    private readonly Card _storage, _now;
    private readonly Column _waiting, _history, _scan;
    private readonly Text _note;

    private bool _shown, _ticking;
    private double _noteUntil;
    private object? _buttonsKey;
    private Task? _retrying, _refreshing;

    private static Engine E => Engine.Current;
    private float PageW => _screen.ScreenCanvas.Size.Value.x;

    public bool Is(RadiantDashScreen screen) => screen == _screen;
    public bool BelongsTo(RadiantDash dash) => _dash == dash && !_screen.IsDestroyed;

    public SyncScreen(RadiantDash dash)
    {
        SyncData.Find();
        _dash = dash;
        _world = dash.World;
        _screen = dash.AttachScreen("Sync", RadiantUI_Constants.Hero.CYAN, OfficialAssets.Common.Icons.Cloud);
        _screen.Slot.PersistentSelf = false;
        _screen.Slot.OrderOffset = 22;    // straight after our inventory
        _p = new Parts(_screen.Slot.AddSlot("Pictures"));
        var root = _screen.ScreenCanvas.Slot;
        _p.Fill(Parts.Box(root, "Back"), Parts.Back, round: false);

        Parts.Label(Parts.Strip(root, "Title", 20, 56, Edge + 4, 900), "Uploads and storage", 30, Parts.Light, Alignment.MiddleLeft, shrinkTo: 18);
        _buttons = Own(Parts.Fixed(root, "Buttons", new float2(1, 1), -Edge - 860, -76, 860, 56));
        Parts.Row(_buttons, 10, Alignment.MiddleRight);
        _storage = new Card(_p, root, "Storage", RadiantUI_Constants.Hero.YELLOW);
        _now = new Card(_p, root, "Uploading now", RadiantUI_Constants.Hero.GREEN);
        _waiting = new Column(this, root, "Waiting");
        _history = new Column(this, root, "History");
        _scan = new Column(this, root, "Storage list");
        var foot = Own(Parts.Strip(root, "Foot", H - Edge - FootH, FootH, Edge + 4, Edge + 4));
        _note = Parts.Label(Parts.Box(foot, "Note", 0, 0, 330, 0), "", 20, Parts.Light, Alignment.MiddleLeft, shrinkTo: 13);
        Parts.Label(Parts.Fixed(foot, "Credit", new float2(1, 0), -320, 0, 320, FootH), "Sync tools by Josey", 18, Parts.Dim, Alignment.MiddleRight);

        _screen.ScreenCanvas.Size.Changed += _ => { if (_shown) _world.RunInUpdates(1, Draw); };
        _screen.ScreenRoot.ActiveSelf_Field.Changed += _ => CheckShown();
        _dash.Open.Changed += _ => CheckShown();
        CheckShown();
    }

    private static Slot Own(Slot s) { s.AttachComponent<GraphicChunkRoot>(); return s; }

    private void CheckShown()
    {
        if (_screen.IsDestroyed) return;
        _shown = _dash.Open.Value && _screen.ScreenRoot.ActiveSelf;
        if (!_shown || _ticking) return;
        _ticking = true;
        if (E.Cloud.Storage.CurrentStorage == null) RefreshStorage(quiet: true);
        _world.RunInUpdates(1, Tick);
    }

    /// <summary>Once a second, only while the tab is in view.</summary>
    private void Tick()
    {
        if (!_shown || _screen.IsDestroyed) { _ticking = false; return; }
        Draw();
        _world.RunInSeconds(1f, Tick);
    }

    private void Say(string what) { _note.Content.Value = what.Length > 0 ? Logic.Plain(what) : ""; _noteUntil = _world.Time.WorldTime + 10; }

    // ---- drawing ----

    private void Draw()
    {
        if (_screen.IsDestroyed) return;
        try
        {
            if (SyncData.CheckAccount() | SyncData.CheckScanOwner()) Say("");
            if (_note.Content.Value?.Length > 0 && _world.Time.WorldTime > _noteUntil) _note.Content.Value = "";
            LayOut();
            string? user = E.Cloud.CurrentUserID;
            var failed = SyncData.History.Failed;
            DrawButtons(user != null, failed.Count(f => SyncLogic.CanRetry(f.Raw)));
            DrawStorage(user != null);
            if (SyncData.Queue() is { } queue) DrawQueue(user != null, queue);
            DrawHistory(failed);
            DrawScan(user != null);
        }
        catch (Exception e) { InventoryPlus.Problem("Could not draw the Sync tab", e); }
    }

    private float _laidOut;

    private void LayOut()
    {
        float w = PageW;
        if (_laidOut == w) return;
        _laidOut = w;
        float half = (w - Edge * 2 - Gap) / 2, third = (w - Edge * 2 - Gap * 2) / 3;
        _storage.Put(Edge, CardY, half, CardH);
        _now.Put(Edge + half + Gap, CardY, half, CardH);
        int n = 0;
        foreach (var c in new[] { _waiting, _history, _scan }) c.Put(Edge + n++ * (third + Gap), third);
    }

    private void DrawButtons(bool signedIn, int failed)
    {
        bool retrying = _retrying is { IsCompleted: false }, refreshing = _refreshing is { IsCompleted: false };
        var key = (signedIn, failed, SyncData.Scanning, retrying, refreshing);
        if (Equals(key, _buttonsKey)) return;
        _buttonsKey = key;
        _buttons.DestroyChildren();
        if (!signedIn) return;
        _p.Pill(_buttons, "Refresh storage", refreshing ? "Asking…" : "Refresh storage", Parts.Mid, Parts.Light, () => RefreshStorage(quiet: false));
        _p.Pill(_buttons, "Retry failed", retrying ? "Trying again…" : failed > 0 ? $"Retry {failed} failed" : "Retry failed", failed > 0 ? RadiantUI_Constants.Sub.RED : Parts.Mid, failed > 0 ? RadiantUI_Constants.Hero.RED : Parts.Dim, Retry);
        _p.Pill(_buttons, "Scan storage", SyncData.Scanning ? "Scanning…" : "Scan storage", RadiantUI_Constants.Sub.YELLOW, SyncData.Scanning ? Parts.Dim : RadiantUI_Constants.Hero.YELLOW, () => { if (SyncData.Scanning) return; SyncData.StartScan(); Draw(); });
    }

    private void DrawStorage(bool signedIn)
    {
        var s = signedIn ? E.Cloud.Storage.CurrentStorage : null;
        if (s == null) { _storage.Set(signedIn ? "Storage" : "Sign in to see your storage", signedIn ? "Asking…" : "", 0); return; }
        float part = s.QuotaBytes > 0 ? (float)((double)s.UsedBytes / s.QuotaBytes) : 0;
        long free = s.QuotaBytes - s.UsedBytes;
        _storage.Set($"{SyncLogic.Bytes(s.UsedBytes)} of {SyncLogic.Bytes(s.QuotaBytes)} used", SyncLogic.Line((part * 100).ToString("0") + "% full", free >= 0 ? SyncLogic.Bytes(free) + " free" : SyncLogic.Bytes(-free) + " over the limit"), part, part > 0.95f ? RadiantUI_Constants.Hero.RED : null);
    }

    private void DrawQueue(bool signedIn, List<Waiting> queue)
    {
        var now = queue.Find(q => q.Now);
        if (now != null) _now.Set("Uploading: " + Logic.Cut(Logic.Plain(now.Name), 60), SyncLogic.Line(now.Progress, string.IsNullOrWhiteSpace(now.Stage) ? null : Logic.Plain(Logic.Cut(now.Stage, 60))), now.Part);
        else _now.Set(!signedIn ? "Not signed in" : queue.Count > 0 ? "Starting the next upload…" : SyncData.History.Failed.Count > 0 ? "Nothing is being uploaded" : "Everything is saved in the cloud", queue.Count > 0 || !signedIn ? "" : SyncData.History.Failed.Count is > 0 and var f ? Logic.Count(f, "item") + " could not be uploaded" : "Nothing is waiting", 0);
        var rows = queue.Where(q => !q.Now).ToList();
        _waiting.Set("Waiting" + (rows.Count > 0 ? $" ({rows.Count:N0})" : ""), "",
            rows.Take(QueueMax).Select(q => Line.Of(q.Owner, q.Id, q.Name, q.Path, SyncLogic.Line(SyncLogic.Kind(q.Type), SyncLogic.Where(q.Path)))).Concat(rows.Count > QueueMax ? new[] { new Line("", $"and {rows.Count - QueueMax:N0} more", "", null, null, null, null) } : Array.Empty<Line>()).ToList(),
            "Nothing is waiting to be uploaded");
    }

    private void DrawHistory(List<Upload> failed)
    {
        var open = failed.Select(f => (f.Owner, f.Id)).ToHashSet();
        var all = SyncData.History.All;
        // Failures that are still open come first, so that they are not lost below what went well
        var rows = failed.Concat(all.Where(u => u.Ok || !open.Contains((u.Owner, u.Id)))).ToList();
        _history.Set("History", failed.Count > 0 ? Logic.Count(failed.Count, "item") + " not uploaded" : all.Count >= UploadHistory.Max ? $"the last {UploadHistory.Max}" : "since Resonite started",
            rows.Select(u => Line.Of(u.Owner, u.Id, u.Name, u.Path, SyncLogic.Line(u.Time.ToString("HH:mm"), SyncLogic.Kind(u.Type), u.Ok ? u.Raw : SyncLogic.Reason(u.Raw, !open.Contains((u.Owner, u.Id)))), u.Ok ? "✓" : "✕", u.Ok ? RadiantUI_Constants.Hero.GREEN : open.Contains((u.Owner, u.Id)) ? RadiantUI_Constants.Hero.RED : Parts.Dim)).ToList(),
            "Nothing has been uploaded since Resonite started");
    }

    private void DrawScan(bool signedIn)
    {
        var found = SyncData.Scan;
        string state = SyncData.ScanState.Length > 0 ? SyncData.ScanState : found == null ? "" : SyncLogic.Line($"{Logic.Count(found.All.Count, "thing")}, {SyncLogic.Bytes(found.Total)} of files", found.Unread > 0 ? found.Unread + " not read" : null, "at " + found.Time.ToString("HH:mm"));
        _scan.Set("What fills your storage", state,
            (found?.All ?? new()).Take(ScanMax).Select(u => Line.Of(u.What.Owner, u.What.Id, u.What.Name, u.What.Path, SyncLogic.Line(u.Frees > 0 ? "frees up to " + SyncLogic.Bytes(u.Frees) : "frees nothing", u.Total != u.Frees ? SyncLogic.Bytes(u.Total) + " in all" : null, SyncLogic.Kind(u.What.Type), SyncLogic.Where(u.What.Path)))).ToList(),
            !signedIn ? "" : SyncData.Scanning ? "Looking…\nYou can go on using the dash meanwhile" : "Press “Scan storage” to see which of your\nitems and worlds take the most room.\nIt only looks, nothing is changed");
        // Always under the list, because without it the numbers are easily misread
        _scan.Foot(found != null ? "“Frees up to” is for deleting only that one. It can be less: files from other people may not count for your storage" : "");
    }

    // ---- what the buttons do ----

    private void RefreshStorage(bool quiet)
    {
        if (_refreshing is { IsCompleted: false } || E.Cloud.CurrentUserID == null) return;
        _refreshing = Task.Run(async () =>
        {
            string said = "Storage is up to date";
            try { if (!(await E.Cloud.Storage.UpdateCurrentUserStorage()).IsOK) said = "The cloud could not be reached"; }
            catch (Exception e) { said = "The cloud could not be reached"; InventoryPlus.Note("Could not ask for the storage: " + e.Message); }
            if (!quiet || said != "Storage is up to date") Later(() => Say(said));
        });
        if (!quiet) Draw();
    }

    private void Retry()
    {
        if (_retrying is { IsCompleted: false }) return;
        if (SyncData.History.Failed.Count == 0) { Say("Nothing has failed"); return; }
        _retrying = Task.Run(async () =>
        {
            string said;
            try { said = await SyncData.Retry(); } catch (Exception e) { said = "Could not try again: " + Logic.Cut(e.Message, 80); InventoryPlus.Problem("Could not try the uploads again", e); }
            Later(() => Say(said));
        });
        Draw();
    }

    private void Later(Action a) => _world.RunSynchronously(() => { if (_screen.IsDestroyed) return; a(); if (_shown) _world.RunInUpdates(1, Draw); });

    // ---- pieces ----

    /// <summary>One row. "Path" is set if the item can be shown in the inventory by pressing it.</summary>
    private sealed record Line(string Key, string Name, string Info, string? Mark, colorX? Colour, string? Path, string? Id)
    {
        public static Line Of(string owner, string id, string name, string? path, string info, string? mark = null, colorX? colour = null) =>
            new(owner + ":" + id, Logic.Plain(name), info, mark, colour, owner == E.Cloud.CurrentUserID && Logic.Inside(path, "Inventory") ? path : null, id);
    }

    /// <summary>A panel with a big line, a small line and a bar.</summary>
    private sealed class Card
    {
        private readonly RectTransform _rect, _bar;
        private readonly Text _big, _small;
        private readonly Image _fill;
        private readonly Slot _track;
        private readonly colorX _color;

        public Card(Parts p, Slot root, string name, colorX color)
        {
            _color = color;
            var s = Own(root.AddSlot(name));
            _rect = s.GetComponentOrAttach<RectTransform>();
            p.Fill(Parts.Box(s, "Fill"), Parts.Dark);
            _big = Parts.Label(Parts.Strip(s, "Big", 12, 40, 22, 22), "", 26, Parts.Light, Alignment.MiddleLeft, shrinkTo: 14);
            _small = Parts.Label(Parts.Strip(s, "Small", 52, 32, 22, 22), "", 20, Parts.Dim, Alignment.MiddleLeft, shrinkTo: 12);
            _track = Parts.Strip(s, "Track", 94, 18, 22, 22);
            p.Fill(_track, Parts.Mid);
            var bar = _track.AddSlot("Bar");
            _bar = bar.AttachComponent<RectTransform>();
            _fill = p.Fill(bar, color);
        }

        public void Put(float x, float y, float w, float h) => Parts.Place(_rect, (x, y, w, h));

        public void Set(string big, string small, float part, colorX? color = null)
        {
            _big.Content.Value = big;
            _small.Content.Value = small;
            part = Math.Clamp(part, 0, 1);
            _fill.Slot.ActiveSelf = part > 0;
            _bar.AnchorMax.Value = new float2(Math.Max(0.02f, part), 1);    // thinner than its round ends it looks broken
            _fill.Tint.Value = color ?? _color;
        }
    }

    /// <summary>A heading with a scrolling list below it.</summary>
    private sealed class Column
    {
        private readonly SyncScreen _s;
        private readonly RectTransform _headRect;
        private readonly Text _title, _state, _empty, _foot;
        private readonly InventoryScreen.Pane _pane;
        private readonly CellPool<Row> _cells;
        private List<Line> _lines = new();
        private float _w;
        private bool _queued, _hasFoot;
        private float _x;

        public Column(SyncScreen s, Slot root, string name)
        {
            _s = s;
            var head = Own(root.AddSlot(name + " heading"));
            _headRect = head.GetComponentOrAttach<RectTransform>();
            _title = Parts.Label(Parts.Box(head, "Title", 6, 0, 230, 0), "", 24, RadiantUI_Constants.Hero.YELLOW, Alignment.MiddleLeft, shrinkTo: 14);
            _state = Parts.Label(Parts.Box(head, "State", 285, 0, 6, 0), "", 18, Parts.Dim, Alignment.MiddleRight, shrinkTo: 11);
            _pane = new InventoryScreen.Pane(s._p, root.AddSlot(name), Pad);
            _empty = Parts.Label(Parts.Box(_pane.Frame, "Message", 24, 40, 24, 40), "", 22, Parts.Dim, Alignment.MiddleCenter, shrinkTo: 14);
            _empty.InteractionTarget.Value = false;
            _foot = Parts.Label(Parts.Fixed(root, name + " note", new float2(0, 1), 0, 0, 10, 10), "", 17, Parts.Dim, Alignment.MiddleLeft, shrinkTo: 12);
            _cells = new(() => new Row(s, _pane.Content));
            _pane.Scroll.NormalizedPosition.Changed += _ => Scrolled();
        }

        public void Put(float x, float w)
        {
            (_x, _w) = (x, w);
            Parts.Place(_headRect, (x, HeadY, w, 48));
            Place();
            Show(true);
        }

        private void Place()
        {
            float foot = _hasFoot ? 56 : 0;
            _pane.Put(_x, ListY, _w, ListH - foot, 0);
            Parts.Place(_foot.Slot.GetComponent<RectTransform>(), (_x + 6, ListY + ListH - foot + 4, _w - 12, 50));
            _pane.SetHeight(_lines.Count * (RowH + RowGap));
        }

        public void Foot(string text)
        {
            _foot.Content.Value = text.Length == 0 ? "" : Logic.Wrap(text, Math.Max(20, (int)((_w - 12) / 8.6f)), 2);
            if (_hasFoot == text.Length > 0) return;
            _hasFoot = text.Length > 0;
            Place();
            Show(false);
        }

        public void Set(string title, string state, List<Line> lines, string empty)
        {
            _title.Content.Value = title;
            _state.Content.Value = state;
            _empty.Content.Value = lines.Count == 0 ? empty : "";
            if (lines.SequenceEqual(_lines)) return;
            _lines = lines;
            _pane.SetHeight(lines.Count * (RowH + RowGap));
            Show(true);
        }

        private void Scrolled()
        {
            if (_queued) return;
            _queued = true;
            _s._world.RunInUpdates(0, () => { _queued = false; if (!_s._screen.IsDestroyed) Show(false); });
        }

        private void Show(bool rebind)
        {
            const float Pitch = RowH + RowGap;
            int from = Math.Clamp((int)(_pane.Top / Pitch), 0, _lines.Count), to = Math.Clamp((int)((_pane.Top + _pane.ViewH) / Pitch) + 1, from, _lines.Count), budget = MakePerUpdate;
            bool all = _cells.Show(from, to, rebind, i => (0, i * Pitch, _w - Pad * 2, RowH), (c, i) => c.Bind(_lines[i], _w - Pad * 2), ref budget);
            _pane.DrawBar();
            if (!all) Scrolled();
        }
    }

    private sealed class Row : Cell
    {
        private readonly Button _button;
        private readonly Text _name, _info, _mark;
        private readonly RectTransform _nameRect, _infoRect;
        private Line? _line;

        public Row(SyncScreen s, Slot parent) : base(parent, "Row")
        {
            _button = Parts.Press(Slot, s._p.Fill(Parts.Box(Slot, "Fill"), Parts.RowA), Press, inScroll: true);
            _mark = Parts.Label(Parts.Fixed(Slot, "Mark", new float2(0, 0), 8, 0, 34, RowH), "", 24, Parts.Light, Alignment.MiddleCenter);
            _name = Parts.Label(Parts.Strip(Slot, "Name", 4, 30, 16, 12), "", 21, Parts.Light, Alignment.MiddleLeft, shrinkTo: 13);
            _info = Parts.Label(Parts.Strip(Slot, "Info", 33, 41, 16, 12), "", 16.5f, Parts.Dim, Alignment.MiddleLeft, shrinkTo: 11);
            _nameRect = _name.Slot.GetComponent<RectTransform>();
            _infoRect = _info.Slot.GetComponent<RectTransform>();
        }

        public void Bind(Line line, float width)
        {
            _line = line;
            Slot.Name = "Upload: " + line.Name;
            float left = line.Mark != null ? 48 : 16;
            _mark.Content.Value = line.Mark ?? "";
            _mark.Color.Value = line.Colour ?? Parts.Light;
            _nameRect.OffsetMin.Value = new float2(left, _nameRect.OffsetMin.Value.y);
            _infoRect.OffsetMin.Value = new float2(left, _infoRect.OffsetMin.Value.y);
            _name.Content.Value = "<nobr>" + Logic.Cut(line.Name, Math.Max(12, (int)((width - left - 12) / 11.5f))) + "</nobr>";
            _info.Content.Value = string.Join("\n", Logic.Wrap(line.Info, Math.Max(16, (int)((width - left - 12) / 8.4f)), 2).Split('\n').Select(l => "<nobr>" + l + "</nobr>"));
            // Only what can be shown in the inventory lights up
            _button.Enabled = line.Path != null;
            foreach (var c in _button.ColorDrivers) c.DisabledColor.Value = Parts.RowA;
        }

        private void Press() { if (_line is { Path: { } path, Id: { } id }) InventoryPlus.Screen?.OpenItem(path, id); }
    }
}
