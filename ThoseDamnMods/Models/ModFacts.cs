using System;
using System.Collections.Generic;
using System.Linq;

namespace ThoseDamnMods.Models;

/// <summary>Something that went wrong reading one mod, kept rather than thrown.</summary>
//
// A library of several hundred mods will always contain a few with hand-edited or truncated JSON.
// One of those must not take down a scan, so every reader collects problems and carries on, and the
// Problems tab is where they surface.
public readonly record struct ReadProblem(string ModDirectory, string File, string Message);

/// <summary>What meta.json says about a mod.</summary>
public sealed class MetaFacts
{
    public int FileVersion { get; init; }
    public string Name { get; init; } = "";
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";
    public string Version { get; init; } = "";
    public string Website { get; init; } = "";

    /// <summary>The preview image, mod-relative. No option refers to it, by design.</summary>
    //
    // Read for one reason: without it the orphan sweep would call every mod's preview picture a
    // spare file, because nothing in any container points at it.
    public string Image { get; init; } = "";

    public List<string> ModTags { get; init; } = [];

    /// <summary>When Penumbra last wrote the mod's own files, from meta.json's LastWrite.</summary>
    public DateTimeOffset? LastWrite { get; init; }
}

/// <summary>Everything one mod's own files tell us, plus whatever would not read.</summary>
public sealed class ModDiskFacts
{
    /// <summary>The mod's folder name, which is how Penumbra identifies it everywhere.</summary>
    public string Directory { get; init; } = "";

    public MetaFacts Meta { get; init; } = new();

    /// <summary>Default data first, then one per option of every group.</summary>
    public List<ModContainer> Containers { get; init; } = [];

    public List<ModGroupFacts> Groups { get; init; } = [];

    public List<ReadProblem> Problems { get; init; } = [];

    public Completeness Completeness { get; init; } = Completeness.Complete;

    /// <summary>Total bytes of the files the mod actually has on disk.</summary>
    public long SizeOnDisk { get; init; }

    public int FileCount { get; init; }

    /// <summary>
    /// Every distinct game path the mod touches, across all containers, lowercased and sorted.
    ///
    /// This is the identity key duplicate detection groups on, so it is built once here rather than
    /// recomputed. File swaps are included by their key, because a mod that only swaps paths still
    /// changes those paths.
    /// </summary>
    public List<string> GamePaths { get; init; } = [];

    /// <summary>
    /// Every file the mod really has, by its mod-relative path, with its size in bytes.
    /// </summary>
    //
    // Collected while the sizes are being added up anyway, because the second tier of duplicate
    // detection is a vector of these and a FileInfo per file is the whole cost of that tier. Doing
    // it here keeps the tier itself pure: it needs no disk, only this.
    public Dictionary<string, long> FileSizes { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What this mod looked like on disk, for deciding whether a cached digest still holds.</summary>
    public CacheStamp Stamp { get; init; }
}

/// <summary>How one mod is set in one collection.</summary>
public readonly record struct ModCollectionState(
    Guid CollectionId,
    string CollectionName,
    bool Enabled,
    int Priority,
    bool Inherited,
    bool Temporary);

/// <summary>What Penumbra itself tells us about a mod. None of it is on disk.</summary>
public sealed class ModIpcFacts
{
    public string Directory { get; init; } = "";

    /// <summary>The display name Penumbra holds, which can differ from meta.json's Name.</summary>
    public string DisplayName { get; init; } = "";

    /// <summary>Where the mod sits in Penumbra's sort tree.</summary>
    public string SortPath { get; init; } = "";

    /// <summary>True while the mod has never been filed into a folder by hand.</summary>
    public bool FullDefault { get; init; } = true;

    /// <summary>True while the mod's leaf name has never been changed by hand.</summary>
    public bool NameDefault { get; init; } = true;

    public List<ModCollectionState> Collections { get; init; } = [];

    /// <summary>The changed-item icons Penumbra reports, which drive categorisation.</summary>
    public List<ChangedItemIcon> Icons { get; init; } = [];

    public int ChangedItemCount { get; init; }
}

/// <summary>Penumbra's local data for one mod, out of its LiteDB file.</summary>
public sealed class LocalModData
{
    public string Id { get; init; } = "";

    /// <summary>Unix milliseconds. Zero or negative means Penumbra never recorded one.</summary>
    public long ImportDateMs { get; init; }

    public long LastConfigEditMs { get; init; }
    public bool Favorite { get; init; }
    public string Note { get; init; } = "";
    public List<string> LocalTags { get; init; } = [];

