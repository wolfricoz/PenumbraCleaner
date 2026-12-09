using System;
using System.Collections.Generic;
using System.IO;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Llm;

/// <summary>Tags this plugin worked out itself, kept in its own file.</summary>
//
// These are ours because they cannot be anything else. Penumbra's V5 API has no call that writes a
// mod tag, a local tag or a note - the whole of that surface is read-only, which was checked
// against the installed Penumbra.Api.dll rather than assumed. The alternatives would be editing
// meta.json inside the mod directory or writing into Penumbra's LiteDB file behind its back, and
// this plugin does neither on principle.
//
// So the tags live here, show up in this plugin's own table and filters, and are plainly labelled
// as this plugin's rather than Penumbra's. A tag the user disagrees with can be removed, and a
// mod can be excluded from ever being tagged again.
public sealed class TagStore
{
    private const string FileName = "tags.json";

    /// <summary>Bumped when the prompt or the parsing changes enough to invalidate old answers.</summary>
    //
    // A tag written by a different prompt is not wrong, exactly, but it is not comparable either,
    // and a library half-tagged by one prompt and half by another is worse than one tagged by
    // neither. The version is recorded per mod so a change re-tags rather than mixes.
    public const int CurrentPrompt = 1;

    private readonly Dictionary<string, TagEntry> byDirectory =
        new(StringComparer.OrdinalIgnoreCase);

    private bool dirty;
    private DateTime lastSave = DateTime.MinValue;

    public int Count => byDirectory.Count;

    /// <summary>Mod folders the user has said never to tag.</summary>
    public HashSet<string> Excluded { get; } = new(StringComparer.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ reading

    public IReadOnlyList<string> For(string directory) =>
        byDirectory.TryGetValue(directory, out var entry) ? entry.Tags : [];

    public TagEntry? Entry(string directory) =>
        byDirectory.TryGetValue(directory, out var entry) ? entry : null;

    /// <summary>True when this mod has tags from the current prompt and need not be asked again.</summary>
    public bool IsCurrent(string directory) =>
        byDirectory.TryGetValue(directory, out var entry)
        && entry.Prompt == CurrentPrompt
        && entry.Tags.Count > 0;

    /// <summary>Every distinct tag in the store, sorted, for the filter menu.</summary>
    public List<string> AllTags()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in byDirectory.Values)
        foreach (var tag in entry.Tags)
            seen.Add(tag);

        var all = new List<string>(seen);

        all.Sort(StringComparer.OrdinalIgnoreCase);

        return all;
    }

    // ------------------------------------------------------------------ writing

    public void Set(string directory, IReadOnlyList<string> tags, string model)
    {
        if (directory.Length == 0) return;

        byDirectory[directory] = new TagEntry
        {
            Tags = new List<string>(tags),
            Model = model,
            Prompt = CurrentPrompt,
            WrittenAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };

        dirty = true;
    }

    public void Remove(string directory)
    {
        if (byDirectory.Remove(directory)) dirty = true;
    }

    public void RemoveTag(string directory, string tag)
    {
        if (!byDirectory.TryGetValue(directory, out var entry)) return;

        if (entry.Tags.RemoveAll(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)) > 0)
            dirty = true;
    }

    public void Exclude(string directory, bool excluded)
    {
        var changed = excluded ? Excluded.Add(directory) : Excluded.Remove(directory);

        if (changed) dirty = true;
    }

    public void Clear()
    {
        if (byDirectory.Count == 0 && Excluded.Count == 0) return;

        byDirectory.Clear();
        Excluded.Clear();
        dirty = true;
        Save();
    }

    // ------------------------------------------------------------------ persistence

    /// <summary>Writes if anything changed and a moment has passed. Called from the tick.</summary>
    //
    // Debounced the same way the configuration is, and for the same reason: tagging eight hundred
    // mods writes eight hundred times otherwise, and the file is the whole store each time.
    public void Tick()
    {
        if (!dirty) return;
        if ((DateTime.UtcNow - lastSave).TotalSeconds < 3) return;

        Save();
    }

    public void Save()
    {
        if (!dirty) return;

        var document = new StoredTags
        {
            Version = 1,
            Mods = byDirectory,
            Excluded = new List<string>(Excluded),
        };

        if (Storage.WriteJsonAtomic(Path.Combine(Storage.Dir, FileName), document))
        {
            dirty = false;
            lastSave = DateTime.UtcNow;
        }
        else
        {
            Svc.Log.Warning("TDMD: could not write the tag store.");
        }
    }

    public void Load()
    {
        try
        {
            var loaded = Storage.LoadJson<StoredTags>(Path.Combine(Storage.Dir, FileName));

            if (loaded is null) return;

            byDirectory.Clear();
            Excluded.Clear();

            if (loaded.Mods is not null)
                foreach (var (directory, entry) in loaded.Mods)
                {
                    if (directory.Length == 0 || entry is null) continue;

                    entry.Tags ??= [];
                    byDirectory[directory] = entry;
                }

            if (loaded.Excluded is not null)
                foreach (var directory in loaded.Excluded)
                    if (!string.IsNullOrWhiteSpace(directory))
                        Excluded.Add(directory);

            dirty = false;
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: could not read the tag store; starting empty.");
        }
    }

    /// <summary>The file's shape. Separate from the store so the store can keep its own state.</summary>
    private sealed class StoredTags
    {
        public int Version { get; init; }

        public Dictionary<string, TagEntry>? Mods { get; init; }

        public List<string>? Excluded { get; init; }
    }
}

/// <summary>One mod's tags, with what wrote them and when.</summary>
//
// The model and prompt version are recorded so that a library tagged over several sessions can
// still be reasoned about: which rows came from which model, and which are stale after a prompt
// change. Without them a tag is an assertion with no provenance, which is exactly what this
// plugin complains about elsewhere.
public sealed class TagEntry
{
    public List<string> Tags { get; set; } = [];

    public string Model { get; init; } = "";

    public int Prompt { get; init; }

    public long WrittenAtUnixMs { get; init; }

    public DateTimeOffset? WrittenAt =>
        WrittenAtUnixMs is > 0 and < 32_503_680_000_000
            ? DateTimeOffset.FromUnixTimeMilliseconds(WrittenAtUnixMs)
            : null;
}
