using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Tests;

/// <summary>Console test harness. Same shape as the other three plugins' suites.</summary>
public static class Harness
{
    private static int failures;
    private static int checks;
    private static string current = "";

    public static void Case(string name)
    {
        current = name;
        Console.WriteLine();
        Console.WriteLine($"== {name}");
    }

    public static void Check(string what, bool ok)
    {
        checks++;

        if (ok)
        {
            Console.WriteLine($"   ok   {what}");
            return;
        }

        failures++;
        Console.WriteLine($"   FAIL {what}   [{current}]");
    }

    public static void Equal<T>(string what, T expected, T actual)
    {
        var ok = EqualityComparer<T>.Default.Equals(expected, actual);

        Check(ok ? what : $"{what} (expected \"{expected}\", got \"{actual}\")", ok);
    }

    public static int Report()
    {
        Console.WriteLine();
        Console.WriteLine(failures == 0
            ? $"All {checks} check(s) passed."
            : $"{failures} of {checks} check(s) FAILED.");

        return failures == 0 ? 0 : 1;
    }
}
