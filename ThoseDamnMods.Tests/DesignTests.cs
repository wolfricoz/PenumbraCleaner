using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;
using static ThoseDamnMods.Tests.Harness;

namespace ThoseDamnMods.Tests;

/// <summary>Checks the Glamourer design check: path parsing, verdicts, and which collection.</summary>
//
// The verdicts are the part worth testing hardest. The first version of this feature called every
// piece with any mod behind it a problem, which fired on 669 of 1,063 pieces in a real library and
// meant nothing. The four-way reading exists to separate "switched on here" from "switched on
// somewhere else" from "you own one but it is off", and a test per case is what keeps that
// distinction from quietly collapsing back into a boolean.
public static class DesignTests
{
    private static readonly Guid Live = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static void Run()
    {
        ReadsSetsOutOfPaths();
        KnowsWhichFamilyASlotIs();
        IndexesEachModOncePerSet();
        JudgesEachPiece();
        PrefersTheCollectionThatDressesItBest();
        FollowsAutomationToACollection();
        FlagsAModADesignNamesOutright();
        LeavesOutAPieceItCannotLookUp();
    }

    // ------------------------------------------------------------------ path parsing

    private static void ReadsSetsOutOfPaths()
    {
        Case("a game path says which model it changes");

        var dress = DesignMatcher.SetsIn("chara/equipment/e6039/material/v0001/mt_c0101e6039_top_b.mtrl");

        Check("an equipment path gives its set", dress.Count == 1);
        Check("as equipment", dress[0].Family == SlotFamily.Equipment);
        Equal("and the set itself", 6039, dress[0].SetId);

        var ear = DesignMatcher.SetsIn("chara/accessory/a0082/model/c0201a0082_ear.mdl");

        Check("an accessory path is an accessory", ear[0].Family == SlotFamily.Accessory);
        Equal("with its leading zero dropped", 82, ear[0].SetId);

        var sword = DesignMatcher.SetsIn("chara/weapon/w2021/obj/body/b0001/model/w2021b0001.mdl");

        Check("a weapon path is a weapon", sword[0].Family == SlotFamily.Weapon);
        Equal("and its set read", 2021, sword[0].SetId);

        // Identity entries carry the group and option they came from, so the marker is nowhere
        // near the start of the string. Anchoring the search would miss every optional piece.
        var tagged = DesignMatcher.SetsIn("Colour\u001fRed\u001fchara/equipment/e6039/model/x.mdl");

        Check("a path tagged with its option still matches", tagged.Count == 1);
        Equal("and gives the same set", 6039, tagged[0].SetId);

        // A file swap holds two game paths in one entry, and a mod that redirects a path is
        // changing what you see at it just as much as one that replaces the file.
        var swap = DesignMatcher.SetsIn(
            "chara/equipment/e0101/model/a.mdl\u001f=>\u001fchara/equipment/e6039/model/b.mdl");

        Equal("both sides of a swap are read", 2, swap.Count);

        var wide = DesignMatcher.SetsIn("chara/equipment/e12345/model/x.mdl");

        // Penumbra writes four digits today. Compared as text rather than as a number, the day the
        // game ships a five-digit set this would silently stop matching.
        Equal("a set past four digits is read as a number", 12345, wide[0].SetId);

        Check("a path with no model in it gives nothing",
            DesignMatcher.SetsIn("chara/human/c0101/obj/hair/h0001/model/x.mdl").Count == 0);

        Check("and set zero is not a set",
            DesignMatcher.SetsIn("chara/equipment/e0000/model/x.mdl").Count == 0);
    }

    private static void KnowsWhichFamilyASlotIs()
    {
        Case("each slot looks in the right family");

        Check("a main hand is a weapon", DesignMatcher.FamilyOf("MainHand") == SlotFamily.Weapon);
        Check("so is an off hand", DesignMatcher.FamilyOf("OffHand") == SlotFamily.Weapon);
        Check("a ring is an accessory", DesignMatcher.FamilyOf("RFinger") == SlotFamily.Accessory);
        Check("so are ears", DesignMatcher.FamilyOf("Ears") == SlotFamily.Accessory);
        Check("a body is equipment", DesignMatcher.FamilyOf("Body") == SlotFamily.Equipment);
        Check("and so is anything else", DesignMatcher.FamilyOf("Head") == SlotFamily.Equipment);
    }

    private static void IndexesEachModOncePerSet()
    {
        Case("a mod that reaches one model a hundred ways is listed once");

        var mod = Mod("Big Mod", [
            "chara/equipment/e6039/model/a.mdl",
            "chara/equipment/e6039/material/v0001/b.mtrl",
            "chara/equipment/e6039/texture/c.tex",
            "chara/accessory/a0082/model/d.mdl",
        ]);

        var index = DesignMatcher.Index([mod]);

        Equal("two models between them", 2, index.Count);
        Equal("and the mod named once for the first", 1, index[(SlotFamily.Equipment, 6039)].Count);
        Equal("and once for the second", 1, index[(SlotFamily.Accessory, 82)].Count);
    }

    // ------------------------------------------------------------------ the verdicts