    public bool IgnorePages { get; init; }

    /// <summary>The folder Penumbra's own database records, which is not its sort path.</summary>
    public string Folder { get; init; } = "";

    public DateTimeOffset? ImportDate => AsDate(ImportDateMs);

    public DateTimeOffset? LastConfigEdit => AsDate(LastConfigEditMs);

    /// <summary>
    /// A unix millisecond count as a date, or null when it is not one.
    ///
    /// The range check is not decoration. FromUnixTimeMilliseconds throws outside its range, and
    /// this runs from a property the table reads while drawing, where a throw is a crash rather
    /// than a caught error. The upper bound is the year 3000, which no import date will reach.
    /// </summary>
    private static DateTimeOffset? AsDate(long ms) =>
        ms is > 0 and < 32_503_680_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
}

/// <summary>One mod, with everything we know about it joined up.</summary>
public sealed class ModRecord
{
    public string Directory { get; init; } = "";
    public ModIpcFacts Ipc { get; init; } = new();
    public ModDiskFacts Disk { get; init; } = new();
    public LocalModData? Local { get; init; }
    public ModCategory Category { get; init; }
    public string Subcategory { get; init; } = "";

    public AgeBucket Age { get; init; }

    public UnusedTier Usage { get; init; }

    /// <summary>Where the mod came from, and how hard it would be to get back.</summary>
    public Provenance Provenance { get; init; }

    /// <summary>
    /// Penumbra's own star, which this plugin reads as "never offer this for cleanup".
    ///
    /// The user already told Penumbra these matter. A librarian that then put one on a deletion
    /// list would be ignoring the only explicit instruction in the whole library.
    /// </summary>
    public bool Favourite => Local?.Favorite ?? false;

    /// <summary>The note set on the mod in Penumbra, which is often why it was kept.</summary>
    public string Note => Local?.Note ?? "";

    /// <summary>The tags set in Penumbra: its local tags first, then meta.json's own.</summary>
    //
    // Kept in that order because local tags are the user's and mod tags are the author's, and when
    // both exist it is the user's that say how this library is organised.
    public IReadOnlyList<string> Tags
    {
        get
        {
            var local = Local?.LocalTags;
            var own = Disk.Meta.ModTags;

            if ((local is null || local.Count == 0) && own.Count == 0) return [];

            var all = new List<string>((local?.Count ?? 0) + own.Count);

            if (local is not null) all.AddRange(local);

            foreach (var tag in own)
                if (!all.Contains(tag, StringComparer.OrdinalIgnoreCase))
                    all.Add(tag);

            return all;
        }
    }

    /// <summary>The sentence the Unused tab shows for this mod, written when it was judged.</summary>
    //
    // Carried on the record rather than recomputed for drawing. The reasoning needs the collection
    // reach map and the inheritance toggle, and a table redrawing sixty times a second is the wrong
    // place to be working any of that out again.
    public string UsageReason { get; init; } = "";

    /// <summary>meta.json's Name, falling back to Penumbra's display name, then the folder.</summary>
    public string Name =>
        !string.IsNullOrWhiteSpace(Disk.Meta.Name) ? Disk.Meta.Name
        : !string.IsNullOrWhiteSpace(Ipc.DisplayName) ? Ipc.DisplayName
        : Directory;

    public string Author => Disk.Meta.Author;

    /// <summary>
    /// The import date if Penumbra recorded one, otherwise meta.json's LastWrite.
    ///
    /// The fallback is weaker and deliberately second: LastWrite moves whenever a mod is edited,
    /// so it answers "when did this last change" rather than "when did I get this".
    ///
    /// Set when the record is built rather than computed from Local, so that a database whose
    /// dates are unusable can still supply the favourite, the note and the tags. Those are a
    /// user's own markings and have nothing to do with whether a timestamp parsed.
    /// </summary>
    public DateTimeOffset? Added { get; init; }

    /// <summary>The same reading, available before the record exists, so Age can be set on it.</summary>
    public static DateTimeOffset? AddedFrom(LocalModData? local, MetaFacts meta) =>
        local?.ImportDate ?? meta.LastWrite;

    /// <summary>True when the date came from Penumbra's own records rather than a file timestamp.</summary>
    public bool AddedIsImportDate { get; init; }

    public int EnabledInCount
    {
        get
        {
            var n = 0;
            foreach (var c in Ipc.Collections)
                if (c.Enabled) n++;
            return n;
        }
    }
}
