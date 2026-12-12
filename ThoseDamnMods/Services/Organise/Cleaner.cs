using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Disk;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Penumbra;

namespace ThoseDamnMods.Services.Organise;

/// <summary>Switches mods off, files them away, and — separately — deletes them.</summary>
//
// Two operations with deliberately different shapes. Filing away is reversible and works like any
// other move: a layout snapshot first, then a few rows a frame. Deleting is not reversible at all,
// so it is not a queue and not frame-budgeted: it is a short, explicit list that the user has had
// to tick, file away, hold Ctrl for, and above five mods type the count of.
//
// Nothing here decides anything. CleanupPlanner decides, Guards refuse, and the gateway is the only
// thing that sends. This runs the plan and reports what happened.
public sealed class Cleaner
{
    /// <summary>Stop after this many failures in a row rather than grind through the whole list.</summary>
    private const int GiveUpAfter = 3;

    private readonly PenumbraIpc penumbra;
    private readonly PenumbraGateway gateway;
    private readonly Action onApplied;

    private readonly Dictionary<string, string> applied = new(StringComparer.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- deleting
    //
    // Deleting used to run to completion inside the button press, on the grounds that it was "a
    // short, explicit list the user has had to tick". That was wrong, and the way it was wrong is
    // measurable: packing the backup compresses every byte of every mod, which on this library
    // runs at about 40 MB/s, and a selection of 254 mods is tens of gigabytes. One press froze the
    // game for the better part of an hour - long enough that Windows calls it "not responding" and
    // the obvious thing to do is kill it.
    //
    // So it is now shaped like everything else here: the packing happens on a worker, the sending
    // happens a few per frame, and both can be cancelled.
    private CancellationTokenSource? deleteCts;
    private System.Threading.Tasks.Task<ArchiveResult>? packing;
    private List<DeleteTicket> deleteQueue = [];
    private List<ModRecord> deleteMods = [];
    private IReadOnlySet<string> deleteBackedUp = new HashSet<string>();
    private string deleteModRoot = "";
    private long deleteSnapshotMs;
    private int deleteCursor;
    private int deleted;
    private int deleteRefused;
    private int packedSoFar;
    private int packedTotal;

    private List<MoveRow> queue = [];
    private Dictionary<string, List<CleanupPlanner.CollectionSwitch>> disables = new();
    private int cursor;
    private int filed;
    private int inPlace;
    private int switched;
    private int failed;
    private int skipped;
    private int consecutiveFailures;
    private PathSnapshot? snapshotForRun;

    public Cleaner(PenumbraIpc penumbra, PenumbraGateway gateway, Action onApplied)
    {
        this.penumbra = penumbra;
        this.gateway = gateway;
        this.onApplied = onApplied;
    }

    public CleanupPlanner.Plan? Plan { get; private set; }

    /// <summary>The last backup written before a deletion, so the UI can say where it went.</summary>
    public ArchiveResult? LastBackup { get; private set; }

    public bool IsApplying { get; private set; }

    /// <summary>True from the moment Delete is pressed until the last mod is gone.</summary>
    public bool IsDeleting { get; private set; }

    /// <summary>True while the backup is still being written, before anything is sent.</summary>
    public bool IsPacking => IsDeleting && packing is not null;

    /// <summary>Mods packed so far, and in all, for the progress bar.</summary>
    public (int Done, int Total) PackProgress => (packedSoFar, packedTotal);

    /// <summary>Mods deleted so far, and in all.</summary>
    public (int Done, int Total) DeleteProgress => (deleteCursor, deleteQueue.Count);

    public int Done => cursor;

    public int Total => queue.Count;

    public string LastResult { get; private set; } = "";

    public bool LastWasTrouble { get; private set; }

    // ------------------------------------------------------------------ previewing

    public void Preview(CleanupPlanner.Plan plan)
    {
        if (IsApplying) return;

        Plan = plan;
    }

    public void Discard()
    {
        if (IsApplying) return;

        Plan = null;
    }

    // ------------------------------------------------------------------ filing away

    /// <summary>
    /// Writes the layout snapshot, then starts switching off and filing away.
    /// </summary>
    //
    // Same rule as the sorting, and for the same reason: if the snapshot cannot be written, nothing
    // is sent. The snapshot also records which collections each mod was switched on in, because a
    // path snapshot alone would put the mods back in the tree and leave them switched off.
    /// <summary>
    /// Confirms the two API facts the plan is reasoned from, changing nothing. Safe to call often.
    /// </summary>
    //
    // Called when a preview is built, because the facts decide what the preview says: whether a
    // switch-off may be planned at all, whether a row counts as unsafe. Settling afterwards would
    // mean showing the user a plan built from one set of facts and applying it under another.
    public (bool Ok, string Why) Settle(AnalysisSnapshot snapshot) =>
        gateway.SettleFrom(snapshot.Mods);

    public bool Apply(AnalysisSnapshot snapshot, string modRoot)
    {
        if (IsApplying || Plan is null) return Fail("there is nothing to apply.");

        if (Plan.Unavailable.Length > 0) return Fail(Plan.Unavailable);

        var rows = new List<MoveRow>();

        // A ticked row is worth sending if it moves the mod, or if it only throws switches: a mod
        // already filed away but still switched on somewhere has nowhere to go and still has
        // something to do.
        foreach (var row in Plan.Moves.Rows)
        {
            if (!row.Selected) continue;

            if (row.IsMove || Plan.Disables.ContainsKey(row.Directory)) rows.Add(row);
        }

        if (rows.Count == 0) return Fail("no rows are ticked, so there is nothing to send.");

        // Both of the things that used to need a probe, settled here against the running Penumbra
        // and changing nothing: the flag's meaning from the fact that inheritance has its own call,
        // and the argument order from asking for a move that is already true.
        var (settled, why) = gateway.SettleFrom(snapshot.Mods);

        if (!settled) return Fail(why);

        var api = penumbra.ApiVersion() ?? (0, 0);

        snapshotForRun = PathSnapshots.Write(
            snapshot.Mods, modRoot, Plan.Moves.Label, (api.Item1, api.Item2));

        if (snapshotForRun is null)
            return Fail("the layout snapshot could not be written, so nothing was sent. "
                      + "Without it there would be no way back.");

        if (!PathSnapshots.RecordSwitchedOff(snapshotForRun, Collect(rows)))
            return Fail("what each mod was switched on in could not be written down, so nothing "
                      + "was sent. Switching them off without that record would not be undoable.");

        applied.Clear();

        queue = rows;
        disables = Plan.Disables;
        cursor = 0;
        filed = 0;
        inPlace = 0;
        switched = 0;
        failed = 0;
        skipped = 0;
        consecutiveFailures = 0;
        IsApplying = true;
        LastWasTrouble = false;
        LastResult = "";

        Svc.Log.Information($"TDMD: cleaning up {rows.Count} mod(s); layout and settings recorded "
                          + $"in {snapshotForRun.FileName}.");

        return true;
    }

    /// <summary>What each mod about to be switched off was switched on in, for the record.</summary>
    private Dictionary<string, List<string>> Collect(List<MoveRow> rows)
    {
        var record = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            if (Plan is null) break;
            if (!Plan.Disables.TryGetValue(row.Directory, out var switches)) continue;

            var ids = new List<string>(switches.Count);

            foreach (var one in switches) ids.Add(one.CollectionId.ToString());

            record[row.Directory] = ids;
        }

        return record;
    }

