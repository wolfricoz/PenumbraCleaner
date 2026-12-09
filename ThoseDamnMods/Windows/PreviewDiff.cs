using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Windows;

/// <summary>Draws a move plan as a diff: from, to, and why a row is not moving.</summary>
//
// The whole point of the organising feature. Re-filing eight hundred mods is not something anyone
// should agree to from a count, so this shows every row, lets any of them be unticked, and groups
// the ones it is leaving alone by reason - because "why didn't it move the mods I'd already filed"
// is the first question, and it should answer itself without anybody having to ask.
//
// Shared rather than written into the Organise tab, because the clean-up feature shows exactly the
// same thing for a different plan.
public sealed class PreviewDiff
{
    private string filter = "";
    private bool movesOnly = true;

    /// <summary>Rebuilt when the filter changes rather than every frame.</summary>
    private List<MoveRow> view = [];
    private MovePlan? viewOf;
    private string viewFilter = "";
    private bool viewMovesOnly;

    public void Reset()
    {
        filter = "";
        movesOnly = true;
        viewOf = null;
    }

    public void Draw(MovePlan plan, bool editable)
    {
        DrawCounts(plan);

        if (plan.Rows.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, "No mods to consider.");
            return;
        }

        DrawControls(plan, editable);
        Rebuild(plan);
        DrawTable(plan, editable);
        DrawSkipSummary(plan);
    }

    // ------------------------------------------------------------------ the header

    private static void DrawCounts(MovePlan plan)
    {
        if (plan.Unavailable.Length > 0)
        {
            UiHelpers.TextColoured(UiHelpers.Warn, plan.Unavailable);
            return;
        }

        ImGui.TextUnformatted($"{plan.MoveCount} to move");

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted,
            $"·  {plan.NoOpCount} already in place  ·  {plan.SkipCount} left alone");

        if (plan.SelectedCount == plan.MoveCount) return;

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Warn, $"·  {plan.SelectedCount} ticked");
    }

    private void DrawControls(MovePlan plan, bool editable)
    {
        ImGui.SetNextItemWidth(220);

        if (ImGui.InputTextWithHint("###diffFilter", "mod, author or folder", ref filter, 128))
            viewOf = null;

        ImGui.SameLine();

        if (ImGui.Checkbox("Only the ones that are moving", ref movesOnly)) viewOf = null;

        if (!editable) return;

        ImGui.SameLine();

        if (ImGui.Button("Tick all"))
            foreach (var row in view)
                if (row.IsMove) row.Selected = true;

        ImGui.SameLine();

        if (ImGui.Button("Untick all"))
            foreach (var row in view)
                row.Selected = false;

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Applies to the rows the filter is showing, not the whole plan.");
    }

    // ------------------------------------------------------------------ the table

    private void DrawTable(MovePlan plan, bool editable)
    {
        const ImGuiTableFlags flags =
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;

        // Leaves room for the skip summary underneath, which is the part that answers questions.
        var height = -(ImGui.GetTextLineHeightWithSpacing() * 6f);

        using var table = ImRaii.Table("###diff", 5, flags, new Vector2(0, height));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("##tick", ImGuiTableColumnFlags.WidthFixed, 26);
        ImGui.TableSetupColumn("Mod", ImGuiTableColumnFlags.WidthStretch, 1.9f);
        ImGui.TableSetupColumn("From", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("To", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("Note", ImGuiTableColumnFlags.WidthStretch, 1.8f);
        ImGui.TableHeadersRow();

        var clipper = new ImGuiListClipper();
        clipper.Begin(view.Count, ImGui.GetTextLineHeightWithSpacing());

        while (clipper.Step())
            for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                DrawRow(view[i], editable);

        clipper.End();
    }

    private static void DrawRow(MoveRow row, bool editable)
    {
        ImGui.TableNextRow();

        ImGui.TableNextColumn();

        if (row.IsMove && editable)
        {
            var ticked = row.Selected;

            if (ImGui.Checkbox("###tick" + row.Directory, ref ticked)) row.Selected = ticked;
        }
        else
        {
            UiHelpers.TextColoured(UiHelpers.Muted, row.Kind == MoveKind.NoOp ? "=" : "·");

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(row.Kind == MoveKind.NoOp
                    ? "Already where this scheme wants it."
                    : "Left alone — see the note.");
        }

        ImGui.TableNextColumn();
        ImGui.TextUnformatted(row.DisplayName);

        if (ImGui.IsItemHovered()) ImGui.SetTooltip("folder: " + row.Directory);

        ImGui.TableNextColumn();
        Path(row.From, UiHelpers.Muted);

        ImGui.TableNextColumn();

        if (row.Kind == MoveKind.Move) Path(row.To, Vector4.One);
        else UiHelpers.TextColoured(UiHelpers.Muted, "—");

        ImGui.TableNextColumn();

        if (row.Note.Length == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, "");
            return;
        }

        UiHelpers.TextColoured(
            row.Skip == MoveSkipReason.Unsafe ? UiHelpers.Bad : UiHelpers.Muted, row.Note);
    }

    /// <summary>A path, saying so plainly when there is not one yet.</summary>
    private static void Path(string path, Vector4 colour)
    {
        if (path.Length == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, "(not filed)");
            return;
        }

        UiHelpers.TextColoured(colour, path);
    }

    // ------------------------------------------------------------------ the skips

    /// <summary>
    /// Why the rows that are not moving are not moving, grouped and counted.
    ///
    /// This is here so the obvious question answers itself. Someone who has filed three hundred
    /// mods by hand will see three hundred rows left alone, and the one thing they need to know is
    /// that it was deliberate and where the switch is.
    /// </summary>
    private static void DrawSkipSummary(MovePlan plan)
    {
        var skips = plan.SkipsByReason();

        if (skips.Count == 0) return;

        ImGui.Separator();

        foreach (var pair in skips)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, $"{pair.Value} left alone:");
            ImGui.SameLine();
            ImGui.TextUnformatted(Explain(pair.Key));
        }
    }

    private static string Explain(MoveSkipReason reason) => reason switch
    {
        MoveSkipReason.AlreadyOrganised =>
            "you filed these into folders yourself. Tick \"re-file the ones I organised myself\" "
            + "to include them — their names are kept either way.",

        MoveSkipReason.Protected => "on the protected list in the settings.",

        MoveSkipReason.SchemeUnavailable => "this scheme has nothing to sort them by.",

        MoveSkipReason.Unsafe =>
            "the path worked out for these was refused by the safety checks. That is a bug worth "
            + "reporting, not something you did.",

        MoveSkipReason.NotInSnapshot => "these were not in your library when that snapshot was taken.",

        MoveSkipReason.MovedSinceSnapshot =>
            "these have been moved since, so putting them back would throw that away.",

        _ => "no reason recorded.",
    };

    // ------------------------------------------------------------------ filtering

    private void Rebuild(MovePlan plan)
    {
        if (ReferenceEquals(viewOf, plan)
            && viewFilter == filter
            && viewMovesOnly == movesOnly)
            return;

        viewOf = plan;
        viewFilter = filter;
        viewMovesOnly = movesOnly;

        view = new List<MoveRow>(plan.Rows.Count);

        foreach (var row in plan.Rows)
        {
            if (movesOnly && !row.IsMove) continue;
            if (!Matches(row)) continue;

            view.Add(row);
        }
    }

    private bool Matches(MoveRow row)
    {
        if (filter.Length == 0) return true;

        return Has(row.DisplayName) || Has(row.Directory) || Has(row.From) || Has(row.To);

        bool Has(string value) =>
            value.Length > 0 && value.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }
}
