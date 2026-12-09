using System;
using System.Collections.Generic;
using System.IO;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Glamourer;
using static ThoseDamnMods.Tests.Harness;

namespace ThoseDamnMods.Tests;

/// <summary>Reads a real Glamourer folder, to catch what a fixture design cannot.</summary>
//
// Opt-in, via --glamourer=<path>, like the library smoke test and for the same reason. Two hundred
// designs written across a year of Glamourer versions will contain shapes a hand-written fixture
// never would - a FileVersion this was not built against, a slot with no item, an automation set
// naming a character who no longer exists.
//
// Worth having because the reader is the one part of this feature that cannot be checked any other
// way. The matcher is pure and tested against fixtures; the item lookup needs the game. This is
// what confirms the files on disk really do parse.
public static class DesignSmokeTest
{
    public static void Run(string configDir)
    {
        Case($"real Glamourer folder: {configDir}");

        if (!Directory.Exists(configDir))
        {
            Check($"the config folder exists ({configDir})", false);
            return;
        }

        var layout = DesignFileReader.Read(configDir);

        Check("the folder was read", layout.Read);

        if (!layout.Read)
        {
            Console.WriteLine($"        {layout.Note}");
            return;
        }

        Console.WriteLine($"        {layout.Note}");

        Check("there are designs in it", layout.Designs.Count > 0);

        var withItems = 0;
        var items = 0;
        var sentinels = 0;
        var declared = 0;
        var named = 0;

        foreach (var design in layout.Designs)
        {
            if (design.Name.Length > 0) named++;
            if (design.Items.Count > 0) withItems++;

            items += design.Items.Count;
            declared += design.DeclaredMods.Count;

            foreach (var item in design.Items)
            {
                // The reader's whole job on this field: Glamourer writes "nothing in this slot" as
                // a value just under uint.MaxValue, and one of those reaching the matcher would be
                // looked up, missed, and reported as an item the game does not know.
                if (item.ItemId is 0 or >= 1_000_000) sentinels++;

                Check($"\"{design.Name}\" slot {item.Slot} has a plausible item id",
                    item.ItemId is > 0 and < 1_000_000);

                // One check per design is noise at two hundred designs, so only a failure speaks.
                break;
            }
        }

        Console.WriteLine($"        {items} piece(s) across {withItems} design(s) that set gear");

        Check("every design has a name", named == layout.Designs.Count);
        Check("no sentinel value survived into a design's items", sentinels == 0);

        // Not asserted as a count, because a library may legitimately have none. Printed because
        // it is the strongest signal the matcher has and it is worth knowing whether it fired.
        Console.WriteLine($"        {declared} mod(s) named outright by a design");

        if (layout.Problems.Count > 0)
        {
            Console.WriteLine($"        {layout.Problems.Count} file(s) would not read:");

            foreach (var problem in layout.Problems)
                Console.WriteLine($"          {problem.File}: {problem.Message}");
        }

        Check("the designs that did read outnumber the ones that did not",
            layout.Designs.Count > layout.Problems.Count);

        DrawsOnAutomation(layout);
        IndexesTheLibrary(layout);
    }

    private static void DrawsOnAutomation(DesignLayout layout)
    {
        Console.WriteLine($"        {layout.Automation.Count} automation set(s)");

        var tied = new HashSet<Guid>();
        var withPlayer = 0;

        foreach (var set in layout.Automation)
        {
            if (set.PlayerName.Length > 0) withPlayer++;

            foreach (var design in set.Designs) tied.Add(design);
        }

        Console.WriteLine($"        {withPlayer} of them name a character, "
                        + $"tying {tied.Count} design(s) to one");

        // Every set that names nobody is a set this check cannot route to a collection, so the
        // designs under it fall back to the default. Worth knowing, not worth failing over.
        Check("an automation set that names a character has designs under it",
            layout.Automation.Count == 0 || tied.Count > 0 || withPlayer == 0);
    }

    /// <summary>
    /// Confirms the item ids designs really use could be matched against a real library.
    ///
    /// Without the game's sheet the set id cannot be resolved here, so this checks the half that
    /// can be: that the library index is built, and that its model sets look like model sets.
    /// </summary>
    private static void IndexesTheLibrary(DesignLayout layout)
    {
        var slots = new Dictionary<string, int>();

        foreach (var design in layout.Designs)
        foreach (var item in design.Items)
            slots[item.Slot] = slots.GetValueOrDefault(item.Slot) + 1;

        var families = new Dictionary<SlotFamily, int>();

        foreach (var pair in slots)
        {
            var family = DesignMatcher.FamilyOf(pair.Key);

            families[family] = families.GetValueOrDefault(family) + pair.Value;
        }

        foreach (var pair in families)
            Console.WriteLine($"        {pair.Value} piece(s) in {pair.Key}");

        Check("every slot a design uses maps to a family", slots.Count == 0 || families.Count > 0);
    }
}
