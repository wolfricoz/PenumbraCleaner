using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>Whether a change may be sent, and the sentence to show when it may not.</summary>
public readonly record struct Verdict(bool Ok, string Refusal)
{
    public static Verdict Allow => new(true, "");

    public static Verdict Refuse(string why) => new(false, why);
}

/// <summary>Proof that a mod is already switched off and already filed away.</summary>
//
// Deletion is step two, never step one, and this is what makes that structural rather than a
// convention the UI is trusted to follow. A ticket can only be built from a scan that actually
// found the mod switched off everywhere and sat under the unused prefix, so Guards.Delete has
// something to check rather than a bool somebody passed in.
public sealed class DeleteTicket
{
    public string Directory { get; init; } = "";
    public string ModName { get; init; } = "";

    /// <summary>The mod's current path in Penumbra's tree, as the scan found it.</summary>
    public string CurrentPath { get; init; } = "";

    /// <summary>The verdict the scan reached, not a flag the caller chose.</summary>
    public UnusedTier Usage { get; init; } = UnusedTier.Used;

    /// <summary>The prefix the plugin files unused mods under, as configured at the time.</summary>
    public string UnusedPrefix { get; init; } = "";

    /// <summary>Which scan this came from, so a stale ticket can be told apart from a fresh one.</summary>
    public long SnapshotUnixMs { get; init; }
}

/// <summary>Every precondition on changing Penumbra, kept pure so it can be hammered in tests.</summary>
//
// None of this needs a game, and that is the point: the rules that stop this plugin doing damage
// are the rules least able to be checked by running it once and watching. Each refusal below has a
// test, and the two that exist because an API detail is unconfirmed refuse by default rather than
// hoping someone remembers to run the probe.
public static class Guards
{
    /// <summary>Characters that would silently deepen or escape the sort tree.</summary>
    private static readonly char[] Separators = ['/', '\\'];

    // ------------------------------------------------------------------ paths

    /// <summary>
    /// Checks a path before it is handed to SetModPath.
    /// </summary>
    //
    // The argument-order check comes first because it is the one that cannot be recovered from by
    // looking at the result. If SetModPath takes its arguments in a different order than we send
    // them, every call either fails with ModMissing - harmless - or finds some other mod and
    // renames that one instead. The probe settles it with a call that cannot change anything, and
    // until it has, this refuses.
    public static Verdict SetPath(
        string directory,
        string newPath,
        string currentPath,
        bool argumentOrderConfirmed,
        bool expectChange = true)
    {
        if (!argumentOrderConfirmed)
            return Verdict.Refuse(
                "the order SetModPath takes its arguments in has not been confirmed yet — "
                + "run \"/tdmods probe\"");

        var folder = CheckDirectory(directory);

        if (!folder.Ok) return folder;

        if (string.IsNullOrWhiteSpace(newPath))
            return Verdict.Refuse("the new path is empty, which would file the mod nowhere");

        if (newPath.Contains('\\'))
            return Verdict.Refuse($"the new path \"{newPath}\" holds a backslash; "
                                + "Penumbra's tree only separates on \"/\"");

        if (newPath.StartsWith('/') || newPath.EndsWith('/'))
            return Verdict.Refuse($"the new path \"{newPath}\" starts or ends with a separator, "
                                + "which leaves an unnamed folder");

        if (newPath.Contains("//", StringComparison.Ordinal))
            return Verdict.Refuse($"the new path \"{newPath}\" has an empty folder in the middle");

        var segments = newPath.Split('/');

        if (segments.Length > PathRules.MaxSegments)
            return Verdict.Refuse($"the new path is {segments.Length} folders deep, "
                                + $"and the cap is {PathRules.MaxSegments}");

        if (newPath.Length > PathRules.MaxPathLength)
            return Verdict.Refuse($"the new path is {newPath.Length} characters, "
                                + $"and the cap is {PathRules.MaxPathLength}");

        foreach (var segment in segments)
        {
            // Every segment must already be what Sanitise would make of it. Checking rather than
            // sanitising here is deliberate: if the two disagree, something built this path without
            // going through the path rules, and that is a bug to surface, not to paper over.
            var clean = PathRules.Sanitise(segment);

            if (!string.Equals(segment, clean, StringComparison.Ordinal))
                return Verdict.Refuse(
                    $"the folder \"{segment}\" is not a safe name — it should be \"{clean}\"");
        }

        if (expectChange && string.Equals(newPath, currentPath, StringComparison.Ordinal))
            return Verdict.Refuse("the mod is already there, so there is nothing to send");

        return Verdict.Allow;
    }

