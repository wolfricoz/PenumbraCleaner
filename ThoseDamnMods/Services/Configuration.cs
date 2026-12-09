using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Newtonsoft.Json;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services;

/// <summary>Preferences, scheme templates, and what the in-game probe has established.</summary>
//
// Debounced the same way as the other three plugins: sliders and text fields report a change every
// frame, so the UI calls MarkDirty and Tick writes once things settle.
//
// The probe outcomes near the bottom are not preferences. They are facts about Penumbra that cannot
// be read from its source and have to be established at runtime, and the gateway refuses to send
// anything while the blocking ones are still unknown. They live here so that is a once-per-install
// cost rather than once per session.
[Serializable]
public class Configuration : IPluginConfiguration
{
    public const int CurrentVersion = 1;

    private const int DebounceMs = 800;

    private bool dirty;
    private long dirtyAtTick;

    public int Version { get; set; } = CurrentVersion;

    // ---------------------------------------------------------------- behaviour

    /// <summary>Walk through everything and report, without sending a single change to Penumbra.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Print a line in chat when a scan finishes or a plan is applied.</summary>
    public bool ReportToChat { get; set; } = true;

    /// <summary>Scan once by itself when the plugin loads and Penumbra is ready.</summary>
    public bool ScanOnStartup { get; set; }

    /// <summary>Work out what Penumbra's API will and will not do, without being asked.</summary>
    //
    // On by default, and the one thing it does that changes anything is tightly fenced: a single
    // mod in a collection nothing is assigned to is switched off for one frame and put straight
    // back, and nothing is recorded unless the restore verified. Until it runs, this plugin
    // refuses to switch anything on or off at all, so leaving it off means leaving the plugin
    // read-only rather than making it safer.
    public bool SettleApiAutomatically { get; set; } = true;

    // ---------------------------------------------------------------- organising

    public SortScheme ActiveScheme { get; set; } = SortScheme.Author;

    public string AuthorTemplate { get; set; } = "Authors/{Author}/{Leaf}";
    public string AddedTemplate { get; set; } = "Added/{Year}/{YearMonth}/{Leaf}";
    public string TypeTemplate { get; set; } = "Type/{Category}/{Subcategory}/{Leaf}";
    public string CollectionTemplate { get; set; } = "Collections/{Collection}/{Leaf}";

    /// <summary>
    /// Move mods that were filed into a folder by hand as well.
    ///
    /// Off by default, and that default matters: Penumbra tells us whether a mod has ever been moved
    /// or renamed by hand, and someone who organised three hundred mods themselves did not mean for
    /// a sort to undo it.
    /// </summary>
    public bool RefileManuallyOrganised { get; set; }

    /// <summary>Folder that cleaned-up mods are filed under.</summary>
    public string UnusedPrefix { get; set; } = "_Unused";

    /// <summary>
    /// Folder for a mod that two or more collections have switched on.
    ///
    /// Needed because Penumbra's tree gives a mod exactly one path, so a mod three collections use
    /// cannot sit in all three folders. Sharing one folder is the honest answer; picking a winner
    /// would file it somewhere its own settings do not justify.
    /// </summary>
    public string InMultiplePrefix { get; set; } = "_InMultiple";

    /// <summary>
    /// Count a mod as used when it is enabled only through collection inheritance.
    ///
    /// On by default, because inheritance is real usage — a mod enabled in a base collection that
    /// three character collections inherit from is in active service.
    ///
    /// Handed to Penumbra as its own ignoreInheritance flag when the collections are read, rather
    /// than applied afterwards to a field of ours. That matters: the settings tuple's trailing
    /// bools are read by position and could be the wrong way round, so nothing that decides
    /// whether a mod counts as used is allowed to rest on them. Takes effect at the next scan.
    /// </summary>
    public bool InheritedCountsAsEnabled { get; set; } = true;

    // ---------------------------------------------------------------- scanning

    /// <summary>Milliseconds per frame the scan may spend asking Penumbra questions.</summary>
    public float FrameBudgetMs { get; set; } = 2f;

    /// <summary>
    /// How many files to read at once during a scan.
    ///
    /// Capped low on purpose. This runs while the game is rendering, and saturating every core costs
    /// frames through memory bandwidth and contention with the render thread; four readers already
    /// keep an NVMe queue full.
    /// </summary>
    public int MaxParallelism { get; set; } = 4;

    /// <summary>Bytes read from each end of a file for the cheap pre-hash tier.</summary>
    public int QuickHashWindowBytes { get; set; } = 64 * 1024;

    /// <summary>
    /// Whether a scan compares file content to find byte-identical mods.
    /// </summary>
    //
    // On by default, because the tiering means a library with no duplicates costs almost nothing to
    // check: nothing is opened unless two mods already replace exactly the same game paths with
    // files of exactly the same sizes. The switch exists for a library on a slow or networked disk,
    // and turning it off leaves the other two detectors working, since neither reads a byte.
    public bool FindDuplicates { get; set; } = true;

