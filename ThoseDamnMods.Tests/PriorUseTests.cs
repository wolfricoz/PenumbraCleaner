using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;

namespace ThoseDamnMods.Tests;

/// <summary>Checks what a restore is told a deleted mod used to be switched on in.</summary>
//
// The reason this is tested as hard as the usage verdicts: it is the input to switching mods back
// on. A wrong answer here does not fail loudly, it quietly enables somebody's mod in a collection
// they had deliberately turned it off in, on a character they were not thinking about.
public static class PriorUseTests
{
    private static readonly Guid Alice = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Bob = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Gone = new("33333333-3333-3333-3333-333333333333");

    public static void Run()
    {
        TheNewestRecordWins();
        AnEmptyRecordIsAnAnswer();
        NamesAndTheirAbsence();
        RubbishIsIgnored();
    }

    private static void TheNewestRecordWins()
    {
        Harness.Case("the most recent record of a mod is the one used");

        // The same mod filed away twice: once when it was on in Alice and Bob, and later when it
        // was on in Alice alone. Whatever happened in between, Bob is not where it was.
        var newest = Record(("mod", [Alice]));
        var older = Record(("mod", [Alice, Bob]));

        var found = PriorUse.Resolve(["mod"], [newest, older], Names());

        Harness.Equal("one collection, not two", 1, found["mod"].Count);
        Harness.Equal("and it is the newer answer", "Alice", found["mod"][0].Name);

        // Reversed, to be sure the order of the list is what decides and not some property of the
        // data: given the two-collection record as the newest, both come back.
        Harness.Equal("the older answer is used when it is the newest one there is",
            2, PriorUse.Resolve(["mod"], [older], Names())["mod"].Count);

        // A mod no record mentions has no entry at all, which is different from having an empty
        // one: the caller has to be able to tell "was on in nothing" from "we never knew".
        Harness.Check("a mod nothing mentions is absent",
            !PriorUse.Resolve(["other"], [newest, older], Names()).ContainsKey("other"));
    }

    private static void AnEmptyRecordIsAnAnswer()
    {
        Harness.Case("a mod recorded as on in nothing stays on in nothing");

        // This is the case that would go wrong by accident. A mod filed away while already off
        // everywhere records an empty list; if an empty list counted as "no record", the search
        // would walk further back, find an older list from when it was on, and switch it on.
        var newest = Record(("mod", []));
        var older = Record(("mod", [Alice, Bob]));

        var found = PriorUse.Resolve(["mod"], [newest, older], Names());

        Harness.Check("the mod is accounted for", found.ContainsKey("mod"));
        Harness.Equal("and nothing would be switched on", 0, found["mod"].Count);
    }

    private static void NamesAndTheirAbsence()
    {
        Harness.Case("collections are named where they still exist");

        var found = PriorUse.Resolve(
            ["mod"], [Record(("mod", [Alice, Gone]))], Names());

        Harness.Equal("both are kept", 2, found["mod"].Count);
        Harness.Equal("the one that still exists is named", "Alice", found["mod"][0].Name);

        // A collection deleted since the backup was taken cannot be named, and must not be
        // dropped: the restore still has to say something happened there.
        Harness.Equal("the one that is gone has no name", "", found["mod"][1].Name);

        Harness.Equal("and shows as its id instead", Gone.ToString(), found["mod"][1].Label);
        Harness.Equal("while a named one shows its name", "Alice", found["mod"][0].Label);
    }

    private static void RubbishIsIgnored()
    {
        Harness.Case("unusable entries are dropped rather than guessed at");

        var found = PriorUse.Resolve(
            ["mod"],
            [RawRecord(("mod", ["not a guid", "", "00000000-0000-0000-0000-000000000000",
                                Alice.ToString(), Alice.ToString()]))],
            Names());

        // Penumbra's empty GUID means "no collection", so switching a mod on in it is meaningless;
        // and a repeated id must not become two calls.
        Harness.Equal("only the one real collection survives", 1, found["mod"].Count);
        Harness.Equal("and it is the right one", Alice, found["mod"][0].Id);

        Harness.Check("a mod with nothing usable still gets an entry",
            PriorUse.Resolve(["mod"], [RawRecord(("mod", ["nonsense"]))], Names())
                .TryGetValue("mod", out var empty) && empty.Count == 0);
    }

    // ------------------------------------------------------------------ fixtures

    private static Dictionary<Guid, string> Names() =>
        new() { [Alice] = "Alice", [Bob] = "Bob" };

    private static Dictionary<string, List<string>> Record(
        params (string Directory, Guid[] Collections)[] entries)
    {
        var record = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            var ids = new List<string>();

            foreach (var id in entry.Collections) ids.Add(id.ToString());

            record[entry.Directory] = ids;
        }

        return record;
    }

    /// <summary>The raw-string version, for the cases that are about bad data.</summary>
    //
    // Named apart from Record rather than overloading it: an empty list is a case this suite
    // cares about, and `[]` cannot choose between a Guid[] and a string[].
    private static Dictionary<string, List<string>> RawRecord(
        params (string Directory, string[] Collections)[] entries)
    {
        var record = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries) record[entry.Directory] = [.. entry.Collections];

        return record;
    }
}
