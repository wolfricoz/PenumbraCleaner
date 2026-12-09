using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;

namespace ThoseDamnMods.Tests;

/// <summary>The three detectors, the tiering that pays for them, and the version comparison.</summary>
//
// Two things here are not ordinary unit tests and are the reason this file is worth its length.
//
// The hashers arrive as counting doubles, so "a mod alone in its group is never hashed" is checked
// rather than asserted in a comment - and that invariant is the whole economics of scanning 144 GB.
//
// The inverted index is cross-checked against a brute-force pairwise sweep over 200 mods. The index
// exists purely to avoid 40,000 set comparisons; the only way to know it computes the same answer
// is to compute that answer the slow way and compare.
public static class DuplicateTests
{
    public static void Run()
    {
        IdenticalModsGroup();
        NothingAloneIsEverHashed();
        OptionsAndMetadataArePartOfIdentity();
        TheSizeTierRejectsBeforeAnythingIsRead();
        AMotPartlyReadIsLeftOut();
        VersionsCompareTheWayPeopleMeanThem();
        NamesAndAuthorsCollapseSensibly();
        SupersededVersionsAreFound();
        CoverageFindsOnlyProperSubsets();
        TheIndexAgreesWithBruteForce();
        CacheStampsMoveWhenTheyShould();
    }

    // ------------------------------------------------------------------ detector one

    private static void IdenticalModsGroup()
    {
        Harness.Case("two mods with the same files, byte for byte");

        var a = Mod("aaa", files: [("chara/a.tex", "a.tex", 100)]);
        var b = Mod("bbb", files: [("chara/a.tex", "copy.tex", 100)]);

        var groups = DuplicateFinder.Identical([a, b], Same, Same);

        Harness.Equal("one group", 1, groups.Count);
        Harness.Equal("holding both", 2, groups[0].Members.Count);
        Harness.Equal("content is what was compared",
            ContentConfidence.SameContent, groups[0].Confidence);

        // The file inside the mod has a different name in each. That is not part of identity: what
        // matters is which game path is replaced and with what bytes.
        Harness.Check("a differently named file inside the mod is not a difference",
            groups[0].Members.Count == 2);

        var differing = DuplicateFinder.Identical([a, b], Same, PerDirectory);

        Harness.Equal("but different content splits them at the last tier", 0, differing.Count);
    }

    /// <summary>
    /// The economics of the whole feature, as a test.
    /// </summary>
    //
    // 854 mods and 47,000 files cannot be hashed to answer "is anything here a copy". They do not
    // need to be: a mod that shares its file set with nothing else is alone in its tier-one group
    // and is never opened. If that ever stopped being true, scanning would go from seconds to
    // minutes and the feature would simply get switched off, so it is checked rather than hoped.
    private static void NothingAloneIsEverHashed()
    {
        Harness.Case("a mod that is alone in its group is never opened");

        var mods = new List<ModRecord>
        {
            Mod("alone1", files: [("chara/one.tex", "one.tex", 10)]),
            Mod("alone2", files: [("chara/two.tex", "two.tex", 20)]),
            Mod("alone3", files: [("chara/three.tex", "three.tex", 30)]),
            Mod("pair1", files: [("chara/same.tex", "x.tex", 40)]),
            Mod("pair2", files: [("chara/same.tex", "y.tex", 40)]),
        };

        var asked = new List<string>();

        DuplicateFinder.Identical(mods, Counting(asked), Counting(asked));

        Harness.Check("the three lonely mods were never asked about",
            !asked.Contains("alone1") && !asked.Contains("alone2") && !asked.Contains("alone3"));

        Harness.Check("and the pair was", asked.Contains("pair1") && asked.Contains("pair2"));

        // Twice each: once for the quick tier, once for the full one. Not four times - the engine
        // memoises - but the point here is that the count is bounded and tiny.
        Harness.Equal("four questions in total for five mods", 4, asked.Count);
    }

