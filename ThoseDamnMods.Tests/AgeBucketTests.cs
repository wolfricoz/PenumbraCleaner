using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;

namespace ThoseDamnMods.Tests;

/// <summary>Checks the age bands, the boundaries, and the units sanity check.</summary>
public static class AgeBucketTests
{
    // A fixed "now" so the boundaries can be asserted at all. Bucketing that reads the clock can
    // only be tested relative to today, which stops being a test tomorrow.
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    public static void Run()
    {
        Boundaries();
        MissingDates();
        UnixMilliseconds();
        OffsetsDoNotMatter();
        SecondsMistakenForMilliseconds();
        Tallying();
    }

    private static void Boundaries()
    {
        Harness.Case("Age bands fall on the days they claim to");

        Harness.Equal("today is this week", AgeBucket.ThisWeek, At(0));
        Harness.Equal("six days is still this week", AgeBucket.ThisWeek, At(6));
        Harness.Equal("seven days is this month", AgeBucket.ThisMonth, At(7));
        Harness.Equal("thirty days is this month", AgeBucket.ThisMonth, At(30));
        Harness.Equal("thirty-one days is three months", AgeBucket.ThreeMonths, At(31));
        Harness.Equal("ninety-one days is three months", AgeBucket.ThreeMonths, At(91));
        Harness.Equal("ninety-two days is six months", AgeBucket.SixMonths, At(92));
        Harness.Equal("a hundred and eighty-three days is this year", AgeBucket.ThisYear, At(183));
        Harness.Equal("a year less a day is this year", AgeBucket.ThisYear, At(365));
        Harness.Equal("a year and a day is over a year", AgeBucket.OverAYear, At(366));
        Harness.Equal("two years less a day is over a year", AgeBucket.OverAYear, At(730));
        Harness.Equal("two years is over two years", AgeBucket.OverTwoYears, At(731));
        Harness.Equal("five years is over two years", AgeBucket.OverTwoYears, At(1825));

        // A date in the future means a clock that disagrees with itself. Reading it as brand new is
        // the one answer that cannot do harm: nothing will ever offer it for clean-up.
        Harness.Equal("a date in the future reads as brand new", AgeBucket.ThisWeek, At(-40));

        Harness.Equal("days old is counted whole", 91, AgeBuckets.DaysOld(Now.AddDays(-91), Now));
        Harness.Equal("a future date is nought days old", 0, AgeBuckets.DaysOld(Now.AddDays(-1), Now.AddDays(-2)));
        Harness.Equal("no date gives minus one", -1, AgeBuckets.DaysOld(null, Now));
    }

    private static void MissingDates()
    {
        Harness.Case("A mod with no date is not quietly filed as ancient");

        Harness.Equal("no date is unknown", AgeBucket.Unknown, AgeBuckets.Of(null, Now));
        Harness.Equal("unknown has its own label", "Date unknown", AgeBuckets.Label(AgeBucket.Unknown));
    }

    private static void UnixMilliseconds()
    {
        Harness.Case("Penumbra's unix milliseconds survive the trip");

        // 2026-06-01T00:00:00Z in milliseconds.
        var mod = new LocalModData { Id = "x", ImportDateMs = 1_780_272_000_000 };

        Harness.Equal("a real import date converts", "2026-06-01",
            mod.ImportDate?.UtcDateTime.ToString("yyyy-MM-dd") ?? "(null)");

        Harness.Check("zero is no date at all", new LocalModData().ImportDate is null);

        Harness.Check("a negative count is no date",
            new LocalModData { ImportDateMs = -1 }.ImportDate is null);

        // FromUnixTimeMilliseconds throws outside its range, and this is read from a property while
        // the table is drawing - where a throw is a crash rather than a caught error.
        Harness.Check("an absurd count is refused rather than thrown over",
            new LocalModData { ImportDateMs = long.MaxValue }.ImportDate is null);

        Harness.Check("a count past the year 3000 is refused",
            new LocalModData { ImportDateMs = 99_999_999_999_999 }.ImportDate is null);

        Harness.Equal("the last config edit converts the same way", "2026-06-01",
            new LocalModData { LastConfigEditMs = 1_780_272_000_000 }
                .LastConfigEdit?.UtcDateTime.ToString("yyyy-MM-dd") ?? "(null)");
    }

