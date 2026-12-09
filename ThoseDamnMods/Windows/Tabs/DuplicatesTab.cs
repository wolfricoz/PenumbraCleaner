using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Penumbra;

namespace ThoseDamnMods.Windows.Tabs;

/// <summary>Three kinds of copy, each as a card saying what was compared and what it proves.</summary>
//
// The three detectors answer different questions and deserve different amounts of trust, so they are
// never mixed into one list. Identical file sets are a fact about bytes. Superseded versions are a
// claim by the mod's author, read off a label. Redundant-by-coverage is an inference about what one
// mod covers of another, and a path subset does not prove the content matches.
//
// So every card says which of the three it is, what was actually compared, and what that leaves
// unknown. Rows this plugin is not sure about are not pre-selected, however much space they would
// save - the whole feature is worth nothing if it talks somebody into deleting the mod that worked.
public sealed class DuplicatesTab
{
    private readonly AnalysisEngine engine;
    private readonly PenumbraIpc penumbra;

    private string filter = "";
    private bool showInUse = true;

    public DuplicatesTab(AnalysisEngine engine, PenumbraIpc penumbra)
    {
        this.engine = engine;
        this.penumbra = penumbra;
    }

    public void Draw()
    {
        var snapshot = engine.Current;

        if (snapshot is null)
        {
            UiHelpers.TextColoured(UiHelpers.Muted,
                "Nothing scanned yet. Scan the library and this fills in.");
            return;
        }

        UiHelpers.Explainer(
            "Three kinds of copy: the same files twice over, the same mod at two versions, and one "
            + "mod entirely contained in another. Each set names which to keep and says how certain "
            + "the match is — a set marked \"different content\" is never pre-ticked.");

        var report = snapshot.Duplicates;

        DrawSummary(report);

        ImGui.SetNextItemWidth(260);
        ImGui.InputTextWithHint("###dupefilter", "name, author or folder", ref filter, 128);

        ImGui.SameLine();
        ImGui.Checkbox("Include groups holding something switched on", ref showInUse);

        UiHelpers.HelpMarker(
            "A copy that a collection has switched on is still a copy, but acting on it changes "
            + "what that collection loads. Those groups are shown with a warning and never "
            + "pre-selected; this hides them entirely.");

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted, "right-click a mod to open it in Penumbra");

        using var child = ImRaii.Child("###dupebody", Vector2.Zero, false);

        if (!child) return;

        DrawSection(
            $"The same files ({report.Identical.Count})",
            "Byte for byte, across every option of every group, with metadata edits folded in. "
            + "This one is a fact about content rather than a guess from names.",
            report.Identical);

        DrawSection(
            $"Older versions ({report.Superseded.Count})",
            "Matched on name and author, with more than one version among them. Only the labels "
            + "were compared — the files may differ in ways no version number mentions.",
            report.Superseded);

        DrawSection(
            $"Already covered ({report.Redundant.Count})",
            "Switched off everywhere, and every game path they change is also changed by a mod "
            + "that is switched on and changes more besides. Compared by what they touch and by "
            + "file size, so \"covered\" is not the same as \"identical\".",
            report.Redundant);

