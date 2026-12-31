// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using System.Net;
using FrooxEngine;
using SkyFrost.Base;
using Rec = FrooxEngine.Store.Record;

namespace InventoryPlus;

// The real cloud, for one folder move
internal sealed partial class Changes
{
    /// <summary>A new folder record that looks like the old one: sharing, date and so on.</summary>
    public static Rec FolderLike(string path, string name, Rec like)
    {
        var r = RecordHelper.CreateForDirectory<Rec>(like.OwnerId, path, name);
        r.InheritPermissions(like);
        r.IsListed = like.IsListed;
        r.CreationTime = like.CreationTime ?? like.LastModificationTime;
        r.Description = like.Description;
        r.ThumbnailURI = like.ThumbnailURI;
        if (like.Tags != null) r.Tags = new HashSet<string>(like.Tags);
        return r;
    }

    private sealed class RealCloud : ICloudFolders
    {
        private readonly string _owner;
        private readonly CancellationToken _stop;
        private readonly Action<Rec> _saved;
        private readonly Changes _home;
        private readonly bool _adopt;    // carried on after a restart: things in the new place are from before it
        public RealCloud(Changes home, string owner, CancellationToken stop, Action<Rec> saved, bool adopt = false) { _home = home; _owner = owner; _stop = stop; _saved = saved; _adopt = adopt; }

        public bool Ours(string id) => _adopt || SavedHere.ContainsKey(id);

        public string Id(string path, string name) => RecordHelper.CreateForDirectory<Rec>(_owner, path, name).RecordId;
        public Task Wait(int ms) => Task.Delay(ms, _stop);

        public async Task Quiet()
        {
            float last = -1;
            for (int i = 0; E.RecordManager.SyncingRecordsCount is var n and > 0; i++)
            {
                float now = n + (E.RecordManager.CurrentUploadTask?.Progress ?? 0);
                if (now != last) (last, i) = (now, 0);    // it is getting on
                if (i > 300) throw new Exception("Resonite is still uploading something else");
                await Task.Delay(1000, _stop);
            }
        }

        public async Task<List<Rec>> List(string path)
        {
            _stop.ThrowIfCancellationRequested();
            var r = await E.Cloud.Records.GetRecords<Rec>(_owner, null, path);
            if (r.State == HttpStatusCode.NotFound) return new();
            if (Far(r.State) || Broken(r)) throw new NoAnswer();
            if (!r.IsOK || r.Entity == null) throw new Exception($"the cloud gave no list ({r.State})");
            return r.Entity.Where(x => !x.IsDeleted).ToList();
        }

        public async Task<Rec?> Get(string id)
        {
            _stop.ThrowIfCancellationRequested();
            var r = await E.Cloud.Records.GetRecord<Rec>(_owner, id);
            if (r.State == HttpStatusCode.NotFound || r.Entity?.IsDeleted == true) return null;
            if (Far(r.State) || Broken(r)) throw new NoAnswer();
            return r.IsOK && r.Entity != null ? r.Entity : throw new Exception($"the cloud gave no answer ({r.State})");
        }

        public async Task Make(string path, string name, Rec like)
        {
            like.OwnerId ??= _owner;
            // The copy on this PC may have a change of sharing that is still on its way
            if (like.RecordId != null && await E.LocalDB.TryFetchRecordAsync(_owner, like.RecordId) is { IsSynced: false, IsDeleted: false } newer) like = newer;
            var rec = FolderLike(path, name, like);
            _stop.ThrowIfCancellationRequested();
            Store.Log(new { makeFolder = rec.RecordId, owner = _owner, path, name });
            await E.LocalDB.DeleteRecordAsync(_owner, rec.RecordId);    // a leftover of an earlier folder with this name would block the new one
            var task = await Send(rec);
            if (!await Uploaded(task, _stop) && await Get(rec.RecordId) == null)
            {
                await E.LocalDB.DeleteRecordAsync(_owner, rec.RecordId);
                if (SyncLogic.Passing(task.FailReason)) throw new NoAnswer();
                throw new Exception("the cloud refused the new folder (" + Logic.Cut(task.FailReason ?? "no reason given", 80) + ")");
            }
            _saved(task.Record);
        }

        public async Task<List<string>> Move(List<Edit> edits) => (await _home.SaveAll(edits, _stop, _saved, () => { })).Select(f => f.Item2).ToList();

        public async Task Delete(Rec folder)
        {
            // Asked for once more, by ID: it must be the folder that was emptied
            if (await Get(folder.RecordId) is not { RecordType: "directory" } now) return;
            if (now.Path != folder.Path || now.Name != folder.Name) throw new Exception("the old folder was changed meanwhile");
            Store.Log(new { deleteEmptyFolder = now });
            _stop.ThrowIfCancellationRequested();
            await E.RecordManager.DeleteRecord(now);
            if (!await IsGone(_owner, now.RecordId)) throw new Exception("the cloud still has the old folder");
        }
    }

    /// <summary>Items this PC saved since the start, and the path they have in the cloud. One of these in the new place of a folder that is still being moved is no stranger: it was saved into the folder after the page showed it there.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> SavedHere = new();

    /// <summary>Items saved here whose first upload has not ended yet.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Fresh = new();

    /// <summary>Waiting before each try after a fault. (A lost connection is waited for and does not count.) The test helper makes them shorter.</summary>
    private static int[] Pauses = { 0, 3000, 8000, 15000, 30000 };

    /// <summary>
    /// Moves a folder with everything in it. "Begun" is called when the first change is about to be made; "saved" gets each record as the cloud now has it;
    /// "finished" gets null, or why it stopped and whether trying again can help.
    /// </summary>
    public void MoveFolder(Job job, int count, bool adopt, Action<Rec> saved, Action<string?, bool, Job> finished)
    {
        Queue(count, async stop =>
        {
            int told = 0;
            void Tell(Rec r) { bool counts = Interlocked.Increment(ref told) <= count; Report(stop, counts ? 1 : 0, () => saved(r)); }
            var cloud = new RealCloud(this, job.Owner, stop, Tell, adopt);
            string? why = null;
            bool again = true;
            for (int n = 0, far = 0; n < Pauses.Length;)
            {
                await Task.Delay(Pauses[n], stop);
                try { await FolderMove.Run(job, cloud, () => { var begun = job with { Begun = true }; Store.Keep(begun); job = begun; }); why = null; break; }
                catch (Refused x) { why = x.Message; again = false; break; }
                catch (Exception x) when (!stop.IsCancellationRequested)
                {
                    why = x.Message;
                    InventoryPlus.Note($"Moving {job.From} stopped: {x.Message}");
                    if (Far(x) && ++far < 50) await Ask(job.Owner, OrderAccount.RecordId, stop); else n++;
                }
            }
            stop.ThrowIfCancellationRequested();
            if (why == null || !job.Begun) Store.Drop(job);
            Store.Log(new { folderMove = why ?? "finished", job.From, job.To });
            Report(stop, Math.Max(0, count - told), () => finished(why, again, job));
        }, x => finished(x.Message, true, job));
    }
}
