using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Glamourer;
using ThoseDamnMods.Services.Organise;
using ThoseDamnMods.Services.Penumbra;
using ThoseDamnMods.Windows.Tabs;

namespace ThoseDamnMods.Windows;

/// <summary>The plugin's window: what state things are in, then somewhere to go.</summary>
//
// Seven tabs, led by one that says what to do. The eight it replaced were each named after the
// thing it computed - Unused, Leftovers, Changes - which only reads as a menu if you already know
// what the plugin does. The four that were all about reclaiming space are now one tab with those
// four as views inside it, because choosing between them is a second question, not the first one.
public sealed class MainWindow : Window
{
    private enum Tab
    {
        Home,
        AllMods,
        Space,
        Organise,
        Outfits,
        Changes,
        Problems,
    }

    private readonly AnalysisEngine engine;
    private readonly Cleaner cleaner;
    private readonly PenumbraIpc penumbra;
    private readonly HomeTab home;
    private readonly OverviewTab overview;
    private readonly SpaceTab space;
    private readonly UnusedTab unused;
    private readonly QueueTab queue;
    private readonly LeftoversTab leftovers;
    private readonly OrganiseTab organise;
    private readonly DesignsTab designs;
    private readonly ChangesTab changes;
    private readonly ProblemsTab problems;
    private readonly DesignChecker checker;

    private Tab? pendingTab;

    public MainWindow(
        AnalysisEngine engine,
        PenumbraIpc penumbra,
        Organiser organiser,
        Cleaner cleaner,
        Restorer restorer,
        FileSweeper sweeper,
        Services.Llm.TagStore tags,
        DesignChecker checker)
        : base("Those Damn Mods###TdmdMain")
    {
        this.engine = engine;
        this.penumbra = penumbra;
        this.checker = checker;

        overview = new OverviewTab(engine, penumbra, tags);
        this.cleaner = cleaner;

        unused = new UnusedTab(engine, penumbra, cleaner, restorer);

        // The queue ranks what to clear out; the Not-in-use tab is what acts. Wiring one to the
        // other is what makes the ranked list usable rather than advisory.
        queue = new QueueTab(engine, penumbra, directories =>
        {
            unused.Tick(directories);
            Go(Destination.NotInUse);
        });
        leftovers = new LeftoversTab(engine, penumbra, sweeper);
        organise = new OrganiseTab(engine, organiser);
        designs = new DesignsTab(engine, checker);
        changes = new ChangesTab(engine, penumbra);
        problems = new ProblemsTab(engine);

        space = new SpaceTab(
            engine, queue, unused, new DuplicatesTab(engine, penumbra), leftovers);

        home = new HomeTab(engine, queue, checker, Go);

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(760, 440),
            MaximumSize = new Vector2(4000, 3000),
        };

        Size = new Vector2(1060, 660);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    // ------------------------------------------------------------------ going places

    /// <summary>Opens the window at one particular thing. The only way anything navigates.</summary>
    public void Go(Destination where)
    {
        IsOpen = true;

        if (SpaceTab.Holds(where))
        {
            pendingTab = Tab.Space;
            space.Request(where);
            return;
        }

        pendingTab = where switch
        {
            Destination.AllMods => Tab.AllMods,
            Destination.SortIntoFolders => Tab.Organise,
            Destination.Outfits => Tab.Outfits,
            Destination.SinceLastScan => Tab.Changes,
            Destination.Problems => Tab.Problems,
            _ => Tab.Home,
        };
    }

    /// <summary>
    /// Tells the tabs their held state is out of date, after something was applied.
    /// </summary>
    //
    // The Organise tab re-reads the snapshot list; the others forget their ticks, because the mods
    // they referred to have just moved and leaving the boxes ticked would invite a second action on
    // a library that is no longer the one the ticks were made against.
    public void Invalidate()
    {
        organise.Invalidate();
        unused.Invalidate();
        leftovers.Invalidate();
        queue.Invalidate();
        checker.Invalidate();
    }

    // ------------------------------------------------------------------ drawing

