using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Disk;
using ThoseDamnMods.Services.Penumbra;

namespace ThoseDamnMods.Services.Analysis;

/// <summary>Runs a scan: asks Penumbra, reads the disk, and publishes one snapshot.</summary>
//
// The threading rule, which the whole class is arranged around: Penumbra's IPC must be called on
// the framework thread, and file reading must never happen on it. So no Svc.PluginInterface call
// appears inside a Task.Run body, and no File or Directory call appears inside Tick.
//
// Phase A runs on the framework thread in slices small enough to be invisible in a frame. Phase B
// and C run on a worker. Phase D hops back to the framework thread for a single reference
// assignment, which is why the UI needs no lock: it either sees the previous snapshot or the new
// one, never a half-built list.
//
// Phase A is not done on a worker with a marshal per call. 854 mods times two calls is over 1700
// marshals, each costing at least a frame, which would turn seconds of work into minutes.
public sealed class AnalysisEngine : IDisposable
{
    private readonly PenumbraIpc penumbra;
    private readonly PenumbraPaths paths;

    /// <summary>Loaded once and kept, because its whole value is surviving between scans.</summary>
    private readonly AnalysisCache cache = AnalysisCache.Load();

    private sealed class ProgressBox
    {
        public AnalysisProgress Value { get; init; } = AnalysisProgress.Idle;
    }

    private volatile ProgressBox progress = new();

    private CancellationTokenSource? cancellation;
    private Task? worker;

    /// <summary>Which scan is the current one. Anything carrying an older number is ignored.</summary>
    private int run;

    private DateTimeOffset startedAt;

    // Phase A state. Touched only on the framework thread.
    private bool gathering;
    private int cursor;
    private List<string> pendingMods = [];
    private List<ModIpcFacts> gathered = [];
    private Dictionary<Guid, string> collections = [];
    private Dictionary<string, string> displayNames = [];
    private Dictionary<string, List<ModCollectionState>> settingsByMod = [];
    private List<string> junkFolders = [];
    private int collectionsAnswered;
    private int collectionsRefused;
    private string modRoot = "";
    private ChangedItemsStrategy strategy;

    // Resolved on the framework thread in Start and handed to the worker, rather than looked up
    // from the worker. Both of these read Svc.PluginInterface and the configuration, and a worker
    // is the wrong place for either.
    private string? modDataDbPath;
    private string? collectionsDir;
    private string? activeCollectionsFile;
    private string tempDir = "";

    public AnalysisEngine(PenumbraIpc penumbra, PenumbraPaths paths)
    {
        this.penumbra = penumbra;
        this.paths = paths;
    }

    /// <summary>The most recent finished scan, or null before the first one.</summary>
    public AnalysisSnapshot? Current { get; private set; }

    public AnalysisProgress Progress => progress.Value;

    public bool IsRunning => gathering || worker is { IsCompleted: false };

    /// <summary>True when Penumbra changed underneath us and the snapshot is no longer trustworthy.</summary>
    public bool Stale { get; private set; }

    /// <summary>Why the last scan stopped, when it did not finish.</summary>
    public string LastError { get; private set; } = "";

    /// <summary>How many mods the last scan did not have to hash, and how many it did.</summary>
    public (int Hits, int Misses) CacheUse => (cache.Hits, cache.Misses);

    /// <summary>Throws away every remembered digest, so the next scan hashes everything again.</summary>
    public void ClearCache()
    {
        cache.Clear();

        Svc.Log.Information("TDMD: the analysis cache was cleared.");
    }

    // ------------------------------------------------------------------ control

