using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Disk;

/// <summary>What became of an attempt to pack some mods up before anything is deleted.</summary>
//
// Backed is the part that matters, and it is deliberately not a count. Deleting is allowed only for
// a mod whose folder was proved to be inside the archive and proved to be readable there, so the
// answer has to be per mod rather than "it went fine".
public sealed class ArchiveResult
{
    public bool Ok { get; init; }

    /// <summary>Where the zip was written, for printing in chat and opening in Explorer.</summary>
    public string Path { get; init; } = "";

    public string Why { get; init; } = "";

    public long Bytes { get; init; }

    /// <summary>Mod folders that are in the archive, and whose .pmp was opened again to prove it.</summary>
    public HashSet<string> Backed { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Problems { get; init; } = [];

    public static ArchiveResult Failed(string why) => new() { Why = why };
}

/// <summary>Packs mods into one zip of .pmp files, so deleting is undoable outside Penumbra.</summary>
//
// A .pmp is a zip of a mod's own folder, and that is not a guess: Penumbra's own backup feature is
// ModBackup.Create calling ArchiveUtility.CreateFromDirectoryNoBackupFiles(modFolder, "....pmp").
// Its current meta.json format is FileVersion 4 (ModMeta.CurrentFileVersion), which is exactly what
// every mod in this library already carries, so copying a folder verbatim produces a file Penumbra
// can import again. Nothing is re-derived, re-serialised or regenerated here on purpose - a backup
// that rewrote a mod's own JSON would be trusting this plugin's parser with the only remaining copy.
//
// Everything in the folder goes in, including the .bak files Penumbra's model migration leaves
// behind. Penumbra's own export skips those; a backup taken because the mod is about to be deleted
// should not, because a .bak is the only copy of the pre-migration original.
public sealed class ModArchiver
{
    /// <summary>Where trouble is reported. Injected so this file names nothing from Dalamud.</summary>
    //
    // The point is not tidiness. This is the only thing standing between a ticked checkbox and a
    // deletion that cannot be undone, so it has to be runnable against a real temp folder in the
    // test suite, and a logger call from Dalamud anywhere in here would make that impossible.
    private readonly Action<string, Exception?> report;

    public ModArchiver(Action<string, Exception?>? report = null) =>
        this.report = report ?? ((_, _) => { });

    /// <summary>Written to the temp folder first, then streamed in and removed one at a time.</summary>
    //
    // Peak extra disk is therefore the largest single mod rather than the whole selection, which
    // matters: one mod in this library is 84 MB and the whole selection could be many gigabytes.
    private const string TempPrefix = "tdmd-pmp-";

    /// <summary>
    /// Packs every given mod and proves afterwards that each one is really in there.
    /// </summary>
    //
    // The verification is the point of the whole class, so it is not optional and not a flag. Each
    // .pmp is opened while it is still a file on disk and checked for the meta.json without which
    // Penumbra refuses an archive outright ("Invalid mod archive: No meta.json contained."), and
    // the finished zip is then opened again and its entry sizes compared against what was written.
    // A mod that fails either check is left out of Backed, and the guards refuse to delete it.
    public ArchiveResult Archive(
        IReadOnlyList<ModRecord> mods,
        string modRoot,
        string destination,
        CancellationToken token,
        IReadOnlyDictionary<string, List<PriorCollection>>? enabledIn = null,
        Action? packed = null)
    {
        if (mods.Count == 0) return ArchiveResult.Failed("there are no mods to pack up.");

        if (modRoot.Length == 0 || !Directory.Exists(modRoot))
            return ArchiveResult.Failed(
                $"Penumbra's mod folder \"{modRoot}\" is not there, so nothing could be read.");

        var backed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);

        try
        {
            var folder = System.IO.Path.GetDirectoryName(destination);

            if (folder is { Length: > 0 }) Directory.CreateDirectory(folder);

            using (var outer = ZipFile.Open(destination, ZipArchiveMode.Create))
            {
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var mod in mods)
                {
                    token.ThrowIfCancellationRequested();

                    var entry = EntryName(mod, taken);

                    names[mod.Directory] = entry;

                    var added = AddOne(outer, mod, modRoot, entry, problems, token);

                    if (added < 0) continue;

                    sizes[entry] = added;
                    backed.Add(mod.Directory);

                    packed?.Invoke();
                }

                // Last, so it describes what actually went in rather than what was intended.
                Manifest(outer, mods, names, sizes, backed, modRoot, enabledIn);
            }

