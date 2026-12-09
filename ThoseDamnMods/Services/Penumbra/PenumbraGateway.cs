using System;
using System.Collections.Generic;
using Dalamud.Plugin.Ipc;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Penumbra;

/// <summary>What became of an attempt to change something.</summary>
public enum GateOutcome
{
    /// <summary>Penumbra was asked, and answered.</summary>
    Sent,

    /// <summary>A guard said no. Nothing left this plugin.</summary>
    Refused,

    /// <summary>Dry run is on, so the call was written to the log instead of made.</summary>
    DryRun,

    /// <summary>Penumbra is missing, switched off, or speaking a version we will not touch.</summary>
    NotReady,
}

/// <summary>The result of one attempt, including why it was refused if it was.</summary>
public readonly record struct GateResult(GateOutcome Outcome, PenumbraEc Code, string Detail)
{
    /// <summary>True when nothing is wrong — it either went through or was deliberately held back.</summary>
    public bool Ok =>
        (Outcome is GateOutcome.Sent or GateOutcome.DryRun)
        && (Code is PenumbraEc.Success or PenumbraEc.NothingChanged);

    public bool Changed => Outcome == GateOutcome.Sent && Code == PenumbraEc.Success;

    public static GateResult Refused(string why) =>
        new(GateOutcome.Refused, PenumbraEc.InvalidArgument, why);
}

/// <summary>The only place in this plugin that can change anything in Penumbra.</summary>
//
// Every mutating call gate is subscribed here and nowhere else, and an architecture test in the
// test project scans every source file to keep it that way. The reason that test exists rather than
// a note in a readme: the dangerous calls are one line each and look exactly like the harmless ones
// beside them, so the rule needs something that fails a build rather than someone's memory.
//
// Four methods, and each goes through the same four steps in the same order: is Penumbra there, do
// the guards allow it, is this a dry run, send it and write down what came back. Nothing skips a
// step, and nothing here decides policy - the guards in Models/Guards.cs do, where they are pure
// and tested without a game.
public sealed class PenumbraGateway
{
    private readonly PenumbraIpc penumbra;

    private readonly ICallGateSubscriber<string, string, string, int> setModPath;
    private readonly ICallGateSubscriber<Guid, string, string, bool, int> trySetMod;
    private readonly ICallGateSubscriber<Guid, string, string, bool, int> tryInheritMod;
    private readonly ICallGateSubscriber<string, string, int> deleteMod;
    private readonly ICallGateSubscriber<string, string, int> reloadMod;

    /// <summary>Hands Penumbra a .pmp to import. The one call here that creates rather than changes.</summary>
    //
    // Typed <string, int> because the provider is FuncProvider<string, Int32>: the parameter is a
    // path to an archive file, not a mod folder, and the int is a PenumbraApiEc. Subscribing it as
    // anything else would fail at the call gate rather than at compile time.
    private readonly ICallGateSubscriber<string, int> installMod;

    public PenumbraGateway(PenumbraIpc penumbra)
    {
        this.penumbra = penumbra;

        var pi = Svc.PluginInterface;

        setModPath = pi.GetIpcSubscriber<string, string, string, int>("Penumbra.SetModPath.V5");
        trySetMod = pi.GetIpcSubscriber<Guid, string, string, bool, int>("Penumbra.TrySetMod.V5");

        // Subscribed but never used to change anything. Its existence is the evidence that
        // TrySetMod's flag is not about inheritance; see ProbeFlagMeaning.
        tryInheritMod = pi.GetIpcSubscriber<Guid, string, string, bool, int>("Penumbra.TryInheritMod.V5");
        deleteMod = pi.GetIpcSubscriber<string, string, int>("Penumbra.DeleteMod.V5");
        reloadMod = pi.GetIpcSubscriber<string, string, int>("Penumbra.ReloadMod.V5");
        installMod = pi.GetIpcSubscriber<string, int>("Penumbra.InstallMod.V5");
    }

    // ------------------------------------------------------------------ moving

