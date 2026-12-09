using System;
using System.Collections.Generic;
using System.Text.Json;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Disk;

/// <summary>Reads one container - the Files, FileSwaps and Manipulations of a mod or option.</summary>
//
// Pure: no Dalamud, no file system, so the tests link it directly.
//
// Everything is read defensively off a JsonElement rather than deserialised into a POCO. A library
// of several hundred mods always contains a few that were hand-edited, exported by an older tool, or
// truncated by a failed download, and one of those must degrade to a note rather than take down the
// whole scan.
public static class ModContainerParser
{
    public static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>Reads a container out of an object that may also hold other things.</summary>
    public static ModContainer Read(
        JsonElement element, string groupName, string optionName, List<string> problems)
    {
        var files = ReadStringMap(element, "Files", problems);
        var swaps = ReadStringMap(element, "FileSwaps", problems);

        var (digest, count) = ReadManipulations(element, problems);

        return new ModContainer
        {
            GroupName = groupName,
            OptionName = optionName,
            Files = files,
            FileSwaps = swaps,
            ManipulationDigest = digest,
            ManipulationCount = count,
        };
    }

    /// <summary>True when an object carries any part of a container at all.</summary>
    public static bool LooksLikeContainer(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object
        && (element.TryGetProperty("Files", out _)
            || element.TryGetProperty("FileSwaps", out _)
            || element.TryGetProperty("Manipulations", out _));

    private static Dictionary<string, string> ReadStringMap(
        JsonElement parent, string property, List<string> problems)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!parent.TryGetProperty(property, out var element)) return map;
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return map;

        if (element.ValueKind != JsonValueKind.Object)
        {
            problems.Add($"{property} is {element.ValueKind}, not an object");
            return map;
        }

        foreach (var entry in element.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.String)
            {
                problems.Add($"{property}[\"{entry.Name}\"] is {entry.Value.ValueKind}, not a string");
                continue;
            }

            // Last one wins rather than throwing. Penumbra would not normally write a duplicate
            // key, but a hand-merged mod can carry one.
            map[entry.Name] = entry.Value.GetString() ?? "";
        }

        return map;
    }

    /// <summary>
    /// Reduces the manipulations array to a digest and a count.
    ///
    /// Nothing here needs to understand a manipulation - they are EQP, EQDP, GMP and EST edits and
    /// the like - but they are part of a mod's identity. Two mods with the same textures and
    /// different metadata edits are not the same mod, and treating them as duplicates would have
    /// someone delete the one that was actually doing the work.
    ///
    /// The digest is taken over the array re-serialised without whitespace. Penumbra writes these
    /// with its own serialiser in a consistent property order, so two genuine copies agree.
    /// </summary>
    private static (string Hex, int Count) ReadManipulations(
        JsonElement parent, List<string> problems)
    {
        if (!parent.TryGetProperty("Manipulations", out var element)) return ("", 0);
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return ("", 0);

        if (element.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"Manipulations is {element.ValueKind}, not an array");
            return ("", 0);
        }

        var count = element.GetArrayLength();

        if (count == 0) return ("", 0);

        try
        {
            // Each entry on its own, then combined in sorted order, so a reordered array of the
            // same edits still agrees.
            var entries = new List<string>(count);

            foreach (var item in element.EnumerateArray())
                entries.Add(item.GetRawText());

            return (Models.Digest.ToHex(Models.Digest.OfSorted(entries)), count);
        }
        catch (Exception ex)
        {
            problems.Add($"could not digest {count} manipulation(s): {ex.Message}");
            return ("", count);
        }
    }
}
