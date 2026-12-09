using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>How far along a scan is. Read by the UI every frame, so it stays a struct.</summary>
public readonly record struct AnalysisProgress(
    AnalysisStage Stage,
    int Done,
    int Total,
    long BytesHashed,
    string Label)
{
    public static AnalysisProgress Idle => new(AnalysisStage.Idle, 0, 0, 0, "");

    public float Fraction => Total > 0 ? Math.Clamp((float)Done / Total, 0f, 1f) : 0f;
}

/// <summary>The finished result of one scan. Immutable, and swapped in whole.</summary>
//
// The UI only ever holds a reference to one of these. A scan builds a fresh one on a worker and the
// reference is assigned on the framework thread at the very end, so the draw code never sees a
// half-built list and needs no locking at all.
public sealed class AnalysisSnapshot
{
    public DateTimeOffset TakenAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>How long the scan took, so a rescan can be seen to have happened.</summary>
    //
    // Shown in the header for exactly one reason: a warm rescan of this library finishes in a
    // couple of seconds, and a result that appears instantly is indistinguishable from a button
    // that did nothing.
    public TimeSpan Took { get; init; }

    /// <summary>How many of the collections Penumbra actually answered for, and how many refused.</summary>
    public int CollectionsAnswered { get; init; }

    public int CollectionsRefused { get; init; }

    public List<ModRecord> Mods { get; init; } = [];

    /// <summary>Every collection Penumbra reported, by id.</summary>
    public Dictionary<Guid, string> Collections { get; init; } = [];

    /// <summary>Penumbra's mod root as it was when the scan ran.</summary>
    public string ModRoot { get; init; } = "";

    public List<ReadProblem> Problems { get; init; } = [];

    /// <summary>Folders in the mod root with no meta.json, which Penumbra ignores entirely.</summary>
    public List<string> JunkFolders { get; init; } = [];

    /// <summary>What Penumbra's own database gave us, or why it gave us nothing.</summary>
    public LocalDataResult Local { get; init; } = new();

    /// <summary>What the collection files on disk say, including who is assigned to what.</summary>
    public CollectionLayout CollectionFiles { get; init; } = CollectionLayout.Unread("not read");

    /// <summary>Which collections the game actually loads, and how each one earns that.</summary>
    public Dictionary<Guid, CollectionUse> CollectionReach { get; init; } = [];

    public UsageTotals Usage { get; init; } = new();

    /// <summary>What the three duplicate detectors found, and what finding out cost.</summary>
    public DuplicateReport Duplicates { get; init; } = new();

    /// <summary>
    /// How many mods still in the library got a date out of Penumbra's database.
    ///
    /// Not the same as the record count, and the difference is large: Penumbra keeps local data for
    /// every mod it has ever seen, so a library of 854 mods sat behind 3,369 records on the install
    /// this was written against. Presenting that number as "your mods" would be nonsense.
    /// </summary>
    public int ModsWithImportDate { get; init; }

    /// <summary>
    /// False when dates are unavailable or untrustworthy, so the UI says so instead of guessing.
    ///
    /// A date read in the wrong units is worse than no date: it would file the whole library under
    /// 1970 and the Added sort scheme would produce one folder. Both failures are treated alike.
    /// </summary>
    public bool HasImportDates => Local.HasDates && !Local.DatesLookLikeSeconds;

    /// <summary>Why the dates are missing, shown in the UI rather than logged and forgotten.</summary>
    public string ImportDateNote => Local.Note.Length > 0 ? Local.Note : "not read yet";

    public long TotalSizeOnDisk { get; init; }

    /// <summary>What is in the mod folders that no option refers to, when the sweep ran.</summary>
    public OrphanReport Orphans { get; init; } = OrphanReport.Skipped("the sweep did not run");

    /// <summary>
    /// Every byte in every mod folder, which is a different figure from TotalSizeOnDisk.
    ///
    /// TotalSizeOnDisk adds up the files the mods' options actually refer to, because that is what
    /// the library reader walks. This is the folders as the file system sees them. The difference
    /// is the authors' leftover working files, and on this library it is not small - so both are
    /// kept and the UI is careful to say which it is showing.
    /// </summary>
    public long TotalFolderBytes => Orphans.Ran ? Orphans.FolderBytes : TotalSizeOnDisk;

    /// <summary>What changed since the scan before this one, worked out while the scan ran.</summary>
    //
    // Computed on the worker during the scan rather than when the tab is opened, because working
    // it out needs a file read and the tab is drawn on the framework thread. The Changes tab can
    // still compare against an older scan on request; this is the one everybody wants.
    public ScanDiff Changes { get; init; } = ScanDiff.Refuse("not worked out yet");

    public int ModsWithProblems
    {
        get
        {
            var n = 0;
            foreach (var m in Mods)
                if (m.Disk.Completeness != Completeness.Complete) n++;
            return n;
        }
    }
}
