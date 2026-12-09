using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Glamourer;

namespace ThoseDamnMods.Windows.Tabs;

/// <summary>The first thing you see: what state the library is in, and what to do about it.</summary>
//
// This tab exists because the rest of the window did not answer the only question someone opening
// it actually has, which is "so what do I do now". Eight tabs of tables each answered a question
// you had to already know to ask. So the figures go at the top in plain words, and under them one
// card per thing worth doing, each saying what it found and taking you straight there.
//
// Nothing here computes anything of its own. Every number is read off the snapshot the scan already
// built, which is what keeps a tab drawn sixty times a second honest and cheap.
public sealed class HomeTab
{
    private readonly AnalysisEngine engine;
    private readonly QueueTab queue;
    private readonly DesignChecker designs;
    private readonly Action<Destination> go;

    public HomeTab(
        AnalysisEngine engine, QueueTab queue, DesignChecker designs, Action<Destination> go)
    {
        this.engine = engine;
        this.queue = queue;
        this.designs = designs;
        this.go = go;
    }

    public void Draw()
    {
        var snapshot = engine.Current;

        if (snapshot is null)
        {
            DrawFirstRun();
            return;
        }

        DrawFigures(snapshot);

        ImGui.Spacing();
        UiHelpers.SectionHeader("Worth doing");

        var any = false;

        any |= DrawSpaceCard(snapshot);
        any |= DrawDuplicatesCard(snapshot);
        any |= DrawSpareFilesCard(snapshot);
        any |= DrawTidyCard(snapshot);
        any |= DrawOutfitsCard();
        any |= DrawProblemsCard(snapshot);

        if (!any)
            UiHelpers.TextColoured(UiHelpers.Good,
                "Nothing needs attention. Your library is in good order.");

        ImGui.Spacing();
        UiHelpers.SectionHeader("Everything else");

        DrawLink(Destination.AllMods,
            "Browse all mods",
            "The whole library in one sortable table: author, type, size, when you got it, "
            + "which collections use it.");

        DrawLink(Destination.SinceLastScan,
            "See what changed",
            "What is different since the last scan: mods added, removed, renamed, switched on or "
            + "off.");
    }

    // ------------------------------------------------------------------ first run

    private void DrawFirstRun()
    {
        UiHelpers.Explainer(
            "This plugin reads your Penumbra library and answers the questions Penumbra's own "
            + "window cannot: which mods nothing uses, which are copies of each other, where your "
            + "space has gone, and which of your Glamourer outfits will actually look right.");

        ImGui.Spacing();

        if (ImGui.Button("Scan the library", new Vector2(180, 0))) engine.Start(full: true);

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted,
            "Reads every mod folder once. Nothing is changed.");

