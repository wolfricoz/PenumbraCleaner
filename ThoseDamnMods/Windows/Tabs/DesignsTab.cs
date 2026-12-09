using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Glamourer;

namespace ThoseDamnMods.Windows.Tabs;

/// <summary>Shows whether each Glamourer outfit has the mods it needs switched on.</summary>
public sealed class DesignsTab
{
    private readonly AnalysisEngine engine;
    private readonly DesignChecker checker;

    private string filter = "";
    private bool onlyTroubled = true;

    public DesignsTab(AnalysisEngine engine, DesignChecker checker)
    {
        this.engine = engine;
        this.checker = checker;
    }

    public void Draw()
    {
        var snapshot = engine.Current;

        if (snapshot is null)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, "Scan the library first and this fills in.");
            return;
        }

        checker.Tick(snapshot);

        UiHelpers.Explainer(
            "Glamourer saves outfits. Penumbra decides which mods are switched on. This checks "
            + "whether the two agree: for each outfit, whether the collection that will actually "
            + "be live has the mods that outfit's clothes come from.");

        var report = checker.Report;

        if (checker.Working)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, "Reading your outfits…");
            return;
        }

        if (!report.Ran)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, report.Note);
            return;
        }

        DrawSummary(report);

        ImGui.SetNextItemWidth(260);
        ImGui.InputTextWithHint("###designFilter", "Search outfits", ref filter, 128);

        ImGui.SameLine();
        ImGui.Checkbox("Only the ones worth a look", ref onlyTroubled);

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(
                "An outfit is worth a look when some other collection dresses it better than the "
                + "one it will actually use, or when it names a mod outright that is switched off.");

        ImGui.Separator();

        using var scroll = ImRaii.Child("###designList", Vector2.Zero, false);

        if (!scroll) return;

        var shown = 0;

        foreach (var check in report.Checks)
        {
            if (onlyTroubled && check.Fine) continue;
            if (!Matches(check)) continue;

            DrawOne(check);
            shown++;
        }

        if (shown == 0)
            UiHelpers.TextColoured(UiHelpers.Muted, onlyTroubled
                ? "Nothing to flag. Every outfit gets the mods it asks for."
                : "No outfit matches that search.");
    }

    private bool Matches(DesignCheck check)
    {
        if (filter.Length == 0) return true;

        return check.DesignName.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || check.CollectionName.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || check.Character.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private static void DrawSummary(DesignReport report)
    {
        var troubled = report.Troubled;

        if (troubled == 0)
            UiHelpers.TextColoured(UiHelpers.Good,
                $"All {report.Checks.Count} outfit(s) get the mods they ask for.");
        else
            ImGui.TextUnformatted(
                $"{report.Checks.Count} outfit(s) checked. {troubled} look like they were built "
                + "against a different collection from the one they will use.");

        if (report.UnknownItems > 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted,
                $"{report.UnknownItems} piece(s) could not be looked up and were left out.");

            UiHelpers.HelpMarker(
                "Glamourer stores a few things - bonus items, some weapons - as packed values "
                + "rather than plain item ids. Those are skipped rather than guessed at, so this "
                + "check is silent about them rather than wrong.");
        }

        ImGui.Separator();
    }

    private static void DrawOne(DesignCheck check)
    {
        var colour = check.DeclaredButOff.Count > 0 ? UiHelpers.Bad
            : check.Better is not null ? UiHelpers.Warn
            : UiHelpers.Muted;

        var who = check.Character.Length > 0 ? $"  ·  {check.Character}" : "";

        using var node = ImRaii.TreeNode(
            $"{check.DesignName}{who}###design{check.DesignId}{check.Character}");

        ImGui.SameLine();
        UiHelpers.TextColoured(colour, check.Headline);

        if (!node) return;

        ImGui.TextUnformatted($"Will use the collection \"{check.CollectionName}\" — {check.Because}.");

        if (check.Better is { } better)
            UiHelpers.TextColoured(UiHelpers.Warn,
                $"\"{better.CollectionName}\" would dress {better.Covered} of {better.Of} pieces, "
                + $"against {check.Covered} here.");

        foreach (var named in check.DeclaredButOff)
            UiHelpers.TextColoured(UiHelpers.Bad,
                $"This outfit names the mod \"{named}\", which is not switched on.");

        DrawPieces(check);
        DrawFits(check);

        ImGui.Spacing();
    }

    private static void DrawPieces(DesignCheck check)
    {
        if (check.Items.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, "This outfit does not set any gear.");
            return;
        }

        using var table = ImRaii.Table($"###pieces{check.DesignId}{check.Character}", 3,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Borders);

        if (!table) return;

        ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthFixed, 80);
        ImGui.TableSetupColumn("Wearing", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableSetupColumn("You will see", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableHeadersRow();

        foreach (var item in check.Items)
        {
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            UiHelpers.Cell(Slot(item.Slot));

            ImGui.TableNextColumn();
            UiHelpers.Cell(item.Label);

            ImGui.TableNextColumn();

            UiHelpers.TextColoured(Colour(item.Verdict), DesignMatcher.Label(item.Verdict));

            if (!ImGui.IsItemHovered()) continue;

            using var tip = ImRaii.Tooltip();

            if (item.EnabledHere.Count > 0)
                ImGui.TextUnformatted("On here: " + string.Join(", ", item.EnabledHere));

            if (item.OnInstead.Count > 0)
                ImGui.TextUnformatted("On instead in: " + string.Join(", ", item.OnInstead));

            if (item.ModsThatChangeIt.Count > 0)
                ImGui.TextUnformatted(
                    $"{item.ModsThatChangeIt.Count} mod(s) in your library change this model "
                    + $"(set {item.SetId}).");
            else
                ImGui.TextUnformatted("Nothing in your library changes this model.");
        }
    }

    /// <summary>The handful of collections that dress this outfit best, as a hint.</summary>
    private static void DrawFits(DesignCheck check)
    {
        if (check.Fits.Count == 0 || check.Items.Count == 0) return;

        var best = "";
        var shown = 0;

        foreach (var fit in check.Fits)
        {
            if (fit.Covered == 0 || shown == 3) break;

            best += (best.Length > 0 ? ",  " : "")
                  + $"{fit.CollectionName} {fit.Covered}/{fit.Of}";

            shown++;
        }

        if (shown == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted,
                "No collection you have switches on a mod for any of these pieces.");

            return;
        }

        UiHelpers.TextColoured(UiHelpers.Muted, "Best fits: " + best);
    }

    private static Vector4 Colour(ItemVerdict verdict) => verdict switch
    {
        ItemVerdict.Covered => UiHelpers.Good,
        ItemVerdict.Elsewhere => UiHelpers.Warn,
        ItemVerdict.Owned => UiHelpers.Muted,
        _ => UiHelpers.Muted,
    };

    /// <summary>Glamourer's slot names, in the words the game's own window uses.</summary>
    private static string Slot(string slot) => slot switch
    {
        "MainHand" => "Weapon",
        "OffHand" => "Off hand",
        "RFinger" => "Right ring",
        "LFinger" => "Left ring",
        _ => slot,
    };
}
