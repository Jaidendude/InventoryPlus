// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using Rec = FrooxEngine.Store.Record;

namespace InventoryPlus;

/// <summary>
/// One folder to be moved or renamed. From and To are whole paths with the folder's own name at the end. Kept in a file until it is finished.
/// The cloud ties a folder to its path, so a move is: make the folder at the new place, move what is in it, remove the old one once it is empty.
/// </summary>
internal sealed record Job(string Owner, string From, string To, string? FromId, string? OutId, string? IntoId, bool Begun)
{
    /// <summary>Puts everything back, from however far this one got.</summary>
    public Job Back() => new(Owner, To, From, null, IntoId, OutId, true);
    public string Name => Logic.Split(To).name;
    public bool Same(Job o) => Owner == o.Owner && From == o.From && To == o.To;
}

/// <summary>What a folder move needs from the cloud. The test program has a pretend one that breaks off at every possible moment.</summary>
internal interface ICloudFolders
{
    string Id(string path, string name);
    /// <summary>Everything directly in a folder. Throws if the cloud did not answer.</summary>
    Task<List<Rec>> List(string path);
    /// <summary>One record, or null if there is none. Throws if the cloud did not answer.</summary>
    Task<Rec?> Get(string id);
    Task Make(string path, string name, Rec like);
    /// <summary>Moves records; gives back the reasons of those that did not work.</summary>
    Task<List<string>> Move(List<Edit> edits);
    /// <summary>Returns only when the cloud no longer has it.</summary>
    Task Delete(Rec folder);
    /// <summary>Waits until the game has nothing left to upload: something just saved into the folder may still be on its way.</summary>
    Task Quiet();
    /// <summary>Did this PC save this item since the start? Then it may already be in the new place.</summary>
    bool Ours(string id);
    Task Wait(int ms);
}

/// <summary>Cannot be done, and trying again will not help.</summary>
internal sealed class Refused : Exception { public Refused(string why) : base(why) { } }

/// <summary>Does the steps of a folder move. It works from what the cloud has now, so it can break off anywhere and be started again.</summary>
internal static class FolderMove
{
    private const int Batch = 20, Patience = 12;
    private sealed record Node(string From, string To, Rec Folder);

    public static async Task Run(Job job, ICloudFolders c, Action begin)
    {
        var nodes = new List<Node>();
        bool begun = job.Begun;
        try { await Steps(job, c, () => { begin(); begun = true; }, nodes); }
        catch (Refused) when (begun)
        {
            // It ends here, half done because of another PC. What it has moved so far must not be left without a folder
            foreach (string path in nodes.SelectMany(n => new[] { n.To, n.From }).Append(job.To).Append(job.From).Distinct())
                if ((await c.List(path)).Count > 0) await Home(path, c, null);
            throw;
        }
    }

