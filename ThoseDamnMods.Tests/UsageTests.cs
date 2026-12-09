using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;

namespace ThoseDamnMods.Tests;

/// <summary>Checks which collections count as in use, and the two unused tiers.</summary>
//
// The most load-bearing suite in the plugin: the clean-up feature acts on these verdicts, so a bug
// here is how someone loses work they wanted. Several of the checks below exist only to pin down
// that the uncertain cases come out as "used".
public static class UsageTests
{
    private static readonly Guid Assigned = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Parent = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Grandparent = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Orphan = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Selected = new("55555555-5555-5555-5555-555555555555");

    public static void Run()
    {
        ReachFromAssignment();
        ReachThroughInheritance();
        ReachSurvivesALoop();
        DisabledEverywhere();
        EnabledSomewhereThatMatters();
        EnabledOnlyWhereNothingUsesIt();
        TheSelectedCollection();
        TrailingFlagsAreNeverLoadBearing();
        WhenTheEvidenceIsMissing();
        Totals();
        PicksSomewhereSafeToExperiment();
    }

    // ------------------------------------------------------------------ reach

    private static void ReachFromAssignment()
    {
        Harness.Case("A collection is in use when something is assigned to it");

        var reach = UsageAnalyser.Reach(Layout());

        Harness.Equal("the assigned one is assigned", CollectionUse.Assigned,
            reach[Assigned]);

        Harness.Equal("one nothing points at is not", CollectionUse.Unassigned,
            reach[Orphan]);

        // Penumbra writes the all-zero guid into every assignment slot that is empty, and reading
        // it as a real collection would mark a collection that does not exist as in use.
        var withNone = new CollectionLayout
        {
            Collections = { [Orphan] = Collection(Orphan, "orphan") },
            DirectlyAssigned = { Guid.Empty },
            Read = true,
        };

        var noneReach = UsageAnalyser.Reach(withNone);

        Harness.Check("Penumbra's empty guid is not a collection", !noneReach.ContainsKey(Guid.Empty));
        Harness.Equal("and marks nothing as used", CollectionUse.Unassigned, noneReach[Orphan]);
    }

    private static void ReachThroughInheritance()
    {
        Harness.Case("Inheritance is real usage, however deep");

        var reach = UsageAnalyser.Reach(Layout());

        Harness.Equal("a parent of an assigned collection is in use",
            CollectionUse.InheritedByAssigned, reach[Parent]);

        Harness.Equal("and so is its parent",
            CollectionUse.InheritedByAssigned, reach[Grandparent]);

        // Assigned outranks inherited: a collection that is both should read as assigned, because
        // that is the stronger claim and the one shown to the user.
        var both = new CollectionLayout
        {
            Collections =
            {
                [Assigned] = Collection(Assigned, "assigned", Parent),
                [Parent] = Collection(Parent, "parent"),
            },
            DirectlyAssigned = { Assigned, Parent },
            Read = true,
        };

        Harness.Equal("assigned wins over inherited", CollectionUse.Assigned,
            UsageAnalyser.Reach(both)[Parent]);
    }

    private static void ReachSurvivesALoop()
    {
        Harness.Case("A hand-edited inheritance loop does not hang the scan");

        // Penumbra stops you making one of these in its own window. A file edited by hand can hold
        // one, and walking it without a guard would never return.
        var looped = new CollectionLayout
        {
            Collections =
            {
                [Assigned] = Collection(Assigned, "a", Parent),
                [Parent] = Collection(Parent, "b", Grandparent),
                [Grandparent] = Collection(Grandparent, "c", Assigned),
            },
            DirectlyAssigned = { Assigned },
            Read = true,
        };

        var reach = UsageAnalyser.Reach(looped);

        Harness.Equal("every collection in the loop is reached", 3, reach.Count);
        Harness.Equal("the assigned one keeps its stronger reading", CollectionUse.Assigned,
            reach[Assigned]);
        Harness.Equal("and the others are inherited", CollectionUse.InheritedByAssigned,
            reach[Grandparent]);
    }

    // ------------------------------------------------------------------ tier one

