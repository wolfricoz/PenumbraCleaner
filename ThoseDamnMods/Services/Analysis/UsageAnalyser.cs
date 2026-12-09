using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Analysis;

/// <summary>Whether a mod is in service, and if not, which kind of not.</summary>
//
// Pure, and the most consequential pure code in the plugin: everything the clean-up feature offers
// to do rests on these two verdicts. So it errs one way on purpose. Wherever the evidence is
// incomplete - the collection files would not read, a collection appears over IPC that is not on
// disk - the answer is Used. A mod wrongly called used costs the user nothing; a mod wrongly called
// unused is how someone loses work they wanted.
public static class UsageAnalyser
{
    /// <summary>What one mod's state adds up to, and the sentence to show on its row.</summary>
    public readonly record struct UsageVerdict(UnusedTier Tier, string Reason);

    /// <summary>
    /// The collection it is safe to run the one mutating check in, or why there is none.
    /// </summary>
    //
    // Two requirements and a preference. It must be unassigned and uninherited, because whichever
    // way the flag turns out to go one mod in it changes for a moment, and that must not be a mod
    // the game is loading. It must have something switched on, because the experiment is to switch
    // something off. Given a choice, the one with the least in it wins: on the library this was
    // written against that picks a collection holding a single mod over one holding 490.
    public static CollectionFileFacts? SafeToExperimentIn(
        CollectionLayout layout, out string why)
    {
        var reach = Reach(layout);

        CollectionFileFacts? best = null;
        var idle = 0;

        foreach (var pair in layout.Collections)
        {
            if (!reach.TryGetValue(pair.Key, out var use) || use != CollectionUse.Unassigned)
                continue;

            if (pair.Value.EnabledMods.Count == 0)
            {
                idle++;
                continue;
            }

            if (best is null || pair.Value.EnabledMods.Count < best.EnabledMods.Count)
                best = pair.Value;
        }

        if (best is not null)
        {
            why = $"nothing is assigned to it and it has {best.EnabledMods.Count} mod(s) "
                + "switched on, fewer than any other spare collection.";

            return best;
        }

        why = idle > 0
            ? $"{idle} collection(s) have nothing assigned to them, but none has a mod switched "
            + "on, so there is nothing to switch off. Enable any one mod in one of them and this "
            + "settles itself."
            : "every collection you have is assigned to something or inherited from. This check "
            + "needs one that the game never loads. Make an empty collection, switch one mod on "
            + "in it, and leave it unassigned.";

        return null;
    }

    // ------------------------------------------------------------------ reach

    /// <summary>
    /// Which collections the game actually loads, and how each one earns that.
    ///
    /// Assignment comes first, then whatever those assigned collections inherit from, however deep.
    /// Inheritance is real usage: a base collection that three character collections inherit from
    /// is in daily service even though no slot names it directly.
    /// </summary>
    public static Dictionary<Guid, CollectionUse> Reach(CollectionLayout layout)
    {
        var reach = new Dictionary<Guid, CollectionUse>();

        foreach (var id in layout.Collections.Keys)
            reach[id] = CollectionUse.Unassigned;

        foreach (var id in layout.DirectlyAssigned)
        {
            if (id == Guid.Empty) continue;

            reach[id] = CollectionUse.Assigned;
        }

        // Breadth-first from the assigned collections. The visited set is not an optimisation:
        // Penumbra stops you making an inheritance loop in its own window, but a hand-edited file
        // can hold one, and walking it without a guard would not return.
        var queue = new Queue<Guid>(layout.DirectlyAssigned);
        var seen = new HashSet<Guid>(layout.DirectlyAssigned);

        while (queue.Count > 0)
        {
            var id = queue.Dequeue();

            if (!layout.Collections.TryGetValue(id, out var facts)) continue;

            foreach (var parent in facts.Inherits)
            {
                if (parent == Guid.Empty) continue;
                if (!seen.Add(parent)) continue;

                if (reach.GetValueOrDefault(parent, CollectionUse.Unassigned)
                    != CollectionUse.Assigned)
                    reach[parent] = CollectionUse.InheritedByAssigned;

                queue.Enqueue(parent);
            }
        }

        // The collection open in Penumbra's window is not assigned to anybody, so the game does not
        // load it. It still gets its own marking, because "you are editing this right now" is a
        // very different thing to tell someone than "nothing uses this".
        if (layout.Selected != Guid.Empty
            && reach.GetValueOrDefault(layout.Selected, CollectionUse.Unassigned)
               == CollectionUse.Unassigned)
            reach[layout.Selected] = CollectionUse.SelectedInPenumbra;

        return reach;
    }

    // ------------------------------------------------------------------ verdict

