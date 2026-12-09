using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>Which part of a character a slot is, and so which path family it uses.</summary>
//
// The distinction matters because the game keeps the three in different places: equipment under
// chara/equipment/e####, accessories under chara/accessory/a####, weapons under chara/weapon/w####.
// A mod is matched to an item by which of those its game paths mention, so the slot has to say
// which family to look in.
public enum SlotFamily
{
    Equipment,
    Accessory,
    Weapon,
}

/// <summary>One thing a Glamourer design puts on a character.</summary>
public readonly record struct DesignItem(string Slot, ulong ItemId, SlotFamily Family);

/// <summary>An item id turned into the model set a mod would have to change, and its name.</summary>
//
// Confirmed against the game's own Item sheet rather than assumed: the model set is the low 16 bits
// of ModelMain, so the Faerie Tale Princess's Dress (row 22373, ModelMain 0x11797) is set 6039 and
// lives at chara/equipment/e6039. An offhand uses ModelSub instead when the item has one, which is
// what the game itself does.
public readonly record struct ItemModel(string Name, int SetId)
{
    public bool Known => SetId > 0;

    public static ItemModel Unknown => new("", 0);
}

/// <summary>One Glamourer design, as its own file on disk describes it.</summary>
//
// Read from disk rather than over IPC on purpose. Glamourer does expose a design as a JObject, but
// a JObject is a Newtonsoft type and handing one across the plugin boundary drags another plugin's
// assembly into this one's load context - the same reason the Penumbra reader avoids its NuGet
// package. The files are plain JSON in a documented shape and work whether Glamourer is loaded or
// not, so there is nothing to gain and a load-context problem to lose.
public sealed class DesignFacts
{
    public Guid Id { get; init; }

    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    public List<string> Tags { get; init; } = [];

    /// <summary>Whether it is on the quick design bar, which is a fair proxy for "actually used".</summary>
    public bool QuickDesign { get; init; }

    public DateTimeOffset? LastEdit { get; init; }

    /// <summary>The slots this design actually applies, with the sentinels left out.</summary>
    public List<DesignItem> Items { get; init; } = [];

    /// <summary>
    /// Mod folders the design itself names, when it was imported with any.
    ///
    /// Almost always empty: 2 of the 204 designs this was written against carry one, both from a
    /// character package import. When present it is the strongest possible signal, because it is
    /// the design saying outright which mods it expects.
    /// </summary>
    public List<string> DeclaredMods { get; init; } = [];
}

/// <summary>One of Glamourer's automation sets: a character, and the designs tied to it.</summary>
//
// This is the bridge to Penumbra. The set names a character, and Penumbra's active_collections.json
// assigns collections to characters by exactly the same name, so going from "this design" to "the
// collection that will be live when it is applied" is one join through a player name.
public sealed class AutomationSet
{
    public string Name { get; init; } = "";

    public string PlayerName { get; init; } = "";

    public bool Enabled { get; init; }

    public List<Guid> Designs { get; init; } = [];
}

/// <summary>Everything read out of Glamourer's own folder.</summary>
public sealed class DesignLayout
{
    public List<DesignFacts> Designs { get; init; } = [];

    public List<AutomationSet> Automation { get; init; } = [];

    public List<ReadProblem> Problems { get; init; } = [];

    public bool Read { get; init; }

    public string Note { get; init; } = "";

    public static DesignLayout Unread(string note) => new() { Note = note };
}

/// <summary>What one piece of one design means for one collection.</summary>
//
// Four readings rather than "fine" and "broken", because the difference between them is the whole
// value of this check. "A mod for this exists but is off" sounds like a problem and is usually not
// one: most of a library replaces the same few model sets with different outfits, so there is
// almost always some mod for whatever a design is wearing. The reading that is worth acting on is
// narrower - the mod is switched on somewhere else, which means a different collection was the one
// this design was built against.
public enum ItemVerdict
{
    /// <summary>A mod that changes this piece is on in this collection. It will look modded.</summary>
    Covered,

    /// <summary>A mod that changes it is on in another collection, but not this one.</summary>
    Elsewhere,

    /// <summary>A mod that changes it is in the library but switched on nowhere.</summary>
    Owned,

    /// <summary>Nothing in the library changes it, so it will look as the game made it.</summary>
    Vanilla,
}

