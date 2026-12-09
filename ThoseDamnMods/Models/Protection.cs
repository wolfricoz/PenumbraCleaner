using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>Works out which mods clean-up is not allowed to offer at all.</summary>
//
// Two sources, deliberately kept apart from each other in config and joined only here: the folder
// names the user typed into this plugin's settings, and the stars the user set in Penumbra long
// before this plugin existed. The second is the interesting one. It is the only signal in the whole
// library where someone has already said which mods matter, and reading it means the librarian does
// not have to be told twice.
//
// Applied to clean-up and not to sorting, on purpose. Filing a starred mod under its author is
// harmless and probably wanted; putting it on a deletion list is not. Conflating the two would mean
// starring a mod quietly excluded it from being organised, which nobody asked for.
public static class Protection
{
    /// <summary>The folder names clean-up must leave alone, with why each one is on the list.</summary>
    public static Dictionary<string, string> Reasons(
        IEnumerable<string> named,
        IEnumerable<ModRecord> mods,
        bool includeFavourites)
    {
        var reasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var directory in named)
        {
            var trimmed = (directory ?? "").Trim();

            if (trimmed.Length == 0) continue;

            reasons[trimmed] = "on the never-touch list in this plugin's settings";
        }

        if (!includeFavourites) return reasons;

        foreach (var mod in mods)
        {
            if (!mod.Favourite) continue;

            // A mod can be both. The named list is this plugin's own setting and the more
            // deliberate of the two, so it keeps its reason rather than being overwritten.
            if (reasons.ContainsKey(mod.Directory)) continue;

            reasons[mod.Directory] = mod.Note.Length > 0
                ? $"starred in Penumbra — \"{Shorten(mod.Note)}\""
                : "starred in Penumbra";
        }

        return reasons;
    }

    /// <summary>Just the names, for the planners that only need to test membership.</summary>
    public static HashSet<string> Set(
        IEnumerable<string> named,
        IEnumerable<ModRecord> mods,
        bool includeFavourites) =>
        new(Reasons(named, mods, includeFavourites).Keys, StringComparer.OrdinalIgnoreCase);

    /// <summary>A note cut down to something that fits on one row.</summary>
    private static string Shorten(string note)
    {
        var text = note.Replace('\r', ' ').Replace('\n', ' ').Trim();

        return text.Length <= 60 ? text : text[..60].TrimEnd() + "...";
    }
}
