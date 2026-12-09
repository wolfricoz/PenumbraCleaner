using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Penumbra;

namespace ThoseDamnMods.Windows;

/// <summary>Settings: paths, how hard a scan works, and what the probe established.</summary>
public sealed class ConfigWindow : Window
{
    private readonly PenumbraPaths paths;
    private readonly AnalysisEngine engine;
    private readonly Services.Llm.Tagger tagger;
    private readonly Services.Llm.TagStore tags;
    private readonly Services.Llm.LlmClient llm;

    /// <summary>The result of the last "test it" press, which runs off the draw thread.</summary>
    private System.Threading.Tasks.Task<(bool Ok, string Why)>? testing;
    private string testResult = "";
    private bool testOk;

    private string protecting = "";
    private string guarding = "";

    public ConfigWindow(
        PenumbraPaths paths,
        AnalysisEngine engine,
        Services.Llm.Tagger tagger,
        Services.Llm.TagStore tags,
        Services.Llm.LlmClient llm)
        : base("Those Damn Mods - settings###TdmdConfig")
    {
        this.paths = paths;
        this.engine = engine;
        this.tagger = tagger;
        this.tags = tags;
        this.llm = llm;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(480, 320),
            MaximumSize = new Vector2(1200, 1600),
        };
    }

    public override void Draw()
    {
        var config = Plugin.Config;

        UiHelpers.SectionHeader("Behaviour");

        var dryRun = config.DryRun;

        if (ImGui.Checkbox("Dry run", ref dryRun))
        {
            config.DryRun = dryRun;
            config.Save();
        }

        UiHelpers.HelpMarker("Walks through everything and reports, without sending Penumbra a "
                           + "single change. On by default.");

        var chat = config.ReportToChat;

        if (ImGui.Checkbox("Print a line in chat when a scan finishes", ref chat))
        {
            config.ReportToChat = chat;
            config.Save();
        }

        var inherited = config.InheritedCountsAsEnabled;

        if (ImGui.Checkbox("A mod enabled through inheritance counts as used", ref inherited))
        {
            config.InheritedCountsAsEnabled = inherited;
            config.Save();
        }

        UiHelpers.HelpMarker("On by default, because inheritance is real usage: a mod enabled in a "
                           + "base collection that your character collections inherit from is in "
                           + "active service. Turn it off to count only mods enabled directly. "
                           + "Either way the decision is Penumbra's own — the setting is passed to "
                           + "it when the collections are read, so it takes effect at the next scan.");

        UiHelpers.SectionHeader("Scanning");

        var budget = config.FrameBudgetMs;

        if (ImGui.SliderFloat("Milliseconds per frame", ref budget, 0.5f, 8f, "%.1f ms"))
        {
            config.FrameBudgetMs = budget;
            config.MarkDirty();
        }

        UiHelpers.HelpMarker("How long a scan may spend asking Penumbra questions each frame. A "
                           + "frame is about 16 ms at 60 fps, so 2 ms is invisible. Raising it "
                           + "finishes sooner and costs frames.");

        var parallel = config.MaxParallelism;

        if (ImGui.SliderInt("Files read at once", ref parallel, 1, 16))
        {
            config.MaxParallelism = parallel;
            config.MarkDirty();
        }

        UiHelpers.HelpMarker("Four is deliberate. This runs while the game renders, and using "
                           + "every core costs frames through memory bandwidth, while four readers "
                           + "already keep a fast disk busy.");

        DrawCache();
        DrawDuplicates();
        DrawCleanup();
        DrawTagging();
        DrawAppearance();

        UiHelpers.SectionHeader("Where Penumbra lives");

        var configDir = paths.ConfigDir;

        if (configDir is null)
        {
            UiHelpers.TextColoured(UiHelpers.Bad, "Penumbra's config folder could not be found.");

            ImGui.TextUnformatted("Looked in:");

            foreach (var candidate in paths.Candidates())
                UiHelpers.TextColoured(UiHelpers.Muted, "    " + candidate);
        }
        else
        {
            UiHelpers.TextColoured(UiHelpers.Good, configDir);
        }

        var over = config.PenumbraConfigDirOverride;

        ImGui.SetNextItemWidth(420);

        if (ImGui.InputTextWithHint("###override", "override, if the folder above is wrong", ref over, 512))
        {
            config.PenumbraConfigDirOverride = over;
            config.MarkDirty();
        }

        UiHelpers.HelpMarker("Only needed for an unusual install. Must be the folder holding "
                           + "config/penumbra.json.");

        var modRoot = paths.ModDirectoryFromConfig();

        ImGui.TextUnformatted("Mod directory:");
        ImGui.SameLine();
        UiHelpers.Cell(modRoot);

        UiHelpers.SectionHeader("What the probe established");

        var settle = config.SettleApiAutomatically;

        if (ImGui.Checkbox("Work this out by itself after a scan", ref settle))
        {
            config.SettleApiAutomatically = settle;
            config.Save();
        }

        UiHelpers.HelpMarker(
            "Everything below is something Penumbra does not document and that cannot be read "
            + "from its source. Left to settle itself, the plugin checks all of it after the "
            + "first scan of a session.\n\n"
            + "One of those checks changes something, briefly: a single mod in a collection "
            + "nothing is assigned to and nothing inherits from is switched off, what moved is "
            + "read, and it is put straight back — and nothing is recorded unless putting it back "
            + "verified. Everything else only reads.\n\n"
            + "Turning this off leaves the plugin read-only until you run \"/tdmods trysetmod\" "
            + "yourself, which does exactly the same thing.");

        ImGui.Spacing();

        ImGui.TextUnformatted("TrySetMod's flag means:");
        ImGui.SameLine();

        if (config.TrySetModMeaning == Models.TrySetModMeaning.Unknown)
            UiHelpers.TextColoured(UiHelpers.Warn, "not established");
        else
            UiHelpers.TextColoured(UiHelpers.Good, config.TrySetModMeaning.ToString());

        ImGui.TextUnformatted("SetModPath argument order:");
        ImGui.SameLine();

        if (config.SetModPathArgOrderConfirmed)
            UiHelpers.TextColoured(UiHelpers.Good, "confirmed");
        else
            UiHelpers.TextColoured(UiHelpers.Warn, "not confirmed");

        ImGui.TextUnformatted("Penumbra API:");
        ImGui.SameLine();

        UiHelpers.Cell(config.HasProbed
            ? $"v{config.ProbedApiBreaking}.{config.ProbedApiFeatures}"
            : null);

        ImGui.Spacing();
        UiHelpers.TextColoured(UiHelpers.Muted,
            "Run \"/tdmods probe\" to establish these. Nothing is sent to Penumbra until both of "
            + "the first two are settled.");
    }

    // ------------------------------------------------------------------ the cache

    /// <summary>
    /// What the cache saved, and the one button that throws it away.
    /// </summary>
    //
    // Worth showing rather than hiding, because the hit count is the whole reason a rescan of a
    // hundred-and-forty-gigabyte library takes seconds. A miss is a mod whose meta.json or files
    // changed since last time, so a run of nothing but misses is itself informative.
    private void DrawCache()
    {
        var (hits, misses) = engine.CacheUse;

        UiHelpers.SectionHeader("The scan cache");

        if (hits + misses == 0)
            UiHelpers.TextColoured(UiHelpers.Muted, "Nothing cached yet — run a scan.");
        else
            ImGui.TextUnformatted($"{hits} mod(s) reused from the last scan, {misses} read again.");

        UiHelpers.HelpMarker("Each mod is stamped with its meta.json's size and timestamp, its "
                           + "file count, its total size and its newest file. A matching stamp "
                           + "means nothing is parsed and nothing is hashed for that mod. Clearing "
                           + "it costs one slow scan and nothing else.");

        if (ImGui.Button("Clear the cache"))
        {
            engine.ClearCache();
            Svc.Chat.Print("[TDMD] The scan cache has been cleared. The next scan will be a cold one.");
        }
    }

    // ------------------------------------------------------------------ the optional local model

    /// <summary>
    /// The optional local-model tagging: where it lives, and the button that runs it.
    /// </summary>
    //
    // Entirely optional, off by default, and the only thing in this plugin that speaks to anything
    // over a network. Two facts are stated plainly in the UI rather than buried here, because both
    // would otherwise surprise someone:
    //
    //   - the tags are this plugin's own, not Penumbra's. Penumbra's V5 API has no call that writes
    //     a mod tag, a local tag or a note, which was checked against the installed
    //     Penumbra.Api.dll. Writing them would mean editing meta.json inside the mod directory or
    //     writing into Penumbra's database behind its back, and this plugin does neither.
    //
    //   - what is sent is a mod's name, author, description and a sample of the game paths it
    //     changes. That describes a library, so it goes to a loopback address and nowhere else
    //     unless the user lifts that limit themselves.
    private void DrawTagging()
    {
        var config = Plugin.Config;

        UiHelpers.SectionHeader("Tagging with a local model (optional)");

        var enabled = config.LlmEnabled;

        if (ImGui.Checkbox("Use a local model to suggest tags", ref enabled))
        {
            config.LlmEnabled = enabled;
            config.MarkDirty();
        }

        UiHelpers.HelpMarker(
            "Off by default and not needed for anything else. With a model running on this "
            + "machine — Ollama, LM Studio, llama.cpp's server, anything with the same HTTP "
            + "shape — this will work through the library a mod at a time and suggest a handful "
            + "of tags for each from its name, description, type and the game paths it changes.");

        if (!config.LlmEnabled)
        {
            if (tags.Count > 0)
                UiHelpers.TextColoured(UiHelpers.Muted,
                    $"{tags.Count} mod(s) already have tags from an earlier run. They are still "
                    + "shown in the Overview; nothing is thrown away by turning this off.");

            return;
        }

        UiHelpers.TextColoured(UiHelpers.Muted,
            "These tags are this plugin's own. Penumbra's API has no call that writes a tag or a "
            + "note, so they are kept in this plugin's own file and shown in its own table — they "
            + "do not appear in Penumbra, and nothing inside your mod folders is edited.");

        ImGui.Spacing();

        var endpoint = config.LlmEndpoint;

        ImGui.SetNextItemWidth(360);

        if (ImGui.InputTextWithHint("Endpoint###llmendpoint", "http://localhost:11434",
                ref endpoint, 400))
        {
            config.LlmEndpoint = endpoint;
            config.MarkDirty();
            testResult = "";
        }

        UiHelpers.HelpMarker(
            "Just the host and port is enough — the path is added to match the style below. "
            + "Ollama is usually http://localhost:11434 and LM Studio http://localhost:1234. "
            + "A full path is used exactly as typed.");

        var model = config.LlmModel;

        ImGui.SetNextItemWidth(360);

        if (ImGui.InputTextWithHint("Model###llmmodel", "qwen2.5:7b", ref model, 200))
        {
            config.LlmModel = model;
            config.MarkDirty();
            testResult = "";
        }

        UiHelpers.HelpMarker(
            "Whatever name your server knows the model by. A small instruct model is plenty for "
            + "this: the job is labelling, not writing.");

        var style = (int)config.LlmApiStyle;

        ImGui.SetNextItemWidth(360);

        if (ImGui.Combo("API style###llmstyle", ref style,
                ["Ollama (/api/chat)", "OpenAI-compatible (/v1/chat/completions)"], 2))
        {
            config.LlmApiStyle = (Services.Llm.LlmApiStyle)style;
            config.MarkDirty();
            testResult = "";
        }

        DrawRemoteToggle(config);
        DrawTestButton(config);
        DrawRunControls(config);
    }

    private void DrawRemoteToggle(Services.Configuration config)
    {
        var refusal = Services.Llm.LlmClient.Refuse(
            config.LlmEndpoint, config.LlmModel, config.LlmAllowRemote);

        var remote = config.LlmAllowRemote;

        if (ImGui.Checkbox("Allow an endpoint that is not this machine", ref remote))
        {
            config.LlmAllowRemote = remote;
            config.MarkDirty();
            testResult = "";
        }

        UiHelpers.HelpMarker(
            "Leave this off unless you mean it. Tagging sends each mod's name, author, "
            + "description and a sample of the game paths it changes — which is a fair "
            + "description of your library, including the parts of it you may not want described "
            + "to a machine that is not yours. With this off, only localhost, 127.0.0.1 and ::1 "
            + "are used, and anything else is refused with a reason.");

        if (config.LlmAllowRemote)
            UiHelpers.TextColoured(UiHelpers.Warn,
                "Mod names and descriptions will be sent to whatever host is in the box above.");

        if (refusal.Length > 0)
            UiHelpers.TextColoured(UiHelpers.Bad, "Not usable yet: " + refusal + ".");
    }

    private void DrawTestButton(Services.Configuration config)
    {
        // Collected here rather than awaited. The draw thread never blocks on a model that may
        // take a minute to answer, so the press starts a task and a later frame picks it up.
        if (testing is not null && testing.IsCompleted)
        {
            if (testing.IsCompletedSuccessfully)
            {
                (testOk, testResult) = testing.Result;
            }
            else
            {
                testOk = false;
                testResult = "the test threw: " + (testing.Exception?.Message ?? "unknown");
            }

            testing = null;
        }

        using (ImRaii.Disabled(testing is not null))
        {
            if (ImGui.Button(testing is null ? "Test it" : "Testing…"))
            {
                testResult = "";

                testing = llm.TestAsync(
                    config.LlmEndpoint, config.LlmModel, config.LlmApiStyle,
                    config.LlmAllowRemote, System.Threading.CancellationToken.None);
            }
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Sends one short message that has nothing to do with your library, "
                           + "just to prove the endpoint and model name are right.");

        if (testResult.Length == 0) return;

        ImGui.SameLine();
        UiHelpers.TextColoured(testOk ? UiHelpers.Good : UiHelpers.Bad, testResult);
    }

    private void DrawRunControls(Services.Configuration config)
    {
        ImGui.Spacing();

        var snapshot = engine.Current;

        if (snapshot is null)
        {
            UiHelpers.TextColoured(UiHelpers.Muted,
                "Scan the library first — there is nothing to tag until then.");
            return;
        }

        if (tagger.IsRunning)
        {
            var fraction = tagger.Total > 0 ? (float)tagger.Done / tagger.Total : 0f;

            ImGui.ProgressBar(fraction, new Vector2(280, 0), $"{tagger.Done}/{tagger.Total}");

            ImGui.SameLine();

            if (ImGui.Button("Stop###stoptagging")) tagger.Stop();

            if (tagger.Current.Length > 0)
                UiHelpers.TextColoured(UiHelpers.Muted, "asking about " + tagger.Current);

            UiHelpers.TextColoured(UiHelpers.Muted,
                "One mod at a time, so the model is not competing with the game for the GPU. "
                + "It can be stopped and picked up again later; what is done is already saved.");

            return;
        }

        ImGui.TextUnformatted($"{tags.Count} of {snapshot.Mods.Count} mod(s) have tags.");

        if (ImGui.Button("Tag the ones with no tags yet"))
            tagger.Start(snapshot.Mods, false);

        ImGui.SameLine();

        if (ImGui.Button("Tag everything again"))
            tagger.Start(snapshot.Mods, true);

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Re-asks about every mod, including ones already tagged. Worth doing "
                           + "after changing the model.");

        if (tags.Count > 0)
        {
            ImGui.SameLine();

            if (UiHelpers.DangerTextButton("Throw all the tags away", "delete every tag this "
                    + "plugin has worked out"))
                tags.Clear();
        }

        if (tagger.LastResult.Length > 0)
            UiHelpers.TextColoured(
                tagger.LastWasTrouble ? UiHelpers.Warn : UiHelpers.Good, tagger.LastResult);
    }

    // ------------------------------------------------------------------ duplicates

    private void DrawDuplicates()
    {
        var config = Plugin.Config;

        UiHelpers.SectionHeader("Duplicates");

        var find = config.FindDuplicates;

        if (ImGui.Checkbox("Compare file content to find identical mods", ref find))
        {
            config.FindDuplicates = find;
            config.Save();
        }

        UiHelpers.HelpMarker("Nothing is opened unless two mods already replace exactly the same "
                           + "game paths with files of exactly the same sizes, so a library with "
                           + "no duplicates costs almost nothing to check. Turn it off on a slow "
                           + "or networked disk: the other two detectors read no bytes at all and "
                           + "keep working.");

        var window = config.QuickHashWindowBytes / 1024;

        ImGui.SetNextItemWidth(220);

        if (ImGui.SliderInt("Bytes read from each end", ref window, 4, 1024, "%d KiB"))
        {
            config.QuickHashWindowBytes = window * 1024;
            config.MarkDirty();
        }

        UiHelpers.HelpMarker("The cheap tier before a full read: a file's size plus this much from "
                           + "each end. Almost always decisive on a large texture, and 64 KiB is "
                           + "one disk read.");
    }

    // ------------------------------------------------------------------ appearance

    /// <summary>
    /// The one colour the user gets to choose.
    /// </summary>
    //
    // Only the accent. Muted, warn, bad and good all carry meaning - a refusal drawn in the same
    // colour as a success is worse than no colour at all - so they are not offered.
    private static void DrawAppearance()
    {
        var config = Plugin.Config;

        UiHelpers.SectionHeader("Appearance");

        var accent = config.Accent;

        if (ImGui.ColorEdit4("Headings", ref accent, ImGuiColorEditFlags.NoInputs))
        {
            config.AccentColour = [accent.X, accent.Y, accent.Z, accent.W];
            config.MarkDirty();
        }

        ImGui.SameLine();

        if (ImGui.Button("Reset"))
        {
            config.AccentColour = Configuration.DefaultAccent;
            config.Save();
        }

        UiHelpers.HelpMarker("Section headings and group names. The warning, refusal and success "
                           + "colours are not offered: each of them means something, and a "
                           + "refusal in the same colour as a success is worse than no colour.");
    }

    // ------------------------------------------------------------------ cleaning up

    /// <summary>Where the clean-up files things, and which mods it is never allowed to touch.</summary>
    private void DrawCleanup()
    {
        var config = Plugin.Config;

        UiHelpers.SectionHeader("Cleaning up");

        var unused = config.UnusedPrefix;

        ImGui.SetNextItemWidth(220);

        if (ImGui.InputText("Unused folder", ref unused, 64))
        {
            config.UnusedPrefix = unused;
            config.MarkDirty();
        }

        UiHelpers.HelpMarker("Cleaned-up mods are filed under this folder, keeping whatever "
                           + "structure they already had beneath it, so taking them back out is "
                           + "the prefix coming off. Changing it does not move anything that is "
                           + "already filed away under the old name.");

        var multiple = config.InMultiplePrefix;

        ImGui.SetNextItemWidth(220);

        if (ImGui.InputText("Shared folder", ref multiple, 64))
        {
            config.InMultiplePrefix = multiple;
            config.MarkDirty();
        }

        UiHelpers.HelpMarker("Where the by-collection scheme files a mod that two or more "
                           + "collections have switched on. Penumbra's tree gives a mod exactly "
                           + "one path, so it cannot sit in both.");

        var backups = config.BackupDirectory;

        ImGui.SetNextItemWidth(420);

        if (ImGui.InputTextWithHint("Backup folder", "the plugin's own config folder", ref backups, 500))
        {
            config.BackupDirectory = backups.Trim();
            config.MarkDirty();
        }

        UiHelpers.HelpMarker(
            "Where the zip of .pmp files goes before anything is deleted. One zip per deletion, "
            + "named for the moment it was taken, and nothing in it is ever pruned by this plugin. "
            + "Worth pointing somewhere roomy: a backup of forty mods out of this library can run "
            + "to several gigabytes, and the default sits under AppData on your system drive.");

        ImGui.Spacing();

        var favourites = config.ProtectFavourites;

        if (ImGui.Checkbox("A star in Penumbra also means never touch", ref favourites))
        {
            config.ProtectFavourites = favourites;
            config.MarkDirty();
        }

        UiHelpers.HelpMarker(
            "Penumbra lets you star a mod. With this on, a starred mod is never offered for "
            + "clean-up or deletion, exactly as though you had typed its folder name below — so "
            + "you do not have to say it twice. Turn it off if you use the star to mean "
            + "\"look at this later\" rather than \"this one matters\".");

        ImGui.Spacing();
        ImGui.TextUnformatted($"Never touched ({config.ProtectedMods.Count}):");

        UiHelpers.HelpMarker("Mod folder names the clean-up and every sort scheme leave alone, "
                           + "however they score. The folder name, not the mod's title — it is "
                           + "what Penumbra identifies a mod by, and the one thing that does not "
                           + "change when a mod is renamed.");

        var remove = -1;

        for (var i = 0; i < config.ProtectedMods.Count; i++)
        {
            if (UiHelpers.IconButton(FontAwesomeIcon.Trash, $"unprotect{i}",
                    "stop protecting this one"))
                remove = i;

            ImGui.SameLine();
            UiHelpers.Cell(config.ProtectedMods[i]);
        }

        if (remove >= 0)
        {
            config.ProtectedMods.RemoveAt(remove);
            config.Save();
        }

        ImGui.SetNextItemWidth(320);
        ImGui.InputTextWithHint("###protect", "a mod's folder name", ref protecting, 256);

        ImGui.SameLine();

        using (ImRaii.Disabled(protecting.Trim().Length == 0))
        {
            if (ImGui.Button("Protect"))
            {
                var name = protecting.Trim();

                if (!config.ProtectedMods.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    config.ProtectedMods.Add(name);
                    config.Save();
                }

                protecting = "";
            }
        }

        DrawProtectedFolders();
    }

    /// <summary>
    /// Folders in Penumbra's tree that no scheme and no clean-up takes a mod out of.
    /// </summary>
    //
    // Heliosphere is here out of the box, and not as a courtesy. That folder is not the user's
    // filing: the Heliosphere plugin puts its own downloads there and finds them again by where
    // they are, so re-filing them by author would be this plugin rearranging another plugin's
    // shelves. Removing it from the list is allowed, because it is the user's library.
    private void DrawProtectedFolders()
    {
        var config = Plugin.Config;

        ImGui.Spacing();
        ImGui.TextUnformatted($"Folders left alone ({config.ProtectedFolders.Count}):");

        UiHelpers.HelpMarker(
            "Folders in Penumbra's tree that no sort scheme and no clean-up moves a mod out of, "
            + "along with everything below them. Matched by whole folder names, so a folder of "
            + "yours called \"Heliosphere outfits\" is still yours to sort. The clean-up's own "
            + "folder is always protected whether or not it is listed here, so sorting by author "
            + "cannot quietly undo a clean-up.");

        var remove = -1;

        for (var i = 0; i < config.ProtectedFolders.Count; i++)
        {
            if (UiHelpers.IconButton(FontAwesomeIcon.Trash, $"unguard{i}",
                    "stop leaving this folder alone"))
                remove = i;

            ImGui.SameLine();
            UiHelpers.Cell(config.ProtectedFolders[i]);
        }

        if (remove >= 0)
        {
            config.ProtectedFolders.RemoveAt(remove);
            config.Save();
        }

        ImGui.SetNextItemWidth(320);
        ImGui.InputTextWithHint("###guard", "a folder in Penumbra's tree", ref guarding, 256);

        ImGui.SameLine();

        var folder = Normalise(guarding);

        using (ImRaii.Disabled(folder.Length == 0))
        {
            if (ImGui.Button("Leave alone"))
            {
                if (!config.ProtectedFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                {
                    config.ProtectedFolders.Add(folder);
                    config.Save();
                }

                guarding = "";
            }
        }

        if (config.ProtectedFolders.Count == 0)
            UiHelpers.TextColoured(UiHelpers.Warn,
                "Nothing is protected. A sort scheme may re-file mods another plugin keeps track "
                + "of by where they are.");
    }

    /// <summary>A folder as Penumbra writes it: forward slashes, no leading or trailing one.</summary>
    //
    // Typed by hand, so a Windows-style "\Heliosphere\" is a likely thing to arrive. Stored in
    // Penumbra's own spelling instead, because that is what the segment matching compares against.
    private static string Normalise(string folder) =>
        folder.Replace('\\', '/').Trim().Trim('/');
}
