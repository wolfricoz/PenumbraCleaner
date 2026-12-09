using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Analysis;

/// <summary>Works out which collection dresses each Glamourer design, and which falls short.</summary>
//
// The question this answers is the one that is actually hard to answer by hand: a design says
// "wear these twelve things", a collection says "these mods are on", and whether the two agree is
// buried in several hundred mods' worth of game paths. Penumbra will not tell you, and Glamourer
// does not know.
//
// How a mod and an item are joined up
// -----------------------------------
// Not by name. A mod rarely mentions the item it replaces, and the one it does mention is often
// the wrong one. The join is through the model set: the game's Item sheet gives every item a
// ModelMain whose low 16 bits are its set, and a mod that changes that item has game paths under
// chara/equipment/e<set>, chara/accessory/a<set> or chara/weapon/w<set>. Both halves of that were
// confirmed against the real thing - the Faerie Tale Princess's Dress is set 6039, and every
// equipment path in a library of 854 mods matches e####.
//
// Why "a mod exists but is off" is not the finding
// -----------------------------------------------
// It was the obvious reading and it is nearly useless. Measured on the real library: 751 of 1,063
// pieces across 204 designs have some mod in the library that changes them, because a wardrobe of
// outfit mods replaces the same few model sets over and over. Calling all 751 a problem would bury
// the real ones.
//
// What is worth saying is comparative. Score every collection against the design and the right
// one stands out by name: the design called "cyberpunk" scores 4 of 5 under the collection called
// "cyberpunk" and 0 under the one that is actually assigned, and "2026 Crafter" scores 3 of 4 under
// "Alice 2026". That is the finding - this design was built against a different collection - and it
// is a finding the user can act on.
public static class DesignMatcher
{
    /// <summary>Where each family of model lives, as a path fragment and the letter that follows.</summary>
    //
    // Searched as a substring rather than anchored at the start, because a mod's identity entries
    // are tagged with the group and option they came from, and a file swap holds two paths in one
    // entry. Anchoring would miss every optional piece in the library.
    private static readonly (string Marker, SlotFamily Family)[] Markers =
    [
        ("chara/equipment/e", SlotFamily.Equipment),
        ("chara/accessory/a", SlotFamily.Accessory),
        ("chara/weapon/w", SlotFamily.Weapon),
    ];

    /// <summary>Which slot belongs to which family, as Glamourer names its slots.</summary>
    public static SlotFamily FamilyOf(string slot) => slot switch
    {
        "MainHand" or "OffHand" => SlotFamily.Weapon,
        "Ears" or "Neck" or "Wrists" or "RFinger" or "LFinger" => SlotFamily.Accessory,
        _ => SlotFamily.Equipment,
    };

    // ------------------------------------------------------------------ the index

    /// <summary>Every model set the library touches, and which mods touch it.</summary>
    public static Dictionary<(SlotFamily Family, int SetId), List<string>> Index(
        IEnumerable<ModRecord> mods)
    {
        var index = new Dictionary<(SlotFamily, int), List<string>>();

        foreach (var mod in mods)
        {
            // One mod can reach the same set through a hundred paths, so each set is added once
            // per mod. Without this the lists would be long enough to be unreadable.
            var seen = new HashSet<(SlotFamily, int)>();

            foreach (var path in mod.Disk.GamePaths)
            foreach (var set in SetsIn(path))
                if (seen.Add(set))
                {
                    if (!index.TryGetValue(set, out var list))
                        index[set] = list = [];

                    list.Add(mod.Directory);
                }
        }

        return index;
    }

    /// <summary>Every family and model set one path mentions, however it is tagged.</summary>
    public static List<(SlotFamily Family, int SetId)> SetsIn(string path)
    {
        var found = new List<(SlotFamily, int)>();

        foreach (var (marker, family) in Markers)
        {
            var at = 0;

            while (true)
            {
                at = path.IndexOf(marker, at, StringComparison.Ordinal);

                if (at < 0) break;

                var start = at + marker.Length;
                var end = start;

                while (end < path.Length && char.IsAsciiDigit(path[end])) end++;

                // Read as a number rather than compared as text, because Penumbra writes four
                // digits and a set past 9999 would be five. Comparing "e6039" to "e06039" as
                // strings would silently stop matching the day the game ships one.
                if (end > start && int.TryParse(path[start..end], out var set) && set > 0)
                    found.Add((family, set));

                at = end > start ? end : at + 1;
            }
        }

        return found;
    }

    // ------------------------------------------------------------------ the check