    public void Cancel()
    {
        // Cancelling a deletion is safe at any point. During the packing nothing has been sent at
        // all; during the sending the backup is already written and verified, so every mod still
        // on the list is untouched and every mod off it is in the zip.
        if (IsDeleting)
        {
            Svc.Log.Information(
                $"TDMD: the deletion was cancelled after {deleted} of {deleteQueue.Count}.");

            deleteCts?.Cancel();

            // Mid-packing there is nothing to wind down on the frame thread: the worker sees the
            // token, throws the half-written zip away and reports it, and the next tick finishes.
            if (packing is null)
                FinishDeleting($"stopped after {deleted} of {deleteQueue.Count}; "
                             + "the backup still holds every one of them.", true);

            return;
        }

        if (!IsApplying) return;

        Svc.Log.Information($"TDMD: the clean-up was cancelled after {filed} of {queue.Count}.");

        Finish("cancelled");
    }

    /// <summary>
    /// Switches off and files away a few more mods. Called every frame while applying.
    /// </summary>
    //
    // Switches first, then the move, per mod rather than in two passes. If something goes wrong
    // halfway, every mod that has been dealt with has been dealt with completely - rather than the
    // library being left with forty mods filed away and still loading.
    public void Tick()
    {
        if (IsDeleting) TickDelete();

        if (!IsApplying) return;

        if (!penumbra.Ready)
        {
            Finish("Penumbra went away");
            return;
        }

        var budget = Stopwatch.StartNew();

        while (cursor < queue.Count && budget.Elapsed.TotalMilliseconds < Plugin.Config.FrameBudgetMs)
        {
            var row = queue[cursor++];

            var (code, current, _, _) = penumbra.GetModPath(row.Directory);

            if (code is not PenumbraEc.Success and not PenumbraEc.NothingChanged)
            {
                skipped++;
                Svc.Log.Information($"TDMD: skipped \"{row.Directory}\" — Penumbra said {code}.");
                continue;
            }

            if (!string.Equals(current, row.From, StringComparison.Ordinal))
            {
                skipped++;
                Svc.Log.Information($"TDMD: skipped \"{row.Directory}\" — it has moved since the "
                                  + $"preview, from \"{row.From}\" to \"{current}\".");
                continue;
            }

            if (!SwitchOff(row))
            {
                failed++;

                if (++consecutiveFailures < GiveUpAfter) continue;

                Finish($"stopped after {GiveUpAfter} failures in a row");
                return;
            }

            // Already under the prefix: the switches were the whole job, and asking Penumbra to
            // move it to where it already is would be refused by the guards, rightly.
            if (!row.IsMove)
            {
                inPlace++;
                consecutiveFailures = 0;
                continue;
            }

            var result = gateway.SetPath(row.Directory, row.ModName, row.To, current);

            if (result.Outcome == GateOutcome.DryRun || result.Ok)
            {
                filed++;
                consecutiveFailures = 0;

                if (result.Ok) applied[row.Directory] = row.To;

                continue;
            }

            failed++;

            if (++consecutiveFailures < GiveUpAfter) continue;

            Svc.Log.Error($"TDMD: giving up after {GiveUpAfter} failures in a row; the last was "
                        + $"\"{row.Directory}\": {result.Detail}");

            Finish($"stopped after {GiveUpAfter} failures in a row — {result.Detail}");
            return;
        }

        if (cursor < queue.Count) return;

        Finish("");
    }

