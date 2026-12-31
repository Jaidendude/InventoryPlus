// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using FrooxEngine;
using SkyFrost.Base;
using Rec = FrooxEngine.Store.Record;

namespace InventoryPlus;

/// <summary>Our own files: a list of everything as it was, a log of every change, and your own orders.</summary>
internal static partial class Store
{
    private static readonly object Lock = new();
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions OneLine = new() { Encoder = Readable.Encoder };

    private static string Dir
    {
        get { string d = Path.Combine(Engine.Current.AppPath, "rml_config", "InventoryPlus"); Directory.CreateDirectory(d); return d; }
    }

    /// <summary>One line in the log, on disk before the change itself starts. Throws if that fails, so nothing is changed without a note.</summary>
    public static void Log(object what)
    {
        lock (Lock) File.AppendAllText(Path.Combine(Dir, "changes.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {JsonSerializer.Serialize(what, OneLine)}\n");
    }

    /// <summary>Writes down where every item is. The newest ten lists of each inventory are kept.</summary>
    public static void Note(string owner, List<(string Id, string Path, string Name)> all)
    {
        lock (Lock)
        {
            string start = "inventory " + owner + " ", temp = Path.Combine(Dir, "writing.tmp");
            File.WriteAllText(temp, JsonSerializer.Serialize(all.Select(a => new { a.Id, a.Path, a.Name }), Readable));
            File.Move(temp, Path.Combine(Dir, $"{start}{DateTime.Now:yyyy-MM-dd HHmmss}.json"), true);
            foreach (string old in Directory.GetFiles(Dir, start + "*.json").OrderByDescending(f => f, StringComparer.Ordinal).Skip(10)) File.Delete(old);
        }
    }

    // ---- your own orders: a file on this PC for each account, and a copy in the account itself (OrderAccount) ----

    private static OrderBook _book = new();
    private static string? _user;
    /// <summary>Called after every change you make to an order.</summary>
    public static Action? OrderChanged;

    private static string BookFile(string user) => Path.Combine(Dir, $"order {user}.json");
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Opens the orders of this account; null when nobody is signed in.</summary>
    public static void OpenOrders(string? user)
    {
        lock (Lock)
        {
            if (user == _user) return;
            _user = user;
            _book = new();
            if (user == null) return;
            string file = BookFile(user), old = Path.Combine(Dir, "item order.json");
            if (File.Exists(file))
            {
                if (OrderBook.Read(File.ReadAllText(file)) is { } book) _book = book;
                else { File.Copy(file, file + ".unreadable", true); InventoryPlus.Note("Could not read " + file + "; kept a copy and started a new one"); }
                return;
            }
            // Version 0.4 and earlier: items in one file, folders in the settings
            var folders = Logic.ReadOrders(InventoryPlus.Get(InventoryPlus.MyFolderOrder));
            bool there = File.Exists(old);
            if (!there && folders.Count == 0) return;
            _book = OrderBook.FromOld(there ? Logic.ReadOrders(File.ReadAllText(old)) : new(), folders, user, there ? new DateTimeOffset(File.GetLastWriteTimeUtc(old)).ToUnixTimeMilliseconds() : 1);
            WriteOrders();
        }
    }

    private static void WriteOrders()
    {
        if (_user == null) return;
        Save(BookFile(_user), _book.Write());
    }

    public static List<string>? Order(string folder) { lock (Lock) return _book.Get(false, folder); }
    public static List<string>? FolderOrder(string folder) { lock (Lock) return _book.Get(true, folder); }
    public static void SetOrder(string folder, List<string>? order) => ChangeOrders(b => { b.Set(false, folder, order, Now); return true; });
    public static void SetFolderOrder(string folder, List<string>? order) => ChangeOrders(b => { b.Set(true, folder, order, Now); return true; });

    /// <summary>A folder has another path now: the orders of it and of everything below go along.</summary>
    public static void Rekey(string owner, string from, string to) => ChangeOrders(b => b.Rekey(owner, from, to, Now));
    public static void ForgetOrders(string owner, string path) => ChangeOrders(b => b.Forget(owner, path, Now));

    private static void ChangeOrders(Func<OrderBook, bool> change)
    {
        lock (Lock) { if (!change(_book)) return; WriteOrders(); }
        OrderChanged?.Invoke();
    }

    /// <summary>Puts the copy from the account and the one on this PC together. "Text" is what the account must get, or null if it has everything already.</summary>
    public static (bool changed, string? text)? MergeOrders(string user, OrderBook account)
    {
        lock (Lock)
        {
            if (_user != user) return null;    // signed out or changed meanwhile
            bool changed = _book.Merge(account);
            _book.Tidy(Now);
            if (changed) WriteOrders();
            return (changed, _book.Same(account) ? null : _book.Write());
        }
    }

    // ---- folder moves that are not finished: on disk before anything is changed, so they survive a crash ----

    private static List<Job>? _jobs;
    private static string JobFile => Path.Combine(Dir, "folder moves.json");

    public static List<Job> Jobs
    {
        get
        {
            lock (Lock)
            {
                if (_jobs != null) return _jobs.ToList();
                if (File.Exists(JobFile))
                {
                    try { _jobs = JsonSerializer.Deserialize<List<Job>>(File.ReadAllText(JobFile)); }
                    catch (JsonException e) { File.Copy(JobFile, JobFile + ".unreadable", true); InventoryPlus.Problem("Could not read the unfinished folder moves", e); }
                }
                return (_jobs ??= new()).ToList();
            }
        }
    }

    public static void Keep(Job job) { lock (Lock) { var now = Jobs; now.RemoveAll(job.Same); now.Add(job); Write(now); } }
    public static void Drop(Job job) { lock (Lock) { var now = Jobs; if (now.RemoveAll(job.Same) > 0) Write(now); } }
    /// <summary>One in place of the other, in a single step.</summary>
    public static void Swap(Job old, Job now) { lock (Lock) { var all = Jobs; all.RemoveAll(old.Same); all.Add(now); Write(all); } }

    private static void Write(List<Job> now)
    {
        Save(JobFile, JsonSerializer.Serialize(now, Readable));
        _jobs = now;
    }
}

/// <summary>
/// Saves changes to the cloud, one job after the other. Started on the dash thread, works elsewhere, reports back on the dash thread.
/// A change is only called done when the cloud has it; one the cloud refuses is taken back on this PC too, else the game would try it again at every sign-in.
/// </summary>
internal sealed partial class Changes
{
    /// <summary>Records we are saving this moment: the old screen need not rebuild itself for each of them.</summary>
    public static readonly ConcurrentDictionary<string, bool> Saving = new();

