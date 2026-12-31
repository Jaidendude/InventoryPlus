// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
// Adapted from SyncDetails 1.0.0 by Josey.
using Elements.Core;
using FrooxEngine;
using HarmonyLib;

namespace InventoryPlus;

/// <summary>The exit screen only says "Syncing N items". This adds which ones: what is being uploaded, how far it is, and what still waits.</summary>
internal static class ExitDetails
{
    private static AccessTools.FieldRef<AppEnder, SyncRef<TextRenderer>>? _text;
    private static readonly HashSet<string> Logged = new();

    /// <summary>False if it could not be put in place, or stopped after a fault: the game's own text is shown then.</summary>
    public static bool Active { get; private set; }

    public static void Patch(Harmony harmony)
    {
        SyncData.Find();
        _text = AccessTools.FieldRefAccess<AppEnder, SyncRef<TextRenderer>>("_text");
        harmony.Patch(AccessTools.Method(typeof(AppEnder), "OnCommonUpdate") ?? throw new MissingMethodException("OnCommonUpdate"), postfix: new HarmonyMethod(typeof(ExitDetails), nameof(Add)));
        Active = true;
    }

    // The game writes its text again every update, so this is added every update
    private static void Add(AppEnder __instance)
    {
        if (!Active || !__instance.Initialized) return;
        try
        {
            if (!InventoryPlus.Get(InventoryPlus.ExitDetails)) return;
            if (Userspace.ActiveSaveTaskCount > 0 || !__instance.ChangesSaved.Value) return;    // still saving worlds, which the game's own text says
            var manager = __instance.Engine.RecordManager;
            int ours = InventoryPlus.Screen is { HoldsExit: true } s ? s.Waiting : 0;
            if (manager.SyncingRecordsCount <= 0 && ours == 0 || _text!(__instance).Target is not { } text || SyncData.Running(manager) is not { } running) return;
            text.Text.Value = (text.Text.Value ?? "") + SyncLogic.ExitText(running.Select(t => (t.Record, SyncLogic.Progress(t.Progress, t.BytesUploaded, t.BytesToUpload, t.AssetsUploaded, t.AssetsToUpload), (string?)t.StageDescription)).ToList(),
                SyncData.Queued(manager).Select(t => t.Record).ToList(), Math.Clamp(InventoryPlus.Get(InventoryPlus.ExitQueued), 0, 30), __instance.Mode.Value == AppEnder.EndMode.Exit, ours);
            if (InventoryPlus.Get(InventoryPlus.ExitLog)) foreach (var t in running) if (Logged.Add(t.Record.OwnerId + ":" + t.Record.RecordId)) InventoryPlus.Note($"Uploading while closing: '{t.Record.Name}' [{t.Record.RecordType}] in '{t.Record.Path}' ({t.Record.RecordId})");
        }
        catch (Exception e)
        {
            Active = false;    // never get in the way of closing
            InventoryPlus.Problem("The details on the exit screen stopped", e);
        }
    }
}

/// <summary>
/// The game waits for its uploads before it closes, but not for changes of ours that have yet to become uploads. This makes it wait for those too.
/// Without a connection it says that the game closes anyway and what to do then, long enough to read it. Pressing Escape 10 times still closes at once.
/// </summary>
internal static class ExitWait
{
    private static AccessTools.FieldRef<AppEnder, int>? _frames, _presses;
    private static AccessTools.FieldRef<AppEnder, SyncRef<TextRenderer>>? _text;
    private static ExitWatch _watch = new();
    private static AppEnder? _of;
    private static bool _told, _broken;

    public static void Patch(Harmony harmony)
    {
        _frames = AccessTools.FieldRefAccess<AppEnder, int>("changedSavedFrames");
        _presses = AccessTools.FieldRefAccess<AppEnder, int>("_exitPressCount");
        _text = AccessTools.FieldRefAccess<AppEnder, SyncRef<TextRenderer>>("_text");
        harmony.Patch(AccessTools.Method(typeof(AppEnder), "OnCommonUpdate") ?? throw new MissingMethodException("OnCommonUpdate"),
            prefix: new HarmonyMethod(typeof(ExitWait), nameof(Hold)), postfix: new HarmonyMethod(typeof(ExitWait), nameof(Warn)) { priority = HarmonyLib.Priority.First });    // above the list of uploads
    }

    // The game closes once its count of frames is past 5
    private static void Hold(AppEnder __instance)
    {
        if (_broken || !__instance.Initialized) return;
        try
        {
            if (_of != __instance) (_of, _watch, _told) = (__instance, new(), false);
            if (_presses!(__instance) >= 10) return;
            var manager = __instance.Engine.RecordManager;
            var page = InventoryPlus.Screen;
            int uploads = manager.SyncingRecordsCount;
            bool busy = page?.HoldsExit == true;
            bool left = busy || uploads > 0 || SyncData.Stranded || Store.AnyUnfinished;
            if (_watch.Step(DateTime.UtcNow, Userspace.ActiveSaveTaskCount == 0 && __instance.ChangesSaved.Value, busy, page?.Offline == true, left, (uploads, manager.CurrentUploadTask?.Progress ?? 0, page?.Step ?? 0))) _frames!(__instance) = 0;
        }
        catch (Exception e) { _broken = true; InventoryPlus.Problem("Waiting for changes while closing stopped", e); }    // never get in the way of closing
    }

    private static void Warn(AppEnder __instance)
    {
        if (_broken || !_watch.Warn || _of != __instance || _text!(__instance).Target is not { } text) return;
        text.Text.Value = (text.Text.Value ?? "") + SyncLogic.ExitWarning(__instance.Mode.Value == AppEnder.EndMode.Exit);
        if (!_told) { _told = true; InventoryPlus.Note("Closing without a connection: warned that Resonite has to be started once while online"); }
    }
}
