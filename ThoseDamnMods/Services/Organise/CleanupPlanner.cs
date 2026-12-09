using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Organise;

/// <summary>Plans the non-destructive clean-up: switch off everywhere, then file away. Pure.</summary>
//
// Deliberately built on top of a MovePlan rather than beside it. Filing a mod under _Unused/ is a
// path change and nothing else, so the preview, the guards, the collision handling and the layout
// snapshot are all the ones the sorting already uses - and the user reads the same diff they have
// read before. What this adds is a list of switches to throw first.
//
// The prefix is kept in front of whatever structure was already there, so a mod at
// "Authors/Someone/Thing" lands at "_Unused/Authors/Someone/Thing". Putting it back is then a
// prefix strip, which is a thing that can be computed rather than remembered.
public static class CleanupPlanner
{
    /// <summary>What the clean-up is allowed to do, and what it is not.</summary>
    public sealed class Options
    {
        public string UnusedPrefix { get; init; } = "_Unused";

        public HashSet<string> Protected { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Folders another plugin keeps track of. Mods in them are never filed away.
        /// </summary>
        //
        // The same rule the sort schemes follow, for the same reason, and it matters more here:
        // filing a Heliosphere download under _Unused/ would both move it out from under the
        // plugin that manages it and switch it off on the way.
        //
        // Deliberately not consulted by Unfile. If something ever did end up filed away, taking it
        // back out must not be the one operation that refuses to touch it.
        public HashSet<string> ProtectedFolders { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>False until the probe has settled SetModPath's argument order.</summary>
        public bool ArgumentOrderConfirmed { get; init; }

        /// <summary>What Penumbra's TrySetMod flag turned out to control. Unknown blocks switching.</summary>
        public TrySetModMeaning Meaning { get; init; } = TrySetModMeaning.Unknown;
    }

    /// <summary>One collection a mod has to be switched off in.</summary>
    public readonly record struct CollectionSwitch(Guid CollectionId, string CollectionName);

    /// <summary>The moves, and the switches to throw before each of them.</summary>
    public sealed class Plan
    {
        public MovePlan Moves { get; init; } = new();

        /// <summary>By mod folder: the collections it is switched on in, and so must be switched off in.</summary>
        public Dictionary<string, List<CollectionSwitch>> Disables { get; init; } =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Why nothing can be applied, when that is the case.</summary>
        public string Unavailable { get; init; } = "";

        public int DisableCount
        {
            get
            {
                var n = 0;

                foreach (var row in Moves.Rows)
                {
                    if (!row.Selected) continue;
                    if (Disables.TryGetValue(row.Directory, out var list)) n += list.Count;
                }

                return n;
            }
        }

        public bool CanApply => Unavailable.Length == 0 && Moves.SelectedCount > 0;

        public static Plan Blocked(string why) =>
            new() { Unavailable = why, Moves = MovePlan.Blocked(why) };
    }

    // ------------------------------------------------------------------ filing away

    /// <summary>
    /// Builds the plan for the mods the user ticked.
    /// </summary>
    //
    // A mod still switched on somewhere needs switching off first, and switching off needs
    // TrySetMod, whose flag may not be understood yet. Rather than file a mod away while leaving it
    // enabled - which would hide it in the tree and still load it in game, the worst of both - the
    // whole plan refuses when any chosen mod would need a switch thrown.
    public static Plan File(
        IReadOnlyList<ModRecord> mods,
        IReadOnlySet<string> chosen,
        Options options)
    {
        var prefix = PathRules.Sanitise(options.UnusedPrefix);

        if (prefix.Length == 0 || prefix == PathRules.Unknown)
            return Plan.Blocked("there is no usable name configured for the unused folder.");

        var disables = new Dictionary<string, List<CollectionSwitch>>(StringComparer.OrdinalIgnoreCase);
        var drafts = new List<Draft>();
        var needsSwitching = 0;

        foreach (var mod in mods)
        {
            if (!chosen.Contains(mod.Directory)) continue;

            var draft = new Draft
            {
                Directory = mod.Directory,
                ModName = mod.Ipc.DisplayName.Length > 0 ? mod.Ipc.DisplayName : mod.Name,
                DisplayName = mod.Name,
                From = mod.Ipc.SortPath,
            };

            if (options.Protected.Contains(mod.Directory))
            {
                drafts.Add(draft.Skipping(MoveSkipReason.Protected,
                    "on the protected list, so the clean-up leaves it alone"));
                continue;
            }

            if (Guards.InAnyFolder(mod.Ipc.SortPath, options.ProtectedFolders))
            {
                drafts.Add(draft.Skipping(MoveSkipReason.ProtectedFolder,
                    "in a folder another plugin keeps track of, so it is left where it is"));
                continue;
            }

            var switches = SwitchesFor(mod);

            if (switches.Count > 0)
            {
                disables[mod.Directory] = switches;
                needsSwitching++;
            }

            if (Guards.UnderPrefix(mod.Ipc.SortPath, prefix))
            {
                if (switches.Count == 0)
                {
                    drafts.Add(draft.Skipping(MoveSkipReason.AlreadyOrganised,
                        $"already switched off and already filed under \"{prefix}/\""));
                    continue;
                }

                // Already in the right folder but still switched on somewhere. Filing it again
                // would nest it under a second copy of the prefix - "_Unused/_Unused/Thing" - so
                // the row carries the switches alone and the mod stays exactly where it is.
                draft.SwitchOnly = true;

                draft.Note = $"already filed away; switch off in {Describe(switches)} and leave "
                           + "it where it is";

                drafts.Add(draft);
                continue;
            }

            draft.To = Target(prefix, mod);

            draft.Note = switches.Count == 0
                ? "switched off everywhere already, so this only files it away"
                : $"switch off in {Describe(switches)}, then file it away";

            drafts.Add(draft);
        }

        if (drafts.Count == 0)
            return Plan.Blocked("nothing is ticked, so there is nothing to clean up.");

        // Refused as a whole rather than per row. A half-done clean-up - filed away but still
        // loading in game - is a worse state than the one it started in, and harder to notice.
        if (needsSwitching > 0 && options.Meaning != TrySetModMeaning.Enabled)
            return Plan.Blocked(options.Meaning == TrySetModMeaning.Unknown
                ? $"{needsSwitching} of these are still switched on somewhere, and what Penumbra's "
                + "TrySetMod flag controls has not been established yet. Run "
                + "\"/tdmods trysetmod <an unassigned collection>\", or untick those mods."
                : $"{needsSwitching} of these are still switched on somewhere, and Penumbra's "
                + "TrySetMod flag turned out to control inheritance rather than whether a mod is "
                + "on, so this plugin cannot switch them off. Untick those mods.");

        var plan = Assemble(
            drafts, $"file {drafts.Count} mod(s) under \"{prefix}/\"", options, Occupied(mods));

        return new Plan { Moves = plan, Disables = disables };
    }

    /// <summary>
    /// Builds the plan that takes mods back out of the unused folder.
    /// </summary>
    //
    // A prefix strip, computed rather than remembered, which is exactly why the prefix goes in
    // front of the existing structure instead of replacing it. Switching anything back on is not
    // done here: what a mod's settings were in each collection is recorded by the clean-up, and
    // putting those back is a separate, explicit step.
    public static Plan Unfile(
        IReadOnlyList<ModRecord> mods,
        IReadOnlySet<string> chosen,
        Options options)
    {
        var prefix = PathRules.Sanitise(options.UnusedPrefix);
        var drafts = new List<Draft>();

        foreach (var mod in mods)
        {
            if (chosen.Count > 0 && !chosen.Contains(mod.Directory)) continue;
            if (!Guards.UnderPrefix(mod.Ipc.SortPath, prefix)) continue;

            var cut = mod.Ipc.SortPath.IndexOf('/');

            drafts.Add(new Draft
            {
                Directory = mod.Directory,
                ModName = mod.Ipc.DisplayName.Length > 0 ? mod.Ipc.DisplayName : mod.Name,
                DisplayName = mod.Name,
                From = mod.Ipc.SortPath,
                To = cut < 0 ? "" : mod.Ipc.SortPath[(cut + 1)..],
                Note = $"back out of \"{prefix}/\", to where it was before",
            });
        }

        if (drafts.Count == 0)
            return Plan.Blocked($"nothing is filed under \"{prefix}/\".");

        return new Plan
        {
            Moves = Assemble(
                drafts,
                $"take {drafts.Count} mod(s) back out of \"{prefix}/\"",
                options,
                Occupied(mods)),
        };
    }

    // ------------------------------------------------------------------ deleting

    /// <summary>
    /// Builds a delete ticket for each chosen mod that has earned one.
    /// </summary>
    //
    // Every condition is read off the scan rather than asserted by the caller, and the gateway
    // checks them all again before it sends anything. Building a ticket here is not permission to
    // delete; it is the evidence that the two steps before deleting actually happened.
    public static List<DeleteTicket> Tickets(
        IReadOnlyList<ModRecord> mods,
        IReadOnlySet<string> chosen,
        Options options,
        long snapshotUnixMs)
    {
        var prefix = PathRules.Sanitise(options.UnusedPrefix);
        var tickets = new List<DeleteTicket>();

        foreach (var mod in mods)
        {
            if (!chosen.Contains(mod.Directory)) continue;
            if (options.Protected.Contains(mod.Directory)) continue;

            // Unreachable in practice, since a mod in a protected folder is never filed away and
            // so never gets past the next check. Here anyway: this is the list that ends in a
            // deletion, and it should not depend on another function's correctness for that.
            if (Guards.InAnyFolder(mod.Ipc.SortPath, options.ProtectedFolders)) continue;

            // Step one and step two, both of them, both read from the scan.
            if (mod.Usage != UnusedTier.DisabledEverywhere) continue;
            if (!Guards.UnderPrefix(mod.Ipc.SortPath, prefix)) continue;

            tickets.Add(new DeleteTicket
            {
                Directory = mod.Directory,
                ModName = mod.Ipc.DisplayName.Length > 0 ? mod.Ipc.DisplayName : mod.Name,
                CurrentPath = mod.Ipc.SortPath,
                Usage = mod.Usage,
                UnusedPrefix = prefix,
                SnapshotUnixMs = snapshotUnixMs,
            });
        }

        tickets.Sort((a, b) => string.CompareOrdinal(a.Directory, b.Directory));

        return tickets;
    }

    /// <summary>
    /// Which chosen mods cannot be deleted, and why, for the UI to say before the button is found.
    /// </summary>
    //
    // Deletion is the one step with no undo, so the reasons something is not eligible are worth
    // showing up front rather than discovering as a refusal after a Ctrl-click.
    public static List<string> WhyNotDeletable(
        IReadOnlyList<ModRecord> mods,
        IReadOnlySet<string> chosen,
        Options options)
    {
        var prefix = PathRules.Sanitise(options.UnusedPrefix);
        var reasons = new List<string>();

        foreach (var mod in mods)
        {
            if (!chosen.Contains(mod.Directory)) continue;

            if (options.Protected.Contains(mod.Directory))
            {
                reasons.Add($"{mod.Name}: on the protected list");
                continue;
            }

            if (Guards.InAnyFolder(mod.Ipc.SortPath, options.ProtectedFolders))
            {
                reasons.Add($"{mod.Name}: in a folder another plugin keeps track of");
                continue;
            }

            if (mod.Usage != UnusedTier.DisabledEverywhere)
            {
                reasons.Add(mod.Usage == UnusedTier.OnlyInUnassigned
                    ? $"{mod.Name}: still switched on, even if nothing is assigned to that collection"
                    : $"{mod.Name}: still in service");

                continue;
            }

            if (!Guards.UnderPrefix(mod.Ipc.SortPath, prefix))
                reasons.Add($"{mod.Name}: not filed under \"{prefix}/\" yet");
        }

        reasons.Sort(StringComparer.OrdinalIgnoreCase);

        return reasons;
    }

    // ------------------------------------------------------------------ shared

    /// <summary>Every place in the tree that is currently taken, by any mod in the library.</summary>
    private static HashSet<string> Occupied(IReadOnlyList<ModRecord> mods)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // The root is not a place: Penumbra expresses it as an empty path, and any number of mods
        // can sit there at once.
        foreach (var mod in mods)
            if (mod.Ipc.SortPath.Length > 0)
                taken.Add(mod.Ipc.SortPath);

        return taken;
    }