    private static async Task Steps(Job job, ICloudFolders c, Action begin, List<Node> nodes)
    {
        var (fromUp, fromName) = Logic.Split(job.From);
        var (toUp, toName) = Logic.Split(job.To);
        if (Logic.Inside(job.To, job.From)) throw new Refused("a folder cannot go into itself");
        if (job.IntoId != null && !Is(await c.Get(job.IntoId), toUp)) throw new Refused("the folder it goes into is not there any more");

        var top = await c.Get(job.FromId ?? c.Id(fromUp, fromName));
        if (!Is(top, job.From))
        {
            if (!job.Begun || !Is(await c.Get(c.Id(toUp, toName)), job.To)) throw new Refused("it is not there any more");
            if ((await c.List(job.From)).Count == 0) { await Home(job.To, c, null); return; }    // the old one is removed last, so all is done
            await Home(job.From, c, null);
            top = await c.Get(c.Id(fromUp, fromName));
            if (!Is(top, job.From)) throw new Exception("the old folder could not be put back");
        }

        // The whole tree first, parents before children
        nodes.Add(new(job.From, job.To, top!));
        for (int i = 0; i < nodes.Count; i++)
            foreach (var r in await c.List(nodes[i].From))
                if (r.RecordType == "directory") nodes.Add(new(nodes[i].From + "\\" + r.Name, nodes[i].To + "\\" + r.Name, r));

        if (!job.Begun)
        {
            foreach (var n in nodes)
            {
                var (up, name) = Logic.Split(n.To);
                if (await c.Get(c.Id(up, name)) != null || (await c.List(n.To)).Any(r => !c.Ours(r.RecordId))) throw new Refused("there is already something with that name there");
            }
            begin();    // from here on it has to be finished or put back
        }

        foreach (var n in nodes)
        {
            var (up, name) = Logic.Split(n.To);
            var there = await c.Get(c.Id(up, name));
            if (there == null) await c.Make(up, name, n.Folder);
            else if (!Is(there, n.To)) throw new Refused("the cloud mixes that name up with another folder");    // its ID is made from path and name without a gap: A + BC is the same as AB + C
        }

        await c.Quiet();
        string? failed = null;
        foreach (var n in nodes) failed = await Empty(n, c) ?? failed;
        if (failed != null) throw new Exception(failed);
        // Another PC may have moved or deleted the new place meanwhile, and the cloud takes things without a word into folders that are not there
        await Home(job.To, c, top);
        foreach (var n in nodes.Skip(1)) await Home(n.To, c, n.Folder);

        await c.Quiet();
        // Children before parents, and only what the cloud says is empty
        for (int i = nodes.Count - 1; i >= 0; i--)
        {
            for (int wait = 0; (await c.List(nodes[i].From)).Count > 0; wait++)
            {
                if (wait >= Patience) throw new Exception("something new was put into the old folder");
                await c.Wait(1000);
            }
            await c.Delete(nodes[i].Folder);
            // Something may have come in at the very last moment. Whoever puts it there looks for the folder afterwards, we look for things afterwards: one of the two sees it
            if ((await c.List(nodes[i].From)).Count == 0) continue;
            await Home(nodes[i].From, c, nodes[i].Folder);
            throw new Exception("something new was put into the old folder");
        }
    }

    /// <summary>
    /// Makes every folder on the way to a path that the cloud does not have (any more). A thing whose folder is gone still exists, but no inventory shows it.
    /// "Like" gives the sharing; without it a folder is private.
    /// </summary>
    public static async Task<bool> Home(string path, ICloudFolders c, Rec? like)
    {
        var way = new List<(string up, string name)>();
        for (string p = path; p.Contains('\\'); p = way[0].up) way.Insert(0, Logic.Split(p));
        for (int round = 0; ; round++)
        {
            var there = await Task.WhenAll(way.Select(w => c.Get(c.Id(w.up, w.name))));
            var gone = way.Where((_, i) => there[i] == null).ToList();
            if (gone.Count == 0) return round > 0;
            if (round > 5) throw new Exception("the folder could not be put back");
            foreach (var (up, name) in gone) await c.Make(up, name, like != null && like.Path == up && like.Name == name ? like : new Rec { OwnerId = like?.OwnerId });
        }
    }

    private static bool Is(Rec? r, string path) => r != null && r.RecordType == "directory" && r.Path + "\\" + r.Name == path;

    /// <summary>Moves everything that is not a folder. Gives back a reason if something stayed behind.</summary>
    private static async Task<string?> Empty(Node n, ICloudFolders c)
    {
        var done = new HashSet<string>();
        for (int wait = 0; ;)
        {
            var here = (await c.List(n.From)).Where(r => r.RecordType != "directory").ToList();
            if (here.Count == 0) return null;
            var todo = here.Where(r => !done.Contains(r.RecordId)).Take(Batch).ToList();
            if (todo.Count == 0)    // moved already, but the list of the cloud is a moment behind
            {
                if (++wait > Patience) return "the cloud still shows things in the old folder";
                await c.Wait(1000);
                continue;
            }
            var failed = await c.Move(todo.Select(r => new Edit(r.OwnerId, r.RecordId, n.From, n.To, r.Name, r.Name)).ToList());
            if (failed.Count > 0) return failed[0];
            foreach (var r in todo) done.Add(r.RecordId);
        }
    }
}
