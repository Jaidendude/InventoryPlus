// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
// Adapted from SyncMonitor 1.0.0 by Josey.
using System.Collections.Concurrent;
using FrooxEngine;
using HarmonyLib;
using SkyFrost.Base;
using Rec = FrooxEngine.Store.Record;

namespace InventoryPlus;

/// <summary>Something that waits to be uploaded, or is being uploaded ("Now").</summary>
internal sealed record Waiting(string Owner, string Id, string Name, string Type, string? Path, bool Now, float Part, string Progress, string Stage);

/// <summary>
/// What the game's own uploading is doing. Looks at the lists the game keeps in memory; never searches the database on this PC.
/// Changes nothing, apart from "Retry", which hands items that are not in the cloud yet back to the game's queue.
/// </summary>
internal static class SyncData
{
    private static AccessTools.FieldRef<RecordManager, List<RecordManager.RunningUploadTask>>? _running;
    private static AccessTools.FieldRef<RecordManager, ConcurrentQueue<EngineRecordUploadTask>>? _queue;
    public static readonly UploadHistory History = new();
    private static string? _user;

    private static Engine E => Engine.Current;

    /// <summary>Finds the game's lists. Throws if an update of the game changed them.</summary>
    public static void Find()
    {
        _running ??= AccessTools.FieldRefAccess<RecordManager, List<RecordManager.RunningUploadTask>>("_currentUploadTasks");
        _queue ??= AccessTools.FieldRefAccess<RecordManager, ConcurrentQueue<EngineRecordUploadTask>>("recordsToSync");
    }

    /// <summary>From the start of the game on, so that uploads at sign-in are in the history too.</summary>
    public static void Patch(Harmony harmony)
    {
        Find();
        harmony.Patch(AccessTools.Method(typeof(RecordUploadTaskBase<Rec>), "Fail", new[] { typeof(string) }) ?? throw new MissingMethodException("Fail"), postfix: new HarmonyMethod(typeof(SyncData), nameof(Failed)));
        harmony.Patch(AccessTools.Method(typeof(EngineRecordUploadTask), "StoreSyncedRecord") ?? throw new MissingMethodException("StoreSyncedRecord"), postfix: new HarmonyMethod(typeof(SyncData), nameof(Arrived)));
    }

    private static readonly System.Reflection.PropertyInfo? LastFail = AccessTools.Property(typeof(RecordManager), "LastFailReason");

    /// <summary>The game shows its red "Sync error" until it is closed, whatever happens afterwards. Once everything that failed is in the cloud after all, it is taken away.</summary>
    public static void Calm()
    {
        if (E.RecordManager.LastFailReason != null && History.Failed.Count == 0) LastFail?.SetValue(E.RecordManager, null);
    }

    /// <summary>Something could not be uploaded because of the connection, so it is only on this PC.</summary>
    public static bool Stranded => History.Failed.Any(f => SyncLogic.Passing(f.Raw));

    /// <summary>Nothing is left to upload for this one.</summary>
    public static void Settle(string owner, string id) { History.Settle(owner, id); Calm(); }

    private static void Failed(object __instance, string error)
    {
        if (error == SyncLogic.Cancelled) return;
        Note(__instance as EngineRecordUploadTask, false, error ?? "");
        if (error == SyncLogic.Conflict && (__instance as EngineRecordUploadTask)?.Record is { RecordType: "directory" } r) _ = SameFolder(r);
    }

    /// <summary>
    /// The cloud can make a folder by itself when something is put into it. If that was before this PC's own copy arrived, that copy is refused, now and at every sign-in.
    /// When both say the same there is nothing left to upload, so the one here goes.
    /// </summary>
    private static async Task SameFolder(Rec here)
    {
        try
        {
            var r = await E.Cloud.Records.GetRecord<Rec>(here.OwnerId, here.RecordId);
            if (!r.IsOK || r.Entity is not { IsDeleted: false } c || c.Path != here.Path || c.Name != here.Name || c.IsPublic != here.IsPublic) return;
            await E.LocalDB.DeleteRecordAsync(here.OwnerId, here.RecordId);
            await Task.Delay(1000);    // the game notes the failure a moment after this began
            Settle(here.OwnerId, here.RecordId);
            InventoryPlus.Note($"The cloud has the folder {here.Name} already");
        }
        catch (Exception e) { InventoryPlus.Problem("Could not look for the folder", e); }
    }
    private static void Arrived(EngineRecordUploadTask __instance)
    {
        Note(__instance, true, __instance.BytesUploaded > 0 ? SyncLogic.Bytes(__instance.BytesUploaded) + " uploaded" : "Saved");
        try { Calm(); if (__instance.Record is { } r) InventoryPlus.Screen?.Arrived(r); } catch (Exception e) { InventoryPlus.Problem("Could not show what was uploaded", e); }
    }

