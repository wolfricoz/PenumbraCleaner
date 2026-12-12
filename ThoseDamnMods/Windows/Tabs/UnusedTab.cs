using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Organise;
using ThoseDamnMods.Services.Penumbra;

namespace ThoseDamnMods.Windows.Tabs;

/// <summary>The mods nothing is using, in two tiers, with the reasoning shown.</summary>
//
// Two tiers rather than one list, because they are different kinds of claim. Tier one is a fact
// read straight out of Penumbra: this mod is switched off everywhere. Tier two is a judgement: this
// mod is switched on, but only in a collection that nothing is assigned to, so the game never loads
// it. The second is the one that finds genuinely forgotten mods, and also the one that can be
// wrong - someone between characters has unassigned collections they very much still want.
//
// So every row carries the sentence explaining itself, and tier two is never selected in bulk.
//
// The clean-up lives here rather than in a tab of its own, because this is where the mods are and
// the decision is made by looking at them. It has two steps that are deliberately not one: switch
// off and file away, which is reversible, and delete, which is not and which refuses anything that
// has not been through the first step.
public sealed class UnusedTab
{
    private readonly AnalysisEngine engine;
    private readonly PenumbraIpc penumbra;
    private readonly Cleaner cleaner;
    private readonly Restorer restorer;

    /// <summary>Why the two API facts could not be confirmed, set when a plan is previewed.</summary>
    private string settleTrouble = "";
    private readonly PreviewDiff diff = new();

    private string filter = "";

    /// <summary>The mods ticked for clean-up, by folder name, across both tiers.</summary>
    private readonly HashSet<string> chosen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Typed above five mods, so a large deletion cannot be one keystroke.</summary>
    private string typedCount = "";

    /// <summary>The backups on disk, re-read only when the panel is opened or refreshed.</summary>
    //
    // Reading these means opening every zip in the folder, which is file IO and so has no business
    // happening every frame on the draw thread. Opening the panel is an explicit act; that is when
    // the list is built.
    private List<BackupFacts> backups = [];
    private bool backupsRead;
    private int chosenBackup;
    private readonly HashSet<string> chosenPmps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a restore also puts the mods back where they were switched on.</summary>
    //
    // Defaults to on, because a restore that reinstalls the files and leaves everything switched
    // off is the half of an undo that looks like all of it: Penumbra shows the mod again, and
    // nothing loads. Off is still offered for the case of pulling one mod out of an old backup to
    // look at, where its year-old collection assignments are not wanted.
    private bool switchBackOn = true;

    public UnusedTab(
        AnalysisEngine engine, PenumbraIpc penumbra, Cleaner cleaner, Restorer restorer)
    {
        this.engine = engine;
        this.penumbra = penumbra;
        this.cleaner = cleaner;
        this.restorer = restorer;
    }

    /// <summary>Ticks exactly these mods, replacing whatever was ticked before.</summary>
    //
    // How the ranked "safe to delete" list hands its work over. Replacing rather than adding is
    // deliberate: arriving from that list should show that list's mods and nothing else, so what
    // the next button acts on is what was just read.
    public void Tick(IReadOnlyList<string> directories)
    {
        chosen.Clear();

        foreach (var directory in directories) chosen.Add(directory);

        typedCount = "";
    }

    /// <summary>Forgets the ticks, after a scan that may have changed what they refer to.</summary>
    public void Invalidate()
    {
        chosen.Clear();
        typedCount = "";
        diff.Reset();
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
            "Mods switched on in no collection, and mods switched on only in a collection nothing "
            + "is assigned to. The safe action is the first one: switch them off everywhere and file "
            + "them under _Unused, which one button undoes.");

        if (cleaner.IsApplying)
        {
            DrawApplying();
            return;
        }

        if (cleaner.IsDeleting)
        {
            DrawDeleting();
            return;
        }

        if (cleaner.Plan is not null)
        {
            DrawPreview(snapshot);
            return;
        }

        DrawSummary(snapshot);
        DrawCollections(snapshot);