    private readonly Action<Action> _onDash;
    private Task _last = Task.CompletedTask;
    private CancellationTokenSource _account = new();

    public int All { get; private set; }
    public int Done { get; private set; }
    public bool Busy => Done < All;
    /// <summary>The cloud does not answer: everything waits here until it does.</summary>
    public bool Offline => _offline;
    /// <summary>Changes whenever something got done.</summary>
    public long Step => _step.Ticks;

    /// <summary>Nothing has got any further for a while. The game keeps trying for more than a minute before it says that there is no connection. Ask about once a second.</summary>
    public bool Silent
    {
        get
        {
            var now = (E.RecordManager.SyncingRecordsCount, E.RecordManager.CurrentUploadTask?.Progress ?? 0, _step);
            if (now != _sign || !Busy) (_sign, _signAt) = (now, DateTime.UtcNow);
            return Busy && DateTime.UtcNow - _signAt > TimeSpan.FromSeconds(15);
        }
    }
    private (int, float, DateTime) _sign;
    private DateTime _signAt;

    /// <summary>Nothing is being changed and nothing waits for it.</summary>
    public bool Resting => Volatile.Read(ref _open) == 0;
    /// <summary>Called on the dash when the last change is done.</summary>
    public Action? Idle;
    /// <summary>Called on the dash when the connection is lost or back.</summary>
    public Action? Told;
    private volatile bool _offline;
    private DateTime _step;    // when something last got done
    private int _open;         // jobs that have not ended; counted apart from Done, which waits for the dash