    private static void Note(EngineRecordUploadTask? task, bool ok, string raw)
    {
        try
        {
            CheckAccount();
            if (task?.Record is { } r) History.Add(new Upload(DateTime.Now, r.OwnerId, r.RecordId, SyncLogic.Name(r), SyncLogic.Type(r), r.Path, ok, raw));
        }
        catch (Exception e) { InventoryPlus.Problem("Could not note an upload", e); }
    }

    /// <summary>True if somebody else is signed in now; the history of the one before is gone then.</summary>
    public static bool CheckAccount()
    {
        string? now = E.Cloud.CurrentUserID;
        if (now == _user) return false;
        _user = now;
        History.Clear();
        return true;
    }

    /// <summary>The uploads that are running, without those that have just ended. The game changes this list on another thread; null if that happened this very moment.</summary>
    public static List<EngineRecordUploadTask>? Running(RecordManager manager)
    {
        try { return _running!(manager).ToArray().Select(r => r.uploadTask).Where(t => t is { IsFinished: false }).ToList(); }
        catch (Exception) { return null; }
    }

    /// <summary>Everything that is being uploaded or waits for it.</summary>
    public static List<Rec> Unsent() { Find(); return (Running(E.RecordManager) ?? new()).Concat(Queued(E.RecordManager)).Select(t => t.Record).ToList(); }

    /// <summary>Is one of these being uploaded, or waiting for that?</summary>
    public static bool Uploading(HashSet<string> ids)
    {
        Find();
        return Running(E.RecordManager) is not { } running || running.Concat(Queued(E.RecordManager)).Any(t => ids.Contains(t.Record.RecordId));
    }

    /// <summary>Hands a record to the game's queue once more, as the game itself does at sign-in.</summary>
    public static void Again(Rec rec) { Find(); _queue!(E.RecordManager).Enqueue(new EngineRecordUploadTask(E, rec)); }

    public static EngineRecordUploadTask[] Queued(RecordManager manager) => _queue!(manager).ToArray();

    /// <summary>What is being uploaded, then what waits; null if the list could not be read just now.</summary>
    public static List<Waiting>? Queue()
    {
        if (Running(E.RecordManager) is not { } running) return null;
        static Waiting One(EngineRecordUploadTask t, bool now) => new(t.Record.OwnerId, t.Record.RecordId, SyncLogic.Name(t.Record), SyncLogic.Type(t.Record), t.Record.Path, now, t.Progress,
            now ? SyncLogic.Progress(t.Progress, t.BytesUploaded, t.BytesToUpload, t.AssetsUploaded, t.AssetsToUpload) : "", now ? t.StageDescription ?? "" : "");
        return running.Select(t => One(t, true)).Concat(Queued(E.RecordManager).Select(t => One(t, false))).ToList();
    }

    /// <summary>Hands everything that failed to the game's queue once more, as the game itself does at the next sign-in. Says what it did.</summary>
    public static async Task<string> Retry()
    {
        var manager = E.RecordManager;
        if (manager.ReadOnly) return "Resonite is not saving anything right now";
        int again = 0, no = 0, fine = 0;
        foreach (var f in History.Failed)
        {
            var rec = await E.LocalDB.TryFetchRecordAsync(f.Owner, f.Id);
            if (rec == null || rec.IsSynced) { Settle(f.Owner, f.Id); fine++; continue; }
            if (!SyncLogic.CanRetry(f.Raw)) { no++; continue; }
            if (Queued(manager).Concat(Running(manager) ?? new()).Any(t => t.Record.OwnerId == f.Owner && t.Record.RecordId == f.Id)) continue;
            _queue!(manager).Enqueue(new EngineRecordUploadTask(E, rec));
            again++;
        }
        return SyncLogic.Line(again > 0 ? "Trying again: " + Logic.Count(again, "item") : null, no > 0 ? $"{Logic.Count(no, "item")} changed somewhere else: not tried again" : null, fine > 0 ? $"{Logic.Count(fine, "item")} with nothing left to upload" : null) is { Length: > 0 } text ? text : "Nothing to try again";
    }

