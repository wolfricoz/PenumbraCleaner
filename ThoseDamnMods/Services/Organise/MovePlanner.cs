using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Organise;

/// <summary>Turns a scheme and a library into the exact list of moves it would make. Pure.</summary>
//
// Nothing here sends anything. The plan is the deliverable: it is what the preview draws and what
// the user reads before agreeing, and an apply loop afterwards does no thinking of its own.
//
// Two things make it more than a map over SortSchemes. Penumbra tells us whether each mod has ever
// been filed or renamed by hand, and that governs whether we touch it at all; and several mods can
// want the same path, which has to be resolved the same way every time or a re-plan would produce
// a different answer than the preview the user just read.
public static class MovePlanner
{
    /// <summary>What the user has chosen about how a plan is built.</summary>
    public sealed class Options
    {
        public SortSchemes.Context Scheme { get; init; } = new();

        /// <summary>
        /// Move mods the user filed into folders themselves.
        ///
        /// Off by default, and the default is the point: Penumbra records whether a mod has ever
        /// been moved by hand, and someone who organised three hundred mods did not mean for a
        /// sort to undo it.
        /// </summary>
        public bool RefileManuallyOrganised { get; init; }

        /// <summary>Mod folders no scheme touches, whatever it computes for them.</summary>
        public HashSet<string> Protected { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>False until the probe has settled SetModPath's argument order.</summary>
        public bool ArgumentOrderConfirmed { get; init; }

        /// <summary>
        /// Folders in Penumbra's tree that no scheme may take a mod out of.
        /// </summary>
        //
        // "Heliosphere" is here by default because that folder is not the user's filing: the
        // Heliosphere plugin puts its own downloads there and keeps track of them by where they
        // are. Re-filing them by author would be this plugin tidying up another plugin's desk.
        //
        // Matched by whole segments, so a folder of the user's called "Heliosphere stuff" is still
        // theirs to sort.
        public HashSet<string> ProtectedFolders { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// When set, only mods currently inside this folder are moved. Empty means the library.
        /// </summary>
        //
        // What makes a scheme usable on a library somebody has already half-organised: sorting the
        // two hundred mods in "unsorted" by author without touching the six hundred that are
        // already where their owner wants them.
        public string OnlyFolder { get; init; } = "";
    }

    // ------------------------------------------------------------------ building a plan

    /// <summary>The folder a mod sits in, which is its path without its own leaf.</summary>
    private static string Holding(string path)
    {
        var cut = path.LastIndexOf('/');

        return cut < 0 ? "" : path[..cut];
    }

    /// <summary>Builds the plan for one scheme over a whole library.</summary>
    public static MovePlan Build(
        IReadOnlyList<ModRecord> mods,
        SortScheme scheme,
        Options options)
    {
        var availability = SortSchemes.Availability(scheme, options.Scheme);

        if (!availability.Available) return MovePlan.Blocked(availability.Why);

        var rows = new List<Draft>(mods.Count);

        foreach (var mod in mods)
            rows.Add(Decide(mod, scheme, options));

        Deconflict(rows, options);

        return Finish(rows, SortSchemes.Label(scheme), scheme, false);
    }

    /// <summary>
    /// One mod's verdict, before collisions are resolved.
    /// </summary>
    //
    // The policy table, in the order it is checked. FullDefault is Penumbra's "never been filed by
    // hand"; NameDefault is "the leaf has never been renamed".
    //
    //   FullDefault  NameDefault  meaning                        default        re-filing on
    //   true         true         never touched                  move           move
    //   true         false        at the root, renamed by hand    move, keep leaf move, keep leaf
    //   false        true         filed by hand, name untouched   skip           move
    //   false        false        filed and renamed by hand       skip           move, keep leaf
    //
    // The leaf is never rewritten in either mode, because SortSchemes.Leaf reads it off the mod's
    // current path rather than its name. A user who renamed a mod meant it.
    private static Draft Decide(ModRecord mod, SortScheme scheme, Options options)
    {
        var draft = new Draft
        {
            Directory = mod.Directory,
            ModName = mod.Ipc.DisplayName.Length > 0 ? mod.Ipc.DisplayName : mod.Name,
            DisplayName = mod.Name,
            From = mod.Ipc.SortPath,
        };

        // Checked before anything else about the mod, because these two are about where it already
        // is rather than about what the scheme would make of it.
        if (Guards.InAnyFolder(mod.Ipc.SortPath, options.ProtectedFolders))
            return draft.Skipping(MoveSkipReason.ProtectedFolder,
                $"in \"{Holding(mod.Ipc.SortPath)}\", which another plugin keeps track of, "
                + "so nothing here moves it");

        if (!Guards.InFolder(mod.Ipc.SortPath, options.OnlyFolder))
            return draft.Skipping(MoveSkipReason.OutOfScope,
                $"not in \"{options.OnlyFolder}\"");

        if (options.Protected.Contains(mod.Directory))
            return draft.Skipping(MoveSkipReason.Protected,
                "on the protected list, so no scheme touches it");

        if (!mod.Ipc.FullDefault && !options.RefileManuallyOrganised)
            return draft.Skipping(MoveSkipReason.AlreadyOrganised,
                $"you filed this one yourself, under \"{mod.Ipc.SortPath}\"");

        var target = SortSchemes.For(scheme, mod, options.Scheme);

        if (!target.Available) return draft.Skipping(MoveSkipReason.SchemeUnavailable, target.Why);

        draft.To = target.Path;

        if (!mod.Ipc.NameDefault)
            draft.Note = $"keeping the name you gave it, \"{SortSchemes.Leaf(mod)}\"";

        return draft;
    }

    // ------------------------------------------------------------------ collisions

    /// <summary>
    /// Gives every mod wanting the same path its own, in an order that does not change between runs.
    /// </summary>
    //
    // Two mods by the same author with the same name is ordinary in a real library - an outfit and
    // its recolour, or two imports of the same thing. Penumbra would take the second one's path and
    // leave the two indistinguishable in the tree, so the plan separates them first.
    //
    // Ordered by mod folder name, which never changes, rather than by the order the scan happened
    // to return. Otherwise re-planning would hand out the suffixes differently and the preview the
    // user just read would not be the plan that ran.
    private static void Deconflict(List<Draft> rows, Options options)
    {
        var byTarget = new Dictionary<string, List<Draft>>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            if (row.Skip != MoveSkipReason.None) continue;
            if (row.To.Length == 0) continue;

            if (!byTarget.TryGetValue(row.To, out var list))
            {
                list = [];
                byTarget[row.To] = list;
            }

            list.Add(row);
        }

        // Every path anything is heading for, so a suffix cannot land on top of another mod's
        // target. Includes the paths of mods that are staying put, for the same reason.
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
            if (row.Skip != MoveSkipReason.None && row.From.Length > 0)
                taken.Add(row.From);

        foreach (var pair in byTarget)
        {
            var group = pair.Value;

            if (group.Count == 1 && !taken.Contains(pair.Key))
            {
                taken.Add(pair.Key);
                continue;
            }

            group.Sort((a, b) => string.CompareOrdinal(a.Directory, b.Directory));

            foreach (var row in group)
            {
                var candidate = row.To;
                var suffix = 1;

                while (!taken.Add(candidate))
                {
                    suffix++;
                    candidate = Suffixed(row.To, suffix);
                }

                if (!string.Equals(candidate, row.To, StringComparison.Ordinal))
                {
                    row.To = candidate;
                    row.Note = Join(row.Note,
                        $"another mod wanted the same place, so this one is \" ({suffix})\"");
                }
            }
        }

        // Last, because a path that survives all of the above still has to be one Penumbra will
        // take. A refusal here means something built a path without the path rules, which is a bug
        // worth seeing in the preview rather than at apply time.
        foreach (var row in rows)
        {
            if (row.Skip != MoveSkipReason.None) continue;
            if (row.To.Length == 0) continue;
            if (string.Equals(row.To, row.From, StringComparison.Ordinal)) continue;

            var verdict = Guards.SetPath(
                row.Directory, row.To, row.From, options.ArgumentOrderConfirmed);

            // The unconfirmed argument order is not this row's fault, and the preview is still
            // worth reading, so that one refusal is reported by the tab rather than per row.
            if (verdict.Ok || !options.ArgumentOrderConfirmed) continue;

            row.Skipping(MoveSkipReason.Unsafe, verdict.Refusal);
        }
    }