    /// <summary>The game should not close yet. Not without a connection, and not for something that is stuck: the rest is done at the next start.</summary>
    public bool HoldsExit => Volatile.Read(ref _open) > 0 && !_offline && (E.RecordManager.SyncingRecordsCount > 0 || DateTime.UtcNow - _step < TimeSpan.FromSeconds(45));

    private static Engine E => Engine.Current;

    public Changes(Action<Action> onDash)
    {
        _onDash = onDash;
        // The game is closing for good and switches off its database next. What then goes wrong is no refusal: all that is not done stays on the list for the next start
        E.OnShutdown += () => _account.Cancel();
    }

    /// <summary>Another account: forget what is waiting.</summary>
    public void Forget() { _account.Cancel(); _account = new(); All = Done = 0; _offline = false; Store.Abandon(); }

    private void Queue(int count, Func<CancellationToken, Task> work, Action<Exception> broken)
    {
        if (!Busy) { All = Done = 0; _step = DateTime.UtcNow; }
        All += count;
        var before = _last;
        var stop = _account.Token;
        Interlocked.Increment(ref _open);
        _last = Task.Run(async () =>
        {
            await before;
            try { if (!stop.IsCancellationRequested) await work(stop); }
            catch (Exception e) when (!stop.IsCancellationRequested) { InventoryPlus.Problem("A change failed", e); Report(stop, count, () => broken(e)); }
            catch (Exception) { }
            finally { if (Interlocked.Decrement(ref _open) == 0) _onDash(() => Idle?.Invoke()); }
        });
    }

    private void Report(CancellationToken stop, int done, Action act)
    {
        _step = DateTime.UtcNow;
        _onDash(() => { if (stop.IsCancellationRequested) return; Done += done; act(); });
    }

    /// <summary>These as the cloud has them now, without those that are gone.</summary>
    public void Find(List<Rec> some, Action<List<Rec>> found)
    {
        var stop = _account.Token;
        _ = Task.Run(async () =>
        {
            var list = new List<Rec>();
            foreach (var r in some)
                try
                {
                    Rec? now = null;
                    await Until(r.OwnerId, r.RecordId, stop, async () => now = await Newest(r.OwnerId, r.RecordId));
                    if (now is { IsDeleted: false, Path: not null }) list.Add(now);
                }
                catch (Exception x) { if (stop.IsCancellationRequested) return; InventoryPlus.Problem("Could not look for what was uploaded: " + r.Name, x); }
            Report(stop, 0, () => found(list));
        });
    }

    /// <summary>What was left over from last time: where each of these is now (null = not there any more). Those that cannot be told are left out.</summary>
    public void Look(List<Wish> wishes, Action<List<(Wish, Rec?)>> found)
    {
        var stop = _account.Token;
        _ = Task.Run(async () =>
        {
            var list = new List<(Wish, Rec?)>();
            foreach (var w in wishes)
                try
                {
                    Rec? now = null;
                    await Until(w.Owner, w.Id, stop, async () => now = await Newest(w.Owner, w.Id));
                    if (now != null && now.Path == w.Path) await Home(w.Owner, now.Path, stop);
                    list.Add((w, now));
                }
                catch (Exception x) when (!stop.IsCancellationRequested) { InventoryPlus.Note($"Cannot carry on with {w.Name} yet: {x.Message}"); }
                catch (Exception) { return; }
            Report(stop, 0, () => found(list));
        });
    }

    /// <summary>
    /// After something was put into a folder: is the folder still there? Another PC may have deleted or moved it meanwhile. The cloud says "OK" all the same,
    /// and the thing would be in no folder at all, where no inventory shows it. So the folder is made again.
    /// </summary>
    private async Task Home(string owner, string path, CancellationToken stop)
    {
        try
        {
            bool made = false;
            await Until(owner, OrderAccount.RecordId, stop, async () => made |= await FolderMove.Home(path, new RealCloud(this, owner, stop, _ => { }), null));
            if (made) InventoryPlus.Note($"The folder was gone from the cloud, so it was made again: {path}");
        }
        catch (Exception x) when (!stop.IsCancellationRequested) { InventoryPlus.Problem("Could not see whether the folder is still there: " + path, x); }
    }

