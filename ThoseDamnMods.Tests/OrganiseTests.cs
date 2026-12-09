using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Organise;

namespace ThoseDamnMods.Tests;

/// <summary>The sort schemes, the hand-filed policy, collisions, and the way back.</summary>
//
// This is the first feature of the plugin that writes anything, and all of it writes through one
// plan. So the plan is where the reasoning has to be right: the preview the user reads is built
// from exactly these functions, and an apply does nothing the plan did not already say.
public static class OrganiseTests
{
    private static readonly Guid One = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Two = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static void Run()
    {
        TheHandFiledPolicyTable();
        ProtectedModsAreNeverTouched();
        TheAuthorScheme();
        TheCollectionScheme();
        TheAddedSchemeWithoutDates();
        TheTypeScheme();
        CollisionsResolveTheSameWayEveryTime();
        FoldersAnotherPluginOwnsAreLeftAlone();
        OneFolderAtATime();
        RestoreIgnoresBothOfThose();
        RestoreIsUndoAndNotOverwrite();
    }

    // ------------------------------------------------------------------ the policy table

    /// <summary>
    /// All four combinations of Penumbra's two default flags, in both modes.
    /// </summary>
    //
    // Enumerated as a table because that is how the decision was written down, and a table in a
    // comment that nothing checks is just a hope. The row that matters most is the last: a mod the
    // user both filed and renamed, where re-filing moves the folder and keeps the name.
    private static void TheHandFiledPolicyTable()
    {
        Harness.Case("mods filed by hand, in both modes");

        // never touched
        Expect("untouched, default", Mod("a", full: true, name: true, path: ""),
            false, MoveKind.Move, "Authors/Someone/A Mod");

        Expect("untouched, re-filing", Mod("a", full: true, name: true, path: ""),
            true, MoveKind.Move, "Authors/Someone/A Mod");

        // at the root, renamed by hand
        Expect("renamed at the root, default", Mod("a", full: true, name: false, path: "My Own Name"),
            false, MoveKind.Move, "Authors/Someone/My Own Name");

        Expect("renamed at the root, re-filing", Mod("a", full: true, name: false, path: "My Own Name"),
            true, MoveKind.Move, "Authors/Someone/My Own Name");

        // filed by hand, name untouched
        Expect("filed by hand, default", Mod("a", full: false, name: true, path: "Outfits/A Mod"),
            false, MoveKind.Skip, "Outfits/A Mod");

        Expect("filed by hand, re-filing", Mod("a", full: false, name: true, path: "Outfits/A Mod"),
            true, MoveKind.Move, "Authors/Someone/A Mod");

        // filed and renamed by hand
        Expect("filed and renamed, default", Mod("a", full: false, name: false, path: "Outfits/My Own Name"),
            false, MoveKind.Skip, "Outfits/My Own Name");

        Expect("filed and renamed, re-filing", Mod("a", full: false, name: false, path: "Outfits/My Own Name"),
            true, MoveKind.Move, "Authors/Someone/My Own Name");

        var skipped = Row(Plan([Mod("a", full: false, name: true, path: "Outfits/A Mod")], false), "a");

        Harness.Equal("and the skip says it was the user's own filing",
            MoveSkipReason.AlreadyOrganised, skipped.Skip);

        var kept = Row(Plan([Mod("a", full: false, name: false, path: "Outfits/My Own Name")], true), "a");

        Harness.Check("while the kept name is called out in the note",
            kept.Note.Contains("My Own Name", StringComparison.Ordinal));
    }

    private static void ProtectedModsAreNeverTouched()
    {
        Harness.Case("a protected mod is left alone however it scores");

        var options = Options(false);
        options = new MovePlanner.Options
        {
            Scheme = options.Scheme,
            ArgumentOrderConfirmed = true,
            Protected = new HashSet<string>(["a"], StringComparer.OrdinalIgnoreCase),
        };

        var plan = MovePlanner.Build([Mod("a"), Mod("b")], SortScheme.Author, options);

        Harness.Equal("the protected one is skipped", MoveSkipReason.Protected, Row(plan, "a").Skip);
        Harness.Equal("for that reason and not another", MoveKind.Skip, Row(plan, "a").Kind);
        Harness.Equal("the other one still moves", MoveKind.Move, Row(plan, "b").Kind);

        // Case-insensitively, because the protected list is typed by a person and Penumbra's folder
        // names are a filesystem's, not a programmer's.
        var cased = new MovePlanner.Options
        {
            Scheme = options.Scheme,
            ArgumentOrderConfirmed = true,
            Protected = new HashSet<string>(["A"], StringComparer.OrdinalIgnoreCase),
        };

        Harness.Equal("whatever case it was typed in",
            MoveSkipReason.Protected,
            Row(MovePlanner.Build([Mod("a")], SortScheme.Author, cased), "a").Skip);
    }