    public override void Draw()
    {
        DrawHeader();

        using var tabs = ImRaii.TabBar("###TdmdTabs");
        if (!tabs) return;

        DrawTab(Tab.Home, "Start here", home.Draw);
        DrawTab(Tab.AllMods, "All mods", overview.Draw);
        DrawTab(Tab.Space, SpaceLabel(), space.Draw);
        DrawTab(Tab.Organise, "Sort into folders", organise.Draw);
        DrawTab(Tab.Outfits, OutfitsLabel(), designs.Draw);
        DrawTab(Tab.Changes, ChangesLabel(), changes.Draw);
        DrawTab(Tab.Problems, ProblemsLabel(), problems.Draw);
    }

    private string SpaceLabel()
    {
        var bytes = engine.Current?.Usage.ReclaimableBytes ?? 0;

        return bytes == 0 ? "Free up space" : $"Free up space ({Format.Bytes(bytes)})";
    }

    private string OutfitsLabel()
    {
        var troubled = checker.TroubledCount();

        return troubled == 0 ? "Outfits" : $"Outfits ({troubled})";
    }

    private string ChangesLabel()
    {
        var diff = engine.Current?.Changes;

        // Unusable covers both "no earlier scan yet" and a ledger that cannot be compared, and
        // neither is worth a count in a tab label.
        if (diff is null || !diff.Usable || diff.Rows.Count == 0) return "Since last scan";

        return $"Since last scan ({diff.Rows.Count})";
    }

    private string ProblemsLabel()
    {
        var count = engine.Current?.Problems.Count ?? 0;

        return count == 0 ? "Problems" : $"Problems ({count})";
    }

    /// <summary>
    /// Draws one tab, honouring a pending request to focus it.
    ///
    /// The deferred flag is what lets a command select a tab: ImGui only accepts SetSelected while
    /// the tab item is being submitted, so the request has to survive until the next draw.
    /// </summary>
    private void DrawTab(Tab tab, string label, Action body)
    {
        var flags = pendingTab == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;

        using var item = ImRaii.TabItem($"{label}###tab{tab}", flags);

        if (pendingTab == tab) pendingTab = null;

        if (!item) return;

        using var child = ImRaii.Child($"###body{tab}", Vector2.Zero, false);

        if (child) body();
    }

    // ------------------------------------------------------------------ header

    private void DrawHeader()
    {
        var state = penumbra.State;

        if (state != PenumbraState.Ready)
        {
            UiHelpers.TextColoured(UiHelpers.Bad, penumbra.StateDescription);

            if (state == PenumbraState.LoadedButDisabled)
                UiHelpers.TextColoured(UiHelpers.Muted,
                    "Everything here still reads correctly; only the collection settings will look empty.");

            ImGui.Separator();
            return;
        }

        var snapshot = engine.Current;
        var progress = engine.Progress;

        if (engine.IsRunning) DrawRunning(progress);
        else DrawIdle(snapshot);

        if (engine.Stale)
            UiHelpers.TextColoured(UiHelpers.Warn,
                "Penumbra's mod folder changed. Scan again before trusting anything below.");

        if (progress.Stage == AnalysisStage.Failed && progress.Label.Length > 0)
            UiHelpers.TextColoured(UiHelpers.Bad, "Last scan failed: " + progress.Label);

        if (!Plugin.Config.ProbeSatisfied) DrawBlocked();

        ImGui.Separator();
    }

    /// <summary>Says plainly that nothing will be changed yet, and what would unblock it.</summary>
    //
    // Worded as a limit on the plugin rather than as a fact about Penumbra's API. The old wording
    // said two API details were unconfirmed, which is true and told the reader nothing about what
    // they could or could not do.
    private static void DrawBlocked()
    {
        var auto = Plugin.Config.SettleApiAutomatically;

        UiHelpers.TextColoured(UiHelpers.Warn, auto
            ? "Read-only until the first scan finishes, which settles this by itself."
            : "Read-only: this plugin will not switch anything on or off.");

        UiHelpers.HelpMarker(
            "Penumbra does not document whether one of its calls means \"enabled\" or "
            + "\"inherit\", and read the wrong way round, switching a mod off would leave it on. "
            + "So nothing is sent until it is settled against the running game.\n\n"
            + (auto
                ? "That happens on its own after a scan: one mod in a collection nothing is "
                + "assigned to is switched off for a moment and put straight back, and nothing is "
                + "recorded unless putting it back verified. If no spare collection exists, this "
                + "says so and stays read-only."
                : "Settling it automatically is switched off in the settings, so it will stay "
                + "this way. \"/tdmods trysetmod\" does it once by hand.")
            + "\n\nEverything else here works meanwhile.");
    }