    private static void OptionsAndMetadataArePartOfIdentity()
    {
        Harness.Case("identity spans every option and every metadata edit");

        var plain = Mod("plain", files: [("chara/a.tex", "a.tex", 100)]);

        var withOption = Mod("withopt",
            files: [("chara/a.tex", "a.tex", 100)],
            options: [("Colour", "Red", "chara/red.tex", "red.tex", 50)]);

        Harness.Equal("the same default files but an extra option is not the same mod",
            0, DuplicateFinder.Identical([plain, withOption], Same, Same).Count);

        // Two mods with identical textures and different EQDP edits are different mods, and calling
        // them duplicates would have somebody delete the one doing the real work.
        var metaA = Mod("metaa", files: [("chara/a.tex", "a.tex", 100)], manipulations: ("eqdp-1", 3));
        var metaB = Mod("metab", files: [("chara/a.tex", "a.tex", 100)], manipulations: ("eqdp-2", 3));

        Harness.Equal("nor is the same texture with different metadata edits",
            0, DuplicateFinder.Identical([metaA, metaB], Same, Same).Count);

        var metaC = Mod("metac", files: [("chara/a.tex", "a.tex", 100)], manipulations: ("eqdp-1", 3));

        Harness.Equal("while the same metadata edits do group",
            1, DuplicateFinder.Identical([metaA, metaC], Same, Same).Count);

        // A mod with no files at all, only metadata, is still a mod with an identity.
        var onlyMetaA = Mod("om1", manipulations: ("eqp-7", 1));
        var onlyMetaB = Mod("om2", manipulations: ("eqp-7", 1));

        Harness.Equal("a mod that is nothing but metadata can still be a duplicate",
            1, DuplicateFinder.Identical([onlyMetaA, onlyMetaB], Same, Same).Count);

        // A swap is a change to a game path, so it counts too.
        var swapA = Mod("sw1", swaps: [("chara/a.mdl", "chara/b.mdl")]);
        var swapB = Mod("sw2", swaps: [("chara/a.mdl", "chara/c.mdl")]);

        Harness.Equal("two mods swapping the same path to different places are not the same",
            0, DuplicateFinder.Identical([swapA, swapB], Same, Same).Count);
    }

    private static void TheSizeTierRejectsBeforeAnythingIsRead()
    {
        Harness.Case("different sizes settle it without opening a file");

        var a = Mod("aaa", files: [("chara/a.tex", "a.tex", 100)]);
        var b = Mod("bbb", files: [("chara/a.tex", "a.tex", 101)]);

        var asked = new List<string>();

        var groups = DuplicateFinder.Identical([a, b], Counting(asked), Counting(asked));

        Harness.Equal("not a group", 0, groups.Count);
        Harness.Equal("and nothing was read at all", 0, asked.Count);

        // A zero-byte file and no file at all are different things, and the vector keeps them
        // apart: the first is 0, the second is -1.
        var empty = Mod("empty", files: [("chara/a.tex", "a.tex", 0)]);
        var swap = Mod("swap", swaps: [("chara/a.tex", "chara/a.tex")]);

        Harness.Check("a zero-byte file and a swap do not share a size vector",
            DuplicateFinder.SizeVector(empty.Disk) != DuplicateFinder.SizeVector(swap.Disk));

        Harness.Check("and the same mod twice always does",
            DuplicateFinder.SizeVector(a.Disk)
            == DuplicateFinder.SizeVector(Mod("ccc", files: [("chara/a.tex", "z.tex", 100)]).Disk));
    }

    private static void AMotPartlyReadIsLeftOut()
    {
        Harness.Case("a mod we could not read fully is excluded from both sides");

        var good = Mod("good", files: [("chara/a.tex", "a.tex", 100)]);

        var partial = Mod("partial", files: [("chara/a.tex", "a.tex", 100)],
            completeness: Completeness.PartiallyRead);

        // Not knowing a mod's whole file set means it can neither be called a copy of something nor
        // be called the thing that covers something else. Both directions, not just one.
        Harness.Equal("it is not offered as a duplicate",
            0, DuplicateFinder.Identical([good, partial], Same, Same).Count);

        Harness.Equal("nor does it appear as a candidate at all",
            0, DuplicateFinder.Candidates([good, partial]).Count);

        var unreadable = Mod("bad", files: [("chara/a.tex", "a.tex", 100)],
            completeness: Completeness.Unreadable);

        Harness.Equal("and the same for one that would not read at all",
            0, DuplicateFinder.Identical([good, unreadable], Same, Same).Count);
    }

