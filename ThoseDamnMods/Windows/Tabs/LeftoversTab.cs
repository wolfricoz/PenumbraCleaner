using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Organise;
using ThoseDamnMods.Services.Penumbra;

namespace ThoseDamnMods.Windows.Tabs;

/// <summary>Files sitting inside mod folders that no option refers to.</summary>
//
// The gap this tab exists to show: every other size in the plugin is the total of the files a mod's
// options point at, because that is what the library reader walks. A mod folder can hold the
// author's layered .psd beside the .tex it was flattened into, the original download .zip, and
// textures some option used to use and no longer does - and none of it shows up anywhere else.
//
// Two of the four kinds are offered for clearing out and two never are. Penumbra's own .bak files
// are the only surviving copy of a mod as it was before a format change, and the preview image is
// what the mod looks like in Penumbra's list.
public sealed class LeftoversTab
{
    private readonly AnalysisEngine engine;
    private readonly PenumbraIpc penumbra;
    private readonly FileSweeper sweeper;

    private string filter = "";
    private bool includeSource = true;
    private bool includeUnreferenced;
    private string typedCount = "";

    /// <summary>The mods ticked for clearing out, by folder name.</summary>
    private readonly HashSet<string> chosen = new(StringComparer.OrdinalIgnoreCase);

    public LeftoversTab(AnalysisEngine engine, PenumbraIpc penumbra, FileSweeper sweeper)
    {
        this.engine = engine;
        this.penumbra = penumbra;
        this.sweeper = sweeper;
    }

    public void Invalidate()
    {
        chosen.Clear();
        typedCount = "";
    }

    public void Draw()
    {
        var snapshot = engine.Current;

        if (snapshot is null)
        {
            ImGui.Spacing();
            UiHelpers.TextColoured(UiHelpers.Muted,
                "Press \"Scan the library\" above.");
            return;
        }

        UiHelpers.Explainer(
            "Files sitting in mod folders that no option ever loads: source art, spare textures, "
            + "leftovers. Removing them cannot change how any mod looks, because nothing was loading "
            + "them.");

        var report = snapshot.Orphans;

        if (!report.Ran)
        {
            ImGui.Spacing();
            UiHelpers.TextColoured(UiHelpers.Muted,
                "The sweep did not run — " + report.Note + ".");

            UiHelpers.TextColoured(UiHelpers.Muted,
                "Turn \"look for files nothing refers to\" back on in Settings and scan again. "
                + "Nothing can be said about leftovers without walking the folders, and saying "
                + "\"none found\" on the strength of not having looked would be worse than this.");

            return;
        }

        DrawSummary(snapshot, report);
        DrawControls(report);
        DrawTable(report);
        DrawSweep(snapshot, report);
    }

    // ------------------------------------------------------------------ summary

    private static void DrawSummary(AnalysisSnapshot snapshot, OrphanReport report)
    {
        ImGui.Spacing();

        var spare = report.FolderBytes - report.ReferencedBytes;

        ImGui.TextUnformatted(
            $"{Format.Bytes(report.FolderBytes)} in the mod folders, across "
            + $"{report.FolderFiles:N0} files.");

        UiHelpers.TextColoured(UiHelpers.Muted,
            $"{Format.Bytes(report.ReferencedBytes)} of that is files the mods' options actually "
            + $"refer to — which is the figure the rest of this plugin shows.");

        if (spare <= 0)
        {
            UiHelpers.TextColoured(UiHelpers.Good,
                "Every file in every folder is referred to by something. Nothing to clear out.");
            return;
        }

        UiHelpers.TextColoured(UiHelpers.Warn,
            $"{Format.Bytes(spare)} is not referred to by anything, in "
            + $"{report.ModsWithOrphans} of {snapshot.Mods.Count} mods.");

        UiHelpers.TextColoured(UiHelpers.Muted,
            $"{Format.Bytes(report.ReclaimableBytes)} of it, in {report.ReclaimableCount:N0} "
            + "file(s), is the sort that can safely go — the rest is Penumbra's own backups and "
            + "the preview images, which are left alone.");
    }

    private void DrawControls(OrphanReport report)
    {
        ImGui.Spacing();
        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("###leftoverfilter", "mod or file name", ref filter, 128);

        ImGui.SameLine();

        if (ImGui.SmallButton("Tick all###allleftovers"))
            foreach (var mod in report.Mods)
                if (Eligible(mod) > 0) chosen.Add(mod.Directory);

        ImGui.SameLine();

        if (ImGui.SmallButton("None###noleftovers")) chosen.Clear();

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted,
            $"{chosen.Count} mod(s) ticked, {Format.Bytes(ChosenBytes(report))}");