    // ------------------------------------------------------------------ enabling

    /// <summary>
    /// Checks a collection and a mod before switching the mod on or off.
    /// </summary>
    //
    // This is the most dangerous unknown in the whole plugin. Penumbra does not document whether
    // TrySetMod's bool means "enabled" or "inherit", and the two are opposites in effect: if it
    // means inherit, passing false to switch a mod off would instead stop it inheriting and leave
    // it on. Across a library of eight hundred that is hundreds of mods switched on at once, in
    // collections the user is actually wearing.
    //
    // So this refuses outright until the probe has settled it. Not a warning, not a default guess.
    public static Verdict SetEnabled(Guid collectionId, string directory, TrySetModMeaning meaning)
    {
        if (meaning == TrySetModMeaning.Unknown)
            return Verdict.Refuse(
                "what Penumbra's TrySetMod flag actually controls has not been established yet — "
                + "run \"/tdmods trysetmod <an unassigned collection>\"");

        if (meaning != TrySetModMeaning.Enabled)
            return Verdict.Refuse(
                "Penumbra's TrySetMod flag turned out to control inheritance rather than whether a "
                + "mod is on, so this plugin cannot switch mods off through it");

        if (collectionId == Guid.Empty)
            return Verdict.Refuse("that is Penumbra's empty collection, which holds no settings");

        return CheckDirectory(directory);
    }

    // ------------------------------------------------------------------ deleting

    /// <summary>
    /// Checks a delete ticket. Refuses anything that has not already been switched off and filed.
    /// </summary>
    //
    // Deleting a mod removes its folder from disk and there is no undo, so this is the one guard
    // whose job is to make the destructive path unreachable by accident. Every condition here is
    // read off a real scan rather than asserted by the caller.
    public static Verdict Delete(
        DeleteTicket? ticket,
        string directory,
        long currentSnapshotUnixMs,
        IReadOnlySet<string> backedUp)
    {
        if (ticket is null)
            return Verdict.Refuse("deleting needs a ticket from a scan, and there is none");

        // Deliberately a separate argument rather than a field on the ticket. The proof that a mod
        // is inside a backup comes from re-opening the written archive and finding it there, so it
        // cannot be something a caller constructing a ticket is able to assert about itself.
        if (!backedUp.Contains(directory))
            return Verdict.Refuse(
                "this mod is not in a backup that has been written and read back, and deleting it "
                + "would be the one thing here with no way back");

        if (!string.Equals(ticket.Directory, directory, StringComparison.Ordinal))
            return Verdict.Refuse($"the ticket is for \"{ticket.Directory}\" "
                                + $"but the mod being deleted is \"{directory}\"");

        var folder = CheckDirectory(directory);

        if (!folder.Ok) return folder;

        // A ticket from an earlier scan describes a library that may have changed since. Mods are
        // not deleted on the strength of a verdict nobody has rechecked.
        if (ticket.SnapshotUnixMs <= 0 || ticket.SnapshotUnixMs != currentSnapshotUnixMs)
            return Verdict.Refuse("that verdict is from an older scan; scan again before deleting");

        if (ticket.Usage != UnusedTier.DisabledEverywhere)
            return Verdict.Refuse(ticket.Usage == UnusedTier.OnlyInUnassigned
                ? "this mod is still switched on in a collection, even if nothing is assigned to it"
                : "this mod is still in service");

        if (string.IsNullOrWhiteSpace(ticket.UnusedPrefix))
            return Verdict.Refuse("there is no unused folder configured to check against");

        if (!UnderPrefix(ticket.CurrentPath, ticket.UnusedPrefix))
            return Verdict.Refuse($"this mod is not filed under \"{ticket.UnusedPrefix}/\" yet — "
                                + "switch it off and file it away first, then come back");

        return Verdict.Allow;
    }