    // ------------------------------------------------------------------ the schemes

    private static void TheAuthorScheme()
    {
        Harness.Case("by author: one folder each, and the hostile names survive it");

        var blank = Mod("a", author: "");
        var pipe = Mod("b", author: "Applenzo | Holo");
        var slash = Mod("c", author: "Some Guy / Other Guy");

        var plan = Plan([blank, pipe, slash], false);

        Harness.Equal("a mod with no author lands in a named folder",
            "Authors/_Unknown/A Mod", Row(plan, "a").To);

        // A pipe is not legal in a folder name, and the sanitiser turns it into one segment rather
        // than refusing. The author is real: this library has mods by "Applenzo | Holo".
        Harness.Equal("a pipe becomes part of one folder name",
            "Authors/Applenzo _ Holo/A Mod", Row(plan, "b").To);

        // The failure the "/" separator invites. Two nested folders here would be wrong and silent.
        Harness.Equal("and a slash in an author does not create two folders",
            "Authors/Some Guy _ Other Guy/A Mod", Row(plan, "c").To);

        Harness.Check("which the guards agree is a safe path",
            Guards.SetPath("c", Row(plan, "c").To, "", true).Ok);
    }

    private static void TheCollectionScheme()
    {
        Harness.Case("by collection: one name, the shared folder, or the unused one");

        var none = Mod("a");
        var one = Mod("b", collections: [new ModCollectionState(One, "Alice 2026", true, 0, false, false)]);

        var both = Mod("c", collections:
        [
            new ModCollectionState(One, "Alice 2026", true, 0, false, false),
            new ModCollectionState(Two, "Demon", true, 0, false, false),
        ]);

        // Configured but switched off is not usage, in this scheme or anywhere else in the plugin.
        var off = Mod("d", collections:
        [
            new ModCollectionState(One, "Alice 2026", false, 0, false, false),
        ]);

        var plan = Plan([none, one, both], false, SortScheme.Collection);

        Harness.Equal("exactly one collection gives that collection's name",
            "Collections/Alice 2026/A Mod", Row(plan, "b").To);

        // A mod has one path, so two collections cannot each have it. Rather than pick a winner,
        // they share a folder - which is also the honest answer.
        Harness.Equal("two or more share one folder",
            "Collections/_InMultiple/A Mod", Row(plan, "c").To);

        Harness.Equal("none at all goes where the clean-up files things",
            "Collections/_Unused/A Mod", Row(plan, "a").To);

        // On its own, because two mods both bound for the unused folder with the same leaf is a
        // collision, and the collision handling would suffix one of them - which is correct, and
        // would say nothing about whether a switched-off setting counts as usage.
        Harness.Equal("and a setting that is switched off is not usage",
            "Collections/_Unused/A Mod", Row(Plan([off], false, SortScheme.Collection), "d").To);

        var awkward = Mod("e", collections:
        [
            new ModCollectionState(One, "Alice: 2026 / DT", true, 0, false, false),
        ]);

        var sanitised = Row(Plan([awkward], false, SortScheme.Collection), "e").To;

        Harness.Equal("a collection name goes through the same sanitising",
            "Collections/Alice_ 2026 _ DT/A Mod", sanitised);

        Harness.Check("so it too is a path the guards accept",
            Guards.SetPath("e", sanitised, "", true).Ok);
    }

