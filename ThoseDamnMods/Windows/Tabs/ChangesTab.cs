using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Penumbra;

namespace ThoseDamnMods.Windows.Tabs;

/// <summary>What has happened to the library since an earlier scan.</summary>
//
// The one question none of the other tabs can answer. Penumbra records when a mod arrived but
// nothing records that one went from 1.4 to 1.5, that one stopped being enabled anywhere, or that
// one is simply gone - and with a plugin updating mods in the background, those are exactly the
// changes nobody made on purpose and nobody saw happen.
public sealed class ChangesTab
{
    private readonly AnalysisEngine engine;
    private readonly PenumbraIpc penumbra;

    /// <summary>Which recorded scan to compare against. Zero means the one before this.</summary>
    private int against;

    private List<ScanLedger> ledgers = [];
    private string[] ledgerLabels = ["the scan before this one"];
    private AnalysisSnapshot? listedFor;

    /// <summary>A comparison against an older scan, worked out off the draw thread.</summary>
    //
    // Reading a ledger is file IO and this is drawn on the framework thread, so a pick other than
    // the default is loaded on a task and collected on a later frame. The default costs nothing
    // because the scan already worked it out.
    private ScanDiff? chosen;
    private Task<ScanDiff>? loading;

    private readonly bool[] show = new bool[Enum.GetValues<LibraryChange>().Length];

    public ChangesTab(AnalysisEngine engine, PenumbraIpc penumbra)
    {
        this.engine = engine;
        this.penumbra = penumbra;

        Array.Fill(show, true);
    }

