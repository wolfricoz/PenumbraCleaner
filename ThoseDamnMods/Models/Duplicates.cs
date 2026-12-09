using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>Which of the three ways a mod can be a copy of another.</summary>
public enum DuplicateKind
{
    /// <summary>The same files, byte for byte, across every option of every group.</summary>
    Identical,

    /// <summary>Same mod by name and author, and an older version than another in the group.</summary>
    SupersededVersion,

    /// <summary>Switched off everywhere, and everything it touches is covered by something switched on.</summary>
    RedundantByCoverage,
}

/// <summary>How sure we are that two mods hold the same bytes, said plainly.</summary>
//
// A path subset does not prove content matches, and saying "duplicate" where we only know
// "overlapping" is how somebody deletes the wrong mod. So the confidence travels with the group and
// a row we are not sure about is never pre-selected.
public enum ContentConfidence
{
    /// <summary>Nothing was hashed, because no tier needed it.</summary>
    NotHashed,

    SameContent,

    DifferentContent,
}

/// <summary>What one mod looked like on disk, for deciding whether a cached digest still holds.</summary>
//
// Five numbers, all of them already read. Any change to a mod's meta.json, its file count, its total
// size, or the newest write time among its files moves the stamp and the mod is read again. A
// stamp that matches means nothing has changed that could change an answer.
public readonly record struct CacheStamp(
    long MetaTicks,
    long MetaLength,
    int FileCount,
    long TotalBytes,
    long NewestFileTicks)
{
    /// <summary>True when nothing was read, so nothing may be trusted against it.</summary>
    public bool IsEmpty => MetaTicks == 0 && MetaLength == 0 && FileCount == 0 && TotalBytes == 0;
}

/// <summary>One mod inside a duplicate group, and what makes it worth keeping or not.</summary>
public sealed class DuplicateMember
{
    public string Directory { get; init; } = "";
    public string Name { get; init; } = "";
    public string Author { get; init; } = "";
    public string Version { get; init; } = "";

    public long SizeOnDisk { get; init; }
    public int FileCount { get; init; }

    /// <summary>How many collections have it switched on. The strongest reason to keep one.</summary>
    public int EnabledInCount { get; init; }

    public DateTimeOffset? Added { get; init; }

    public UnusedTier Usage { get; init; }

    /// <summary>The one this plugin suggests keeping. Editable: it is a suggestion, not a verdict.</summary>
    public bool Keeper { get; set; }

    /// <summary>Ticked members are the ones an action would touch. Never the keeper.</summary>
    public bool Selected { get; set; }

    /// <summary>Why this one is or is not the keeper, in a sentence.</summary>
    public string Note { get; init; } = "";
}

/// <summary>A set of mods that are copies of each other, with the one to keep marked.</summary>
public sealed class DuplicateGroup
{
    public DuplicateKind Kind { get; init; }

    /// <summary>What they have in common, for the card's heading.</summary>
    public string Key { get; init; } = "";

    public List<DuplicateMember> Members { get; init; } = [];

    public ContentConfidence Confidence { get; init; } = ContentConfidence.NotHashed;

    /// <summary>The sentence under the heading: what was compared and what it does and does not prove.</summary>
    public string Why { get; init; } = "";

    /// <summary>Bytes the non-keepers hold between them.</summary>
    public long ReclaimableBytes
    {
        get
        {
            long total = 0;

            foreach (var member in Members)
                if (!member.Keeper) total += member.SizeOnDisk;

            return total;
        }
    }

    public int SelectedCount
    {
        get
        {
            var n = 0;

            foreach (var member in Members)
                if (member.Selected) n++;

            return n;
        }
    }

    /// <summary>True when something in the group is switched on somewhere, so care is needed.</summary>
    public bool TouchesSomethingInUse
    {
        get
        {
            foreach (var member in Members)
                if (!member.Keeper && member.EnabledInCount > 0) return true;

            return false;
        }
    }
}

/// <summary>Everything the three detectors found, plus what it cost to find out.</summary>
public sealed class DuplicateReport
{
    public List<DuplicateGroup> Identical { get; init; } = [];
    public List<DuplicateGroup> Superseded { get; init; } = [];
    public List<DuplicateGroup> Redundant { get; init; } = [];

    /// <summary>How many mods were excluded because we could not read all of their files.</summary>
    public int Incomplete { get; init; }

    public int FilesHashed { get; init; }
    public long BytesHashed { get; init; }

    /// <summary>How many mods were read out of the cache rather than hashed again.</summary>
    public int FromCache { get; init; }

    public int GroupCount => Identical.Count + Superseded.Count + Redundant.Count;

    public long ReclaimableBytes
    {
        get
        {
            long total = 0;

            foreach (var group in Identical) total += group.ReclaimableBytes;
            foreach (var group in Superseded) total += group.ReclaimableBytes;
            foreach (var group in Redundant) total += group.ReclaimableBytes;

            return total;
        }
    }

    /// <summary>Every group, in the order the tabs show them.</summary>
    public List<DuplicateGroup> All()
    {
        var all = new List<DuplicateGroup>(GroupCount);

        all.AddRange(Identical);
        all.AddRange(Superseded);
        all.AddRange(Redundant);

        return all;
    }
}