    private static void OffsetsDoNotMatter()
    {
        Harness.Case("The clocks going back does not change a mod's age");

        // Both of these are the same instant, written with different offsets. That is exactly what
        // a DST change produces, and the bands must not notice: every span here is absolute.
        var asUtc = new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero);
        var asLocal = new DateTimeOffset(2026, 3, 29, 3, 0, 0, TimeSpan.FromHours(2));

        Harness.Check("the two are the same instant", asUtc == asLocal);

        Harness.Equal("and bucket the same", AgeBuckets.Of(asUtc, Now), AgeBuckets.Of(asLocal, Now));

        Harness.Equal("and are the same number of days old",
            AgeBuckets.DaysOld(asUtc, Now), AgeBuckets.DaysOld(asLocal, Now));

        // An hour either side of the boundary would flip the band if the arithmetic went through
        // local time, which is the bug this guards.
        var nearly = Now.AddDays(-7).AddHours(1);

        Harness.Equal("an hour short of seven days is still this week", AgeBucket.ThisWeek,
            AgeBuckets.Of(nearly, Now));

        Harness.Equal("an hour past it is not", AgeBucket.ThisMonth,
            AgeBuckets.Of(Now.AddDays(-7).AddHours(-1), Now));
    }

    private static void SecondsMistakenForMilliseconds()
    {
        Harness.Case("Seconds read as milliseconds are caught, not displayed");

        var realMs = 1_780_272_000_000L;
        var sameValueInSeconds = realMs / 1000;

        var correct = DateTimeOffset.FromUnixTimeMilliseconds(realMs);
        var wrong = DateTimeOffset.FromUnixTimeMilliseconds(sameValueInSeconds);

        Harness.Check("a real date passes the check", !AgeBuckets.LooksLikeSeconds(correct));

        // The misread value lands in 1970, which is the whole signature of the mistake: every mod
        // in the library would claim to predate the game by decades.
        Harness.Equal("the misread value lands in 1970", 1970, wrong.Year);
        Harness.Check("and is caught", AgeBuckets.LooksLikeSeconds(wrong));

        Harness.Check("no date is not a misread date", !AgeBuckets.LooksLikeSeconds(null));

        Harness.Check("a 2014 date is too early to be an import date",
            AgeBuckets.LooksLikeSeconds(new DateTimeOffset(2014, 12, 31, 0, 0, 0, TimeSpan.Zero)));

        Harness.Check("a 2015 date is not",
            !AgeBuckets.LooksLikeSeconds(new DateTimeOffset(2015, 1, 2, 0, 0, 0, TimeSpan.Zero)));
    }

    private static void Tallying()
    {
        Harness.Case("The tally is in a fixed order with empty bands left out");

        var mods = new List<ModRecord>
        {
            Mod(AgeBucket.OverTwoYears),
            Mod(AgeBucket.ThisWeek),
            Mod(AgeBucket.OverTwoYears),
            Mod(AgeBucket.Unknown),
            Mod(AgeBucket.ThisMonth),
        };

        var tally = AgeBuckets.Tally(mods);

        Harness.Equal("only the bands in use are listed", 4, tally.Count);
        Harness.Equal("newest first", AgeBucket.ThisWeek, tally[0].Key);
        Harness.Equal("then this month", AgeBucket.ThisMonth, tally[1].Key);
        Harness.Equal("then the oldest band", AgeBucket.OverTwoYears, tally[2].Key);
        Harness.Equal("with unknown last", AgeBucket.Unknown, tally[3].Key);
        Harness.Equal("and the counts add up", 2, tally[2].Value);

        Harness.Equal("every band has a label of its own",
            AgeBuckets.Order.Length, DistinctLabels());
    }

    private static int DistinctLabels()
    {
        var labels = new HashSet<string>(StringComparer.Ordinal);

        foreach (var bucket in AgeBuckets.Order) labels.Add(AgeBuckets.Label(bucket));

        return labels.Count;
    }

    private static AgeBucket At(double daysAgo) => AgeBuckets.Of(Now.AddDays(-daysAgo), Now);

    private static ModRecord Mod(AgeBucket age) => new() { Directory = "d", Age = age };
}
