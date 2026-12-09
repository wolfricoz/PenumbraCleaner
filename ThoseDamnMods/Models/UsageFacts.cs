using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>One collection as its own file on disk describes it.</summary>
//
// Read as a cross-check on what Penumbra says over IPC, and as the only source for two things the
// V5 API does not expose: which collections inherit from which, and which are assigned to anything.
//
// The shape is confirmed: { Version, Id, Name, Settings, Inheritance }, where Settings is keyed by
// mod folder name. A mod simply absent from Settings is unconfigured rather than disabled, which is
// what makes "present with Enabled true" the test rather than "not present".
public sealed class CollectionFileFacts
{
    public Guid Id { get; init; }

    public string Name { get; init; } = "";

    /// <summary>Folder names of the mods this collection has switched on.</summary>
    public HashSet<string> EnabledMods { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many mods have settings here at all, enabled or not.</summary>
    public int ConfiguredCount { get; init; }

    /// <summary>The collections this one inherits from, nearest first.</summary>
    public List<Guid> Inherits { get; init; } = [];
}

/// <summary>Which collections exist on disk, and which of them the game actually loads.</summary>
//
// Penumbra's V5 API says nothing about assignments, so the only way to know whether a collection is
// in service is to read active_collections.json. Its scalar slots (Default, Interface, Yourself and
// the four gendered fallbacks) and every entry in Individuals point at a collection id; anything no
// slot names is assigned to nobody.
//
// Current is handled separately on purpose. It is the collection selected in Penumbra's own window,
// not an assignment, so a mod enabled only there is not loaded by the game - but someone is clearly
// working in it, and saying so beats quietly filing their work under unused.
public sealed class CollectionLayout
{
    public Dictionary<Guid, CollectionFileFacts> Collections { get; init; } = [];

    /// <summary>Collections an assignment slot or an individual points straight at.</summary>
    public HashSet<Guid> DirectlyAssigned { get; init; } = [];

    /// <summary>Whichever collection is open in Penumbra's own window.</summary>
    public Guid Selected { get; init; }

    /// <summary>The collection every character without one of their own falls back to.</summary>
    public Guid Default { get; init; }

    /// <summary>
    /// Which collection each named character is assigned, by the name Penumbra records.
    ///
    /// The all-zero guid is kept rather than dropped, because it is not an absence: it is Penumbra
    /// saying this character has an individual entry that points at nothing, so they fall through
    /// to the default collection. Four of the characters on the install this was written against
    /// are in exactly that state, and dropping them would have read as "never heard of them".
    /// </summary>
    public Dictionary<string, Guid> ByCharacter { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many assignment slots pointed at a real collection.</summary>
    public int AssignmentCount { get; init; }

    public List<ReadProblem> Problems { get; init; } = [];

    /// <summary>False when the files could not be read, in which case nothing here is trustworthy.</summary>
    public bool Read { get; init; }

    public string Note { get; init; } = "";

    public static CollectionLayout Unread(string note) => new() { Note = note };
}

/// <summary>What came out of Penumbra's local database, or why nothing did.</summary>
//
// Returned by value rather than thrown, because every failure here costs exactly one column and the
// Added sort scheme. Nothing else in the plugin depends on it, so a missing database is a note in
// the UI, not an error the user has to deal with.
public sealed class LocalDataResult
{
    public LocalDataOutcome Outcome { get; init; } = LocalDataOutcome.FileMissing;

    public string Note { get; init; } = "";

    /// <summary>Keyed by mod folder name, which is what LiteDB stores as the document id.</summary>
    public Dictionary<string, LocalModData> ByDirectory { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    public int DocumentCount { get; init; }

    public DateTimeOffset? NewestImport { get; init; }

    /// <summary>
    /// True when the newest import date lands implausibly early, which means seconds read as ms.
    ///
    /// Penumbra stores unix milliseconds. Read as seconds, every date in the library collapses to
    /// within a day or two of 1970, so one sanity check catches the whole class of mistake.
    /// </summary>
    public bool DatesLookLikeSeconds { get; init; }

    public bool HasDates => Outcome == LocalDataOutcome.Ok && ByDirectory.Count > 0;

    public static LocalDataResult Failed(LocalDataOutcome outcome, string note) =>
        new() { Outcome = outcome, Note = note };
}

/// <summary>How the library divides between in service, idle and switched off.</summary>
public sealed class UsageTotals
{
    public int Used { get; set; }
    public int OnlyInUnassigned { get; set; }
    public int DisabledEverywhere { get; set; }

    public long DisabledBytes { get; set; }
    public long UnassignedBytes { get; set; }

    public int NotInService => OnlyInUnassigned + DisabledEverywhere;

    public long ReclaimableBytes => DisabledBytes + UnassignedBytes;
}