    /// <summary>
    /// Starts a scan, unless one is already running.
    /// </summary>
    //
    // "full" throws away every remembered file digest first, so nothing at all is reused. Every
    // scan already re-asks Penumbra and re-reads every meta.json - the cache only ever covers
    // content hashes - but a person who presses Scan again wants a scan, not an explanation of
    // which parts were cheap. The automatic rescan after an apply passes false, because it runs
    // seconds after the last one and nothing on disk has changed.
    public void Start(bool full = false)
    {
        if (IsRunning)
        {
            // Said out loud rather than only logged, because this is reachable from the command
            // line, where there is no progress bar in view to explain the silence.
            Svc.Log.Information("TDMD: a scan is already running.");

            if (Plugin.Config.ReportToChat)
                Svc.Chat.PrintError("[TDMD] A scan is already running. "
                                  + "Cancel it in the window, or wait for it to finish.");

            return;
        }

        if (full) ClearCache();

        if (!penumbra.Ready)
        {
            LastError = penumbra.StateDescription;
            Publish(run, AnalysisStage.Failed, 0, 0, 0, LastError);
            return;
        }

        var root = penumbra.GetModDirectory();

        if (string.IsNullOrWhiteSpace(root)) root = paths.ModDirectoryFromConfig() ?? "";

        if (string.IsNullOrWhiteSpace(root))
        {
            LastError = "Penumbra did not say where its mods are.";
            Publish(run, AnalysisStage.Failed, 0, 0, 0, LastError);
            return;
        }

        LastError = "";
        Stale = false;
        modRoot = root;
        startedAt = DateTimeOffset.UtcNow;

        // Every scan gets a number, and every result carries the number of the scan it came from.
        // Without that, a worker from a cancelled run finishes its unwinding a moment later and
        // publishes "cancelled" or "failed" over the top of the run that has just started - which
        // looks exactly like the new scan refusing to work.
        run++;

        // Deliberately not disposed. A worker from a previous run may still be holding this token
        // and will ask it whether it has been cancelled as it unwinds; disposing it underneath that
        // turns a clean cancellation into an ObjectDisposedException thrown from somewhere else
        // entirely. There is nothing to leak: no timer and no linked token is ever registered.
        cancellation?.Cancel();
        cancellation = new CancellationTokenSource();

        gathered = [];
        pendingMods = [];
        settingsByMod = [];
        junkFolders = [];
        cursor = 0;
        strategy = Plugin.Config.ChangedItemsStrategy;

        modDataDbPath = paths.ModDataDb;
        collectionsDir = paths.CollectionsDir;
        activeCollectionsFile = paths.ActiveCollectionsFile;
        tempDir = Storage.PathFor("temp");

        collections = penumbra.GetCollections();
        displayNames = penumbra.GetModList();

        ReadSettings();

        // The one state we refuse to publish a scan for. If Penumbra has collections but not one of
        // them would answer, we do not know what is in use - and the shape of that answer is
        // identical to a library where nothing is switched on, which would have this plugin offer
        // to clean up everything you own.
        if (collectionsRefused > 0 && collectionsAnswered == 0)
        {
            LastError = $"Penumbra would not say what is switched on in any of its "
                      + $"{collectionsRefused} collection(s), so nothing can be called unused. "
                      + "The log has what it answered.";

            Publish(run, AnalysisStage.Failed, 0, 0, 0, LastError);
            return;
        }

        gathering = true;

        Publish(run, AnalysisStage.AskingPenumbra, 0, 0, 0, "asking Penumbra about each mod");
    }

    public void Cancel()
    {
        if (!IsRunning) return;

        gathering = false;

        try
        {
            cancellation?.Cancel();
        }
        catch (Exception ex)
        {
            Svc.Log.Debug(ex, "TDMD: cancelling the scan threw.");
        }

        Publish(run, AnalysisStage.Cancelled, 0, 0, 0, "cancelled");

        // Retired after the stage is published, so "cancelled" is the last thing the user is told
        // about this run and nothing the dying worker says afterwards can be heard.
        run++;

        // A cancelled run's worker may be seconds from finishing. Nothing it produces will be
        // published, but IsRunning stays true while it unwinds, so Start would refuse. Letting go
        // of it here means the next Scan is answerable immediately.
        worker = null;
    }

    /// <summary>
    /// Called when Penumbra's mod directory moves, or Penumbra starts or stops.
    ///
    /// Every path and name we hold refers to the old library at that point, so the right move is to
    /// stop and say so rather than finish a scan whose answers are about somewhere else.
    /// </summary>
    public void Invalidate()
    {
        Stale = true;

        if (IsRunning) Cancel();
    }