        ImGui.Spacing();
        UiHelpers.TextColoured(UiHelpers.Muted,
            "A library of several hundred mods takes a minute or two the first time and a few "
            + "seconds afterwards. You can keep playing while it runs.");
    }

    // ------------------------------------------------------------------ the figures

    private static void DrawFigures(AnalysisSnapshot snapshot)
    {
        UiHelpers.Figure($"{snapshot.Mods.Count}", "mods", Vector4.One);

        ImGui.SameLine(0, 40);
        UiHelpers.Figure(Format.Bytes(snapshot.TotalSizeOnDisk), "on disk", Vector4.One);

        ImGui.SameLine(0, 40);

        var idle = snapshot.Usage.NotInService;

        UiHelpers.Figure($"{idle}", "not in use",
            idle == 0 ? UiHelpers.Good : UiHelpers.Warn);

        ImGui.SameLine(0, 40);
        UiHelpers.Figure($"{snapshot.Collections.Count}", "collections", Vector4.One);

        ImGui.SameLine(0, 40);
        UiHelpers.Figure(Format.Ago(snapshot.TakenAt), "last scanned", UiHelpers.Muted);
    }

    // ------------------------------------------------------------------ the cards

    private bool DrawSpaceCard(AnalysisSnapshot snapshot)
    {
        var sure = queue.SureCount();

        if (sure == 0) return false;

        return DrawCard(Destination.SafeToDelete,
            $"{sure} mod(s) look safe to clear out",
            "Mods nothing uses, that you could get again from where they came from, ranked so the "
            + "biggest and most certain are first. One button puts the whole list aside — "
            + "switched off and filed away, still on your disk. Deleting for good is a separate "
            + "second step, and backs everything up first.",
            UiHelpers.Warn);
    }

    private bool DrawDuplicatesCard(AnalysisSnapshot snapshot)
    {
        var groups = snapshot.Duplicates.GroupCount;

        if (groups == 0) return false;

        return DrawCard(Destination.Duplicates,
            $"{groups} set(s) of mods look like copies of each other",
            "Same files, or the same mod at two versions, or one mod completely covered by "
            + "another. Each set names which one to keep and why.",
            UiHelpers.Warn);
    }

    private bool DrawSpareFilesCard(AnalysisSnapshot snapshot)
    {
        var orphans = snapshot.Orphans;

        if (!orphans.Ran || orphans.ReclaimableBytes == 0) return false;

        return DrawCard(Destination.SpareFiles,
            $"{Format.Bytes(orphans.ReclaimableBytes)} of files no mod actually uses",
            "Photoshop files, spare textures and leftovers sitting in mod folders that no option "
            + "ever loads. Deleting them changes nothing about how a mod looks.",
            UiHelpers.Muted);
    }

    private bool DrawTidyCard(AnalysisSnapshot snapshot)
    {
        var loose = 0;

        foreach (var mod in snapshot.Mods)
            if (mod.Ipc.FullDefault) loose++;

        if (loose < 20) return false;

        return DrawCard(Destination.SortIntoFolders,
            $"{loose} mod(s) have never been filed into a folder",
            "Penumbra's mod list can be sorted into folders by author, by type, by when you got "
            + "them, or by which collection uses them. You see the whole move first, and one "
            + "button puts it all back.",
            UiHelpers.Muted);
    }

    private bool DrawOutfitsCard()
    {
        // Read, never started. The Glamourer check is built when its own tab is opened, and a
        // home screen that kicked off two hundred file reads to draw a card would be the wrong
        // trade entirely.
        var troubled = designs.TroubledCount();

        if (troubled == 0) return false;

        return DrawCard(Destination.Outfits,
            $"{troubled} Glamourer outfit(s) may not look right",
            "Each of these looks like it was saved against a different collection from the one "
            + "that will actually be live when you wear it.",
            UiHelpers.Warn);
    }

    private bool DrawProblemsCard(AnalysisSnapshot snapshot)
    {
        var count = snapshot.Problems.Count;

        if (count == 0) return false;

        return DrawCard(Destination.Problems,
            $"{count} mod(s) would not read properly",
            "Usually a hand-edited or truncated file. These are left out of every comparison "
            + "rather than guessed at, so they cannot be wrongly called a duplicate.",
            UiHelpers.Bad);
    }

    // ------------------------------------------------------------------ card drawing

    /// <summary>One card: a coloured headline, a sentence, and a button that goes there.</summary>
    private bool DrawCard(Destination where, string headline, string body, Vector4 colour)
    {
        using var id = ImRaii.PushId((int)where);

        UiHelpers.Icon(Dalamud.Interface.FontAwesomeIcon.Circle, colour);
        ImGui.SameLine();
        UiHelpers.TextColoured(colour, headline);

        ImGui.Indent(24);

        // An absolute x, not a width, and short of the right edge so the text clears the button.
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - 140);
        UiHelpers.TextColoured(UiHelpers.Muted, body);
        ImGui.PopTextWrapPos();

        if (ImGui.Button("Take me there")) go(where);

        ImGui.Unindent(24);
        ImGui.Spacing();

        return true;
    }

    /// <summary>A plainer row for the things that are not findings, just places to go.</summary>
    private void DrawLink(Destination where, string label, string body)
    {
        using var id = ImRaii.PushId("link" + (int)where);

        if (ImGui.Button(label, new Vector2(180, 0))) go(where);

        ImGui.SameLine();

        ImGui.PushTextWrapPos(0f);
        UiHelpers.TextColoured(UiHelpers.Muted, body);
        ImGui.PopTextWrapPos();

        ImGui.Spacing();
    }
}
