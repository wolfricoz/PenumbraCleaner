using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Disk;
using ThoseDamnMods.Services.Penumbra;

namespace ThoseDamnMods.Services.Organise;

/// <summary>Puts mods back out of a backup zip, one per frame, through the gateway.</summary>
//
// The split here is forced by where things are allowed to run. Taking a .pmp out of a zip is file
// IO and must not happen on the framework thread; handing it to Penumbra is an IPC call and must
// happen on nothing else. So each mod is one tick: extract, install, drop the temp copy.
//
// One per frame rather than all at once because Penumbra's importer does real work - it unpacks the
// archive into the mod directory and re-reads it - and forty of those in a single frame is a
// visible hitch in a running game.
public sealed class Restorer
{
    private readonly PenumbraIpc penumbra;
    private readonly PenumbraGateway gateway;
    private readonly Action onDone;

    private string backup = "";
    private List<BackedUpMod> queue = [];
    private int cursor;
    private int restored;
    private int failed;

    /// <summary>Mods that imported and have collections to be switched back on in.</summary>
    //
    // A second pass rather than part of the first, because Penumbra has to have registered the
    // mod before it can be switched on in anything, and the import that registers it has only
    // just been handed over. Doing both in one frame asks Penumbra about a mod it may not have
    // finished reading, and the answer would be ModMissing for reasons that have nothing to do
    // with whether the restore worked.
    private readonly List<BackedUpMod> switching = [];

    private bool switchBackOn;
    private int switchCursor;
    private int switchedOn;
    private int switchFailed;

    public Restorer(PenumbraIpc penumbra, PenumbraGateway gateway, Action onDone)
    {
        this.penumbra = penumbra;
        this.gateway = gateway;
        this.onDone = onDone;
    }

    public bool IsRestoring { get; private set; }

    public int Done => cursor + switchCursor;

    public int Total => queue.Count + switching.Count;

    /// <summary>True once the imports are done and the switching back on has started.</summary>
    public bool SwitchingBackOn => cursor >= queue.Count && switchCursor < switching.Count;

    /// <summary>What happened to each mod, kept so the panel can show it afterwards.</summary>
    public List<RestoreOutcome> Outcomes { get; } = [];

    public string LastResult { get; private set; } = "";

    public bool LastWasTrouble { get; private set; }

    /// <summary>Starts putting the chosen mods back. Returns false when it will not start.</summary>
    public bool Start(
        BackupFacts from, IReadOnlyCollection<string> entryNames, bool alsoSwitchBackOn = false)
    {
        if (IsRestoring) return false;

        if (penumbra.State != PenumbraState.Ready)
        {
            LastResult = "Penumbra is not ready, so nothing was put back.";
            LastWasTrouble = true;
            return false;
        }

        var wanted = new HashSet<string>(entryNames, StringComparer.OrdinalIgnoreCase);
        var picked = new List<BackedUpMod>();

        foreach (var mod in from.Mods)
        {
            if (!wanted.Contains(mod.Pmp)) continue;

            // A row the backup could not account for, or one whose file is not really in the zip,
            // has nothing behind it. Offering it would be inviting a failure the manifest already
            // predicted.
            if (!mod.BackedUp || !mod.Present) continue;

            picked.Add(mod);
        }

        if (picked.Count == 0)
        {
            LastResult = "None of the ticked mods is actually in that zip.";
            LastWasTrouble = true;
            return false;
        }

        backup = from.Path;
        queue = picked;
        cursor = 0;
        restored = 0;
        failed = 0;
        switching.Clear();
        switchBackOn = alsoSwitchBackOn;
        switchCursor = 0;
        switchedOn = 0;
        switchFailed = 0;
        Outcomes.Clear();
        LastResult = "";
        LastWasTrouble = false;
        IsRestoring = true;

        return true;
    }

    public void Cancel()
    {
        if (!IsRestoring) return;

        Finish($"Stopped after {restored} of {queue.Count}.");
    }