    /// <summary>Checks every design against the collection that would really be live for it.</summary>
    public static DesignReport Build(
        DesignLayout layout,
        IReadOnlyList<ModRecord> mods,
        CollectionLayout collections,
        IReadOnlyDictionary<Guid, string> collectionNames,
        IReadOnlyDictionary<DesignItem, ItemModel> models)
    {
        if (!layout.Read) return DesignReport.Skipped(layout.Note);

        if (layout.Designs.Count == 0)
            return new DesignReport { Ran = true, Note = "Glamourer has no designs saved" };

        var index = Index(mods);
        var enabledIn = EnabledByCollection(mods);
        var onSomewhere = EnabledAnywhere(mods);
        var targets = Targets(layout, collections, collectionNames);

        var checks = new List<DesignCheck>(layout.Designs.Count);
        var unknown = 0;

        foreach (var design in layout.Designs)
        {
            foreach (var target in targets.For(design.Id))
            {
                var check = One(design, target, index, enabledIn, onSomewhere, collectionNames, models);

                unknown += design.Items.Count - check.Items.Count;
                checks.Add(check);
            }
        }

        // The ones needing attention first, then the ones on the quick bar, then by name. A list
        // of two hundred designs is only useful if what matters is at the top of it.
        checks.Sort((a, b) =>
        {
            if (a.Fine != b.Fine) return a.Fine ? 1 : -1;
            if (a.QuickDesign != b.QuickDesign) return a.QuickDesign ? -1 : 1;

            return string.Compare(a.DesignName, b.DesignName, StringComparison.OrdinalIgnoreCase);
        });

        return new DesignReport
        {
            Checks = checks,
            Ran = true,
            UnknownItems = unknown,
            Problems = layout.Problems,
            Note = $"{checks.Count} design(s) checked against {collectionNames.Count} collection(s)",
        };
    }

    private static DesignCheck One(
        DesignFacts design,
        Target target,
        Dictionary<(SlotFamily, int), List<string>> index,
        Dictionary<Guid, HashSet<string>> enabledIn,
        Dictionary<string, List<string>> onSomewhere,
        IReadOnlyDictionary<Guid, string> collectionNames,
        IReadOnlyDictionary<DesignItem, ItemModel> models)
    {
        var here = enabledIn.TryGetValue(target.CollectionId, out var on)
            ? on
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var items = new List<DesignItemCheck>(design.Items.Count);
        var sets = new List<(SlotFamily Family, int SetId)>(design.Items.Count);

        foreach (var item in design.Items)
        {
            // An item the sheet does not know is left out rather than guessed at. The count of
            // those is reported, so a design this check is blind to is not quietly called clean.
            if (!models.TryGetValue(item, out var model) || !model.Known) continue;

            var key = (item.Family, model.SetId);

            sets.Add(key);

            var changers = index.TryGetValue(key, out var list) ? list : [];
            var enabledHere = new List<string>();
            var instead = new List<string>();

            foreach (var mod in changers)
            {
                if (here.Contains(mod)) enabledHere.Add(mod);
                else if (onSomewhere.TryGetValue(mod, out var where))
                    foreach (var name in where)
                        if (!instead.Contains(name)) instead.Add(name);
            }

            items.Add(new DesignItemCheck
            {
                Slot = item.Slot,
                ItemId = item.ItemId,
                ItemName = model.Name,
                SetId = model.SetId,
                ModsThatChangeIt = changers,
                EnabledHere = enabledHere,
                OnInstead = instead,
                Verdict =
                    enabledHere.Count > 0 ? ItemVerdict.Covered
                    : instead.Count > 0 ? ItemVerdict.Elsewhere
                    : changers.Count > 0 ? ItemVerdict.Owned
                    : ItemVerdict.Vanilla,
            });
        }

        var declaredOff = new List<string>();

        foreach (var named in design.DeclaredMods)
            if (!here.Contains(named)) declaredOff.Add(named);

        return new DesignCheck
        {
            DesignId = design.Id,
            DesignName = design.Name,
            QuickDesign = design.QuickDesign,
            Character = target.Character,
            CollectionId = target.CollectionId,
            CollectionName = target.CollectionName,
            Because = target.Because,
            Items = items,
            Fits = Score(sets, index, enabledIn, collectionNames),
            DeclaredButOff = declaredOff,
        };
    }

