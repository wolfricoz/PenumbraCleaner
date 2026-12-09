using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ThoseDamnMods.Models;

/// <summary>Turns authors, categories and dates into folder names Penumbra will accept.</summary>
//
// This is the part that bites. Penumbra's sort tree uses '/' as its separator and writes the result
// into its own JSON, so a '/' inside an author name does not produce a folder called "A / B" — it
// silently produces a folder A containing a folder B. Real author strings in a real library include
// "Applenzo | Holo", and real mod folders include "[Pocky] Chainveil Halter [LavaBod-LaRue-RueEXQB]"
// and "hs-Houdini [Pythia, Tre & YAB-1.0.0-34I". So every value substituted into a path goes through
// Sanitise first, and nothing is ever concatenated raw.
public static class PathRules
{
    public const int MaxSegmentLength = 64;
    public const int MaxPathLength = 200;
    public const int MaxSegments = 12;

    /// <summary>Stands in for a value we have nothing for, rather than an empty segment.</summary>
    public const string Unknown = "_Unknown";

    private static readonly char[] Invalid = ['/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Makes one path segment safe. Never returns empty, and never returns something containing a
    /// separator, so the caller cannot accidentally deepen the tree.
    /// </summary>
    public static string Sanitise(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Unknown;

        var sb = new StringBuilder(value.Length);

        foreach (var ch in value)
        {
            if (char.IsControl(ch)) { sb.Append('_'); continue; }

            var bad = false;
            foreach (var c in Invalid)
                if (ch == c) { bad = true; break; }

            sb.Append(bad ? '_' : ch);
        }

        var collapsed = CollapseUnderscores(sb.ToString());

        // Windows cannot hold a name ending in a dot or a space, and Penumbra will hand the segment
        // to the filesystem eventually.
        var trimmed = collapsed.Trim().Trim('.').Trim();

        if (trimmed.Length == 0) return Unknown;

        if (Reserved.Contains(StripExtension(trimmed))) trimmed += "_";

        return trimmed.Length <= MaxSegmentLength ? trimmed : Truncate(trimmed);
    }

    /// <summary>
    /// Shortens an over-long segment and tags it with a digest of the original.
    ///
    /// Two authors sharing a long prefix would otherwise collapse onto the same folder and have
    /// their mods silently mixed together, so the digest is what keeps them apart.
    /// </summary>
    private static string Truncate(string value)
    {
        const int keep = MaxSegmentLength - 5; // room for "_" plus four hex digits

        var digest = StableDigest(value) & 0xFFFF;

        return string.Concat(
            value.AsSpan(0, keep).TrimEnd().TrimEnd('.'),
            "_",
            digest.ToString("x4", CultureInfo.InvariantCulture));
    }

    private static string StripExtension(string value)
    {
        var dot = value.IndexOf('.');
        return dot < 0 ? value : value[..dot];
    }

    private static string CollapseUnderscores(string value)
    {
        if (!value.Contains("__", StringComparison.Ordinal)) return value;

        var sb = new StringBuilder(value.Length);
        var lastWasUnderscore = false;

        foreach (var ch in value)
        {
            if (ch == '_')
            {
                if (lastWasUnderscore) continue;
                lastWasUnderscore = true;
            }
            else
            {
                lastWasUnderscore = false;
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    /// <summary>
    /// FNV-1a, so a truncated segment's suffix is the same on every machine and every run.
    ///
    /// String.GetHashCode is randomised per process, which would make the same author produce a
    /// different folder on each restart.
    /// </summary>
    public static uint StableDigest(string value)
    {
        var hash = 2166136261u;

        foreach (var ch in value)
        {
            hash ^= ch;
            hash *= 16777619u;
        }

        return hash;
    }

    /// <summary>Joins already-sanitised segments, enforcing the depth and length caps.</summary>
    //
    // Both caps drop interior segments and keep the leaf. The leaf is the mod's own name, so losing
    // it would leave a folder full of mods all called the same thing.
    public static string Join(IReadOnlyList<string> segments)
    {
        var kept = new List<string>(segments.Count);

        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment)) continue;
            kept.Add(segment);
        }

        if (kept.Count == 0) return Unknown;

        if (kept.Count > MaxSegments)
        {
            var leaf = kept[^1];
            kept.RemoveRange(MaxSegments - 1, kept.Count - (MaxSegments - 1));
            kept.Add(leaf);
        }

        var path = string.Join('/', kept);

        while (kept.Count > 2 && path.Length > MaxPathLength)
        {
            kept.RemoveAt(kept.Count - 2);
            path = string.Join('/', kept);
        }

        // Two segments left and still too long: the leaf alone is more use than a truncated parent.
        if (path.Length > MaxPathLength && kept.Count == 2)
        {
            kept.RemoveAt(0);
            path = kept[0];
        }

        return path.Length <= MaxPathLength ? path : path[..MaxPathLength].TrimEnd('/');
    }

    /// <summary>
    /// Fills a scheme template, sanitising every substituted value.
    ///
    /// Tokens are case-insensitive, and a value's own kind of emptiness decides what happens to the
    /// segment holding it:
    ///
    /// <list type="bullet">
    /// <item>null means "we do not know this" and becomes <see cref="Unknown"/>, so a mod with no
    /// author lands in Authors/_Unknown rather than being filed at the top with everything else
    /// that is missing something.</item>
    /// <item>an empty string means "this does not apply here" and drops the segment entirely, so a
    /// mod with no subcategory gets Type/Hair/leaf and not Type/Hair/_Unknown/leaf.</item>
    /// </list>
    ///
    /// Those two cases look alike and read completely differently in a folder tree, which is why
    /// callers are made to choose between them.
    ///
    /// The scan is strictly left to right and never re-reads what it just wrote. That is not a
    /// micro-optimisation: an author named literally "{Author}" would otherwise be substituted
    /// into itself forever.
    /// </summary>
    public static string Fill(string template, IReadOnlyDictionary<string, string?> values)
    {
        var rawSegments = (template ?? "").Split('/', StringSplitOptions.TrimEntries);
        var outSegments = new List<string>(rawSegments.Length);

        foreach (var raw in rawSegments)
        {
            if (raw.Length == 0) continue;

            var substituted = Substitute(raw, values, out var hasContent);

            // A segment that was nothing but tokens, all of which turned out not to apply, is not
            // a segment. Sanitise would otherwise turn it into _Unknown and keep it.
            if (!hasContent) continue;

            outSegments.Add(Sanitise(substituted));
        }

        return Join(outSegments);
    }

    /// <summary>Replaces every {Token} in one segment, in a single pass over the input.</summary>
    private static string Substitute(
        string segment,
        IReadOnlyDictionary<string, string?> values,
        out bool hasContent)
    {
        hasContent = false;

        if (segment.IndexOf('{') < 0)
        {
            hasContent = segment.Trim().Length > 0;
            return segment;
        }

        var sb = new StringBuilder(segment.Length);
        var i = 0;

        while (i < segment.Length)
        {
            if (segment[i] != '{')
            {
                if (!char.IsWhiteSpace(segment[i])) hasContent = true;

                sb.Append(segment[i++]);
                continue;
            }

            var close = segment.IndexOf('}', i + 1);

            if (close < 0)
            {
                // An unclosed brace is a typo in the template, not a token. Keep it verbatim.
                sb.Append(segment.AsSpan(i));
                hasContent = true;
                break;
            }

            var name = segment[(i + 1)..close];

            if (!TryResolve(values, name, out var replacement))
            {
                // An unrecognised token is left as written, so a typo shows up in the preview
                // instead of quietly vanishing from the path.
                sb.Append(segment.AsSpan(i, close - i + 1));
                hasContent = true;
            }
            else if (replacement is null)
            {
                // Known token, nothing behind it: name the gap rather than leave one.
                sb.Append(Unknown);
                hasContent = true;
            }
            else if (replacement.Trim().Length > 0)
            {
                sb.Append(Sanitise(replacement));
                hasContent = true;
            }

            // An empty replacement appends nothing and claims no content, so a segment made only of
            // such tokens is dropped by the caller.

            i = close + 1;
        }

        return sb.ToString();
    }

    private static bool TryResolve(
        IReadOnlyDictionary<string, string?> values, string name, out string? replacement)
    {
        foreach (var pair in values)
        {
            if (!string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) continue;

            replacement = pair.Value;
            return true;
        }

        replacement = null;
        return false;
    }
}
