using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Organise;

namespace ThoseDamnMods.Tests;

/// <summary>The clean-up: switching off, filing away, taking back out, and the delete tickets.</summary>
//
// Two things are being checked here, and they are not the same thing. One is that the plan says
// what the preview claims it says - where each mod goes, which switches get thrown, what is left
// alone. The other is that the refusals are refusals: the clean-up will not switch a mod off while
// what Penumbra's flag controls is still a guess, and will not hand out a delete ticket for a mod
// that has not been through both earlier steps. The second kind is why this file exists.
public static class CleanupTests
{
    private static readonly Guid Alice = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Zed = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Beta = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private const long Now = 1_765_000_000_000;

    public static void Run()
    {
        ThePrefixGoesInFrontOfWhatWasThere();
        SwitchingOffIsRefusedUntilTheFlagIsUnderstood();
        TheSwitchesAreReadOffTheScan();
        AModAlreadyFiledAwayIsNotFiledTwice();
        TheClampsOnWhatCanBePlannedAtAll();
        FoldersAnotherPluginOwnsAreNotCleanedUp();
        TakingBackOutIsAPrefixStrip();
        TicketsAreOnlyForModsThatWentThroughBothSteps();
    }

    // ------------------------------------------------------------------ filing away

    private static void ThePrefixGoesInFrontOfWhatWasThere()
    {
        Harness.Case("filing away keeps the structure a mod already had, under the prefix");

        var filed = Off("a", path: "Authors/Someone/Thing");
        var root = Off("b", path: "");

        var plan = CleanupPlanner.File([filed, root], Chosen("a", "b"), Options());

        // The whole reason the prefix goes in front rather than replacing the path: putting a mod
        // back afterwards is then a strip, which can be computed instead of remembered.
        Harness.Equal("an organised mod keeps its folders beneath the prefix",
            "_Unused/Authors/Someone/Thing", Row(plan, "a").To);

        Harness.Equal("and a mod at the root gets the prefix and its own name",
            "_Unused/A Mod", Row(plan, "b").To);

        Harness.Equal("both are moves", MoveKind.Move, Row(plan, "a").Kind);
        Harness.Equal("and ticked to begin with", true, Row(plan, "a").Selected);

        Harness.Check("the note says this is only a filing, nothing else",
            Row(plan, "a").Note.Contains("only files it away", StringComparison.Ordinal));

        Harness.Check("no switches are needed for a mod already switched off",
            plan.Disables.Count == 0);

        Harness.Equal("so the preview promises no switches", 0, plan.DisableCount);
        Harness.Check("and it can be applied", plan.CanApply);

        Harness.Check("the guards accept where it is going",
            Guards.SetPath("a", Row(plan, "a").To, Row(plan, "a").From, true).Ok);

        // A configured prefix is a path segment like any other, and a person can type anything in.
        var awkward = CleanupPlanner.File([filed], Chosen("a"), Options(prefix: "Not/Used?"));

        Harness.Equal("a prefix with hostile characters becomes one sanitised folder",
            "Not_Used_/Authors/Someone/Thing", Row(awkward, "a").To);

        Harness.Check("which is still a path the guards accept",
            Guards.SetPath("a", Row(awkward, "a").To, "Authors/Someone/Thing", true).Ok);

        // A mod nobody ticked is still sitting where it is. Filing something on top of it would be
        // two mods at one place in the tree, which is a thing Penumbra should never be asked for.
        var sitting = Off("squatter", "_Unused/A Mod");

        var around = CleanupPlanner.File([root, sitting], Chosen("b"), Options());

        Harness.Equal("the mover goes around an unticked mod already in that place",
            "_Unused/A Mod (2)", Row(around, "b").To);

        Harness.Check("and the note says why it is not where it looked like going",
            Row(around, "b").Note.Contains("(2)", StringComparison.Ordinal));

        Harness.Check("the mod that was sitting there is not in the plan at all",
            !Has(around, "squatter"));
    }

