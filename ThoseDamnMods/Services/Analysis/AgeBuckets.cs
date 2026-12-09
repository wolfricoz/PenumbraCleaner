using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Analysis;

/// <summary>Turns an import date into a band someone can act on.</summary>
//
// Pure, and takes "now" as an argument rather than reading the clock. That is what makes the
// boundaries testable at all: a bucketing function that calls DateTimeOffset.UtcNow can only be
// tested by choosing inputs relative to the real date, which stops being true tomorrow.
//
// All the arithmetic is on DateTimeOffset, so every span is absolute. A mod imported the hour the
// clocks went back is 7 days old seven days later, not 7 days and an hour, and never 6.
public static class AgeBuckets
{
    /// <summary>Anything older than this reads as a date misunderstood, not a date.</summary>
    //
    // Penumbra stores unix milliseconds. Read as seconds by mistake, every date in the library
    // lands within a day or two of 1970 - so one threshold catches the entire class of error
    // rather than leaving eight hundred rows all claiming to predate the game by decades.
    private static readonly DateTimeOffset Plausible = new(2015, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The bands in order, oldest last, for stable grouping in reports and menus.</summary>
    public static readonly AgeBucket[] Order =
    [
        AgeBucket.ThisWeek,
        AgeBucket.ThisMonth,
        AgeBucket.ThreeMonths,
        AgeBucket.SixMonths,
        AgeBucket.ThisYear,
        AgeBucket.OverAYear,
        AgeBucket.OverTwoYears,
        AgeBucket.Unknown,
    ];

    /// <summary>Which band a date falls in, measured against the moment given.</summary>
    public static AgeBucket Of(DateTimeOffset? when, DateTimeOffset now)
    {
        if (when is null) return AgeBucket.Unknown;

        var days = (now - when.Value).TotalDays;

        // A date in the future is a clock that disagrees with itself, not an age. Treating it as
        // brand new is the reading that cannot mislead: it will never be offered for clean-up.
        if (days < 7) return AgeBucket.ThisWeek;
        if (days < 31) return AgeBucket.ThisMonth;
        if (days < 92) return AgeBucket.ThreeMonths;
        if (days < 183) return AgeBucket.SixMonths;
        if (days < 366) return AgeBucket.ThisYear;
        if (days < 731) return AgeBucket.OverAYear;

        return AgeBucket.OverTwoYears;
    }

    /// <summary>Whole days old, or -1 when there is no date.</summary>
    public static int DaysOld(DateTimeOffset? when, DateTimeOffset now) =>
        when is null ? -1 : Math.Max(0, (int)(now - when.Value).TotalDays);

    public static string Label(AgeBucket bucket) => bucket switch
    {
        AgeBucket.ThisWeek => "This week",
        AgeBucket.ThisMonth => "This month",
        AgeBucket.ThreeMonths => "Last three months",
        AgeBucket.SixMonths => "Last six months",
        AgeBucket.ThisYear => "Last year",
        AgeBucket.OverAYear => "One to two years",
        AgeBucket.OverTwoYears => "Over two years",
        _ => "Date unknown",
    };

    /// <summary>
    /// True when a date is too early to be a real import, so the units are being misread.
    ///
    /// Checked against the newest date in the library rather than each one. A single mod can
    /// genuinely carry a nonsense date; the newest of eight hundred cannot.
    /// </summary>
    public static bool LooksLikeSeconds(DateTimeOffset? newest) =>
        newest is not null && newest.Value < Plausible;

    /// <summary>Counts the mods in each band, in the order above.</summary>
    public static List<KeyValuePair<AgeBucket, int>> Tally(IReadOnlyList<ModRecord> mods)
    {
        var counts = new Dictionary<AgeBucket, int>();

        foreach (var mod in mods)
            counts[mod.Age] = counts.GetValueOrDefault(mod.Age) + 1;

        var result = new List<KeyValuePair<AgeBucket, int>>(Order.Length);

        foreach (var bucket in Order)
            if (counts.TryGetValue(bucket, out var n))
                result.Add(new KeyValuePair<AgeBucket, int>(bucket, n));

        return result;
    }
}
