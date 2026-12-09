using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;

namespace ThoseDamnMods.Windows.Tabs;

/// <summary>Everything that would not read, and the state of each data source.</summary>
//
// The health block at the top is the point of this tab. Several things this plugin depends on can
// be absent or unreadable - Penumbra's database, its changed-item payload, its config folder - and
// each failure degrades one feature rather than breaking the plugin. Somewhere has to say which.
public sealed class ProblemsTab
{
    private readonly AnalysisEngine engine;

    public ProblemsTab(AnalysisEngine engine) => this.engine = engine;

    public void Draw()
    {
        UiHelpers.Explainer(
            "Where the plugin's own readings came from and whether each worked, then the mods "
            + "whose files would not parse. A mod listed here is left out of every comparison "
            + "rather than guessed at, so it can never be wrongly called a copy of something.");

        DrawHealth();

        var snapshot = engine.Current;

        if (snapshot is null) return;

        UiHelpers.SectionHeader(snapshot.Problems.Count == 0
            ? "Mods that would not read"
            : $"Mods that would not read ({snapshot.Problems.Count} problem(s) "
              + $"across {snapshot.ModsWithProblems} mod(s))");

        if (snapshot.Problems.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Good,
                $"All {snapshot.Mods.Count} mods read cleanly.");
            return;
        }

        UiHelpers.TextColoured(UiHelpers.Muted,
            "A mod listed here is left out of duplicate comparisons, because its full file set is "
            + "not known. It is otherwise untouched.");

        ImGui.Spacing();

        const ImGuiTableFlags flags =
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;

        using var table = ImRaii.Table("###problems", 3, flags, new Vector2(0, -1));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Mod folder", ImGuiTableColumnFlags.WidthStretch, 1.6f);
        ImGui.TableSetupColumn("File", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("Problem", ImGuiTableColumnFlags.WidthStretch, 2.6f);
        ImGui.TableHeadersRow();

        foreach (var problem in snapshot.Problems)
        {
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(problem.ModDirectory);

            ImGui.TableNextColumn();
            UiHelpers.Cell(problem.File);

            ImGui.TableNextColumn();
            UiHelpers.TextColoured(UiHelpers.Warn, problem.Message);
        }
    }

    private void DrawHealth()
    {
        UiHelpers.SectionHeader("Where the information comes from");

        var snapshot = engine.Current;

        Row("Penumbra's API", snapshot is not null || engine.IsRunning,
            snapshot is null ? "not asked yet" : "collections, sort paths and changed items");

        Row("Mod files on disk", snapshot is not null,
            snapshot is null ? "not read yet" : $"{snapshot.Mods.Count} mod(s) under {snapshot.ModRoot}");

        Row("Import dates", snapshot?.HasImportDates ?? false,
            snapshot is null ? "not read yet" : snapshot.ImportDateNote);

        if (snapshot is not null && snapshot.Local.NewestImport is not null)
        {
            Detail($"{snapshot.ModsWithImportDate} of {snapshot.Mods.Count} mods have one, "
                 + $"the newest dated {Format.Date(snapshot.Local.NewestImport)}");

            // Penumbra keeps local data for every mod it has ever seen, so this number is usually
            // several times the library size. Worth saying, or it reads as a counting error.
            if (snapshot.Local.DocumentCount > snapshot.Mods.Count)
                Detail($"Penumbra's database holds {snapshot.Local.DocumentCount} records in all, "
                     + "including mods you have since removed");
        }

        if (snapshot?.Local.DatesLookLikeSeconds == true)
            Detail("that date is far too early to be real, which means the numbers are being read "
                 + "in the wrong units — dates are withheld rather than shown wrongly");

        Row("Collection assignments", snapshot?.CollectionFiles.Read ?? false,
            snapshot is null ? "not read yet" : snapshot.CollectionFiles.Note);

        if (snapshot is not null && !snapshot.CollectionFiles.Read)
            Detail("without these, a mod enabled only in a collection nothing uses still counts "
                 + "as in service, which is the safe way round to be wrong");

        var strategy = Plugin.Config.ChangedItemsStrategy;

        Row("Changed-item icons", strategy is not ChangedItemsStrategy.Unreadable,
            strategy switch
            {
                ChangedItemsStrategy.Unprobed => "not established yet; types come from game paths",
                ChangedItemsStrategy.Unreadable =>
                    "Penumbra's payload could not be read; types come from game paths, "
                    + "which is accurate for almost everything",
                _ => $"read as {strategy}",
            });

        Row("Permission to make changes", Plugin.Config.ProbeSatisfied,
            Plugin.Config.ProbeSatisfied
                ? "both blocking questions settled by the probe"
                : "run \"/tdmods probe\" — until then nothing is sent to Penumbra");

        ImGui.Spacing();
    }

    /// <summary>An indented note under the row above it.</summary>
    private static void Detail(string text)
    {
        ImGui.Dummy(new Vector2(ImGui.CalcTextSize("  ok  ").X, 0));
        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted, text);
    }

    /// <summary>One source, whether it is working, and what it gives us when it is.</summary>
    private static void Row(string what, bool ok, string detail)
    {
        UiHelpers.TextColoured(ok ? UiHelpers.Good : UiHelpers.Warn, ok ? "  ok  " : " note ");
        ImGui.SameLine();
        ImGui.TextUnformatted(what + ":");
        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted, detail);
    }
}
