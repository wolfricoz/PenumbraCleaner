using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Glamourer;

/// <summary>Reads Glamourer's designs and automation sets off disk.</summary>
//
// The same approach the Penumbra collection reader takes, for the same reasons: plain JSON in a
// documented shape, no foreign types crossing a load-context boundary, and it works whether
// Glamourer is loaded right now or not. Glamourer will hand over a design as a Newtonsoft JObject
// over IPC, and taking it would pull another plugin's assembly into ours for no gain.
//
// Confirmed against Glamourer 1.7.1.3: designs are one file per design under designs\, named by
// GUID, FileVersion 2 or 3, and automation.json holds { Version, Data[] } where each entry has an
// Identifier naming a player. Every .bak is ignored.
public static class DesignFileReader
{
    /// <summary>The slots a design file can carry, and which path family each belongs to.</summary>
    //
    // Named here rather than inferred, because the mapping is the thing that decides where a mod
    // for a given slot would live. Hat, VieraEars, Visor and Weapon are visibility toggles with no
    // item id and are deliberately absent.
    private static readonly (string Slot, SlotFamily Family)[] Slots =
    [
        ("MainHand", SlotFamily.Weapon),
        ("OffHand", SlotFamily.Weapon),
        ("Head", SlotFamily.Equipment),
        ("Body", SlotFamily.Equipment),
        ("Hands", SlotFamily.Equipment),
        ("Legs", SlotFamily.Equipment),
        ("Feet", SlotFamily.Equipment),
        ("Ears", SlotFamily.Accessory),
        ("Neck", SlotFamily.Accessory),
        ("Wrists", SlotFamily.Accessory),
        ("RFinger", SlotFamily.Accessory),
        ("LFinger", SlotFamily.Accessory),
    ];

    /// <summary>
    /// Above this, an item id is one of Glamourer's own markers rather than a row in the sheet.
    ///
    /// Glamourer writes "nothing in this slot" as values just under uint.MaxValue - 4294967164 and
    /// its neighbours, one per slot - and bonus items as a large packed value. Real item rows are
    /// in the tens of thousands, so one threshold separates them cleanly and anything above it is
    /// left out rather than looked up and reported as unknown.
    /// </summary>
    private const ulong RealItemCeiling = 1_000_000;