    /// <summary>Where a mod goes, keeping whatever structure it already had under the prefix.</summary>
    private static string Target(string prefix, ModRecord mod)
    {
        var segments = new List<string> { prefix };

        if (mod.Ipc.SortPath.Length > 0)
        {
            foreach (var segment in mod.Ipc.SortPath.Split('/', StringSplitOptions.TrimEntries))
                if (segment.Length > 0)
                    segments.Add(PathRules.Sanitise(segment));
        }
        else
        {
            segments.Add(PathRules.Sanitise(SortSchemes.Leaf(mod)));
        }

        return PathRules.Join(segments);
    }

    private static List<CollectionSwitch> SwitchesFor(ModRecord mod)
    {
        var switches = new List<CollectionSwitch>();

        foreach (var state in mod.Ipc.Collections)
        {
            if (!state.Enabled) continue;
            if (state.CollectionId == Guid.Empty) continue;

            switches.Add(new CollectionSwitch(state.CollectionId, state.CollectionName));
        }

        switches.Sort((a, b) => string.Compare(
            a.CollectionName, b.CollectionName, StringComparison.OrdinalIgnoreCase));

        return switches;
    }

    private static string Describe(List<CollectionSwitch> switches)
    {
        if (switches.Count == 1) return $"\"{switches[0].CollectionName}\"";

        var names = new List<string>(switches.Count);

        foreach (var one in switches) names.Add($"\"{one.CollectionName}\"");

        return string.Join(", ", names);
    }

