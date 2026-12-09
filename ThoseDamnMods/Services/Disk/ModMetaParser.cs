using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Disk;

/// <summary>What one meta.json yielded: the mod's details, its file set, and any complaints.</summary>
public sealed class ParsedMeta
{
    public MetaFacts Meta { get; init; } = new();
    public List<ModContainer> Containers { get; init; } = [];
    public List<ModGroupFacts> Groups { get; init; } = [];
    public List<string> Problems { get; init; } = [];

    /// <summary>True when the mod stores its file set in separate files, as older mods do.</summary>
    public bool NeedsLegacyFiles { get; init; }
}

/// <summary>Reads a mod's meta.json: its details, and in FileVersion 4, its whole file set.</summary>
//
// FileVersion 4 inlines everything. DefaultData holds the mod's own container and Groups holds the
// option groups, each option carrying its own container - so one read gives the complete file set.
// On the library this was written against, all 853 mods are version 4 and there is not a single
// default_mod.json or group_*.json anywhere.
//
// Older mods kept those in separate files beside meta.json. That path still exists, but it is the
// fallback: NeedsLegacyFiles says when the caller has to go looking.
//
// Pure, so the tests link it: give it text, get facts and problems back. It never throws.
public static class ModMetaParser
{
    public const int KnownFileVersion = 4;

