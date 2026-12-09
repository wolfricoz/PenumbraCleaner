using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Disk;
using static ThoseDamnMods.Tests.Harness;

namespace ThoseDamnMods.Tests;

/// <summary>Checks meta.json parsing, including the shapes that would otherwise throw.</summary>
public static class MetaParserTests
{
    public static void Run()
    {
        Version4Inline();
        Groups();
        Malformed();
        Identity();
    }

    private static void Version4Inline()
    {
        Case("meta parser: FileVersion 4 with everything inline");

        var parsed = ModMetaParser.Parse("""
        {
          "FileVersion": 4,
          "Name": "Elegant Hair",
          "Author": "Applenzo | Holo",
          "Description": "A hair mod.",
          "Version": "1.2",
          "Website": "https://example.invalid",
          "ModTags": ["hair", "gen3"],
          "LastWrite": "2026-03-14T10:11:12Z",
          "DefaultData": {
            "Files": { "chara/human/c0101/obj/hair/h0001/model/c0101h0001_hir.mdl": "hair.mdl" },
            "FileSwaps": {},
            "Manipulations": []
          }
        }
        """);

        Check("no problems", parsed.Problems.Count == 0);
        Equal("name", "Elegant Hair", parsed.Meta.Name);
        Equal("author", "Applenzo | Holo", parsed.Meta.Author);
        Equal("version", "1.2", parsed.Meta.Version);
        Equal("tags", 2, parsed.Meta.ModTags.Count);
        Check("last write parsed", parsed.Meta.LastWrite is not null);
        Equal("one container", 1, parsed.Containers.Count);
        Equal("one file", 1, parsed.Containers[0].Files.Count);

        // All 853 mods in the library this was written against are version 4 with data inline, so
        // the legacy branch must not be triggered for them.
        Check("does not ask for legacy files", !parsed.NeedsLegacyFiles);
    }

    private static void Groups()
    {
        Case("meta parser: inline option groups");

        var parsed = ModMetaParser.Parse("""
        {
          "FileVersion": 4,
          "Name": "Gear With Options",
          "Groups": [
            {
              "Name": "Top",
              "Type": "Single",
              "Priority": 0,
              "Options": [
                { "Name": "Covered", "Files": { "a/b.mdl": "covered.mdl" } },
                { "Name": "Open",    "Files": { "a/b.mdl": "open.mdl" } }
              ]
            },
            {
              "Name": "Metadata",
              "Type": "Imc",
              "Options": [ { "Name": "On", "AttributeMask": 3 } ]
            }
          ]
        }
        """);

        Check("no problems", parsed.Problems.Count == 0);
        Equal("two groups", 2, parsed.Groups.Count);
        Equal("first group type", "Single", parsed.Groups[0].Type);
        Equal("first group options", 2, parsed.Groups[0].OptionNames.Count);

        // Only the two options that actually carry files become containers; the Imc option has no
        // container, which is correct rather than an error.
        Equal("two containers", 2, parsed.Containers.Count);
        Equal("tagged with its group", "Top", parsed.Containers[0].GroupName);
        Equal("tagged with its option", "Covered", parsed.Containers[0].OptionName);

        Check("groups count as a file set", !parsed.NeedsLegacyFiles);
    }

    private static void Malformed()
    {
        Case("meta parser: it reports instead of throwing");

        var empty = ModMetaParser.Parse("");
        Check("empty text is a problem, not an exception", empty.Problems.Count > 0);

        var truncated = ModMetaParser.Parse("{ \"FileVersion\": 4, \"Name\": \"Half");
        Check("truncated JSON is a problem", truncated.Problems.Count > 0);

        var array = ModMetaParser.Parse("[1,2,3]");
        Check("a JSON array is a problem", array.Problems.Count > 0);

        // A future Penumbra could bump this. Degrade with a note rather than refusing to read.
        var future = ModMetaParser.Parse("{ \"FileVersion\": 5, \"Name\": \"From The Future\" }");
        Equal("a newer file version still yields the name", "From The Future", future.Meta.Name);
        Check("but says so", future.Problems.Count > 0);

        var numericVersion = ModMetaParser.Parse("{ \"FileVersion\": 4, \"Name\": \"N\", \"Version\": 2 }");
        Equal("a version written as a number is accepted", "2", numericVersion.Meta.Version);

        var wrongTypes = ModMetaParser.Parse("""
        { "FileVersion": 4, "Name": "Odd", "ModTags": "not-an-array",
          "DefaultData": { "Files": [1,2], "Manipulations": {} } }
        """);
        Equal("still gets the name", "Odd", wrongTypes.Meta.Name);
        Check("and complains about each wrong shape", wrongTypes.Problems.Count >= 2);

        var trailingComma = ModMetaParser.Parse("{ \"FileVersion\": 4, \"Name\": \"Tidy\", }");
        Equal("a trailing comma is tolerated", "Tidy", trailingComma.Meta.Name);

        var bom = ModMetaParser.Parse("\uFEFF{ \"FileVersion\": 4, \"Name\": \"Bom\" }");
        Equal("a byte order mark is tolerated", "Bom", bom.Meta.Name);

        var nulls = ModMetaParser.Parse("""
        { "FileVersion": 4, "Name": "Nulls", "Author": null, "ModTags": null,
          "DefaultData": null, "Groups": null }
        """);
        Equal("explicit nulls become empty", "", nulls.Meta.Author);
        Check("and are not problems", nulls.Problems.Count == 0);
        Check("but do count as no file set", nulls.NeedsLegacyFiles);
    }

    private static void Identity()
    {
        Case("meta parser: what makes two mods the same");

        const string files = """
        { "FileVersion": 4, "Name": "M",
          "DefaultData": { "Files": { "a/b.mdl": "x.mdl" }, "Manipulations": [] } }
        """;

        const string sameFilesDifferentMeta = """
        { "FileVersion": 4, "Name": "M",
          "DefaultData": { "Files": { "a/b.mdl": "x.mdl" },
                           "Manipulations": [ { "Type": "Eqdp", "Entry": 3 } ] } }
        """;

        var plain = ModMetaParser.Parse(files);
        var withMeta = ModMetaParser.Parse(sameFilesDifferentMeta);

        // The correctness point: identical textures plus different metadata edits is not a
        // duplicate. Calling it one would have someone delete the mod doing the real work.
        Check("metadata edits change the digest",
            plain.Containers[0].ManipulationDigest != withMeta.Containers[0].ManipulationDigest);

        Equal("and are counted", 1, withMeta.Containers[0].ManipulationCount);

        const string reordered = """
        { "FileVersion": 4, "Name": "M",
          "DefaultData": { "Files": { "a/b.mdl": "x.mdl" },
                           "Manipulations": [ { "Type": "Eqdp", "Entry": 3 }, { "Type": "Gmp" } ] } }
        """;

        const string reorderedOtherWay = """
        { "FileVersion": 4, "Name": "M",
          "DefaultData": { "Files": { "a/b.mdl": "x.mdl" },
                           "Manipulations": [ { "Type": "Gmp" }, { "Type": "Eqdp", "Entry": 3 } ] } }
        """;

        // Penumbra writes these in whatever order it holds them, so two genuine copies must still
        // agree after a reorder.
        Equal("a reordered manipulation array digests the same",
            ModMetaParser.Parse(reordered).Containers[0].ManipulationDigest,
            ModMetaParser.Parse(reorderedOtherWay).Containers[0].ManipulationDigest);
    }
}