    /// <summary>
    /// Switches one mod off everywhere it is on. False if any of them refused.
    /// </summary>
    //
    // A mod that could not be switched off is not filed away either. Hiding it in the tree while it
    // still loads is the one outcome worse than leaving it exactly where it was.
    private bool SwitchOff(MoveRow row)
    {
        if (!disables.TryGetValue(row.Directory, out var switches)) return true;

        foreach (var one in switches)
        {
            var result = gateway.SetEnabled(one.CollectionId, row.Directory, row.ModName, false);

            if (result.Outcome == GateOutcome.DryRun)
            {
                switched++;
                continue;
            }

            if (result.Ok)
            {
                switched++;
                continue;
            }

            Svc.Log.Error($"TDMD: could not switch \"{row.Directory}\" off in "
                        + $"\"{one.CollectionName}\": {result.Detail}. It has been left alone.");

            return false;
        }

        return true;
    }

    private void Finish(string trouble)
    {
        IsApplying = false;

        if (snapshotForRun is not null && applied.Count > 0)
            PathSnapshots.RecordApplied(snapshotForRun, applied);

        var parts = new List<string>();

        if (Plugin.Config.DryRun)
            parts.Add($"dry run: {filed} mod(s) would have been filed away, "
                    + $"{switched} switch(es) thrown");
        else
            parts.Add($"{filed} mod(s) filed away, {switched} switch(es) thrown");

        if (inPlace > 0)
            parts.Add($"{inPlace} already filed away, switched off where they were");

        if (skipped > 0) parts.Add($"{skipped} skipped because they had moved since the preview");
        if (failed > 0) parts.Add($"{failed} refused");

        LastResult = string.Join(", ", parts) + (trouble.Length > 0 ? $" — {trouble}" : ".");
        LastWasTrouble = trouble.Length > 0 || failed > 0;

        Svc.Log.Information("TDMD: " + LastResult);

        if (Plugin.Config.ReportToChat)
        {
            if (LastWasTrouble) Svc.Chat.PrintError("[TDMD] " + LastResult);
            else Svc.Chat.Print("[TDMD] " + LastResult);
        }

        snapshotForRun = null;
        queue = [];
        disables = new Dictionary<string, List<CleanupPlanner.CollectionSwitch>>();
        cursor = 0;
        Plan = null;

        if (!Plugin.Config.DryRun && (applied.Count > 0 || switched > 0)) onApplied();
    }

