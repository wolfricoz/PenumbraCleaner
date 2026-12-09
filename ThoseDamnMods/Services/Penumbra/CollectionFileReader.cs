using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Penumbra;

/// <summary>Reads Penumbra's collection files to learn which collections anything uses.</summary>
//
// Penumbra's V5 API exposes collections and their settings but says nothing about assignments, and
// assignment is the whole of the second unused tier. A collection with two hundred mods switched on
// that no character, no interface slot and no other collection points at does nothing at all, and
// that is exactly the kind of forgotten corner this plugin exists to find.
//
// Reads only. Both file shapes are confirmed against a real install:
//   collections/<guid>.json   { Version, Id, Name, Settings: { modFolder: { Settings, Priority,
//                               Enabled } }, Inheritance: [guid] }
//   active_collections.json   { Version, Default, Interface, Current, Yourself, four gendered
//                               fallbacks, Individuals: [ { Collection, Display, ... } ] }
public static class CollectionFileReader
{
    /// <summary>The scalar slots in active_collections.json that mean "the game loads this".</summary>
    //
    // Current is deliberately absent. It is the collection open in Penumbra's own window, not an
    // assignment to anyone, and it gets its own reading further down.
    private static readonly string[] AssignmentSlots =
    [
        "Default",
        "Interface",
        "Yourself",
        "MalePlayerCharacter",
        "FemalePlayerCharacter",
        "MaleNonPlayerCharacter",
        "FemaleNonPlayerCharacter",
    ];

