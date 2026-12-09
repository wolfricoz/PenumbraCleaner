using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Penumbra;
using ThoseDamnMods.Services.Reports;

namespace ThoseDamnMods.Windows.Tabs;

/// <summary>The whole library in one sortable, filterable table.</summary>
//
// Useful on its own, before any of the cleanup features exist: Penumbra's own window cannot show
// author, size, type and which collections use a mod side by side, and cannot sort by any of them.
public sealed class OverviewTab
{
    private readonly AnalysisEngine engine;
    private readonly PenumbraIpc penumbra;

    /// <summary>This plugin's own tags, which are not Penumbra's and are labelled as such.</summary>
    private readonly Services.Llm.TagStore tags;

    private string filter = "";
    private int categoryFilter;
    private int usageFilter;
    private int ageFilter;
    private int sourceFilter;

    // The bands actually present in this library, so the menu never offers "This week" to someone
    // who has imported nothing in a year. Rebuilt when the snapshot changes.
    private AnalysisSnapshot? agesOf;
    private AgeBucket[] ageChoices = [];
    private string[] ageLabels = ["Any age"];

    /// <summary>A sort the buttons asked for, applied inside the table where ImGui allows it.</summary>
    //
    // Routed through the table's own sort specification rather than straight into our comparison,
    // so the header arrow agrees with what the rows are doing. Two places deciding the sort order
    // is how a table ends up showing an arrow on one column while sorted by another.
    private int? pendingSort;
    private bool pendingAscending;

    // Re-sorting 854 rows every frame would be wasteful, so the sorted view is cached and rebuilt
    // only when ImGui says the sort specification changed, or the filters do.
    private List<ModRecord> view = [];
    private AnalysisSnapshot? viewOf;
    private string viewFilter = "";
    private int viewCategory = -1;
    private int viewUsage = -1;
    private int viewAge = -1;
    private int viewSource = -1;
    private bool resort = true;

    // Read from ImGui inside the table and kept here. TableGetSortSpecs is only valid between
    // Begin and End, and the filtered view is rebuilt from inside that scope for the same reason.
    private int sortColumn;
    private bool sortAscending = true;

    /// <summary>Which column the Added dates are in, named so the sort buttons agree with it.</summary>
    //
    // A constant rather than a literal because two columns have been inserted to its left since it
    // was written, and the sort buttons, the comparison and the dateless-rows rule all have to
    // agree about which column it is.
    private const int AddedColumn = 8;

    /// <summary>How hard a mod would be to replace, as a filter.</summary>
    //
    // "Gone for good" is the one worth having. It is the only filter in the plugin that answers a
    // question about consequences rather than about state: these are the mods where nothing in the
    // library records where they came from, so deleting one is the end of it.
    private static readonly string[] SourceOptions =
    [
        "Any source",
        "Gone for good",
        "No link, author only",
        "Has a website",
        "Managed by a plugin",
    ];

    private static readonly string[] UsageOptions =
    [
        "Any usage",
        "In service",
        "Not in service",
        "Switched off everywhere",
        "Only where nothing uses it",
        "Has problems",
        "At default path",
    ];

    public OverviewTab(
        AnalysisEngine engine, PenumbraIpc penumbra, Services.Llm.TagStore tags)
    {
        this.engine = engine;
        this.penumbra = penumbra;
        this.tags = tags;
    }

    public void Draw()
    {
        var snapshot = engine.Current;

        if (snapshot is null)
        {
            ImGui.Spacing();
            UiHelpers.TextColoured(UiHelpers.Muted,
                "Press \"Scan the library\" above. Nothing is changed by a scan; it only reads.");
            return;
        }

        UiHelpers.Explainer(
            "Every mod you have, in one table. Sort by any column, filter by type or state, and "
            + "right-click a row to open it in Penumbra. Nothing here changes anything.");

        DrawControls(snapshot);
        DrawTable(snapshot);
    }

    // ------------------------------------------------------------------ controls