    public void Dispose()
    {
        gathering = false;

        try
        {
            cancellation?.Cancel();

            // A plugin unload must not block the game. Give the worker a moment to notice, then
            // leave it; it only holds file handles and will fall over its own cancellation.
            worker?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            Svc.Log.Debug(ex, "TDMD: the scan did not stop cleanly.");
        }

        cancellation?.Dispose();
        cancellation = null;
        worker = null;
    }

    // ------------------------------------------------------------------ phase A, framework thread

    /// <summary>
    /// Asks Penumbra about a few more mods. Called every frame while a scan is gathering.
    ///
    /// Bounded by a stopwatch rather than a fixed count, so a frame costs the same whether
    /// Penumbra answers in a microsecond or a millisecond.
    /// </summary>
    public void Tick()
    {
        if (!gathering) return;

        var token = cancellation?.Token ?? CancellationToken.None;

        if (token.IsCancellationRequested)
        {
            gathering = false;
            return;
        }

        if (pendingMods.Count == 0 && cursor == 0)
        {
            var scan = ModLibraryReader.ScanRoot(modRoot);

            pendingMods = scan.ModDirectories;
            junkFolders = scan.JunkFolders;

            if (pendingMods.Count == 0)
            {
                gathering = false;
                LastError = $"No mods found under {modRoot}.";
                Publish(run, AnalysisStage.Failed, 0, 0, 0, LastError);
                return;
            }
        }

        var budget = Stopwatch.StartNew();

        while (cursor < pendingMods.Count && budget.Elapsed.TotalMilliseconds < Plugin.Config.FrameBudgetMs)
        {
            var directory = pendingMods[cursor++];

            gathered.Add(AskAbout(directory));
        }

        Publish(run, AnalysisStage.AskingPenumbra, cursor, pendingMods.Count, 0,
            "asking Penumbra about each mod");

        if (cursor < pendingMods.Count) return;

        gathering = false;

        // Remember which reading of the changed-items payload worked, so later sessions skip the
        // probing entirely.
        if (strategy != Plugin.Config.ChangedItemsStrategy)
        {
            Plugin.Config.ChangedItemsStrategy = strategy;
            Plugin.Config.Save();
        }

        StartWorker(token, run);
    }

    private ModIpcFacts AskAbout(string directory)
    {
        var (code, path, fullDefault, nameDefault) = penumbra.GetModPath(directory);

        if (code is not PenumbraEc.Success and not PenumbraEc.NothingChanged)
            Svc.Log.Debug($"TDMD: GetModPath said {code} for \"{directory}\".");

        var icons = ChangedItemReader.ReadIcons(penumbra.GetChangedItems(directory), ref strategy);

        return new ModIpcFacts
        {
            Directory = directory,
            DisplayName = displayNames.GetValueOrDefault(directory, ""),
            SortPath = path,
            FullDefault = fullDefault,
            NameDefault = nameDefault,
            Collections = settingsByMod.GetValueOrDefault(directory, []),
            Icons = icons,
            ChangedItemCount = icons.Count,
        };
    }

    /// <summary>
    /// Reads every collection's settings, one call per collection rather than one per mod.
    /// </summary>
    //
    // Sixteen calls instead of eight hundred, and it avoids GetSettingsInAllCollections, whose
    // out-parameter a Dalamud call gate cannot express.
    //
    // Counting what answered is not bookkeeping. If this call fails, every mod comes back with no
    // settings, which is identical in shape to a library where nothing is switched on - so the
    // plugin would confidently offer to clean up the entire library. Start refuses to publish a
    // scan where no collection answered at all, and this is where that is noticed.
    private void ReadSettings()
    {
        collectionsAnswered = 0;
        collectionsRefused = 0;

        foreach (var collection in collections)
        {
            var (code, settings, note) = penumbra.GetAllModSettings(
                collection.Key, !Plugin.Config.InheritedCountsAsEnabled);

            // Logged at warning when the call itself did not succeed, because the consequence is
            // not a missing column: every mod in that collection reads as switched off, and a mod
            // switched off everywhere is what this plugin offers to clean up.
            if (code is not PenumbraEc.Success)
                Svc.Log.Warning($"TDMD: collection \"{collection.Value}\" answered {code} — {note}. "
                              + "Mods in it will read as switched off, which they may not be.");
            else
                Svc.Log.Information($"TDMD: collection \"{collection.Value}\" — {note}.");

            if (code is PenumbraEc.Success) collectionsAnswered++;
            else collectionsRefused++;

            foreach (var pair in settings)
            {
                if (!settingsByMod.TryGetValue(pair.Key, out var list))
                {
                    list = [];
                    settingsByMod[pair.Key] = list;
                }

                list.Add(new ModCollectionState(
                    collection.Key,
                    collection.Value,
                    pair.Value.Enabled,
                    pair.Value.Priority,
                    pair.Value.Inherited,
                    pair.Value.Temporary));
            }
        }
    }