    /// <summary>
    /// Whether a scan also lists what is in a mod folder that no option refers to.
    /// </summary>
    //
    // On by default, and not only for the clean-up it enables. Every other size in this plugin is
    // the total of the files a mod's options point at, because that is what the reader walks - so
    // without this pass the library's reported size is the referenced size and the figure in the
    // header is smaller than the folder on disk. One recursive enumeration per mod settles both
    // questions at once, and the enumerator hands back the lengths, so nothing is read twice.
    public bool FindOrphans { get; set; } = true;

    /// <summary>Penumbra's config folder, when it is somewhere we failed to guess.</summary>
    public string PenumbraConfigDirOverride { get; set; } = "";

    /// <summary>
    /// Where the zip of .pmp files goes before anything is deleted. Empty means the config folder.
    /// </summary>
    //
    // Worth being settable rather than fixed. The default lives under this plugin's own config
    // folder, which is in AppData, and a backup of forty mods out of this library can be several
    // gigabytes — not something to put on someone's system drive without asking.
    public string BackupDirectory { get; set; } = "";

    /// <summary>Mod folder names never to be offered for clean-up, however they score.</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> ProtectedMods { get; set; } = [];

    /// <summary>
    /// Treat a mod starred in Penumbra as protected, the same as naming it above.
    /// </summary>
    //
    // On by default, and the reasoning is simple: starring a mod in Penumbra is the one place in
    // this whole library where the user has said out loud that something matters. A tool that then
    // put a starred mod on a deletion list would be overruling the only explicit instruction it
    // has. Left as a toggle because the star means different things to different people, and
    // someone who stars mods to mean "look at this later" will want it off.
    public bool ProtectFavourites { get; set; } = true;

    /// <summary>
    /// Folders in Penumbra's tree that no scheme and no clean-up may take a mod out of.
    /// </summary>
    //
    // Heliosphere by default, and not as a courtesy. That folder is not the user's filing: the
    // Heliosphere plugin puts its own downloads there and finds them again by where they are, so
    // re-filing them by author would be this plugin rearranging another plugin's shelves. Matched
    // by whole path segments, so a folder of your own called "Heliosphere outfits" is still yours.
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> ProtectedFolders { get; set; } = ["Heliosphere"];

    // ---------------------------------------------------------------- the optional local model

    /// <summary>
    /// Whether the optional local-model tagging is switched on at all.
    /// </summary>
    //
    // Off, and nothing about it appears in the UI beyond its own settings section until it is
    // turned on. It is a convenience for a library too large to label by hand, not part of what
    // this plugin is, and it is the only feature here that talks to anything over a network.
    public bool LlmEnabled { get; set; }

    /// <summary>Where the model is listening, which must be this machine unless said otherwise.</summary>
    //
    // Blank by default rather than guessing at Ollama's port, so that nothing is ever sent
    // anywhere because a default happened to match something the user was running.
    public string LlmEndpoint { get; set; } = "";

    public string LlmModel { get; set; } = "";

    public Services.Llm.LlmApiStyle LlmApiStyle { get; set; } =
        Services.Llm.LlmApiStyle.OpenAiCompatible;

    /// <summary>
    /// Allows an endpoint that is not on this machine. Off, and it asks before it is turned on.
    /// </summary>
    //
    // Tagging sends a mod's name, its author, its description and a sample of the game paths it
    // changes. That is a fair description of somebody's private library, including the parts of it
    // they might not want described to anything, so the loopback limit is the default and lifting
    // it is a deliberate act rather than a side effect of typing a hostname.
    public bool LlmAllowRemote { get; set; }

    // ---------------------------------------------------------------- what the probe established

    /// <summary>
    /// Whether TrySetMod's bool means "enabled" or "inherit". Unknown until probed.
    ///
    /// Penumbra does not document it, and the two readings are opposites in effect: if it means
    /// inherit, passing false to disable a mod would instead stop it inheriting and leave it on. On
    /// a library this size that is hundreds of mods enabled at once, so the gateway refuses to send
    /// rather than guess.
    /// </summary>
    public TrySetModMeaning TrySetModMeaning { get; set; } = TrySetModMeaning.Unknown;

    /// <summary>Set once the no-op probe has shown SetModPath's arguments go out in the order we send.</summary>
    public bool SetModPathArgOrderConfirmed { get; set; }

    /// <summary>Which way of reading the untyped changed-items payload worked last time.</summary>
    public ChangedItemsStrategy ChangedItemsStrategy { get; set; } = ChangedItemsStrategy.Unprobed;

    public int ProbedApiBreaking { get; set; }
    public int ProbedApiFeatures { get; set; }
    public long ProbedAtUnixMs { get; set; }

    [JsonIgnore]
    public bool HasProbed => ProbedAtUnixMs > 0;