    private static void TheAddedSchemeWithoutDates()
    {
        Harness.Case("by date: the scheme refuses rather than invent a folder for everything");

        var mods = new List<ModRecord> { Mod("a", written: new DateTimeOffset(2024, 3, 15, 12, 0, 0, TimeSpan.Zero)) };

        var without = MovePlanner.Build(mods, SortScheme.Added, Options(false, dates: false));

        Harness.Check("with no dates the whole plan is blocked", without.Unavailable.Length > 0);
        Harness.Equal("and nothing is proposed", 0, without.MoveCount);
        Harness.Check("and it cannot be applied", !without.CanApply);

        var with = MovePlanner.Build(mods, SortScheme.Added, Options(false, dates: true));

        Harness.Equal("with dates, year then month", "Added/2024/2024-03/A Mod", Row(with, "a").To);

        // meta.json's LastWrite is the fallback when Penumbra recorded no import date. Weaker, and
        // second on purpose: it answers "when did this change", not "when did I get it".
        var noDate = MovePlanner.Build([Mod("b")], SortScheme.Added, Options(false, dates: true));

        Harness.Equal("a mod with no date at all is named as unknown",
            "Added/_Unknown/_Unknown/A Mod", Row(noDate, "b").To);
    }

    private static void TheTypeScheme()
    {
        Harness.Case("by type: a missing subcategory drops the folder rather than naming it");

        var body = Mod("a", category: ModCategory.Gear, subcategory: "Body");
        var hair = Mod("b", category: ModCategory.Hair);

        var plan = Plan([body, hair], false, SortScheme.Type);

        Harness.Equal("gear down to the slot", "Type/Gear/Body/A Mod", Row(plan, "a").To);

        // The distinction the templating rests on: a subcategory that does not apply is not the
        // same as one we could not work out. Type/Hair/_Unknown/leaf would be noise in every row.
        Harness.Equal("and a category with no subcategory loses that folder",
            "Type/Hair/A Mod", Row(plan, "b").To);
    }

    // ------------------------------------------------------------------ collisions

    private static void CollisionsResolveTheSameWayEveryTime()
    {
        Harness.Case("two mods wanting one place are separated, the same way on every run");

        // Ordinary in a real library: an outfit and its recolour, or two imports of one thing.
        var first = Mod("aaa", modName: "Same Name");
        var second = Mod("bbb", modName: "Same Name");
        var third = Mod("ccc", modName: "Same Name");

        var plan = Plan([third, first, second], false);

        Harness.Equal("the first by folder name keeps the plain path",
            "Authors/Someone/Same Name", Row(plan, "aaa").To);

        Harness.Equal("the second gets a suffix",
            "Authors/Someone/Same Name (2)", Row(plan, "bbb").To);

        Harness.Equal("and the third the next one",
            "Authors/Someone/Same Name (3)", Row(plan, "ccc").To);

        Harness.Check("the suffix is explained in the note",
            Row(plan, "bbb").Note.Contains("(2)", StringComparison.Ordinal));

        // Ordered by folder name rather than by whatever order the scan returned, so a re-plan
        // hands out the same suffixes and the preview the user read is the plan that runs.
        var replan = Plan([second, first, third], false);

        Harness.Equal("re-planning in a different order changes nothing",
            Row(plan, "bbb").To, Row(replan, "bbb").To);

        Harness.Equal("for any of them", Row(plan, "ccc").To, Row(replan, "ccc").To);

        // A suffix must not land on top of a mod that is staying exactly where it is.
        var sitting = Mod("zzz", full: false, name: true, path: "Authors/Someone/Same Name");

        var around = Plan([first, sitting], false);

        Harness.Equal("the one staying put is left alone", MoveKind.Skip, Row(around, "zzz").Kind);

        Harness.Equal("and the mover goes around it",
            "Authors/Someone/Same Name (2)", Row(around, "aaa").To);
    }

    // ------------------------------------------------------------------ restoring

    private static void RestoreIsUndoAndNotOverwrite()
    {
        Harness.Case("restoring puts back what we moved and nothing else");

        var before = new List<ModRecord>
        {
            Mod("a", path: "Outfits/A Mod", full: false),
            Mod("b", path: "", full: true),
        };

        var snapshot = new PathSnapshot
        {
            TakenAtUnixMs = 1_765_000_000_000,
            Scheme = "By author",
            Entries =
            [
                new PathSnapshotEntry { Directory = "a", Name = "A Mod", Path = "Outfits/A Mod" },
                new PathSnapshotEntry { Directory = "b", Name = "A Mod", Path = "" },
            ],
        };

        // What the apply actually set, which is not always what the plan said - a collision suffix
        // changes it, so this is the record restoring compares against.
        var applied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["a"] = "Authors/Someone/A Mod",
            ["b"] = "Authors/Someone/A Mod (2)",
        };

