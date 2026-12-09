using System;
using System.Collections.Generic;
using System.IO;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Analysis;

/// <summary>Keeps a trimmed record of past scans so a later one can be diffed against them.</summary>
//
// Separate from the layout snapshots on purpose. Those exist to undo a sort and record only paths;
// these exist to answer "what has happened to my library" and record versions, sizes and which
// collections had what switched on. Sharing one file would have made both jobs worse.
//
// Written after every scan that completed, which costs about a hundred and thirty kilobytes for
// this library. Thirty are kept, so with a scan every few days there is a couple of months of
// history to compare against - long enough to cover "what did I download last month".
public static class ScanLedgers
{
    private const string Folder = "scans";
    private const int Keep = 30;

    public static string Directory() => Storage.EnsureDir(Folder);

    // ------------------------------------------------------------------ writing

    /// <summary>Trims a finished scan down to a ledger and writes it.</summary>
    //
    // A failure here is deliberately not fatal and not even loud. Nothing else depends on the
    // ledger: the worst case is that the next diff has one fewer scan to compare against, which is
    // not worth interrupting someone over.
    public static ScanLedger? Write(ScanLedger ledger)
    {
        var name = $"scan-{ledger.TakenAt.ToLocalTime():yyyyMMdd-HHmmss}.json";

        try
        {
            var path = Path.Combine(Directory(), name);

            if (!Storage.WriteJsonAtomic(path, ledger))
            {
                Svc.Log.Warning("TDMD: could not record this scan for later comparison.");
                return null;
            }

            ledger.FileName = name;
            Prune();

            return ledger;
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: could not record this scan for later comparison.");
            return null;
        }
    }

    /// <summary>
    /// The ledger a set of records would be recorded as. Pure, so the tests can use it.
    ///
    /// Takes the records rather than a finished snapshot because the snapshot carries the diff and
    /// the diff is built from this. Passing a snapshot would be a circle.
    /// </summary>
    public static ScanLedger From(
        IReadOnlyList<ModRecord> records,
        string modRoot,
        int collectionCount,
        DateTimeOffset takenAt)
    {
        var mods = new List<ScanRecord>(records.Count);

        foreach (var mod in records)
        {
            var enabled = new List<string>();

            foreach (var state in mod.Ipc.Collections)
            {
                // Temporary collections are another plugin's business and come and go on their own.
                // Recording them would make a diff report churn nobody did.
                if (state.Temporary) continue;
                if (!state.Enabled) continue;

                enabled.Add(state.CollectionName);
            }

            enabled.Sort(StringComparer.OrdinalIgnoreCase);

            mods.Add(new ScanRecord
            {
                Directory = mod.Directory,
                Name = mod.Name,
                Author = mod.Author,
                Version = mod.Disk.Meta.Version,
                SortPath = mod.Ipc.SortPath,
                Bytes = mod.Disk.SizeOnDisk,
                Files = mod.Disk.FileCount,
                AddedMs = mod.Added?.ToUnixTimeMilliseconds() ?? 0,
                Favourite = mod.Favourite,
                EnabledIn = enabled,
            });
        }

        return new ScanLedger
        {
            TakenAt = takenAt,
            ModRoot = modRoot,
            CollectionCount = collectionCount,
            Mods = mods,
        };
    }

    // ------------------------------------------------------------------ reading

    /// <summary>Every ledger on disk, newest first. Unreadable ones are skipped, not thrown.</summary>
    public static List<ScanLedger> All()
    {
        var result = new List<ScanLedger>();

        try
        {
            var dir = Path.Combine(Storage.Dir, Folder);

            if (!System.IO.Directory.Exists(dir)) return result;

            foreach (var file in System.IO.Directory.EnumerateFiles(dir, "scan-*.json"))
            {
                var loaded = Storage.LoadJson<ScanLedger>(file);

                if (loaded is null) continue;

                loaded.FileName = Path.GetFileName(file);
                result.Add(loaded);
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: could not list the recorded scans.");
        }

        result.Sort((a, b) => b.TakenAt.CompareTo(a.TakenAt));

        return result;
    }

    /// <summary>
    /// The most recent ledger taken strictly before the given moment.
    ///
    /// The "before" matters. By the time a diff is drawn the current scan has already been
    /// recorded, so the newest ledger on disk is the one being compared rather than the one to
    /// compare against, and a diff of a scan with itself is always empty.
    /// </summary>
    public static ScanLedger? Previous(DateTimeOffset before)
    {
        foreach (var ledger in All())
            if (ledger.TakenAt < before)
                return ledger;

        return null;
    }

    public static ScanLedger? Load(string fileName)
    {
        try
        {
            var path = Path.Combine(Storage.Dir, Folder, Path.GetFileName(fileName));
            var loaded = Storage.LoadJson<ScanLedger>(path);

            if (loaded is null) return null;

            loaded.FileName = Path.GetFileName(path);

            return loaded;
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: could not read the recorded scan {fileName}.");
            return null;
        }
    }

    /// <summary>Deletes the oldest ledgers past the keep count.</summary>
    //
    // These are ours, in our own folder, and named by us. Even so the architecture test keeps
    // File.Delete out of every file but the few that need it, and this is one of them.
    private static void Prune()
    {
        try
        {
            var all = All();

            for (var i = Keep; i < all.Count; i++)
            {
                if (all[i].FileName.Length == 0) continue;

                var path = Path.Combine(Storage.Dir, Folder, all[i].FileName);

                if (File.Exists(path)) File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: could not prune the older recorded scans.");
        }
    }
}
