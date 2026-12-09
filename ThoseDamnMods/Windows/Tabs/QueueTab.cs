using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Penumbra;

namespace ThoseDamnMods.Windows.Tabs;

/// <summary>One ranked list of what to clear out first, and why.</summary>
//
// Every signal here existed already, spread across five other tabs: in service or not, a duplicate
// lying about, how old, how big, starred, and whether it could be downloaded again. What did not
// exist was the join, so deciding what to remove meant holding all of it in your head at once.
//
// The list is ordered by confidence against size, which is deliberately not either one alone. A
// gigabyte that might still be wanted and ten megabytes nobody could want should both come below a
// gigabyte nothing has touched in two years.
public sealed class QueueTab
{
    private readonly AnalysisEngine engine;
    private readonly PenumbraIpc penumbra;

    /// <summary>Hands this list to the tab that can act on it, already ticked.</summary>
    //
    // Without this the tab was advice with no way to take it: a list headed "safe to delete" and
    // no delete in it, leaving the reader to find the same mods again by hand somewhere else.
    private readonly Action<IReadOnlyList<string>> putAside;

    private string filter = "";
    private int minimum = Triage.FairlySure;
    private bool hideUnrecoverable = true;

    private TriageQueue? queue;
    private AnalysisSnapshot? builtFor;

    public QueueTab(
        AnalysisEngine engine, PenumbraIpc penumbra, Action<IReadOnlyList<string>> putAside)
    {
        this.engine = engine;
        this.penumbra = penumbra;
        this.putAside = putAside;
    }

    /// <summary>The mods on this list that have cleared the confidence slider, in order.</summary>
    private List<string> Shown()
    {
        var directories = new List<string>();

        if (queue is null) return directories;

        foreach (var entry in queue.Entries)
        {
            if (entry.Confidence < minimum) continue;
            if (hideUnrecoverable && entry.Recoverability == Recoverability.Gone) continue;

            directories.Add(entry.Directory);
        }

        return directories;
    }

    public void Invalidate() => builtFor = null;

    /// <summary>
    /// How many mods have cleared the "probably spare" line, for the tab label.
    ///
    /// Builds the queue if it has not been built for this snapshot yet, so the label is right on
    /// the first frame rather than reading zero until the tab is opened. Scoring the library is
    /// one pass over the records and is cached per snapshot, so asking costs nothing after that.
    /// </summary>
    public int SureCount()
    {
        var snapshot = engine.Current;

        if (snapshot is null) return 0;

        // Draws nothing, and must not. This is called while the tab bar above is being built, to
        // put a count in a tab's label, so anything drawn here lands at whatever cursor position
        // the tab bar happens to be at — on top of the window's own contents.
        Build(snapshot);

        return queue?.CountAtLeast(Triage.FairlySure) ?? 0;
    }

    public void Draw()
    {
        var snapshot = engine.Current;

        if (snapshot is null)
        {
            ImGui.Spacing();
            UiHelpers.TextColoured(UiHelpers.Muted, "Press \"Scan the library\" above.");
            return;
        }

        UiHelpers.Explainer(
            "Mods nothing uses, that you could download again, ranked with the biggest and most "
            + "certain first. Every row says why it is here and how sure that is. Deleting takes "
            + "two deliberate steps and always backs up first.");

        Build(snapshot);

        if (queue is null) return;

        DrawSummary(snapshot, queue);
        DrawControls();
        DrawTable(queue);
    }