    private static void JudgesEachPiece()
    {
        Case("each piece is judged by where its mod is switched on");

        // Four pieces, one per reading. The mods differ only in which collection has them on.
        var mods = new List<ModRecord>
        {
            Mod("On Here", ["chara/equipment/e1000/model/a.mdl"], (Live, true)),
            Mod("On Elsewhere", ["chara/equipment/e2000/model/a.mdl"], (Live, false), (Other, true)),
            Mod("On Nowhere", ["chara/equipment/e3000/model/a.mdl"], (Live, false), (Other, false)),
        };

        var design = Design("Outfit", [
            ("Body", 1UL, 1000),
            ("Hands", 2UL, 2000),
            ("Legs", 3UL, 3000),
            ("Feet", 4UL, 4000),
        ]);

        var check = Only(design, mods);

        Equal("four pieces judged", 4, check.Items.Count);
        Check("the one whose mod is on here is covered",
            check.Items[0].Verdict == ItemVerdict.Covered);
        Check("the one whose mod is on in another collection says so",
            check.Items[1].Verdict == ItemVerdict.Elsewhere);
        Check("the one whose mod is off everywhere is owned but idle",
            check.Items[2].Verdict == ItemVerdict.Owned);
        Check("and the one nothing touches is vanilla",
            check.Items[3].Verdict == ItemVerdict.Vanilla);

        Equal("the covered count agrees", 1, check.Covered);

        Check("the elsewhere row names where it is on instead",
            check.Items[1].OnInstead.Contains("Spare"));

        Check("a piece nothing changes names no mods",
            check.Items[3].ModsThatChangeIt.Count == 0);
    }

    private static void PrefersTheCollectionThatDressesItBest()
    {
        Case("the collection that dresses an outfit best is the one reported");

        // Two mods, both off in the live collection, both on in the other. This is the real
        // finding the feature exists for: the design was built against a different collection.
        var mods = new List<ModRecord>
        {
            Mod("Top", ["chara/equipment/e1000/model/a.mdl"], (Live, false), (Other, true)),
            Mod("Gloves", ["chara/equipment/e2000/model/a.mdl"], (Live, false), (Other, true)),
        };

        var design = Design("Outfit", [("Body", 1UL, 1000), ("Hands", 2UL, 2000)]);
        var check = Only(design, mods);

        Check("there is a better collection", check.Better is not null);
        Equal("named", "Spare", check.Better!.Value.CollectionName);
        Equal("covering both pieces", 2, check.Better!.Value.Covered);
        Equal("out of two", 2, check.Better!.Value.Of);
        Check("so the outfit is not fine", !check.Fine);
        Check("and the headline says which collection it looks made for",
            check.Headline.Contains("Spare"));

        // The same two mods, now on in the collection that will actually be live. Nothing to say.
        var settled = new List<ModRecord>
        {
            Mod("Top", ["chara/equipment/e1000/model/a.mdl"], (Live, true), (Other, true)),
            Mod("Gloves", ["chara/equipment/e2000/model/a.mdl"], (Live, true), (Other, true)),
        };

        var happy = Only(design, settled);

        Check("with the mods on here, no collection beats it", happy.Better is null);
        Check("and the outfit is fine", happy.Fine);
        Check("even though another collection ties it",
            happy.Fits[0].Covered == 2);
    }

    private static void FollowsAutomationToACollection()
    {
        Case("an outfit is checked against the collection it will really use");

        var mods = new List<ModRecord>
        {
            Mod("Top", ["chara/equipment/e1000/model/a.mdl"], (Live, true), (Other, false)),
        };

        var design = Design("Outfit", [("Body", 1UL, 1000)]);

        // Rico is given the "Spare" collection, so their automation set must be checked against
        // that one and not against the default.
        var layout = new DesignLayout
        {
            Read = true,
            Designs = [design],
            Automation =
            [
                new AutomationSet
                {
                    Name = "Rico's look",
                    PlayerName = "Rico Stryker",
                    Enabled = true,
                    Designs = [design.Id],
                },
            ],
        };

        var assigned = Collections(individuals: new Dictionary<string, Guid>
        {
            ["Rico Stryker"] = Other,
        });

        var check = Build(layout, mods, assigned).Checks[0];

        Equal("the assigned collection is the one checked", "Spare", check.CollectionName);
        Equal("and the character is named", "Rico Stryker", check.Character);
        Check("the reason says why", check.Because.Contains("Rico Stryker"));

        // Penumbra records some characters with the all-zero collection, which is not an absence:
        // it means they fall through to the default. Four characters on the real install do.
        var fallsThrough = Collections(individuals: new Dictionary<string, Guid>
        {
            ["Rico Stryker"] = Guid.Empty,
        });

        var defaulted = Build(layout, mods, fallsThrough).Checks[0];

        Equal("a character pointing at nothing gets the default", "Main", defaulted.CollectionName);
        Check("and is told so", defaulted.Because.Contains("no collection of their own"));

        // A design no automation set mentions still gets worn, under the default.
        var loose = Build(
            new DesignLayout { Read = true, Designs = [design] }, mods, Collections());

        Equal("an outfit in no automation set uses the default", "Main",
            loose.Checks[0].CollectionName);

        Check("with nobody named", loose.Checks[0].Character.Length == 0);
    }