    // ------------------------------------------------------------------ versions

    private static void VersionsCompareTheWayPeopleMeanThem()
    {
        Harness.Case("version numbers, read the way their authors meant them");

        // The one that a decimal comparison gets backwards, and getting it backwards would offer
        // to delete the newer mod.
        Harness.Check("1.2 is older than 1.10", Older("1.2", "1.10"));
        Harness.Check("1.2 is older than 1.2.1", Older("1.2", "1.2.1"));
        Harness.Check("1.9 is older than 2.0", Older("1.9", "2.0"));

        Harness.Check("v1.0 and 1.0.0 are the same version",
            VersionNumber.Parse("v1.0").CompareTo(VersionNumber.Parse("1.0.0")) == 0);

        Harness.Check("as are 1 and 1.0.0.0",
            VersionNumber.Parse("1").CompareTo(VersionNumber.Parse("1.0.0.0")) == 0);

        Harness.Check("and \"Version 2.1\" reads as 2.1",
            VersionNumber.Parse("Version 2.1").CompareTo(VersionNumber.Parse("2.1")) == 0);

        Harness.Equal("which prints back cleanly", "2.1", VersionNumber.Parse("v2.1").ToString());

        // Unparseable sorts below parseable, deliberately: the highest version becomes the keeper,
        // and promoting something nobody could read to keeper is guessing with somebody's files.
        Harness.Check("something unreadable sorts below a real version",
            Older("who knows", "1.0"));

        Harness.Check("an empty version too", Older("", "0.1"));

        Harness.Check("and nothing at all is not parsed", !VersionNumber.Parse(null).Parsed);

        // A date stamp is not a version, and parsing it into an int would overflow.
        Harness.Check("a long build stamp is not read as a version",
            !VersionNumber.Parse("20261207123045").Parsed);

        Harness.Check("equal versions are equal, array or not",
            VersionNumber.Parse("1.0").Equals(VersionNumber.Parse("1.0.0")));

        Harness.Equal("and hash the same", VersionNumber.Parse("1.0").GetHashCode(),
            VersionNumber.Parse("1.0.0").GetHashCode());
    }

    private static void NamesAndAuthorsCollapseSensibly()
    {
        Harness.Case("names and authors, normalised");

        Harness.Equal("a trailing version comes off the name",
            DuplicateFinder.NormaliseName("My Mod"), DuplicateFinder.NormaliseName("My Mod v1.2"));

        Harness.Equal("in brackets too",
            DuplicateFinder.NormaliseName("My Mod"), DuplicateFinder.NormaliseName("My Mod (1.2)"));

        Harness.Equal("after a dash too",
            DuplicateFinder.NormaliseName("My Mod"), DuplicateFinder.NormaliseName("My Mod - 1.2"));

        Harness.Equal("and bare",
            DuplicateFinder.NormaliseName("My Mod"), DuplicateFinder.NormaliseName("My Mod 1.2.3"));

        Harness.Equal("case and punctuation are ignored",
            DuplicateFinder.NormaliseName("my-mod"), DuplicateFinder.NormaliseName("My Mod"));

        // A name that is only a number is a name, not a version with nothing in front of it.
        Harness.Check("a name that is nothing but a number survives",
            DuplicateFinder.NormaliseName("1.2").Length > 0);

        Harness.Equal("whitespace in an author collapses",
            DuplicateFinder.NormaliseAuthor("Apple  nzo"),
            DuplicateFinder.NormaliseAuthor(" apple nzo "));

        // The distinction that matters: nobody credited is not the same as credited "Unknown".
        Harness.Equal("a blank author normalises to nothing", "",
            DuplicateFinder.NormaliseAuthor("   "));

        Harness.Check("while the literal author Unknown is a real author",
            DuplicateFinder.NormaliseAuthor("Unknown").Length > 0);
    }