    private void DrawControls(AnalysisSnapshot snapshot)
    {
        ImGui.SetNextItemWidth(220);

        if (ImGui.InputTextWithHint("###filter", "name, author or folder", ref filter, 128))
            resort = true;

        ImGui.SameLine();
        ImGui.SetNextItemWidth(150);

        var categories = CategoryNames();

        if (ImGui.Combo("###category", ref categoryFilter, categories, categories.Length))
            resort = true;

        ImGui.SameLine();
        ImGui.SetNextItemWidth(190);

        if (ImGui.Combo("###usage", ref usageFilter, UsageOptions, UsageOptions.Length))
            resort = true;

        ImGui.SameLine();
        ImGui.SetNextItemWidth(170);

        if (ImGui.Combo("###source", ref sourceFilter, SourceOptions, SourceOptions.Length))
            resort = true;

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Where each mod came from, read from meta.json's website field. "
                           + "\"Gone for good\" is the set with no website and no author: nothing "
                           + "in your library records where to get those again.");

        ImGui.SameLine();

        DrawAgeControls(snapshot);

        ImGui.SameLine();

        if (ImGui.Button("Export"))
            Export(snapshot);

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Writes a markdown summary and a CSV of every mod into the plugin's "
                           + "config folder, and prints the path in chat.");

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted, $"{view.Count} of {snapshot.Mods.Count} shown");
    }

    /// <summary>
    /// Filter by when a mod arrived, and sort by it in either direction.
    /// </summary>
    //
    // Both are here because they answer different questions. The bands answer "what did I import
    // and forget about two years ago", which is the question that finds mods worth cleaning up.
    // Newest and oldest answer "what did I just add", which is the one asked after an import.
    //
    // Greyed out together when Penumbra's database gave us nothing, rather than silently sorting
    // eight hundred rows that all read "-".
    private void DrawAgeControls(AnalysisSnapshot snapshot)
    {
        if (!ReferenceEquals(agesOf, snapshot)) BuildAgeOptions(snapshot);

        var usable = snapshot.HasImportDates;

        using (ImRaii.Disabled(!usable))
        {
            ImGui.SetNextItemWidth(170);

            if (ImGui.Combo("###age", ref ageFilter, ageLabels, ageLabels.Length))
                resort = true;

            ImGui.SameLine();

            if (ImGui.Button("Newest")) Order(false);

            ImGui.SameLine();

            if (ImGui.Button("Oldest")) Order(true);
        }

        if (!usable && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Penumbra's database did not give us import dates, so there is "
                           + "nothing to filter or sort by. The Problems tab says why.");

        UiHelpers.HelpMarker(
            "Narrows the table to mods that arrived in one period, and sorts by when they arrived. "
            + "Every other column sorts too — click its header.");

        void Order(bool ascending)
        {
            pendingSort = AddedColumn;
            pendingAscending = ascending;
        }
    }

    /// <summary>The bands this library actually has mods in, with how many are in each.</summary>
    private void BuildAgeOptions(AnalysisSnapshot snapshot)
    {
        var tally = AgeBuckets.Tally(snapshot.Mods);

        ageChoices = new AgeBucket[tally.Count];

        var labels = new string[tally.Count + 1];
        labels[0] = "Any age";

        for (var i = 0; i < tally.Count; i++)
        {
            ageChoices[i] = tally[i].Key;
            labels[i + 1] = $"{AgeBuckets.Label(tally[i].Key)}  \u00b7  {tally[i].Value}";
        }

        ageLabels = labels;
        agesOf = snapshot;

        // A band that has gone away between scans would otherwise leave the menu pointing at a
        // different band than the one it is showing the name of.
        if (ageFilter > tally.Count) ageFilter = 0;

        resort = true;
    }

    private static string[] CategoryNames()
    {
        var names = new List<string> { "Any type" };

        foreach (var value in Enum.GetValues<ModCategory>())
            names.Add(Categoriser.Label(value));

        return names.ToArray();
    }

    // ------------------------------------------------------------------ the table

    private void DrawTable(AnalysisSnapshot snapshot)
    {
        const ImGuiTableFlags flags =
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Sortable
            | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;

        using var table = ImRaii.Table("###mods", 10, flags, new Vector2(0, -1));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);

        // The star is first and fixed-width so that sorting on it groups every favourite at one
        // end of the table, which is the whole reason it is a column rather than a glyph tucked
        // in beside the name.
        ImGui.TableSetupColumn("###fav", ImGuiTableColumnFlags.WidthFixed, 22f);
        ImGui.TableSetupColumn("Mod", ImGuiTableColumnFlags.WidthStretch, 2.4f);
        ImGui.TableSetupColumn("Author", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("Ver", ImGuiTableColumnFlags.WidthStretch, 0.5f);
        ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.WidthStretch, 1.1f);
        ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthStretch, 1.1f);
        ImGui.TableSetupColumn("Size", ImGuiTableColumnFlags.WidthStretch, 0.6f);
        ImGui.TableSetupColumn("Used", ImGuiTableColumnFlags.WidthStretch, 0.5f);
        ImGui.TableSetupColumn("Added", ImGuiTableColumnFlags.WidthStretch, 0.7f);
        ImGui.TableSetupColumn("Folder in Penumbra", ImGuiTableColumnFlags.WidthStretch, 1.8f);
        ImGui.TableHeadersRow();

        ApplyPendingSort();
        ReadSortSpecs();
        Rebuild(snapshot);

        // Only the rows actually on screen are drawn. At 854 rows that is the difference between a
        // smooth window and a stuttering one.
        var clipper = new ImGuiListClipper();
        clipper.Begin(view.Count, ImGui.GetTextLineHeightWithSpacing());

        while (clipper.Step())
            for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                DrawRow(view[i], snapshot);

        clipper.End();
    }

    private void DrawRow(ModRecord mod, AnalysisSnapshot snapshot)
    {
        ImGui.TableNextRow();

        ImGui.TableNextColumn();

        if (mod.Favourite)
        {
            UiHelpers.Icon(FontAwesomeIcon.Star, UiHelpers.Warn);

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Plugin.Config.ProtectFavourites
                    ? "Starred in Penumbra, so clean-up will never offer it."
                    : "Starred in Penumbra. Clean-up is set to ignore stars, in Settings.");
        }

        ImGui.TableNextColumn();

        var incomplete = mod.Disk.Completeness != Completeness.Complete;

        if (incomplete) UiHelpers.TextColoured(UiHelpers.Warn, mod.Name);
        else ImGui.TextUnformatted(mod.Name);

        if (ImGui.IsItemHovered()) DrawRowTooltip(mod, snapshot);

        // Penumbra can focus its own window on a mod, which saves hunting for it in a tree of
        // eight hundred.
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
        {
            penumbra.OpenModInPenumbra(mod.Directory);
        }

        ImGui.TableNextColumn();
        UiHelpers.Cell(mod.Author);

        ImGui.TableNextColumn();
        UiHelpers.Cell(mod.Disk.Meta.Version);

        ImGui.TableNextColumn();
        UiHelpers.Cell(mod.Subcategory.Length > 0
            ? Categoriser.Label(mod.Category) + " / " + mod.Subcategory
            : Categoriser.Label(mod.Category));

        ImGui.TableNextColumn();

        var provenance = mod.Provenance;

        var sourceColour = provenance.Recoverability switch
        {
            Recoverability.Managed => UiHelpers.Good,
            Recoverability.Linked => UiHelpers.Muted,
            Recoverability.Findable => UiHelpers.Warn,
            _ => UiHelpers.Bad,
        };

        UiHelpers.TextColoured(sourceColour, provenance.Source.Length > 0
            ? provenance.Source
            : ProvenanceReader.Label(provenance.Recoverability));

        if (ImGui.IsItemHovered()) ImGui.SetTooltip(provenance.Why);

        ImGui.TableNextColumn();
        UiHelpers.SizeCell(mod.Disk.SizeOnDisk);

        ImGui.TableNextColumn();

        var used = mod.EnabledInCount;

        // Amber rather than green for a mod that is switched on only in a collection nothing is
        // assigned to. The count alone would read as healthy when the game never loads it.
        var colour = mod.Usage switch
        {
            UnusedTier.Used => UiHelpers.Good,
            UnusedTier.OnlyInUnassigned => UiHelpers.Warn,
            _ => UiHelpers.Muted,
        };

        UiHelpers.TextColoured(colour,
            used == 0 ? "none" : $"{used}/{snapshot.Collections.Count}");

        if (ImGui.IsItemHovered() && mod.UsageReason.Length > 0)
            ImGui.SetTooltip(mod.UsageReason);

        ImGui.TableNextColumn();

        if (snapshot.HasImportDates || mod.Added is not null) UiHelpers.Cell(Format.Date(mod.Added));
        else UiHelpers.TextColoured(UiHelpers.Muted, "—");

        ImGui.TableNextColumn();

        if (mod.Ipc.FullDefault) UiHelpers.TextColoured(UiHelpers.Muted, "(not filed)");
        else UiHelpers.Cell(mod.Ipc.SortPath);
    }

    /// <summary>The whole row, expanded. An instance method because it reads our tags.</summary>
    private void DrawRowTooltip(ModRecord mod, AnalysisSnapshot snapshot)
    {
        using var tooltip = ImRaii.Tooltip();

        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 30f);

        ImGui.TextUnformatted(mod.Name);
        UiHelpers.TextColoured(UiHelpers.Muted, "folder: " + mod.Directory);

        if (mod.Disk.Meta.Description.Length > 0)
        {
            ImGui.Separator();
            ImGui.TextUnformatted(Trim(mod.Disk.Meta.Description, 400));
        }

        ImGui.Separator();

        ImGui.TextUnformatted($"{mod.Disk.FileCount} file(s), "
                            + $"{mod.Disk.GamePaths.Count} game path(s), "
                            + $"{mod.Disk.Groups.Count} option group(s)");

        var penumbraTags = mod.Tags;

        if (penumbraTags.Count > 0)
            ImGui.TextUnformatted("tags: " + string.Join(", ", penumbraTags));

        // Kept visibly apart from Penumbra's own. These were worked out by a local model and live
        // in this plugin's file; presenting them as though Penumbra held them would be a lie
        // about where they came from.
        var ours = tags.For(mod.Directory);

        if (ours.Count > 0)
        {
            UiHelpers.TextColoured(UiHelpers.Accent, "our tags: " + string.Join(", ", ours));

            var entry = tags.Entry(mod.Directory);

            if (entry is not null && entry.Model.Length > 0)
                UiHelpers.TextColoured(UiHelpers.Muted,
                    $"    suggested by {entry.Model}"
                    + (entry.WrittenAt is { } at ? $", {at.ToLocalTime():d MMM yyyy}" : ""));
        }

        ImGui.Separator();
        UiHelpers.TextColoured(UiHelpers.Muted, mod.Provenance.Why);

        if (mod.Disk.Meta.Website.Length > 0)
            UiHelpers.TextColoured(UiHelpers.Muted, mod.Disk.Meta.Website);

        if (mod.Favourite || mod.Note.Length > 0)
        {
            ImGui.Separator();

            if (mod.Favourite)
                UiHelpers.TextColoured(UiHelpers.Warn, "starred in Penumbra");

            if (mod.Note.Length > 0)
                ImGui.TextUnformatted("note: " + Trim(mod.Note, 300));
        }

        if (mod.Ipc.Collections.Count > 0)
        {
            ImGui.Separator();

            var shown = 0;

            foreach (var state in mod.Ipc.Collections)
            {
                if (!state.Enabled) continue;

                if (shown++ >= 8)
                {
                    UiHelpers.TextColoured(UiHelpers.Muted, "…and more");
                    break;
                }

                var note = state.Inherited ? " (inherited)" : "";

                UiHelpers.TextColoured(UiHelpers.Good,
                    $"enabled in {state.CollectionName}{note}, priority {state.Priority}");
            }

            if (shown == 0)
                UiHelpers.TextColoured(UiHelpers.Muted,
                    $"not enabled in any of the {snapshot.Collections.Count} collections");
        }

        if (mod.Disk.Completeness != Completeness.Complete)
        {
            ImGui.Separator();
            UiHelpers.TextColoured(UiHelpers.Warn,
                $"{mod.Disk.Problems.Count} problem(s) reading this mod — see the Problems tab");
        }

        UiHelpers.TextColoured(UiHelpers.Muted, "right-click to open it in Penumbra");

        ImGui.PopTextWrapPos();
    }

    private static string Trim(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    // ------------------------------------------------------------------ filter and sort

    private void Rebuild(AnalysisSnapshot snapshot)
    {
        var changed = resort
                      || !ReferenceEquals(viewOf, snapshot)
                      || viewFilter != filter
                      || viewCategory != categoryFilter
                      || viewUsage != usageFilter
                      || viewAge != ageFilter
                      || viewSource != sourceFilter;

        if (!changed) return;

        viewOf = snapshot;
        viewFilter = filter;
        viewCategory = categoryFilter;
        viewUsage = usageFilter;
        viewAge = ageFilter;
        viewSource = sourceFilter;
        resort = false;

        view = new List<ModRecord>(snapshot.Mods.Count);

        foreach (var mod in snapshot.Mods)
            if (Matches(mod)) view.Add(mod);

        Sort();
    }

    private bool Matches(ModRecord mod)
    {
        if (categoryFilter > 0 && (int)mod.Category != categoryFilter - 1) return false;

        if (ageFilter > 0 && ageFilter <= ageChoices.Length
            && mod.Age != ageChoices[ageFilter - 1]) return false;

        // "In service" is the usage verdict rather than a count of enabled collections: a mod
        // enabled only in a collection assigned to nobody is switched on and still not in service.
        switch (usageFilter)
        {
            case 1 when mod.Usage != UnusedTier.Used: return false;
            case 2 when mod.Usage == UnusedTier.Used: return false;
            case 3 when mod.Usage != UnusedTier.DisabledEverywhere: return false;
            case 4 when mod.Usage != UnusedTier.OnlyInUnassigned: return false;
            case 5 when mod.Disk.Completeness == Completeness.Complete: return false;
            case 6 when !mod.Ipc.FullDefault: return false;
        }

        switch (sourceFilter)
        {
            case 1 when mod.Provenance.Recoverability != Recoverability.Gone: return false;
            case 2 when mod.Provenance.Recoverability != Recoverability.Findable: return false;
            case 3 when mod.Provenance.Recoverability != Recoverability.Linked: return false;
            case 4 when mod.Provenance.Recoverability != Recoverability.Managed: return false;
        }

        if (filter.Length == 0) return true;

        // Tags and the note are searched as well as the names. They are the user's own words for
        // what a mod is, so typing one of them and getting nothing back would be the search
        // ignoring the most deliberate thing in the library.
        if (Contains(mod.Name) || Contains(mod.Author) || Contains(mod.Directory)
            || Contains(mod.Note) || Contains(mod.Provenance.Source))
            return true;

        foreach (var tag in mod.Tags)
            if (Contains(tag)) return true;

        foreach (var tag in tags.For(mod.Directory))
            if (Contains(tag)) return true;

        return false;

        bool Contains(string value) =>
            value.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Hands a sort the buttons asked for to the table. Only valid inside it, and before the read.
    /// </summary>
    //
    // Before ReadSortSpecs on purpose: this marks the specification dirty, so the read below picks
    // it up through exactly the same path as a click on the header, and the arrow lands on the
    // Added column. Nothing here sorts anything itself.
    private void ApplyPendingSort()
    {
        if (pendingSort is null) return;

        // ImGuiP rather than ImGui: setting a sort direction from code is part of imgui's internal
        // surface. Worth it for one reason - it is the same path a header click takes, so there is
        // one sort state instead of two, and the arrow cannot end up on a different column than
        // the rows are ordered by. If a future Dalamud drops it the build fails, which is the
        // failure worth having rather than a method missing at draw time.
        ImGuiP.TableSetColumnSortDirection(
            pendingSort.Value,
            pendingAscending ? ImGuiSortDirection.Ascending : ImGuiSortDirection.Descending,
            false);

        pendingSort = null;
    }

    /// <summary>
    /// Picks up a click on a column header. Only valid inside the table.
    /// </summary>
    private void ReadSortSpecs()
    {
        var specs = ImGui.TableGetSortSpecs();

        if (!specs.SpecsDirty) return;

        if (specs.SpecsCount > 0)
        {
            sortColumn = specs.Specs[0].ColumnIndex;
            sortAscending = specs.Specs[0].SortDirection != ImGuiSortDirection.Descending;
        }
        else
        {
            sortColumn = 0;
            sortAscending = true;
        }

        resort = true;
        specs.SpecsDirty = false;
    }

    /// <summary>Sorts by whichever column was last clicked.</summary>
    private void Sort()
    {
        var column = sortColumn;
        var ascending = sortAscending;

        Comparison<ModRecord> comparison = column switch
        {
            // Descending on the star puts favourites at the top, which is what clicking a column
            // of stars is asking for, so the bool is compared the other way round.
            0 => (a, b) => b.Favourite.CompareTo(a.Favourite),
            2 => (a, b) => Text(a.Author, b.Author),
            3 => (a, b) => Text(a.Disk.Meta.Version, b.Disk.Meta.Version),
            4 => (a, b) => Text(Categoriser.Label(a.Category) + a.Subcategory,
                                Categoriser.Label(b.Category) + b.Subcategory),

            // By how replaceable the mod is first, then by source name, so the column groups into
            // "gone for good", "findable", "linked" and "managed" blocks rather than alphabetically
            // across all four.
            5 => (a, b) =>
            {
                var order = b.Provenance.Recoverability.CompareTo(a.Provenance.Recoverability);

                return order != 0 ? order : Text(a.Provenance.Source, b.Provenance.Source);
            },
            6 => (a, b) => a.Disk.SizeOnDisk.CompareTo(b.Disk.SizeOnDisk),
            7 => (a, b) => a.EnabledInCount.CompareTo(b.EnabledInCount),
            AddedColumn => (a, b) => Nullable.Compare(a.Added, b.Added),
            9 => (a, b) => Text(a.Ipc.SortPath, b.Ipc.SortPath),
            _ => (a, b) => Text(a.Name, b.Name),
        };

        view.Sort((a, b) =>
        {
            // A mod with no date belongs at the bottom whichever way the column is pointing, so
            // this is decided before the direction is applied. Treating "no date" as 1970 would
            // bury the genuinely oldest mods under every dash in the library.
            if (column == AddedColumn)
            {
                if (a.Added is null && b.Added is null) return Text(a.Directory, b.Directory);
                if (a.Added is null) return 1;
                if (b.Added is null) return -1;
            }

            var result = comparison(a, b);

            // A stable tie-break on the folder name, which is unique, so equal rows do not shuffle
            // about between frames.
            if (result == 0) return Text(a.Directory, b.Directory);

            return ascending ? result : -result;
        });

        static int Text(string a, string b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ export

    private static void Export(AnalysisSnapshot snapshot)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var dir = Storage.EnsureDir("reports");

        var markdown = System.IO.Path.Combine(dir, $"mods-{stamp}.md");
        var csv = System.IO.Path.Combine(dir, $"mods-{stamp}.csv");

        var wroteMarkdown = Storage.WriteAtomic(markdown, ReportWriter.Markdown(snapshot));
        var wroteCsv = Storage.WriteAtomic(csv, ReportWriter.Csv(snapshot));

        if (wroteMarkdown && wroteCsv) Svc.Chat.Print($"[TDMD] Exported to {dir}");
        else Svc.Chat.PrintError("[TDMD] Could not write the report. The log has the details.");
    }
}