    /// <summary>
    /// Turns the drafts into a MovePlan, through the same guards the sorting uses.
    /// </summary>
    //
    // Collisions are real here: two mods at the root with the same leaf both want
    // "_Unused/<leaf>". Rather than reimplement the suffixing, the rows go out as a plan and the
    // same rehearsal marks anything the guards would refuse.
    private static MovePlan Assemble(
        List<Draft> drafts, string label, Options options, HashSet<string> occupied)
    {
        var rows = new List<MoveRow>(drafts.Count);
        var taken = occupied;
        var moves = 0;
        var skips = 0;
        var noops = 0;

        drafts.Sort((a, b) => string.CompareOrdinal(a.Directory, b.Directory));

        // Every mod in the library holds its current place, not just the ones in this plan: a mod
        // nobody ticked is still sitting where it is, and a clean-up must not file something on top
        // of it. A mod that is moving gives its old place up.
        foreach (var draft in drafts)
            if (draft.Skip == MoveSkipReason.None && draft.To.Length > 0)
                taken.Remove(draft.From);

        foreach (var draft in drafts)
        {
            if (draft.Skip != MoveSkipReason.None || draft.To.Length == 0) continue;

            var candidate = draft.To;
            var suffix = 1;

            while (!taken.Add(candidate))
            {
                suffix++;
                candidate = Suffixed(draft.To, suffix);
            }

            if (!string.Equals(candidate, draft.To, StringComparison.Ordinal))
            {
                draft.To = candidate;
                draft.Note += $"; another mod wanted the same place, so this one is \" ({suffix})\"";
            }

            var verdict = Guards.SetPath(
                draft.Directory, draft.To, draft.From, options.ArgumentOrderConfirmed);

            if (!verdict.Ok && options.ArgumentOrderConfirmed)
                draft.Skipping(MoveSkipReason.Unsafe, verdict.Refusal);
        }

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
                Selected = kind == MoveKind.Move || draft.SwitchOnly,
            });
        }

        return new MovePlan
        {
            Rows = rows,
            Label = label,
            MoveCount = moves,
            SkipCount = skips,
            NoOpCount = noops,
        };
    }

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

    /// <summary>A row while it is still being decided.</summary>
    private sealed class Draft
    {
        public string Directory = "";
        public string ModName = "";
        public string DisplayName = "";
        public string From = "";
        public string To = "";
        public MoveSkipReason Skip = MoveSkipReason.None;
        public string Note = "";

        /// <summary>Nothing to move: it is already filed away and only needs switching off.</summary>
        public bool SwitchOnly;

        public Draft Skipping(MoveSkipReason reason, string note)
        {
            Skip = reason;
            Note = note;
            To = "";
            return this;
        }
    }
}