    /// <summary>True when a path sits inside the given top-level folder.</summary>
    //
    // Compared segment by segment rather than with StartsWith, so a folder called "_Unusedish"
    // cannot pass for "_Unused".
    public static bool UnderPrefix(string path, string prefix)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(prefix)) return false;

        var cut = path.IndexOf('/');

        if (cut < 0) return false;

        return string.Equals(path[..cut], prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when a mod at this path sits in the given folder, or anywhere below it.
    /// </summary>
    //
    // Compared segment by segment, like UnderPrefix and for the same reason: "Heliosphere stuff" is
    // not inside "Heliosphere", and a user who named a folder that is entitled to have it sorted.
    // Unlike UnderPrefix the folder may itself be several segments deep, which is what lets a sort
    // be pointed at "outfits/Lirael" rather than only at a top-level folder.
    //
    // The mod's own leaf is not part of its folder: a mod at "outfits/Thing" is in "outfits".
    public static bool InFolder(string path, string folder)
    {
        if (string.IsNullOrEmpty(folder)) return true;
        if (string.IsNullOrEmpty(path)) return false;

        var cut = path.LastIndexOf('/');

        if (cut < 0) return false;

        var holding = path[..cut];

        if (string.Equals(holding, folder, StringComparison.OrdinalIgnoreCase)) return true;

        return holding.Length > folder.Length
               && holding[folder.Length] == '/'
               && holding.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when any of these folders holds the mod at this path.</summary>
    public static bool InAnyFolder(string path, IReadOnlySet<string> folders)
    {
        if (folders.Count == 0) return false;

        foreach (var folder in folders)
            if (folder.Length > 0 && InFolder(path, folder))
                return true;

        return false;
    }

    // ------------------------------------------------------------------ reloading

    /// <summary>Checks a reload. Harmless in itself, but routed here so there is one door.</summary>
    public static Verdict Reload(string directory) => CheckDirectory(directory);

    // ------------------------------------------------------------------ installing

    /// <summary>Checks a .pmp about to be handed back to Penumbra.</summary>
    //
    // Everything here is about the path being the sort of thing this plugin itself just wrote out
    // of one of its own backups. Penumbra will take any archive it is given, so the guard is what
    // stops a restore from ever being pointed somewhere it was not meant to go: a directory, a
    // relative path, or a file with an extension Penumbra's importer would refuse anyway.
    //
    // The file is deliberately not checked for existence here. That is a disk question and this
    // file is pure, so it stays where it can be tested without one; the extractor that produced
    // the path has already failed loudly if it could not write it.
    public static Verdict Install(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath))
            return Verdict.Refuse("no file was named to put back");

        if (!System.IO.Path.IsPathFullyQualified(archivePath))
            return Verdict.Refuse(
                $"\"{archivePath}\" is not a full path, and Penumbra would resolve it against "
                + "whatever folder the game happens to be running from");

        var extension = System.IO.Path.GetExtension(archivePath);

        // The extensions Penumbra's own importer accepts. A .zip of several mods is excluded on
        // purpose even though the importer lists it: Penumbra imports one mod per archive and
        // would refuse a whole backup for want of a meta.json at its root, which would read as
        // this plugin being broken rather than as the wrong file being chosen.
        if (!extension.Equals(".pmp", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".ttmp", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".ttmp2", StringComparison.OrdinalIgnoreCase))
            return Verdict.Refuse(
                $"\"{System.IO.Path.GetFileName(archivePath)}\" is not a single mod archive; "
                + "Penumbra imports one mod per file, from a .pmp, .ttmp or .ttmp2");

        return Verdict.Allow;
    }

    // ------------------------------------------------------------------ shared

    private static Verdict CheckDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return Verdict.Refuse("no mod folder was named");

        if (directory.IndexOfAny(Separators) >= 0)
            return Verdict.Refuse($"\"{directory}\" is a path, not a mod folder name; "
                                + "Penumbra identifies a mod by the single folder it lives in");

        return Verdict.Allow;
    }

    /// <summary>Every refusal a plan would hit, so the preview can show them before Apply.</summary>
    public static List<string> Rehearse(
        IReadOnlyList<MoveRow> rows,
        bool argumentOrderConfirmed)
    {
        var refusals = new List<string>();

        foreach (var row in rows)
        {
            if (!row.IsMove) continue;

            var verdict = SetPath(row.Directory, row.To, row.From, argumentOrderConfirmed);

            if (!verdict.Ok) refusals.Add($"{row.Directory}: {verdict.Refusal}");
        }

        return refusals;
    }
}