/// <summary>One slot of one design, judged against one collection.</summary>
public sealed class DesignItemCheck
{
    public string Slot { get; init; } = "";

    public ulong ItemId { get; init; }

    /// <summary>The item's name out of the game's own sheet, when it could be looked up.</summary>
    public string ItemName { get; init; } = "";

    /// <summary>The model set a mod has to change to affect this piece.</summary>
    public int SetId { get; init; }

    public ItemVerdict Verdict { get; init; }

    /// <summary>Mods in the library that change this piece, on or off.</summary>
    public List<string> ModsThatChangeIt { get; init; } = [];

    /// <summary>Of those, the ones switched on in the collection being checked.</summary>
    public List<string> EnabledHere { get; init; } = [];

    /// <summary>Collections where one of those mods is switched on, for the Elsewhere case.</summary>
    public List<string> OnInstead { get; init; } = [];

    public string Label => ItemName.Length > 0 ? ItemName : $"item {ItemId}";
}

/// <summary>How well one collection dresses one design: pieces covered out of pieces worn.</summary>
public readonly record struct CollectionFit(
    Guid CollectionId,
    string CollectionName,
    int Covered,
    int Of)
{
    public double Share => Of > 0 ? (double)Covered / Of : 0;
}

/// <summary>One design checked against the collection that would really be live for it.</summary>
public sealed class DesignCheck
{
    public Guid DesignId { get; init; }

    public string DesignName { get; init; } = "";

    public bool QuickDesign { get; init; }

    /// <summary>The character this was checked for, when an automation set named one.</summary>
    public string Character { get; init; } = "";

    public string CollectionName { get; init; } = "";

    public Guid CollectionId { get; init; }

    /// <summary>Why this collection was the one checked: an automation set, or the default.</summary>
    public string Because { get; init; } = "";

    public List<DesignItemCheck> Items { get; init; } = [];

    /// <summary>Every collection scored against this design, best first.</summary>
    public List<CollectionFit> Fits { get; init; } = [];

    /// <summary>Mod folders the design named outright that are not switched on here.</summary>
    public List<string> DeclaredButOff { get; init; } = [];

    public int Count(ItemVerdict verdict)
    {
        var n = 0;

        foreach (var item in Items)
            if (item.Verdict == verdict) n++;

        return n;
    }

    public int Covered => Count(ItemVerdict.Covered);

    /// <summary>The collection that dresses this design best, when it beats the live one.</summary>
    public CollectionFit? Better
    {
        get
        {
            if (Fits.Count == 0) return null;

            var best = Fits[0];

            return best.Covered > Covered && best.CollectionId != CollectionId ? best : null;
        }
    }

    /// <summary>True when nothing about this design needs the user's attention.</summary>
    public bool Fine => DeclaredButOff.Count == 0 && Better is null;

    /// <summary>The one line the row leads with, in the user's terms rather than ours.</summary>
    public string Headline
    {
        get
        {
            if (DeclaredButOff.Count > 0)
                return $"{DeclaredButOff.Count} mod(s) this design asks for by name are switched off";

            if (Better is { } better)
                return $"looks made for \"{better.CollectionName}\" "
                     + $"({better.Covered} of {Items.Count} pieces), "
                     + $"but \"{CollectionName}\" covers {Covered}";

            if (Items.Count == 0) return "this design does not set any gear";

            return Covered == 0
                ? "every piece is the game's own, which may well be what you wanted"
                : $"{Covered} of {Items.Count} pieces come from mods that are switched on";
        }
    }
}

/// <summary>Every design checked against the collection that would be live for it.</summary>
public sealed class DesignReport
{
    public List<DesignCheck> Checks { get; init; } = [];

    public bool Ran { get; init; }

    public string Note { get; init; } = "";

    public List<ReadProblem> Problems { get; init; } = [];

    /// <summary>How many pieces could not be found in the game's item sheet.</summary>
    //
    // Reported rather than hidden. Glamourer stores bonus items and a few weapons as packed values
    // that are not plain item rows, and a design using one is a design this check is silent about -
    // worth saying out loud rather than counting as "nothing to see".
    public int UnknownItems { get; init; }

    public int Troubled
    {
        get
        {
            var n = 0;

            foreach (var check in Checks)
                if (!check.Fine) n++;

            return n;
        }
    }

    public static DesignReport Skipped(string note) => new() { Note = note };
}