    /// <summary>
    /// The refusal that exists because one API detail could not be read from source.
    /// </summary>
    //
    // Penumbra's TrySetMod takes a bool nobody documented. If it means "inherit" rather than
    // "enabled", then passing false to switch a mod off would instead stop it inheriting and could
    // leave it on - or switch on hundreds that were off. So the plan refuses as a whole rather than
    // per row: a half-done clean-up, filed away in the tree and still loading in the game, is a
    // worse state than the one it started in and much harder to notice.
    private static void SwitchingOffIsRefusedUntilTheFlagIsUnderstood()
    {
        Harness.Case("nothing is switched off while what the flag controls is a guess");

        var on = On("a", "Authors/Someone/Thing", (Alice, "Alice 2026"));

        var unknown = CleanupPlanner.File([on], Chosen("a"), Options(TrySetModMeaning.Unknown));

        Harness.Check("the whole plan is refused", unknown.Unavailable.Length > 0);

        Harness.Check("and it names the command that settles it",
            unknown.Unavailable.Contains("trysetmod", StringComparison.OrdinalIgnoreCase));

        Harness.Equal("nothing is proposed", 0, unknown.Moves.MoveCount);
        Harness.Check("and nothing can be applied", !unknown.CanApply);

        var inherit = CleanupPlanner.File([on], Chosen("a"), Options(TrySetModMeaning.Inherit));

        Harness.Check("if the flag turned out to be inheritance, it is refused too",
            inherit.Unavailable.Length > 0);

        Harness.Check("and says so rather than repeating the probe advice",
            inherit.Unavailable.Contains("inheritance", StringComparison.OrdinalIgnoreCase));

        var ok = CleanupPlanner.File([on], Chosen("a"), Options(TrySetModMeaning.Enabled));

        Harness.Equal("once it is known, the plan runs", "", ok.Unavailable);
        Harness.Equal("the mod moves", MoveKind.Move, Row(ok, "a").Kind);
        Harness.Equal("and one switch is promised", 1, ok.DisableCount);

        // The refusal is about switching, not about filing. A mod already switched off everywhere
        // needs no switch thrown, so an unsettled flag has nothing to do with it.
        var alreadyOff = CleanupPlanner.File(
            [Off("b", path: "Thing")], Chosen("b"), Options(TrySetModMeaning.Unknown));

        Harness.Equal("a mod already switched off is filed away regardless",
            "", alreadyOff.Unavailable);

        Harness.Equal("and it is a move", MoveKind.Move, Row(alreadyOff, "b").Kind);

        // Mixed: one needs a switch, one does not. The one that does blocks the lot, because the
        // user ticked them together and a partly-applied clean-up is the thing being avoided.
        var mixed = CleanupPlanner.File(
            [on, Off("b", path: "Thing")], Chosen("a", "b"), Options(TrySetModMeaning.Unknown));

        Harness.Check("but one mod needing a switch blocks the whole plan",
            mixed.Unavailable.Length > 0);

        Harness.Check("and the refusal counts how many are the problem",
            mixed.Unavailable.Contains("1 of these", StringComparison.Ordinal));
    }

    private static void TheSwitchesAreReadOffTheScan()
    {
        Harness.Case("the switches to throw are the collections the scan found it on");

        var mod = Mod("a", path: "Thing", UnusedTier.Used, collections:
        [
            new ModCollectionState(Zed, "Zed", true, 0, false, false),
            new ModCollectionState(Alice, "Alice 2026", true, 0, false, false),
            new ModCollectionState(Beta, "Beta", false, 0, false, false),
            new ModCollectionState(Guid.Empty, "Nothing", true, 0, false, false),
        ]);

        var plan = CleanupPlanner.File([mod], Chosen("a"), Options(TrySetModMeaning.Enabled));

        var switches = plan.Disables["a"];

        // Three entries are on; one of those has no collection id, which is what a collection we
        // could not identify looks like. Switching off a collection we cannot name is not a thing
        // this plugin does.
        Harness.Equal("only the ones it is on, and only the ones with an id", 2, switches.Count);

        Harness.Equal("in a stable order a person can read",
            "Alice 2026", switches[0].CollectionName);

        Harness.Equal("rather than whatever order the API answered in", "Zed", switches[1].CollectionName);

        Harness.Equal("and the count the preview shows is the number of switches", 2, plan.DisableCount);

        Harness.Check("the note names the collections",
            Row(plan, "a").Note.Contains("Alice 2026", StringComparison.Ordinal)
            && Row(plan, "a").Note.Contains("Zed", StringComparison.Ordinal));

        // Unticking a row has to take its switches with it, or the preview would promise switches
        // for a mod it is no longer going to touch.
        Row(plan, "a").Selected = false;

        Harness.Equal("unticking a row withdraws its switches too", 0, plan.DisableCount);
        Harness.Check("and then there is nothing to apply", !plan.CanApply);
    }

