using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>A collection a mod used to be switched on in, by id and by name.</summary>
//
// Both, because they answer different questions and either can go stale. The id is what a restore
// sends to Penumbra; the name is the only part a person can recognise, and a collection that has
// since been deleted or renamed leaves the id resolving to nothing. Keeping the name as it was
// means the restore can still say "this was on in Alice" about a collection that no longer exists,
// rather than showing a bare GUID.
public readonly record struct PriorCollection(Guid Id, string Name)
{
    /// <summary>What to show a person: the name if there is one, else the id.</summary>
    public string Label => Name.Length > 0 ? Name : Id.ToString();
}

/// <summary>One mod inside a backup zip, as its manifest describes it.</summary>
public sealed class BackedUpMod
{
    /// <summary>The folder name the mod had, which is how Penumbra identifies it.</summary>
    public string Directory { get; init; } = "";

    public string Name { get; init; } = "";
    public string Author { get; init; } = "";
    public string Version { get; init; } = "";

    /// <summary>Where it was filed in Penumbra's tree when the backup was taken.</summary>
    public string SortPath { get; init; } = "";

    /// <summary>The entry name of its .pmp inside the zip.</summary>
    public string Pmp { get; init; } = "";

    public long Bytes { get; init; }

    /// <summary>
    /// False for a mod the backup could not actually account for.
    ///
    /// The archiver writes a row for every mod it was asked to pack, including the ones that
    /// failed, so that the manifest is a record of the whole attempt rather than only its
    /// successes. Those rows must never be offered for restoring: there is nothing behind them.
    /// </summary>
    public bool BackedUp { get; init; }

    /// <summary>
    /// The collections this mod was switched on in before anything was done to it.
    ///
    /// Recorded so a restore can be a real undo. Without it, putting a mod back reinstalls the
    /// files and leaves it switched off everywhere, which looks like success right up to the
    /// point somebody wonders why nothing loads. Empty for a mod filed away before this was
    /// recorded, or one that genuinely was not on anywhere.
    /// </summary>
    public List<PriorCollection> EnabledIn { get; init; } = [];

    /// <summary>True when the zip really contains the entry this row names.</summary>
    //
    // Filled in by the reader from the archive's own entry list, not from the manifest. The
    // manifest says what should be there; this says what is.
    public bool Present { get; set; }
}

/// <summary>One backup zip on disk, and the mods it holds.</summary>
public sealed class BackupFacts
{
    public string Path { get; init; } = "";

    public string FileName { get; init; } = "";

    public DateTimeOffset? TakenAt { get; init; }

    /// <summary>Penumbra's mod root as it was when the backup was taken.</summary>
    public string ModRoot { get; init; } = "";

    public long Bytes { get; init; }

    public List<BackedUpMod> Mods { get; init; } = [];

    /// <summary>Why this zip could not be read, when that is the case.</summary>
    public string Problem { get; init; } = "";

    public bool Usable => Problem.Length == 0 && Mods.Count > 0;

    /// <summary>
    /// True when the zip has .pmp files but no manifest this plugin wrote.
    ///
    /// Worth distinguishing. A zip of .pmp files made by hand, or by an older version of this
    /// plugin, is still perfectly restorable - every .pmp in it is a mod Penumbra can import. All
    /// that is missing is the folder names and authors, so the rows are listed by file name.
    /// </summary>
    public bool WithoutManifest { get; init; }

    public int RestorableCount
    {
        get
        {
            var n = 0;

            foreach (var mod in Mods)
                if (mod.BackedUp && mod.Present) n++;

            return n;
        }
    }

    public static BackupFacts Failed(string path, string problem) => new()
    {
        Path = path,
        FileName = System.IO.Path.GetFileName(path),
        Problem = problem,
    };
}

/// <summary>What came of handing one .pmp back to Penumbra.</summary>
public readonly record struct RestoreOutcome(
    string Directory,
    string Name,
    bool Ok,
    string Why);