    /// <summary>Scores the library once per snapshot rather than once per frame.</summary>
    private void Build(AnalysisSnapshot snapshot)
    {
        if (ReferenceEquals(builtFor, snapshot) && queue is not null) return;

        builtFor = snapshot;

        queue = Triage.Build(
            snapshot,
            Protection.Set(
                Plugin.Config.ProtectedMods, snapshot.Mods, Plugin.Config.ProtectFavourites),
            new HashSet<string>(Plugin.Config.ProtectedFolders, StringComparer.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------ summary

    private static void DrawSummary(AnalysisSnapshot snapshot, TriageQueue queue)
    {
        ImGui.Spacing();

        if (queue.Entries.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Good,
                "Nothing in this library scores as spare. Every mod is either in service, "
                + "protected, or in a folder another plugin owns.");
            return;
        }

        var sure = queue.CountAtLeast(Triage.FairlySure);
        var sureBytes = queue.BytesAtLeast(Triage.FairlySure);

        ImGui.TextUnformatted(
            $"{queue.Entries.Count} mod(s) score as possibly spare, {Format.Bytes(queue.TotalBytes)} "
            + "between them.");

        UiHelpers.TextColoured(sure > 0 ? UiHelpers.Warn : UiHelpers.Muted,
            $"{sure} of those are at least \"probably spare\", holding {Format.Bytes(sureBytes)}.");

        UiHelpers.TextColoured(UiHelpers.Muted,
            $"Left out: {queue.SkippedInService} in service, {queue.SkippedProtected} protected "
            + $"or starred, {queue.SkippedGuardedFolder} in a folder another plugin owns.");

        if (!snapshot.HasImportDates)
            UiHelpers.TextColoured(UiHelpers.Muted,
                "Penumbra's dates are unavailable, so age is adding nothing to these scores — "
                + "see the Problems tab.");
    }

    private void DrawControls()
    {
        ImGui.Spacing();
        ImGui.SetNextItemWidth(200);
        ImGui.InputTextWithHint("###queuefilter", "name or author", ref filter, 128);

        ImGui.SameLine();
        ImGui.SetNextItemWidth(220);
        ImGui.SliderInt("###confidence", ref minimum, 0, 100, "at least %d confidence");

        UiHelpers.HelpMarker(
            "The score is the sum of what the scan found: switched off everywhere is worth 45, a "
            + "byte-identical copy elsewhere 35, over two years old 20, and so on — less for a "
            + "mod with a note on it, and a good deal less for one with no recorded source. "
            + "Nothing reaches 70 on one signal alone, which is on purpose.");

        ImGui.SameLine();
        ImGui.Checkbox("Hide the ones with no source", ref hideUnrecoverable);

        UiHelpers.HelpMarker(
            "A mod with no website and no author recorded cannot be downloaded again. Those are "
            + "hidden by default, because the point of this list is the easy wins.");

        DrawTheWayOut();
    }

    /// <summary>Turns the list into something you can act on, in one press.</summary>
    //
    // This tab is named for deleting and could not delete, which is most of why getting rid of a
    // mod was hard to find: the ranked list said which ones to clear out, and then left the reader
    // to go and find those same mods by hand in another tab. The button hands the list over
    // already ticked, so the reading and the doing are one motion.
    private void DrawTheWayOut()
    {
        var shown = Shown();

        ImGui.Spacing();

        if (shown.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted,
                "Nothing is above the line. Drag the slider down to see the less certain ones.");

            return;
        }

        if (ImGui.Button($"Put these {shown.Count} aside"))
            putAside(shown);

        ImGui.SameLine();

        UiHelpers.TextColoured(UiHelpers.Muted,
            "— ticks them in \"Not in use\", where they are switched off and filed away. "
            + "Nothing is deleted by this, and one button puts it back.");

        UiHelpers.HelpMarker(
            "Getting rid of a mod is two steps, and this is the first. It switches the mod off in "
            + $"every collection and files it under \"{Plugin.Config.UnusedPrefix}/\", leaving it "
            + "on your disk. Only once a mod has been through that does the delete button offer "
            + "it — and deleting backs everything up to a zip first.");
    }

    // ------------------------------------------------------------------ the rows

    private void DrawTable(TriageQueue queue)
    {
        ImGui.Spacing();

        const ImGuiTableFlags flags =
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;

        using var table = ImRaii.Table("###queue", 5, flags, new Vector2(0, -1));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("How sure", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Mod", ImGuiTableColumnFlags.WidthStretch, 2.2f);
        ImGui.TableSetupColumn("Size", ImGuiTableColumnFlags.WidthStretch, 0.6f);
        ImGui.TableSetupColumn("Why it is here", ImGuiTableColumnFlags.WidthStretch, 3.2f);
        ImGui.TableSetupColumn("Getting it back", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableHeadersRow();

        var shown = 0;

        foreach (var entry in queue.Entries)
        {
            if (entry.Confidence < minimum) continue;
            if (hideUnrecoverable && entry.Recoverability == Recoverability.Gone) continue;
            if (!Matches(entry)) continue;

            // The list is ranked, so the interesting rows are at the top and a cap costs nothing
            // but keeps the table responsive on a library this size.
            if (shown++ >= 400)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                UiHelpers.TextColoured(UiHelpers.Muted, "…and more below the cut");
                break;
            }

            DrawRow(entry);
        }

        if (shown == 0)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            UiHelpers.TextColoured(UiHelpers.Muted, "nothing matches those filters.");
        }
    }

    private void DrawRow(TriageEntry entry)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();

        var colour = entry.Confidence switch
        {
            >= 85 => UiHelpers.Warn,
            >= Triage.FairlySure => UiHelpers.Warn,
            >= 45 => UiHelpers.Muted,
            _ => UiHelpers.Muted,
        };

        UiHelpers.TextColoured(colour, Triage.Band(entry.Confidence));

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"score {entry.Confidence} of 100");