    public void Draw()
    {
        var snapshot = engine.Current;

        if (snapshot is null)
        {
            ImGui.Spacing();
            UiHelpers.TextColoured(UiHelpers.Muted,
                "Press \"Scan the library\" above. Every scan is recorded, and from the second one "
                + "onwards this tab says what moved in between.");
            return;
        }

        UiHelpers.Explainer(
            "What is different since the previous scan: mods arrived, gone, renamed, re-filed, "
            + "switched on or off, starred, or grown. Pick an older scan to compare against "
            + "instead.");

        Collect();
        BuildList(snapshot);
        DrawPicker(snapshot);

        var diff = against == 0 ? snapshot.Changes : chosen;

        if (loading is not null && !loading.IsCompleted)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, "reading that scan…");
            return;
        }

        if (diff is null)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, "pick a scan to compare against.");
            return;
        }

        if (!diff.Usable)
        {
            ImGui.Spacing();
            UiHelpers.TextColoured(UiHelpers.Muted, diff.Unavailable + ".");

            if (diff.Unavailable.Contains("no earlier scan"))
                UiHelpers.TextColoured(UiHelpers.Muted,
                    "Scan again later and this tab will have something to compare.");

            return;
        }

        DrawSummary(diff);
        DrawFilters(diff);
        DrawTable(diff, snapshot);
    }

    // ------------------------------------------------------------------ picking what to compare

    /// <summary>Picks up a finished background read.</summary>
    private void Collect()
    {
        if (loading is null || !loading.IsCompleted) return;

        // A faulted read is reported as a refusal rather than thrown, because the only thing that
        // can have gone wrong is a file that will not open, and the tab can say so.
        chosen = loading.IsCompletedSuccessfully
            ? loading.Result
            : ScanDiff.Refuse("that recorded scan could not be read");

        loading = null;
    }

    private void BuildList(AnalysisSnapshot snapshot)
    {
        if (ReferenceEquals(listedFor, snapshot)) return;

        listedFor = snapshot;

        // Only scans older than this one. The current scan is in the folder too by now, and
        // offering it would mean comparing a scan with itself.
        ledgers = [];

        foreach (var ledger in ScanLedgers.All())
            if (ledger.TakenAt < snapshot.TakenAt)
                ledgers.Add(ledger);

        var labels = new List<string> { "the scan before this one" };

        foreach (var ledger in ledgers)
            labels.Add($"{ledger.TakenAt.ToLocalTime():d MMM yyyy, HH:mm} "
                     + $"({ledger.Mods.Count} mods)");

        ledgerLabels = labels.ToArray();

        if (against >= ledgerLabels.Length) against = 0;
    }

    private void DrawPicker(AnalysisSnapshot snapshot)
    {
        ImGui.TextUnformatted("Compared against");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(300);

        if (ImGui.Combo("###against", ref against, ledgerLabels, ledgerLabels.Length))
            Pick(snapshot);

        ImGui.SameLine();
        UiHelpers.HelpMarker(
            "Every scan is recorded as a short ledger — the name, author, version, size and which "
            + "collections had it switched on. Thirty are kept, so with a scan every few days "
            + "there is a couple of months to look back over. Nothing here changes anything.");

        if (ledgers.Count == 0)
            UiHelpers.TextColoured(UiHelpers.Muted,
                "Only this scan has been recorded so far.");
    }

    private void Pick(AnalysisSnapshot snapshot)
    {
        chosen = null;
        loading = null;

        if (against == 0) return;

        var index = against - 1;

        if (index < 0 || index >= ledgers.Count)
        {
            against = 0;
            return;
        }

        var file = ledgers[index].FileName;
        var now = ScanLedgers.From(
            snapshot.Mods, snapshot.ModRoot, snapshot.Collections.Count, snapshot.TakenAt);

        loading = Task.Run(() => ScanDiffer.Compare(ScanLedgers.Load(file), now));
    }

    // ------------------------------------------------------------------ summary and filters

    private static void DrawSummary(ScanDiff diff)
    {
        ImGui.Spacing();

        var span = diff.To - diff.From;
        var howLong = span.TotalDays >= 1
            ? $"{span.TotalDays:0.#} day(s)"
            : span.TotalHours >= 1
                ? $"{span.TotalHours:0.#} hour(s)"
                : $"{span.TotalMinutes:0} minute(s)";

        ImGui.TextUnformatted(
            $"{diff.From.ToLocalTime():d MMM, HH:mm} → {diff.To.ToLocalTime():d MMM, HH:mm}, "
            + $"{howLong} apart.");

        if (diff.Rows.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Good,
                $"Nothing changed. Both scans saw the same {diff.ToCount} mods, same versions, "
                + "same collections.");
            return;
        }

        var counts = new List<string>();

        foreach (var kind in Enum.GetValues<LibraryChange>())
        {
            var n = diff.Count(kind);

            if (n > 0) counts.Add($"{n} {ScanDiffer.Label(kind)}");
        }

        ImGui.TextUnformatted(string.Join(" · ", counts));

        var delta = diff.BytesDelta;
        var modDelta = diff.ToCount - diff.FromCount;

        var sizeText = delta == 0
            ? "no net change on disk"
            : delta > 0
                ? $"{Format.Bytes(delta)} more on disk"
                : $"{Format.Bytes(-delta)} less on disk";

        var countText = modDelta == 0
            ? $"still {diff.ToCount} mods"
            : modDelta > 0
                ? $"{diff.FromCount} → {diff.ToCount} mods"
                : $"{diff.FromCount} → {diff.ToCount} mods";

        UiHelpers.TextColoured(delta > 0 ? UiHelpers.Warn : UiHelpers.Muted,
            countText + ", " + sizeText + ".");
    }

    private void DrawFilters(ScanDiff diff)
    {
        ImGui.Spacing();

        var first = true;

        foreach (var kind in Enum.GetValues<LibraryChange>())
        {
            var n = diff.Count(kind);

            if (n == 0) continue;

            if (!first) ImGui.SameLine();

            first = false;

            var ticked = show[(int)kind];

            if (ImGui.Checkbox($"{ScanDiffer.Label(kind)} ({n})###show{kind}", ref ticked))
                show[(int)kind] = ticked;
        }

        if (first)
            UiHelpers.TextColoured(UiHelpers.Muted, "nothing to filter.");
    }

    // ------------------------------------------------------------------ the rows

    private void DrawTable(ScanDiff diff, AnalysisSnapshot snapshot)
    {
        ImGui.Spacing();

        const ImGuiTableFlags flags =
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;

        using var table = ImRaii.Table("###changes", 4, flags, new Vector2(0, -1));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("What", ImGuiTableColumnFlags.WidthStretch, 0.8f);
        ImGui.TableSetupColumn("Mod", ImGuiTableColumnFlags.WidthStretch, 2.2f);
        ImGui.TableSetupColumn("Detail", ImGuiTableColumnFlags.WidthStretch, 3f);
        ImGui.TableSetupColumn("Size", ImGuiTableColumnFlags.WidthStretch, 0.7f);
        ImGui.TableHeadersRow();

        foreach (var row in diff.Rows)
        {
            if (!show[(int)row.Kind]) continue;

            ImGui.TableNextRow();
            ImGui.TableNextColumn();

            UiHelpers.TextColoured(Colour(row.Kind), ScanDiffer.Label(row.Kind));

            ImGui.TableNextColumn();
            UiHelpers.Cell(row.Name);

            // A removed mod is not in the current library, so there is nothing for Penumbra to
            // open and the right-click is left off those rows rather than failing quietly.
            if (row.Kind != LibraryChange.Removed
                && ImGui.IsItemClicked(ImGuiMouseButton.Right))
                penumbra.OpenModInPenumbra(row.Directory);

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(row.Kind == LibraryChange.Removed
                    ? "folder: " + row.Directory
                    : "folder: " + row.Directory + "\nright-click to open it in Penumbra");

            ImGui.TableNextColumn();
            UiHelpers.Cell(row.Detail);

            ImGui.TableNextColumn();

            if (row.Bytes == 0) UiHelpers.TextColoured(UiHelpers.Muted, "—");
            else
                UiHelpers.TextColoured(row.Bytes > 0 ? UiHelpers.Warn : UiHelpers.Good,
                    (row.Bytes > 0 ? "+" : "-") + Format.Bytes(Math.Abs(row.Bytes)));
        }
    }

    private static Vector4 Colour(LibraryChange kind) => kind switch
    {
        LibraryChange.Removed => UiHelpers.Bad,
        LibraryChange.Added => UiHelpers.Good,
        LibraryChange.SwitchedOff => UiHelpers.Warn,
        LibraryChange.SwitchedOn => UiHelpers.Good,
        LibraryChange.Starred => UiHelpers.Warn,
        _ => UiHelpers.Muted,
    };
}
