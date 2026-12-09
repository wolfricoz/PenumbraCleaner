using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>One mod as an earlier scan saw it, kept only so a later scan can diff it.</summary>
//
// Deliberately not a whole ModRecord. A scan holds game paths, file-size vectors and digests for
// every mod, which is tens of megabytes and none of it is worth keeping to answer "what changed".
// What is kept is the handful of fields whose movement is actually interesting, which makes a
// ledger about a hundred and thirty kilobytes for this library.
public sealed class ScanRecord
{
    public string Directory { get; init; } = "";
    public string Name { get; init; } = "";
    public string Author { get; init; } = "";
    public string Version { get; init; } = "";
    public string SortPath { get; init; } = "";
    public long Bytes { get; init; }
    public int Files { get; init; }

    /// <summary>Unix milliseconds, so a ledger does not depend on a date format round-tripping.</summary>
    public long AddedMs { get; init; }

    public bool Favourite { get; init; }

    /// <summary>Collection names this mod was switched on in, sorted, for a readable diff.</summary>
    //
    // Names rather than ids on purpose. A diff is read by a person, and "switched on in Alice"
    // means something where a GUID does not. The cost is that renaming a collection reads as the
    // mod moving between two collections, which is both rare and not actually wrong.
    public List<string> EnabledIn { get; init; } = [];
}

/// <summary>A whole scan trimmed down to what a later comparison needs.</summary>
public sealed class ScanLedger
{
    /// <summary>Bumped when the fields change, so an old ledger is skipped rather than misread.</summary>
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public DateTimeOffset TakenAt { get; init; }

    public string ModRoot { get; init; } = "";

    public int CollectionCount { get; init; }

    public List<ScanRecord> Mods { get; init; } = [];

    /// <summary>The file this was read from, filled in by the loader rather than stored.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string FileName { get; set; } = "";

    public long TotalBytes
    {
        get
        {
            long total = 0;
            foreach (var mod in Mods) total += mod.Bytes;
            return total;
        }
    }
}

/// <summary>What sort of change one row of a library diff is reporting.</summary>
//
// Ordered by how much the user is likely to care, because that is the order the rows are shown in
// and a diff of a library that auto-updates is mostly version bumps. A mod that vanished is worth
// seeing before forty mods that went from 1.0.2 to 1.0.3.
public enum LibraryChange
{
    Removed,
    Added,
    Renamed,
    VersionChanged,
    SwitchedOff,
    SwitchedOn,
    Refiled,
    Resized,
    Starred,
    Unstarred,
}

/// <summary>One thing that happened to one mod between two scans.</summary>
public readonly record struct ChangeRow(
    LibraryChange Kind,
    string Directory,
    string Name,
    string Detail,
    long Bytes);

/// <summary>Everything that changed between two scans of the library.</summary>
public sealed class ScanDiff
{
    public DateTimeOffset From { get; init; }
    public DateTimeOffset To { get; init; }

    public List<ChangeRow> Rows { get; init; } = [];

    /// <summary>Set when the two scans cannot be meaningfully compared, with the reason.</summary>
    //
    // A ledger written against a different mod root is the case that matters: every mod in it would
    // read as removed and every mod now would read as added, which is a diff of 1,700 rows saying
    // nothing. Refusing is the honest answer.
    public string Unavailable { get; init; } = "";

    public bool Usable => Unavailable.Length == 0;

    /// <summary>How many mods were in each scan, so "nothing changed" can be told from "no data".</summary>
    public int FromCount { get; init; }

    public int ToCount { get; init; }

    /// <summary>Net change in bytes on disk, which is the number people actually want.</summary>
    public long BytesDelta { get; init; }

    public int Count(LibraryChange kind)
    {
        var n = 0;

        foreach (var row in Rows)
            if (row.Kind == kind) n++;

        return n;
    }

    public static ScanDiff Refuse(string why) => new() { Unavailable = why };
}
