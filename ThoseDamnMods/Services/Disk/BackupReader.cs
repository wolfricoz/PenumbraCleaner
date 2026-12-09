using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Disk;

/// <summary>Opens a backup zip, says what is in it, and takes one .pmp back out.</summary>
//
// The other half of ModArchiver. Until now a backup could be written and verified but putting a
// mod back meant opening the zip in Explorer, finding the right .pmp among forty and importing it
// by hand - which is a lot of steps to ask of someone who has just realised they deleted the wrong
// thing. Penumbra will take a .pmp path over IPC, so all that is really needed is to get the file
// out of the zip and onto disk.
//
// Reads only. Nothing here writes into a backup, and nothing here deletes one: a backup the plugin
// could quietly modify is not a backup.
public static class BackupReader
{
    private const string ManifestName = "backup.json";
    private const string TempPrefix = "tdmd-restore-";

    /// <summary>Every zip in a folder that looks like one of our backups, newest first.</summary>
    public static List<BackupFacts> All(string folder)
    {
        var result = new List<BackupFacts>();

        try
        {
            if (!Directory.Exists(folder)) return result;

            // A literal pattern over one folder, not a constructed glob. Backup names carry the
            // mod names of this library in them, and those contain brackets and ampersands.
            foreach (var file in Directory.EnumerateFiles(folder, "*.zip"))
                result.Add(Read(file));
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: could not list the backups in \"{folder}\".");
        }

        result.Sort((a, b) => Nullable.Compare(b.TakenAt, a.TakenAt));