    /// <summary>Adds a " (2)" to the leaf, keeping the folders and the caps intact.</summary>
    private static string Suffixed(string path, int suffix)
    {
        var cut = path.LastIndexOf('/');
        var parent = cut < 0 ? "" : path[..cut];
        var leaf = cut < 0 ? path : path[(cut + 1)..];

        var segments = new List<string>();

        if (parent.Length > 0) segments.AddRange(parent.Split('/'));

        segments.Add(PathRules.Sanitise($"{leaf} ({suffix})"));

        return PathRules.Join(segments);
    }

    // ------------------------------------------------------------------ restoring

    /// <summary>
    /// Builds the plan that puts the library back the way a snapshot found it.
    /// </summary>
    //
    // The rule that makes this undo rather than clobbering: a mod whose current path is not the one
    // we last set is left alone. If somebody moved a mod in Penumbra's own window after a sort, or
    // another plugin did, restoring would otherwise throw that away silently - and the whole reason
    // to keep a snapshot is to be able to go back without having to trust that nothing else moved.
    //
    // Options.OnlyFolder is deliberately not applied. A scope says which mods a sort considers, and
    // a sort moves mods out of the folder it was pointed at, so scoping the way back would strand
    // whatever the last sort moved - undo that only half-undoes is worse than none.
    public static MovePlan Restore(
        IReadOnlyList<ModRecord> mods,
        PathSnapshot snapshot,
        IReadOnlyDictionary<string, string> appliedPaths,
        Options options)
    {
        var entries = new Dictionary<string, PathSnapshotEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in snapshot.Entries) entries[entry.Directory] = entry;

        var rows = new List<Draft>(mods.Count);