    /// <summary>Scores every collection against one design's pieces, best first.</summary>
    private static List<CollectionFit> Score(
        List<(SlotFamily Family, int SetId)> sets,
        Dictionary<(SlotFamily, int), List<string>> index,
        Dictionary<Guid, HashSet<string>> enabledIn,
        IReadOnlyDictionary<Guid, string> collectionNames)
    {
        var fits = new List<CollectionFit>(collectionNames.Count);

        foreach (var pair in collectionNames)
        {
            if (!enabledIn.TryGetValue(pair.Key, out var on)) continue;

            var covered = 0;

            foreach (var set in sets)
            {
                if (!index.TryGetValue(set, out var changers)) continue;

                foreach (var mod in changers)
                    if (on.Contains(mod))
                    {
                        covered++;
                        break;
                    }
            }

            fits.Add(new CollectionFit(pair.Key, pair.Value, covered, sets.Count));
        }

        fits.Sort((a, b) =>
        {
            if (a.Covered != b.Covered) return b.Covered.CompareTo(a.Covered);

            return string.Compare(a.CollectionName, b.CollectionName, StringComparison.OrdinalIgnoreCase);
        });

        return fits;
    }

    // ------------------------------------------------------------------ who gets what

    private readonly record struct Target(
        Guid CollectionId, string CollectionName, string Character, string Because);

    private sealed class TargetMap
    {
        public Dictionary<Guid, List<Target>> ByDesign { get; init; } = [];

        public Target Fallback { get; init; }

        public IEnumerable<Target> For(Guid design) =>
            ByDesign.TryGetValue(design, out var list) ? list : [Fallback];
    }

    /// <summary>
    /// Which collection each design will really be wearing, through its automation set.
    ///
    /// The join is Glamourer's automation set names a character, Penumbra assigns a collection to
    /// that same character name, and a character whose individual entry holds the all-zero guid
    /// falls through to the default. A design in no automation set is checked against the default,
    /// because that is what it will get.
    /// </summary>
    private static TargetMap Targets(
        DesignLayout layout,
        CollectionLayout collections,
        IReadOnlyDictionary<Guid, string> names)
    {
        string NameOf(Guid id) => names.TryGetValue(id, out var name) ? name : "(unnamed)";

        var fallback = new Target(
            collections.Default, NameOf(collections.Default), "", "the default collection");

        var byDesign = new Dictionary<Guid, List<Target>>();

        foreach (var set in layout.Automation)
        {
            if (set.PlayerName.Length == 0) continue;

            var id = collections.ByCharacter.TryGetValue(set.PlayerName, out var assigned)
                     && assigned != Guid.Empty
                ? assigned
                : collections.Default;

            var because = assigned == Guid.Empty || !collections.ByCharacter.ContainsKey(set.PlayerName)
                ? $"{set.PlayerName} has no collection of their own, so the default applies"
                : $"Penumbra gives {set.PlayerName} this collection";

            var target = new Target(id, NameOf(id), set.PlayerName, because);

            foreach (var design in set.Designs)
            {
                if (!byDesign.TryGetValue(design, out var list))
                    byDesign[design] = list = [];

                // One design can serve several characters. Each gets its own row, because the
                // answer genuinely differs per character.
                var already = false;

                foreach (var existing in list)
                    if (existing.CollectionId == target.CollectionId
                        && existing.Character == target.Character)
                        already = true;

                if (!already) list.Add(target);
            }
        }

        return new TargetMap { ByDesign = byDesign, Fallback = fallback };
    }

    // ------------------------------------------------------------------ enabled where

    /// <summary>Which mods are switched on, per collection.</summary>
    public static Dictionary<Guid, HashSet<string>> EnabledByCollection(IReadOnlyList<ModRecord> mods)
    {
        var map = new Dictionary<Guid, HashSet<string>>();

        foreach (var mod in mods)
        foreach (var state in mod.Ipc.Collections)
        {
            if (!map.TryGetValue(state.CollectionId, out var set))
                map[state.CollectionId] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (state.Enabled) set.Add(mod.Directory);
        }

        return map;
    }

    /// <summary>For each mod that is on somewhere, the collections it is on in.</summary>
    private static Dictionary<string, List<string>> EnabledAnywhere(IReadOnlyList<ModRecord> mods)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in mods)
        foreach (var state in mod.Ipc.Collections)
        {
            if (!state.Enabled) continue;

            if (!map.TryGetValue(mod.Directory, out var list))
                map[mod.Directory] = list = [];

            if (!list.Contains(state.CollectionName)) list.Add(state.CollectionName);
        }

        return map;
    }

    // ------------------------------------------------------------------ wording

    public static string Label(ItemVerdict verdict) => verdict switch
    {
        ItemVerdict.Covered => "modded here",
        ItemVerdict.Elsewhere => "modded in another collection",
        ItemVerdict.Owned => "you have a mod, switched on nowhere",
        _ => "the game's own",
    };
}