        return result;
    }

    /// <summary>What one backup zip holds. Never throws; a problem comes back on the record.</summary>
    public static BackupFacts Read(string path)
    {
        try
        {
            var info = new FileInfo(path);

            if (!info.Exists) return BackupFacts.Failed(path, "the file is no longer there");

            using var zip = ZipFile.OpenRead(path);

            var entries = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in zip.Entries)
                entries[entry.FullName] = entry.Length;

            var manifest = zip.GetEntry(ManifestName);

            if (manifest is null) return WithoutManifest(path, info, entries);

            var mods = ReadManifest(manifest, out var takenAt, out var modRoot, out var problem);

            if (problem.Length > 0) return BackupFacts.Failed(path, problem);

            // The manifest says what was meant to be here. This is where that is checked against
            // what actually is, because a zip can be edited by hand after the fact.
            foreach (var mod in mods)
                mod.Present = mod.Pmp.Length > 0 && entries.ContainsKey(mod.Pmp);

            return new BackupFacts
            {
                Path = path,
                FileName = Path.GetFileName(path),
                TakenAt = takenAt,
                ModRoot = modRoot,
                Bytes = info.Length,
                Mods = mods,
            };
        }
        catch (InvalidDataException)
        {
            return BackupFacts.Failed(path, "this is not a readable zip file");
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: could not read the backup \"{path}\".");

            return BackupFacts.Failed(path, ex.Message);
        }
    }

    /// <summary>A zip of .pmp files with no manifest, listed by file name.</summary>
    //
    // Still restorable, because a .pmp is the unit Penumbra imports and the manifest was only ever
    // a convenience. What is lost is the folder name, so the row is named after the file and the
    // folder is whatever Penumbra decides on import - which is what would have happened doing it
    // by hand anyway.
    private static BackupFacts WithoutManifest(
        string path, FileInfo info, Dictionary<string, long> entries)
    {
        var mods = new List<BackedUpMod>();

        foreach (var (name, length) in entries)
        {
            if (!name.EndsWith(".pmp", StringComparison.OrdinalIgnoreCase)) continue;

            mods.Add(new BackedUpMod
            {
                Directory = "",
                Name = Path.GetFileNameWithoutExtension(name),
                Pmp = name,
                Bytes = length,
                BackedUp = true,
                Present = true,
            });
        }

        mods.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        return new BackupFacts
        {
            Path = path,
            FileName = Path.GetFileName(path),
            TakenAt = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
            Bytes = info.Length,
            Mods = mods,
            WithoutManifest = true,
            Problem = mods.Count > 0 ? "" : "no .pmp files in this zip",
        };
    }

    private static List<BackedUpMod> ReadManifest(
        ZipArchiveEntry entry,
        out DateTimeOffset? takenAt,
        out string modRoot,
        out string problem)
    {
        takenAt = null;
        modRoot = "";
        problem = "";

        var mods = new List<BackedUpMod>();

        try
        {
            using var stream = entry.Open();
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                problem = "the manifest in this zip is not readable";
                return mods;
            }

            if (root.TryGetProperty("TakenAtUtc", out var stamp)
                && stamp.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(stamp.GetString(), out var parsed))
                takenAt = parsed;

            if (root.TryGetProperty("ModRoot", out var rootPath)
                && rootPath.ValueKind == JsonValueKind.String)
                modRoot = rootPath.GetString() ?? "";

            if (!root.TryGetProperty("Mods", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                problem = "the manifest in this zip lists no mods";
                return mods;
            }

            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;

                mods.Add(new BackedUpMod
                {
                    Directory = Text(item, "Directory"),
                    Name = Text(item, "Name"),
                    Author = Text(item, "Author"),
                    Version = Text(item, "Version"),
                    SortPath = Text(item, "SortPath"),
                    Pmp = Text(item, "Pmp"),
                    Bytes = Number(item, "Bytes"),
                    BackedUp = Flag(item, "BackedUp"),
                    EnabledIn = Prior(item),
                });
            }
        }
        catch (JsonException)
        {
            problem = "the manifest in this zip is not valid JSON";
        }

        return mods;
    }

    /// <summary>The collections a row says its mod used to be switched on in.</summary>
    //
    // Absent in every zip written before this was recorded, and in any made by hand, so a missing
    // or malformed field yields an empty list rather than a problem: the mod is still perfectly
    // restorable, just without the part that knows where it belonged.
    private static List<PriorCollection> Prior(JsonElement item)
    {
        var collections = new List<PriorCollection>();

        if (!item.TryGetProperty("EnabledIn", out var list)) return collections;
        if (list.ValueKind != JsonValueKind.Array) return collections;

        foreach (var entry in list.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;

            // An unparseable or empty id is dropped. The name alone cannot be acted on - two
            // collections may share one - so a row we could not send is not a row to keep.
            if (!Guid.TryParse(Text(entry, "Id"), out var id) || id == Guid.Empty) continue;

            collections.Add(new PriorCollection(id, Text(entry, "Name")));
        }

        return collections;
    }

    // ------------------------------------------------------------------ taking one back out

    /// <summary>
    /// Writes one mod's .pmp out of a backup into a temp file and returns its path.
    ///
    /// Penumbra's importer wants a path to an archive on disk, and an entry inside a zip is not
    /// one. The caller hands the returned path to the gateway and is responsible for calling
    /// <see cref="Forget"/> once Penumbra is done with it.
    /// </summary>
    public static string? Extract(string backup, string entryName)
    {
        try
        {
            using var zip = ZipFile.OpenRead(backup);

            var entry = zip.GetEntry(entryName);

            if (entry is null)
            {
                Svc.Log.Warning($"TDMD: \"{entryName}\" is not in \"{backup}\".");
                return null;
            }

            // Named by us in our own temp folder, keeping only the extension. A .pmp name out of a
            // manifest is attacker-shaped in the mild sense that it came from a file on disk, and
            // there is no reason to let it decide where anything lands.
            var temp = Path.Combine(
                Storage.EnsureDir("temp"), TempPrefix + Guid.NewGuid().ToString("N") + ".pmp");

            entry.ExtractToFile(temp, true);

            return temp;
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: could not take \"{entryName}\" out of \"{backup}\".");

            return null;
        }
    }

    /// <summary>Removes a temp copy taken by <see cref="Extract"/>.</summary>
    public static void Forget(string? temp)
    {
        if (temp is null || temp.Length == 0) return;

        try
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        catch (Exception ex)
        {
            // Swept at startup along with the database copies, so a failure here costs disk space
            // until the next session rather than anything that matters.
            Svc.Log.Warning(ex, $"TDMD: could not remove the temporary copy \"{temp}\".");
        }
    }

    /// <summary>Removes temp copies an earlier session left behind.</summary>
    public static void Sweep()
    {
        try
        {
            var dir = Path.Combine(Storage.Dir, "temp");

            if (!Directory.Exists(dir)) return;

            foreach (var file in Directory.EnumerateFiles(dir, TempPrefix + "*.pmp"))
                File.Delete(file);
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: could not sweep the temporary restore copies.");
        }
    }

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static long Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var parsed)
            ? parsed
            : 0;

    private static bool Flag(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