    private bool Fail(string why)
    {
        LastResult = why;
        LastWasTrouble = true;

        Svc.Log.Information("TDMD: not cleaning up — " + why);

        return false;
    }

    // ------------------------------------------------------------------ backing up first

    /// <summary>
    /// Packs the mods about to be deleted into one zip of .pmp files.
    /// </summary>
    //
    // Only the mods on the ticket list, not the whole selection: a ticket is what proves a mod is
    // already switched off and already filed away, and anything else in the selection is not about
    // to be deleted and has no business in a backup taken for this.
    //
    // Returns the set separately from the result because that set is what the gateway checks. A mod
    // whose folder was missing, whose .pmp came back unreadable, or which did not survive the
    // read-back is simply not in it, and so cannot be deleted however it was ticked.
    private (ArchiveResult Result, IReadOnlySet<string> BackedUp) BackUp(
        IReadOnlyList<DeleteTicket> tickets,
        IReadOnlyList<ModRecord> mods,
        string modRoot)
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var ticket in tickets) wanted.Add(ticket.Directory);

        var packing = new List<ModRecord>(wanted.Count);

        foreach (var mod in mods)
            if (wanted.Contains(mod.Directory)) packing.Add(mod);

        var destination = BackupPath();

        Svc.Log.Warning($"TDMD: packing {packing.Count} mod(s) into \"{destination}\" "
                      + "before deleting anything.");

        var result = new ModArchiver((message, ex) =>
            {
                if (ex is null) Svc.Log.Warning(message);
                else Svc.Log.Error(ex, message);
            })
            .Archive(packing, modRoot, destination, CancellationToken.None, PriorUseOf(packing));

        return (result, result.Backed);
    }

    /// <summary>
    /// What each mod about to be deleted used to be switched on in.
    /// </summary>
    //
    // Copied into the backup because this is the last moment it can be. A mod is only deletable
    // once it is switched off everywhere, so there is nothing live left to read: the only account
    // of where it used to be on is the one the clean-up wrote when it switched it off. That lives
    // in the layout snapshots, which keep the last ten - and the backup zip is kept forever. Left
    // where it is, the record would quietly outlive its usefulness: delete a mod today and ten
    // clean-ups later the backup can still put the files back, but no longer knows where they
    // belong.
    //
    // Failing to find anything is not an error. A mod filed away by hand in Penumbra, or by a
    // version of this plugin from before the record existed, simply has no entry, and the restore
    // says so rather than guessing.
    private Dictionary<string, List<PriorCollection>> PriorUseOf(List<ModRecord> packing)
    {
        var directories = new List<string>(packing.Count);

        foreach (var mod in packing) directories.Add(mod.Directory);

        var records = new List<IReadOnlyDictionary<string, List<string>>>();

        // Newest first, which is what the resolver needs: a mod filed away more than once was
        // last switched on in whatever the most recent clean-up found.
        foreach (var snapshot in PathSnapshots.All()) records.Add(snapshot.SwitchedOff);

        var names = new Dictionary<Guid, string>();

        foreach (var pair in penumbra.GetCollections()) names[pair.Key] = pair.Value;

        var found = PriorUse.Resolve(directories, records, names);

        var on = 0;

        foreach (var pair in found) on += pair.Value.Count;

        Svc.Log.Information(
            $"TDMD: the backup records where {found.Count} of {packing.Count} mod(s) were "
            + $"switched on, {on} collection assignment(s) in all.");

        return found;
    }

    /// <summary>Where this run's zip goes: one file per run, named for the moment it was taken.</summary>
    private static string BackupPath()
    {
        var folder = Plugin.Config.BackupDirectory.Length > 0
            ? Plugin.Config.BackupDirectory
            : Storage.EnsureDir("backups");

        return System.IO.Path.Combine(
            folder, $"deleted-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
    }

    // ------------------------------------------------------------------ deleting

    /// <summary>
    /// Starts deleting the mods on a ticket list. There is no undo and this makes no pretence of one.
    /// </summary>
    //
    // Returns as soon as the backup has been handed to a worker, which is the whole point: see the
    // note on the delete fields for what pressing this used to do to the game.
    //
    // The order is the safety property and it has not changed. Nothing is sent until a backup has
    // been written AND read back, and a mod the backup could not account for is never deleted. A
    // dry run packs the mods up too, because the question a dry run is asked to answer is whether
    // the real thing would work, and the backup is the part of it that can fail.
    public string Delete(
        IReadOnlyList<DeleteTicket> tickets,
        IReadOnlyList<ModRecord> mods,
        string modRoot,
        long snapshotUnixMs)
    {
        if (IsApplying || IsDeleting) return "something else is still running.";

        if (tickets.Count == 0) return "nothing is eligible, so nothing was deleted.";

        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var ticket in tickets) wanted.Add(ticket.Directory);

        var packList = new List<ModRecord>(wanted.Count);

        foreach (var mod in mods)
            if (wanted.Contains(mod.Directory)) packList.Add(mod);

        deleteQueue = [.. tickets];
        deleteMods = [.. mods];
        deleteModRoot = modRoot;
        deleteSnapshotMs = snapshotUnixMs;
        deleteCursor = 0;
        deleted = 0;
        deleteRefused = 0;
        packedSoFar = 0;
        packedTotal = packList.Count;
        consecutiveFailures = 0;

        deleteCts = new CancellationTokenSource();
        IsDeleting = true;
        LastResult = "";
        LastWasTrouble = false;

        var destination = BackupPath();
        var prior = PriorUseOf(packList);
        var token = deleteCts.Token;

        Svc.Log.Warning($"TDMD: packing {packList.Count} mod(s) into \"{destination}\" "
                      + "before deleting anything.");

        // The worker touches only files and the counter. Everything that talks to Penumbra waits
        // for the frame thread in Tick.
        packing = System.Threading.Tasks.Task.Run(() => new ModArchiver((message, ex) =>
            {
                if (ex is null) Svc.Log.Warning(message);
                else Svc.Log.Error(ex, message);
            })
            .Archive(packList, modRoot, destination, token, prior,
                     () => Interlocked.Increment(ref packedSoFar)), token);

        return $"packing {packList.Count} mod(s) into a backup first — nothing is deleted yet.";
    }

    /// <summary>Moves a running deletion along. Called every frame, like the clean-up's own tick.</summary>
    private void TickDelete()
    {
        // Phase one: wait for the backup. Checked rather than awaited, because this is the frame
        // thread and the whole bug was blocking it.
        if (packing is not null)
        {
            if (!packing.IsCompleted) return;

            var archive = Result(packing);

            packing = null;

            if (archive is null || !archive.Ok)
            {
                FinishDeleting(archive?.Why.Length > 0
                    ? archive.Why
                    : "the backup could not be written, so nothing was deleted.", true);

                return;
            }

            LastBackup = archive;
            deleteBackedUp = archive.Backed;

            foreach (var problem in archive.Problems) Svc.Log.Warning("TDMD: " + problem);

            return;
        }

        if (deleteCts?.IsCancellationRequested == true)
        {
            FinishDeleting($"stopped after {deleted} of {deleteQueue.Count}; "
                         + "the backup still holds every one of them.", true);

            return;
        }

        if (!penumbra.Ready)
        {
            FinishDeleting("Penumbra went away, so the rest were left alone.", true);
            return;
        }

        if (deleteCursor >= deleteQueue.Count)
        {
            FinishDeleting("", deleteRefused > 0);
            return;
        }

        // Sending is cheap next to packing, but it is still an IPC call per mod and there can be
        // hundreds, so it gets the same frame budget as everything else.
        var budget = Stopwatch.StartNew();

        while (deleteCursor < deleteQueue.Count
               && budget.Elapsed.TotalMilliseconds < Plugin.Config.FrameBudgetMs)
        {
            var ticket = deleteQueue[deleteCursor++];

            var result = gateway.Delete(
                ticket, ticket.Directory, ticket.ModName, deleteSnapshotMs, deleteBackedUp);

            if (result.Outcome == GateOutcome.DryRun || result.Ok)
            {
                deleted++;
                consecutiveFailures = 0;
                continue;
            }

            deleteRefused++;
            consecutiveFailures++;

            Svc.Log.Error($"TDMD: refused to delete \"{ticket.Directory}\": {result.Detail}");

            // The same give-up rule the clean-up uses. Three refusals in a row is Penumbra saying
            // something systemic, and grinding through another two hundred will not improve it.
            if (consecutiveFailures >= GiveUpAfter)
            {
                FinishDeleting($"stopped after {GiveUpAfter} refusals in a row — the log says why. "
                             + "The backup holds everything.", true);

                return;
            }
        }
    }

    /// <summary>The worker's answer, or null if it threw.</summary>
    private static ArchiveResult? Result(System.Threading.Tasks.Task<ArchiveResult> task)
    {
        if (task.IsCanceled) return ArchiveResult.Failed("the backup was cancelled.");

        if (task.IsFaulted)
        {
            Svc.Log.Error(task.Exception, "TDMD: the backup threw.");

            return ArchiveResult.Failed("the backup failed with an error, so nothing was deleted.");
        }

        return task.Result;
    }

    private void FinishDeleting(string trouble, bool wasTrouble)
    {
        IsDeleting = false;

        deleteCts?.Dispose();
        deleteCts = null;
        packing = null;

        var summary = Plugin.Config.DryRun
            ? $"dry run: {deleted} mod(s) would have been deleted"
            : $"{deleted} mod(s) deleted";

        if (deleteRefused > 0) summary += $", {deleteRefused} refused";

        if (LastBackup is { } archive && archive.Path.Length > 0)
            summary += $". {archive.Backed.Count} mod(s) are in "
                     + $"{System.IO.Path.GetFileName(archive.Path)} "
                     + $"({Format.Bytes(archive.Bytes)}), in "
                     + $"{System.IO.Path.GetDirectoryName(archive.Path)}";

        LastResult = summary + (trouble.Length > 0 ? $" — {trouble}" : ".");
        LastWasTrouble = wasTrouble;

        Svc.Log.Warning("TDMD: " + LastResult);

        if (Plugin.Config.ReportToChat) Svc.Chat.Print("[TDMD] " + LastResult);

        if (!Plugin.Config.DryRun && deleted > 0) onApplied();
    }
}