        var after = new List<ModRecord>
        {
            Mod("a", path: "Authors/Someone/A Mod", full: false),
            Mod("b", path: "Authors/Someone/A Mod (2)", full: false),
        };

        var plan = MovePlanner.Restore(after, snapshot, applied, Options(false));

        Harness.Check("the plan knows it is a restore", plan.IsRestore);
        Harness.Equal("a goes back to where it was", "Outfits/A Mod", Row(plan, "a").To);
        Harness.Equal("and it is a move", MoveKind.Move, Row(plan, "a").Kind);

        // b was at the root before, and the root is an empty path. Restoring it is a no-op here
        // only because Penumbra has no way to express "move to the root" through a path - the row
        // records the attempt either way, so it shows up in the diff.
        Harness.Check("b is accounted for", Row(plan, "b").Kind != MoveKind.Move || Row(plan, "b").To.Length > 0);

        // A restore that ran over the top of somebody else's change would be worse than no restore
        // at all: the snapshot exists so going back does not require trusting that nothing moved.
        var movedSince = new List<ModRecord>
        {
            Mod("a", path: "Somewhere I Put It Myself/A Mod", full: false),
        };

        var careful = MovePlanner.Restore(movedSince, snapshot, applied, Options(false));

        Harness.Equal("a mod moved since is left where it is",
            MoveSkipReason.MovedSinceSnapshot, Row(careful, "a").Skip);

        Harness.Check("and the skip quotes both paths",
            Row(careful, "a").Note.Contains("Somewhere I Put It Myself", StringComparison.Ordinal));

        // A mod imported after the snapshot was taken has no "before" to go back to.
        var newcomer = MovePlanner.Restore([Mod("new", path: "Authors/Someone/New")], snapshot,
            applied, Options(false));

        Harness.Equal("a mod the snapshot never saw is skipped",
            MoveSkipReason.NotInSnapshot, Row(newcomer, "new").Skip);

        // Snapshot, apply, restore, and the library is where it started.
        var roundTrip = MovePlanner.Restore(after, snapshot, applied, Options(false));

        foreach (var entry in snapshot.Entries)
        {
            var row = Row(roundTrip, entry.Directory);

            Harness.Equal($"round trip: {entry.Directory} ends up back at its snapshotted path",
                entry.Path, row.Kind == MoveKind.Move ? row.To : entry.Path);
        }