    private static void SupersededVersionsAreFound()
    {
        Harness.Case("the same mod at two versions");

        var old = Mod("old", name: "My Mod", author: "Someone", version: "1.0",
            files: [("chara/a.tex", "a.tex", 10)]);

        var recent = Mod("new", name: "My Mod v1.2", author: "Someone", version: "1.2",
            files: [("chara/b.tex", "b.tex", 20)]);

        var groups = DuplicateFinder.Superseded([old, recent]);

        Harness.Equal("one family", 1, groups.Count);
        Harness.Equal("the newer one is kept", "new", groups[0].Members[0].Directory);
        Harness.Check("and the older one is offered", groups[0].Members[1].Selected);
        Harness.Equal("on labels alone, which the card says",
            ContentConfidence.NotHashed, groups[0].Confidence);

        // Every mod nobody credited would otherwise become one enormous family.
        var blankA = Mod("b1", name: "Thing", author: "", version: "1.0");
        var blankB = Mod("b2", name: "Thing", author: "", version: "2.0");

        Harness.Equal("a blank author never groups", 0, DuplicateFinder.Superseded([blankA, blankB]).Count);

        var unknownA = Mod("u1", name: "Thing", author: "Unknown", version: "1.0");
        var unknownB = Mod("u2", name: "Thing", author: "Unknown", version: "2.0");

        Harness.Equal("while the literal author Unknown does",
            1, DuplicateFinder.Superseded([unknownA, unknownB]).Count);

        // Two copies at one version are the first detector's business, and it compares bytes.
        var sameA = Mod("s1", name: "Thing", author: "Someone", version: "1.0");
        var sameB = Mod("s2", name: "Thing", author: "Someone", version: "1.0");

        Harness.Equal("one version among them is not a version problem",
            0, DuplicateFinder.Superseded([sameA, sameB]).Count);

        // The case to show and not act on: the old one is what is being worn.
        var wornOld = Mod("wold", name: "My Mod", author: "Someone", version: "1.0",
            files: [("chara/a.tex", "a.tex", 10)], enabledIn: 1);

        var ignoredNew = Mod("wnew", name: "My Mod", author: "Someone", version: "2.0",
            files: [("chara/b.tex", "b.tex", 20)]);

        var careful = DuplicateFinder.Superseded([wornOld, ignoredNew]);

        Harness.Equal("the newer one is still the suggested keeper",
            "wnew", careful[0].Members[0].Directory);

        Harness.Check("but nothing is pre-selected when the old one is the one in use",
            careful[0].SelectedCount == 0);

        Harness.Check("and the card says why",
            careful[0].Why.Contains("on purpose", StringComparison.Ordinal));

        // A version nobody could read must never win the keeper slot.
        var unreadable = Mod("ur", name: "My Mod", author: "Someone", version: "who knows",
            files: [("chara/c.tex", "c.tex", 30)]);

        var mixed = DuplicateFinder.Superseded([unreadable, recent, old]);

        Harness.Equal("an unreadable version is never the keeper",
            "new", mixed[0].Members[0].Directory);
    }

    // ------------------------------------------------------------------ detector three

