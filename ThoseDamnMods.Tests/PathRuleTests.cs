using System.Collections.Generic;
using ThoseDamnMods.Models;
using static ThoseDamnMods.Tests.Harness;

namespace ThoseDamnMods.Tests;

/// <summary>Checks that author names and templates cannot escape into the folder tree.</summary>
public static class PathRuleTests
{
    public static void Run()
    {
        Separators();
        Hostile();
        Reserved();
        Truncation();
        Templates();
    }

    private static void Separators()
    {
        Case("path rules: separators cannot deepen the tree");

        // The failure this exists to prevent: Penumbra's sort path uses '/', so an author with one
        // in their name would otherwise silently create a nested folder.
        Equal("a forward slash becomes one segment", "Some Guy _ Other Guy",
            PathRules.Sanitise("Some Guy / Other Guy"));

        Equal("a backslash too", "Some Guy _ Other Guy",
            PathRules.Sanitise("Some Guy \\ Other Guy"));

        Check("no sanitised value ever contains a separator",
            !PathRules.Sanitise("a/b\\c:d").Contains('/')
            && !PathRules.Sanitise("a/b\\c:d").Contains('\\'));
    }

    private static void Hostile()
    {
        Case("path rules: names seen in a real library");

        // Straight out of the library this was written against.
        Equal("a pipe in a collaboration credit", "Applenzo _ Holo",
            PathRules.Sanitise("Applenzo | Holo"));

        Equal("brackets and ampersands survive", "hs-Houdini [Pythia, Tre & YAB-1.0.0-34I",
            PathRules.Sanitise("hs-Houdini [Pythia, Tre & YAB-1.0.0-34I"));

        Equal("an unmatched bracket survives", "[Livvy[ Can I Take The Pants Off",
            PathRules.Sanitise("[Livvy[ Can I Take The Pants Off"));

        Equal("a blank author is named, not empty", PathRules.Unknown, PathRules.Sanitise(""));
        Equal("whitespace only is blank too", PathRules.Unknown, PathRules.Sanitise("   "));
        Equal("null is blank too", PathRules.Unknown, PathRules.Sanitise(null));

        // 14 mods in this library have a literal author called "Unknown". It must stay distinct
        // from the placeholder used for the 3 that have none.
        Equal("a literal author Unknown is left alone", "Unknown", PathRules.Sanitise("Unknown"));
        Check("and is not the blank placeholder", PathRules.Sanitise("Unknown") != PathRules.Unknown);

        Equal("control characters are replaced", "a_b", PathRules.Sanitise("a\u0001b"));
        Equal("runs of underscores collapse", "a_b", PathRules.Sanitise("a///b"));
        Equal("a trailing dot goes", "name", PathRules.Sanitise("name."));
        Equal("trailing space goes", "name", PathRules.Sanitise("name "));
        Equal("trailing dot and space go", "name", PathRules.Sanitise("name . "));
    }

    private static void Reserved()
    {
        Case("path rules: Windows reserved names");

        Equal("CON", "CON_", PathRules.Sanitise("CON"));
        Equal("lowercase nul with an extension", "nul.txt_", PathRules.Sanitise("nul.txt"));
        Equal("COM1", "COM1_", PathRules.Sanitise("COM1"));
        Equal("CONSOLE is not reserved", "CONSOLE", PathRules.Sanitise("CONSOLE"));
    }

    private static void Truncation()
    {
        Case("path rules: truncation keeps long names apart");

        var prefix = new string('a', 70);
        var one = PathRules.Sanitise(prefix + "one");
        var two = PathRules.Sanitise(prefix + "two");

        Check("an over-long segment is capped", one.Length <= PathRules.MaxSegmentLength);

        // Two authors sharing a long prefix must not collapse onto one folder and have their mods
        // quietly mixed together.
        Check("two long names sharing a prefix stay distinct", one != two);

        Check("the digest is stable across calls", one == PathRules.Sanitise(prefix + "one"));

        Case("path rules: the whole path is capped");

        var deep = new List<string>();
        for (var i = 0; i < 30; i++) deep.Add("segment" + i);

        var joined = PathRules.Join(deep);

        Check("depth is capped", joined.Split('/').Length <= PathRules.MaxSegments);
        Check("length is capped", joined.Length <= PathRules.MaxPathLength);

        // The leaf is the mod's own name. Losing it would make the tree unreadable, so interior
        // segments are what get dropped.
        Check("the leaf is kept", joined.EndsWith("segment29"));

        Equal("an empty list is named, not empty", PathRules.Unknown, PathRules.Join([]));
    }

    private static void Templates()
    {
        Case("path rules: template filling");

        var values = new Dictionary<string, string?>
        {
            ["Author"] = "Applenzo | Holo",
            ["Leaf"] = "Some Mod",
            ["Category"] = "Gear",
            ["Subcategory"] = "",
        };

        Equal("tokens are filled and sanitised", "Authors/Applenzo _ Holo/Some Mod",
            PathRules.Fill("Authors/{Author}/{Leaf}", values));

        Equal("tokens are case-insensitive", "Authors/Applenzo _ Holo/Some Mod",
            PathRules.Fill("Authors/{author}/{LEAF}", values));

        // Two kinds of emptiness, and they mean different things. An empty string is "this does
        // not apply to this mod", so the folder goes away: a hair mod has no gear slot, and
        // Type/Hair/_Unknown/leaf for all of them would be noise in every row. A null is "we do
        // not know", which gets a folder with a name, because that is a fact worth seeing.
        Equal("a value that does not apply drops its folder",
            "Type/Gear/Some Mod",
            PathRules.Fill("Type/{Category}/{Subcategory}/{Leaf}", values));

        var unknown = new Dictionary<string, string?>
        {
            ["Category"] = "Gear",
            ["Subcategory"] = null,
            ["Leaf"] = "Some Mod",
        };

        Equal("a value we do not know becomes the placeholder",
            "Type/Gear/" + PathRules.Unknown + "/Some Mod",
            PathRules.Fill("Type/{Category}/{Subcategory}/{Leaf}", unknown));

        // Neither case may leave an empty segment behind: a path with "//" in it is refused by the
        // guards, so a template that produced one would simply stop working.
        Check("neither leaves an empty folder behind",
            !PathRules.Fill("Type/{Category}/{Subcategory}/{Leaf}", values).Contains("//")
            && !PathRules.Fill("Type/{Category}/{Subcategory}/{Leaf}", unknown).Contains("//"));

        Equal("an unknown token is left visible, not dropped", "Authors/{Nope}/Some Mod",
            PathRules.Fill("Authors/{Nope}/{Leaf}", values));

        Equal("a literal path still works", "Flat/Some Mod",
            PathRules.Fill("Flat/{Leaf}", values));

        // The one that would hang a naive implementation: substituting a value that contains the
        // token that produced it.
        var recursive = new Dictionary<string, string?> { ["Author"] = "{Author}", ["Leaf"] = "M" };

        Equal("a value containing its own token does not recurse", "{Author}/M",
            PathRules.Fill("{Author}/{Leaf}", recursive));

        var nested = new Dictionary<string, string?> { ["Author"] = "{Leaf}", ["Leaf"] = "{Author}" };

        Equal("two values referring to each other do not recurse", "{Leaf}/{Author}",
            PathRules.Fill("{Author}/{Leaf}", nested));

        Equal("an unclosed brace is kept verbatim", "Authors/{Author/M",
            PathRules.Fill("Authors/{Author/{Leaf}", recursive.Count > 0
                ? new Dictionary<string, string?> { ["Leaf"] = "M" }
                : values));
    }
}