    public static DesignLayout Read(string glamourerConfigDir)
    {
        if (glamourerConfigDir.Length == 0 || !Directory.Exists(glamourerConfigDir))
            return DesignLayout.Unread("Glamourer's config folder could not be found");

        var designsDir = Path.Combine(glamourerConfigDir, "designs");

        if (!Directory.Exists(designsDir))
            return DesignLayout.Unread("Glamourer has no designs folder yet");

        var designs = new List<DesignFacts>();
        var problems = new List<ReadProblem>();

        try
        {
            // A literal pattern over one folder. These are GUID-named so nothing hostile can be in
            // them, but the rule in this plugin is literal APIs everywhere and it costs nothing.
            foreach (var file in Directory.EnumerateFiles(designsDir, "*.json"))
            {
                if (file.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;

                var design = One(file, problems);

                if (design is not null) designs.Add(design);
            }
        }
        catch (Exception ex)
        {
            return DesignLayout.Unread("Glamourer's designs could not be listed: " + ex.Message);
        }

        var automation = Automation(
            Path.Combine(glamourerConfigDir, "automation.json"), problems);

        designs.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        return new DesignLayout
        {
            Designs = designs,
            Automation = automation,
            Problems = problems,
            Read = true,
            Note = $"{designs.Count} design(s), {automation.Count} automation set(s)",
        };
    }

    private static DesignFacts? One(string file, List<ReadProblem> problems)
    {
        var name = Path.GetFileName(file);

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                problems.Add(new ReadProblem("", name, "this design file is not an object"));
                return null;
            }

            if (!Guid.TryParse(Text(root, "Identifier"), out var id)
                && !Guid.TryParse(Path.GetFileNameWithoutExtension(file), out id))
            {
                problems.Add(new ReadProblem("", name, "this design file has no usable identifier"));
                return null;
            }

            return new DesignFacts
            {
                Id = id,
                Name = Text(root, "Name"),
                Description = Text(root, "Description"),
                Tags = Strings(root, "Tags"),
                QuickDesign = Flag(root, "QuickDesign"),
                LastEdit = Date(root, "LastEdit"),
                Items = Items(root),
                DeclaredMods = DeclaredMods(root),
            };
        }
        catch (Exception ex)
        {
            problems.Add(new ReadProblem("", name, ex.Message));
            return null;
        }
    }

    /// <summary>The slots a design actually applies, sentinels and toggles left out.</summary>
    private static List<DesignItem> Items(JsonElement root)
    {
        var items = new List<DesignItem>();

        if (!root.TryGetProperty("Equipment", out var equipment)
            || equipment.ValueKind != JsonValueKind.Object)
            return items;

        foreach (var (slot, family) in Slots)
        {
            if (!equipment.TryGetProperty(slot, out var entry)
                || entry.ValueKind != JsonValueKind.Object)
                continue;

            // Apply false means the design leaves this slot as it finds it, so it says nothing
            // about what the character will be wearing there.
            if (!Flag(entry, "Apply")) continue;

            if (!entry.TryGetProperty("ItemId", out var idValue)
                || idValue.ValueKind != JsonValueKind.Number
                || !idValue.TryGetUInt64(out var itemId))
                continue;

            if (itemId == 0 || itemId >= RealItemCeiling) continue;

            items.Add(new DesignItem(slot, itemId, family));
        }

        return items;
    }

    /// <summary>Mod folders a design names outright, which almost none of them do.</summary>
    private static List<string> DeclaredMods(JsonElement root)
    {
        var mods = new List<string>();

        if (!root.TryGetProperty("Mods", out var list) || list.ValueKind != JsonValueKind.Array)
            return mods;

        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            // The folder, not the name. Penumbra identifies a mod by its folder and the name can
            // have been changed since the design was saved.
            var directory = Text(item, "Directory");

            if (directory.Length > 0) mods.Add(directory);
        }

        return mods;
    }

    private static List<AutomationSet> Automation(string file, List<ReadProblem> problems)
    {
        var sets = new List<AutomationSet>();

        try
        {
            if (!File.Exists(file)) return sets;

            using var document = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            if (!document.RootElement.TryGetProperty("Data", out var data)
                || data.ValueKind != JsonValueKind.Array)
                return sets;

            foreach (var entry in data.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;

                var player = "";

                if (entry.TryGetProperty("Identifier", out var identifier)
                    && identifier.ValueKind == JsonValueKind.Object)
                    player = Text(identifier, "PlayerName");

                var designs = new List<Guid>();

                if (entry.TryGetProperty("Designs", out var list)
                    && list.ValueKind == JsonValueKind.Array)
                    foreach (var item in list.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;

                        if (Guid.TryParse(Text(item, "Design"), out var id)) designs.Add(id);
                    }

                sets.Add(new AutomationSet
                {
                    Name = Text(entry, "Name"),
                    PlayerName = player,
                    Enabled = Flag(entry, "Enabled"),
                    Designs = designs,
                });
            }
        }
        catch (Exception ex)
        {
            problems.Add(new ReadProblem("", "automation.json", ex.Message));
        }

        return sets;
    }

    // ------------------------------------------------------------------ small readers

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static DateTimeOffset? Date(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(value.GetString(), out var parsed)
            ? parsed
            : null;

    private static List<string> Strings(JsonElement element, string name)
    {
        var list = new List<string>();

        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var item in value.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String)
            {
                var text = item.GetString();

                if (!string.IsNullOrWhiteSpace(text)) list.Add(text);
            }

        return list;
    }
}