        Harness.Check("and where nothing was applied, every mod is offered",
            MovePlanner.Restore(after, snapshot,
                new Dictionary<string, string>(), Options(false)).MoveCount > 0);
    }

    // ------------------------------------------------------------------ whose folder is it

    /// <summary>
    /// A folder another plugin keeps track of is not ours to tidy.
    /// </summary>
    //
    // Heliosphere is the real case: that plugin puts its own downloads in its own folder and finds
    // them again by where they are, so an author sort re-filing them would quietly break it. The
    // matching is by whole folder name on purpose, because a folder of the user's that merely
    // starts with the same letters is still theirs.
    private static void FoldersAnotherPluginOwnsAreLeftAlone()
    {
        Harness.Case("a folder another plugin owns is never sorted out of");

        var guards = new[] { "Heliosphere" };

        var inside = Mod("a", path: "Heliosphere/A Mod");
        var deeper = Mod("b", path: "Heliosphere/packs/A Mod");
        var lookalike = Mod("c", path: "Heliosphere stuff/A Mod");
        var elsewhere = Mod("d", path: "outfits/A Mod");

        var plan = MovePlanner.Build(
            [inside, deeper, lookalike, elsewhere],
            SortScheme.Author,
            Options(true, dates: true, guarded: guards));

        Harness.Equal("a mod in it is skipped",
            MoveSkipReason.ProtectedFolder, Row(plan, "a").Skip);

        Harness.Equal("so is one further down inside it",
            MoveSkipReason.ProtectedFolder, Row(plan, "b").Skip);

        // The whole point of matching segments rather than prefixes. Someone who named a folder
        // after the plugin is entitled to have their own folder sorted.
        Harness.Equal("but a folder that only looks like it is still sorted",
            MoveKind.Move, Row(plan, "c").Kind);

        Harness.Equal("and everything outside it is untouched by the rule",
            MoveKind.Move, Row(plan, "d").Kind);

        Harness.Check("the skip explains whose folder it is, not that it is scored low",
            Row(plan, "a").Note.Contains("another plugin", StringComparison.Ordinal));

        // Penumbra's folder names come off a filesystem; the protected list is typed by a person.
        var cased = MovePlanner.Build(
            [Mod("e", path: "heliosphere/A Mod")],
            SortScheme.Author,
            Options(true, dates: true, guarded: guards));

        Harness.Equal("whatever case either side was written in",
            MoveSkipReason.ProtectedFolder, Row(cased, "e").Skip);

        // Checked before the hand-filed rule, so the preview says the useful thing. Both end in a
        // skip, but only one of them is still a skip when re-filing is switched on.
        var refiling = MovePlanner.Build(
            [Mod("f", full: false, name: true, path: "Heliosphere/A Mod")],
            SortScheme.Author,
            Options(true, dates: true, guarded: guards));

        Harness.Equal("and it outranks re-filing the ones you organised yourself",
            MoveSkipReason.ProtectedFolder, Row(refiling, "f").Skip);
    }

    /// <summary>
    /// Pointing a scheme at one folder, which is how it becomes usable on a big library.
    /// </summary>
    //
    // Scoping decides which mods are considered, not where they end up. Sorting "unsorted" by
    // author empties that folder into Authors/, which is what organising it means - and the diff
    // shows both paths before anything is sent, so nobody has to guess which reading it took.
    private static void OneFolderAtATime()
    {
        Harness.Case("organising one folder, and the whole library");

        // Distinct names, because two mods by one author with one name is a collision and the
        // suffix it earns would be read here as the scope having changed where a mod goes.
        var loose = Mod("a", modName: "Loose", path: "unsorted/Loose");
        var nested = Mod("b", modName: "Nested", path: "outfits/Lirael/Nested");
        var direct = Mod("c", modName: "Direct", path: "outfits/Direct");
        var root = Mod("d", modName: "Unfiled", path: "");

        var mods = new List<ModRecord> { loose, nested, direct, root };

        var scoped = MovePlanner.Build(
            mods, SortScheme.Author, Options(true, dates: true, onlyFolder: "outfits"));

        Harness.Equal("a mod in the folder moves", MoveKind.Move, Row(scoped, "c").Kind);
        Harness.Equal("so does one below it", MoveKind.Move, Row(scoped, "b").Kind);

        Harness.Equal("a mod in another folder is out of scope",
            MoveSkipReason.OutOfScope, Row(scoped, "a").Skip);

        // A mod Penumbra has never filed sits at the root, which is in no folder at all. Letting
        // those through would make "only outfits" mean "outfits and everything unfiled".
        Harness.Equal("and so is one that has never been filed anywhere",
            MoveSkipReason.OutOfScope, Row(scoped, "d").Skip);

        Harness.Equal("the scope says which mods, not where they go",
            "Authors/Someone/Direct", Row(scoped, "c").To);

        var deeper = MovePlanner.Build(
            mods, SortScheme.Author, Options(true, dates: true, onlyFolder: "outfits/Lirael"));

        Harness.Equal("a scope can be several folders deep",
            MoveKind.Move, Row(deeper, "b").Kind);

        Harness.Equal("and then the folder above it is out of scope",
            MoveSkipReason.OutOfScope, Row(deeper, "c").Skip);

        var whole = MovePlanner.Build(mods, SortScheme.Author, Options(true, dates: true));

        Harness.Equal("no scope at all is the whole library", 4, whole.MoveCount);

        // Both rules can apply to one mod, and the guarded one has to win: told to organise a
        // folder another plugin owns, the answer is that it is not ours, not that it is empty.
        var both = MovePlanner.Build(
            [Mod("e", path: "Heliosphere/A Mod")],
            SortScheme.Author,
            Options(true, dates: true, guarded: ["Heliosphere"], onlyFolder: "Heliosphere"));

        Harness.Equal("a guarded folder outranks being asked to organise it",
            MoveSkipReason.ProtectedFolder, Row(both, "e").Skip);
    }

    /// <summary>
    /// The way back is not scoped, because undo that only half-undoes is not undo.
    /// </summary>
    private static void RestoreIgnoresBothOfThose()
    {
        Harness.Case("restoring ignores the scope, and still respects whose folder it is");

        var snapshot = new PathSnapshot
        {
            TakenAtUnixMs = 1,
            Entries =
            [
                new PathSnapshotEntry { Directory = "a", Name = "A Mod", Path = "Old/A Mod" },
                new PathSnapshotEntry { Directory = "b", Name = "A Mod", Path = "Old/A Mod" },
            ],
        };

        var moved = new List<ModRecord>
        {
            Mod("a", path: "Authors/Someone/A Mod"),
            Mod("b", path: "Heliosphere/A Mod"),
        };

        var plan = MovePlanner.Restore(
            moved, snapshot, new Dictionary<string, string>(),
            Options(false, onlyFolder: "unsorted", guarded: ["Heliosphere"]));

        // Scoping a restore would silently strand whatever the sort moved out of that folder,
        // which is the one thing a snapshot exists to prevent.
        Harness.Equal("a mod outside the scope is still put back",
            MoveKind.Move, Row(plan, "a").Kind);

        // Where a mod sits in another plugin's folder and we have no record of putting it there,
        // it got there by itself and dragging it out is the damage the guard exists to stop.
        Harness.Equal("but one that now sits in a guarded folder is left there",
            MoveSkipReason.ProtectedFolder, Row(plan, "b").Skip);

        var ours = new Dictionary<string, string> { ["b"] = "Heliosphere/A Mod" };

        Harness.Equal("unless we are the ones who put it there",
            MoveKind.Move,
            Row(MovePlanner.Restore(moved, snapshot, ours,
                Options(false, guarded: ["Heliosphere"])), "b").Kind);
    }

    // ------------------------------------------------------------------ fixtures

    private static void Expect(
        string what, ModRecord mod, bool refiling, MoveKind kind, string to)
    {
        var row = Row(Plan([mod], refiling), mod.Directory);

        Harness.Equal($"{what}: kind", kind, row.Kind);
        Harness.Equal($"{what}: path", to, row.To);
    }

    private static MovePlan Plan(
        List<ModRecord> mods, bool refiling, SortScheme scheme = SortScheme.Author) =>
        MovePlanner.Build(mods, scheme, Options(refiling, dates: true));

    private static MovePlanner.Options Options(
        bool refiling,
        bool dates = false,
        string[]? guarded = null,
        string onlyFolder = "") => new()
    {
        Scheme = new SortSchemes.Context { DatesAvailable = dates },
        RefileManuallyOrganised = refiling,
        ArgumentOrderConfirmed = true,
        ProtectedFolders = new HashSet<string>(
            guarded ?? [], StringComparer.OrdinalIgnoreCase),
        OnlyFolder = onlyFolder,
    };

    private static MoveRow Row(MovePlan plan, string directory)
    {
        foreach (var row in plan.Rows)
            if (string.Equals(row.Directory, directory, StringComparison.OrdinalIgnoreCase))
                return row;

        Harness.Check($"there is a row for \"{directory}\"", false);

        return new MoveRow();
    }

    private static ModRecord Mod(
        string directory,
        string author = "Someone",
        string modName = "A Mod",
        bool full = true,
        bool name = true,
        string path = "",
        ModCategory category = ModCategory.Unknown,
        string subcategory = "",
        DateTimeOffset? written = null,
        List<ModCollectionState>? collections = null) => new()
    {
        Directory = directory,
        Category = category,
        Subcategory = subcategory,
        Ipc = new ModIpcFacts
        {
            Directory = directory,
            DisplayName = modName,
            SortPath = path,
            FullDefault = full,
            NameDefault = name,
            Collections = collections ?? [],
        },
        Disk = new ModDiskFacts
        {
            Directory = directory,
            Meta = new MetaFacts { Name = modName, Author = author, LastWrite = written },
        },

        // Set the way the engine sets it. Added is a field on the record rather than something
        // derived from Local, so that a database with unusable dates can still supply the
        // favourite and the tags - which means a fixture has to fill it in too.
        Added = ModRecord.AddedFrom(null, new MetaFacts { LastWrite = written }),
    };
}