    private static void FlagsAModADesignNamesOutright()
    {
        Case("an outfit that names a mod by hand is held to it");

        var mods = new List<ModRecord>
        {
            Mod("Wanted", ["chara/equipment/e1000/model/a.mdl"], (Live, false), (Other, true)),
        };

        var design = Design("Outfit", [("Body", 1UL, 1000)]);
        design.DeclaredMods.Add("Wanted");

        var check = Only(design, mods);

        Equal("the named mod is reported as off", 1, check.DeclaredButOff.Count);
        Check("by its folder", check.DeclaredButOff[0] == "Wanted");
        Check("so the outfit is not fine", !check.Fine);
        Check("and that leads the headline, over anything else",
            check.Headline.Contains("by name"));

        var on = new List<ModRecord>
        {
            Mod("Wanted", ["chara/equipment/e1000/model/a.mdl"], (Live, true)),
        };

        Check("a named mod that is on is not reported",
            Only(design, on).DeclaredButOff.Count == 0);
    }

    private static void LeavesOutAPieceItCannotLookUp()
    {
        Case("a piece the game's sheet does not know is left out, and counted");

        var mods = new List<ModRecord>
        {
            Mod("Top", ["chara/equipment/e1000/model/a.mdl"], (Live, true)),
        };

        var design = Design("Outfit", [("Body", 1UL, 1000), ("Hands", 2UL, 2000)]);

        // The second piece resolves to nothing, as a packed bonus-item value would.
        var models = new Dictionary<DesignItem, ItemModel>
        {
            [new DesignItem("Body", 1UL, SlotFamily.Equipment)] = new("A Top", 1000),
            [new DesignItem("Hands", 2UL, SlotFamily.Equipment)] = ItemModel.Unknown,
        };

        var report = DesignMatcher.Build(
            new DesignLayout { Read = true, Designs = [design] },
            mods,
            Collections(),
            Names(),
            models);

        Equal("only the piece that resolved is judged", 1, report.Checks[0].Items.Count);
        Equal("and the other is counted as unknown", 1, report.UnknownItems);

        // The distinction that matters: a design this check is blind to must not be presented as
        // clean, so the count is reported rather than swallowed.
        Check("the check still ran", report.Ran);
    }

    // ------------------------------------------------------------------ fixtures

    private static ModRecord Mod(
        string directory, string[] paths, params (Guid Id, bool Enabled)[] collections)
    {
        var states = new List<ModCollectionState>();

        foreach (var (id, enabled) in collections)
            states.Add(new ModCollectionState(id, Name(id), enabled, 0, false, false));

        // Every collection the test knows about has to appear on every mod, because that is how
        // the real snapshot arrives: Penumbra answers per mod for every collection.
        if (collections.Length == 0)
        {
            states.Add(new ModCollectionState(Live, "Main", false, 0, false, false));
            states.Add(new ModCollectionState(Other, "Spare", false, 0, false, false));
        }

        return new ModRecord
        {
            Directory = directory,
            Disk = new ModDiskFacts { Directory = directory, GamePaths = [..paths] },
            Ipc = new ModIpcFacts { Directory = directory, Collections = states },
        };
    }

    private static DesignFacts Design(string name, (string Slot, ulong Item, int Set)[] items)
    {
        var list = new List<DesignItem>();

        foreach (var (slot, item, _) in items)
            list.Add(new DesignItem(slot, item, DesignMatcher.FamilyOf(slot)));

        return new DesignFacts
        {
            Id = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Name = name,
            Items = list,
        };
    }

    private static CollectionLayout Collections(Dictionary<string, Guid>? individuals = null)
    {
        var layout = new CollectionLayout
        {
            Read = true,
            Default = Live,
            DirectlyAssigned = [Live],
        };

        if (individuals is not null)
            foreach (var pair in individuals)
                layout.ByCharacter[pair.Key] = pair.Value;

        return layout;
    }

    private static Dictionary<Guid, string> Names() =>
        new() { [Live] = "Main", [Other] = "Spare" };

    private static string Name(Guid id) => id == Live ? "Main" : "Spare";

    private static DesignReport Build(
        DesignLayout layout, List<ModRecord> mods, CollectionLayout collections)
    {
        var models = new Dictionary<DesignItem, ItemModel>();

        foreach (var design in layout.Designs)
        foreach (var item in design.Items)
        {
            // The fixtures number their sets as the item id times a thousand, so a test reads as
            // "item 2 lives at e2000" without having to carry a lookup table around.
            models[item] = new ItemModel($"item {item.ItemId}", (int)item.ItemId * 1000);
        }

        return DesignMatcher.Build(layout, mods, collections, Names(), models);
    }

    /// <summary>One design against the default collection, which is the common case.</summary>
    private static DesignCheck Only(DesignFacts design, List<ModRecord> mods) =>
        Build(new DesignLayout { Read = true, Designs = [design] }, mods, Collections())
            .Checks[0];
}