    /// <summary>True when every blocking unknown has been settled and changes may be sent.</summary>
    [JsonIgnore]
    public bool ProbeSatisfied =>
        TrySetModMeaning != TrySetModMeaning.Unknown && SetModPathArgOrderConfirmed;

    // ---------------------------------------------------------------- display

    public long LastScanUnixMs { get; set; }

    /// <summary>The colour section headings and group names are drawn in, as RGBA 0-1.</summary>
    //
    // Stored as four floats rather than a Vector4 so the config file stays readable and so a
    // half-written value degrades to the default rather than throwing while the plugin loads.
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public float[] AccentColour { get; set; } = [0.85f, 0.73f, 0.45f, 1f];

    [JsonIgnore]
    public System.Numerics.Vector4 Accent =>
        new(AccentColour[0], AccentColour[1], AccentColour[2], AccentColour[3]);

    /// <summary>The accent this plugin ships with, for the reset button and for Migrate.</summary>
    public static float[] DefaultAccent => [0.85f, 0.73f, 0.45f, 1f];

    // ---------------------------------------------------------------- persistence

    public void MarkDirty()
    {
        dirty = true;
        dirtyAtTick = Environment.TickCount64;
    }

    /// <summary>Called every frame. Writes once the debounce window has elapsed.</summary>
    public void Tick()
    {
        if (!dirty) return;
        if (Environment.TickCount64 - dirtyAtTick < DebounceMs) return;
        Save();
    }

    /// <summary>Writes immediately. Use for list edits, probe results and shutdown.</summary>
    public void Save()
    {
        dirty = false;

        try
        {
            Svc.PluginInterface.SavePluginConfig(this);
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, "TDMD: failed to save the configuration.");
            dirty = true; // retry on the next tick rather than losing the change
        }
    }

    public void Migrate()
    {
        FrameBudgetMs = Math.Clamp(FrameBudgetMs, 0.5f, 8f);
        MaxParallelism = Math.Clamp(MaxParallelism, 1, 16);
        QuickHashWindowBytes = Math.Clamp(QuickHashWindowBytes, 4 * 1024, 4 * 1024 * 1024);

        if (string.IsNullOrWhiteSpace(AuthorTemplate)) AuthorTemplate = "Authors/{Author}/{Leaf}";
        if (string.IsNullOrWhiteSpace(AddedTemplate)) AddedTemplate = "Added/{Year}/{YearMonth}/{Leaf}";
        if (string.IsNullOrWhiteSpace(TypeTemplate)) TypeTemplate = "Type/{Category}/{Subcategory}/{Leaf}";
        if (string.IsNullOrWhiteSpace(CollectionTemplate)) CollectionTemplate = "Collections/{Collection}/{Leaf}";

        UnusedPrefix = PathRules.Sanitise(string.IsNullOrWhiteSpace(UnusedPrefix) ? "_Unused" : UnusedPrefix);

        InMultiplePrefix = PathRules.Sanitise(
            string.IsNullOrWhiteSpace(InMultiplePrefix) ? "_InMultiple" : InMultiplePrefix);

        // Trailing whitespace or a stray quote from a pasted path would send a backup somewhere
        // nobody meant, and this is the one setting where that costs a mod rather than a moment.
        BackupDirectory = (BackupDirectory ?? "").Trim().Trim('"');

        LlmEndpoint = (LlmEndpoint ?? "").Trim().Trim('"');
        LlmModel = (LlmModel ?? "").Trim();

        ProtectedMods ??= [];
        ProtectedMods.RemoveAll(string.IsNullOrWhiteSpace);

        // Not re-added if the user deleted it on purpose: an empty list is a choice, a missing one
        // is a config from before this setting existed.
        ProtectedFolders ??= ["Heliosphere"];
        ProtectedFolders.RemoveAll(string.IsNullOrWhiteSpace);

        // Stored as Penumbra writes them, with forward slashes and no leading or trailing one.
        for (var i = 0; i < ProtectedFolders.Count; i++)
            ProtectedFolders[i] = ProtectedFolders[i].Replace('\\', '/').Trim().Trim('/');

        // Read by index every frame a heading is drawn, so the length is checked here once rather
        // than guarded at every use.
        if (AccentColour is null || AccentColour.Length != 4) AccentColour = DefaultAccent;

        for (var i = 0; i < AccentColour.Length; i++)
            AccentColour[i] = Math.Clamp(AccentColour[i], 0f, 1f);

        // A fully transparent accent would make every heading in the plugin invisible, which looks
        // exactly like the plugin failing to draw.
        if (AccentColour[3] < 0.1f) AccentColour[3] = 1f;

        Version = CurrentVersion;
    }

    /// <summary>The template for whichever scheme is active.</summary>
    [JsonIgnore]
    public string ActiveTemplate => ActiveScheme switch
    {
        SortScheme.Author => AuthorTemplate,
        SortScheme.Added => AddedTemplate,
        SortScheme.Type => TypeTemplate,
        SortScheme.Collection => CollectionTemplate,
        _ => AuthorTemplate,
    };
}