        ImGui.SetNextItemWidth(260);
        ImGui.InputTextWithHint("###unusedfilter", "name, author or folder", ref filter, 128);

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted, "right-click a mod to open it in Penumbra");

        var disabled = Collect(snapshot, UnusedTier.DisabledEverywhere);
        var idle = Collect(snapshot, UnusedTier.OnlyInUnassigned);

        DrawTier(
            $"Switched off everywhere ({disabled.Count}, {Format.Bytes(Size(disabled))})",
            "Penumbra reports these as not enabled in a single collection. That is a fact, not a guess.",
            "disabled",
            disabled,
            snapshot);

        DrawTier(
            $"On, but only where nothing uses it ({idle.Count}, {Format.Bytes(Size(idle))})",
            "Enabled, but only in collections that are not assigned to any character, to the "
            + "interface, or inherited by one that is. The game never loads these — though an "
            + "unassigned collection may simply be one you are between characters on.",
            "idle",
            idle,
            snapshot);

        DrawCleanup(snapshot, disabled, idle);
        DrawJunk(snapshot);
        DrawFootnote();
    }

    // ------------------------------------------------------------------ the clean-up

    /// <summary>
    /// What happens to the ticked mods, in two steps that are not one step.
    /// </summary>
    //
    // Filing away is offered plainly, because it is reversible: the mods stay on disk, the layout
    // is snapshotted, and what each was switched on in is written down first. Deleting is behind a
    // collapsing header, a Ctrl-held button, and above five mods the count typed out - not because
    // a person cannot be trusted, but because this is the one action in the plugin that cannot be
    // taken back, and it should feel like it.
    private void DrawCleanup(
        AnalysisSnapshot snapshot, List<ModRecord> disabled, List<ModRecord> idle)
    {
        UiHelpers.SectionHeader($"Clean up ({chosen.Count} ticked)");

        DrawTheTwoSteps(snapshot);

        if (chosen.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted,
                "Tick mods above to clean them up. Nothing is deleted by this: they are switched "
                + $"off everywhere and filed under \"{Plugin.Config.UnusedPrefix}/\", which one "
                + "click puts back.");

            if (disabled.Count > 0 && ImGui.Button("Tick everything switched off everywhere"))
                foreach (var mod in disabled)
                    chosen.Add(mod.Directory);

            if (idle.Count > 0)
            {
                ImGui.SameLine();
                UiHelpers.TextColoured(UiHelpers.Muted,
                    "— the second tier is never ticked in bulk, on purpose");
            }

            return;
        }

        if (ImGui.Button("Untick everything")) chosen.Clear();

        ImGui.SameLine();

        // Not gated on the two API facts, because previewing is what settles them and a gate here
        // would have been a deadlock. Nothing is sent by pressing this; the plan carries whatever
        // could not be established, and the warning below says so in words.
        if (ImGui.Button($"Switch off and file under \"{Plugin.Config.UnusedPrefix}/\""))
        {
            (_, settleTrouble) = cleaner.Settle(snapshot);

            cleaner.Preview(CleanupPlanner.File(snapshot.Mods, chosen, BuildOptions(snapshot)));
        }

        ImGui.SameLine();

        if (ImGui.Button("Take back out of the unused folder"))
            cleaner.Preview(CleanupPlanner.Unfile(snapshot.Mods, chosen, BuildOptions(snapshot)));

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Strips the prefix off the ticked mods, putting them back where they "
                           + "were. This does not switch anything on again.");

        if (settleTrouble.Length > 0) UiHelpers.TextColoured(UiHelpers.Warn, settleTrouble);

        if (cleaner.LastResult.Length > 0)
            UiHelpers.TextColoured(
                cleaner.LastWasTrouble ? UiHelpers.Warn : UiHelpers.Good, cleaner.LastResult);

        DrawDeletion(snapshot);
        DrawRestore();
    }

    // ------------------------------------------------------------------ putting one back

    /// <summary>
    /// The other half of the backup: taking a mod out of a zip and giving it back to Penumbra.
    /// </summary>
    //
    // Until this existed, a backup was only half a promise. The zip was written and verified, and
    // then undoing a deletion meant finding the right .pmp among forty in a file manager and
    // importing it by hand - a lot of steps for someone who has just realised they deleted the
    // wrong thing. Penumbra accepts a .pmp path over IPC, so the plugin can do all of it.
    //
    // Nothing here writes to a backup or removes one. A zip this plugin could quietly modify would
    // not be a backup, and they are small enough to keep for as long as the disk allows.
    private void DrawRestore()
    {
        using var header = ImRaii.TreeNode("Put a mod back###tdmdrestore");

        if (!header) return;

        if (!backupsRead) Refresh();

        ImGui.Spacing();

        if (UiHelpers.IconButton(FontAwesomeIcon.Sync, "rescanbackups",
                "Read the backup folder again"))
            Refresh();

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted, BackupFolder());

        if (backups.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted,
                "No backup zips in that folder yet. One is written every time mods are deleted.");
            return;
        }

        var labels = new string[backups.Count];

        for (var i = 0; i < backups.Count; i++)
        {
            var backup = backups[i];
            var when = backup.TakenAt is { } at ? $"{at.ToLocalTime():d MMM yyyy, HH:mm}" : "undated";

            labels[i] = backup.Usable
                ? $"{when} — {backup.RestorableCount} mod(s), {Format.Bytes(backup.Bytes)}"
                : $"{when} — {backup.FileName}: {backup.Problem}";
        }

        if (chosenBackup >= backups.Count) chosenBackup = 0;

        ImGui.SetNextItemWidth(420);

        if (ImGui.Combo("###backup", ref chosenBackup, labels, labels.Length))
            chosenPmps.Clear();

        var chosenFacts = backups[chosenBackup];

        if (!chosenFacts.Usable)
        {
            UiHelpers.TextColoured(UiHelpers.Bad, chosenFacts.Problem + ".");
            return;
        }

        if (chosenFacts.WithoutManifest)
            UiHelpers.TextColoured(UiHelpers.Muted,
                "This zip has no manifest from this plugin, so the rows are named after the files "
                + "inside it. They import just the same.");

        DrawRestoreRows(chosenFacts);
        DrawRestoreButton(chosenFacts);
        DrawRestoreProgress();
    }

    private void Refresh()
    {
        backups = Services.Disk.BackupReader.All(BackupFolder());
        backupsRead = true;
        chosenBackup = 0;
        chosenPmps.Clear();
    }

    private void DrawRestoreRows(BackupFacts backup)
    {
        ImGui.Spacing();

        if (ImGui.SmallButton("All###restoreall"))
            foreach (var mod in backup.Mods)
                if (mod.BackedUp && mod.Present) chosenPmps.Add(mod.Pmp);

        ImGui.SameLine();

        if (ImGui.SmallButton("None###restorenone")) chosenPmps.Clear();

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted, $"{chosenPmps.Count} ticked");

        const ImGuiTableFlags flags =
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.SizingStretchProp;

        using var table = ImRaii.Table("###backupmods", 6, flags, new Vector2(0, 220));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("###tick", ImGuiTableColumnFlags.WidthFixed, 26f);
        ImGui.TableSetupColumn("Mod", ImGuiTableColumnFlags.WidthStretch, 2.4f);
        ImGui.TableSetupColumn("Author", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("Was filed under", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("Was switched on in", ImGuiTableColumnFlags.WidthStretch, 1.8f);
        ImGui.TableSetupColumn("Size", ImGuiTableColumnFlags.WidthStretch, 0.7f);
        ImGui.TableHeadersRow();

        foreach (var mod in backup.Mods)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();

            var restorable = mod.BackedUp && mod.Present;

            using (ImRaii.Disabled(!restorable))
            {
                var ticked = chosenPmps.Contains(mod.Pmp);

                if (ImGui.Checkbox($"###pick{mod.Pmp}", ref ticked))
                {
                    if (ticked) chosenPmps.Add(mod.Pmp);
                    else chosenPmps.Remove(mod.Pmp);
                }
            }

            ImGui.TableNextColumn();

            if (restorable) UiHelpers.Cell(mod.Name);
            else UiHelpers.TextColoured(UiHelpers.Muted, mod.Name);

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(restorable
                    ? $"folder: {(mod.Directory.Length > 0 ? mod.Directory : "decided on import")}"
                      + $"\nfile in the zip: {mod.Pmp}"
                    : mod.BackedUp
                        ? "the manifest lists this mod but its file is not in the zip"
                        : "the backup could not pack this mod, so it was never deleted either");

            ImGui.TableNextColumn();
            UiHelpers.Cell(mod.Author);

            ImGui.TableNextColumn();
            UiHelpers.Cell(mod.SortPath.Length > 0 ? mod.SortPath : "(not filed)");

            ImGui.TableNextColumn();
            DrawWasOnIn(mod);

            ImGui.TableNextColumn();
            UiHelpers.SizeCell(mod.Bytes);
        }
    }

    /// <summary>Where this mod used to be switched on, as far as the backup knows.</summary>
    //
    // Three states worth telling apart, and the middle one is the reason this column exists: a
    // mod with no record cannot be put back to use, and finding that out after pressing the
    // button would be too late to do anything about.
    private static void DrawWasOnIn(BackedUpMod mod)
    {
        if (mod.EnabledIn.Count > 0)
        {
            var labels = new List<string>(mod.EnabledIn.Count);

            foreach (var collection in mod.EnabledIn) labels.Add(collection.Label);

            var joined = string.Join(", ", labels);

            UiHelpers.Cell(joined);

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Switched back on here if you tick the box below.\n" + joined);

            return;
        }

        UiHelpers.TextColoured(UiHelpers.Muted, "not recorded");

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(
                "This backup does not say where the mod was switched on. Either it was on in "
                + "nothing, or it was filed away by hand in Penumbra, or the backup predates "
                + "this being recorded. It will come back switched off, and you can put it where "
                + "you want it.");
    }

    /// <summary>The choice of whether a restore also puts the assignments back.</summary>
    private void DrawSwitchBackOn(BackupFacts backup)
    {
        var recorded = 0;
        var ticked = 0;

        foreach (var mod in backup.Mods)
        {
            if (mod.EnabledIn.Count == 0) continue;

            recorded++;

            if (chosenPmps.Contains(mod.Pmp)) ticked++;
        }

        // Nothing to offer when no row in this zip has a record. Drawn as a sentence instead, so
        // that the absence is stated rather than left as a missing control.
        if (recorded == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted,
                "This backup has no record of where these mods were switched on, so they will "
                + "come back switched off. Backups taken from now on carry that record.");

            return;
        }

        ImGui.Checkbox("Switch them back on where they were", ref switchBackOn);

        UiHelpers.HelpMarker(
            "The backup wrote down which collections each mod was switched on in before it was "
            + "filed away. With this ticked, each mod is imported first and then switched back on "
            + "in those collections — a second pass, because Penumbra has to have finished "
            + "reading the mod before it can be switched on in anything.\n\n"
            + "A collection that has since been deleted is reported and skipped; the mod's other "
            + "assignments still go back. Nothing is switched on in a collection the record does "
            + "not name.");

        ImGui.SameLine();

        if (!switchBackOn)
            UiHelpers.TextColoured(UiHelpers.Muted,
                "— they will come back switched off, for you to place yourself.");
        else if (ticked > 0)
            UiHelpers.TextColoured(UiHelpers.Good,
                $"— {ticked} of the ticked mods know where they belong.");
        else
            UiHelpers.TextColoured(UiHelpers.Muted,
                $"— {recorded} mod(s) in this zip have a record; none is ticked yet.");

        // The dry run holds the switching as well as the importing, and saying so here saves
        // somebody wondering why a restore reported success and changed nothing.
        if (Plugin.Config.DryRun)
            UiHelpers.TextColoured(UiHelpers.Warn,
                "The dry run is on, so neither the import nor the switching will be sent.");

        if (Plugin.Config.TrySetModMeaning == TrySetModMeaning.Unknown)
            UiHelpers.TextColoured(UiHelpers.Warn,
                "Switching mods on is still read-only until the API check has run, so the mods "
                + "will import but stay off. A scan settles that by itself.");
    }

    private void DrawRestoreButton(BackupFacts backup)
    {
        ImGui.Spacing();

        UiHelpers.TextColoured(UiHelpers.Muted,
            "Penumbra does the importing, exactly as if you had dropped the .pmp on its window. "
            + "Nothing is taken out of the zip permanently and the backup is left untouched.");

        if (backup.ModRoot.Length > 0
            && !string.Equals(backup.ModRoot, engine.Current?.ModRoot ?? "",
                StringComparison.OrdinalIgnoreCase))
            UiHelpers.TextColoured(UiHelpers.Warn,
                $"This backup was taken of {backup.ModRoot}, which is not your mod folder now. "
                + "The mods will still import; they will just land in the current one.");

        DrawSwitchBackOn(backup);

        using (ImRaii.Disabled(chosenPmps.Count == 0 || restorer.IsRestoring))
        {
            if (ImGui.Button($"Put {chosenPmps.Count} mod(s) back###dorestore"))
                restorer.Start(backup, chosenPmps, switchBackOn);
        }

        if (Plugin.Config.DryRun)
        {
            ImGui.SameLine();
            UiHelpers.TextColoured(UiHelpers.Warn,
                "the dry run is on, so this will report rather than import");
        }
    }

    private void DrawRestoreProgress()
    {
        if (restorer.IsRestoring)
        {
            var fraction = restorer.Total > 0 ? (float)restorer.Done / restorer.Total : 0f;

            ImGui.ProgressBar(fraction, new Vector2(280, 0),
                $"{restorer.Done}/{restorer.Total}");

            ImGui.SameLine();

            if (ImGui.Button("Stop###stoprestore")) restorer.Cancel();

            return;
        }

        if (restorer.LastResult.Length == 0) return;

        UiHelpers.TextColoured(
            restorer.LastWasTrouble ? UiHelpers.Warn : UiHelpers.Good, restorer.LastResult);

        foreach (var outcome in restorer.Outcomes)
        {
            if (outcome.Ok) continue;

            UiHelpers.TextColoured(UiHelpers.Warn,
                $"    {outcome.Name}: {outcome.Why}");
        }
    }

    /// <summary>
    /// Says that deleting is two steps, which of them you are on, and what to press.
    /// </summary>
    //
    // Added because "it is very unclear how to delete" was the first thing said about this tab,
    // and the complaint was fair. Everything needed was on screen - a tick column, a file-away
    // button, and a collapsed header further down holding the real one - but nothing anywhere
    // said those were stages of one job, or that the second refuses every mod that has not been
    // through the first. Someone who ticked a mod and went looking for Delete found a button that
    // would not light up and no sentence explaining why.
    //
    // So the shape of the job is stated before the controls for it, with live counts, and the
    // last line names the single next thing to press.
    private void DrawTheTwoSteps(AnalysisSnapshot snapshot)
    {
        var options = BuildOptions(snapshot);

        var ready = CleanupPlanner.Tickets(
            snapshot.Mods, chosen, options, snapshot.TakenAt.ToUnixTimeMilliseconds()).Count;

        var prefix = Plugin.Config.UnusedPrefix;

        UiHelpers.TextColoured(UiHelpers.Muted, "Getting rid of a mod is two steps, in order:");

        ImGui.Indent(12);

        Step(1, chosen.Count > 0, "Put it aside",
            $"switches it off in every collection and files it under \"{prefix}/\". "
            + "It stays on your disk, and one button puts it back.");

        Step(2, ready > 0, "Delete it for good",
            $"only offered for mods already put aside. Everything is packed into a backup zip "
            + "first, and a mod the backup cannot account for is not deleted. There is no undo.");

        ImGui.Unindent(12);

        ImGui.Spacing();

        // The one line that answers "so what do I press". Written as an instruction rather than a
        // status, because a status is what the rest of the tab already is.
        if (chosen.Count == 0)
            UiHelpers.TextColoured(UiHelpers.Accent,
                "Next: tick the mods you want gone, in the table above.");
        else if (ready == 0)
            UiHelpers.TextColoured(UiHelpers.Accent,
                $"Next: press \"Switch off and file under \\\"{prefix}/\\\"\" below. "
                + $"None of your {chosen.Count} ticked mod(s) has been put aside yet, so there is "
                + "nothing to delete.");
        else if (ready == chosen.Count)
            UiHelpers.TextColoured(UiHelpers.Accent,
                $"Next: all {ready} ticked mod(s) are already put aside, so \"Permanent "
                + "deletion\" below will act on them.");
        else
            UiHelpers.TextColoured(UiHelpers.Accent,
                $"Next: {ready} of your {chosen.Count} ticked mod(s) are put aside and can be "
                + $"deleted; the other {chosen.Count - ready} still need step one.");

        ImGui.Spacing();
    }

    /// <summary>One numbered step, ticked off when the selection has reached it.</summary>
    private static void Step(int number, bool reached, string title, string detail)
    {
        UiHelpers.Icon(
            reached ? FontAwesomeIcon.CheckCircle : FontAwesomeIcon.Circle,
            reached ? UiHelpers.Good : UiHelpers.Muted);

        ImGui.SameLine();

        UiHelpers.TextColoured(reached ? UiHelpers.Good : UiHelpers.Muted, $"{number}. {title}");

        ImGui.SameLine();

        ImGui.PushTextWrapPos(0f);
        UiHelpers.TextColoured(UiHelpers.Muted, "— " + detail);
        ImGui.PopTextWrapPos();
    }

    /// <summary>
    /// The only thing in this plugin with no undo.
    /// </summary>
    //
    // Three gates, each doing something the others do not. The guards refuse anything not already
    // switched off and already filed away, so deleting is structurally step two. The Ctrl-held
    // button stops a misclick. The typed count above five stops a moment of confidence turning
    // into forty folders gone - and makes the number itself something the user has to look at.
    private void DrawDeletion(AnalysisSnapshot snapshot)
    {
        using var header = ImRaii.TreeNode(
            "Step 2: delete for good###tdmddelete", ImGuiTreeNodeFlags.DefaultOpen);

        if (!header) return;

        var options = BuildOptions(snapshot);
        var tickets = CleanupPlanner.Tickets(
            snapshot.Mods, chosen, options, snapshot.TakenAt.ToUnixTimeMilliseconds());

        var why = CleanupPlanner.WhyNotDeletable(snapshot.Mods, chosen, options);

        UiHelpers.TextColoured(UiHelpers.Muted,
            "This removes the mod's folder from your disk. Penumbra does it, not this plugin, and "
            + "Penumbra has no undo for it. Only mods already switched off everywhere and already "
            + $"filed under \"{Plugin.Config.UnusedPrefix}/\" can be deleted at all.");

        UiHelpers.TextColoured(UiHelpers.Good,
            "Every mod is packed into a .pmp first, and all of them into one zip, before anything "
            + "is removed. Each .pmp is opened again to prove it is really in there, and a mod the "
            + "backup could not account for is not deleted. To put one back, use \"Put a mod "
            + "back\" below: it takes the .pmp out of the zip for you and hands it to Penumbra.");

        UiHelpers.TextColoured(UiHelpers.Good,
            "The zip also records which collections each mod was switched on in before you filed "
            + "it away, so putting it back can switch it on again where it was. Backup zips are "
            + "never cleaned up by this plugin — they hold the only copy of what you deleted.");

        UiHelpers.TextColoured(UiHelpers.Muted, "    the zip goes in " + BackupFolder());

        if (tickets.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, chosen.Count == 0
                ? "Nothing is ticked."
                : "None of the ticked mods has been through both steps yet.");

            foreach (var reason in why) UiHelpers.TextColoured(UiHelpers.Muted, "    " + reason);

            return;
        }

        long bytes = 0;

        foreach (var ticket in tickets)
            foreach (var mod in snapshot.Mods)
                if (string.Equals(mod.Directory, ticket.Directory, StringComparison.OrdinalIgnoreCase))
                    bytes += mod.Disk.SizeOnDisk;

        UiHelpers.TextColoured(UiHelpers.Warn,
            $"{tickets.Count} mod(s) are eligible, holding {Format.Bytes(bytes)}.");

        DrawRecoverability(snapshot, tickets);

        if (why.Count > 0)
        {
            UiHelpers.TextColoured(UiHelpers.Muted,
                $"{why.Count} of the ticked mods are not, and will be left alone:");

            foreach (var reason in why) UiHelpers.TextColoured(UiHelpers.Muted, "    " + reason);
        }

        // Above five, the count has to be typed. A person deleting two mods knows which two; a
        // person deleting forty should have to write down that it is forty.
        var needsTyping = tickets.Count > 5;
        var typed = !needsTyping
                    || (int.TryParse(typedCount, out var number) && number == tickets.Count);

        if (needsTyping)
        {
            ImGui.SetNextItemWidth(80);
            ImGui.InputTextWithHint("###typedcount", tickets.Count.ToString(), ref typedCount, 8);

            ImGui.SameLine();
            UiHelpers.TextColoured(typed ? UiHelpers.Good : UiHelpers.Muted,
                typed
                    ? "— that is the number. The button is live."
                    : $"— type {tickets.Count} to confirm you mean all of them.");
        }

        using (ImRaii.Disabled(!typed))
        {
            if (UiHelpers.DangerTextButton(
                    $"Delete {tickets.Count} mod(s) permanently",
                    $"permanently delete {tickets.Count} mod(s), {Format.Bytes(bytes)}"))
            {
                cleaner.Delete(tickets, snapshot.Mods, snapshot.ModRoot,
                    snapshot.TakenAt.ToUnixTimeMilliseconds());

                chosen.Clear();
                typedCount = "";
            }
        }
    }

    /// <summary>Where a backup would be written, spelled out before the button is pressed.</summary>
    private static string BackupFolder() =>
        Plugin.Config.BackupDirectory.Length > 0
            ? Plugin.Config.BackupDirectory
            : System.IO.Path.Combine(Svc.PluginInterface.ConfigDirectory.FullName, "backups");

    // ------------------------------------------------------------------ the preview

    private void DrawPreview(AnalysisSnapshot snapshot)
    {
        var plan = cleaner.Plan;

        if (plan is null) return;

        UiHelpers.SectionHeader(plan.Unavailable.Length > 0
            ? "This cannot be applied"
            : "Preview: " + plan.Moves.Label);

        if (plan.Unavailable.Length > 0)
        {
            UiHelpers.TextColoured(UiHelpers.Bad, plan.Unavailable);

            if (ImGui.Button("Back")) cleaner.Discard();

            return;
        }

        if (plan.DisableCount > 0)
            UiHelpers.TextColoured(UiHelpers.Warn,
                $"{plan.DisableCount} collection setting(s) will be switched off before anything "
                + "is moved. What each mod was switched on in is written down first.");

        diff.Draw(plan.Moves, editable: true);

        ImGui.Separator();

        if (ImGui.Button(Plugin.Config.DryRun ? "Apply (dry run)" : "Apply"))
            cleaner.Apply(snapshot, snapshot.ModRoot);

        ImGui.SameLine();

        if (ImGui.Button("Discard this preview")) cleaner.Discard();

        ImGui.SameLine();

        if (Plugin.Config.DryRun)
            UiHelpers.TextColoured(UiHelpers.Good,
                "Dry run is on: every switch and every move goes to the log instead of to Penumbra.");
        else
            UiHelpers.TextColoured(UiHelpers.Muted,
                $"{plan.Moves.SelectedCount} mod(s) will be filed away. Nothing is deleted.");
    }

    /// <summary>What a running deletion looks like, which is the whole reason it has a tick.</summary>
    //
    // Both phases get a bar, because they are nothing alike in length. The packing is every byte
    // of every mod through a compressor at about 90 MB/s and is where essentially all the time
    // goes; the sending afterwards is one call per mod and is over in moments. A single bar would
    // sit at the start for the better part of an hour and then leap to the end.
    private void DrawDeleting()
    {
        var packing = cleaner.IsPacking;

        if (ImGui.Button("Stop###stopdelete")) cleaner.Cancel();

        ImGui.SameLine();

        UiHelpers.TextColoured(UiHelpers.Good, packing
            ? "Nothing has been deleted yet — stopping now leaves everything exactly as it is."
            : "The backup is written and checked; stopping now leaves the rest of the mods alone.");

        ImGui.Spacing();

        var (packed, toPack) = cleaner.PackProgress;
        var (sent, toSend) = cleaner.DeleteProgress;

        UiHelpers.TextColoured(packing ? UiHelpers.Warn : UiHelpers.Good, "1. Packing the backup");

        ImGui.SameLine();

        ImGui.ProgressBar(
            toPack > 0 ? (float)packed / toPack : 0f, new Vector2(280, 0), $"{packed}/{toPack}");

        if (packing)
        {
            ImGui.SameLine();
            UiHelpers.TextColoured(UiHelpers.Muted, "compressing — this is the slow part");
        }

        UiHelpers.TextColoured(packing ? UiHelpers.Muted : UiHelpers.Warn, "2. Deleting");

        ImGui.SameLine();

        ImGui.ProgressBar(
            toSend > 0 ? (float)sent / toSend : 0f, new Vector2(280, 0), $"{sent}/{toSend}");

        ImGui.Spacing();

        // The honest expectation, in the units the user can check against the bar above.
        UiHelpers.TextColoured(UiHelpers.Muted, packing
            ? "Every file of every mod is compressed into the backup before anything is removed, "
              + "which on a large selection is minutes rather than seconds. The game keeps "
              + "running; you can close this window and carry on."
            : "Almost done.");
    }

    private void DrawApplying()
    {
        if (ImGui.Button("Cancel")) cleaner.Cancel();

        ImGui.SameLine();

        var fraction = cleaner.Total > 0 ? (float)cleaner.Done / cleaner.Total : 0f;

        ImGui.ProgressBar(fraction, new Vector2(280, 0), $"{cleaner.Done}/{cleaner.Total}");

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted, "switching off and filing away, a few per frame");
    }

    /// <summary>Says how many of the mods about to go could ever be got back.</summary>
    //
    // Drawn right above the delete button because it is the part of a deletion that cannot be
    // undone by the backup. A mod with a website in its meta.json is a browser tab away even if
    // every copy here is lost; a mod with no website and no author is on this disk and nowhere
    // else that anything in the library knows about. Those deserve to be named one by one, and the
    // rest deserve not to be made to look equally final.
    private static void DrawRecoverability(
        AnalysisSnapshot snapshot, IReadOnlyList<DeleteTicket> tickets)
    {
        var byDirectory = new Dictionary<string, ModRecord>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in snapshot.Mods) byDirectory[mod.Directory] = mod;

        var gone = new List<ModRecord>();
        var findable = 0;
        var linked = 0;

        foreach (var ticket in tickets)
        {
            if (!byDirectory.TryGetValue(ticket.Directory, out var mod)) continue;

            switch (mod.Provenance.Recoverability)
            {
                case Recoverability.Gone: gone.Add(mod); break;
                case Recoverability.Findable: findable++; break;
                default: linked++; break;
            }
        }

        if (linked > 0)
            UiHelpers.TextColoured(UiHelpers.Muted,
                $"    {linked} of them record a website, so they can be downloaded again.");

        if (findable > 0)
            UiHelpers.TextColoured(UiHelpers.Muted,
                $"    {findable} record no website but do name an author to search for.");

        if (gone.Count == 0) return;

        UiHelpers.TextColoured(UiHelpers.Bad,
            $"    {gone.Count} record neither a website nor an author. Nothing in your library "
            + "says where those came from, so the copy in the backup zip will be the only one "
            + "left anywhere:");

        var shown = 0;

        foreach (var mod in gone)
        {
            if (shown++ >= 10)
            {
                UiHelpers.TextColoured(UiHelpers.Bad,
                    $"        …and {gone.Count - 10} more");
                break;
            }

            UiHelpers.TextColoured(UiHelpers.Bad, "        " + mod.Name);
        }
    }

    /// <summary>The clean-up rules, including every mod it is not allowed to offer.</summary>
    //
    // Takes the snapshot because the protected set is not just a config list any more: a mod
    // starred in Penumbra is protected too, and the stars live on the records.
    private static CleanupPlanner.Options BuildOptions(AnalysisSnapshot snapshot) => new()
    {
        UnusedPrefix = Plugin.Config.UnusedPrefix,
        Protected = Protection.Set(
            Plugin.Config.ProtectedMods, snapshot.Mods, Plugin.Config.ProtectFavourites),
        ArgumentOrderConfirmed = Plugin.Config.SetModPathArgOrderConfirmed,
        Meaning = Plugin.Config.TrySetModMeaning,
        ProtectedFolders = new HashSet<string>(
            Plugin.Config.ProtectedFolders, StringComparer.OrdinalIgnoreCase),
    };

    // ------------------------------------------------------------------ summary

    private static void DrawSummary(AnalysisSnapshot snapshot)
    {
        var usage = snapshot.Usage;

        ImGui.TextUnformatted($"{usage.Used} in service");
        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted, "·");
        ImGui.SameLine();

        if (usage.NotInService == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Good, "everything else too — nothing is going unused.");
            return;
        }

        UiHelpers.TextColoured(UiHelpers.Warn,
            $"{usage.NotInService} not in service, holding {Format.Bytes(usage.ReclaimableBytes)}");

        if (!snapshot.CollectionFiles.Read)
        {
            UiHelpers.TextColoured(UiHelpers.Warn,
                "Penumbra's collection files could not be read, so the second tier is empty: "
                + snapshot.CollectionFiles.Note);

            UiHelpers.HelpMarker(
                "Penumbra's API does not say which collections are assigned to anybody, so that "
                + "has to come from its own files on disk. Without them, a mod enabled in a "
                + "collection nothing uses still counts as in service — which is the safe way "
                + "round to be wrong.");
        }
    }

    /// <summary>
    /// Which collections the game loads, which it ignores, and why.
    ///
    /// Collapsed by default but worth having: the whole second tier rests on this reading, and the
    /// fastest way to see it is wrong is to look at a collection listed as unassigned and know that
    /// it is not.
    /// </summary>
    private static void DrawCollections(AnalysisSnapshot snapshot)
    {
        var layout = snapshot.CollectionFiles;

        if (!layout.Read) return;

        var assigned = 0;

        foreach (var use in snapshot.CollectionReach.Values)
            if (use is CollectionUse.Assigned or CollectionUse.InheritedByAssigned) assigned++;

        var label = $"Collections: {assigned} of {snapshot.CollectionReach.Count} are in use";

        if (!ImGui.CollapsingHeader(label + "###unusedcollections")) return;

        const ImGuiTableFlags flags =
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp;

        using var table = ImRaii.Table("###reach", 4, flags);
        if (!table) return;

        ImGui.TableSetupColumn("Collection", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("In use", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("Mods on", ImGuiTableColumnFlags.WidthStretch, 0.7f);
        ImGui.TableSetupColumn("Inherits from", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableHeadersRow();

        foreach (var pair in Ordered(snapshot))
        {
            var use = snapshot.CollectionReach.GetValueOrDefault(pair.Key, CollectionUse.Unassigned);

            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Name(snapshot, pair.Key));

            ImGui.TableNextColumn();

            var (colour, text) = use switch
            {
                CollectionUse.Assigned => (UiHelpers.Good, "assigned"),
                CollectionUse.InheritedByAssigned => (UiHelpers.Good, "inherited by one"),
                CollectionUse.SelectedInPenumbra => (UiHelpers.Warn, "open in Penumbra"),
                _ => (UiHelpers.Muted, "nothing uses it"),
            };

            UiHelpers.TextColoured(colour, text);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(pair.Value.EnabledMods.Count.ToString());

            ImGui.TableNextColumn();

            if (pair.Value.Inherits.Count == 0)
            {
                UiHelpers.TextColoured(UiHelpers.Muted, "—");
                continue;
            }

            var parents = new List<string>(pair.Value.Inherits.Count);

            foreach (var parent in pair.Value.Inherits) parents.Add(Name(snapshot, parent));

            ImGui.TextUnformatted(string.Join(", ", parents));
        }
    }

    private static List<KeyValuePair<Guid, CollectionFileFacts>> Ordered(AnalysisSnapshot snapshot)
    {
        var list = new List<KeyValuePair<Guid, CollectionFileFacts>>(snapshot.CollectionFiles.Collections);

        list.Sort((a, b) => string.Compare(
            Name(snapshot, a.Key), Name(snapshot, b.Key), StringComparison.OrdinalIgnoreCase));

        return list;
    }

    /// <summary>Penumbra's own name for a collection, falling back to what the file said.</summary>
    private static string Name(AnalysisSnapshot snapshot, Guid id)
    {
        if (snapshot.Collections.TryGetValue(id, out var fromIpc) && fromIpc.Length > 0)
            return fromIpc;

        if (snapshot.CollectionFiles.Collections.TryGetValue(id, out var facts)
            && facts.Name.Length > 0)
            return facts.Name;

        return id.ToString()[..8];
    }

    // ------------------------------------------------------------------ tiers

    private List<ModRecord> Collect(AnalysisSnapshot snapshot, UnusedTier tier)
    {
        var result = new List<ModRecord>();

        foreach (var mod in snapshot.Mods)
        {
            if (mod.Usage != tier) continue;
            if (!Matches(mod)) continue;

            result.Add(mod);
        }

        // Largest first: the reason anybody opens this tab is to get space back, and a hundred
        // tiny mods matter less than one forgotten four-gigabyte texture pack.
        result.Sort((a, b) => b.Disk.SizeOnDisk.CompareTo(a.Disk.SizeOnDisk));

        return result;
    }

    private bool Matches(ModRecord mod)
    {
        if (filter.Length == 0) return true;

        return Has(mod.Name) || Has(mod.Author) || Has(mod.Directory);

        bool Has(string value) =>
            value.Length > 0 && value.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private static long Size(List<ModRecord> mods)
    {
        long total = 0;

        foreach (var mod in mods) total += mod.Disk.SizeOnDisk;

        return total;
    }

    private void DrawTier(
        string header,
        string explanation,
        string id,
        List<ModRecord> mods,
        AnalysisSnapshot snapshot)
    {
        UiHelpers.SectionHeader(header);

        UiHelpers.TextColoured(UiHelpers.Muted, explanation);

        if (mods.Count == 0)
        {
            UiHelpers.TextColoured(UiHelpers.Good, filter.Length > 0
                ? "Nothing here matches that filter."
                : "Nothing in this tier.");

            return;
        }

        ImGui.Spacing();

        const ImGuiTableFlags flags =
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;

        // Tall enough to be worth scrolling, short enough that the second tier is still reachable
        // without hunting for it.
        var height = Math.Min(mods.Count + 2, 14) * ImGui.GetTextLineHeightWithSpacing();

        using var table = ImRaii.Table("###tier" + id, 7, flags, new Vector2(0, height));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("##tick", ImGuiTableColumnFlags.WidthFixed, 26);
        ImGui.TableSetupColumn("Mod", ImGuiTableColumnFlags.WidthStretch, 2.2f);
        ImGui.TableSetupColumn("Author", ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Added", ImGuiTableColumnFlags.WidthStretch, 0.9f);
        ImGui.TableSetupColumn("Size", ImGuiTableColumnFlags.WidthStretch, 0.6f);
        ImGui.TableSetupColumn("Why", ImGuiTableColumnFlags.WidthStretch, 2.6f);
        ImGui.TableHeadersRow();

        var clipper = new ImGuiListClipper();
        clipper.Begin(mods.Count, ImGui.GetTextLineHeightWithSpacing());

        while (clipper.Step())
            for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                DrawRow(mods[i], snapshot);

        clipper.End();
    }

    private void DrawRow(ModRecord mod, AnalysisSnapshot snapshot)
    {
        ImGui.TableNextRow();

        ImGui.TableNextColumn();

        var ticked = chosen.Contains(mod.Directory);

        if (ImGui.Checkbox("###pick" + mod.Directory, ref ticked))
        {
            if (ticked) chosen.Add(mod.Directory);
            else chosen.Remove(mod.Directory);
        }

        ImGui.TableNextColumn();
        ImGui.TextUnformatted(mod.Name);

        if (ImGui.IsItemHovered()) DrawTooltip(mod, snapshot);

        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) penumbra.OpenModInPenumbra(mod.Directory);

        ImGui.TableNextColumn();
        UiHelpers.Cell(mod.Author);

        ImGui.TableNextColumn();
        UiHelpers.Cell(Categoriser.Label(mod.Category));

        ImGui.TableNextColumn();

        if (mod.Added is null) UiHelpers.TextColoured(UiHelpers.Muted, "—");
        else ImGui.TextUnformatted(Format.Ago(mod.Added));

        ImGui.TableNextColumn();
        UiHelpers.SizeCell(mod.Disk.SizeOnDisk);

        ImGui.TableNextColumn();
        UiHelpers.TextColoured(UiHelpers.Muted, mod.UsageReason);
    }

    private static void DrawTooltip(ModRecord mod, AnalysisSnapshot snapshot)
    {
        using var tooltip = ImRaii.Tooltip();

        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 30f);

        ImGui.TextUnformatted(mod.Name);
        UiHelpers.TextColoured(UiHelpers.Muted, "folder: " + mod.Directory);

        ImGui.Separator();

        ImGui.TextUnformatted(mod.UsageReason);

        if (mod.Added is not null)
            ImGui.TextUnformatted(mod.AddedIsImportDate
                ? $"imported {Format.Date(mod.Added)}, {AgeBuckets.Label(mod.Age).ToLowerInvariant()}"
                : $"last changed {Format.Date(mod.Added)} (Penumbra has no import date for it)");

        ImGui.TextUnformatted($"{mod.Disk.FileCount} file(s), {Format.Bytes(mod.Disk.SizeOnDisk)}");

        if (mod.Ipc.Collections.Count > 0)
        {
            ImGui.Separator();

            foreach (var state in mod.Ipc.Collections)
            {
                if (!state.Enabled) continue;

                var use = snapshot.CollectionReach.GetValueOrDefault(
                    state.CollectionId, CollectionUse.Assigned);

                var note = use switch
                {
                    CollectionUse.Assigned => "assigned",
                    CollectionUse.InheritedByAssigned => "inherited by an assigned one",
                    CollectionUse.SelectedInPenumbra => "open in Penumbra, assigned to nobody",
                    _ => "assigned to nobody",
                };

                UiHelpers.TextColoured(UiHelpers.Muted,
                    $"on in \"{state.CollectionName}\" — {note}");
            }
        }

        UiHelpers.TextColoured(UiHelpers.Muted, "right-click to open it in Penumbra");

        ImGui.PopTextWrapPos();
    }

    // ------------------------------------------------------------------ the rest

    /// <summary>
    /// Folders in the mod directory that are not mods at all.
    ///
    /// Penumbra ignores a folder with no meta.json completely, so these are invisible in its own
    /// window while still taking up disk. The library this was built against had two, named
    /// "New folder" and "test".
    /// </summary>
    private static void DrawJunk(AnalysisSnapshot snapshot)
    {
        if (snapshot.JunkFolders.Count == 0) return;

        UiHelpers.SectionHeader($"Not mods at all ({snapshot.JunkFolders.Count})");

        UiHelpers.TextColoured(UiHelpers.Muted,
            "Folders in your mod directory with no meta.json. Penumbra ignores them entirely, so "
            + "they do nothing but take up space. This plugin never touches them; that one is yours.");

        ImGui.Spacing();

        foreach (var folder in snapshot.JunkFolders)
        {
            ImGui.Bullet();
            ImGui.TextUnformatted(folder);
        }

        ImGui.Spacing();
    }

    /// <summary>What the two steps actually do, where somebody reads it before using them.</summary>
    private static void DrawFootnote()
    {
        UiHelpers.SectionHeader("What the two steps do");

        UiHelpers.TextColoured(UiHelpers.Muted,
            "Filing away switches a mod off in every collection that has it on, then moves it to "
            + $"\"{Plugin.Config.UnusedPrefix}/\" in front of whatever folder it was already in. "
            + "Nothing leaves your disk, the whole layout is snapshotted first, and what each mod "
            + "was switched on in is written down - so the Organise tab can put the tree back and "
            + "the record says what to switch on again.");

        UiHelpers.HelpMarker(
            "The prefix goes in front rather than replacing the path, which is what makes putting "
            + "it back a matter of stripping a prefix rather than remembering where everything "
            + "was. A mod at \"Authors/Someone/Thing\" lands at \"_Unused/Authors/Someone/Thing\".");

        UiHelpers.TextColoured(UiHelpers.Muted,
            "Deleting is a separate visit. It only offers mods that have already been through the "
            + "step above, and that rule lives in the guards rather than in this window - so it "
            + "holds however the button is reached.");
    }
}
