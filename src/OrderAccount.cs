// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using System.Net;
using FrooxEngine;
using SkyFrost.Base;
using Rec = FrooxEngine.Store.Record;

namespace InventoryPlus;

// Your own orders in your account: one private record outside the inventory, holding a small text file.
internal sealed partial class Changes
{
    /// <summary>Keeps the orders on this PC and those in the account the same. Looks when the page opens, saves a few seconds after a change. Nothing is lost if it fails: the orders are in a file here first.</summary>
    public sealed class OrderAccount
    {
        public const string RecordId = "R-InventoryRevampOrder", RecordType = "inventoryorder";
        private const int SaveAfter = 5000;
        private static readonly TimeSpan LookAgain = TimeSpan.FromMinutes(1);

        private readonly SemaphoreSlim _one = new(1);
        private readonly Action _changed;    // called on another thread
        private string? _user, _asset;
        private OrderBook? _known;           // what the account had at _asset
        private DateTime _looked;
        private int _edits;
        private volatile bool _waiting;

        /// <summary>For the options menu.</summary>
        public string State { get; private set; } = "";

        public OrderAccount(Action changed) => _changed = changed;

        public static bool On => InventoryPlus.Get(InventoryPlus.OrderInAccount);

        /// <summary>Another account, or nobody.</summary>
        public void Use(string? user) { _user = user; _asset = null; _known = null; _looked = default; _waiting = false; State = ""; }

        /// <summary>The page is opened: another PC may have changed something.</summary>
        public void Look(bool now = false)
        {
            if (!On || _user is not { } user || !now && DateTime.UtcNow - _looked < LookAgain) return;
            _looked = DateTime.UtcNow;
            _ = Task.Run(() => Sync(user));
        }

        /// <summary>An order was changed here. Several changes in a row are saved together.</summary>
        public void Edited()
        {
            if (!On || _user is not { } user) return;
            int mine = Interlocked.Increment(ref _edits);
            _waiting = true;
            _ = Task.Run(async () => { await Task.Delay(SaveAfter); if (mine == _edits && _waiting) await Sync(user); });
        }

        /// <summary>The page is closed: do not wait any longer.</summary>
        public void Finish() { if (_waiting && _user is { } user) _ = Task.Run(() => Sync(user)); }

        private async Task Sync(string user)
        {
            await _one.WaitAsync();
            try
            {
                _waiting = false;
                for (int turn = 0; ; turn++)
                    if (await Once(user)) return;
                    else if (turn == 3) throw new Exception("another PC keeps changing it");
            }
            catch (Exception e)
            {
                if (user != _user) return;
                State = "Not in your account yet: " + Logic.Cut(e.Message, 60);
                InventoryPlus.Note("Your order was not saved in the account (it is safe on this PC): " + e.Message);
            }
            finally { _one.Release(); }
        }

        /// <summary>False if somebody else saved at the same moment, so that it has to be done again.</summary>
        private async Task<bool> Once(string user)
        {
            if (E.RecordManager.ReadOnly) throw new Exception("Resonite is not saving anything right now");
            var r = await E.Cloud.Records.GetRecord<Rec>(user, RecordId);
            bool there = r.IsOK && r.Entity is { IsDeleted: false };
            if (!there && !r.IsOK && r.State != HttpStatusCode.NotFound || Changes.Broken(r)) throw new Exception("the cloud could not be reached");
            string? asset = there ? r.Entity!.AssetURI : null;
            if (_known == null || asset != _asset)
            {
                var book = asset == null ? new OrderBook() : OrderBook.Read(await Download(new Uri(asset)));
                if (book == null) { State = "The copy in your account is from a newer version of this mod, so it was left alone"; return true; }
                if (user != _user) return true;
                (_known, _asset) = (book, asset);
            }
            if (Store.MergeOrders(user, _known) is not var (changed, text)) return true;
            if (changed) _changed();
            if (text == null) { State = _known.Empty ? "" : "Saved in your account"; return true; }

            // The game's own way of saving; the copy on this PC must be the one just looked at
            var f = await E.RecordManager.FetchRecord(user, RecordId);
            if (f.State == HttpStatusCode.Conflict) { await E.LocalDB.DeleteRecordAsync(user, RecordId); return false; }
            var rec = f.IsOK && f.Entity is { IsDeleted: false } have ? have : null;
            if (rec == null && !f.IsOK && f.State != HttpStatusCode.NotFound || Changes.Broken(f)) throw new Exception("the cloud could not be reached");
            if (rec is { IsSynced: false }) { await E.LocalDB.DeleteRecordAsync(user, RecordId); return false; }    // left over from a save that did not arrive
            if (rec?.AssetURI != asset) return false;
            rec ??= new Rec { OwnerId = user, RecordId = RecordId, RecordType = RecordType, Name = "Inventory Plus order", CreationTime = DateTime.UtcNow };
            string temp = E.LocalDB.GetTempFilePath("json");
            await File.WriteAllTextAsync(temp, text);
            rec.AssetURI = (await E.LocalDB.ImportLocalAssetAsync(temp, FrooxEngine.Store.LocalDB.ImportLocation.Move)).ToString();
            if (user != _user) return true;
            var task = await Send(rec);
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));    // it waits its turn behind other uploads
            if (!await Uploaded(task, limit.Token))
            {
                await E.LocalDB.DeleteRecordAsync(user, RecordId);    // else the game tries it again at every sign-in
                if (task.FailReason == "Conflict") return false;
                throw new Exception("the cloud refused it (" + Logic.Cut(task.FailReason ?? "no reason given", 80) + ")");
            }
            (_known, _asset) = (OrderBook.Read(text), task.Record.AssetURI);
            State = "Saved in your account";
            return true;
        }

        private static async Task<string> Download(Uri asset)
        {
            string? file = await E.AssetManager.GatherAssetFile(asset, 0f).AsTask().WaitAsync(TimeSpan.FromSeconds(60));
            return file != null && File.Exists(file) ? await File.ReadAllTextAsync(file) : throw new Exception("the copy in the account could not be downloaded");
        }
    }
}