    // ---- what fills your storage: your inventory and your worlds in the cloud, with the files each of them uses ----

    public sealed record Found(List<Uses> All, long Total, int Unread, DateTime Time);

    private static CancellationTokenSource? _stop;
    private static string? _scanned;
    public static Found? Scan { get; private set; }
    public static string ScanState { get; private set; } = "";
    public static bool Scanning => _stop != null;

    /// <summary>True if the list was of another account and is gone now.</summary>
    public static bool CheckScanOwner()
    {
        if (_scanned == null || _scanned == E.Cloud.CurrentUserID) return false;
        _scanned = null;
        _stop?.Cancel();
        _stop = null;
        Scan = null;
        ScanState = "";
        return true;
    }

    /// <summary>One at a time. Called on the dash thread, works elsewhere.</summary>
    public static void StartScan()
    {
        if (Scanning || E.Cloud.CurrentUserID is not { } user) return;
        var stop = _stop = new CancellationTokenSource();
        _scanned = user;
        ScanState = "Looking for your items…";
        _ = Task.Run(async () =>
        {
            try
            {
                var found = await Look(user, s => { if (!stop.IsCancellationRequested) ScanState = s; }, stop.Token);
                if (stop.IsCancellationRequested) return;
                (Scan, ScanState) = (found, "");
            }
            catch (Exception e) when (!stop.IsCancellationRequested) { InventoryPlus.Problem("Could not look through the storage", e); ScanState = "Could not finish: " + Logic.Cut(e.Message, 80); }
            catch (Exception) { }
            finally { Interlocked.CompareExchange(ref _stop, null, stop); }
        });
    }

    private static async Task<Found> Look(string user, Action<string> tell, CancellationToken stop)
    {
        var cloud = E.Cloud.Records;
        var all = new ConcurrentDictionary<string, SkyFrost.Base.Record>();
        await foreach (var r in cloud.GetRecordsInHierarchy<SkyFrost.Base.Record>(user, "Inventory").WithCancellation(stop))
        {
            if (r.RecordType is "directory" or "link") continue;
            all[r.RecordId] = r;
            if (all.Count % 25 == 0) tell($"Looking for your items… {all.Count:N0}");
        }
        tell("Looking for your worlds…");
        for (int from = 0; from < 5000; from += 100)
        {
            stop.ThrowIfCancellationRequested();
            var r = await cloud.FindRecords<SkyFrost.Base.Record>(new SearchParameters { ByOwner = user, Private = true, RecordType = "world", Count = 100, Offset = from }, null, false);
            if (!r.IsOK || r.Entity?.Records == null) throw new Exception("your worlds could not be listed");
            foreach (var w in r.Entity.Records) all[w.RecordId] = w;
            if (!r.Entity.HasMoreResults) break;
        }
        // Lists come without the files, so those are asked for one by one
        var bare = all.Values.Where(r => r.AssetManifest is not { Count: > 0 }).ToList();
        int read = 0, unread = 0;
        await Parallel.ForEachAsync(bare, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stop }, async (r, _) =>
        {
            var full = await cloud.GetRecord<SkyFrost.Base.Record>(r.OwnerId, r.RecordId);
            if (full.IsOK && full.Entity != null) all[r.RecordId] = full.Entity; else Interlocked.Increment(ref unread);
            tell($"Reading sizes… {Interlocked.Increment(ref read):N0} of {bare.Count:N0}");
        });
        var (sums, total) = SyncLogic.Sum(all.Values.Select(r => new Stored(r.OwnerId, r.RecordId, r.Name ?? "", r.RecordType ?? "", r.Path, (r.AssetManifest ?? new()).Select(a => (a.Hash, a.Bytes)).ToList())));
        return new Found(sums, total, unread, DateTime.Now);
    }
}
