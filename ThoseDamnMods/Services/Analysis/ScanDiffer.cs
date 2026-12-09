using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Analysis;

/// <summary>Compares two scan ledgers and says what happened in between.</summary>
//
// Worth having because of how this library actually changes. Mods arrive in batches, Heliosphere
// updates things in the background without saying which, and a month later there is no way to tell
// what is new from what has been sat there since spring. Penumbra keeps an import date but nothing
// records that a mod went from 1.4 to 1.5, or quietly stopped being enabled anywhere.
//
// Pure: two ledgers in, a list of rows out. No disk, no Penumbra, no clock.
public static class ScanDiffer
{
    /// <summary>What changed between an earlier ledger and a later one.</summary>
    public static ScanDiff Compare(ScanLedger? before, ScanLedger? after)
    {
        if (after is null) return ScanDiff.Refuse("there is no current scan to compare against");
        if (before is null) return ScanDiff.Refuse("no earlier scan has been recorded yet");

        if (before.Version != ScanLedger.CurrentVersion)
            return ScanDiff.Refuse(
                "that scan was recorded by an older version of this plugin and cannot be compared");

        // Different mod roots mean two different libraries. Diffing them would report every mod in
        // one as removed and every mod in the other as added, which is a very long way of saying
        // nothing at all.
        if (before.ModRoot.Length > 0 && after.ModRoot.Length > 0
            && !string.Equals(before.ModRoot, after.ModRoot, StringComparison.OrdinalIgnoreCase))
            return ScanDiff.Refuse(
                $"that scan was taken of a different mod folder ({before.ModRoot}), so the two "
                + "cannot be compared");

        var old = Index(before);
        var now = Index(after);
        var rows = new List<ChangeRow>();

        foreach (var (directory, was) in old)
        {
            if (now.ContainsKey(directory)) continue;

            rows.Add(new ChangeRow(LibraryChange.Removed, directory, was.Name,
                $"was {Describe(was)}", -was.Bytes));
        }

        foreach (var (directory, isNow) in now)
        {
            if (!old.TryGetValue(directory, out var was))
            {
                rows.Add(new ChangeRow(LibraryChange.Added, directory, isNow.Name,
                    Describe(isNow), isNow.Bytes));
                continue;
            }

            CompareOne(was, isNow, rows);
        }

        rows.Sort(Order);

        return new ScanDiff
        {
            From = before.TakenAt,
            To = after.TakenAt,
            Rows = rows,
            FromCount = before.Mods.Count,
            ToCount = after.Mods.Count,
            BytesDelta = after.TotalBytes - before.TotalBytes,
        };
    }