    /// <summary>
    /// Judges one mod from its per-collection states.
    ///
    /// Enabled is the only field consulted, and that is deliberate. The settings tuple Penumbra
    /// returns has unnamed elements; the first two are unmistakable from their types, but the two
    /// trailing bools we read as "inherited" and "temporary" are inferred from position alone.
    ///
    /// Excluding a setting on either of those would stake a mod's fate on that inference. Read the
    /// wrong way round, an inherited setting would look temporary, get discarded, and the mod would
    /// be reported as switched off everywhere — which is how someone cleans away a mod that three
    /// character collections were inheriting. So both bools are display only.
    ///
    /// Nothing is lost by it. Whether inheritance counts as usage is already decided upstream,
    /// where it is reliable: the engine passes Penumbra its own ignoreInheritance flag, so an
    /// inherited setting either arrives or does not. Filtering again here on a field we are not
    /// certain of could only ever disagree with Penumbra's own answer.
    /// </summary>
    public static UsageVerdict Judge(
        IReadOnlyList<ModCollectionState> states,
        IReadOnlyDictionary<Guid, CollectionUse> reach,
        bool reachKnown)
    {
        var enabledIn = new List<ModCollectionState>();

        foreach (var state in states)
            if (state.Enabled) enabledIn.Add(state);

        if (enabledIn.Count == 0)
            return new UsageVerdict(UnusedTier.DisabledEverywhere, DescribeDisabled(states));

        if (!reachKnown)
            return new UsageVerdict(UnusedTier.Used, DescribeEnabled(enabledIn));

        var live = 0;
        var selectedOnly = false;

        foreach (var state in enabledIn)
        {
            // A collection Penumbra reports that is not in the files on disk has only just been
            // made, or was saved after we read. Unknown means unjudged, and unjudged means used.
            var use = reach.TryGetValue(state.CollectionId, out var found)
                ? found
                : CollectionUse.Assigned;

            switch (use)
            {
                case CollectionUse.Assigned:
                case CollectionUse.InheritedByAssigned:
                    live++;
                    break;

                case CollectionUse.SelectedInPenumbra:
                    selectedOnly = true;
                    break;
            }
        }

        if (live > 0) return new UsageVerdict(UnusedTier.Used, DescribeEnabled(enabledIn));

        if (selectedOnly)
            return new UsageVerdict(UnusedTier.OnlyInUnassigned,
                "only on in the collection you have open in Penumbra, which is not assigned to anyone: "
                + Names(enabledIn));

        return new UsageVerdict(UnusedTier.OnlyInUnassigned,
            enabledIn.Count == 1
                ? $"only on in \"{enabledIn[0].CollectionName}\", which is not assigned to anyone"
                : $"only on in {enabledIn.Count} collections, none of them assigned to anyone: "
                  + Names(enabledIn));
    }

    private static string DescribeDisabled(IReadOnlyList<ModCollectionState> states)
    {
        var configured = 0;

        foreach (var state in states)
            if (state.Enabled || state.Priority != 0) configured++;

        return states.Count == 0
            ? "no collection has settings for it at all"
            : configured > 0
                ? $"has settings in {states.Count} collection(s) but is switched off in every one"
                : $"switched off in all {states.Count} collection(s) that know about it";
    }

    private static string DescribeEnabled(IReadOnlyList<ModCollectionState> enabledIn) =>
        enabledIn.Count == 1
            ? $"on in \"{enabledIn[0].CollectionName}\""
            : $"on in {enabledIn.Count} collections: " + Names(enabledIn);

    private static string Names(IReadOnlyList<ModCollectionState> states)
    {
        var names = new List<string>(states.Count);

        foreach (var state in states)
        {
            if (names.Count >= 4)
            {
                names.Add($"and {states.Count - 4} more");
                break;
            }

            names.Add("\"" + state.CollectionName + "\"");
        }

        return string.Join(", ", names);
    }

    // ------------------------------------------------------------------ totals

    /// <summary>Counts and reclaimable bytes per tier, for the header and the report.</summary>
    public static Models.UsageTotals Tally(IReadOnlyList<ModRecord> mods)
    {
        var totals = new Models.UsageTotals();

        foreach (var mod in mods)
        {
            switch (mod.Usage)
            {
                case UnusedTier.DisabledEverywhere:
                    totals.DisabledEverywhere++;
                    totals.DisabledBytes += mod.Disk.SizeOnDisk;
                    break;

                case UnusedTier.OnlyInUnassigned:
                    totals.OnlyInUnassigned++;
                    totals.UnassignedBytes += mod.Disk.SizeOnDisk;
                    break;

                default:
                    totals.Used++;
                    break;
            }
        }

        return totals;
    }
}
