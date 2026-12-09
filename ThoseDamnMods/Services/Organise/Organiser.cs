using System;
using System.Collections.Generic;
using System.Diagnostics;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Penumbra;

namespace ThoseDamnMods.Services.Organise;

/// <summary>Holds the previewed plan and sends it, a few mods per frame.</summary>
//
// Everything that decides anything lives in MovePlanner and Guards, both pure. This class does the
// parts that cannot be pure: it talks to the gateway, it writes the snapshot, and it spreads the
// work over frames.
//
// Frame-budgeted for the same reason a scan is. Each move is an IPC call that has to happen on the
// game's own thread, and eight hundred of them in one frame is a visible freeze. A few milliseconds
// a frame is invisible and finishes in a second or two.
public sealed class Organiser
{
    /// <summary>Stop after this many failures in a row rather than grind through the whole library.</summary>
    //
    // If the first three calls fail the fourth will too - a wrong argument order, a Penumbra that
    // has gone away, a path shape it will not take - and eight hundred failures in the log help
    // nobody. The plan stays, so the user can read what went wrong and try again.
    private const int GiveUpAfter = 3;

    private readonly PenumbraIpc penumbra;
    private readonly PenumbraGateway gateway;
    private readonly Action onApplied;

    private readonly Dictionary<string, string> applied = new(StringComparer.OrdinalIgnoreCase);

    private List<MoveRow> queue = [];
    private int cursor;
    private int sent;
    private int failed;
    private int skipped;
    private int consecutiveFailures;
    private PathSnapshot? snapshotForRun;

    public Organiser(PenumbraIpc penumbra, PenumbraGateway gateway, Action onApplied)
    {
        this.penumbra = penumbra;
        this.gateway = gateway;
        this.onApplied = onApplied;
    }

    /// <summary>The plan on screen, or null before anything has been previewed.</summary>
    public MovePlan? Plan { get; private set; }

    public bool IsApplying { get; private set; }

    public int Done => cursor;

    public int Total => queue.Count;

    /// <summary>What happened last time something was applied, for the tab to show.</summary>
    public string LastResult { get; private set; } = "";

    /// <summary>True when the last apply hit trouble, so the message is shown as a problem.</summary>
    public bool LastWasTrouble { get; private set; }

    /// <summary>The snapshot the last apply wrote, which is what Restore offers to go back to.</summary>
    public PathSnapshot? LastSnapshot { get; private set; }

    // ------------------------------------------------------------------ previewing

    public void Preview(AnalysisSnapshot snapshot, SortScheme scheme, MovePlanner.Options options)
    {
        if (IsApplying) return;

        Plan = MovePlanner.Build(snapshot.Mods, scheme, options);
    }

    public void PreviewRestore(
        AnalysisSnapshot snapshot, PathSnapshot target, MovePlanner.Options options)
    {
        if (IsApplying) return;

        Plan = MovePlanner.Restore(snapshot.Mods, target, target.Applied, options);
    }

    public void Discard()
    {
        if (IsApplying) return;

        Plan = null;
    }

    // ------------------------------------------------------------------ applying

    /// <summary>
    /// Writes the snapshot, then starts sending the ticked rows.
    ///
    /// The order matters and is not negotiable: if the snapshot cannot be written, nothing is sent.
    /// A re-filing of the whole library with no way back is the one outcome this feature must never
    /// produce, and a failed write is the only way it could.
    /// </summary>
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

        foreach (var row in Plan.Rows)
            if (row.IsMove && row.Selected) rows.Add(row);

        if (rows.Count == 0) return Fail("no rows are ticked, so there is nothing to send.");

        // Settled against the running Penumbra, by asking for a move that is already true. Nothing
        // is sent until the answer comes back as the no-op it should be.
        var (settled, why) = gateway.SettleFrom(snapshot.Mods);

        if (!settled) return Fail(why);

        var api = penumbra.ApiVersion() ?? (0, 0);

        snapshotForRun = PathSnapshots.Write(
            snapshot.Mods, modRoot, Plan.Label, (api.Item1, api.Item2));

        if (snapshotForRun is null)
            return Fail("the layout snapshot could not be written, so nothing was sent. "
                      + "Without it there would be no way back.");

        applied.Clear();

        queue = rows;
        cursor = 0;
        sent = 0;
        failed = 0;
        skipped = 0;
        consecutiveFailures = 0;
        IsApplying = true;
        LastWasTrouble = false;
        LastResult = "";

        Svc.Log.Information($"TDMD: applying \"{Plan.Label}\" to {rows.Count} mod(s); "
                          + $"layout snapshot written to {snapshotForRun.FileName}.");

        return true;
    }

    public void Cancel()
    {
        if (!IsApplying) return;

        Svc.Log.Information($"TDMD: the apply was cancelled after {sent} of {queue.Count} mod(s).");

        Finish("cancelled");
    }

    /// <summary>
    /// Sends a few more moves. Called every frame while applying.
    /// </summary>
    //
    // Each row's current path is read again right before it is sent, and the row is skipped if it
    // has moved since the plan was built. Penumbra's own window is open while this runs and another
    // plugin may be driving it too; a plan built thirty seconds ago is a statement about then.
    public void Tick()
    {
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
                Svc.Log.Information($"TDMD: skipped \"{row.Directory}\" — Penumbra said {code} "
                                  + "when asked where it is.");
                continue;
            }

            if (!string.Equals(current, row.From, StringComparison.Ordinal))
            {
                skipped++;
                Svc.Log.Information($"TDMD: skipped \"{row.Directory}\" — it was at \"{row.From}\" "
                                  + $"when the plan was made and is at \"{current}\" now.");
                continue;
            }

            var result = gateway.SetPath(row.Directory, row.ModName, row.To, current);

            if (result.Outcome == GateOutcome.DryRun)
            {
                sent++;
                continue;
            }

            if (result.Ok)
            {
                sent++;
                consecutiveFailures = 0;
                applied[row.Directory] = row.To;
                continue;
            }

            failed++;

            if (++consecutiveFailures < GiveUpAfter) continue;

            Svc.Log.Error($"TDMD: giving up after {GiveUpAfter} failures in a row; "
                        + $"the last was \"{row.Directory}\": {result.Detail}");

            Finish($"stopped after {GiveUpAfter} failures in a row — {result.Detail}");
            return;
        }

        if (cursor < queue.Count) return;

        Finish("");
    }

    private void Finish(string trouble)
    {
        IsApplying = false;

        if (snapshotForRun is not null && applied.Count > 0)
            PathSnapshots.RecordApplied(snapshotForRun, applied);

        LastSnapshot = snapshotForRun;

        var parts = new List<string>();

        if (Plugin.Config.DryRun) parts.Add($"dry run: {sent} mod(s) would have moved");
        else parts.Add($"{sent} mod(s) moved");

        if (skipped > 0) parts.Add($"{skipped} skipped because they had moved since the preview");
        if (failed > 0) parts.Add($"{failed} refused by Penumbra");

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
        cursor = 0;
        Plan = null;

        // Every path this plugin holds is now out of date, so the library is read again rather than
        // the old snapshot being patched up. A warm rescan is a second or two.
        if (!Plugin.Config.DryRun && applied.Count > 0) onApplied();
    }

    private bool Fail(string why)
    {
        LastResult = why;
        LastWasTrouble = true;

        Svc.Log.Information("TDMD: not applying — " + why);

        return false;
    }
}