    private static void DisabledEverywhere()
    {
        Harness.Case("A mod switched off everywhere is tier one");

        var reach = UsageAnalyser.Reach(Layout());

        var nowhere = Judge(reach);

        Harness.Equal("no collection knows about it", UnusedTier.DisabledEverywhere, nowhere.Tier);
        Harness.Check("and the reason says so",
            nowhere.Reason.Contains("no collection has settings"));

        var off = Judge(reach,
            State(Assigned, "Rico", enabled: false),
            State(Orphan, "old", enabled: false));

        Harness.Equal("switched off in both", UnusedTier.DisabledEverywhere, off.Tier);
        Harness.Check("and the count is named", off.Reason.Contains("2 collection"));
    }

    private static void EnabledSomewhereThatMatters()
    {
        Harness.Case("A mod on in a collection the game loads is in service");

        var reach = UsageAnalyser.Reach(Layout());

        var direct = Judge(reach, State(Assigned, "Rico"));

        Harness.Equal("on in an assigned collection", UnusedTier.Used, direct.Tier);
        Harness.Check("named in the reason", direct.Reason.Contains("Rico"));

        var inherited = Judge(reach, State(Grandparent, "Base"));

        Harness.Equal("on in a collection an assigned one inherits from", UnusedTier.Used,
            inherited.Tier);

        var mixed = Judge(reach, State(Orphan, "junk"), State(Assigned, "Rico"));

        Harness.Equal("one live collection is enough", UnusedTier.Used, mixed.Tier);
        Harness.Check("and both are listed", mixed.Reason.Contains("2 collections"));
    }

    // ------------------------------------------------------------------ tier two

    private static void EnabledOnlyWhereNothingUsesIt()
    {
        Harness.Case("A mod on only in a collection nothing uses is tier two");

        var reach = UsageAnalyser.Reach(Layout());

        var one = Judge(reach, State(Orphan, "Cyberpunk 2026"));

        Harness.Equal("it is not in service", UnusedTier.OnlyInUnassigned, one.Tier);
        Harness.Check("the collection is named, because the user has to judge this one",
            one.Reason.Contains("Cyberpunk 2026"));
        Harness.Check("and so is the reason", one.Reason.Contains("not assigned to anyone"));

        var several = new CollectionLayout
        {
            Collections =
            {
                [Assigned] = Collection(Assigned, "assigned"),
                [Orphan] = Collection(Orphan, "a"),
                [Parent] = Collection(Parent, "b"),
            },
            DirectlyAssigned = { Assigned },
            Read = true,
        };

        var many = UsageAnalyser.Judge(
            [State(Orphan, "a"), State(Parent, "b")],
            UsageAnalyser.Reach(several), true);

        Harness.Equal("two dead collections are still tier two", UnusedTier.OnlyInUnassigned,
            many.Tier);
        Harness.Check("and both are named", many.Reason.Contains("\"a\"") && many.Reason.Contains("\"b\""));
    }

    private static void TheSelectedCollection()
    {
        Harness.Case("The collection open in Penumbra is reported as such, not as forgotten");

        var reach = UsageAnalyser.Reach(Layout());

        Harness.Equal("it gets its own reading", CollectionUse.SelectedInPenumbra, reach[Selected]);

        var verdict = Judge(reach, State(Selected, "working on this"));

        // Still tier two - the game genuinely does not load it - but somebody is clearly in the
        // middle of using it, and saying so is the difference between a useful list and a trap.
        Harness.Equal("a mod on only there is still not in service", UnusedTier.OnlyInUnassigned,
            verdict.Tier);

        Harness.Check("but the reason says you have it open",
            verdict.Reason.Contains("open in Penumbra"));

        var alsoAssigned = new CollectionLayout
        {
            Collections = { [Assigned] = Collection(Assigned, "assigned") },
            DirectlyAssigned = { Assigned },
            Selected = Assigned,
            Read = true,
        };

        Harness.Equal("being open does not downgrade an assigned collection",
            CollectionUse.Assigned, UsageAnalyser.Reach(alsoAssigned)[Assigned]);
    }

    // ------------------------------------------------------------------ the toggles

