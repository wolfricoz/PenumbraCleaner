using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;

namespace ThoseDamnMods.Windows.Tabs;

/// <summary>Everything about reclaiming space, under one roof instead of four tabs.</summary>
//
// Four of the eight original tabs answered one question between them - where has my space gone and
// what can I get back - and each wanted you to already know which of the four to open. They are the
// same job at four levels of certainty, so they are grouped: the ranked list first, then the three
// narrower views it is built out of.
public sealed class SpaceTab
{
    private readonly AnalysisEngine engine;
    private readonly QueueTab queue;
    private readonly UnusedTab unused;
    private readonly DuplicatesTab duplicates;
    private readonly LeftoversTab leftovers;

    private Destination? pending;

    public SpaceTab(
        AnalysisEngine engine,
        QueueTab queue,
        UnusedTab unused,
        DuplicatesTab duplicates,
        LeftoversTab leftovers)
    {
        this.engine = engine;
        this.queue = queue;
        this.unused = unused;
        this.duplicates = duplicates;
        this.leftovers = leftovers;
    }

    /// <summary>Asks for one of the inner views next time this tab draws.</summary>
    public void Request(Destination where) => pending = where;

    /// <summary>True when this tab is the one that holds the given destination.</summary>
    public static bool Holds(Destination where) =>
        where is Destination.SafeToDelete or Destination.NotInUse
              or Destination.Duplicates or Destination.SpareFiles;

    public void Draw()
    {
        var snapshot = engine.Current;

        if (snapshot is null)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, "Scan the library first and this fills in.");
            return;
        }

        DrawSummary(snapshot);

        using var tabs = ImRaii.TabBar("###TdmdSpaceTabs");

        if (!tabs) return;

        Inner(Destination.SafeToDelete, SafeLabel(), queue.Draw);
        Inner(Destination.NotInUse, UnusedLabel(snapshot), unused.Draw);
        Inner(Destination.Duplicates, DuplicatesLabel(snapshot), duplicates.Draw);
        Inner(Destination.SpareFiles, SpareLabel(snapshot), leftovers.Draw);
    }

    /// <summary>The one line that says how much of the library is doing nothing.</summary>
    private static void DrawSummary(AnalysisSnapshot snapshot)
    {
        var idle = snapshot.Usage.NotInService;
        var bytes = snapshot.Usage.ReclaimableBytes;

        if (idle == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Good, "Every mod you have is switched on somewhere.");
        }
        else
        {
            ImGui.TextUnformatted(
                $"{idle} of {snapshot.Mods.Count} mods are switched on in no collection that "
                + $"anything uses. Between them they hold {Format.Bytes(bytes)} of your "
                + $"{Format.Bytes(snapshot.TotalSizeOnDisk)}.");
        }

        UiHelpers.Explainer(
            "Being unused is not a reason to delete something on its own — the four views below "
            + "go from \"ranked and reasoned\" to \"raw\", and nothing is removed until you ask "
            + "for it directly.");

        ImGui.Separator();
    }

    private void Inner(Destination where, string label, Action body)
    {
        var flags = pending == where ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;

        using var item = ImRaii.TabItem($"{label}###space{where}", flags);

        if (pending == where) pending = null;

        if (!item) return;

        using var child = ImRaii.Child($"###spaceBody{where}", Vector2.Zero, false);

        if (child) body();
    }

    // ------------------------------------------------------------------ labels

    private string SafeLabel()
    {
        var sure = queue.SureCount();

        return sure == 0 ? "Safe to delete" : $"Safe to delete ({sure})";
    }

    private static string UnusedLabel(AnalysisSnapshot snapshot)
    {
        var count = snapshot.Usage.NotInService;

        return count == 0 ? "Not in use" : $"Not in use ({count})";
    }

    private static string DuplicatesLabel(AnalysisSnapshot snapshot)
    {
        var count = snapshot.Duplicates.GroupCount;

        return count == 0 ? "Copies" : $"Copies ({count})";
    }

    private static string SpareLabel(AnalysisSnapshot snapshot)
    {
        var report = snapshot.Orphans;

        if (!report.Ran || report.ReclaimableCount == 0) return "Spare files";

        return $"Spare files ({Format.Bytes(report.ReclaimableBytes)})";
    }
}