    // ------------------------------------------------------------------ phases B and C, worker

    /// <summary>Everything the worker needs, copied so nothing is shared with the draw thread.</summary>
    private sealed class WorkInput
    {
        public List<ModIpcFacts> Ipc { get; init; } = [];
        public string Root { get; init; } = "";
        public List<string> Junk { get; init; } = [];
        public Dictionary<Guid, string> Collections { get; init; } = [];
        public string? ModDataDb { get; init; }
        public string? CollectionsDir { get; init; }
        public string? ActiveCollectionsFile { get; init; }
        public string TempDir { get; init; } = "";
        public int CollectionsAnswered { get; init; }
        public int CollectionsRefused { get; init; }
        public DateTimeOffset StartedAt { get; init; }
    }

    private void StartWorker(CancellationToken token, int forRun)
    {
        var input = new WorkInput
        {
            Ipc = gathered,
            Root = modRoot,
            Junk = new List<string>(junkFolders),
            Collections = new Dictionary<Guid, string>(collections),
            ModDataDb = modDataDbPath,
            CollectionsDir = collectionsDir,
            ActiveCollectionsFile = activeCollectionsFile,
            TempDir = tempDir,
            CollectionsAnswered = collectionsAnswered,
            CollectionsRefused = collectionsRefused,
            StartedAt = startedAt,
        };

        worker = Task.Run(() => Work(input, token, forRun), token);
    }