        ImGui.Spacing();

        if (ImGui.Checkbox("Files the game cannot load", ref includeSource)) typedCount = "";

        UiHelpers.HelpMarker(
            "Working files the author left behind: .psd, .blend, loose .png, the original "
            + "download .zip, readme files. The game reads .tex and .mdl, never any of these, so "
            + "nothing has ever loaded one. This is usually where the space is.");

        ImGui.SameLine();

        if (ImGui.Checkbox("Game assets nothing points at", ref includeUnreferenced))
            typedCount = "";

        UiHelpers.HelpMarker(
            "Textures and models in the right formats that none of this mod's options refer to — "
            + "usually left over from an older version of the mod. Off by default: a mod whose "
            + "meta.json was hand-edited can refer to files in ways this plugin does not follow, "
            + "and these are the files where that would matter.");
    }

    // ------------------------------------------------------------------ the rows

    private void DrawTable(OrphanReport report)
    {
        ImGui.Spacing();

        using var child = ImRaii.Child("###leftoverlist", new Vector2(0, -170), true);
        if (!child) return;

        foreach (var mod in report.Mods)
        {
            if (!Shown(mod)) continue;

            var eligible = Eligible(mod);
            var ticked = chosen.Contains(mod.Directory);

            using (ImRaii.Disabled(eligible == 0))
            {
                if (ImGui.Checkbox($"###tick{mod.Directory}", ref ticked))
                {
                    if (ticked) chosen.Add(mod.Directory);
                    else chosen.Remove(mod.Directory);
                }
            }

            ImGui.SameLine();

            var header = $"{mod.Name} — {Format.Bytes(EligibleBytes(mod))} of "
                       + $"{Format.Bytes(mod.FolderBytes)}###node{mod.Directory}";

            using var node = ImRaii.TreeNode(header, ImGuiTreeNodeFlags.SpanAvailWidth);

            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                penumbra.OpenModInPenumbra(mod.Directory);

            if (mod.Problem.Length > 0)
            {
                ImGui.SameLine();
                UiHelpers.TextColoured(UiHelpers.Warn, " — " + mod.Problem);
            }

            if (!node) continue;

            DrawFiles(mod);
        }
    }

    private void DrawFiles(ModOrphans mod)
    {
        const ImGuiTableFlags flags =
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp;

        using var table = ImRaii.Table($"###files{mod.Directory}", 3, flags);
        if (!table) return;

        ImGui.TableSetupColumn("File", ImGuiTableColumnFlags.WidthStretch, 3f);
        ImGui.TableSetupColumn("What", ImGuiTableColumnFlags.WidthStretch, 1.1f);
        ImGui.TableSetupColumn("Size", ImGuiTableColumnFlags.WidthStretch, 0.7f);

        var shown = 0;

        foreach (var file in mod.Files)
        {
            // A mod with a thousand leftover files would make this table the whole window. The
            // total above the node is the honest number; this is a sample of what is in it.
            if (shown++ >= 60)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                UiHelpers.TextColoured(UiHelpers.Muted,
                    $"…and {mod.Files.Count - 60} more");
                break;
            }

            ImGui.TableNextRow();
            ImGui.TableNextColumn();

            var keeps = file.Kind is OrphanKind.PenumbraBackup or OrphanKind.Preview;

            if (keeps) UiHelpers.TextColoured(UiHelpers.Muted, file.Relative);
            else UiHelpers.Cell(file.Relative);

            ImGui.TableNextColumn();

            UiHelpers.TextColoured(
                keeps ? UiHelpers.Good : UiHelpers.Warn, OrphanRules.Label(file.Kind));

            if (ImGui.IsItemHovered()) ImGui.SetTooltip(OrphanRules.Why(file.Kind));

            ImGui.TableNextColumn();
            UiHelpers.SizeCell(file.Bytes);
        }
    }

    // ------------------------------------------------------------------ clearing out

    private void DrawSweep(AnalysisSnapshot snapshot, OrphanReport report)
    {
        ImGui.Separator();

        if (sweeper.IsSweeping)
        {
            var fraction = sweeper.Total > 0 ? (float)sweeper.Done / sweeper.Total : 0f;

            ImGui.ProgressBar(fraction, new Vector2(280, 0), $"{sweeper.Done}/{sweeper.Total}");
            ImGui.SameLine();

            if (ImGui.Button("Stop###stopsweep")) sweeper.Cancel();

            return;
        }

        if (sweeper.LastResult.Length > 0)
            UiHelpers.TextColoured(
                sweeper.LastWasTrouble ? UiHelpers.Warn : UiHelpers.Good, sweeper.LastResult);

        if (!includeSource && !includeUnreferenced)
        {
            UiHelpers.TextColoured(UiHelpers.Muted,
                "Neither kind is ticked above, so there is nothing to clear out.");
            return;
        }

        var picked = Picked(report);

        if (picked.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted,
                "Tick a mod above to clear its leftovers out.");
            return;
        }

        var bytes = ChosenBytes(report);
        var files = ChosenFiles(report);

        UiHelpers.TextColoured(UiHelpers.Warn,
            $"{files:N0} file(s) in {picked.Count} mod(s), {Format.Bytes(bytes)}.");

        // This is the first thing in the plugin that writes inside Penumbra's mod directory, so it
        // says so, in those words, rather than describing it as tidying up.
        UiHelpers.TextColoured(UiHelpers.Muted,
            "This deletes files from inside Penumbra's mod folder — the only thing in this plugin "
            + "that does. Every mod is packed into a .pmp first, exactly as deletion does, so the "
            + "whole folder as it is now goes into a zip before a single file is removed. "
            + "Penumbra is then asked to re-read each mod.");

        UiHelpers.TextColoured(UiHelpers.Muted, "    the zip goes in " + FileSweeper.BackupFolder());

        var needsTyping = picked.Count > 5;
        var typed = !needsTyping
                    || (int.TryParse(typedCount, out var number) && number == picked.Count);

        if (needsTyping)
        {
            ImGui.SetNextItemWidth(80);
            ImGui.InputTextWithHint("###sweepcount", picked.Count.ToString(), ref typedCount, 8);

            ImGui.SameLine();
            UiHelpers.TextColoured(typed ? UiHelpers.Good : UiHelpers.Muted,
                typed
                    ? "— that is the number. The button is live."
                    : $"— type {picked.Count} to confirm you mean all of them.");
        }

        using (ImRaii.Disabled(!typed || penumbra.State != PenumbraState.Ready))
        {
            if (UiHelpers.DangerTextButton(
                    $"Clear {files:N0} file(s) out of {picked.Count} mod(s)",
                    $"delete {files:N0} file(s) from inside {picked.Count} mod folder(s), "
                    + Format.Bytes(bytes)))
            {
                sweeper.Start(picked, snapshot.Mods, snapshot.ModRoot, Kinds());
                typedCount = "";
            }
        }

        if (Plugin.Config.DryRun)
        {
            ImGui.SameLine();
            UiHelpers.TextColoured(UiHelpers.Warn,
                "the dry run is on, so this will report rather than delete");
        }
    }

    // ------------------------------------------------------------------ what is ticked

    private HashSet<OrphanKind> Kinds()
    {
        var kinds = new HashSet<OrphanKind>();

        if (includeSource) kinds.Add(OrphanKind.SourceMaterial);
        if (includeUnreferenced) kinds.Add(OrphanKind.Unreferenced);

        return kinds;
    }

    private List<ModOrphans> Picked(OrphanReport report)
    {
        var picked = new List<ModOrphans>();

        foreach (var mod in report.Mods)
            if (chosen.Contains(mod.Directory) && Eligible(mod) > 0) picked.Add(mod);

        return picked;
    }

    /// <summary>How many of a mod's files the two ticks above would actually remove.</summary>
    private int Eligible(ModOrphans mod)
    {
        var n = 0;

        foreach (var file in mod.Files)
            if (Wanted(file.Kind)) n++;

        return n;
    }

    private long EligibleBytes(ModOrphans mod)
    {
        long bytes = 0;

        foreach (var file in mod.Files)
            if (Wanted(file.Kind)) bytes += file.Bytes;

        return bytes;
    }

    private bool Wanted(OrphanKind kind) =>
        (kind == OrphanKind.SourceMaterial && includeSource)
        || (kind == OrphanKind.Unreferenced && includeUnreferenced);

    private long ChosenBytes(OrphanReport report)
    {
        long bytes = 0;

        foreach (var mod in report.Mods)
            if (chosen.Contains(mod.Directory)) bytes += EligibleBytes(mod);

        return bytes;
    }

    private int ChosenFiles(OrphanReport report)
    {
        var n = 0;

        foreach (var mod in report.Mods)
            if (chosen.Contains(mod.Directory)) n += Eligible(mod);

        return n;
    }

    private bool Shown(ModOrphans mod)
    {
        if (filter.Length == 0) return true;

        if (mod.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || mod.Directory.Contains(filter, StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var file in mod.Files)
            if (file.Relative.Contains(filter, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }
}
