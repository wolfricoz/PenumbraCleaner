using System;
using System.Collections.Generic;
using System.Globalization;

namespace ThoseDamnMods.Models;

/// <summary>Stable 64-bit digests, for grouping mods by what they contain.</summary>
//
// FNV-1a, chosen because it is stable across processes and machines. String.GetHashCode is
// randomised per process, so a cache written in one session would miss every entry in the next.
//
// These digests group candidates; they never decide on their own that two mods are the same. An
// identical-file-set verdict always ends in comparing real file content, and the user confirms it in
// a preview before anything happens. So a collision costs a wasted comparison, not a lost mod.
public static class Digest
{
    private const ulong Offset = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;

    public static ulong Of(string? value)
    {
        var hash = Offset;

        if (value is null) return hash;

        foreach (var ch in value)
        {
            hash ^= ch;
            hash *= Prime;
        }

        return hash;
    }

    /// <summary>Folds one digest into another, so order matters and content accumulates.</summary>
    public static ulong Combine(ulong running, ulong next)
    {
        unchecked
        {
            running ^= next + 0x9E3779B97F4A7C15UL + (running << 6) + (running >> 2);
            return running;
        }
    }

    /// <summary>
    /// Digests a list in a fixed order, so two equal sets always agree.
    ///
    /// The sort is the point. Penumbra writes its JSON in whatever order it holds things, and two
    /// byte-identical re-imports can list the same files differently.
    /// </summary>
    public static ulong OfSorted(IEnumerable<string> values)
    {
        var sorted = new List<string>();

        foreach (var value in values) sorted.Add(value ?? "");

        sorted.Sort(StringComparer.Ordinal);

        var hash = Offset;

        foreach (var value in sorted) hash = Combine(hash, Of(value));

        return hash;
    }

    public static string ToHex(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);
}
