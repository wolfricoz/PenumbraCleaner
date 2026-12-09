using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Penumbra;

/// <summary>Works out what a changed-items value is, since Penumbra does not say.</summary>
//
// GetChangedItems hands back Dictionary<string, object?>. The key is an item name; the value is
// whatever Penumbra felt like, and its type is not part of the documented API. A uint icon is in
// there somewhere - Penumbra's own DTO classes convert a uint to ChangedItemIcon - but the exact
// shape is not knowable from the outside.
//
// So this tries several readings in a fixed order, remembers which one worked, and falls back to
// categorising by game path when none of them do. Categorisation is never load-bearing for anything
// destructive, so a miss here costs a wrong folder name and nothing worse.
public static class ChangedItemReader
{
    /// <summary>Pulls whatever icons we can out of one mod's changed-items payload.</summary>
    public static List<ChangedItemIcon> ReadIcons(
        Dictionary<string, object?> payload, ref ChangedItemsStrategy strategy)
    {
        var icons = new List<ChangedItemIcon>(payload.Count);

        foreach (var pair in payload)
        {
            if (pair.Value is null) continue;

            var icon = ReadOne(pair.Value, ref strategy);

            if (icon is not null) icons.Add(icon.Value);
        }

        return icons;
    }

    /// <summary>
    /// Reads one value, trying the strategy that worked last time first.
    ///
    /// Sticking with a known-good strategy keeps the common case to one type check instead of five,
    /// which matters when this runs over tens of thousands of changed items.
    /// </summary>
    private static ChangedItemIcon? ReadOne(object value, ref ChangedItemsStrategy strategy)
    {
        if (strategy is not ChangedItemsStrategy.Unprobed and not ChangedItemsStrategy.Unreadable)
        {
            var known = Attempt(value, strategy);
            if (known is not null) return known;
        }

        foreach (var candidate in new[]
                 {
                     ChangedItemsStrategy.DirectNumber,
                     ChangedItemsStrategy.NamedMember,
                     ChangedItemsStrategy.TupleItem1,
                     ChangedItemsStrategy.JsonToken,
                 })
        {
            var icon = Attempt(value, candidate);

            if (icon is null) continue;

            if (strategy != candidate)
            {
                Svc.Log.Information($"TDMD: reading Penumbra's changed items as {candidate} "
                                  + $"({Ipc.Describe(value)}).");
                strategy = candidate;
            }

            return icon;
        }

        if (strategy == ChangedItemsStrategy.Unprobed)
        {
            Svc.Log.Information("TDMD: could not read an icon out of Penumbra's changed items "
                              + $"({Ipc.Describe(value)}); categorising by game path instead.");
            strategy = ChangedItemsStrategy.Unreadable;
        }

        return null;
    }

    private static ChangedItemIcon? Attempt(object value, ChangedItemsStrategy how) => how switch
    {
        // The value is the icon itself, as a number or a boxed enum.
        ChangedItemsStrategy.DirectNumber => AsIcon(Ipc.AsInt(value)),

        // It is an object carrying the icon under one of these names.
        ChangedItemsStrategy.NamedMember =>
            AsIcon(Ipc.AsInt(Ipc.ReadMember(value, "Icon", "ChangedItemIcon", "Type"))),

        // It is a tuple, and the icon is the first element.
        ChangedItemsStrategy.TupleItem1 => AsIcon(Ipc.AsInt(Ipc.ReadMember(value, "Item1"))),

        // It went through a JSON round trip on the way over. ReadMember handles tokens too, so this
        // differs only in which names it looks for.
        ChangedItemsStrategy.JsonToken =>
            AsIcon(Ipc.AsInt(Ipc.ReadMember(value, "Icon", "Item1", "Type", "Value"))),

        _ => null,
    };

    /// <summary>
    /// Keeps a number only if it is an icon we recognise.
    ///
    /// Without this the first strategy would "succeed" on any integer at all - a row count, an item
    /// id - and lock itself in as the answer.
    /// </summary>
    private static ChangedItemIcon? AsIcon(int? raw)
    {
        if (raw is null) return null;
        if (raw < 0 || raw > (int)ChangedItemIcon.Emote) return null;

        var icon = (ChangedItemIcon)raw.Value;

        return icon == ChangedItemIcon.None ? null : icon;
    }
}
