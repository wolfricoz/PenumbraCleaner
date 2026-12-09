using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;

namespace ThoseDamnMods.Services.Reports;

/// <summary>Turns a snapshot into markdown to read or CSV to open in a spreadsheet.</summary>
//
// Pure: snapshot in, string out, so the exact output is tested rather than eyeballed.
public static class ReportWriter
{
    /// <summary>A summary to read, with the counts and the lists that need acting on.</summary>
    public static string Markdown(AnalysisSnapshot snapshot)
    {
        var sb = new StringBuilder();

        sb.AppendLine("# Penumbra library report");
        sb.AppendLine();
        sb.AppendLine($"Taken {snapshot.TakenAt.ToLocalTime():yyyy-MM-dd HH:mm}  ");
        sb.AppendLine($"Mod directory: `{snapshot.ModRoot}`");
        sb.AppendLine();

        sb.AppendLine("## In short");
        sb.AppendLine();
        sb.AppendLine($"- **{snapshot.Mods.Count}** mods, **{Format.Bytes(snapshot.TotalSizeOnDisk)}** on disk");
        sb.AppendLine($"- **{snapshot.Collections.Count}** collections");

        var usage = snapshot.Usage;

        sb.AppendLine($"- **{usage.DisabledEverywhere}** mod(s) are switched off in every collection"
                    + $" ({Format.Bytes(usage.DisabledBytes)})");

        if (usage.OnlyInUnassigned > 0)
            sb.AppendLine($"- **{usage.OnlyInUnassigned}** more are switched on only in a collection "
                        + $"nothing is assigned to ({Format.Bytes(usage.UnassignedBytes)})");

        if (!snapshot.CollectionFiles.Read)
            sb.AppendLine($"- Collection assignments unavailable, so nothing could be placed in "
                        + $"that second tier: {snapshot.CollectionFiles.Note}");

        if (snapshot.JunkFolders.Count > 0)
            sb.AppendLine($"- **{snapshot.JunkFolders.Count}** folder(s) in the mod directory "
                        + "are not mods, and Penumbra ignores them");

        if (snapshot.ModsWithProblems > 0)
            sb.AppendLine($"- **{snapshot.ModsWithProblems}** mod(s) could not be read completely");

        if (!snapshot.HasImportDates)
            sb.AppendLine($"- Import dates unavailable: {snapshot.ImportDateNote}");

        var duplicates = snapshot.Duplicates;

        if (duplicates.GroupCount > 0)
            sb.AppendLine($"- **{duplicates.GroupCount}** group(s) of copies, holding "
                        + $"**{Format.Bytes(duplicates.ReclaimableBytes)}** between the ones not kept");

        sb.AppendLine();

        AppendCategories(sb, snapshot);
        AppendAuthors(sb, snapshot);
        AppendAges(sb, snapshot);
        AppendCollections(sb, snapshot);
        AppendUnused(sb, snapshot, UnusedTier.DisabledEverywhere,
            "Switched off everywhere",
            "Penumbra reports these as not enabled in a single collection. Largest first. "
            + "Nothing here has been changed.");
        AppendUnused(sb, snapshot, UnusedTier.OnlyInUnassigned,
            "On, but only where nothing uses it",
            "Enabled, but only in collections that nothing is assigned to and that no assigned "
            + "collection inherits from, so the game never loads them. An unassigned collection "
            + "may simply be one you are between characters on, so read the reasons.");
        AppendDuplicates(sb, snapshot);
        AppendJunk(sb, snapshot);
        AppendProblems(sb, snapshot);

        return sb.ToString();
    }