        foreach (var mod in mods)
        {
            var draft = new Draft
            {
                Directory = mod.Directory,
                ModName = mod.Ipc.DisplayName.Length > 0 ? mod.Ipc.DisplayName : mod.Name,
                DisplayName = mod.Name,
                From = mod.Ipc.SortPath,
            };

            if (!entries.TryGetValue(mod.Directory, out var entry))
            {
                rows.Add(draft.Skipping(MoveSkipReason.NotInSnapshot,
                    "this mod was not in the library when that snapshot was taken"));
                continue;
            }

            // A mod sitting in another plugin's folder that we have no record of putting there got
            // there on its own, and dragging it out is exactly the damage the guard exists to stop.
            // Where appliedPaths does name it, this plugin filed it there and may undo that.
            if (Guards.InAnyFolder(mod.Ipc.SortPath, options.ProtectedFolders)
                && !appliedPaths.ContainsKey(mod.Directory))
            {
                rows.Add(draft.Skipping(MoveSkipReason.ProtectedFolder,
                    $"this is in \"{Holding(mod.Ipc.SortPath)}\" now, which another plugin keeps "
                    + "track of, and we are not the ones who put it there"));
                continue;
            }

            // appliedPaths holds what we actually set, which is not always what the plan said: a
            // collision suffix changes it. Where we have no record, the snapshot entry is the best
            // we can do and the mod is restored on its path alone.
            if (appliedPaths.TryGetValue(mod.Directory, out var weSet)
                && !string.Equals(weSet, mod.Ipc.SortPath, StringComparison.Ordinal))
            {
                rows.Add(draft.Skipping(MoveSkipReason.MovedSinceSnapshot,
                    $"this has been moved since — we left it at \"{weSet}\" "
                    + $"and it is now at \"{mod.Ipc.SortPath}\""));
                continue;
            }

            draft.To = entry.Path;
            rows.Add(draft);
        }

        Deconflict(rows, options);

        return Finish(rows,
            $"back to {snapshot.TakenAt.ToLocalTime():yyyy-MM-dd HH:mm}"
            + (snapshot.Scheme.Length > 0 ? $", before \"{snapshot.Scheme}\"" : ""),
            null,
            true);
    }

    // ------------------------------------------------------------------ assembling

    private static MovePlan Finish(List<Draft> drafts, string label, SortScheme? scheme, bool restore)
    {
        var rows = new List<MoveRow>(drafts.Count);
        var moves = 0;
        var skips = 0;
        var noops = 0;

        foreach (var draft in drafts)
        {
            MoveKind kind;

            if (draft.Skip != MoveSkipReason.None)
            {
                kind = MoveKind.Skip;
                skips++;
            }
            else if (draft.To.Length == 0
                     || string.Equals(draft.To, draft.From, StringComparison.Ordinal))
            {
                kind = MoveKind.NoOp;
                noops++;
            }
            else
            {
                kind = MoveKind.Move;
                moves++;
            }

            rows.Add(new MoveRow
            {
                Directory = draft.Directory,
                ModName = draft.ModName,
                DisplayName = draft.DisplayName,
                From = draft.From,
                To = kind == MoveKind.Move ? draft.To : draft.From,
                Kind = kind,
                Skip = draft.Skip,
                Note = draft.Note,

                // Movers start ticked. The preview exists for the user to untick, not to make them
                // tick eight hundred boxes before anything can happen.
                Selected = kind == MoveKind.Move,
            });
        }

        // Largest change first would be arbitrary; alphabetical by where the mod is going keeps
        // related rows together, which is how someone reads a diff of a folder tree.
        rows.Sort(Compare);

        return new MovePlan
        {
            Rows = rows,
            Label = label,
            Scheme = scheme,
            IsRestore = restore,
            MoveCount = moves,
            SkipCount = skips,
            NoOpCount = noops,
        };
    }

    private static int Compare(MoveRow a, MoveRow b)
    {
        // Movers first, then no-ops, then skips: the rows that are going to do something are the
        // ones worth reading, and they should not be buried among eight hundred that are not.
        var byKind = Rank(a.Kind).CompareTo(Rank(b.Kind));

        if (byKind != 0) return byKind;

        var byTarget = string.Compare(a.To, b.To, StringComparison.OrdinalIgnoreCase);

        return byTarget != 0 ? byTarget : string.CompareOrdinal(a.Directory, b.Directory);
    }

    private static int Rank(MoveKind kind) => kind switch
    {
        MoveKind.Move => 0,
        MoveKind.NoOp => 1,
        _ => 2,
    };

    private static string Join(string first, string second) =>
        first.Length == 0 ? second : second.Length == 0 ? first : first + "; " + second;

    /// <summary>A row while it is still being decided. MoveRow itself is immutable.</summary>
    private sealed class Draft
    {
        public string Directory = "";
        public string ModName = "";
        public string DisplayName = "";
        public string From = "";
        public string To = "";
        public MoveSkipReason Skip = MoveSkipReason.None;
        public string Note = "";

        public Draft Skipping(MoveSkipReason reason, string note)
        {
            Skip = reason;
            Note = note;
            To = "";
            return this;
        }
    }
}