    /// <summary>Moves a mod to a new place in Penumbra's sort tree.</summary>
    //
    // The only mutation this plugin performs in normal use, and the mildest: Penumbra's sort path is
    // virtual, kept in its own JSON, so this moves nothing on disk and a snapshot puts it back.
    public GateResult SetPath(string directory, string modName, string newPath, string currentPath)
    {
        if (NotReady() is { } blocked) return blocked;

        var verdict = Guards.SetPath(
            directory, newPath, currentPath, Plugin.Config.SetModPathArgOrderConfirmed);

        if (!verdict.Ok) return Refuse("SetModPath", directory, verdict.Refusal);

        if (Plugin.Config.DryRun)
            return Held("SetModPath", $"\"{directory}\" from \"{currentPath}\" to \"{newPath}\"");

        return Send("SetModPath", directory,
            () => setModPath.InvokeFunc(directory, modName, newPath),
            $"to \"{newPath}\"");
    }

    // ------------------------------------------------------------------ enabling

    /// <summary>Switches a mod on or off in one collection.</summary>
    //
    // Refused outright while what TrySetMod's flag controls is unestablished; see Guards.SetEnabled
    // for why that is a refusal and not a warning.
    public GateResult SetEnabled(Guid collectionId, string directory, string modName, bool enabled)
    {
        if (NotReady() is { } blocked) return blocked;

        var verdict = Guards.SetEnabled(collectionId, directory, Plugin.Config.TrySetModMeaning);

        if (!verdict.Ok) return Refuse("TrySetMod", directory, verdict.Refusal);

        if (Plugin.Config.DryRun)
            return Held("TrySetMod",
                $"\"{directory}\" {(enabled ? "on" : "off")} in collection {collectionId}");

        return Send("TrySetMod", directory,
            () => trySetMod.InvokeFunc(collectionId, directory, modName, enabled),
            $"{(enabled ? "on" : "off")} in {collectionId}");
    }

    // ------------------------------------------------------------------ deleting

    /// <summary>Deletes a mod. Only with a ticket and a backup that was written and read back.</summary>
    //
    // backedUp comes from re-opening the archive this plugin just wrote and finding the mod inside
    // it, so a mod the backup missed cannot be deleted even though every other condition holds.
    public GateResult Delete(
        DeleteTicket? ticket,
        string directory,
        string modName,
        long snapshotUnixMs,
        IReadOnlySet<string> backedUp)
    {
        if (NotReady() is { } blocked) return blocked;

        var verdict = Guards.Delete(ticket, directory, snapshotUnixMs, backedUp);

        if (!verdict.Ok) return Refuse("DeleteMod", directory, verdict.Refusal);

        if (Plugin.Config.DryRun) return Held("DeleteMod", $"\"{directory}\"");

        // Logged at warning, not information. This is the one call in the plugin with no undo, and
        // the log is the only record of it afterwards.
        Svc.Log.Warning($"TDMD: deleting \"{directory}\" — it was switched off everywhere and "
                      + $"filed under \"{ticket!.CurrentPath}\".");

        return Send("DeleteMod", directory,
            () => deleteMod.InvokeFunc(directory, modName), "deleted");
    }

    // ------------------------------------------------------------------ reloading

    /// <summary>Asks Penumbra to re-read a mod from disk.</summary>
    public GateResult Reload(string directory, string modName)
    {
        if (NotReady() is { } blocked) return blocked;

        var verdict = Guards.Reload(directory);

        if (!verdict.Ok) return Refuse("ReloadMod", directory, verdict.Refusal);

        if (Plugin.Config.DryRun) return Held("ReloadMod", $"\"{directory}\"");

        return Send("ReloadMod", directory,
            () => reloadMod.InvokeFunc(directory, modName), "reloaded");
    }