    private static void TrailingFlagsAreNeverLoadBearing()
    {
        Harness.Case("The two flags whose position is guessed cannot condemn a mod");

        // Penumbra's settings tuple has unnamed elements. The first two are unmistakable from their
        // types; the two trailing bools are read by position alone. Excluding a setting on either
        // would stake a mod's fate on that guess - read the wrong way round, an inherited setting
        // would look temporary, be discarded, and the mod would be reported as switched off
        // everywhere. These checks pin the verdict to Enabled and nothing else.
        var reach = UsageAnalyser.Reach(Layout());

        Harness.Equal("an inherited setting is still usage", UnusedTier.Used,
            Judge(reach, State(Assigned, "Rico", inherited: true)).Tier);

        Harness.Equal("so is a temporary one", UnusedTier.Used,
            Judge(reach, State(Assigned, "Rico", temporary: true)).Tier);

        Harness.Equal("and both at once", UnusedTier.Used,
            Judge(reach, State(Assigned, "Rico", inherited: true, temporary: true)).Tier);

        // Which is not to say the flags make everything used: a mod carrying them in a collection
        // nothing is assigned to is still tier two, because that rests on the reach map instead.
        Harness.Equal("the flags do not override the reach map", UnusedTier.OnlyInUnassigned,
            Judge(reach, State(Orphan, "junk", inherited: true)).Tier);

        // Whether inheritance counts at all is decided upstream, where it needs no guessing: the
        // engine hands Penumbra its own ignoreInheritance flag, so an inherited setting either
        // arrives in this list or it does not. Judging it again here could only disagree.
        Harness.Equal("a setting that never arrived leaves the mod switched off",
            UnusedTier.DisabledEverywhere, Judge(reach).Tier);
    }

    // ------------------------------------------------------------------ erring the safe way

    private static void WhenTheEvidenceIsMissing()
    {
        Harness.Case("Missing evidence reads as in service, never as unused");

        var reach = UsageAnalyser.Reach(Layout());

        // The collection files would not read, so nothing is known about assignments. Tier two is
        // a judgement built on them, and without them the judgement is not available at all.
        var unknownLayout = UsageAnalyser.Judge(
            [State(Orphan, "junk")], reach, reachKnown: false);

        Harness.Equal("with assignments unknown, a mod that is on is in service", UnusedTier.Used,
            unknownLayout.Tier);

        // A collection Penumbra reports that is not among the files has only just been made, or was
        // saved after we read. Unjudged means used.
        var unseen = new Guid("99999999-9999-9999-9999-999999999999");

        var unknownCollection = UsageAnalyser.Judge(
            [State(unseen, "brand new")], reach, true);

        Harness.Equal("a collection we have never seen counts as live", UnusedTier.Used,
            unknownCollection.Tier);

        // Tier one is still a fact rather than a judgement, so it survives the files being absent.
        var stillOff = UsageAnalyser.Judge(
            [State(Assigned, "Rico", enabled: false)], reach, reachKnown: false);

        Harness.Equal("switched off everywhere needs no assignment data",
            UnusedTier.DisabledEverywhere, stillOff.Tier);
    }

    private static void Totals()
    {
        Harness.Case("The totals split the library three ways");

        var mods = new List<ModRecord>
        {
            Mod(UnusedTier.Used, 100),
            Mod(UnusedTier.Used, 200),
            Mod(UnusedTier.DisabledEverywhere, 1_000),
            Mod(UnusedTier.DisabledEverywhere, 2_000),
            Mod(UnusedTier.OnlyInUnassigned, 500),
        };

        var totals = UsageAnalyser.Tally(mods);

        Harness.Equal("in service", 2, totals.Used);
        Harness.Equal("switched off everywhere", 2, totals.DisabledEverywhere);
        Harness.Equal("only where nothing uses it", 1, totals.OnlyInUnassigned);
        Harness.Equal("not in service altogether", 3, totals.NotInService);
        Harness.Equal("bytes held by tier one", 3_000L, totals.DisabledBytes);
        Harness.Equal("bytes held by tier two", 500L, totals.UnassignedBytes);
        Harness.Equal("and reclaimable in total", 3_500L, totals.ReclaimableBytes);
    }


    // ------------------------------------------------------------------ the throwaway