    public static CollectionLayout Read(string? collectionsDir, string? activeCollectionsFile)
    {
        if (string.IsNullOrWhiteSpace(collectionsDir))
            return CollectionLayout.Unread("Penumbra's config folder was not found");

        var collections = new Dictionary<Guid, CollectionFileFacts>();
        var problems = new List<ReadProblem>();

        try
        {
            if (!Directory.Exists(collectionsDir))
                return CollectionLayout.Unread($"there is no collections folder at {collectionsDir}");

            foreach (var file in Directory.EnumerateFiles(collectionsDir, "*.json"))
            {
                // Penumbra keeps a .bak beside every collection, and this install still holds
                // backups named after collections that were renamed years ago. Reading those would
                // invent collections that no longer exist.
                if (file.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;

                var facts = ReadOne(file, problems);

                if (facts is not null) collections[facts.Id] = facts;
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: could not list {collectionsDir}.");

            return CollectionLayout.Unread("the collections folder could not be listed: " + ex.Message);
        }

        var assignments = ReadAssignments(activeCollectionsFile, problems);

        return new CollectionLayout
        {
            Collections = collections,
            DirectlyAssigned = assignments.Assigned,
            Selected = assignments.Selected,
            Default = assignments.Default,
            ByCharacter = assignments.ByCharacter,
            AssignmentCount = assignments.Slots,
            Problems = problems,
            Read = true,
            Note = $"{collections.Count} collection file(s), {assignments.Assigned.Count} of them "
                 + $"assigned across {assignments.Slots} assignment slot(s)",
        };
    }

    // ------------------------------------------------------------------ one collection

    private static CollectionFileFacts? ReadOne(string file, List<ReadProblem> problems)
    {
        var name = Path.GetFileName(file);

        try
        {
            var text = ReadText(file);

            using var document = JsonDocument.Parse(text, JsonOptions);

            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                problems.Add(new ReadProblem("", name, "this collection file is not a JSON object"));
                return null;
            }

            // The id in the file wins over the file name. They agree in practice, but a collection
            // copied by hand would have the old name and the new id, and the id is what IPC uses.
            var id = Guid.Empty;

            if (root.TryGetProperty("Id", out var idValue)
                && idValue.ValueKind == JsonValueKind.String
                && Guid.TryParse(idValue.GetString(), out var parsed))
                id = parsed;

            if (id == Guid.Empty
                && Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var fromName))
                id = fromName;

            if (id == Guid.Empty)
            {
                problems.Add(new ReadProblem("", name, "this collection file has no usable id"));
                return null;
            }

            var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var configured = 0;

            if (root.TryGetProperty("Settings", out var settings)
                && settings.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in settings.EnumerateObject())
                {
                    configured++;

                    if (entry.Value.ValueKind != JsonValueKind.Object) continue;

                    if (entry.Value.TryGetProperty("Enabled", out var on)
                        && on.ValueKind == JsonValueKind.True)
                        enabled.Add(entry.Name);
                }
            }

            var inherits = new List<Guid>();

            if (root.TryGetProperty("Inheritance", out var inheritance)
                && inheritance.ValueKind == JsonValueKind.Array)
            {
                foreach (var parent in inheritance.EnumerateArray())
                {
                    // Penumbra has written this as a bare string and, in older versions, as an
                    // object with the id inside. Accept both rather than silently losing a parent,
                    // because a missed inheritance edge reads as "nothing uses this collection".
                    var raw = parent.ValueKind switch
                    {
                        JsonValueKind.String => parent.GetString(),
                        JsonValueKind.Object when parent.TryGetProperty("Id", out var nested) =>
                            nested.GetString(),
                        _ => null,
                    };

                    if (Guid.TryParse(raw, out var parentId) && parentId != Guid.Empty)
                        inherits.Add(parentId);
                }
            }

            return new CollectionFileFacts
            {
                Id = id,
                Name = root.TryGetProperty("Name", out var nameValue)
                       && nameValue.ValueKind == JsonValueKind.String
                    ? nameValue.GetString() ?? ""
                    : "",
                EnabledMods = enabled,
                ConfiguredCount = configured,
                Inherits = inherits,
            };
        }
        catch (Exception ex)
        {
            problems.Add(new ReadProblem("", name, "this collection file would not read: " + ex.Message));
            return null;
        }
    }

    // ------------------------------------------------------------------ assignments

    private readonly record struct Assignments(
        HashSet<Guid> Assigned,
        Guid Selected,
        Guid Default,
        Dictionary<string, Guid> ByCharacter,
        int Slots);

    private static Assignments ReadAssignments(string? file, List<ReadProblem> problems)
    {
        var assigned = new HashSet<Guid>();
        var selected = Guid.Empty;
        var fallback = Guid.Empty;
        var byCharacter = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var slots = 0;

        Assignments Result() =>
            new(assigned, selected, fallback, byCharacter, slots);

        if (string.IsNullOrWhiteSpace(file)) return Result();

        try
        {
            if (!File.Exists(file)) return Result();

            using var document = JsonDocument.Parse(ReadText(file), JsonOptions);

            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object) return Result();

            foreach (var slot in AssignmentSlots)
            {
                if (!root.TryGetProperty(slot, out var value)) continue;
                if (value.ValueKind != JsonValueKind.String) continue;

                // The all-zero guid is Penumbra's "none", which every unused slot holds.
                if (!Guid.TryParse(value.GetString(), out var id) || id == Guid.Empty) continue;

                if (slot == "Default") fallback = id;

                assigned.Add(id);
                slots++;
            }

            if (root.TryGetProperty("Current", out var current)
                && current.ValueKind == JsonValueKind.String
                && Guid.TryParse(current.GetString(), out var currentId))
                selected = currentId;

            if (root.TryGetProperty("Individuals", out var individuals)
                && individuals.ValueKind == JsonValueKind.Array)
            {
                foreach (var individual in individuals.EnumerateArray())
                {
                    if (individual.ValueKind != JsonValueKind.Object) continue;
                    if (!individual.TryGetProperty("Collection", out var value)) continue;
                    if (value.ValueKind != JsonValueKind.String) continue;
                    if (!Guid.TryParse(value.GetString(), out var id)) continue;

                    // Recorded even when it is the all-zero guid, because the character still
                    // exists and still gets the default collection. Glamourer's design check needs
                    // to know which of the two it is.
                    if (individual.TryGetProperty("PlayerName", out var who)
                        && who.ValueKind == JsonValueKind.String
                        && who.GetString() is { Length: > 0 } name)
                        byCharacter[name] = id;

                    if (id == Guid.Empty) continue;

                    assigned.Add(id);
                    slots++;
                }
            }
        }
        catch (Exception ex)
        {
            problems.Add(new ReadProblem("", Path.GetFileName(file),
                "the assignment file would not read, so nothing can be called unassigned: "
                + ex.Message));
        }

        return Result();
    }

    // ------------------------------------------------------------------ shared

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>
    /// Reads a file, dropping a byte order mark.
    ///
    /// Not hypothetical: seven of the sixteen collection files on the install this was written
    /// against begin with one, and JsonDocument refuses a whole file over it.
    /// </summary>
    private static string ReadText(string file) =>
        File.ReadAllText(file).TrimStart('\uFEFF', '\u200B');
}