    /// <summary>
    /// A mod already in the unused folder, still switched on somewhere.
    /// </summary>
    //
    // The case that would otherwise file a mod at "_Unused/Thing" to "_Unused/_Unused/Thing", or -
    // if the row were quietly dropped as a no-op - leave it switched on forever while the UI
    // claimed it had been cleaned up. Neither is acceptable, so the row carries the switches alone.
    private static void AModAlreadyFiledAwayIsNotFiledTwice()
    {
        Harness.Case("a mod already filed away is switched off where it is");

        var done = Off("a", path: "_Unused/Thing");
        var stillOn = On("b", "_Unused/Other", (Alice, "Alice 2026"));

        var plan = CleanupPlanner.File([done, stillOn], Chosen("a", "b"),
            Options(TrySetModMeaning.Enabled));

        Harness.Equal("one that has been through both steps is left alone",
            MoveKind.Skip, Row(plan, "a").Kind);

        Harness.Equal("and says it was already done",
            MoveSkipReason.AlreadyOrganised, Row(plan, "a").Skip);

        Harness.Check("the other is not moved anywhere", !Row(plan, "b").IsMove);

        Harness.Equal("it stays exactly where it is",
            Row(plan, "b").From, Row(plan, "b").To);

        Harness.Check("so the prefix is never doubled up",
            !Row(plan, "b").To.StartsWith("_Unused/_Unused", StringComparison.OrdinalIgnoreCase));

        // Not a move, but still ticked, because there is still something to do to it. This is the
        // one row in the plugin where a non-move is selected, and the reason is in the note.
        Harness.Equal("it is still ticked", true, Row(plan, "b").Selected);
        Harness.Equal("its switch is still promised", 1, plan.DisableCount);
        Harness.Check("and the plan can be applied", plan.CanApply);

        Harness.Check("the note says what will happen instead of a move",
            Row(plan, "b").Note.Contains("leave it where it is", StringComparison.Ordinal));

        // "_Unusedish" is not inside "_Unused", and a StartsWith comparison would say it was.
        var lookalike = CleanupPlanner.File(
            [Off("c", path: "_Unusedish/Thing")], Chosen("c"), Options());

        Harness.Equal("a folder that merely starts the same is not the unused folder",
            "_Unused/_Unusedish/Thing", Row(lookalike, "c").To);
    }

    private static void TheClampsOnWhatCanBePlannedAtAll()
    {
        Harness.Case("the clean-up refuses rather than invent a folder or a selection");

        Harness.Check("with nothing ticked there is nothing to plan",
            CleanupPlanner.File([Off("a", path: "Thing")], Chosen(), Options())
                .Unavailable.Length > 0);

        // Sanitising a blank prefix gives "_Unknown", which would be a perfectly valid folder and
        // a terrible place to put eight hundred mods by accident.
        var blank = CleanupPlanner.File([Off("a", path: "Thing")], Chosen("a"), Options(prefix: ""));

        Harness.Check("a blank prefix is refused", blank.Unavailable.Length > 0);

        Harness.Check("and says the folder name is the problem",
            blank.Unavailable.Contains("unused folder", StringComparison.Ordinal));

        Harness.Check("as is one that is nothing but spaces",
            CleanupPlanner.File([Off("a", path: "Thing")], Chosen("a"), Options(prefix: "   "))
                .Unavailable.Length > 0);

        // The protected list wins over everything, including a mod that scores as unused and is
        // sitting right there ticked.
        var options = Options(TrySetModMeaning.Enabled, protect: "a");

        var guarded = CleanupPlanner.File(
            [On("a", "Thing", (Alice, "Alice 2026")), Off("b", path: "Other")],
            Chosen("a", "b"),
            options);

        Harness.Equal("a protected mod is skipped", MoveSkipReason.Protected, Row(guarded, "a").Skip);
        Harness.Check("it is not even ticked", !Row(guarded, "a").Selected);

        // And it must not reach the switch list either: a protected mod that got switched off but
        // not moved would be "left alone" in name only.
        Harness.Check("and no switch is recorded for it", !guarded.Disables.ContainsKey("a"));
        Harness.Equal("while the rest of the plan goes ahead", MoveKind.Move, Row(guarded, "b").Kind);

        Harness.Equal("case does not get a mod past the protected list",
            MoveSkipReason.Protected,
            Row(CleanupPlanner.File([Off("a", path: "Thing")], Chosen("a"),
                Options(protect: "A")), "a").Skip);
    }