            // Reopened from scratch rather than trusted, because every check above happened while
            // the archive was still a half-written thing held open by this process.
            var (ok, why) = Confirm(destination, names, sizes, backed, problems);

            if (!ok) return ArchiveResult.Failed(why);

            return new ArchiveResult
            {
                Ok = backed.Count > 0,
                Path = destination,
                Bytes = new FileInfo(destination).Length,
                Backed = backed,
                Problems = problems,
                Why = backed.Count > 0
                    ? ""
                    : "not one mod could be packed up, so nothing is safe to delete.",
            };
        }
        catch (OperationCanceledException)
        {
            Discard(destination);

            return ArchiveResult.Failed("the backup was cancelled, so nothing was deleted.");
        }
        catch (Exception ex)
        {
            report($"TDMD: could not write the backup to \"{destination}\".", ex);

            Discard(destination);

            return ArchiveResult.Failed(
                $"the backup could not be written: {ex.Message}. Nothing was deleted.");
        }
    }

    /// <summary>Packs one mod and returns its size in the archive, or -1 when it could not be.</summary>
    private long AddOne(
        ZipArchive outer,
        ModRecord mod,
        string modRoot,
        string entryName,
        List<string> problems,
        CancellationToken token)
    {
        var source = System.IO.Path.Combine(modRoot, mod.Directory);

        if (!Directory.Exists(source))
        {
            problems.Add($"{mod.Directory}: its folder is not on disk, so there was nothing "
                       + "to pack up. It will not be deleted.");
            return -1;
        }

        var temp = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), TempPrefix + Guid.NewGuid().ToString("N") + ".pmp");

        try
        {
            // Everything in the folder, at the same relative paths, which is what makes the result
            // a .pmp rather than an approximation of one.
            // Fastest, not Optimal, and the difference is not marginal. Measured on a 484 MB mod
            // from the library this was built for: Optimal took 11.9 s and produced 151 MB,
            // Fastest took 5.5 s and produced 165 MB. That is 2.2x the speed for 3% more space,
            // on data that is mostly already-compressed textures and models and so compresses
            // poorly whatever is asked of it.
            //
            // Not Stored, tempting as 493 MB/s is: it would triple the size of every backup, and
            // a backup nobody has room to keep is worse than a slow one.
            ZipFile.CreateFromDirectory(source, temp, CompressionLevel.Fastest, false);

            token.ThrowIfCancellationRequested();

            var trouble = Inspect(temp);

            if (trouble.Length > 0)
            {
                problems.Add($"{mod.Directory}: {trouble} It will not be deleted.");
                return -1;
            }

            var length = new FileInfo(temp).Length;

            // Stored rather than deflated: the .pmp is already compressed, so compressing it again
            // costs time and gains nothing.
            var entry = outer.CreateEntry(entryName, CompressionLevel.NoCompression);

            using (var into = entry.Open())
            using (var from = File.OpenRead(temp))
                from.CopyTo(into);

            return length;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            report($"TDMD: could not pack up \"{mod.Directory}\".", ex);

            problems.Add($"{mod.Directory}: {ex.Message} It will not be deleted.");

            return -1;
        }
        finally
        {
            Discard(temp);
        }
    }

    /// <summary>
    /// Writes a backup.json saying which .pmp came from which mod.
    /// </summary>
    //
    // So that restoring never depends on reading a file name. A .pmp's name is for a person
    // browsing the zip; this is the record of what it actually is - the mod folder Penumbra
    // identifies it by, its name and author, and where it sat in the tree when it was taken.
    //
    // backedUp is written per entry rather than left implicit. A zip that holds a .pmp which did
    // not survive its own read-back should say so inside itself, not only in a log line that is
    // gone by the time anybody opens the file.
    /// <summary>The collections a mod was on in, as plain rows the manifest can hold.</summary>
    //
    // Written as objects rather than bare ids so the file stays readable by a person six months
    // later, and so a collection deleted in the meantime still has a name in the record. Absent
    // for a mod we have no account of, which is not the same as an empty list: the reader has to
    // be able to tell "was on in nothing" from "nobody wrote it down".
    private static List<Dictionary<string, object?>>? Collections(
        IReadOnlyDictionary<string, List<PriorCollection>>? enabledIn, string directory)
    {
        if (enabledIn is null) return null;
        if (!enabledIn.TryGetValue(directory, out var collections)) return null;

        var rows = new List<Dictionary<string, object?>>(collections.Count);

        foreach (var collection in collections)
            rows.Add(new Dictionary<string, object?>
            {
                ["Id"] = collection.Id.ToString(),
                ["Name"] = collection.Name,
            });

        return rows;
    }

    private void Manifest(
        ZipArchive outer,
        IReadOnlyList<ModRecord> mods,
        Dictionary<string, string> names,
        Dictionary<string, long> sizes,
        HashSet<string> backed,
        string modRoot,
        IReadOnlyDictionary<string, List<PriorCollection>>? enabledIn)
    {
        try
        {
            var entries = new List<Dictionary<string, object?>>(mods.Count);

            foreach (var mod in mods)
            {
                var entry = names.GetValueOrDefault(mod.Directory, "");

                entries.Add(new Dictionary<string, object?>
                {
                    ["Directory"] = mod.Directory,
                    ["Name"] = mod.Name,
                    ["Author"] = mod.Author,
                    ["Version"] = mod.Disk.Meta.Version,
                    ["SortPath"] = mod.Ipc.SortPath,
                    ["Pmp"] = entry,
                    ["Bytes"] = sizes.GetValueOrDefault(entry, 0),
                    ["BackedUp"] = backed.Contains(mod.Directory),
                    ["EnabledIn"] = Collections(enabledIn, mod.Directory),
                });
            }

            var document = new Dictionary<string, object?>
            {
                ["Version"] = 1,
                ["TakenAtUtc"] = DateTime.UtcNow.ToString("O"),
                ["ModRoot"] = modRoot,
                ["Note"] = "Each .pmp here is a zip of one mod's folder, which is what Penumbra's "
                         + "own mod backup writes. To reinstall a mod, take its .pmp out of this "
                         + "zip first and import that in Penumbra: Penumbra imports one mod per "
                         + "archive, so handing it this zip would fail for want of a meta.json at "
                         + "the root. Extracting a .pmp into the mod root as a folder named by "
                         + "Directory below works too.",
                ["Mods"] = entries,
            };

            var json = System.Text.Json.JsonSerializer.Serialize(document,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

            var manifest = outer.CreateEntry("backup.json", CompressionLevel.Optimal);

            using var stream = manifest.Open();
            using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false));

            writer.Write(json);
        }
        catch (Exception ex)
        {
            // Not fatal, and deliberately not: the .pmp files are the backup and they are already
            // written and verified. A missing manifest makes restoring more awkward, not impossible.
            report("TDMD: the backup's manifest could not be written.", ex);
        }
    }

    /// <summary>Why a freshly written .pmp is not usable, or an empty string when it is.</summary>
    //
    // Penumbra refuses an archive with no meta.json at its root, so an archive without one is not
    // a backup at all however many bytes it holds. Checked here, while this is still a plain file,
    // because an entry inside the outer zip cannot be seeked and so cannot be opened as an archive.
    private static string Inspect(string pmp)
    {
        try
        {
            using var archive = ZipFile.OpenRead(pmp);

            if (archive.Entries.Count == 0) return "the mod's folder is empty.";

            foreach (var entry in archive.Entries)
                if (string.Equals(entry.FullName, "meta.json", StringComparison.OrdinalIgnoreCase))
                    return entry.Length > 0
                        ? ""
                        : "its meta.json is empty, so Penumbra could not import it again.";

            return "it has no meta.json, so Penumbra would refuse to import it again.";
        }
        catch (Exception ex)
        {
            return $"the .pmp written for it could not be read back: {ex.Message}.";
        }
    }

    /// <summary>
    /// Opens the finished zip again and checks it holds what was just written to it.
    /// </summary>
    //
    // Compares sizes rather than only names. A truncated write, a full disk or an antivirus holding
    // the file open all produce an archive whose entries are named correctly and short, and that is
    // exactly the failure that must not be mistaken for a backup.
    private (bool Ok, string Why) Confirm(
        string destination,
        Dictionary<string, string> names,
        Dictionary<string, long> sizes,
        HashSet<string> backed,
        List<string> problems)
    {
        try
        {
            using var archive = ZipFile.OpenRead(destination);

            var found = new Dictionary<string, long>(StringComparer.Ordinal);

            foreach (var entry in archive.Entries) found[entry.FullName] = entry.Length;

            var lost = new List<string>();

            foreach (var pair in names)
            {
                if (!backed.Contains(pair.Key)) continue;

                var expected = sizes.GetValueOrDefault(pair.Value, -1);

                if (found.TryGetValue(pair.Value, out var actual) && actual == expected) continue;

                lost.Add(pair.Key);

                problems.Add($"{pair.Key}: it is not in the finished backup the way it was "
                           + "written. It will not be deleted.");
            }

            // Taken out of Backed rather than merely reported, because Backed is what the delete
            // tickets are built from.
            foreach (var directory in lost) backed.Remove(directory);

            return (true, "");
        }
        catch (Exception ex)
        {
            report($"TDMD: the backup at \"{destination}\" could not be read back.", ex);

            return (false,
                $"the backup was written but could not be read back ({ex.Message}), so it is not "
                + "trustworthy and nothing was deleted.");
        }
    }

    /// <summary>The name a mod's .pmp gets inside the zip, unique within it.</summary>
    //
    // Named after the mod rather than its folder, because the folder name is frequently a download
    // id nobody recognises. The folder goes in the name too, since that is what Penumbra identifies
    // a mod by and what every log line refers to.
    //
    // Not run through PathRules.Sanitise, which is for Penumbra's own virtual tree: that caps a
    // segment at 64 characters and replaces more than a file name needs it to, so a mod really
    // called "[Sparksie] Sexy Bath Time" came out as "Sparksie] Sexy Bath Time". The brackets and
    // ampersands this library is full of are perfectly legal in a file name, and a backup should
    // keep them. What a .pmp came from is recorded in the manifest either way, so the name never
    // has to be parsed to find out.
    public static string EntryName(ModRecord mod, HashSet<string> taken)
    {
        var title = mod.Name.Length > 0 ? mod.Name : mod.Directory;

        // Very often a mod's name and its folder are the same string, and "Thing [Thing].pmp"
        // reads like a mistake. The folder is in the manifest either way.
        var stem = string.Equals(title, mod.Directory, StringComparison.OrdinalIgnoreCase)
            ? FileSafe(title)
            : $"{FileSafe(title)} [{FileSafe(mod.Directory)}]";
        var candidate = stem + ".pmp";
        var suffix = 1;

        while (!taken.Add(candidate))
        {
            suffix++;
            candidate = $"{stem} ({suffix}).pmp";
        }

        return candidate;
    }

    /// <summary>
    /// A name that will survive being extracted onto a disk, changing as little as possible.
    /// </summary>
    //
    // Only the characters Windows actually refuses in a file name, plus the separators that would
    // turn one entry into a folder. Capped well above the 64 of Penumbra's path rules but still
    // capped, because the person extracting this has their own path length to live within.
    private static string FileSafe(string name)
    {
        var builder = new System.Text.StringBuilder(name.Length);

        foreach (var c in name)
            builder.Append(c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'
                           || char.IsControl(c)
                ? '_'
                : c);

        var safe = builder.ToString().Trim().TrimEnd('.');

        if (safe.Length > 96) safe = safe[..96].TrimEnd().TrimEnd('.');

        return safe.Length > 0 ? safe : "mod";
    }

    /// <summary>Removes a file we wrote ourselves, and never minds if it is already gone.</summary>
    private void Discard(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            report($"TDMD: could not remove \"{path}\".", ex);
        }
    }
}
