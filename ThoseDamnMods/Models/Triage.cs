using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>One reason a mod is or is not worth clearing out, as a sentence.</summary>
//
// Carried as text rather than as flags because the whole value of this list is that every row
// explains itself. A ranked list of eight hundred mods with no reasoning attached is just an
// ordering somebody has to take on trust, and the thing being decided is deletion.
public readonly record struct TriageReason(string Text, int Weight);

/// <summary>One mod's place in the clear-out queue, with the reasoning that put it there.</summary>
public sealed class TriageEntry
{
    public string Directory { get; init; } = "";
    public string Name { get; init; } = "";
    public string Author { get; init; } = "";

    public long Bytes { get; init; }

    public AgeBucket Age { get; init; }

    public Recoverability Recoverability { get; init; }

    /// <summary>Where it sits in Penumbra's tree, so a row can be found again.</summary>
    public string SortPath { get; init; } = "";

    /// <summary>
    /// How sure the queue is that this one is not wanted, from nought to a hundred.
    ///
    /// Not a probability and not presented as one. It is the sum of the weights of the reasons
    /// below, capped, and its only job is to put the obvious cases at the top.
    /// </summary>
    public int Confidence { get; init; }

    public List<TriageReason> Reasons { get; init; } = [];

    /// <summary>What makes this one worth doing before the next: confidence against size.</summary>
    //
    // Deliberately multiplicative. A gigabyte that might still be wanted and ten megabytes that
    // certainly are not should both rank below a gigabyte nobody has touched in two years, and
    // sorting on either number alone gets that wrong in one direction or the other.
    public double Worth => Confidence / 100.0 * Bytes;

    /// <summary>The one line the row leads with.</summary>
    public string Headline => Reasons.Count > 0 ? Reasons[0].Text : "nothing in particular";
}

/// <summary>The clear-out queue: what to deal with first, and why.</summary>
public sealed class TriageQueue
{
    public List<TriageEntry> Entries { get; init; } = [];

    /// <summary>Mods left out entirely, and the reason, so the list can be trusted.</summary>
    //
    // Counted rather than listed. "Why isn't X here" is a fair question and the answer is almost
    // always one of these three, so the totals answer it without another eight hundred rows.
    public int SkippedInService { get; init; }

    public int SkippedProtected { get; init; }

    public int SkippedGuardedFolder { get; init; }

    public long TotalBytes
    {
        get
        {
            long total = 0;

            foreach (var entry in Entries) total += entry.Bytes;

            return total;
        }
    }

    /// <summary>Bytes in the entries at or above a confidence, which is what the UI sums.</summary>
    public long BytesAtLeast(int confidence)
    {
        long total = 0;

        foreach (var entry in Entries)
            if (entry.Confidence >= confidence) total += entry.Bytes;

        return total;
    }

    public int CountAtLeast(int confidence)
    {
        var n = 0;

        foreach (var entry in Entries)
            if (entry.Confidence >= confidence) n++;

        return n;
    }
}
