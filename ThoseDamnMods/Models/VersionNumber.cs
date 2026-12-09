using System;
using System.Collections.Generic;
using System.Globalization;

namespace ThoseDamnMods.Models;

/// <summary>A mod version read leniently, because mod authors write them however they like.</summary>
//
// "1.0", "v1.0", "1.0.0", "2.3b", "1.2 (fixed)" and "" all turn up in a real library. So this parses
// what it can and says when it could not, rather than throwing or pretending "2.3b" is 0.
//
// Component-wise comparison with missing components as zero, which is the only reading that makes
// 1.2 < 1.10 come out right. Doing it as a decimal - the obvious shortcut - says 1.2 > 1.10, and
// would offer to delete the newer mod.
public readonly record struct VersionNumber(int[] Parts, string Suffix, bool Parsed)
    : IComparable<VersionNumber>
{
    public static VersionNumber None => new([], "", false);

    public static VersionNumber Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return None;

        var trimmed = text.Trim();

        // A leading "v" or "version" is decoration, not part of the number.
        if (trimmed.StartsWith("version", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed["version".Length..].TrimStart('.', ' ', '-');
        else if (trimmed.Length > 1 && (trimmed[0] == 'v' || trimmed[0] == 'V'))
            trimmed = trimmed[1..].TrimStart('.', ' ', '-');

        var parts = new List<int>();
        var at = 0;

        while (at < trimmed.Length)
        {
            if (!char.IsAsciiDigit(trimmed[at])) break;

            var start = at;

            while (at < trimmed.Length && char.IsAsciiDigit(trimmed[at])) at++;

            // A component longer than nine digits is a date or a build stamp, not a version part,
            // and parsing it into an int would overflow.
            var slice = trimmed[start..at];

            if (slice.Length > 9 || !int.TryParse(slice, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var value))
            {
                parts.Clear();
                break;
            }

            parts.Add(value);

            if (at < trimmed.Length && trimmed[at] == '.') at++;
            else break;
        }

        if (parts.Count == 0) return new VersionNumber([], trimmed, false);

        return new VersionNumber([.. parts], trimmed[at..].Trim(), true);
    }

    /// <summary>
    /// Orders two versions. An unparseable one always sorts below a parseable one.
    /// </summary>
    //
    // Deliberately not "unparseable sorts last". The highest version in a group becomes the keeper,
    // and promoting something we could not read to keeper would be guessing with somebody's files.
    public int CompareTo(VersionNumber other)
    {
        if (!Parsed || !other.Parsed)
        {
            if (Parsed) return 1;
            if (other.Parsed) return -1;

            return string.Compare(Suffix, other.Suffix, StringComparison.OrdinalIgnoreCase);
        }

        var length = Math.Max(Parts.Length, other.Parts.Length);

        for (var i = 0; i < length; i++)
        {
            var mine = i < Parts.Length ? Parts[i] : 0;
            var theirs = i < other.Parts.Length ? other.Parts[i] : 0;

            if (mine != theirs) return mine.CompareTo(theirs);
        }

        // 1.0 and 1.0.0 are the same version. A suffix only breaks a tie between equal numbers,
        // and even then alphabetically, which is a guess - so the caller breaks real ties on dates.
        return string.Compare(Suffix, other.Suffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Component-wise, so 1.0 and 1.0.0 are equal.
    /// </summary>
    //
    // Written out because a record struct holding an array would otherwise compare the array by
    // reference, and two separately parsed copies of "1.0" would come out unequal. Nothing here
    // relies on that today, but a trap that costs nothing to remove should be removed.
    public bool Equals(VersionNumber other) => CompareTo(other) == 0;

    public override int GetHashCode()
    {
        // Trailing zeroes do not count, for the same reason 1.0 == 1.0.0.
        var last = Parts.Length - 1;

        while (last >= 0 && Parts[last] == 0) last--;

        var hash = new HashCode();

        for (var i = 0; i <= last; i++) hash.Add(Parts[i]);

        hash.Add(Suffix, StringComparer.OrdinalIgnoreCase);
        hash.Add(Parsed);

        return hash.ToHashCode();
    }

    public override string ToString() =>
        Parsed ? string.Join(".", Parts) + (Suffix.Length > 0 ? " " + Suffix : "") : Suffix;
}
