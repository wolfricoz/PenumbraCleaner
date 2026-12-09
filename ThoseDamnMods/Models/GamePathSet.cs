using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>Builds the set of game paths that identifies a mod, for comparing mods.</summary>
//
// This is the identity key everything in duplicate detection groups on, so it lives here, pure and
// tested, rather than inside the file-reading service.
//
// Two decisions in it carry the weight:
//
// Entries are tagged by group and option, not left bare. Two mods with identical default files and
// completely different options are not the same mod, and an untagged set would say they were.
//
// Metadata edits are folded in as a digest. A mod that only changes EQDP entries has no files at
// all, and two mods with the same textures but different metadata are different mods. Leaving those
// out would have someone delete the one that was doing the real work.
public static class GamePathSet
{
    /// <summary>Separates the parts of a tagged entry. Not legal in a game path, so it cannot clash.</summary>
    private const char Unit = '\u001f';

    /// <summary>Lowercases and forward-slashes a game path, so two spellings of it agree.</summary>
    public static string Normalise(string gamePath) =>
        gamePath.Replace('\\', '/').Trim().ToLowerInvariant();

    /// <summary>One thing a mod changes, and the file of its own that does it, if any.</summary>
    //
    // Relative is empty for a file swap or a metadata edit, because neither has a file behind it.
    // That distinction is what lets the size-vector tier ask "and how big is each of these" without
    // having to know how an entry was built.
    public readonly record struct Entry(string Tagged, string Relative);

    /// <summary>Every distinct thing the mod changes, tagged by where it comes from, sorted.</summary>
    public static List<string> Collect(IReadOnlyList<ModContainer> containers)
    {
        var entries = Entries(containers);
        var list = new List<string>(entries.Count);

        foreach (var entry in entries) list.Add(entry.Tagged);

        return list;
    }

    /// <summary>
    /// The same set, keeping the file each entry points at. Sorted, distinct by tag.
    /// </summary>
    //
    // Collect is written in terms of this rather than the other way round, so there is exactly one
    // definition of how an entry is tagged. Two definitions that drifted apart would have the size
    // vector keyed differently from the path set it is meant to refine, and every comparison after
    // that would be quietly wrong.
    public static List<Entry> Entries(IReadOnlyList<ModContainer> containers)
    {
        var byTag = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var container in containers)
        {
            var prefix = container.GroupName.Length == 0 && container.OptionName.Length == 0
                ? ""
                : container.GroupName + Unit + container.OptionName + Unit;

            foreach (var pair in container.Files)
            {
                var tag = prefix + Normalise(pair.Key);

                // First writer wins, deterministically, because the set is distinct by tag and two
                // containers in one mod can point the same game path at different files.
                if (!byTag.ContainsKey(tag)) byTag[tag] = pair.Value;
            }

            foreach (var pair in container.FileSwaps)
                byTag.TryAdd($"{prefix}{Normalise(pair.Key)}{Unit}=>{Unit}{Normalise(pair.Value)}", "");

            if (container.ManipulationCount > 0)
                byTag.TryAdd($"{prefix}{Unit}meta{Unit}{container.ManipulationDigest}", "");
        }

        var tags = new List<string>(byTag.Keys);
        tags.Sort(StringComparer.Ordinal);

        var list = new List<Entry>(tags.Count);

        foreach (var tag in tags) list.Add(new Entry(tag, byTag[tag]));

        return list;
    }

    /// <summary>A digest of the whole set, used as the first grouping key for duplicates.</summary>
    public static ulong DigestOf(IReadOnlyList<string> sortedPaths) => Digest.OfSorted(sortedPaths);
}