    private static void CoverageFindsOnlyProperSubsets()
    {
        Harness.Case("covered by something switched on — and only when properly covered");

        var big = Mod("big", enabledIn: 1,
            files: [("chara/a.tex", "a.tex", 10), ("chara/b.tex", "b.tex", 20)]);

        var small = Mod("small", usage: UnusedTier.DisabledEverywhere,
            files: [("chara/a.tex", "a.tex", 10)]);

        var groups = DuplicateFinder.Redundant([big, small]);

        Harness.Equal("the subset is flagged", 1, groups.Count);
        Harness.Equal("with the enabled one kept", "big", groups[0].Members[0].Directory);
        Harness.Equal("and the covered one offered", "small", groups[0].Members[1].Directory);
        Harness.Check("pre-selected, since the shared file is the same size",
            groups[0].Members[1].Selected);

        var equal = Mod("equal", usage: UnusedTier.DisabledEverywhere,
            files: [("chara/a.tex", "a.tex", 10), ("chara/b.tex", "b.tex", 20)]);

        Harness.Equal("an equal set is not covered — that is the first detector's job",
            0, DuplicateFinder.Redundant([big, equal]).Count);

        var bigger = Mod("bigger", usage: UnusedTier.DisabledEverywhere,
            files:
            [
                ("chara/a.tex", "a.tex", 10), ("chara/b.tex", "b.tex", 20),
                ("chara/c.tex", "c.tex", 30),
            ]);

        Harness.Equal("a superset is not covered by its subset",
            0, DuplicateFinder.Redundant([big, bigger]).Count);

        var empty = Mod("empty", usage: UnusedTier.DisabledEverywhere);

        Harness.Equal("a mod that changes nothing is never covered",
            0, DuplicateFinder.Redundant([big, empty]).Count);

        // The one that stops this becoming "delete everything you are not wearing": the covering
        // mod has to be in use, or all we have found is two mods nobody uses.
        var bigOff = Mod("bigoff", usage: UnusedTier.DisabledEverywhere,
            files: [("chara/a.tex", "a.tex", 10), ("chara/b.tex", "b.tex", 20)]);

        Harness.Equal("being covered by something also switched off proves nothing",
            0, DuplicateFinder.Redundant([bigOff, small]).Count);

        var inUse = Mod("inuse", enabledIn: 2, files: [("chara/a.tex", "a.tex", 10)]);

        Harness.Equal("and a mod in use is never the redundant one",
            0, DuplicateFinder.Redundant([big, inUse]).Count);

        // Different sizes prove different bytes, so the row is shown and never pre-selected.
        var differing = Mod("diff", usage: UnusedTier.DisabledEverywhere,
            files: [("chara/a.tex", "a.tex", 999)]);

        var careful = DuplicateFinder.Redundant([big, differing]);

        Harness.Equal("a covered mod whose shared file differs in size is still shown",
            1, careful.Count);

        Harness.Equal("but marked as different content",
            ContentConfidence.DifferentContent, careful[0].Confidence);

        Harness.Check("and not pre-selected", !careful[0].Members[1].Selected);
    }

    /// <summary>
    /// The inverted index against a brute-force pairwise sweep, over 200 mods.
    /// </summary>
    //
    // The index exists only to avoid 40,000 set comparisons. Whether it is fast is obvious; whether
    // it computes the same answer is not, and the only way to know is to compute that answer the
    // slow way and compare every verdict.
    private static void TheIndexAgreesWithBruteForce()
    {
        Harness.Case("the inverted index agrees with a pairwise sweep over 200 mods");

        var mods = new List<ModRecord>(200);
        var random = new Random(20261207);

        for (var i = 0; i < 200; i++)
        {
            var count = 1 + random.Next(6);
            var files = new List<(string, string, long)>();
            var used = new HashSet<int>();

            for (var f = 0; f < count; f++)
            {
                // A small pool of paths, so subsets and supersets actually occur.
                var which = random.Next(14);

                if (!used.Add(which)) continue;

                files.Add(($"chara/p{which}.tex", $"p{which}.tex", 10 + which));
            }

            var enabled = random.Next(3) == 0;

            mods.Add(Mod($"mod{i:D3}",
                files: [.. files],
                enabledIn: enabled ? 1 : 0,
                usage: enabled ? UnusedTier.Used : UnusedTier.DisabledEverywhere));
        }

        var fast = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var group in DuplicateFinder.Redundant(mods))
            fast.Add(group.Members[1].Directory);