        ImGui.TableNextColumn();
        UiHelpers.Cell(entry.Name);

        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            penumbra.OpenModInPenumbra(entry.Directory);

        if (ImGui.IsItemHovered()) DrawTooltip(entry);

        ImGui.TableNextColumn();
        UiHelpers.SizeCell(entry.Bytes);

        ImGui.TableNextColumn();
        UiHelpers.Cell(entry.Headline);

        ImGui.TableNextColumn();

        var recovery = entry.Recoverability switch
        {
            Recoverability.Managed => UiHelpers.Good,
            Recoverability.Linked => UiHelpers.Muted,
            Recoverability.Findable => UiHelpers.Warn,
            _ => UiHelpers.Bad,
        };

        UiHelpers.TextColoured(recovery, ProvenanceReader.Label(entry.Recoverability));
    }

    private static void DrawTooltip(TriageEntry entry)
    {
        using var tooltip = ImRaii.Tooltip();

        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);

        ImGui.TextUnformatted(entry.Name);
        UiHelpers.TextColoured(UiHelpers.Muted, "folder: " + entry.Directory);

        if (entry.Author.Length > 0)
            UiHelpers.TextColoured(UiHelpers.Muted, "by " + entry.Author);

        UiHelpers.TextColoured(UiHelpers.Muted, entry.SortPath.Length > 0
            ? "filed under " + entry.SortPath
            : "not filed anywhere");

        ImGui.Separator();

        // Every reason, with what it contributed. The negatives read as caveats because they are
        // sorted last and shown with their sign.
        foreach (var reason in entry.Reasons)
            UiHelpers.TextColoured(
                reason.Weight >= 0 ? UiHelpers.Warn : UiHelpers.Good,
                $"{(reason.Weight >= 0 ? "+" : "")}{reason.Weight}  {reason.Text}");

        ImGui.Separator();
        UiHelpers.TextColoured(UiHelpers.Muted,
            $"score {entry.Confidence} of 100 — {Triage.Band(entry.Confidence)}");

        UiHelpers.TextColoured(UiHelpers.Muted,
            "nothing here is selected or acted on. Use the Unused tab to switch a mod off and "
            + "file it away, which is reversible.");

        ImGui.PopTextWrapPos();
    }

    private bool Matches(TriageEntry entry)
    {
        if (filter.Length == 0) return true;

        return entry.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || entry.Author.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || entry.Directory.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }
}
