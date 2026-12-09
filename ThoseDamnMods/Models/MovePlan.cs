using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>What is going to happen to one mod's place in Penumbra's tree.</summary>
public enum MoveKind
{
    /// <summary>It is already where the scheme wants it.</summary>
    NoOp,

    Move,

    /// <summary>Left alone, for a reason the row carries.</summary>
    Skip,
}

/// <summary>Why a mod was left where it is.</summary>
public enum MoveSkipReason
{
    None,

    /// <summary>Filed into a folder by hand, and re-filing those is switched off.</summary>
    AlreadyOrganised,

    /// <summary>On the protected list, so no scheme touches it however it scores.</summary>
    Protected,

    /// <summary>The scheme cannot produce a path for it — the Added scheme with no dates, say.</summary>
    SchemeUnavailable,

    /// <summary>The path the scheme produced was refused by the guards.</summary>
    Unsafe,

    /// <summary>Restoring, and the snapshot has no entry for this mod.</summary>
    NotInSnapshot,

    /// <summary>Restoring, and the mod has been moved since, by someone or something else.</summary>
    MovedSinceSnapshot,

    /// <summary>In a folder another plugin owns, so no scheme takes it out of there.</summary>
    ProtectedFolder,

    /// <summary>Outside the one folder this plan was asked to organise.</summary>
    OutOfScope,
}

/// <summary>One row of a move plan: where a mod is, where it is going, and why.</summary>
//
// A class rather than a record struct because the preview's checkbox writes to Selected. Everything
// else is decided when the plan is built and never changes.
public sealed class MoveRow
{
    public string Directory { get; init; } = "";

    /// <summary>The name Penumbra holds, which is what SetModPath wants alongside the folder.</summary>
    public string ModName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string From { get; init; } = "";

    public string To { get; init; } = "";

    public MoveKind Kind { get; init; }

    public MoveSkipReason Skip { get; init; }

    /// <summary>A sentence for the Note column: the skip reason, a collision suffix, a kept leaf.</summary>
    public string Note { get; init; } = "";

    /// <summary>Ticked rows are the ones Apply sends: a move, or a clean-up's switches alone.</summary>
    public bool Selected { get; set; }

    public bool IsMove => Kind == MoveKind.Move;
}

/// <summary>A whole previewed plan: every mod, and what would happen to each.</summary>
//
// Built in one pass and handed to the UI whole. The preview is the point of the feature: eight
// hundred mods about to be re-filed is not something anybody should confirm from a count alone.
public sealed class MovePlan
{
    /// <summary>Every mod considered, movers and non-movers alike.</summary>
    public List<MoveRow> Rows { get; init; } = [];

    /// <summary>What produced this plan, for the snapshot header and the UI.</summary>
    public string Label { get; init; } = "";

    public SortScheme? Scheme { get; init; }

    /// <summary>True when this plan puts mods back where a snapshot found them.</summary>
    public bool IsRestore { get; init; }

    public DateTimeOffset BuiltAt { get; init; } = DateTimeOffset.UtcNow;

    public int MoveCount { get; init; }
    public int SkipCount { get; init; }
    public int NoOpCount { get; init; }

    /// <summary>Set when the scheme could not run at all, with the reason in it.</summary>
    public string Unavailable { get; init; } = "";

    public bool CanApply => Unavailable.Length == 0 && MoveCount > 0;

    /// <summary>How many rows the user has ticked.</summary>
    public int SelectedCount
    {
        get
        {
            var n = 0;

            foreach (var row in Rows)
                if (row.Selected) n++;

            return n;
        }
    }

    /// <summary>Counts of each skip reason, so the preview can group them.</summary>
    public List<KeyValuePair<MoveSkipReason, int>> SkipsByReason()
    {
        var counts = new Dictionary<MoveSkipReason, int>();

        foreach (var row in Rows)
        {
            if (row.Kind != MoveKind.Skip) continue;

            counts[row.Skip] = counts.GetValueOrDefault(row.Skip) + 1;
        }

        var ordered = new List<KeyValuePair<MoveSkipReason, int>>(counts);

        ordered.Sort((a, b) => b.Value != a.Value
            ? b.Value.CompareTo(a.Value)
            : ((int)a.Key).CompareTo((int)b.Key));

        return ordered;
    }

    public static MovePlan Blocked(string why) => new() { Unavailable = why };
}

/// <summary>Where one mod sat before a plan was applied.</summary>
public sealed class PathSnapshotEntry
{
    public string Directory { get; init; } = "";
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public bool FullDefault { get; init; } = true;
    public bool NameDefault { get; init; } = true;
}

/// <summary>The whole library's layout at one moment, so one click can put it back.</summary>
//
// Every mod is recorded, not just the ones about to move. A snapshot of only the movers could not
// undo a plan whose collision handling shuffled something it was not asked to touch, and it could
// not answer "what did this look like before I started" either.
public sealed class PathSnapshot
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public long TakenAtUnixMs { get; init; }

    /// <summary>What was about to be applied when this was taken.</summary>
    public string Scheme { get; init; } = "";

    public string ModRoot { get; init; } = "";

    public int ApiBreaking { get; init; }
    public int ApiFeatures { get; init; }

    public List<PathSnapshotEntry> Entries { get; init; } = [];

    /// <summary>
    /// What this plugin actually set, mod folder to path, filled in once an apply finished.
    ///
    /// Not the same as the plan: a collision suffix changes where a mod ended up. Restoring
    /// compares a mod's current path against this rather than against the plan, which is how it
    /// tells "nothing has happened since" from "somebody has moved this themselves".
    /// </summary>
    public Dictionary<string, string> Applied { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// By mod folder: the collections it was switched on in before a clean-up switched it off.
    ///
    /// A path snapshot alone could not undo a clean-up. It would put every mod back in the tree and
    /// leave them all switched off, which looks like a restore right up to the point the user
    /// wonders why nothing loads. Written before anything is switched, like the paths.
    /// </summary>
    public Dictionary<string, List<string>> SwitchedOff { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    public DateTimeOffset TakenAt => TakenAtUnixMs > 0
        ? DateTimeOffset.FromUnixTimeMilliseconds(TakenAtUnixMs)
        : DateTimeOffset.MinValue;

    /// <summary>The file name this was or will be stored under, without a directory.</summary>
    public string FileName { get; init; } = "";
}