    /// <summary>Every way one mod can have moved between two scans.</summary>
    private static void CompareOne(ScanRecord was, ScanRecord isNow, List<ChangeRow> rows)
    {
        if (!string.Equals(was.Name, isNow.Name, StringComparison.Ordinal))
            rows.Add(new ChangeRow(LibraryChange.Renamed, isNow.Directory, isNow.Name,
                $"was \"{was.Name}\"", 0));

        if (!string.Equals(was.Version, isNow.Version, StringComparison.Ordinal))
        {
            var from = was.Version.Length > 0 ? was.Version : "no version";
            var to = isNow.Version.Length > 0 ? isNow.Version : "no version";

            rows.Add(new ChangeRow(LibraryChange.VersionChanged, isNow.Directory, isNow.Name,
                $"{from} → {to}", isNow.Bytes - was.Bytes));
        }

        if (!string.Equals(was.SortPath, isNow.SortPath, StringComparison.Ordinal))
        {
            var from = was.SortPath.Length > 0 ? was.SortPath : "(not filed)";
            var to = isNow.SortPath.Length > 0 ? isNow.SortPath : "(not filed)";

            rows.Add(new ChangeRow(LibraryChange.Refiled, isNow.Directory, isNow.Name,
                $"{from} → {to}", 0));
        }

        var gained = Missing(isNow.EnabledIn, was.EnabledIn);
        var lost = Missing(was.EnabledIn, isNow.EnabledIn);

        if (gained.Count > 0)
            rows.Add(new ChangeRow(LibraryChange.SwitchedOn, isNow.Directory, isNow.Name,
                "switched on in " + string.Join(", ", gained), 0));

        if (lost.Count > 0)
            rows.Add(new ChangeRow(LibraryChange.SwitchedOff, isNow.Directory, isNow.Name,
                "switched off in " + string.Join(", ", lost), 0));

        if (was.Favourite != isNow.Favourite)
            rows.Add(new ChangeRow(
                isNow.Favourite ? LibraryChange.Starred : LibraryChange.Unstarred,
                isNow.Directory, isNow.Name,
                isNow.Favourite ? "starred in Penumbra" : "star removed in Penumbra", 0));

        // Only reported on its own when nothing else explains it. A version bump that also changed
        // the size is one event, and listing it twice would make a routine update look like two.
        if (was.Bytes == isNow.Bytes) return;
        if (!string.Equals(was.Version, isNow.Version, StringComparison.Ordinal)) return;

        var delta = isNow.Bytes - was.Bytes;

        // A few bytes either way is Penumbra rewriting its own JSON, not the mod changing. The
        // threshold keeps a diff of eight hundred mods from being mostly noise.
        if (Math.Abs(delta) < 64 * 1024) return;

        rows.Add(new ChangeRow(LibraryChange.Resized, isNow.Directory, isNow.Name,
            $"{Format.Bytes(was.Bytes)} → {Format.Bytes(isNow.Bytes)} with no version change",
            delta));
    }

    /// <summary>Names in the first list that are not in the second, case ignored.</summary>
    private static List<string> Missing(
        IReadOnlyList<string> from, IReadOnlyList<string> compareWith)
    {
        var missing = new List<string>();
        var have = new HashSet<string>(compareWith, StringComparer.OrdinalIgnoreCase);

        foreach (var name in from)
            if (!have.Contains(name)) missing.Add(name);

        missing.Sort(StringComparer.OrdinalIgnoreCase);

        return missing;
    }

    private static Dictionary<string, ScanRecord> Index(ScanLedger ledger)
    {
        var index = new Dictionary<string, ScanRecord>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in ledger.Mods)
        {
            if (mod.Directory.Length == 0) continue;

            index[mod.Directory] = mod;
        }

        return index;
    }

    private static string Describe(ScanRecord mod)
    {
        var author = mod.Author.Length > 0 ? mod.Author : "no author";
        var version = mod.Version.Length > 0 ? $" {mod.Version}" : "";

        return $"{author}{version}, {Format.Bytes(mod.Bytes)}";
    }

    /// <summary>Kind first, then the biggest change, then by name so the order never shuffles.</summary>
    private static int Order(ChangeRow a, ChangeRow b)
    {
        var kind = a.Kind.CompareTo(b.Kind);

        if (kind != 0) return kind;

        var bytes = Math.Abs(b.Bytes).CompareTo(Math.Abs(a.Bytes));

        if (bytes != 0) return bytes;

        var name = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

        return name != 0 ? name : string.Compare(a.Directory, b.Directory, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A label for one kind of change, for the UI and the reports.</summary>
    public static string Label(LibraryChange kind) => kind switch
    {
        LibraryChange.Removed => "gone",
        LibraryChange.Added => "new",
        LibraryChange.Renamed => "renamed",
        LibraryChange.VersionChanged => "updated",
        LibraryChange.SwitchedOff => "switched off",
        LibraryChange.SwitchedOn => "switched on",
        LibraryChange.Refiled => "re-filed",
        LibraryChange.Resized => "changed size",
        LibraryChange.Starred => "starred",
        LibraryChange.Unstarred => "unstarred",
        _ => "?",
    };
}
