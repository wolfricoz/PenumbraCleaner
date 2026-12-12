using System;
using System.Collections.Generic;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Organise;
using ThoseDamnMods.Services.Penumbra;
using ThoseDamnMods.Services.Reports;
using ThoseDamnMods.Windows;

namespace ThoseDamnMods;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/tdmods";
    private const string ShortCommandName = "/tdmd";

    public static Configuration Config { get; private set; } = null!;

    private readonly WindowSystem windows = new("ThoseDamnMods");

    private readonly PenumbraPaths paths;
    private readonly PenumbraIpc penumbra;
    private readonly PenumbraGateway gateway;
    private readonly AnalysisEngine engine;
    private readonly Organiser organiser;
    private readonly Cleaner cleaner;
    private readonly Restorer restorer;
    private readonly FileSweeper sweeper;
    private readonly Services.Llm.TagStore tags = new();
    private readonly Services.Llm.LlmClient llm = new();
    private readonly Services.Llm.Tagger tagger;
    private readonly Services.Glamourer.DesignChecker designs = new();
    private readonly Probe probe;

    private readonly MainWindow mainWindow;
    private readonly ConfigWindow configWindow;

    private bool startupScanPending;
    private bool settledThisSession;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        pluginInterface.Create<Svc>();

        Config = Svc.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Config.Migrate();

        paths = new PenumbraPaths();
        penumbra = new PenumbraIpc();
        gateway = new PenumbraGateway(penumbra);
        engine = new AnalysisEngine(penumbra, paths);
        probe = new Probe(penumbra, paths, gateway);

        // Every path this plugin holds is wrong the moment a move lands, so an apply ends in a
        // rescan rather than in a patched-up snapshot. The window is built below, so the field is
        // read when this runs and not when it is handed over.
        organiser = new Organiser(penumbra, gateway, OnMovesApplied);
        cleaner = new Cleaner(penumbra, gateway, OnMovesApplied);
        restorer = new Restorer(penumbra, gateway, OnMovesApplied);
        sweeper = new FileSweeper(penumbra, gateway, OnMovesApplied);

        tags.Load();
        tagger = new Services.Llm.Tagger(llm, tags);

        // Everything we hold describes one mod directory. If Penumbra's moves, or Penumbra itself
        // restarts, the snapshot is about somewhere else and has to be marked as such.
        penumbra.SubscribeLibraryInvalidated(engine.Invalidate);

        mainWindow = new MainWindow(
            engine, penumbra, organiser, cleaner, restorer, sweeper, tags, designs);
        configWindow = new ConfigWindow(paths, engine, tagger, tags, llm);

        windows.AddWindow(mainWindow);
        windows.AddWindow(configWindow);

        Svc.PluginInterface.UiBuilder.Draw += windows.Draw;
        Svc.PluginInterface.UiBuilder.OpenConfigUi += OpenConfig;
        Svc.PluginInterface.UiBuilder.OpenMainUi += OpenMain;

        Svc.Framework.Update += OnFrameworkUpdate;

        Svc.Commands.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Those Damn Mods. \"/tdmods scan\" reads your library, "
                        + "\"/tdmods probe\" checks what Penumbra will tell us, "
                        + "\"/tdmods unused\" shows what nothing is using, "
                        + "\"/tdmods dupes\" what is a copy of what, "
                        + "\"/tdmods organise\" files them into folders, "
                        + "\"/tdmods outfits\" checks your Glamourer designs, "
                        + "\"/tdmods trysetmod\" settles the API by hand if the automatic attempt could not, "
                        + "\"/tdmods report\" exports it, \"/tdmods problems\" lists what would not read.",
        });

        Svc.Commands.AddHandler(ShortCommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Short form of /tdmods.",
        });

        startupScanPending = Config.ScanOnStartup;

        // A crash between copying Penumbra's database and deleting the copy leaves a megabyte
        // behind. One sweep at load keeps that from becoming a copy per session forever.
        Services.Disk.LocalDataSnapshot.SweepTempCopies(Storage.PathFor("temp"));
        Services.Disk.BackupReader.Sweep();

        Svc.Log.Information("Those Damn Mods loaded.");
    }

    public void Dispose()
    {
        engine.Dispose();
        penumbra.Dispose();

        // Before the config save below, because the tagger writes the tag store on its way out
        // and a request in flight would otherwise outlive the plugin that started it.
        tagger.Dispose();
        llm.Dispose();

        Svc.PluginInterface.UiBuilder.Draw -= windows.Draw;
        Svc.PluginInterface.UiBuilder.OpenConfigUi -= OpenConfig;
        Svc.PluginInterface.UiBuilder.OpenMainUi -= OpenMain;

        Svc.Framework.Update -= OnFrameworkUpdate;

        Svc.Commands.RemoveHandler(CommandName);
        Svc.Commands.RemoveHandler(ShortCommandName);

        windows.RemoveAllWindows();

        Config.Save();
    }

    // ------------------------------------------------------------------ loop

    private void OnFrameworkUpdate(IFramework framework)
    {
        // Phase A of a scan lives here, in slices bounded by a few milliseconds a frame.
        engine.Tick();

        // So does an apply: every move is an IPC call, and those have to happen on this thread.
        organiser.Tick();
        cleaner.Tick();
        restorer.Tick();
        sweeper.Tick();
        tagger.Tick();
        tags.Tick();

        if (startupScanPending && penumbra.Ready && !engine.IsRunning)
        {
            startupScanPending = false;
            engine.Start();
        }

        SettleApi();

        Config.Tick();
    }

    // ------------------------------------------------------------------ commands

    private void OpenConfig() => configWindow.Toggle();

    private void OpenMain() => mainWindow.Toggle();

    private void OnCommand(string command, string args)
    {
        var trimmed = args.Trim();

        if (trimmed.Length == 0)
        {
            mainWindow.Toggle();
            return;
        }

        switch (trimmed.ToLowerInvariant())
        {
            case "scan":
                mainWindow.IsOpen = true;
                engine.Start();
                break;

            case "cancel" or "stop":
                engine.Cancel();
                break;

            case "probe":
                RunProbe();
                break;

            case "report" or "export":
                Export();
                break;

            case "unused":
                mainWindow.Go(Windows.Destination.NotInUse);
                break;

            case "dupes" or "duplicates":
                mainWindow.Go(Windows.Destination.Duplicates);
                break;

            case "space" or "clean" or "cleanup":
                mainWindow.Go(Windows.Destination.SafeToDelete);
                break;

            case "organise" or "organize" or "sort":
                mainWindow.Go(Windows.Destination.SortIntoFolders);
                break;

            case "outfits" or "designs" or "glamourer":
                mainWindow.Go(Windows.Destination.Outfits);
                break;

            case "problems":
                mainWindow.Go(Windows.Destination.Problems);
                break;

            case var t when t.StartsWith("trysetmod", StringComparison.Ordinal):
                RunEnableFlagProbe(trimmed["trysetmod".Length..].Trim());
                break;

            case "config" or "settings":
                configWindow.Toggle();
                break;

            default:
                Svc.Chat.PrintError($"[TDMD] No idea what \"{trimmed}\" means. "
                                  + "Try scan, cancel, probe, trysetmod, space, unused, dupes, organise, outfits, "
                                  + "report, problems or config.");
                break;
        }
    }

    /// <summary>
    /// Works out what Penumbra's API does, by itself, the first chance it gets.
    /// </summary>
    //
    // Both halves of this used to be a command the user had to know to type, which made the
    // plugin's own readiness their homework: until they ran it, the gateway stayed shut and the
    // window said so without being able to do anything about it.
    //
    // It waits for a scan rather than running at load, for one reason worth keeping: the collection
    // layout it needs has already been read off disk by the scan's worker thread, so taking it from
    // the snapshot does what this thread must never do - file IO on the frame loop - somewhere
    // else. It also means the answer is based on the same reading of the collections as everything
    // else on screen.
    private void SettleApi()
    {
        if (settledThisSession || !Config.SettleApiAutomatically) return;
        if (!penumbra.Ready || engine.IsRunning || cleaner.IsDeleting) return;
        if (Config.ProbeSatisfied) return;

        var snapshot = engine.Current;

        if (snapshot is null || !snapshot.CollectionFiles.Read) return;

        settledThisSession = true;

        probe.Quiet = true;

        try
        {
            // The read-only half first: it confirms the API version and the error-code mapping
            // the mutating half's answer would otherwise be interpreted against.
            // Copied, not held by reference: the probe reuses one list for its findings and
            // clears it at the start of each run, so keeping the first run's result means taking
            // a copy of it before starting the second.
            var found = new List<string>(probe.Run());

            found.AddRange(probe.AutoSettle(snapshot.CollectionFiles));

            Write("probe", found);
        }
        finally
        {
            probe.Quiet = false;
        }

        Svc.Chat.Print(Config.ProbeSatisfied
            ? "[TDMD] Checked what Penumbra's API does — all settled, changes can be applied."
            : "[TDMD] Checked what Penumbra's API does. Still read-only; "
            + "\"/tdmods probe\" says what is unresolved and why.");
    }

    /// <summary>Called when an apply finishes: rescan, and let the tab re-read its snapshots.</summary>
    private void OnMovesApplied()
    {
        mainWindow.Invalidate();
        engine.Start();
    }

    /// <summary>
    /// Settles what TrySetMod's flag does, on a collection the user names. The one mutating probe.
    /// </summary>
    //
    // A separate command rather than part of "/tdmods probe", because it is the only check that
    // changes anything, and because choosing which collection is a throwaway is a decision that
    // should not be buried in the middle of a dozen read-only checks. Saying the name once gets an
    // explanation of exactly what will happen; adding "confirm" runs it.
    private void RunEnableFlagProbe(string args)
    {
        var confirmed = args.EndsWith(" confirm", StringComparison.OrdinalIgnoreCase)
                        || args.Equals("confirm", StringComparison.OrdinalIgnoreCase);

        var name = confirmed
            ? args[..^"confirm".Length].Trim()
            : args;

        // A collection whose name has to be quoted on the command line should not arrive quoted in
        // the lookup; Penumbra's own names are unquoted.
        name = name.Trim('"').Trim();

        Write("trysetmod", probe.CheckEnableFlag(name, confirmed));
    }

    /// <summary>Runs the probe and keeps its raw findings for pasting into a bug report.</summary>
    private void RunProbe()
    {
        var lines = probe.Run();

        Write("probe", lines);
    }

    /// <summary>Keeps a probe's findings on disk, for pasting into a bug report.</summary>
    private static void Write(string what, List<string> lines)
    {
        if (lines.Count == 0) return;

        var path = System.IO.Path.Combine(Storage.Dir, $"{what}-results.txt");

        if (Storage.WriteAtomic(path, string.Join(Environment.NewLine, lines)))
            Svc.Chat.Print($"[TDMD] Findings also written to {path}");
    }

    private void Export()
    {
        var snapshot = engine.Current;

        if (snapshot is null)
        {
            Svc.Chat.PrintError("[TDMD] Nothing to export yet. Run \"/tdmods scan\" first.");
            return;
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var dir = Storage.EnsureDir("reports");

        var markdown = System.IO.Path.Combine(dir, $"mods-{stamp}.md");
        var csv = System.IO.Path.Combine(dir, $"mods-{stamp}.csv");

        var ok = Storage.WriteAtomic(markdown, ReportWriter.Markdown(snapshot))
                 && Storage.WriteAtomic(csv, ReportWriter.Csv(snapshot));

        if (ok) Svc.Chat.Print($"[TDMD] Exported {snapshot.Mods.Count} mod(s) to {dir}");
        else Svc.Chat.PrintError("[TDMD] Could not write the report. The log has the details.");
    }
}