    /// <summary>Asks Penumbra to import a .pmp from a path on disk.</summary>
    //
    // The only door here that adds something rather than changing something, and the only one
    // whose argument is a file rather than a mod. Penumbra does the extracting, the naming and the
    // placing, exactly as it would for a file dropped on its own window - this plugin still never
    // writes inside the mod directory.
    //
    // Deliberately not held back by the dry run in the same way the others are. A restore is what
    // somebody does after losing a mod, and silently not doing it would be the worst possible
    // moment to be cautious - so the dry run reports it and refuses, rather than pretending.
    public GateResult Install(string archivePath, string label)
    {
        if (NotReady() is { } blocked) return blocked;

        var verdict = Guards.Install(archivePath);

        if (!verdict.Ok) return Refuse("InstallMod", label, verdict.Refusal);

        if (Plugin.Config.DryRun)
            return Held("InstallMod", $"\"{label}\" — turn the dry run off to really put it back");

        return Send("InstallMod", label,
            () => installMod.InvokeFunc(archivePath), "handed back to Penumbra");
    }

    // ------------------------------------------------------------------ the probes

    /// <summary>
    /// Settles what TrySetMod's flag controls, without changing anything at all.
    /// </summary>
    //
    // This replaces the original plan's mutating probe, which needed a throwaway collection and the
    // user's explicit confirmation, and it is better evidence rather than merely cheaper.
    //
    // Penumbra documents two separate calls: TrySetMod "to set the enabled state of a mod in a
    // collection", and TryInheritMod "to set the inheritance state of a mod in a collection". If
    // both are registered, TrySetMod's bool cannot be the inheritance flag, because inheritance has
    // its own call. So the question is not what the flag means - it is whether this Penumbra is the
    // one that documentation describes.
    //
    // Both are asked with a nil collection id, for which Penumbra documents InvalidArgument and no
    // change, and with a mod folder name that cannot exist, which would be ModMissing. Either
    // answer proves the call is there; neither touches a single setting. A label that is not
    // registered throws instead, which is the third outcome and the one that leaves us unsure.
    public (TrySetModMeaning Meaning, string Explanation) ProbeFlagMeaning()
    {
        if (!penumbra.Ready)
            return (TrySetModMeaning.Unknown, "Penumbra is not ready, so nothing was asked.");

        const string nowhere = "tdmd-no-such-mod-9f3a1c";

        var setMod = Ask("TrySetMod", () => trySetMod.InvokeFunc(Guid.Empty, nowhere, "", true));

        if (setMod is null)
            return (TrySetModMeaning.Unknown,
                "Penumbra has no TrySetMod.V5 at all, so this plugin cannot switch mods off.");

        var inherit = Ask("TryInheritMod", () => tryInheritMod.InvokeFunc(Guid.Empty, nowhere, "", true));

        if (inherit is null)
            return (TrySetModMeaning.Unknown,
                "Penumbra answered TrySetMod but has no separate TryInheritMod.V5. On this version "
                + "the flag could be either thing, so nothing will be switched off.");

        return (TrySetModMeaning.Enabled,
            $"TrySetMod answered {setMod} and TryInheritMod answered {inherit}, so both exist. "
            + "Inheritance has its own call, which leaves TrySetMod's flag as the enabled state - "
            + "which is also what Penumbra's own documentation says it is.");
    }

    /// <summary>
    /// Settles both unknowns if they are still open, so an apply can proceed. Changes nothing.
    /// </summary>
    //
    // Called at the start of an apply rather than left to the user to remember. The flag check
    // needs nothing but Penumbra; the argument-order check needs one real mod and its current
    // path, which an apply has in its first row and a startup check does not.
    public (bool Ok, string Why) Settle(string directory, string modName, string currentPath)
    {
        if (Plugin.Config.TrySetModMeaning == TrySetModMeaning.Unknown)
        {
            var (meaning, explanation) = ProbeFlagMeaning();

            if (meaning != TrySetModMeaning.Unknown)
            {
                Plugin.Config.TrySetModMeaning = meaning;
                Plugin.Config.Save();

                Svc.Log.Information("TDMD: " + explanation);
            }
        }

        if (Plugin.Config.SetModPathArgOrderConfirmed) return (true, "");

        var (code, why) = ProbeSetModPathOrder(directory, modName, currentPath);

        if (code is PenumbraEc.NothingChanged)
        {
            Plugin.Config.SetModPathArgOrderConfirmed = true;
            Plugin.Config.Save();

            Svc.Log.Information("TDMD: " + why);

            return (true, "");
        }

        return (false, $"Penumbra answered {code} when asked to put \"{directory}\" exactly where "
                     + $"it already is. {why} Nothing was sent.");
    }

