using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Disk;

/// <summary>Reads mods off disk. Catches per mod, so one bad mod cannot stop a scan.</summary>
//
// Every path operation here uses a literal directory and never a constructed glob. That is not
// caution for its own sake: real mod folders in this library are called things like
// "[Pocky] Chainveil Halter [LavaBod-LaRue-RueEXQB]" and "hs-Houdini [Pythia, Tre & YAB-1.0.0-34I",
// and anything treating those as patterns breaks on them.
public static class ModLibraryReader
{
    private const string MetaFile = "meta.json";
    private const string LegacyDefaultFile = "default_mod.json";

    /// <summary>Folders directly under the mod root, and which of them are actually mods.</summary>
    public readonly record struct RootScan(List<string> ModDirectories, List<string> JunkFolders);

    /// <summary>
    /// Lists the mod root, separating real mods from whatever else is in there.
    ///
    /// A folder with no meta.json is not a mod and Penumbra ignores it completely. Worth reporting
    /// rather than skipping silently: this library had two, named "New folder" and "test", which is
    /// exactly the sort of thing nobody remembers leaving behind.
    /// </summary>
    public static RootScan ScanRoot(string modRoot)
    {
        var mods = new List<string>();
        var junk = new List<string>();

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(modRoot))
            {
                var name = Path.GetFileName(dir);

                if (string.IsNullOrEmpty(name)) continue;

                if (File.Exists(Path.Combine(dir, MetaFile))) mods.Add(name);
                else junk.Add(name);
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, $"TDMD: could not list the mod root at {modRoot}.");
        }

        mods.Sort(StringComparer.OrdinalIgnoreCase);
        junk.Sort(StringComparer.OrdinalIgnoreCase);

        return new RootScan(mods, junk);
    }

    /// <summary>
    /// Reads one mod completely, or says how far it got.
    ///
    /// Completeness is load-bearing downstream. A mod we could only partly read is excluded from
    /// every duplicate and subset verdict, because not knowing its full file set means it can
    /// neither be called a copy of something nor be called the thing that already covers something
    /// else. It still appears in the list, with its problems attached.
    /// </summary>
    public static ModDiskFacts Read(string modRoot, string directory, CancellationToken token)
    {
        var problems = new List<ReadProblem>();
        var full = Path.Combine(modRoot, directory);

        ParsedMeta parsed;

        try
        {
            parsed = ModMetaParser.Parse(File.ReadAllText(Path.Combine(full, MetaFile)));
        }
        catch (Exception ex)
        {
            problems.Add(new ReadProblem(directory, MetaFile, ex.Message));

            return new ModDiskFacts
            {
                Directory = directory,
                Problems = problems,
                Completeness = Completeness.Unreadable,
            };
        }

        foreach (var problem in parsed.Problems)
            problems.Add(new ReadProblem(directory, MetaFile, problem));

        var containers = new List<ModContainer>(parsed.Containers);

        // Older mods keep their file set beside meta.json rather than inside it.
        if (parsed.NeedsLegacyFiles)
            ReadLegacyContainers(full, directory, containers, problems);

        token.ThrowIfCancellationRequested();

        var gamePaths = CollectGamePaths(containers);
        var measured = MeasureFiles(full, containers, directory, problems);

        var completeness = problems.Count == 0
            ? Completeness.Complete
            : Completeness.PartiallyRead;

        return new ModDiskFacts
        {
            Directory = directory,
            Meta = parsed.Meta,
            Containers = containers,
            Groups = parsed.Groups,
            Problems = problems,
            Completeness = completeness,
            GamePaths = gamePaths,
            SizeOnDisk = measured.Size,
            FileCount = measured.Count,
            FileSizes = measured.Sizes,
            Stamp = Stamp(full, measured),
        };
    }

    /// <summary>
    /// What this mod looked like on disk just now, so a later scan can tell whether it moved.
    /// </summary>
    //
    // Five cheap numbers, every one of them a FileInfo field we have already read. A mod whose
    // stamp matches is skipped entirely: no JSON parsed, no byte hashed. That is the difference
    // between a rescan of 144 GB taking minutes and taking seconds, which is in turn the difference
    // between scanning being something you do and something you avoid.
    private static CacheStamp Stamp(string full, Measured measured)
    {
        long metaTicks = 0;
        long metaLength = 0;

        try
        {
            var info = new FileInfo(Path.Combine(full, MetaFile));

            if (info.Exists)
            {
                metaTicks = info.LastWriteTimeUtc.Ticks;
                metaLength = info.Length;
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Debug(ex, $"TDMD: could not stamp {MetaFile} in {full}.");
        }

        return new CacheStamp(
            metaTicks, metaLength, measured.Count, measured.Size, measured.NewestTicks);
    }

    /// <summary>What one pass over a mod's files found.</summary>
    private readonly record struct Measured(
        long Size,
        int Count,
        long NewestTicks,
        Dictionary<string, long> Sizes);

    /// <summary>Reads default_mod.json and group_*.json, for mods older than FileVersion 4.</summary>
    private static void ReadLegacyContainers(
        string full, string directory, List<ModContainer> containers, List<ReadProblem> problems)
    {
        TryReadContainerFile(Path.Combine(full, LegacyDefaultFile), "", "", containers, directory, problems);

        List<string> groupFiles = [];

        try
        {
            // The pattern is applied to a literal directory, so odd characters in the folder name
            // cannot be read as part of it.
            groupFiles.AddRange(Directory.EnumerateFiles(full, "group_*.json"));
        }
        catch (Exception ex)
        {
            problems.Add(new ReadProblem(directory, "group_*.json", ex.Message));
            return;
        }

        groupFiles.Sort(StringComparer.Ordinal);

        foreach (var file in groupFiles)
        {
            var groupName = Path.GetFileNameWithoutExtension(file);

            TryReadContainerFile(file, groupName, "", containers, directory, problems);
        }
    }

    private static void TryReadContainerFile(
        string path,
        string groupName,
        string optionName,
        List<ModContainer> containers,
        string directory,
        List<ReadProblem> problems)
    {
        if (!File.Exists(path)) return;

        var local = new List<string>();

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(path), ModContainerParser.Options);

            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                problems.Add(new ReadProblem(directory, Path.GetFileName(path), "not a JSON object"));
                return;
            }

            containers.Add(ModContainerParser.Read(doc.RootElement, groupName, optionName, local));

            // A legacy group file also carries its own options.
            if (doc.RootElement.TryGetProperty("Options", out var options)
                && options.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var index = 0;

                foreach (var option in options.EnumerateArray())
                {
                    index++;

                    if (option.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                    if (!ModContainerParser.LooksLikeContainer(option)) continue;

                    var name = option.TryGetProperty("Name", out var n)
                               && n.ValueKind == System.Text.Json.JsonValueKind.String
                        ? n.GetString() ?? $"Option {index}"
                        : $"Option {index}";

                    containers.Add(ModContainerParser.Read(option, groupName, name, local));
                }
            }
        }
        catch (Exception ex)
        {
            problems.Add(new ReadProblem(directory, Path.GetFileName(path), ex.Message));
        }

        foreach (var problem in local)
            problems.Add(new ReadProblem(directory, Path.GetFileName(path), problem));
    }

    /// <summary>Delegates to the pure identity logic, which is tested without a game.</summary>
    public static List<string> CollectGamePaths(List<ModContainer> containers) =>
        GamePathSet.Collect(containers);

    /// <summary>
    /// Adds up the files the mod actually has, and notes the ones it references but does not.
    ///
    /// A missing file is a real finding - it is a mod that will not work - so it is recorded rather
    /// than skipped, which also marks the mod as only partly read and keeps it out of the duplicate
    /// comparisons.
    /// </summary>
    private static Measured MeasureFiles(
        string full, List<ModContainer> containers, string directory, List<ReadProblem> problems)
    {
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long size = 0;
        var count = 0;
        var missing = 0;
        long newest = 0;

        foreach (var container in containers)
        foreach (var relative in container.Files.Values)
        {
            if (relative.Length == 0) continue;
            if (sizes.ContainsKey(relative)) continue;

            try
            {
                var info = new FileInfo(Path.Combine(full, relative));

                if (!info.Exists)
                {
                    missing++;
                    continue;
                }

                sizes[relative] = info.Length;
                size += info.Length;
                count++;

                var ticks = info.LastWriteTimeUtc.Ticks;

                if (ticks > newest) newest = ticks;
            }
            catch (Exception ex)
            {
                problems.Add(new ReadProblem(directory, relative, ex.Message));
            }
        }

        if (missing > 0)
            problems.Add(new ReadProblem(
                directory, MetaFile, $"{missing} referenced file(s) are not on disk"));

        return new Measured(size, count, newest, sizes);
    }
}
