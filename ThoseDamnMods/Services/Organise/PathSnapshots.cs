using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Organise;

/// <summary>Records the whole library's layout before a plan runs, so it can be put back.</summary>
//
// This is what makes the sorting safe to try. Penumbra's tree is one path per mod, so applying a
// scheme replaces whatever was there; without a record of the "before", re-filing eight hundred
// mods would be a decision nobody could walk back.
//
// Every mod is recorded, not only the ones about to move. A snapshot of just the movers could not
// undo a plan whose collision handling nudged something it was not asked to touch, and it could not
// answer "what did this look like before I started" either.
//
// Ten are kept. These are small - eight hundred short records - and the tenth is far more useful
// than the disk it costs.
public static class PathSnapshots
{
    private const string Folder = "path-snapshots";
    private const string Pointer = "latest.json";
    private const int Keep = 10;

    /// <summary>Where the snapshots live, created on demand.</summary>
    public static string Directory() => Storage.EnsureDir(Folder);

    // ------------------------------------------------------------------ writing

    /// <summary>
    /// Writes down where every mod currently sits. Called before anything is sent.
    /// </summary>
    //
    // Returns the snapshot it wrote, including the file name, so the caller can fill in what it
    // actually applied afterwards. A failed write returns null, and the caller must not go on to
    // apply: a plan with no way back is exactly what this exists to prevent.
    public static PathSnapshot? Write(
        IReadOnlyList<ModRecord> mods,
        string modRoot,
        string scheme,
        (int Breaking, int Features) api)
    {
        var entries = new List<PathSnapshotEntry>(mods.Count);

        foreach (var mod in mods)
            entries.Add(new PathSnapshotEntry
            {
                Directory = mod.Directory,
                Name = mod.Ipc.DisplayName.Length > 0 ? mod.Ipc.DisplayName : mod.Name,
                Path = mod.Ipc.SortPath,
                FullDefault = mod.Ipc.FullDefault,
                NameDefault = mod.Ipc.NameDefault,
            });

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var name = $"snapshot-{stamp}.json";

        var snapshot = new PathSnapshot
        {
            TakenAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Scheme = scheme,
            ModRoot = modRoot,
            ApiBreaking = api.Breaking,
            ApiFeatures = api.Features,
            Entries = entries,
            FileName = name,
        };

        if (!Save(snapshot)) return null;

        Prune();

        return snapshot;
    }

    /// <summary>
    /// Records what each mod was switched on in, before a clean-up switches it off.
    /// </summary>
    //
    // Written before anything is sent and checked by the caller, because a clean-up with no record
    // of the settings it is about to clear is not reversible, whatever the paths say.
    public static bool RecordSwitchedOff(
        PathSnapshot snapshot, IReadOnlyDictionary<string, List<string>> switchedOff)
    {
        foreach (var pair in switchedOff) snapshot.SwitchedOff[pair.Key] = pair.Value;

        return Save(snapshot);
    }

    /// <summary>Re-writes a snapshot with the paths an apply actually set.</summary>
    public static bool RecordApplied(PathSnapshot snapshot, IReadOnlyDictionary<string, string> applied)
    {
        foreach (var pair in applied) snapshot.Applied[pair.Key] = pair.Value;

        return Save(snapshot);
    }

    private static bool Save(PathSnapshot snapshot)
    {
        var dir = Directory();
        var path = Path.Combine(dir, snapshot.FileName);

        if (!Storage.WriteJsonAtomic(path, snapshot))
        {
            Svc.Log.Error($"TDMD: could not write the layout snapshot to {path}, "
                        + "so nothing will be applied.");
            return false;
        }

        // A pointer rather than a copy, so the newest snapshot is never stored twice and can never
        // disagree with itself.
        Storage.WriteJsonAtomic(Path.Combine(dir, Pointer), new Latest { FileName = snapshot.FileName });

        return true;
    }

    // ------------------------------------------------------------------ reading

    /// <summary>Every snapshot on disk, newest first.</summary>
    public static List<PathSnapshot> All()
    {
        var result = new List<PathSnapshot>();

        try
        {
            var dir = Path.Combine(Storage.Dir, Folder);

            if (!System.IO.Directory.Exists(dir)) return result;

            foreach (var file in System.IO.Directory.EnumerateFiles(dir, "snapshot-*.json"))
            {
                var loaded = Storage.LoadJson<PathSnapshot>(file);

                if (loaded is null) continue;

                // The file name is where the stamp lives, and a snapshot that has been renamed or
                // copied should still point at itself rather than at whatever it was called before.
                result.Add(With(loaded, Path.GetFileName(file)));
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: could not list the layout snapshots.");
        }

        result.Sort((a, b) => b.TakenAtUnixMs.CompareTo(a.TakenAtUnixMs));

        return result;
    }

    public static PathSnapshot? Newest()
    {
        var all = All();

        return all.Count > 0 ? all[0] : null;
    }

    public static PathSnapshot? Load(string fileName)
    {
        try
        {
            var path = Path.Combine(Storage.Dir, Folder, Path.GetFileName(fileName));
            var loaded = Storage.LoadJson<PathSnapshot>(path);

            return loaded is null ? null : With(loaded, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: could not read the snapshot {fileName}.");
            return null;
        }
    }

    private static PathSnapshot With(PathSnapshot snapshot, string fileName) => new()
    {
        Version = snapshot.Version,
        TakenAtUnixMs = snapshot.TakenAtUnixMs,
        Scheme = snapshot.Scheme,
        ModRoot = snapshot.ModRoot,
        ApiBreaking = snapshot.ApiBreaking,
        ApiFeatures = snapshot.ApiFeatures,
        Entries = snapshot.Entries,
        Applied = snapshot.Applied,
        SwitchedOff = snapshot.SwitchedOff,
        FileName = fileName,
    };

    // ------------------------------------------------------------------ housekeeping

    /// <summary>Keeps the newest ten and forgets the rest.</summary>
    //
    // Renames rather than deletes: the architecture test permits File.Delete in one file only, and
    // that file is the one that makes its own temporary copies. Pruned snapshots get a .old
    // extension, which keeps them out of the listing while leaving them to hand if someone goes
    // looking in the folder. They cost a few kilobytes each.
    private static void Prune()
    {
        try
        {
            var all = All();

            for (var i = Keep; i < all.Count; i++)
            {
                var from = Path.Combine(Storage.Dir, Folder, all[i].FileName);
                var to = from + ".old";

                if (!File.Exists(from)) continue;

                Storage.Retire(from, to);
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Debug(ex, "TDMD: could not prune the old layout snapshots.");
        }
    }

    /// <summary>The pointer file's one field.</summary>
    private sealed class Latest
    {
        public string FileName { get; init; } = "";
    }
}