    /// <summary>
    /// Settles both unknowns, picking a mod from the library that the path check can use.
    /// </summary>
    //
    // Separate from Settle because of what the path check is: asking Penumbra to put a mod exactly
    // where it already is. That needs a mod which is already somewhere, and the caller's first
    // ticked row may well be a mod at the root with no path to send back.
    //
    // Called when a preview is built rather than when one is applied. Everything downstream reads
    // these two facts - whether the clean-up may include a switch-off at all, whether a row counts
    // as unsafe - so settling after the plan was built would show the user a preview reasoned from
    // facts the apply then had to disagree with. It changes nothing either way.
    public (bool Ok, string Why) SettleFrom(IReadOnlyList<ModRecord> mods)
    {
        if (Plugin.Config.ProbeSatisfied) return (true, "");

        foreach (var mod in mods)
        {
            if (mod.Directory.Length == 0 || mod.Ipc.SortPath.Length == 0) continue;

            return Settle(
                mod.Directory,
                mod.Ipc.DisplayName.Length > 0 ? mod.Ipc.DisplayName : mod.Name,
                mod.Ipc.SortPath);
        }

        // Reachable, and not an error on the user's part: a library Penumbra has never filed
        // anything in has no mod whose own path can be sent back to it.
        return (false,
            "None of these mods is in a folder, and the safe way to confirm how Penumbra takes a "
            + "path is to ask it to put a mod exactly where it already is. File one mod into a "
            + "folder in Penumbra's own window and scan again, or run \"/tdmods probe\".");
    }