    private void Work(WorkInput input, CancellationToken token, int forRun)
    {
        var ipcFacts = input.Ipc;
        var root = input.Root;
        var junk = input.Junk;
        var collectionSnapshot = input.Collections;

        try
        {
            Publish(forRun, AnalysisStage.ReadingDisk, 0, ipcFacts.Count, 0, "reading each mod's own files");

            var disk = new ModDiskFacts[ipcFacts.Count];
            var done = 0;

            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(Plugin.Config.MaxParallelism, 1, 16),
                CancellationToken = token,
            };

            Parallel.For(0, ipcFacts.Count, options, i =>
            {
                disk[i] = ModLibraryReader.Read(root, ipcFacts[i].Directory, token);

                var count = Interlocked.Increment(ref done);

                // Publishing every item would be thousands of allocations for a bar that redraws
                // sixty times a second.
                if (count % 25 == 0 || count == ipcFacts.Count)
                    Publish(forRun, AnalysisStage.ReadingDisk, count, ipcFacts.Count, 0,
                        "reading each mod's own files");
            });

            token.ThrowIfCancellationRequested();

            // Still phase B: both of these read files, so neither may happen on the framework
            // thread. Penumbra's database is copied before it is opened; see LocalDataSnapshot.
            Publish(forRun, AnalysisStage.ReadingLocalData, 0, 0, 0, "reading Penumbra's own records");

            var local = LocalDataSnapshot.Load(input.ModDataDb, input.TempDir, token);

            if (!local.HasDates)
                Svc.Log.Information($"TDMD: no import dates — {local.Note}.");
            else if (local.DatesLookLikeSeconds)
                Svc.Log.Warning($"TDMD: import dates look wrong — {local.Note}.");

            var layout = CollectionFileReader.Read(input.CollectionsDir, input.ActiveCollectionsFile);

            Svc.Log.Information($"TDMD: collection files — {layout.Note}.");

            token.ThrowIfCancellationRequested();

            // Phase C. Pure from here: no file touched, no Penumbra asked, every answer derived
            // from what the two phases above already collected.
            Publish(forRun, AnalysisStage.Working, 0, ipcFacts.Count, 0, "working out what each mod is");

            var reach = UsageAnalyser.Reach(layout);
            var now = DateTimeOffset.UtcNow;

            // Read once rather than per mod. A folder another plugin owns is the strongest answer
            // to "can I get this back", so provenance needs the same set the sort schemes honour.
            var guarded = new HashSet<string>(
                Plugin.Config.ProtectedFolders, StringComparer.OrdinalIgnoreCase);

            var window = Plugin.Config.QuickHashWindowBytes;
            var datesUsable = local.HasDates && !local.DatesLookLikeSeconds;

            var records = new List<ModRecord>(ipcFacts.Count);
            var problems = new List<ReadProblem>();
            long totalSize = 0;
            var dated = 0;

            for (var i = 0; i < ipcFacts.Count; i++)
            {
                token.ThrowIfCancellationRequested();

                var verdict = Categoriser.Categorise(disk[i].GamePaths, ipcFacts[i].Icons);

                var usage = UsageAnalyser.Judge(ipcFacts[i].Collections, reach, layout.Read);

                // The record always gets the local data, because the favourite, the note and the
                // tags on it are the user's own markings and are worth having whatever state the
                // timestamps are in. Only the date itself is withheld when it cannot be trusted:
                // read in the wrong units it would file the whole library under 1970.
                var localData = local.ByDirectory.GetValueOrDefault(ipcFacts[i].Directory);

                var added = datesUsable
                    ? ModRecord.AddedFrom(localData, disk[i].Meta)
                    : disk[i].Meta.LastWrite;

                var fromImport = datesUsable && localData?.ImportDate is not null;

                if (fromImport) dated++;

                var provenance = ProvenanceReader.Read(
                    disk[i].Meta.Website, disk[i].Meta.Author, ipcFacts[i].SortPath, guarded);

                records.Add(new ModRecord
                {
                    Directory = ipcFacts[i].Directory,
                    Ipc = ipcFacts[i],
                    Disk = disk[i],
                    Local = localData,
                    Category = verdict.Category,
                    Subcategory = verdict.Subcategory,
                    Usage = usage.Tier,
                    UsageReason = usage.Reason,
                    Added = added,
                    AddedIsImportDate = fromImport,
                    Provenance = provenance,

                    // Bucketed once, against one "now", so every row in a snapshot was measured
                    // from the same moment. Computed per draw, a mod could change band mid-scroll.
                    Age = AgeBuckets.Of(added, now),
                });

                problems.AddRange(disk[i].Problems);
                totalSize += disk[i].SizeOnDisk;
            }

            token.ThrowIfCancellationRequested();

            var duplicates = FindDuplicates(records, root, window, token, forRun);

            var orphans = SweepOrphans(records, root, token, forRun);

            // Still on the worker, which is the only place this can happen: recording a ledger and
            // reading the one before it are both file IO, and phase D runs on the framework thread.
            // Read before the write, or the "previous" scan would be this one.
            // One "now" for both the snapshot and the ledger, so a diff can never find the two
            // disagreeing about when this scan happened.
            var takenAt = DateTimeOffset.UtcNow;
            var ledger = ScanLedgers.From(records, root, collectionSnapshot.Count, takenAt);
            var previous = ScanLedgers.Previous(ledger.TakenAt);
            var changes = ScanDiffer.Compare(previous, ledger);

            var snapshot = new AnalysisSnapshot
            {
                TakenAt = takenAt,
                Took = takenAt - input.StartedAt,
                CollectionsAnswered = input.CollectionsAnswered,
                CollectionsRefused = input.CollectionsRefused,
                Mods = records,
                Duplicates = duplicates,
                Collections = collectionSnapshot,
                ModRoot = root,
                Problems = problems,
                JunkFolders = junk,
                Local = local,
                CollectionFiles = layout,
                CollectionReach = reach,
                Usage = UsageAnalyser.Tally(records),
                ModsWithImportDate = dated,
                TotalSizeOnDisk = totalSize,
                Orphans = orphans,
                Changes = changes,
            };

            ScanLedgers.Write(ledger);

            Finish(snapshot, forRun);
        }
        catch (OperationCanceledException)
        {
            Publish(forRun, AnalysisStage.Cancelled, 0, 0, 0, "cancelled");
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, "TDMD: the scan failed.");
            LastError = ex.Message;
            Publish(forRun, AnalysisStage.Failed, 0, 0, 0, ex.Message);
        }
    }

    // ------------------------------------------------------------------ duplicates, worker

    /// <summary>
    /// Runs the three detectors, hashing only what the cheap tiers could not settle.
    /// </summary>
    //
    // Phase B and C interleave here, and deliberately: the decision about what to hash is pure and
    // lives in DuplicateFinder, while the hashing itself reads files and so cannot run on the
    // framework thread. Handing the hashers in as functions is what keeps the first half testable
    // without a disk and the second half out of the draw thread.
    //
    // The cache sits in front of both hashers rather than around the whole pass. A mod whose files
    // have not changed since it was last hashed is answered from memory even when the mod it is
    // being compared against is new, which is the common case on a rescan.
    private DuplicateReport FindDuplicates(
        List<ModRecord> records, string root, int window, CancellationToken token, int forRun)
    {
        var incomplete = 0;

        foreach (var record in records)
            if (record.Disk.Completeness != Completeness.Complete) incomplete++;

        if (!Plugin.Config.FindDuplicates)
            return new DuplicateReport { Incomplete = incomplete };

        var candidates = DuplicateFinder.Candidates(records);

        if (candidates.Count == 0)
        {
            Svc.Log.Debug("TDMD: nothing shares a file set, so nothing was hashed at all.");

            return Finish(records, incomplete, new ContentHasher.Tally(), 0);
        }

        var mods = 0;

        foreach (var group in candidates) mods += group.Count;

        Publish(forRun, AnalysisStage.Hashing, 0, mods, 0,
            $"comparing {mods} mod(s) in {candidates.Count} group(s)");

        var tally = new ContentHasher.Tally();
        var hashed = 0;
        var fromCache = 0;

        // A digest per mod, computed at most once however many tiers ask for it. Tier four only
        // ever sees mods tier three could not separate, so most of these are never filled in.
        var quick = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        var full = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);

        var usable = ContentHasher.Available;

        if (!usable)
            Svc.Log.Error("TDMD: content comparison is unavailable, so identical-file-set "
                        + "detection is limited to sizes. The other two detectors are unaffected.");

        ulong Quick(ModRecord mod)
        {
            if (quick.TryGetValue(mod.Directory, out var known)) return known;

            var cached = cache.Lookup(mod.Directory, mod.Disk.Stamp);

            if (cached is not null)
            {
                fromCache++;
                quick[mod.Directory] = cached.Value.Quick;
                full[mod.Directory] = cached.Value.Full;

                return cached.Value.Quick;
            }

            // Without the hasher every mod in a group shares one digest, so the group survives to
            // tier four, where the same thing happens - and the group is reported on sizes alone.
            var value = usable
                ? ContentHasher.Quick(root, mod, window, tally, token)
                : 0UL;

            quick[mod.Directory] = value;

            Publish(forRun, AnalysisStage.Hashing, ++hashed, mods, tally.Bytes,
                $"comparing {mods} mod(s) in {candidates.Count} group(s)");

            return value;
        }

        ulong Full(ModRecord mod)
        {
            if (full.TryGetValue(mod.Directory, out var known)) return known;

            var value = usable ? ContentHasher.Full(root, mod, tally, token) : 0UL;

            full[mod.Directory] = value;

            // Recorded only once both digests exist, so a cache entry is never half a mod.
            if (quick.TryGetValue(mod.Directory, out var itsQuick))
                cache.Record(mod.Directory, mod.Disk.Stamp, itsQuick, value);

            Publish(forRun, AnalysisStage.Hashing, hashed, mods, tally.Bytes,
                $"reading every byte of {mods} mod(s) that still look alike");

            return value;
        }

        var report = new DuplicateReport
        {
            Identical = DuplicateFinder.Identical(records, Quick, Full, token),
            Superseded = DuplicateFinder.Superseded(records),
            Redundant = DuplicateFinder.Redundant(records),
            Incomplete = incomplete,
            FilesHashed = tally.Files,
            BytesHashed = tally.Bytes,
            FromCache = fromCache,
        };

        cache.Prune(records);
        cache.Save();

        Svc.Log.Information(
            $"TDMD: duplicates — {report.Identical.Count} identical, "
            + $"{report.Superseded.Count} superseded, {report.Redundant.Count} redundant; "
            + $"hashed {tally.Files} file(s) and {Format.Bytes(tally.Bytes)}, "
            + $"{fromCache} mod(s) came out of the cache.");

        return report;
    }

    /// <summary>The two detectors that need no hashing at all, for when the first one is skipped.</summary>
    private static DuplicateReport Finish(
        List<ModRecord> records, int incomplete, ContentHasher.Tally tally, int fromCache) => new()
    {
        Superseded = DuplicateFinder.Superseded(records),
        Redundant = DuplicateFinder.Redundant(records),
        Incomplete = incomplete,
        FilesHashed = tally.Files,
        BytesHashed = tally.Bytes,
        FromCache = fromCache,
    };

    /// <summary>Lists what is in the mod folders that nothing refers to, if that is wanted.</summary>
    //
    // On the worker, beside the duplicate pass and for the same reasons: it reads the disk, it is
    // the slow half of a scan on a library this size, and it reports progress per mod so the bar
    // keeps moving. A failure degrades to "the sweep did not run" rather than losing the scan,
    // because everything else in the snapshot is already correct by this point.
    private OrphanReport SweepOrphans(
        List<ModRecord> records, string root, CancellationToken token, int forRun)
    {
        if (!Plugin.Config.FindOrphans)
            return OrphanReport.Skipped("switched off in settings");

        Publish(forRun, AnalysisStage.Sweeping, 0, records.Count,
            0, "looking for files nothing refers to");

        try
        {
            return OrphanFinder.Sweep(
                records, root, Plugin.Config.MaxParallelism, token,
                done => Publish(forRun, AnalysisStage.Sweeping, done, records.Count, 0,
                    "looking for files nothing refers to"));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: the orphan sweep failed.");

            return OrphanReport.Skipped("the sweep could not finish: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ phase D, framework thread

    /// <summary>Hands the finished snapshot to the framework thread in one assignment.</summary>
    private void Finish(AnalysisSnapshot snapshot, int forRun)
    {
        try
        {
            Svc.Framework.RunOnFrameworkThread(() =>
            {
                // Checked here rather than before the hop, because the hop itself takes a frame
                // and a cancel can land inside it.
                if (forRun != run) return;

                Current = snapshot;

                Plugin.Config.LastScanUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                Plugin.Config.Save();

                Publish(forRun, AnalysisStage.Done, snapshot.Mods.Count, snapshot.Mods.Count, 0,
                    $"{snapshot.Mods.Count} mod(s)");

                if (Plugin.Config.ReportToChat)
                    Svc.Chat.Print($"[TDMD] Scanned {snapshot.Mods.Count} mod(s), "
                                 + $"{Format.Bytes(snapshot.TotalSizeOnDisk)}. "
                                 + (snapshot.Usage.NotInService > 0
                                     ? $"{snapshot.Usage.NotInService} not in service, holding "
                                       + $"{Format.Bytes(snapshot.Usage.ReclaimableBytes)}. "
                                     : "Everything is in service. ")
                                 + (snapshot.Problems.Count > 0
                                     ? $"{snapshot.Problems.Count} problem(s)."
                                     : ""));
            });
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, "TDMD: could not publish the scan result.");
        }
    }

    /// <summary>
    /// Records progress, unless it is news from a scan that has been superseded.
    /// </summary>
    //
    // Every caller passes the run it belongs to. A worker from a cancelled or restarted scan goes
    // on living for a moment, and whatever it says would otherwise land on top of the run the user
    // is actually watching.
    private void Publish(int forRun, AnalysisStage stage, int done, int total, long bytes, string label)
    {
        if (forRun != run) return;

        progress = new ProgressBox { Value = new AnalysisProgress(stage, done, total, bytes, label) };
    }
}