    /// <summary>
    /// The three detectors' findings, each said with the confidence it has earned.
    /// </summary>
    //
    // The keeper is marked and the reasoning is printed, because this file is what somebody reads
    // away from the plugin - possibly before deleting something - and a list of folder names with
    // no indication of which was compared how would be worse than no report at all.
    private static void AppendDuplicates(StringBuilder sb, AnalysisSnapshot snapshot)
    {
        var report = snapshot.Duplicates;

        if (report.GroupCount == 0)
        {
            sb.AppendLine("## Copies");
            sb.AppendLine();
            sb.AppendLine("Nothing here looks like a copy of anything else.");
            sb.AppendLine();

            return;
        }

        sb.AppendLine("## Copies");
        sb.AppendLine();

        sb.AppendLine(report.FilesHashed == 0
            ? "Found without reading a single file: nothing shared both a file set and a size "
            + "vector, so no comparison needed the bytes."
            : $"Reading {report.FilesHashed} file(s), {Format.Bytes(report.BytesHashed)}"
            + (report.FromCache > 0
                ? $", with {report.FromCache} mod(s) answered from the cache."
                : "."));

        if (report.Incomplete > 0)
            sb.AppendLine($"{report.Incomplete} mod(s) were left out of every comparison because "
                        + "some of their files would not read.");

        sb.AppendLine();

        AppendGroups(sb, "The same files, byte for byte", report.Identical,
            "Compared across every option of every group, with file swaps and metadata edits "
            + "folded in. This is a statement about content.");

        AppendGroups(sb, "Older versions", report.Superseded,
            "Matched on name and author. Only the version labels were compared, so the files may "
            + "differ in ways no version number mentions.");

        AppendGroups(sb, "Already covered", report.Redundant,
            "Switched off everywhere, and every game path they change is also changed by a mod "
            + "that is switched on and changes more besides. A path subset is not proof that the "
            + "bytes match.");
    }

    private static void AppendGroups(
        StringBuilder sb, string heading, List<DuplicateGroup> groups, string caveat)
    {
        if (groups.Count == 0) return;

        sb.AppendLine($"### {heading} ({groups.Count})");
        sb.AppendLine();
        sb.AppendLine(caveat);
        sb.AppendLine();

        foreach (var group in groups)
        {
            sb.AppendLine($"**{Format.MarkdownCell(group.Key)}** — "
                        + $"{Format.Bytes(group.ReclaimableBytes)} in the ones not kept"
                        + (group.Confidence == ContentConfidence.DifferentContent
                            ? "  ·  the shared files are different sizes, so the content differs"
                            : ""));

            sb.AppendLine();

            foreach (var member in group.Members)
                sb.AppendLine($"- {(member.Keeper ? "**keep**" : "copy")} "
                            + $"`{Format.MarkdownCell(member.Directory)}` — "
                            + $"{Format.Bytes(member.SizeOnDisk)}, "
                            + (member.EnabledInCount > 0
                                ? $"switched on in {member.EnabledInCount} collection(s)"
                                : "switched on nowhere")
                            + $" — {Format.MarkdownCell(member.Note)}");

            sb.AppendLine();
        }
    }