    public static ParsedMeta Parse(string text)
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(text))
        {
            problems.Add("meta.json is empty");
            return new ParsedMeta { Problems = problems };
        }

        // A byte order mark is not whitespace to JsonDocument, which refuses the whole file over it.
        // Penumbra never writes one, but a mod edited by hand in Notepad arrives with one.
        text = text.TrimStart('\uFEFF', '\u200B');

        JsonDocument doc;

        try
        {
            doc = JsonDocument.Parse(text, ModContainerParser.Options);
        }
        catch (JsonException ex)
        {
            problems.Add($"meta.json will not parse: {ex.Message}");
            return new ParsedMeta { Problems = problems };
        }

        using (doc)
        {
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                problems.Add($"meta.json holds a {root.ValueKind}, not an object");
                return new ParsedMeta { Problems = problems };
            }

            var fileVersion = ReadInt(root, "FileVersion") ?? 0;

            if (fileVersion is not KnownFileVersion and not 0)
                problems.Add($"meta.json is FileVersion {fileVersion}; this plugin knows "
                           + $"version {KnownFileVersion}, so some details may be missing");

            var meta = new MetaFacts
            {
                FileVersion = fileVersion,
                Name = ReadString(root, "Name") ?? "",
                Author = ReadString(root, "Author") ?? "",
                Description = ReadString(root, "Description") ?? "",
                Version = ReadString(root, "Version") ?? "",
                Website = ReadString(root, "Website") ?? "",
                Image = ReadString(root, "Image") ?? "",
                ModTags = ReadStringList(root, "ModTags", problems),
                LastWrite = ReadDate(root, "LastWrite"),
            };

            var containers = new List<ModContainer>();
            var groups = new List<ModGroupFacts>();

            var sawDefault = ReadDefaultData(root, containers, problems);
            var sawGroups = ReadGroups(root, containers, groups, problems);

            return new ParsedMeta
            {
                Meta = meta,
                Containers = containers,
                Groups = groups,
                Problems = problems,

                // Nothing inline at all means either a genuinely empty mod or an older layout. The
                // caller settles it by looking for default_mod.json; we only say it is worth a look.
                NeedsLegacyFiles = !sawDefault && !sawGroups,
            };
        }
    }

    // ------------------------------------------------------------------ the file set

    private static bool ReadDefaultData(
        JsonElement root, List<ModContainer> containers, List<string> problems)
    {
        if (!root.TryGetProperty("DefaultData", out var element)) return false;
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return false;

        if (element.ValueKind != JsonValueKind.Object)
        {
            problems.Add($"DefaultData is {element.ValueKind}, not an object");
            return false;
        }

        containers.Add(ModContainerParser.Read(element, "", "", problems));
        return true;
    }

    /// <summary>
    /// Walks the inline option groups, taking a container off every option.
    ///
    /// Group shapes differ by type - Single and Multi carry Options, Combining carries containers
    /// of its own, Imc carries attribute masks rather than files - and the type-specific schemas are
    /// not something this plugin needs to model. So it walks whatever arrays are there and keeps
    /// anything that looks like a container, which gets the file set right for the types that have
    /// one and harmlessly finds nothing for the types that do not.
    /// </summary>
    private static bool ReadGroups(
        JsonElement root,
        List<ModContainer> containers,
        List<ModGroupFacts> groups,
        List<string> problems)
    {
        if (!root.TryGetProperty("Groups", out var element)) return false;
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return false;

        if (element.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"Groups is {element.ValueKind}, not an array");
            return false;
        }

        var index = 0;

        foreach (var groupElement in element.EnumerateArray())
        {
            index++;

            if (groupElement.ValueKind != JsonValueKind.Object)
            {
                problems.Add($"group {index} is {groupElement.ValueKind}, not an object");
                continue;
            }

            var name = ReadString(groupElement, "Name") ?? $"Group {index}";

            var facts = new ModGroupFacts
            {
                Name = name,
                Type = ReadString(groupElement, "Type") ?? "",
                Priority = ReadInt(groupElement, "Priority") ?? 0,
            };

            // A group can carry a container directly as well as through its options.
            if (ModContainerParser.LooksLikeContainer(groupElement))
                containers.Add(ModContainerParser.Read(groupElement, name, "", problems));

            ReadOptions(groupElement, name, containers, facts.OptionNames, problems);

            groups.Add(facts);
        }

        return true;
    }

    private static void ReadOptions(
        JsonElement groupElement,
        string groupName,
        List<ModContainer> containers,
        List<string> optionNames,
        List<string> problems)
    {
        foreach (var arrayName in new[] { "Options", "Containers", "Data" })
        {
            if (!groupElement.TryGetProperty(arrayName, out var array)) continue;
            if (array.ValueKind != JsonValueKind.Array) continue;

            var index = 0;

            foreach (var option in array.EnumerateArray())
            {
                index++;

                if (option.ValueKind != JsonValueKind.Object) continue;

                var optionName = ReadString(option, "Name") ?? $"Option {index}";

                if (arrayName == "Options") optionNames.Add(optionName);

                if (ModContainerParser.LooksLikeContainer(option))
                    containers.Add(ModContainerParser.Read(option, groupName, optionName, problems));
            }
        }
    }

    // ------------------------------------------------------------------ small readers

    private static string? ReadString(JsonElement parent, string property)
    {
        if (!parent.TryGetProperty(property, out var element)) return null;

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),

            // A version written as a bare number is common enough to be worth accepting.
            JsonValueKind.Number => element.GetRawText(),

            _ => null,
        };
    }

    private static int? ReadInt(JsonElement parent, string property)
    {
        if (!parent.TryGetProperty(property, out var element)) return null;

        return element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetInt32(out var value) => value,
            JsonValueKind.String when int.TryParse(element.GetString(), out var value) => value,
            _ => null,
        };
    }

    private static List<string> ReadStringList(
        JsonElement parent, string property, List<string> problems)
    {
        var list = new List<string>();

        if (!parent.TryGetProperty(property, out var element)) return list;
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return list;

        if (element.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"{property} is {element.ValueKind}, not an array");
            return list;
        }

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;

            var value = item.GetString();

            if (!string.IsNullOrWhiteSpace(value)) list.Add(value);
        }

        return list;
    }

    private static DateTimeOffset? ReadDate(JsonElement parent, string property)
    {
        if (!parent.TryGetProperty(property, out var element)) return null;
        if (element.ValueKind != JsonValueKind.String) return null;

        var text = element.GetString();

        if (string.IsNullOrWhiteSpace(text)) return null;

        return DateTimeOffset.TryParse(
            text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
    }
}