    /// <summary>
    /// The collection the one mutating check is allowed to run in.
    ///
    /// Worth testing hard rather than trusting, because this now runs by itself: if it ever
    /// returned a collection the game loads, the plugin would switch a mod off on a live character
    /// without anyone asking it to. Every case here is a way that could happen.
    /// </summary>
    private static void PicksSomewhereSafeToExperiment()
    {
        Harness.Case("the collection it is safe to experiment in");

        var layout = Layout();

        // Assigned, and the two it inherits from, are all reachable. Only Orphan and Selected are
        // not - and Penumbra's own "currently open" collection is not an assignment.
        layout.Collections[Assigned].EnabledMods.Add("a");
        layout.Collections[Parent].EnabledMods.Add("b");
        layout.Collections[Grandparent].EnabledMods.Add("c");
        layout.Collections[Orphan].EnabledMods.Add("d");

        var picked = UsageAnalyser.SafeToExperimentIn(layout, out var why);

        Harness.Check("one was found", picked is not null);
        Harness.Equal("and it is the one nothing is assigned to", "Cyberpunk 2026", picked!.Name);
        Harness.Check("the reason says why it is safe", why.Contains("nothing is assigned"));

        // The collection Penumbra currently has open is not an assignment, but it is on screen,
        // so switching a mod off in it would be visible. It is not offered either.
        layout.Collections[Selected].EnabledMods.Add("e");

        Harness.Equal("the collection open in Penumbra's window is not used", "Cyberpunk 2026",
            UsageAnalyser.SafeToExperimentIn(layout, out _)!.Name);

        // Given two spare collections, the emptier one wins: the real library offers a choice
        // between one holding a single mod and one holding 490.
        var spare = new Guid("66666666-6666-6666-6666-666666666666");

        layout.Collections[spare] = Collection(spare, "scratch");
        layout.Collections[Orphan].EnabledMods.Add("f");
        layout.Collections[spare].EnabledMods.Add("g");

        Harness.Equal("the one with least in it is preferred", "scratch",
            UsageAnalyser.SafeToExperimentIn(layout, out _)!.Name);

        // A spare collection with nothing switched on cannot host the experiment, because the
        // experiment is to switch something off.
        var bare = Layout();
        bare.Collections[Assigned].EnabledMods.Add("a");

        Harness.Check("a spare collection with nothing on is not offered",
            UsageAnalyser.SafeToExperimentIn(bare, out var bareWhy) is null);

        Harness.Check("and the reason says what to do about it",
            bareWhy.Contains("switched on"));

        // Nothing spare at all. The refusal must not fall back to anything assigned.
        var busy = new CollectionLayout
        {
            Collections = { [Assigned] = Collection(Assigned, "Rico") },
            DirectlyAssigned = { Assigned },
            Read = true,
        };

        busy.Collections[Assigned].EnabledMods.Add("a");

        Harness.Check("a collection the game loads is never offered",
            UsageAnalyser.SafeToExperimentIn(busy, out var busyWhy) is null);

        Harness.Check("even when it is the only one there is", busyWhy.Contains("assigned"));

        // An inherited collection is loaded too, however indirectly, so it is not spare either.
        var inherited = new CollectionLayout
        {
            Collections =
            {
                [Assigned] = Collection(Assigned, "Rico", Parent),
                [Parent] = Collection(Parent, "Shared"),
            },
            DirectlyAssigned = { Assigned },
            Read = true,
        };

        inherited.Collections[Parent].EnabledMods.Add("a");

        Harness.Check("nor is one that an assigned collection inherits from",
            UsageAnalyser.SafeToExperimentIn(inherited, out _) is null);
    }

    // ------------------------------------------------------------------ fixtures

    /// <summary>Assigned inherits from Parent inherits from Grandparent; Orphan and Selected do not.</summary>
    private static CollectionLayout Layout() => new()
    {
        Collections =
        {
            [Assigned] = Collection(Assigned, "Rico", Parent),
            [Parent] = Collection(Parent, "Shared", Grandparent),
            [Grandparent] = Collection(Grandparent, "Base"),
            [Orphan] = Collection(Orphan, "Cyberpunk 2026"),
            [Selected] = Collection(Selected, "working on this"),
        },
        DirectlyAssigned = { Assigned },
        Selected = Selected,
        AssignmentCount = 1,
        Read = true,
    };

    private static CollectionFileFacts Collection(Guid id, string name, params Guid[] inherits) =>
        new() { Id = id, Name = name, Inherits = [.. inherits] };

    private static ModCollectionState State(
        Guid id,
        string name,
        bool enabled = true,
        bool inherited = false,
        bool temporary = false) =>
        new(id, name, enabled, 0, inherited, temporary);

    private static UsageAnalyser.UsageVerdict Judge(
        Dictionary<Guid, CollectionUse> reach,
        params ModCollectionState[] states) =>
        UsageAnalyser.Judge(states, reach, true);

    private static ModRecord Mod(UnusedTier usage, long bytes) => new()
    {
        Directory = "d",
        Usage = usage,
        Disk = new ModDiskFacts { SizeOnDisk = bytes },
    };
}