    /// <summary>Invokes a refusal-only probe, returning null when the label is not there.</summary>
    private static PenumbraEc? Ask(string what, Func<int> call)
    {
        try
        {
            var code = (PenumbraEc)call();

            Svc.Log.Information($"TDMD: probe asked {what} about nothing and got {code}.");

            // Anything other than a refusal means it did not understand the question the way the
            // documentation says it would, and we do not get to assume the rest.
            return code is PenumbraEc.InvalidArgument or PenumbraEc.ModMissing
                   or PenumbraEc.CollectionMissing
                ? code
                : null;
        }
        catch (Exception ex)
        {
            Svc.Log.Information($"TDMD: Penumbra has no {what} — {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Asks Penumbra to put a mod exactly where it already is, to learn the argument order.
    ///
    /// The one call here that ignores both the dry-run switch and the argument-order guard, and it
    /// is safe to because of what it asks for rather than because of a promise. Sending a mod's own
    /// current path means the right argument order is a no-op that reports NothingChanged, and the
    /// wrong order has Penumbra looking for a mod named after a path, which it cannot find. Neither
    /// outcome changes anything, and the two are told apart by the code that comes back.
    ///
    /// It has to live here: this is the only file allowed to hold a mutating subscriber, and the
    /// architecture test enforces that whether the call can do harm or not.
    /// </summary>
    public (PenumbraEc Code, string Explanation) ProbeSetModPathOrder(
        string directory, string modName, string currentPath)
    {
        if (!penumbra.Ready)
            return (PenumbraEc.SystemDisposed, "Penumbra is not ready, so nothing was asked.");

        if (string.IsNullOrWhiteSpace(directory))
            return (PenumbraEc.ModMissing, "no mod to ask about.");

        if (string.IsNullOrWhiteSpace(currentPath))
            return (PenumbraEc.InvalidArgument,
                "that mod has no path to send back, so this cannot be judged on it.");

        try
        {
            var code = (PenumbraEc)setModPath.InvokeFunc(directory, modName, currentPath);

            Svc.Log.Information($"TDMD: probe sent SetModPath(\"{directory}\", \"{modName}\", "
                              + $"\"{currentPath}\") and got {code}.");

            return code switch
            {
                PenumbraEc.NothingChanged => (code,
                    "the arguments go out in the order this plugin sends them. "
                    + "Penumbra found the mod and saw nothing to change, which is the no-op."),

                PenumbraEc.Success => (code,
                    "Penumbra reported a change where there was nothing to change. The order is "
                    + "probably right, but check the mod is still where it was before trusting it."),

                PenumbraEc.ModMissing => (code,
                    "Penumbra could not find the mod, which means it is reading one of our other "
                    + "arguments as the folder name. The order is NOT what this plugin assumes."),

                PenumbraEc.InvalidArgument or PenumbraEc.PathRenameFailed => (code,
                    "Penumbra refused the arguments outright, so the order is not what this "
                    + "plugin assumes."),

                _ => (code, "an answer this probe does not know how to read."),
            };
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: the SetModPath probe threw.");

            return (PenumbraEc.UnknownError,
                "the call itself failed, which usually means it takes a different number of "
                + $"arguments than this plugin sends: {ex.Message}");
        }
    }

    /// <summary>
    /// Switches one mod in one collection, for the probe that learns what the flag means.
    ///
    /// Separate from SetEnabled because SetEnabled refuses while the meaning is unknown, and this
    /// is the call that establishes it. The safety comes from the probe's own preconditions - an
    /// unassigned collection, a mod the user named, and the state read before and put back after -
    /// not from the guards, which cannot help until the answer exists.
    /// </summary>
    public (PenumbraEc Code, string Detail) ProbeTrySetMod(
        Guid collectionId, string directory, string modName, bool flag)
    {
        if (!penumbra.Ready)
            return (PenumbraEc.SystemDisposed, "Penumbra is not ready.");

        if (collectionId == Guid.Empty || string.IsNullOrWhiteSpace(directory))
            return (PenumbraEc.InvalidArgument, "the probe was handed nothing to work on.");

        try
        {
            var code = (PenumbraEc)trySetMod.InvokeFunc(collectionId, directory, modName, flag);

            Svc.Log.Warning($"TDMD: probe sent TrySetMod({collectionId}, \"{directory}\", "
                          + $"\"{modName}\", {flag}) and got {code}.");

            return (code, $"TrySetMod(..., {flag}) answered {code}");
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: the TrySetMod probe threw.");

            return (PenumbraEc.UnknownError,
                "the call itself failed, which usually means it takes a different number of "
                + $"arguments than this plugin sends: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ the four steps

    private GateResult? NotReady()
    {
        if (penumbra.Ready) return null;

        return new GateResult(GateOutcome.NotReady, PenumbraEc.SystemDisposed,
            penumbra.StateDescription);
    }

    private static GateResult Refuse(string call, string directory, string why)
    {
        Svc.Log.Information($"TDMD: refused {call} for \"{directory}\" — {why}");

        return GateResult.Refused(why);
    }

    private static GateResult Held(string call, string what)
    {
        Svc.Log.Information($"TDMD: dry run, so {call} was not sent: {what}");

        return new GateResult(GateOutcome.DryRun, PenumbraEc.NothingChanged,
            $"dry run: {call} {what}");
    }

    /// <summary>
    /// Makes the call and writes down what happened.
    ///
    /// Everything that leaves this plugin is logged with the mod, the call and the code that came
    /// back. A change that cannot be reconstructed from the log afterwards cannot be explained to
    /// whoever is wondering what moved their mods.
    /// </summary>
    private static GateResult Send(string call, string directory, Func<int> invoke, string what)
    {
        try
        {
            var code = (PenumbraEc)invoke();

            Svc.Log.Information($"TDMD: {call} \"{directory}\" {what} — {code}");

            return new GateResult(GateOutcome.Sent, code, $"{call}: {code}");
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, $"TDMD: {call} threw for \"{directory}\".");

            return new GateResult(GateOutcome.Sent, PenumbraEc.UnknownError, ex.Message);
        }
    }
}
