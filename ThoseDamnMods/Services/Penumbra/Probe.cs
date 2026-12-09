using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;

namespace ThoseDamnMods.Services.Penumbra;

/// <summary>Establishes the things about Penumbra that cannot be read from its source.</summary>
//
// Several details of Penumbra's API are not documented and not inferable: which way round
// GetModList's dictionary is, what the elements of the settings tuple mean, and what order
// SetModPath takes its arguments in. Guessing any of them wrong would be quietly destructive, so
// the gateway refuses to send changes until the blocking ones are settled here.
//
// Everything in this probe is read-only. The SetModPath check is the interesting one: it asks
// Penumbra to set a mod's path to the path it already has, so the correct-order outcome is a no-op
// and the wrong-order outcome is an error code. Nothing can be broken by running it.
public sealed class Probe
{
    private readonly PenumbraIpc penumbra;
    private readonly PenumbraPaths paths;
    private readonly PenumbraGateway gateway;

    private readonly List<string> lines = [];

    /// <summary>Penumbra's own mod list, kept from check one so the later checks can use names.</summary>
    private Dictionary<string, string> modList = [];

    public Probe(PenumbraIpc penumbra, PenumbraPaths paths, PenumbraGateway gateway)
    {
        this.penumbra = penumbra;
        this.paths = paths;
        this.gateway = gateway;
    }

    /// <summary>Runs every check and prints the findings. Returns the lines for the report file.</summary>
    public List<string> Run()
    {
        lines.Clear();

        Say($"Penumbra: {penumbra.StateDescription}");

        if (!penumbra.Installed)
        {
            Say("Nothing else can be checked without it.");
            return lines;
        }

        CheckApiVersion();
        CheckConfigFolder();
        CheckModRoot();
        var directories = CheckModList();
        CheckCollections();
        CheckChangedItems(directories);
        CheckErrorCodes();
        CheckLocalDatabase();
        CheckCollectionFiles();
        CheckSetModPathArgumentOrder(directories);
        ReportTrySetMod();

        Plugin.Config.ProbedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Plugin.Config.Save();

        Say(Plugin.Config.ProbeSatisfied
            ? "Ready: everything blocking is settled, so changes can be applied."
            : "Still blocked: this plugin will read but not change anything yet.");

        return lines;
    }

    // ------------------------------------------------------------------ checks

    private void CheckApiVersion()
    {
        var version = penumbra.ApiVersion();

        if (version is null)
        {
            Fail("API version: Penumbra did not answer.");
            return;
        }

        Plugin.Config.ProbedApiBreaking = version.Value.Breaking;
        Plugin.Config.ProbedApiFeatures = version.Value.Features;

        if (version.Value.Breaking == PenumbraIpc.ExpectedBreaking)
            Say($"API version: v{version.Value.Breaking}.{version.Value.Features}, as expected.");
        else
            Fail($"API version: v{version.Value.Breaking}.{version.Value.Features}, but this plugin "
               + $"was written for v{PenumbraIpc.ExpectedBreaking}. It will not change anything.");
    }