    private void DrawRunning(AnalysisProgress progress)
    {
        if (ImGui.Button("Stop")) engine.Cancel();

        ImGui.SameLine();

        var label = progress.Total > 0
            ? $"{progress.Label}  {progress.Done}/{progress.Total}"
            : progress.Label;

        ImGui.ProgressBar(progress.Fraction, new Vector2(260, 0), label);

        ImGui.SameLine();
        UiHelpers.TextColoured(UiHelpers.Muted, Stage(progress.Stage));
    }

    /// <summary>The scan stages in words rather than in the names the code uses.</summary>
    private static string Stage(AnalysisStage stage) => stage switch
    {
        AnalysisStage.AskingPenumbra => "asking Penumbra",
        AnalysisStage.ReadingDisk => "reading mod folders",
        AnalysisStage.Hashing => "comparing files",
        AnalysisStage.Sweeping => "looking for spare files",
        AnalysisStage.ReadingLocalData => "reading Penumbra's records",
        AnalysisStage.Working => "working it out",
        AnalysisStage.Failed => "failed",
        AnalysisStage.Cancelled => "stopped",
        AnalysisStage.Done => "done",
        _ => "",
    };

    private void DrawIdle(AnalysisSnapshot? snapshot)
    {
        // Not while mods are being deleted. This used to be impossible to press at the wrong
        // moment, because deleting blocked the whole game until it finished; now that it runs in
        // the background there is a window of minutes in which a scan would be reading a library
        // that is actively shrinking, and would finish by publishing a snapshot full of mods that
        // no longer exist. One is queued at the end of the deletion anyway.
        var busy = cleaner.IsDeleting;

        using (ImRaii.Disabled(busy))
        {
            if (ImGui.Button(snapshot is null ? "Scan the library" : "Scan again"))
                engine.Start(full: true);
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(busy
                ? "Not while mods are being deleted — the library is changing underneath. A scan "
                  + "runs by itself when it finishes."
                : "Reads everything again from scratch, reusing nothing.");

        ImGui.SameLine();

        if (snapshot is null)
        {
            UiHelpers.TextColoured(UiHelpers.Muted, "Nothing scanned yet.");
            return;
        }

        ImGui.TextUnformatted(
            $"{snapshot.Mods.Count} mods  ·  {Format.Bytes(snapshot.TotalSizeOnDisk)}  "
            + $"·  {snapshot.Collections.Count} collections  ·  scanned {Format.Ago(snapshot.TakenAt)}"
            + (snapshot.Took > TimeSpan.Zero ? $" in {snapshot.Took.TotalSeconds:0.0}s" : ""));

        // The failure this plugin must never present as a result: Penumbra not answering about a
        // collection means every mod in it reads as switched off, and a mod switched off
        // everywhere is what the clean-up offers to put aside.
        if (snapshot.CollectionsRefused > 0)
        {
            UiHelpers.TextColoured(UiHelpers.Bad,
                $"{snapshot.CollectionsRefused} of {snapshot.Collections.Count} collections would "
                + "not say what is switched on in them. Mods in those read as unused here and may "
                + "not be. The log says what Penumbra answered.");

            UiHelpers.HelpMarker("Nothing below can be trusted for those collections, and the "
                               + "clean-up should not be used until it is resolved.");
        }

        if (!snapshot.HasImportDates)
        {
            ImGui.SameLine();
            UiHelpers.TextColoured(UiHelpers.Muted, "·  no dates");
            UiHelpers.HelpMarker("Import dates live in Penumbra's own database. "
                               + $"Not read yet: {snapshot.ImportDateNote}.");
        }

        ImGui.SameLine();
        UiHelpers.RightAlign(90);

        var dry = Plugin.Config.DryRun;

        using (ImRaii.PushColor(ImGuiCol.Text, dry ? UiHelpers.Good : UiHelpers.Warn))
        {
            if (ImGui.Checkbox("Dry run", ref dry))
            {
                Plugin.Config.DryRun = dry;
                Plugin.Config.Save();
            }
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(dry
                ? "Nothing will be sent to Penumbra. Everything is reported instead."
                : "Changes will actually be sent to Penumbra.");
    }
}