    /// <summary>The same for an item that was just saved. Where it is now counts, not where it was saved: its folder may have been moved since.</summary>
    public void Settle(string owner, string id) => Queue(0, async stop =>
    {
        Rec? now = null;
        await Until(owner, id, stop, async () => now = await Newest(owner, id));
        if (now != null) await Home(owner, now.Path, stop);
    }, _ => { });

    // ---- moving and renaming ----

    /// <summary>"saved" gets each record as the cloud now has it; "finished" gets what did not work, and why.</summary>
    public void Do(List<Edit> edits, Action<Rec> saved, Action<List<(Edit, string)>> finished)
    {
        Store.Want(edits);
        Queue(edits.Count, async stop =>
        {
            var failed = await SaveAll(edits, stop, rec => Report(stop, 1, () => saved(rec)), () => Report(stop, 1, () => { }));
            foreach (var (owner, to) in edits.Where(e => e.From != e.To && failed.All(f => f.Item1.Id != e.Id)).Select(e => (e.Owner, e.To)).Distinct()) await Home(owner, to, stop);
            Store.Settled(edits.Select(e => (e.Owner, e.Id)));
            foreach (var (e, why) in failed) { InventoryPlus.Note($"Not changed: {e.OldName}: {why}"); Store.Log(new { failed = e.Id, why }); }
            Report(stop, 0, () => finished(failed));
        }, x => { Store.Settled(edits.Select(e => (e.Owner, e.Id))); finished(edits.Select(e => (e, x.Message)).ToList()); });
    }

    // ---- no connection ----

    public const string NotThere = "it does not exist any more";
    private const int Rounds = 8;

    /// <summary>The cloud did not answer. That says nothing about whether a change can be made, so it is tried again.</summary>
    private sealed class NoAnswer : Exception { public NoAnswer() : base("no connection to the cloud") { } }

    private static bool Far(Exception x) => x is NoAnswer or ObjectDisposedException or HttpRequestException or HttpIOException or System.Net.Sockets.SocketException or OperationCanceledException or TimeoutException || x.InnerException is { } i && Far(i);
    private static bool Far(HttpStatusCode s) => s == 0 || (int)s is 408 or 429 or >= 500;
    /// <summary>"OK" with nothing in it is an answer that broke off on the way.</summary>
    internal static bool Broken<T>(CloudResult<T> r) where T : class => r.IsOK && r.Entity == null;

    private void Connection(bool lost) { if (_offline == lost) return; _offline = lost; _onDash(() => Told?.Invoke()); }

