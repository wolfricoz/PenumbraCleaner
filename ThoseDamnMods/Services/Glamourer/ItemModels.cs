using System;
using System.Collections.Generic;
using Lumina.Excel.Sheets;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Glamourer;

/// <summary>Turns the item ids in a Glamourer design into the models a mod would change.</summary>
//
// A design stores an item row id and nothing else - no name, no model - so this is the only step
// in the whole plugin that reads the game's own data. One sheet, one row per piece of gear a
// design sets, which on the library this was written against is about 1,100 lookups once per scan.
//
// Both facts this relies on were checked against the real sheet rather than taken on trust:
//
//   row 22373  Faerie Tale Princess's Dress  ModelMain 0x0000000000011797  -> set 6039, variant 1
//   row 30811  Tsukuyomi's Moonlit Longsword ModelMain 0x00000002006900C9  -> set  201, body  105
//
// so the model set is the low 16 bits of ModelMain in both cases, and the library's own paths
// confirm the other half: chara/equipment/e6039 is how a mod says it changes that dress.
public static class ItemModels
{
    /// <summary>Resolves every piece every design sets, once, in one pass over the sheet.</summary>
    public static Dictionary<DesignItem, ItemModel> Resolve(IEnumerable<DesignFacts> designs)
    {
        var resolved = new Dictionary<DesignItem, ItemModel>();

        var sheet = Sheet();

        if (sheet is null) return resolved;

        foreach (var design in designs)
        foreach (var item in design.Items)
        {
            if (resolved.ContainsKey(item)) continue;

            resolved[item] = One(sheet, item);
        }

        return resolved;
    }

    private static ItemModel One(Lumina.Excel.ExcelSheet<Item> sheet, DesignItem item)
    {
        try
        {
            // Row ids are uint. Glamourer's "nothing in this slot" markers sit just under
            // uint.MaxValue and the reader already drops them, but the cast is still guarded
            // because a packed bonus-item value would otherwise wrap into a real row.
            if (item.ItemId > uint.MaxValue) return ItemModel.Unknown;

            if (!sheet.TryGetRow((uint)item.ItemId, out var row)) return ItemModel.Unknown;

            // An offhand uses the item's secondary model when it has one, which is what the game
            // does for a paired weapon. A shield has none and falls back to the main model.
            var model = item.Slot == "OffHand" && (ushort)row.ModelSub != 0
                ? row.ModelSub
                : row.ModelMain;

            return new ItemModel(row.Name.ExtractText(), (ushort)model);
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: could not look up item {item.ItemId}.");

            return ItemModel.Unknown;
        }
    }

    private static Lumina.Excel.ExcelSheet<Item>? Sheet()
    {
        try
        {
            return Svc.Data.GetExcelSheet<Item>();
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: the game's item sheet could not be opened.");

            return null;
        }
    }
}
