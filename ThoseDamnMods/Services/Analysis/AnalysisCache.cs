using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Analysis;

/// <summary>Remembers each mod's content digests, so an unchanged mod is never hashed twice.</summary>
//
// This is what turns a rescan of 144 GB from minutes into seconds, and so turns scanning from
// something you brace for into something you do casually. A mod whose stamp matches is not opened
// at all: no bytes read, no digest computed.
//
// What is cached is only what is expensive and only what is derived from bytes on disk. Nothing from
// Penumbra is ever cached - enabled states and sort paths change without a file being touched, and
// a cached answer about either would be wrong the moment the user clicked something in Penumbra's
// own window.
public sealed class AnalysisCache
{
    /// <summary>
    /// Bumped whenever what a digest means changes.
    /// </summary>
    //
    // Raise this on any change to the parsers, to how an entry is tagged, or to either hashing
    // tier. A digest written under the old definition and read under the new one is worse than no
    // cache at all: it would compare two mods on numbers that were never comparable.
    public const int CacheVersion = 1;

    private const string FileName = "analysis-cache.json";

    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);

    private bool dirty;

    public int Count
    {
        get
        {
            lock (gate) return entries.Count;
        }
    }

    /// <summary>How many lookups this session were answered from the cache.</summary>
    public int Hits { get; private set; }

    public int Misses { get; private set; }

    // ------------------------------------------------------------------ using it

    /// <summary>
    /// The digests held for this mod, if what is on disk still matches what was hashed.
    /// </summary>
    //
    // An empty stamp is never a hit. A mod whose meta.json could not be stat'd has a stamp of
    // zeroes, and treating that as "matches the stored zeroes" would serve a digest for a mod
    // nobody has looked at.
    public (ulong Quick, ulong Full)? Lookup(string directory, CacheStamp stamp)
    {
        if (stamp.IsEmpty) return null;

        lock (gate)
        {
            if (entries.TryGetValue(directory, out var entry) && entry.Stamp == stamp)
            {
                Hits++;
                return (entry.Quick, entry.Full);
            }
        }

        Misses++;

        return null;
    }

    public void Record(string directory, CacheStamp stamp, ulong quick, ulong full)
    {
        if (stamp.IsEmpty) return;

        lock (gate)
        {
            entries[directory] = new Entry { Stamp = stamp, Quick = quick, Full = full };
            dirty = true;
        }
    }

    /// <summary>Forgets mods that are no longer in the library, so the file does not grow forever.</summary>
    public void Prune(IReadOnlyList<ModRecord> mods)
    {
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in mods) live.Add(mod.Directory);

        lock (gate)
        {
            var gone = new List<string>();

            foreach (var key in entries.Keys)
                if (!live.Contains(key)) gone.Add(key);

            foreach (var key in gone)
            {
                entries.Remove(key);
                dirty = true;
            }
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            entries.Clear();
            dirty = true;
        }

        Hits = 0;
        Misses = 0;

        Save();
    }

    // ------------------------------------------------------------------ persistence

    public static AnalysisCache Load()
    {
        var cache = new AnalysisCache();
        var path = Storage.PathFor(FileName);
        var stored = Storage.LoadJson<Stored>(path);

        if (stored is null)
        {
            Svc.Log.Debug("TDMD: no analysis cache yet; the first scan will hash what it needs.");
            return cache;
        }

        if (stored.Version != CacheVersion)
        {
            Svc.Log.Information($"TDMD: the analysis cache is version {stored.Version} and this "
                              + $"build wants {CacheVersion}, so it is being discarded. One slow "
                              + "scan, then back to normal.");
            return cache;
        }

        foreach (var entry in stored.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Directory)) continue;

            cache.entries[entry.Directory] = new Entry
            {
                Stamp = new CacheStamp(
                    entry.MetaTicks, entry.MetaLength, entry.FileCount,
                    entry.TotalBytes, entry.NewestFileTicks),
                Quick = entry.Quick,
                Full = entry.Full,
            };
        }

        Svc.Log.Debug($"TDMD: analysis cache loaded with {cache.entries.Count} entr(ies).");

        return cache;
    }

    public void Save()
    {
        List<StoredEntry> list;

        lock (gate)
        {
            if (!dirty) return;

            dirty = false;
            list = new List<StoredEntry>(entries.Count);

            foreach (var pair in entries)
                list.Add(new StoredEntry
                {
                    Directory = pair.Key,
                    MetaTicks = pair.Value.Stamp.MetaTicks,
                    MetaLength = pair.Value.Stamp.MetaLength,
                    FileCount = pair.Value.Stamp.FileCount,
                    TotalBytes = pair.Value.Stamp.TotalBytes,
                    NewestFileTicks = pair.Value.Stamp.NewestFileTicks,
                    Quick = pair.Value.Quick,
                    Full = pair.Value.Full,
                });
        }

        // Ordered so the file does not churn between saves that changed nothing in it.
        list.Sort((a, b) => string.CompareOrdinal(a.Directory, b.Directory));

        Storage.WriteJsonAtomic(
            Storage.PathFor(FileName), new Stored { Version = CacheVersion, Entries = list });
    }

    private sealed class Entry
    {
        public CacheStamp Stamp { get; init; }
        public ulong Quick { get; init; }
        public ulong Full { get; init; }
    }

    /// <summary>The file's shape. Flat on purpose: it is read once and written once.</summary>
    private sealed class Stored
    {
        public int Version { get; init; }

        // Storage writes with System.Text.Json, which replaces a collection rather than appending
        // to the initialiser, so this needs none of the Newtonsoft guarding the config file does.
        public List<StoredEntry> Entries { get; init; } = [];
    }

    private sealed class StoredEntry
    {
        public string Directory { get; init; } = "";
        public long MetaTicks { get; init; }
        public long MetaLength { get; init; }
        public int FileCount { get; init; }
        public long TotalBytes { get; init; }
        public long NewestFileTicks { get; init; }
        public ulong Quick { get; init; }
        public ulong Full { get; init; }
    }
}