    /// <summary>One mod per frame. Called from the plugin's framework tick.</summary>
    public void Tick()
    {
        if (!IsRestoring) return;

        if (cursor >= queue.Count)
        {
            if (switchCursor < switching.Count)
            {
                SwitchOneBackOn();
                return;
            }

            Finish(Summary());
            return;
        }

        var mod = queue[cursor++];
        var label = mod.Name.Length > 0 ? mod.Name : mod.Pmp;

        var temp = BackupReader.Extract(backup, mod.Pmp);

        if (temp is null)
        {
            failed++;
            Outcomes.Add(new RestoreOutcome(mod.Directory, label, false,
                "could not be taken out of the zip"));
            return;
        }

        try
        {
            var result = gateway.Install(temp, label);

            // Ok rather than Changed, because a dry run is a deliberate hold rather than a
            // failure and must not be counted as one.
            if (result.Ok)
            {
                restored++;

                Outcomes.Add(new RestoreOutcome(mod.Directory, label, true,
                    result.Outcome == GateOutcome.DryRun ? "held by the dry run" : "imported"));

                // Queued rather than done now: see the note on the field.
                if (switchBackOn && mod.Directory.Length > 0 && mod.EnabledIn.Count > 0)
                    switching.Add(mod);
            }
            else
            {
                failed++;

                Outcomes.Add(new RestoreOutcome(mod.Directory, label, false,
                    result.Detail.Length > 0 ? result.Detail : result.Code.ToString()));
            }
        }
        finally
        {
            // Always, including when the install threw. These are temp copies of files that are
            // still safely in the zip, so there is never a reason to keep one.
            BackupReader.Forget(temp);
        }
    }

    /// <summary>Switches one restored mod back on everywhere it used to be. One per frame.</summary>
    //
    // Each collection is a separate call and each is reported on its own, because they fail
    // independently: a collection deleted since the backup was taken is gone for good, while the
    // rest of the mod's assignments are perfectly restorable. Half of them working is a real
    // outcome and is described as one rather than rolled up into a failure.
    private void SwitchOneBackOn()
    {
        var mod = switching[switchCursor++];
        var label = mod.Name.Length > 0 ? mod.Name : mod.Pmp;

        var on = 0;
        var refusals = new List<string>();

        foreach (var collection in mod.EnabledIn)
        {
            var result = gateway.SetEnabled(collection.Id, mod.Directory, mod.Name, true);

            if (result.Ok)
            {
                on++;
                continue;
            }

            refusals.Add($"{collection.Label}: "
                       + (result.Detail.Length > 0 ? result.Detail : result.Code.ToString()));
        }

        switchedOn += on;

        if (refusals.Count == 0)
        {
            Outcomes.Add(new RestoreOutcome(mod.Directory, label, true,
                $"switched back on in {Names(mod)}"));

            return;
        }

        switchFailed += refusals.Count;

        // Reported as trouble only when nothing worked. A mod back on in two of its three former
        // collections has been restored; it just has not been restored completely, and saying so
        // is more use than calling it a failure.
        Outcomes.Add(new RestoreOutcome(mod.Directory, label, on > 0,
            on > 0
                ? $"switched back on in {on} of {mod.EnabledIn.Count}; "
                  + string.Join("; ", refusals)
                : "could not be switched back on — " + string.Join("; ", refusals)));
    }

    /// <summary>The collections a mod went back on in, for the line that says so.</summary>
    private static string Names(BackedUpMod mod)
    {
        var labels = new List<string>(mod.EnabledIn.Count);

        foreach (var collection in mod.EnabledIn) labels.Add(collection.Label);

        return string.Join(", ", labels);
    }

    /// <summary>The one line at the end, covering both passes.</summary>
    private string Summary()
    {
        var text = failed == 0
            ? $"Put {restored} mod(s) back. Penumbra has them again."
            : $"Put {restored} mod(s) back; {failed} could not be imported.";

        if (!switchBackOn) return text;

        if (switching.Count == 0)
            return text + " None of them had a record of where it used to be switched on, so "
                 + "they are all off for now.";

        if (switchFailed == 0)
            return text + $" {switchedOn} collection assignment(s) were put back too.";

        return text + $" {switchedOn} collection assignment(s) were put back, and "
             + $"{switchFailed} could not be — the list below says which.";
    }

    private void Finish(string message)
    {
        IsRestoring = false;
        queue = [];
        cursor = 0;
        backup = "";

        LastResult = message;
        LastWasTrouble = failed > 0;

        if (Plugin.Config.ReportToChat)
        {
            if (LastWasTrouble) Svc.Chat.PrintError("[TDMD] " + message);
            else Svc.Chat.Print("[TDMD] " + message);
        }

        // A restore changes what Penumbra holds, so everything the UI is showing is now one mod
        // out of date. The caller marks the snapshot stale rather than rescanning behind the
        // user's back: a scan of this library is not free and they may want several back.
        onDone();
    }
}