        var slow = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var candidate in mods)
        {
            if (candidate.Usage != UnusedTier.DisabledEverywhere) continue;
            if (candidate.Disk.GamePaths.Count == 0) continue;

            foreach (var other in mods)
            {
                if (ReferenceEquals(other, candidate)) continue;
                if (other.EnabledInCount == 0) continue;
                if (other.Disk.GamePaths.Count <= candidate.Disk.GamePaths.Count) continue;

                var covered = true;

                foreach (var path in candidate.Disk.GamePaths)
                    if (!other.Disk.GamePaths.Contains(path)) covered = false;

                if (!covered) continue;

                slow.Add(candidate.Directory);
                break;
            }
        }

        Harness.Check($"the fixture is worth running ({slow.Count} covered of 200)", slow.Count > 3);

        Harness.Equal("the same number of verdicts", slow.Count, fast.Count);

        Harness.Equal("and the same mods, exactly",
            string.Join(",", slow), string.Join(",", fast));
    }

    // ------------------------------------------------------------------ the cache stamp

    private static void CacheStampsMoveWhenTheyShould()
    {
        Harness.Case("a cached digest is trusted only while the mod looks the same");

        var stamp = new CacheStamp(1000, 500, 3, 9999, 7000);

        Harness.Check("the same five numbers match", stamp == new CacheStamp(1000, 500, 3, 9999, 7000));

        Harness.Check("an edited meta.json does not", stamp != new CacheStamp(1001, 500, 3, 9999, 7000));
        Harness.Check("nor a different meta length", stamp != new CacheStamp(1000, 501, 3, 9999, 7000));
        Harness.Check("nor a file added or removed", stamp != new CacheStamp(1000, 500, 4, 9999, 7000));
        Harness.Check("nor a change in total size", stamp != new CacheStamp(1000, 500, 3, 9998, 7000));

        // The one that catches an edit that happens to keep the size: a texture replaced with
        // another of identical length moves no counter but does move the newest write time.
        Harness.Check("nor a file rewritten at the same size",
            stamp != new CacheStamp(1000, 500, 3, 9999, 7001));

        // A mod whose meta.json could not even be stat'd must never match a stored stamp, or it
        // would be served a digest for a mod nobody has looked at.
        Harness.Check("a stamp from a mod we could not read is never trusted",
            new CacheStamp(0, 0, 0, 0, 0).IsEmpty);

        Harness.Check("while a real one is", !stamp.IsEmpty);
    }

    // ------------------------------------------------------------------ fixtures

    private static bool Older(string a, string b) =>
        VersionNumber.Parse(a).CompareTo(VersionNumber.Parse(b)) < 0;

    /// <summary>A hasher that says every mod is identical, so a tier can never split a group.</summary>
    private static ulong Same(ModRecord mod) => 1UL;

    /// <summary>A hasher that says every mod is different, so every group splits.</summary>
    private static ulong PerDirectory(ModRecord mod) => Digest.Of(mod.Directory);

    /// <summary>A hasher that records who it was asked about. The point of handing them in.</summary>
    private static Func<ModRecord, ulong> Counting(List<string> asked) => mod =>
    {
        asked.Add(mod.Directory);

        return 1UL;
    };

    private static ModRecord Mod(
        string directory,
        string name = "A Mod",
        string author = "Someone",
        string version = "",
        (string Game, string Relative, long Size)[]? files = null,
        (string Game, string To)[]? swaps = null,
        (string Group, string Option, string Game, string Relative, long Size)[]? options = null,
        (string Digest, int Count)? manipulations = null,
        Completeness completeness = Completeness.Complete,
        int enabledIn = 0,
        UnusedTier usage = UnusedTier.Used)
    {
        var containers = new List<ModContainer>();
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        var defaultFiles = new Dictionary<string, string>();
        var defaultSwaps = new Dictionary<string, string>();

        foreach (var file in files ?? [])
        {
            defaultFiles[file.Game] = file.Relative;
            sizes[file.Relative] = file.Size;
        }

        foreach (var swap in swaps ?? []) defaultSwaps[swap.Game] = swap.To;

        containers.Add(new ModContainer
        {
            Files = defaultFiles,
            FileSwaps = defaultSwaps,
            ManipulationDigest = manipulations?.Digest ?? "",
            ManipulationCount = manipulations?.Count ?? 0,
        });

        foreach (var option in options ?? [])
        {
            containers.Add(new ModContainer
            {
                GroupName = option.Group,
                OptionName = option.Option,
                Files = new Dictionary<string, string> { [option.Game] = option.Relative },
            });

            sizes[option.Relative] = option.Size;
        }

        var collections = new List<ModCollectionState>();

        for (var i = 0; i < enabledIn; i++)
            collections.Add(new ModCollectionState(
                Guid.NewGuid(), $"Collection {i}", true, 0, false, false));

        long total = 0;

        foreach (var size in sizes.Values) total += size;

        return new ModRecord
        {
            Directory = directory,
            Usage = usage,
            Ipc = new ModIpcFacts
            {
                Directory = directory,
                DisplayName = name,
                Collections = collections,
            },
            Disk = new ModDiskFacts
            {
                Directory = directory,
                Meta = new MetaFacts { Name = name, Author = author, Version = version },
                Containers = containers,
                GamePaths = GamePathSet.Collect(containers),
                FileSizes = sizes,
                SizeOnDisk = total,
                FileCount = sizes.Count,
                Completeness = completeness,
            },
        };
    }
}