    private void CheckConfigFolder()
    {
        var dir = paths.ConfigDir;

        if (dir is null)
        {
            Fail("Config folder: not found. Set it by hand in the settings.");

            foreach (var candidate in paths.Candidates())
                Say("    looked in " + candidate);

            return;
        }

        Say("Config folder: " + dir);

        var collections = paths.CollectionsDir;

        if (collections is not null && Directory.Exists(collections))
        {
            try
            {
                var live = 0;

                foreach (var file in Directory.EnumerateFiles(collections, "*.json"))
                    if (!file.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) live++;

                Say($"    {live} collection file(s) on disk");
            }
            catch (Exception ex)
            {
                Say("    collections folder could not be listed: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Copies Penumbra's database, reads it, and says whether the dates make sense.
    ///
    /// The year check is the interesting half. Penumbra stores unix milliseconds; read as seconds
    /// by mistake, every date in the library lands near 1970 and the whole Added feature silently
    /// files eight hundred mods under one folder. Checking the newest date catches that at once.
    ///
    /// Penumbra's own file is never opened - a copy is, read-only - so this cannot disturb it even
    /// though the game is running.
    /// </summary>
    private void CheckLocalDatabase()
    {
        var db = paths.ModDataDb;

        if (db is null || !File.Exists(db))
        {
            Say("Import dates: mod_data.db is not there, so they will show as unavailable.");
            return;
        }

        try
        {
            Say($"Import dates: mod_data.db is {Format.Bytes(new FileInfo(db).Length)}.");
        }
        catch (Exception ex)
        {
            Say("Import dates: mod_data.db could not be measured: " + ex.Message);
        }

        var result = Disk.LocalDataSnapshot.Load(db, Storage.PathFor("temp"), CancellationToken.None);

        if (!result.HasDates)
        {
            Fail("    " + result.Note);
            return;
        }

        Say($"    {result.Note}, for {result.ByDirectory.Count} mod(s).");

        if (result.DatesLookLikeSeconds)
        {
            Fail($"    the newest import date reads as {result.NewestImport:yyyy-MM-dd}, which is "
               + "far too early. The numbers are being read in the wrong units, so dates are "
               + "withheld rather than shown wrongly. Please report this.");

            return;
        }

        Say($"    newest import date is {result.NewestImport:yyyy-MM-dd}, which is plausible.");
    }

    /// <summary>Reports which collections anything is actually assigned to.</summary>
    //
    // The second unused tier rests entirely on this. If it says a collection is assigned to nobody
    // and the user knows it is, the reading is wrong and the tier should be ignored - so the probe
    // names them rather than leaving it to be inferred from a list of mods.
    private void CheckCollectionFiles()
    {
        var layout = CollectionFileReader.Read(paths.CollectionsDir, paths.ActiveCollectionsFile);

        if (!layout.Read)
        {
            Fail("Collection assignments: " + layout.Note);
            return;
        }

        Say("Collection assignments: " + layout.Note + ".");

        var reach = Analysis.UsageAnalyser.Reach(layout);
        var unassigned = new List<string>();

        foreach (var pair in reach)
        {
            if (pair.Value is CollectionUse.Assigned or CollectionUse.InheritedByAssigned) continue;

            var name = layout.Collections.TryGetValue(pair.Key, out var facts) && facts.Name.Length > 0
                ? facts.Name
                : pair.Key.ToString()[..8];

            unassigned.Add(pair.Value == CollectionUse.SelectedInPenumbra
                ? $"{name} (open in Penumbra)"
                : name);
        }

        if (unassigned.Count == 0)
        {
            Say("    every collection is assigned to something.");
            return;
        }

        Say($"    assigned to nobody: {string.Join(", ", unassigned)}.");
        Say("    check that list against Penumbra's Collections tab. If one of those is in use, "
          + "the second unused tier is reading it wrongly and should be ignored.");

        foreach (var problem in layout.Problems)
            Say($"    {problem.File}: {problem.Message}");
    }

    private void CheckModRoot()
    {
        var fromIpc = penumbra.GetModDirectory();
        var fromConfig = paths.ModDirectoryFromConfig();

        Say($"Mod directory, from Penumbra: {Describe(fromIpc)}");
        Say($"Mod directory, from its config file: {Describe(fromConfig)}");

        if (!string.IsNullOrWhiteSpace(fromIpc)
            && !string.IsNullOrWhiteSpace(fromConfig)
            && !string.Equals(fromIpc.TrimEnd('\\', '/'), fromConfig.TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase))
            Say("    the two disagree; Penumbra's own answer is the one used");
    }

    /// <summary>The entries whose key and value differ, which are the only telling ones.</summary>
    //
    // Yields nothing rather than falling back to the whole list: "no entry differs" is a real
    // answer that the caller words honestly, and quietly sampling identical pairs is exactly how
    // this check came back inconclusive the first time it was run for real.
    private static IEnumerable<KeyValuePair<string, string>> Revealing(
        IReadOnlyDictionary<string, string> list)
    {
        foreach (var pair in list)
            if (!string.Equals(pair.Key, pair.Value, StringComparison.Ordinal))
                yield return pair;
    }

    /// <summary>
    /// Settles which side of GetModList's dictionary is the folder name.
    ///
    /// Blocking, because every single thing in this plugin is keyed by the folder name. Getting it
    /// backwards would not fail loudly; it would simply find nothing, for every mod.
    /// </summary>
    private List<string> CheckModList()
    {
        var list = penumbra.GetModList();

        modList = list;

        Say($"Mod list: {list.Count} entr(ies).");

        if (list.Count == 0) return [];

        var root = penumbra.GetModDirectory();

        if (string.IsNullOrWhiteSpace(root)) root = paths.ModDirectoryFromConfig() ?? "";

        var keys = new List<string>();
        var values = new List<string>();
        var keysAreFolders = 0;
        var valuesAreFolders = 0;
        var tested = 0;

        // Sampled from the entries whose two sides differ, not from the first five.
        //
        // The first run of this probe came back inconclusive, and for a reason worth keeping: in
        // most libraries a mod's folder name and its display name are the same string, so whichever
        // side is the folder, both sides exist on disk and the test proves nothing. 143 of the 854
        // mods it was run against do differ - a folder cannot hold the "/" in "Butt Bongo /paintred"
        // - and those are the only entries that can answer the question.
        foreach (var pair in Revealing(list))
        {
            if (tested++ >= 5) break;

            keys.Add(pair.Key);
            values.Add(pair.Value);

            if (root.Length == 0) continue;

            try
            {
                if (Directory.Exists(Path.Combine(root, pair.Key))) keysAreFolders++;
                if (Directory.Exists(Path.Combine(root, pair.Value))) valuesAreFolders++;
            }
            catch (Exception)
            {
                // A name that is not a legal path simply is not a folder.
            }
        }

        if (tested == 0)
        {
            Say("    every entry has the same text on both sides, so this cannot be told apart "
              + "here. The keys are used as folder names and the scan finds every mod, which is "
              + "the same evidence by another route.");

            return new List<string>(list.Keys);
        }

        Say($"    sample keys:   {string.Join(" | ", keys)}");
        Say($"    sample values: {string.Join(" | ", values)}");

        if (root.Length == 0)
        {
            Fail("    cannot tell which side is the folder without the mod directory.");
            return [];
        }

        if (keysAreFolders > valuesAreFolders)
        {
            Say($"    keys are the folder names ({keysAreFolders} of {tested} exist on disk), as assumed.");

            var directories = new List<string>(list.Keys);
            return directories;
        }

        if (valuesAreFolders > keysAreFolders)
        {
            Fail($"    the VALUES are the folder names ({valuesAreFolders} of {tested}), not the keys. "
               + "This plugin assumes the keys are. Do not trust its results and please report this.");

            return new List<string>(list.Values);
        }

        Fail($"    inconclusive: {keysAreFolders} key(s) and {valuesAreFolders} value(s) exist as folders.");

        return new List<string>(list.Keys);
    }

    /// <summary>
    /// Prints one mod's settings tuple in full, so the element order can be checked by eye.
    ///
    /// This is the one that most needs a human. If "Enabled" is actually reading some other element,
    /// the unused list would name mods that are in daily use, and someone could clean away work they
    /// wanted. The probe prints a mod the user can go and look at in Penumbra's own window.
    /// </summary>
    private void CheckCollections()
    {
        var collections = penumbra.GetCollections();

        Say($"Collections: {collections.Count}.");

        if (collections.Count == 0) return;

        foreach (var collection in collections)
        {
            var raw = penumbra.GetAllModSettingsRaw(collection.Key, false);

            if (raw is null)
            {
                Say($"    \"{collection.Value}\": no answer.");
                continue;
            }

            var settings = ModSettingsReader.Read(raw, out var note);

            Say($"    \"{collection.Value}\": {note}.");

            if (settings.Count == 0) continue;

            var enabled = 0;

            foreach (var pair in settings)
                if (pair.Value.Enabled) enabled++;

            Say($"        {enabled} of {settings.Count} read as enabled.");

            // Spell out one row so the tuple's element order can be confirmed against Penumbra's
            // own window.
            var shown = 0;

            foreach (var pair in settings)
            {
                if (!pair.Value.Enabled) continue;
                if (shown++ >= 1) break;

                Say($"        check \"{pair.Key}\" in Penumbra: it should show as ENABLED there.");
            }

            if (enabled == 0 && settings.Count > 0)
                Fail("        nothing reads as enabled in this collection. If Penumbra shows mods "
                   + "enabled in it, the settings tuple is being read wrongly — please report it.");

            // One collection is enough to judge the shape.
            return;
        }
    }

    private void CheckChangedItems(List<string> directories)
    {
        if (directories.Count == 0) return;

        var strategy = Plugin.Config.ChangedItemsStrategy;
        var described = 0;
        var withIcons = 0;
        var tried = 0;
        var distinct = new HashSet<ChangedItemIcon>();

        foreach (var directory in directories)
        {
            if (tried++ >= 25) break;

            var payload = penumbra.GetChangedItems(directory);

            if (payload.Count == 0) continue;

            if (described < 2)
            {
                described++;

                foreach (var pair in payload)
                {
                    Say($"Changed items for \"{directory}\": \"{pair.Key}\" => {Ipc.Describe(pair.Value)}");
                    break;
                }
            }

            var icons = ChangedItemReader.ReadIcons(payload, ref strategy);

            if (icons.Count > 0) withIcons++;

            foreach (var icon in icons) distinct.Add(icon);
        }

        Plugin.Config.ChangedItemsStrategy = strategy;

        if (strategy is ChangedItemsStrategy.Unreadable or ChangedItemsStrategy.Unprobed)
            Say("Changed-item icons: could not be read. Types come from game paths instead, which "
              + "placed 852 of 854 mods in the library this was built against, so nothing is lost.");
        else
            Say($"Changed-item icons: read as {strategy}; {withIcons} of {tried} mod(s) had some. "
              + $"Icons seen: {string.Join(", ", distinct)}");
    }

    /// <summary>Confirms our error-code mapping by asking about a mod that cannot exist.</summary>
    private void CheckErrorCodes()
    {
        var (code, _, _, _) = penumbra.GetModPath("###TdmdNoSuchMod###");

        Say(code == PenumbraEc.ModMissing
            ? $"Error codes: a missing mod gives {code}, as expected."
            : $"Error codes: a missing mod gave {code}, where ModMissing was expected. "
              + "The mapping may have shifted.");
    }

    /// <summary>
    /// Confirms SetModPath's argument order without changing anything.
    ///
    /// The call is typed (string, string, string, int) and the parameter order is not documented.
    /// Asking Penumbra to set a mod's path to the path it already has makes both outcomes safe: the
    /// right order reports NothingChanged, and the wrong order cannot find the mod, because it
    /// would be looking for a mod named after a path.
    ///
    /// This is the only call in the whole probe that goes out through the gateway, and it is sent
    /// even with dry run on. A dry run of the check that decides whether real calls are allowed
    /// would answer nothing, and there is nothing here to protect against: no argument order makes
    /// this request change anything.
    /// </summary>
    private void CheckSetModPathArgumentOrder(List<string> directories)
    {
        if (directories.Count == 0)
        {
            Fail("SetModPath argument order: cannot be checked without at least one mod.");
            return;
        }

        // A mod that is already filed somewhere, so the path we send back is a real one. A mod at
        // the root has an empty path, and an empty path is not something to judge an order on.
        string? directory = null;
        var current = "";
        var atDefault = 0;
        var filed = 0;

        foreach (var dir in directories)
        {
            var (code, path, full, _) = penumbra.GetModPath(dir);

            if (full) atDefault++;
            else filed++;

            if (directory is not null) continue;
            if (code is not PenumbraEc.Success and not PenumbraEc.NothingChanged) continue;
            if (string.IsNullOrWhiteSpace(path)) continue;

            directory = dir;
            current = path;
        }

        Say($"    {atDefault} mod(s) have never been filed by hand, {filed} have.");

        if (directory is null)
        {
            // Every mod sits at the root, which is the ordinary state of a library nobody has
            // organised yet - and also the library this plugin is for. Filing one mod into a folder
            // in Penumbra's own window gives the probe something to send back.
            Fail("SetModPath argument order: every mod is at the root, so there is no path to send "
               + "back. Drag one mod into a folder in Penumbra's own window and run this again.");
            return;
        }

        var name = modList.TryGetValue(directory, out var found) ? found : directory;

        Say($"SetModPath argument order: asking Penumbra to put \"{name}\" where it already is, "
          + $"at \"{current}\". Nothing can change.");

        var (result, explanation) = gateway.ProbeSetModPathOrder(directory, name, current);

        var accepted = result is PenumbraEc.NothingChanged or PenumbraEc.Success;

        if (accepted) Say($"    {result}: {explanation}");
        else Fail($"    {result}: {explanation}");

        // Read it back before judging, because where the mod actually ended up is better evidence
        // than what the call returned.
        //
        // Penumbra answers Success rather than NothingChanged here, and demanding NothingChanged
        // left the order permanently unconfirmed on a real install - which kept the whole plugin
        // read-only over a reply that was never wrong, only differently worded. The question the
        // check exists to answer is whether the arguments went where they were meant to, and a
        // wrong order cannot both be accepted and leave the mod exactly where it was: it would
        // have been refused as a missing mod, or it would have filed the mod under some other
        // path. So the re-read decides, and the return code only has to not be an error.
        var (after, path2, _, _) = penumbra.GetModPath(directory);

        var unmoved = string.Equals(path2, current, StringComparison.Ordinal);

        // Recorded only on the good answer, and cleared on a bad one. A plugin that remembered a
        // confirmation from before a Penumbra update would be worse than one that never had it.
        Plugin.Config.SetModPathArgOrderConfirmed = accepted && unmoved;

        if (unmoved)
            Say($"    and it is still at \"{current}\" afterwards, as it must be — so the "
              + "arguments are going where they are meant to.");
        else
            Fail($"    WARNING: it is now at \"{path2}\" (code {after}). The argument order is "
               + "wrong. Put it back by hand, and nothing will be sent until this is resolved.");
    }

    /// <summary>
    /// Says where the TrySetMod question stands. The answer needs its own command.
    /// </summary>
    //
    // Unlike the path check there is no safe no-op here: every call to TrySetMod either switches a
    // mod or changes what it inherits, and which of the two is precisely what is unknown. So it
    // needs a collection the user has told us is a throwaway, and that is a decision nobody should
    // be asked to make in the middle of a twelve-check probe.
    private void ReportTrySetMod()
    {
        if (Plugin.Config.TrySetModMeaning != TrySetModMeaning.Unknown)
        {
            Say($"TrySetMod's flag: already established as {Plugin.Config.TrySetModMeaning}.");
            return;
        }

        Say("TrySetMod's flag: not established. Penumbra does not document whether it means "
          + "\"enabled\" or \"inherit\", and the two are opposites in effect — read as the "
          + "wrong one, switching a mod off would instead leave it on. This settles itself after "
          + "a scan unless that is switched off in the settings; \"/tdmods trysetmod\" does it on "
          + "demand. Until then nothing is switched on or off by this plugin.");
    }

    // ------------------------------------------------------------------ the enable flag

    /// <summary>
    /// Learns what TrySetMod's flag controls, on a collection the user named. Mutating.
    /// </summary>
    //
    // The most dangerous unknown in the plugin, and the only check that cannot be made safe by what
    // it asks for. So it is made safe by where it asks: a collection nothing is assigned to, read
    // off Penumbra's own collection files rather than taken on trust, so whichever way the flag
    // goes, nothing the user is wearing changes.
    //
    // Reads the state, sends one call with false, reads again, works out which field moved, puts it
    // back, and verifies the restore. The finding is recorded only if the restore verified: a probe
    // that leaves a collection altered has not established anything worth keeping.
    public List<string> CheckEnableFlag(string collectionName, bool confirmed)
    {
        lines.Clear();

        if (!penumbra.Ready)
        {
            Fail($"TrySetMod: {penumbra.StateDescription}");
            return lines;
        }

        var layout = CollectionFileReader.Read(paths.CollectionsDir, paths.ActiveCollectionsFile);

        if (!layout.Read)
        {
            Fail("TrySetMod: Penumbra's collection files could not be read, so whether anything is "
               + "assigned to a collection cannot be established. " + layout.Note);
            return lines;
        }

        // Naming one is now optional. It was the only way to run this at first, which made a
        // check the plugin could make for itself into a thing the user had to look up.
        if (string.IsNullOrWhiteSpace(collectionName))
        {
            var picked = UsageAnalyser.SafeToExperimentIn(layout, out var why);

            if (picked is null)
            {
                Fail("TrySetMod: " + why);
                return lines;
            }

            Say($"TrySetMod: using \"{picked.Name}\" — {why}");

            return RunExperiment(picked, confirmed);
        }

        var target = Find(layout, collectionName);

        if (target is null)
        {
            Fail($"TrySetMod: there is no collection called \"{collectionName}\".");

            foreach (var candidate in Unassigned(layout))
                Say("    nothing is assigned to: " + candidate);

            return lines;
        }

        var reach = UsageAnalyser.Reach(layout);

        if (!reach.TryGetValue(target.Id, out var use) || use != CollectionUse.Unassigned)
        {
            Fail($"TrySetMod: \"{target.Name}\" is in use ({use}). This check needs a collection "
               + "nothing is assigned to and nothing inherits from, because whichever way the flag "
               + "turns out to go, one mod in it changes.");

            foreach (var candidate in Unassigned(layout))
                Say("    you could use: " + candidate);

            return lines;
        }

        return RunExperiment(target, confirmed);
    }

    /// <summary>
    /// Settles the flag without being told which collection to use, or asked twice.
    ///
    /// Everything the manual command makes the user supply, this works out: which collection is
    /// safe to experiment in, and that there is a mod in it to experiment on. The safety is not
    /// relaxed to get there — the collection still has to be one nothing is assigned to and
    /// nothing inherits from, the prior state is still put back, and the restore is still verified
    /// before anything is recorded. What is dropped is the typing, not a check.
    /// </summary>
    public List<string> AutoSettle(CollectionLayout layout)
    {
        lines.Clear();

        if (Plugin.Config.TrySetModMeaning != TrySetModMeaning.Unknown) return lines;

        if (!penumbra.Ready)
        {
            Fail($"TrySetMod: {penumbra.StateDescription}");
            return lines;
        }

        if (!layout.Read)
        {
            Fail("TrySetMod: Penumbra's collection files could not be read, so no collection can "
               + $"be shown to be safe to use. {layout.Note}");

            return lines;
        }

        var target = UsageAnalyser.SafeToExperimentIn(layout, out var why);

        if (target is null)
        {
            Fail("TrySetMod: " + why);
            return lines;
        }

        Say($"Settling what TrySetMod's flag means, using \"{target.Name}\" — {why}");

        return RunExperiment(target, confirmed: true);
    }

    /// <summary>The experiment itself: switch one mod off, see what moved, put it back.</summary>
    private List<string> RunExperiment(CollectionFileFacts target, bool confirmed)
    {
        var settings = ModSettingsReader.Read(
            penumbra.GetAllModSettingsRaw(target.Id, false), out var note);

        if (note.Length > 0) Say("    reading its settings: " + note);

        string? directory = null;

        foreach (var pair in settings)
            if (pair.Value.Enabled && (directory is null
                                       || string.CompareOrdinal(pair.Key, directory) < 0))
                directory = pair.Key;

        if (directory is null)
        {
            Fail($"TrySetMod: nothing is switched on in \"{target.Name}\", so there is nothing to "
               + "switch off. Enable one mod in it in Penumbra's own window and try again.");
            return lines;
        }

        var name = modList.TryGetValue(directory, out var found) ? found : directory;
        var before = settings[directory];

        Say($"TrySetMod: \"{target.Name}\" has nothing assigned to it, and \"{name}\" is "
          + $"switched on in it (inherited: {before.Inherited}).");

        if (!confirmed)
        {
            Say("    this is the one check that changes something. It will call TrySetMod with "
              + "the flag set to false, read what moved, and put it straight back. Run "
              + $"\"/tdmods trysetmod {target.Name} confirm\" to go ahead.");

            return lines;
        }

        var (code, detail) = gateway.ProbeTrySetMod(target.Id, directory, name, false);

        Say("    " + detail);

        if (code is not PenumbraEc.Success and not PenumbraEc.NothingChanged)
        {
            Fail($"    Penumbra refused the call ({code}), so nothing was learned and nothing "
               + "changed. The flag stays unestablished.");
            return lines;
        }

        var after = ReadOne(target.Id, directory);

        if (after is null)
        {
            Fail("    the settings could not be read back, so what changed is unknown. Check "
               + $"\"{name}\" in Penumbra's own window.");
            return lines;
        }

        var meaning = Decide(before, after.Value);

        Say($"    before: enabled {before.Enabled}, inherited {before.Inherited}");
        Say($"    after:  enabled {after.Value.Enabled}, inherited {after.Value.Inherited}");

        // Put it back first and judge afterwards. A finding is worth nothing next to a collection
        // left in a state the user did not choose.
        var (restoreCode, restoreDetail) = gateway.ProbeTrySetMod(target.Id, directory, name, true);

        Say("    putting it back: " + restoreDetail);

        var restored = ReadOne(target.Id, directory);

        var ok = restoreCode is PenumbraEc.Success or PenumbraEc.NothingChanged
                 && restored is not null
                 && restored.Value.Enabled == before.Enabled
                 && restored.Value.Inherited == before.Inherited;

        if (!ok)
        {
            Fail($"    the restore did not verify. Set \"{name}\" back by hand in "
               + $"\"{target.Name}\" (it was enabled {before.Enabled}, inherited "
               + $"{before.Inherited}). Nothing has been recorded.");
            return lines;
        }

        Say("    and it is back exactly as it was.");

        if (meaning == TrySetModMeaning.Unknown)
        {
            Fail("    but neither field moved, so the flag's meaning is still unknown. The gateway "
               + "stays shut.");
            return lines;
        }

        Plugin.Config.TrySetModMeaning = meaning;
        Plugin.Config.ProbedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Plugin.Config.Save();

        Say(meaning == TrySetModMeaning.Enabled
            ? "    the flag means \"enabled\". Switching mods off is now allowed."
            : "    the flag means \"inherit\". This plugin will not switch mods off through it, "
              + "because it cannot.");

        Say(Plugin.Config.ProbeSatisfied
            ? "Ready: everything blocking is settled."
            : "Still blocked: run \"/tdmods probe\" for what is left.");

        return lines;
    }

    /// <summary>Which field moved when the flag went to false, and so what the flag controls.</summary>
    private static TrySetModMeaning Decide(RawModSetting before, RawModSetting after)
    {
        // Switched on, then off: the flag is the mod's own enabled state.
        if (before.Enabled && !after.Enabled) return TrySetModMeaning.Enabled;

        // Still on, but no longer inheriting: the flag was inheritance all along, and passing false
        // to switch a mod off would have left it on.
        if (after.Enabled && before.Inherited && !after.Inherited) return TrySetModMeaning.Inherit;

        // Inheritance moved while the mod stayed on, whichever way round.
        if (before.Inherited != after.Inherited && before.Enabled == after.Enabled)
            return TrySetModMeaning.Inherit;

        return TrySetModMeaning.Unknown;
    }

    private RawModSetting? ReadOne(Guid collectionId, string directory)
    {
        var settings = ModSettingsReader.Read(
            penumbra.GetAllModSettingsRaw(collectionId, false), out _);

        return settings.TryGetValue(directory, out var one) ? one : null;
    }

    private static CollectionFileFacts? Find(CollectionLayout layout, string name)
    {
        foreach (var pair in layout.Collections)
            if (string.Equals(pair.Value.Name, name, StringComparison.OrdinalIgnoreCase))
                return pair.Value;

        return null;
    }

    private static List<string> Unassigned(CollectionLayout layout)
    {
        var reach = UsageAnalyser.Reach(layout);
        var names = new List<string>();

        foreach (var pair in layout.Collections)
            if (reach.TryGetValue(pair.Key, out var use) && use == CollectionUse.Unassigned)
                names.Add($"\"{pair.Value.Name}\" ({pair.Value.EnabledMods.Count} mod(s) on)");

        names.Sort(StringComparer.OrdinalIgnoreCase);

        return names;
    }

    // ------------------------------------------------------------------ output

    private static string Describe(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "(nothing)" : value;

    /// <summary>
    /// While set, findings are kept and logged but not printed in chat.
    ///
    /// For the run nobody asked for. A probe the user typed should answer in front of them, but
    /// the same thirty lines arriving unbidden after every first scan is a wall of text about
    /// something that worked. Quiet runs still write the report file, and still say the one line
    /// that matters.
    /// </summary>
    public bool Quiet { get; set; }

    private void Say(string line)
    {
        lines.Add(line);

        if (Quiet) Svc.Log.Information("TDMD probe: " + line);
        else Svc.Chat.Print("[TDMD] " + line);
    }

    private void Fail(string line)
    {
        lines.Add("! " + line);

        // Quiet covers failures too, rather than letting them through. A run nobody asked for
        // that answers with half a dozen red lines is the thing being avoided, and the caller
        // says in one line whether it worked and where to read the rest.
        if (Quiet) Svc.Log.Warning("TDMD probe: " + line);
        else Svc.Chat.PrintError("[TDMD] " + line);
    }
}