    /// <summary>
    /// A clean-up does not reach into another plugin's folder either.
    /// </summary>
    //
    // The same rule as the sort schemes, for a sharper reason: here the end of the road is a
    // deletion. A mod of Heliosphere's that got filed under _Unused and then switched off would
    // look, to that plugin, exactly like a mod that had vanished.
    //
    // Taking a mod back out is deliberately exempt, and that asymmetry is the point: a guard that
    // also refuses to undo itself is a trap rather than a guard.
    private static void FoldersAnotherPluginOwnsAreNotCleanedUp()
    {
        Harness.Case("a mod in another plugin's folder is not filed away or switched off");

        var options = Options(TrySetModMeaning.Enabled, guardFolder: "Heliosphere");

        var plan = CleanupPlanner.File(
            [
                On("a", "Heliosphere/Thing", (Alice, "Alice 2026")),
                Off("b", path: "Heliosphere/packs/Thing"),
                Off("c", path: "Heliosphere stuff/Thing"),
                Off("d", path: "Other/Thing"),
            ],
            Chosen("a", "b", "c", "d"),
            options);

        Harness.Equal("a mod in it is skipped",
            MoveSkipReason.ProtectedFolder, Row(plan, "a").Skip);

        Harness.Equal("so is one below it",
            MoveSkipReason.ProtectedFolder, Row(plan, "b").Skip);

        // The switch list matters more here than the move does. A mod left where it is but
        // switched off everywhere has still been taken out of service.
        Harness.Check("and no switch is recorded for it either", !plan.Disables.ContainsKey("a"));
        Harness.Check("it is not ticked", !Row(plan, "a").Selected);

        Harness.Equal("a folder that only looks like it is cleaned up normally",
            MoveKind.Move, Row(plan, "c").Kind);

        Harness.Equal("and so is everything outside it",
            MoveKind.Move, Row(plan, "d").Kind);

        // Deletion is the end of this road, so the refusal has to hold there too rather than only
        // on the way in.
        Harness.Check("no delete ticket is issued for it",
            CleanupPlanner.Tickets(
                [Off("e", path: "Heliosphere/_Unused/Thing")],
                Chosen("e"),
                Options(guardFolder: "Heliosphere"),
                Now).Count == 0);

        // The exemption. Someone who protected a folder by mistake, or filed something away before
        // protecting it, has to be able to put it back - otherwise the mod is stuck for good.
        var back = CleanupPlanner.Unfile(
            [Off("f", path: "_Unused/Heliosphere/Thing")],
            Chosen("f"),
            Options(guardFolder: "Heliosphere"));

        Harness.Equal("but taking one back out of the unused folder still works",
            MoveKind.Move, Row(back, "f").Kind);

        Harness.Equal("and it goes back where it was",
            "Heliosphere/Thing", Row(back, "f").To);
    }

    // ------------------------------------------------------------------ taking back out