    /// <summary>Asks the cloud for a record and does not give up: comes back with an answer as soon as there is a connection, however long that takes.</summary>
    private async Task<CloudResult<Rec>> Ask(string owner, string id, CancellationToken stop)
    {
        for (int pause = 2000; ; pause = Math.Min(pause * 2, 30000))
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                var r = await E.Cloud.Records.GetRecord<Rec>(owner, id);
                if (!Far(r.State) && !Broken(r)) { Connection(false); return r; }
            }
            catch (Exception x) when (Far(x)) { }
            stop.ThrowIfCancellationRequested();
            Connection(true);
            await Task.Delay(pause, stop);
        }
    }

    /// <summary>Does something that may be done again, until it works or fails for a reason of its own; waits while there is no connection.</summary>
    private async Task Until(string owner, string id, CancellationToken stop, Func<Task> work)
    {
        for (int round = 1; ; round++)
        {
            try { await work(); return; }
            catch (Exception x) when (Far(x) && round < Rounds && !stop.IsCancellationRequested) { }
            await Task.Delay(1000 * round, stop);
            await Ask(owner, id, stop);
        }
    }

    // ---- saving ----

    /// <summary>Hands all of them to the game first and then waits, which is much quicker than one at a time. Those that found no connection are done again when it is back.</summary>
    private async Task<List<(Edit, string)>> SaveAll(List<Edit> edits, CancellationToken stop, Action<Rec> saved, Action missed)
    {
        var failed = new List<(Edit, string)>();
        var had = new Dictionary<string, bool>();    // was it the same here and in the cloud before we changed it?
        var todo = edits;
        for (int round = 1; ; round++)
        {
            var again = new List<Edit>();
            void Missed(Edit e, Exception x)
            {
                if (Far(x) && round < Rounds) { again.Add(e); return; }
                failed.Add((e, x.Message));
                missed();
            }
            var open = new List<(Edit edit, EngineRecordUploadTask task)>();
            foreach (var e in todo)
            {
                stop.ThrowIfCancellationRequested();
                if (again.Count > 0) { again.Add(e); continue; }    // no connection: the others need not find that out too
                try { var (task, synced) = await Save(e); had.TryAdd(e.Id, synced); open.Add((e, task)); }
                catch (Exception x) when (!stop.IsCancellationRequested) { Missed(e, x); }
            }
            foreach (var (e, task) in open)
            {
                try { saved((await Arrived(e, task, had[e.Id], stop)).Record); }
                catch (Exception x) when (!stop.IsCancellationRequested)
                {
                    if (Far(x) && round >= Rounds) try { await TakeBack(e, task.Record, had[e.Id], await Ask(e.Owner, e.Id, stop)); } catch (Exception y) when (!stop.IsCancellationRequested) { InventoryPlus.Problem("Could not take a change back", y); }
                    Missed(e, x);
                }
            }
            if (again.Count == 0) return failed;
            await Task.Delay(1000 * round, stop);
            await Ask(again[0].Owner, again[0].Id, stop);
            todo = again;
        }
    }

    /// <summary>Waits until the cloud has the change. If it was refused, it is undone on this PC too, else the game would try it again at every sign-in.</summary>
    private async Task<EngineRecordUploadTask> Arrived(Edit e, EngineRecordUploadTask task, bool had, CancellationToken stop)
    {
        for (int turn = 0; ; turn++)
        {
            if (await Uploaded(task, stop)) return task;
            var cloud = await Ask(e.Owner, e.Id, stop);
            // Only the answer got lost: the cloud has it. The game looks once more, sees the same and notes that it is saved
            if (cloud.IsOK && cloud.Entity is { IsDeleted: false } c && c.Path == e.To && c.Name == e.NewName) { SyncData.Again(task.Record); return task; }
            if (SyncLogic.Passing(task.FailReason)) throw new NoAnswer();
            if (task.FailReason == SyncLogic.Conflict && Same(task.Record, had, cloud) && turn == 0)
            {
                // Somebody saved it at the same moment: start again from their copy
                await E.LocalDB.DeleteRecordAsync(e.Owner, e.Id);
                (task, _) = await Save(e);
                continue;
            }
            await TakeBack(e, task.Record, had, cloud);
            throw new Exception("the cloud refused it (" + Logic.Cut(task.FailReason ?? "no reason given", 80) + ")");
        }
    }

    /// <summary>Does the copy on this PC hold nothing that the cloud does not have?</summary>
    private static bool Same(Rec here, bool had, CloudResult<Rec> cloud) => had || cloud.IsOK && cloud.Entity?.AssetURI == here.AssetURI;

    private static async Task TakeBack(Edit e, Rec here, bool had, CloudResult<Rec> cloud)
    {
        if (Same(here, had, cloud)) { await E.LocalDB.DeleteRecordAsync(e.Owner, e.Id); return; }
        // An item that was never uploaded exists only here, so that one is saved again as it was
        (here.Path, here.Name) = (e.From, e.OldName);
        await Send(here);
    }

    private static async Task<bool> Uploaded(EngineRecordUploadTask task, CancellationToken stop)
    {
        try { await task.Task.WaitAsync(stop); }
        catch (Exception) when (!stop.IsCancellationRequested) { return false; }
        return !task.Failed;
    }

    /// <summary>Changes the newest copy of the record and hands it to the game to upload.</summary>
    private static async Task<(EngineRecordUploadTask, bool synced)> Save(Edit e)
    {
        var rec = await Newest(e.Owner, e.Id) ?? throw new Exception(NotThere);
        if (rec.Path != e.From && rec.Path != e.To) throw new Exception("it has been moved somewhere else meanwhile");
        if (rec.Name != e.OldName && rec.Name != e.NewName) throw new Exception("it has been renamed meanwhile");
        bool synced = rec.IsSynced;
        Store.Log(new { change = e.Id, owner = e.Owner, from = rec.Path, to = e.To, name = rec.Name, newName = rec.Name == e.NewName ? null : e.NewName });
        rec.Path = e.To;
        rec.Name = e.NewName;
        return (await Send(rec), synced);
    }

    /// <summary>The newest copy of a record, here or in the cloud; null if it does not exist (any more).</summary>
    private static async Task<Rec?> Newest(string owner, string id)
    {
        for (int turn = 0; ; turn++)
        {
            var r = await E.RecordManager.FetchRecord(owner, id);
            if (r.State == HttpStatusCode.NotFound || r.Entity?.IsDeleted == true) return null;
            if (r.State == HttpStatusCode.Conflict)
            {
                // Mostly our own change, of which the answer got lost. The cloud's copy counts, unless the one here has contents of its own
                if (turn == 0 && r.Entity is { ConflictingCloudVersion: { } c } mine && c.AssetURI == mine.AssetURI && c.IsPublic == mine.IsPublic) { await E.LocalDB.DeleteRecordAsync(owner, id); continue; }
                throw new Exception("it was changed on another PC at the same time");
            }
            if (Far(r.State) || Broken(r)) throw new NoAnswer();
            return r.IsOK && r.Entity != null ? r.Entity : throw new Exception($"the cloud gave no copy of it ({r.State})");
        }
    }

    private static async Task<EngineRecordUploadTask> Send(Rec rec)
    {
        Saving[rec.RecordId] = true;
        try
        {
            var result = await E.RecordManager.SaveRecord(rec);
            return result.saved && result.task != null ? result.task : throw new Exception("this PC could not save it");
        }
        finally { Saving.TryRemove(rec.RecordId, out _); }
    }

    // ---- deleting ----

    /// <summary>Deletes items. The whole record goes into the log first.</summary>
    public void Delete(List<Rec> records, Action<List<(Rec, string)>> finished)
    {
        Store.WantGone(records);
        Queue(records.Count, async stop =>
        {
            var failed = new List<(Rec, string)>();
            foreach (var rec in records)
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    Store.Log(new { delete = rec });
                    await Until(rec.OwnerId, rec.RecordId, stop, () => Remove(rec, stop));
                }
                catch (Exception x) when (!stop.IsCancellationRequested) { failed.Add((rec, x.Message)); InventoryPlus.Note($"Not deleted: {rec.Name}: {x.Message}"); }
                Store.Settled(new[] { (rec.OwnerId, rec.RecordId) });
                Report(stop, 1, () => { });
            }
            Report(stop, 0, () => finished(failed));
        }, x => { Store.Settled(records.Select(r => (r.OwnerId, r.RecordId))); finished(records.Select(r => (r, x.Message)).ToList()); });
    }

    /// <summary>Deletes one record for good.</summary>
    private static async Task Remove(Rec rec, CancellationToken stop)
    {
        await UploadsOver(new HashSet<string> { rec.RecordId }, stop);
        await E.RecordManager.DeleteRecord(rec);
        if (!await IsGone(rec.OwnerId, rec.RecordId)) throw new Exception("the cloud still has it");
        SyncData.Settle(rec.OwnerId, rec.RecordId);
    }

    /// <summary>An upload that is still on its way would put a deleted thing back, and into a folder that may be gone by then: nobody would ever see it again. The game cannot stop one, so it is waited for.</summary>
    private static async Task UploadsOver(HashSet<string> ids, CancellationToken stop)
    {
        while (SyncData.Uploading(ids)) await Task.Delay(400, stop);
    }

    /// <summary>
    /// Deletes a folder with all that is in it, or a link. The game's own way does not wait for the things inside, so a lost connection leaves them behind in no folder at all.
    /// Here a folder only goes once the cloud says it is empty, and nothing goes if there is something in it that the page did not show ("known").
    /// </summary>
    public void DeleteFolder(Rec entry, string? inside, HashSet<string> known, Action<string?> finished) => Queue(1, async stop =>
    {
        string? why = null;
        var cloud = new RealCloud(this, entry.OwnerId, stop, _ => { });
        var seen = new List<(string path, Rec rec)>();
        async Task Look(string path)
        {
            foreach (var r in await cloud.List(path))
            {
                if (!known.Contains(r.RecordId)) throw new Exception($"there is something in it that was not shown here ({Logic.Cut(Logic.Plain(r.Name), 40)}). Close and open the inventory to see it");
                seen.Add((path, r));
                if (r.RecordType == "directory") await Look(path + "\\" + r.Name);
            }
        }
        async Task Clear(string path)
        {
            for (int wait = 0; ; wait++)
            {
                var here = await cloud.List(path);
                if (here.Count == 0) return;
                if (wait > 12) throw new Exception("the cloud still shows things in it");
                if (wait > 0) await Task.Delay(1000, stop);
                var ours = here.Where(r => known.Contains(r.RecordId)).ToList();
                foreach (var some in ours.Where(r => r.RecordType != "directory").Chunk(8)) await Task.WhenAll(some.Select(r => Remove(r, stop)));
                foreach (var r in ours.Where(r => r.RecordType == "directory")) { await Clear(path + "\\" + r.Name); await Gone(r, path + "\\" + r.Name); }
            }
        }
        // Something another PC put in at the very last moment would be in no folder: then the folder comes back
        async Task Gone(Rec folder, string? itsPath)
        {
            await Remove(folder, stop);
            if (itsPath == null || (await cloud.List(itsPath)).Count == 0) return;
            await FolderMove.Home(itsPath, cloud, folder);
            throw new Exception("something new was just put into it");
        }
        try
        {
            await UploadsOver(known, stop);
            if (inside != null) { await Until(entry.OwnerId, entry.RecordId, stop, async () => { seen.Clear(); await Look(inside); }); await Until(entry.OwnerId, entry.RecordId, stop, () => Clear(inside)); }
            await Until(entry.OwnerId, entry.RecordId, stop, () => Gone(entry, inside));
        }
        catch (Exception x) when (!stop.IsCancellationRequested) { why = x.Message; InventoryPlus.Note($"Not deleted: {entry.Path}\\{entry.Name}: {x.Message}"); }
        Report(stop, 1, () => finished(why));
    }, x => finished(x.Message));

    /// <summary>Any other work that has to wait for the changes before it, such as deleting a folder just emptied.</summary>
    public void Then(Func<Task> work, Action<string?> finished) => Queue(1, async stop =>
    {
        string? why = null;
        try { await work(); } catch (Exception x) { why = x.Message; InventoryPlus.Problem("A change failed", x); }
        Report(stop, 1, () => finished(why));
    }, x => finished(x.Message));

    /// <summary>A folder made just now is saved by the game itself; later changes wait until the cloud has it.</summary>
    public void WaitFor(Rec made) => Then(async () =>
    {
        for (int i = 0; i < 40; i++)
        {
            if ((await E.Cloud.Records.GetRecord<Rec>(made.OwnerId, made.RecordId)) is { IsOK: true, Entity.IsDeleted: false }) return;
            await Task.Delay(750);
        }
    }, _ => { });

    public static async Task<bool> IsGone(string owner, string id)
    {
        for (int i = 0; i < 8; i++)
        {
            var c = await E.Cloud.Records.GetRecord<Rec>(owner, id);
            if (c.State == HttpStatusCode.NotFound || c.Entity?.IsDeleted == true) return true;
            if (Far(c.State) || Broken(c)) throw new NoAnswer();
            await Task.Delay(1000);
        }
        return false;
    }
}