        if (report.GroupCount == 0)
            UiHelpers.TextColoured(UiHelpers.Good,
                "Nothing looks like a copy of anything else. That is the good answer.");
    }

    // ------------------------------------------------------------------ the summary

    private void DrawSummary(DuplicateReport report)
    {
        if (!Plugin.Config.FindDuplicates)
            UiHelpers.TextColoured(UiHelpers.Warn,
                "Comparing file content is switched off in the settings, so only the two "
                + "detectors that need no reading are shown.");

        ImGui.TextUnformatted(
            $"{report.GroupCount} group(s)  ·  {Format.Bytes(report.ReclaimableBytes)} held by "
            + "copies");

        ImGui.SameLine();

        UiHelpers.TextColoured(UiHelpers.Muted, report.FilesHashed == 0
            ? "·  nothing needed reading"
            : $"·  read {report.FilesHashed} file(s), {Format.Bytes(report.BytesHashed)}");

        if (report.FromCache > 0)
        {
            ImGui.SameLine();
            UiHelpers.TextColoured(UiHelpers.Muted, $"·  {report.FromCache} from the cache");

            UiHelpers.HelpMarker(
                "A mod whose files have not changed since it was last compared is not opened "
                + "again. That is what makes a rescan quick.");
        }

        if (report.Incomplete > 0)
        {
            ImGui.SameLine();
            UiHelpers.TextColoured(UiHelpers.Warn, $"·  {report.Incomplete} left out");

            UiHelpers.HelpMarker(
                "These are mods some of whose files would not read. Not knowing a mod's whole "
                + "file set means it can neither be called a copy of something nor be called the "
                + "thing that already covers something else, so it is excluded from both sides of "
                + "every comparison here. The Problems tab says what went wrong.");
        }

        ImGui.Separator();
    }

    // ------------------------------------------------------------------ the sections

    private void DrawSection(string label, string explanation, List<DuplicateGroup> groups)
    {
        var shown = Visible(groups);

        using var header = ImRaii.TreeNode(label + "###section" + label,
            ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanFullWidth);

        if (!header) return;

        UiHelpers.TextColoured(UiHelpers.Muted, explanation);

        if (shown.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, groups.Count == 0
                ? "    none"
                : $"    {groups.Count} group(s), all hidden by the filter");

            return;
        }

        foreach (var group in shown) DrawGroup(group);
    }

    private List<DuplicateGroup> Visible(List<DuplicateGroup> groups)
    {
        var shown = new List<DuplicateGroup>();

        foreach (var group in groups)
        {
            if (!showInUse && group.TouchesSomethingInUse) continue;
            if (!Matches(group)) continue;

            shown.Add(group);
        }

        return shown;
    }

    private bool Matches(DuplicateGroup group)
    {
        if (filter.Length == 0) return true;

        foreach (var member in group.Members)
            if (Has(member.Name) || Has(member.Author) || Has(member.Directory)) return true;

        return false;

        bool Has(string value) =>
            value.Length > 0 && value.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ one card

    private void DrawGroup(DuplicateGroup group)
    {
        using var card = ImRaii.Child(
            "###group" + group.Kind + group.Members[0].Directory,
            new Vector2(0, ImGui.GetTextLineHeightWithSpacing() * (group.Members.Count + 3.4f)),
            true);

        if (!card) return;

        UiHelpers.TextColoured(UiHelpers.Accent, group.Key);

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted,
            $"·  {group.Members.Count} copies  ·  {Format.Bytes(group.ReclaimableBytes)} in the "
            + "ones not kept");

        if (group.Confidence == ContentConfidence.DifferentContent)
        {
            ImGui.SameLine();
            UiHelpers.TextColoured(UiHelpers.Bad, "·  the files differ");
        }

        UiHelpers.TextColoured(UiHelpers.Muted, group.Why);

        DrawMembers(group);
    }

    private void DrawMembers(DuplicateGroup group)
    {
        const ImGuiTableFlags flags =
            ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings;

        using var table = ImRaii.Table("###members" + group.Members[0].Directory, 7, flags);

        if (!table) return;

        ImGui.TableSetupColumn("##tick", ImGuiTableColumnFlags.WidthFixed, 26);
        ImGui.TableSetupColumn("##keep", ImGuiTableColumnFlags.WidthFixed, 52);
        ImGui.TableSetupColumn("Mod", ImGuiTableColumnFlags.WidthStretch, 2.2f);
        ImGui.TableSetupColumn("Version", ImGuiTableColumnFlags.WidthFixed, 70);
        ImGui.TableSetupColumn("Size", ImGuiTableColumnFlags.WidthFixed, 80);
        ImGui.TableSetupColumn("On in", ImGuiTableColumnFlags.WidthFixed, 56);
        ImGui.TableSetupColumn("Why", ImGuiTableColumnFlags.WidthStretch, 2.6f);

        foreach (var member in group.Members) DrawMember(group, member);
    }

    private void DrawMember(DuplicateGroup group, DuplicateMember member)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();

        if (member.Keeper)
        {
            UiHelpers.TextColoured(UiHelpers.Good, "=");

            if (ImGui.IsItemHovered()) ImGui.SetTooltip("The one being kept.");
        }
        else
        {
            var ticked = member.Selected;

            if (ImGui.Checkbox("###pick" + member.Directory, ref ticked)) member.Selected = ticked;

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(member.EnabledInCount > 0
                    ? "Careful: a collection has this one switched on."
                    : "Nothing has this one switched on.");
        }

        ImGui.TableNextColumn();

        // Which one to keep is a suggestion. Somebody who knows their library may disagree, and
        // the only honest answer is to let them say so rather than argue in a tooltip.
        if (!member.Keeper && ImGui.SmallButton("Keep###keep" + member.Directory))
            Promote(group, member);

        if (!member.Keeper && ImGui.IsItemHovered())
            ImGui.SetTooltip("Keep this one instead, and offer the others.");

        ImGui.TableNextColumn();
        UiHelpers.Cell(member.Name);

        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Tooltip(member));

        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) penumbra.OpenModInPenumbra(member.Directory);

        ImGui.TableNextColumn();
        UiHelpers.Cell(member.Version.Length > 0 ? member.Version : "—");

        ImGui.TableNextColumn();
        UiHelpers.SizeCell(member.SizeOnDisk);

        ImGui.TableNextColumn();

        if (member.EnabledInCount > 0)
            UiHelpers.TextColoured(UiHelpers.Warn, member.EnabledInCount.ToString());
        else
            UiHelpers.TextColoured(UiHelpers.Muted, "—");

        ImGui.TableNextColumn();
        UiHelpers.TextColoured(
            member.Keeper ? UiHelpers.Good : UiHelpers.Muted, member.Note);
    }

    /// <summary>Makes this member the keeper and re-offers the rest.</summary>
    //
    // Re-deciding the selections rather than only moving the marker: the old keeper has just
    // become a candidate, and leaving it unticked while the new one stays ticked would mean the
    // ticks no longer say what they appear to say.
    private static void Promote(DuplicateGroup group, DuplicateMember chosen)
    {
        foreach (var member in group.Members)
        {
            member.Keeper = ReferenceEquals(member, chosen);

            member.Selected = !member.Keeper
                              && member.EnabledInCount == 0
                              && group.Confidence != ContentConfidence.DifferentContent;
        }
    }

    private static string Tooltip(DuplicateMember member)
    {
        var lines = new List<string>
        {
            "folder: " + member.Directory,
            member.Author.Length > 0 ? "by " + member.Author : "no author credited",
            $"{member.FileCount} file(s), {Format.Bytes(member.SizeOnDisk)}",
            "arrived " + Format.Date(member.Added),
        };

        if (member.EnabledInCount > 0)
            lines.Add($"switched on in {member.EnabledInCount} collection(s)");

        lines.Add("right-click to open it in Penumbra");

        return string.Join("\n", lines);
    }
}