    private static void TakingBackOutIsAPrefixStrip()
    {
        Harness.Case("taking a mod back out is the prefix coming off, and nothing else");

        var deep = Off("a", path: "_Unused/Authors/Someone/Thing");
        var shallow = Off("b", path: "_Unused/Thing");
        var elsewhere = Off("c", path: "Authors/Someone/Else");

        var plan = CleanupPlanner.Unfile([deep, shallow, elsewhere], Chosen("a", "b", "c"), Options());

        Harness.Equal("the structure underneath comes back",
            "Authors/Someone/Thing", Row(plan, "a").To);

        Harness.Equal("and a mod filed straight in goes back to the root level",
            "Thing", Row(plan, "b").To);

        Harness.Check("a mod that was never filed away is not in the plan at all",
            !Has(plan, "c"));

        Harness.Check("the note says where it is going",
            Row(plan, "a").Note.Contains("where it was before", StringComparison.Ordinal));

        // Switching anything back on is deliberately not part of this. What each mod was on in is
        // written into the snapshot by the apply, and putting that back is its own explicit step.
        Harness.Check("nothing is switched back on", plan.Disables.Count == 0);
        Harness.Equal("so no switches are promised", 0, plan.DisableCount);

        Harness.Check("with nothing filed away there is nothing to take out",
            CleanupPlanner.Unfile([elsewhere], Chosen("c"), Options()).Unavailable.Length > 0);

        Harness.Check("and a folder that merely starts the same is not it",
            CleanupPlanner.Unfile([Off("d", path: "_Unusedish/Thing")], Chosen("d"), Options())
                .Unavailable.Length > 0);

        // Ticking nothing means "everything that is filed away", which is what the one-click way
        // back needs: the mods were filed away in bulk and nobody wants to re-tick four hundred.
        var all = CleanupPlanner.Unfile([deep, shallow, elsewhere], Chosen(), Options());

        Harness.Equal("ticking nothing offers everything that is filed away", 2, all.Moves.MoveCount);
        Harness.Check("including the deep one", Has(all, "a"));
        Harness.Check("and still not the one that was never filed", !Has(all, "c"));

        // The place a mod came from may not be empty any more - something else was filed there, or
        // imported there, while it sat in the unused folder. Going back is still worth offering; it
        // just cannot go back on top of whatever is there now.
        var taken = Off("e", "Authors/Someone/Thing");

        var crowded = CleanupPlanner.Unfile([deep, taken], Chosen("a"), Options());

        Harness.Equal("and where something else has taken that place, it goes beside it",
            "Authors/Someone/Thing (2)", Row(crowded, "a").To);

        Harness.Check("which the note says out loud",
            Row(crowded, "a").Note.Contains("(2)", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ deleting

    /// <summary>
    /// A ticket is evidence the two earlier steps happened, not permission for this one.
    /// </summary>
    //
    // Every condition is read off the scan rather than asserted by the caller, and the gateway
    // checks all of them again before it sends. What is checked here is that the planner hands out
    // tickets for exactly the mods that earned them - and that each one it hands out is a ticket
    // the guard will actually accept, which is the join the UI depends on.
    private static void TicketsAreOnlyForModsThatWentThroughBothSteps()
    {
        Harness.Case("delete tickets go only to mods switched off and filed away");

        var ready = Off("ready", "_Unused/Ready", "Ready");
        var notFiled = Off("notfiled", "Authors/Someone/Thing", "Not Filed");
        var inService = Mod("inservice", "_Unused/In Service", UnusedTier.Used, null, "In Service");

        var unassigned = Mod(
            "unassigned", "_Unused/Unassigned", UnusedTier.OnlyInUnassigned, null, "Unassigned");

        var guarded = Off("guarded", "_Unused/Guarded", "Guarded");

        var mods = new List<ModRecord> { ready, notFiled, inService, unassigned, guarded };
        var chosen = Chosen("ready", "notfiled", "inservice", "unassigned", "guarded");
        var options = Options(protect: "guarded");

        var tickets = CleanupPlanner.Tickets(mods, chosen, options, Now);

        Harness.Equal("exactly one of the five has earned one", 1, tickets.Count);
        Harness.Equal("and it is the one that went through both steps", "ready", tickets[0].Directory);
        Harness.Equal("the ticket carries the scan it came from", Now, tickets[0].SnapshotUnixMs);
        Harness.Equal("and the prefix it was checked against", "_Unused", tickets[0].UnusedPrefix);

        Harness.Equal("the verdict on it is the scan's, not the caller's",
            UnusedTier.DisabledEverywhere, tickets[0].Usage);

        // The join: the planner's output has to satisfy the guard that the gateway applies, or the
        // UI would offer a button that always refuses.
        foreach (var ticket in tickets)
            Harness.Check($"the guard accepts the ticket for \"{ticket.Directory}\"",
                Guards.Delete(ticket, ticket.Directory, Now, Backed(ticket.Directory)).Ok);

        // And the same ticket a moment later, against a newer scan, is no longer good enough.
        Harness.Check("but not once there has been another scan",
            !Guards.Delete(tickets[0], "ready", Now + 1, Backed("ready")).Ok);

        var why = CleanupPlanner.WhyNotDeletable(mods, chosen, options);

        Harness.Equal("the other four are each explained", 4, why.Count);

        Harness.Check("the one still in use says so",
            Contains(why, "In Service", "still in service"));

        // A collection nothing is assigned to is still a collection the mod is switched on in. The
        // Unused tab is willing to call that unused; deleting is not.
        Harness.Check("the one on only in an unassigned collection is named precisely",
            Contains(why, "Unassigned", "still switched on"));

        Harness.Check("the one not filed away yet is told to file it away",
            Contains(why, "Not Filed", "not filed under"));

        Harness.Check("and the protected one says it is protected",
            Contains(why, "Guarded", "protected list"));

        Harness.Check("nothing ticked means no tickets",
            CleanupPlanner.Tickets(mods, Chosen(), options, Now).Count == 0);

        // Ordered by folder name so the list a person reads is the list that gets deleted, in that
        // order, however the scan happened to return them.
        var many = CleanupPlanner.Tickets(
            [Off("ccc", "_Unused/C"), Off("aaa", "_Unused/A"), Off("bbb", "_Unused/B")],
            Chosen("aaa", "bbb", "ccc"),
            options,
            Now);

        Harness.Equal("three eligible mods give three tickets", 3, many.Count);
        Harness.Equal("in folder order", "aaa", many[0].Directory);
        Harness.Equal("every time", "bbb", many[1].Directory);
        Harness.Equal("whatever order they arrived in", "ccc", many[2].Directory);

        // A prefix change between filing and deleting means the filing was under the old name, and
        // the ticket must not be issued on the strength of a folder we are no longer using.
        Harness.Check("and changing the prefix withdraws the tickets under the old one",
            CleanupPlanner.Tickets(mods, chosen, Options(prefix: "_Gone"), Now).Count == 0);
    }

    // ------------------------------------------------------------------ fixtures

    /// <summary>True when one sentence names that mod and gives that reason - both, in one row.</summary>
    //
    // Both halves matter. The UI prints these verbatim next to a delete button, so a reason
    // attached to the wrong mod would be worse than no reason at all.
    private static bool Contains(List<string> reasons, string name, string fragment)
    {
        foreach (var reason in reasons)
            if (reason.StartsWith(name + ":", StringComparison.Ordinal)
                && reason.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }

    private static CleanupPlanner.Options Options(
        TrySetModMeaning meaning = TrySetModMeaning.Enabled,
        string prefix = "_Unused",
        string? protect = null,
        string? guardFolder = null) => new()
    {
        UnusedPrefix = prefix,
        ArgumentOrderConfirmed = true,
        Meaning = meaning,
        Protected = protect is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>([protect], StringComparer.OrdinalIgnoreCase),
        ProtectedFolders = guardFolder is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>([guardFolder], StringComparer.OrdinalIgnoreCase),
    };

    private static HashSet<string> Chosen(params string[] directories) =>
        new(directories, StringComparer.OrdinalIgnoreCase);

    /// <summary>A backup holding exactly these mod folders, as the archiver reports one.</summary>
    private static HashSet<string> Backed(params string[] directories) =>
        new(directories, StringComparer.OrdinalIgnoreCase);

    private static bool Has(CleanupPlanner.Plan plan, string directory)
    {
        foreach (var row in plan.Moves.Rows)
            if (string.Equals(row.Directory, directory, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }

    private static MoveRow Row(CleanupPlanner.Plan plan, string directory)
    {
        foreach (var row in plan.Moves.Rows)
            if (string.Equals(row.Directory, directory, StringComparison.OrdinalIgnoreCase))
                return row;

        Harness.Check($"there is a row for \"{directory}\"", false);

        return new MoveRow();
    }

    private static ModRecord Off(string directory, string path, string name = "A Mod") =>
        Mod(directory, path, UnusedTier.DisabledEverywhere, null, name);

    private static ModRecord On(
        string directory, string path, params (Guid Id, string Name)[] collections)
    {
        var states = new List<ModCollectionState>(collections.Length);

        foreach (var one in collections)
            states.Add(new ModCollectionState(one.Id, one.Name, true, 0, false, false));

        return Mod(directory, path, UnusedTier.Used, states);
    }

    private static ModRecord Mod(
        string directory,
        string path,
        UnusedTier usage,
        List<ModCollectionState>? collections = null,
        string name = "A Mod") => new()
    {
        Directory = directory,
        Usage = usage,
        Ipc = new ModIpcFacts
        {
            Directory = directory,
            DisplayName = name,
            SortPath = path,
            FullDefault = path.Length == 0,
            NameDefault = true,
            Collections = collections ?? [],
        },
        Disk = new ModDiskFacts
        {
            Directory = directory,
            Meta = new MetaFacts { Name = name, Author = "Someone" },
        },
    };
}