    private static void AppendCategories(StringBuilder sb, AnalysisSnapshot snapshot)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var mod in snapshot.Mods)
        {
            var label = Categoriser.Label(mod.Category);

            counts[label] = counts.GetValueOrDefault(label) + 1;
            sizes[label] = sizes.GetValueOrDefault(label) + mod.Disk.SizeOnDisk;
        }

        sb.AppendLine("## By type");
        sb.AppendLine();
        sb.AppendLine("| Type | Mods | Size |");
        sb.AppendLine("|---|---:|---:|");

        foreach (var pair in Ranked(counts))
            sb.AppendLine($"| {Format.MarkdownCell(pair.Key)} | {pair.Value} "
                        + $"| {Format.Bytes(sizes.GetValueOrDefault(pair.Key))} |");

        sb.AppendLine();
    }

    private static void AppendAuthors(StringBuilder sb, AnalysisSnapshot snapshot)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in snapshot.Mods)
        {
            var author = string.IsNullOrWhiteSpace(mod.Author) ? "(no author)" : mod.Author;

            counts[author] = counts.GetValueOrDefault(author) + 1;
        }

        sb.AppendLine($"## By author ({counts.Count} in all)");
        sb.AppendLine();
        sb.AppendLine("The twenty with the most mods.");
        sb.AppendLine();
        sb.AppendLine("| Author | Mods |");
        sb.AppendLine("|---|---:|");

        var shown = 0;

        foreach (var pair in Ranked(counts))
        {
            if (shown++ >= 20) break;

            sb.AppendLine($"| {Format.MarkdownCell(pair.Key)} | {pair.Value} |");
        }

        sb.AppendLine();
    }

    /// <summary>How the library spreads over time, which says whether the dates are worth trusting.</summary>
    private static void AppendAges(StringBuilder sb, AnalysisSnapshot snapshot)
    {
        if (!snapshot.HasImportDates)
        {
            sb.AppendLine("## By age");
            sb.AppendLine();
            sb.AppendLine($"Not available: {snapshot.ImportDateNote}.");
            sb.AppendLine();
            return;
        }

        sb.AppendLine("## By age");
        sb.AppendLine();
        sb.AppendLine("From Penumbra's own import dates, falling back to when a mod's files last "
                    + "changed where it has none.");
        sb.AppendLine();
        sb.AppendLine("| Age | Mods |");
        sb.AppendLine("|---|---:|");

        foreach (var pair in AgeBuckets.Tally(snapshot.Mods))
            sb.AppendLine($"| {AgeBuckets.Label(pair.Key)} | {pair.Value} |");

        sb.AppendLine();
    }

    /// <summary>Which collections the game loads, which it ignores, and what each holds.</summary>
    private static void AppendCollections(StringBuilder sb, AnalysisSnapshot snapshot)
    {
        if (!snapshot.CollectionFiles.Read) return;

        sb.AppendLine($"## Collections ({snapshot.CollectionFiles.Collections.Count})");
        sb.AppendLine();
        sb.AppendLine("A collection nothing is assigned to does nothing, however many mods it has "
                    + "switched on. That is what the second unused tier below is built from.");
        sb.AppendLine();
        sb.AppendLine("| Collection | In use | Mods on |");
        sb.AppendLine("|---|---|---:|");

        foreach (var pair in snapshot.CollectionFiles.Collections)
        {
            var use = snapshot.CollectionReach.GetValueOrDefault(pair.Key, CollectionUse.Unassigned);

            var state = use switch
            {
                CollectionUse.Assigned => "assigned",
                CollectionUse.InheritedByAssigned => "inherited by an assigned one",
                CollectionUse.SelectedInPenumbra => "open in Penumbra, assigned to nobody",
                _ => "nothing uses it",
            };

            var name = snapshot.Collections.GetValueOrDefault(pair.Key, "");

            if (name.Length == 0) name = pair.Value.Name;

            sb.AppendLine($"| {Format.MarkdownCell(name)} | {state} "
                        + $"| {pair.Value.EnabledMods.Count} |");
        }

        sb.AppendLine();
    }

    private static void AppendUnused(
        StringBuilder sb,
        AnalysisSnapshot snapshot,
        UnusedTier tier,
        string heading,
        string explanation)
    {
        var unused = new List<ModRecord>();

        foreach (var mod in snapshot.Mods)
            if (mod.Usage == tier) unused.Add(mod);

        if (unused.Count == 0) return;

        unused.Sort((a, b) => b.Disk.SizeOnDisk.CompareTo(a.Disk.SizeOnDisk));

        long reclaimable = 0;

        foreach (var mod in unused) reclaimable += mod.Disk.SizeOnDisk;

        sb.AppendLine($"## {heading} ({unused.Count} mods, {Format.Bytes(reclaimable)})");
        sb.AppendLine();
        sb.AppendLine(explanation);
        sb.AppendLine();
        sb.AppendLine("| Mod | Author | Type | Added | Size | Why | Folder |");
        sb.AppendLine("|---|---|---|---|---:|---|---|");

        foreach (var mod in unused)
            sb.AppendLine($"| {Format.MarkdownCell(mod.Name)} "
                        + $"| {Format.MarkdownCell(mod.Author)} "
                        + $"| {Format.MarkdownCell(Describe(mod))} "
                        + $"| {Format.Date(mod.Added)} "
                        + $"| {Format.Bytes(mod.Disk.SizeOnDisk)} "
                        + $"| {Format.MarkdownCell(mod.UsageReason)} "
                        + $"| `{Format.MarkdownCell(mod.Directory)}` |");

        sb.AppendLine();
    }

    private static void AppendJunk(StringBuilder sb, AnalysisSnapshot snapshot)
    {
        if (snapshot.JunkFolders.Count == 0) return;

        sb.AppendLine($"## Not mods ({snapshot.JunkFolders.Count})");
        sb.AppendLine();
        sb.AppendLine("Folders in the mod directory with no `meta.json`. Penumbra ignores them "
                    + "entirely, so they are taking up space without doing anything.");
        sb.AppendLine();

        foreach (var folder in snapshot.JunkFolders)
            sb.AppendLine($"- `{Format.MarkdownCell(folder)}`");

        sb.AppendLine();
    }

    private static void AppendProblems(StringBuilder sb, AnalysisSnapshot snapshot)
    {
        if (snapshot.Problems.Count == 0) return;

        sb.AppendLine($"## Problems ({snapshot.Problems.Count})");
        sb.AppendLine();
        sb.AppendLine("| Mod | File | Problem |");
        sb.AppendLine("|---|---|---|");

        var shown = 0;

        foreach (var problem in snapshot.Problems)
        {
            if (shown++ >= 200)
            {
                sb.AppendLine($"| … | … | and {snapshot.Problems.Count - 200} more |");
                break;
            }

            sb.AppendLine($"| `{Format.MarkdownCell(problem.ModDirectory)}` "
                        + $"| `{Format.MarkdownCell(problem.File)}` "
                        + $"| {Format.MarkdownCell(problem.Message)} |");
        }

        sb.AppendLine();
    }

    /// <summary>One row per mod, with everything, for sorting and filtering elsewhere.</summary>
    public static string Csv(AnalysisSnapshot snapshot)
    {
        var sb = new StringBuilder();

        sb.AppendLine("Folder,Name,Author,Version,Type,Subtype,Added,AddedIsImportDate,Age,"
                    + "Usage,UsageReason,SizeBytes,Files,GamePaths,Groups,EnabledInCollections,"
                    + "TotalCollections,SortPath,AtDefaultPath,DefaultName,Completeness,Website,"
                    + "Tags,CopyOf,CopyKind");

        // Which mod each copy would be kept in favour of, so the spreadsheet can be sorted by it
        // without having to read the markdown alongside.
        var copies = new Dictionary<string, (string Keeper, DuplicateKind Kind)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var group in snapshot.Duplicates.All())
        {
            if (group.Members.Count == 0) continue;

            var keeper = group.Members[0].Directory;

            foreach (var member in group.Members)
                if (!member.Keeper)
                    copies.TryAdd(member.Directory, (keeper, group.Kind));
        }

        foreach (var mod in snapshot.Mods)
        {
            sb.Append(Format.Csv(mod.Directory)).Append(',');
            sb.Append(Format.Csv(mod.Name)).Append(',');
            sb.Append(Format.Csv(mod.Author)).Append(',');
            sb.Append(Format.Csv(mod.Disk.Meta.Version)).Append(',');
            sb.Append(Format.Csv(Categoriser.Label(mod.Category))).Append(',');
            sb.Append(Format.Csv(mod.Subcategory)).Append(',');
            sb.Append(Format.Csv(mod.Added?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""))
              .Append(',');
            sb.Append(mod.AddedIsImportDate ? "yes" : "no").Append(',');
            sb.Append(Format.Csv(AgeBuckets.Label(mod.Age))).Append(',');
            sb.Append(Format.Csv(mod.Usage.ToString())).Append(',');
            sb.Append(Format.Csv(mod.UsageReason)).Append(',');
            sb.Append(mod.Disk.SizeOnDisk.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(mod.Disk.FileCount.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(mod.Disk.GamePaths.Count.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(mod.Disk.Groups.Count.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(mod.EnabledInCount.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(snapshot.Collections.Count.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(Format.Csv(mod.Ipc.SortPath)).Append(',');
            sb.Append(mod.Ipc.FullDefault ? "yes" : "no").Append(',');
            sb.Append(mod.Ipc.NameDefault ? "yes" : "no").Append(',');
            sb.Append(Format.Csv(mod.Disk.Completeness.ToString())).Append(',');
            sb.Append(Format.Csv(mod.Disk.Meta.Website)).Append(',');
            sb.Append(Format.Csv(string.Join("; ", mod.Disk.Meta.ModTags))).Append(',');

            var copy = copies.TryGetValue(mod.Directory, out var of)
                ? (of.Keeper, of.Kind.ToString())
                : ("", "");

            sb.Append(Format.Csv(copy.Item1)).Append(',');
            sb.Append(Format.Csv(copy.Item2));
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string Describe(ModRecord mod) =>
        mod.Subcategory.Length > 0
            ? Categoriser.Label(mod.Category) + " / " + mod.Subcategory
            : Categoriser.Label(mod.Category);

    private static List<KeyValuePair<string, int>> Ranked(Dictionary<string, int> counts)
    {
        var ranked = new List<KeyValuePair<string, int>>(counts);

        ranked.Sort((a, b) => b.Value != a.Value
            ? b.Value.CompareTo(a.Value)
            : string.CompareOrdinal(a.Key, b.Key));

        return ranked;
    }
}
