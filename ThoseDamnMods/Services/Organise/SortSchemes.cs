using System;
using System.Collections.Generic;
using System.Globalization;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;

namespace ThoseDamnMods.Services.Organise;

/// <summary>Works out where one mod belongs under a given scheme. Pure.</summary>
//
// Penumbra's sort tree gives each mod exactly one path, which is the constraint the whole feature is
// shaped around: the schemes are alternatives, not layers, so switching from Author to Type is not
// an addition but a replacement. That is why applying one takes a snapshot first.
//
// Every value that ends up in a path goes through PathRules, which is where "Applenzo | Holo"
// becomes a single folder rather than two nested ones.
public static class SortSchemes
{
    /// <summary>Where a mod should go, or why the scheme cannot say.</summary>
    public readonly record struct Target(string Path, bool Available, string Why)
    {
        public static Target No(string why) => new("", false, why);
    }

    /// <summary>Everything the schemes need that is not on the mod itself.</summary>
    public sealed class Context
    {
        public string AuthorTemplate { get; init; } = "Authors/{Author}/{Leaf}";
        public string AddedTemplate { get; init; } = "Added/{Year}/{YearMonth}/{Leaf}";
        public string TypeTemplate { get; init; } = "Type/{Category}/{Subcategory}/{Leaf}";
        public string CollectionTemplate { get; init; } = "Collections/{Collection}/{Leaf}";

        /// <summary>False when Penumbra's database gave us no usable dates.</summary>
        public bool DatesAvailable { get; init; }

        /// <summary>Where a mod goes when two or more collections have it switched on.</summary>
        public string InMultipleFolder { get; init; } = "_InMultiple";

        /// <summary>Where a mod goes when no collection has it switched on at all.</summary>
        public string UnusedFolder { get; init; } = "_Unused";
    }

    public static string Label(SortScheme scheme) => scheme switch
    {
        SortScheme.Author => "By author",
        SortScheme.Added => "By when it arrived",
        SortScheme.Type => "By what it changes",
        SortScheme.Collection => "By which collection uses it",
        _ => scheme.ToString(),
    };

    public static string Describe(SortScheme scheme) => scheme switch
    {
        SortScheme.Author => "One folder per author. All of them, with no lumping the long tail "
                           + "into a shared folder.",

        SortScheme.Added => "Year, then month, from the date Penumbra recorded when you imported "
                          + "the mod.",

        SortScheme.Type => "What the mod actually changes, worked out from the game paths it "
                         + "replaces — gear down to the body slot, hair, faces, animations and so on.",

        SortScheme.Collection => "The collection that has it switched on. A mod on in two or more "
                               + "goes in one shared folder, since it can only live in one place.",

        _ => "",
    };

    /// <summary>Whether a scheme can run at all right now, and why not when it cannot.</summary>
    public static Target Availability(SortScheme scheme, Context context)
    {
        // Filing eight hundred mods under Added/_Unknown is not organising them, so the scheme
        // refuses rather than produce one enormous folder.
        if (scheme == SortScheme.Added && !context.DatesAvailable)
            return Target.No("Penumbra's import dates are unavailable, so there is nothing to "
                           + "sort by. The Problems tab says why.");

        return new Target("", true, "");
    }

    /// <summary>Where this mod belongs under this scheme.</summary>
    public static Target For(SortScheme scheme, ModRecord mod, Context context)
    {
        var availability = Availability(scheme, context);

        if (!availability.Available) return availability;

        var values = Values(scheme, mod, context);
        var template = Template(scheme, context);

        var path = PathRules.Fill(template, values);

        return string.IsNullOrEmpty(path)
            ? Target.No("the template produced no path at all")
            : new Target(path, true, "");
    }

    private static string Template(SortScheme scheme, Context context) => scheme switch
    {
        SortScheme.Author => context.AuthorTemplate,
        SortScheme.Added => context.AddedTemplate,
        SortScheme.Type => context.TypeTemplate,
        SortScheme.Collection => context.CollectionTemplate,
        _ => context.AuthorTemplate,
    };

    /// <summary>
    /// The token values for one mod.
    ///
    /// Two kinds of emptiness, and PathRules treats them differently on purpose: null means "we do
    /// not know", which becomes a named _Unknown folder, and an empty string means "does not
    /// apply", which drops the folder entirely. So a mod with no author lands in Authors/_Unknown,
    /// while a mod with no subcategory gets Type/Hair/leaf rather than Type/Hair/_Unknown/leaf.
    /// </summary>
    private static Dictionary<string, string?> Values(
        SortScheme scheme, ModRecord mod, Context context)
    {
        var added = mod.Added?.ToLocalTime();

        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Leaf"] = Leaf(mod),
            ["Name"] = mod.Name,
            ["Author"] = Blank(mod.Author) ? null : mod.Author,
            ["Category"] = Categoriser.Label(mod.Category),
            ["Subcategory"] = mod.Subcategory,
            ["Year"] = added?.ToString("yyyy", CultureInfo.InvariantCulture),
            ["YearMonth"] = added?.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            ["Collection"] = Collection(mod, context),
            ["AgeBand"] = AgeBuckets.Label(mod.Age),
        };
    }

    /// <summary>
    /// The mod's own name as it should appear at the end of the path.
    /// </summary>
    //
    // Taken from the last segment of where the mod is now, not from meta.json. That is what keeps a
    // name somebody changed by hand: Penumbra's NameDefault flag tells us a leaf was renamed, and
    // rebuilding the path from the mod's real name would quietly undo that rename for every mod in
    // the library at once. Falling back to the name only matters for a mod with no path yet.
    public static string Leaf(ModRecord mod)
    {
        var path = mod.Ipc.SortPath;

        if (!string.IsNullOrWhiteSpace(path))
        {
            var cut = path.LastIndexOf('/');
            var leaf = cut < 0 ? path : path[(cut + 1)..];

            if (!Blank(leaf)) return leaf;
        }

        return Blank(mod.Name) ? mod.Directory : mod.Name;
    }

    /// <summary>
    /// Which collection folder a mod belongs in.
    ///
    /// Exactly one collection gives that collection's name. Two or more cannot each have it, since
    /// a mod has one path, so they share a folder rather than the plugin picking a winner. None at
    /// all goes under the unused folder, which is the same place the clean-up files things, so the
    /// two features agree about where a forgotten mod lives.
    /// </summary>
    private static string Collection(ModRecord mod, Context context)
    {
        string? only = null;
        var count = 0;

        foreach (var state in mod.Ipc.Collections)
        {
            if (!state.Enabled) continue;

            // The Temporary flag is read by position out of an undocumented tuple, so nothing is
            // decided by it anywhere in this plugin - see UsageAnalyser.Judge for the reasoning.
            count++;

            if (count == 1) only = state.CollectionName;
        }

        if (count == 0) return context.UnusedFolder;

        return count == 1 ? only ?? context.UnusedFolder : context.InMultipleFolder;
    }

    private static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);

    /// <summary>Fills a template against one made-up mod, for the live preview in the settings.</summary>
    public static string Sample(string template, bool datesAvailable)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Leaf"] = "Bibo+ Body",
            ["Name"] = "Bibo+ Body",
            ["Author"] = "Applenzo | Holo",
            ["Category"] = "Customisation",
            ["Subcategory"] = "",
            ["Year"] = datesAvailable ? "2026" : null,
            ["YearMonth"] = datesAvailable ? "2026-03" : null,
            ["Collection"] = "Alice 2026",
            ["AgeBand"] = "Last six months",
        };

        return PathRules.Fill(template, values);
    }
}
