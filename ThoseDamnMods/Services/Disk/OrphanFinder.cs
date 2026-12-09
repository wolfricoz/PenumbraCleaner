using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;

namespace ThoseDamnMods.Services.Disk;

/// <summary>Walks every mod folder and lists what is in it that no option refers to.</summary>
//
// This is the one pass that looks at a mod folder as the file system sees it rather than as
// meta.json describes it, and the gap between the two is the whole point. Everything else in the
// plugin measures a mod by adding up the files its options point at, so a folder can be carrying a
// hundred megabytes of the author's working files and read as small.
//
// Read-only, and on a worker thread: one recursive enumeration per mod, taking the length off the
// FileInfo the enumerator already produced rather than stat-ing each file again.
public static class OrphanFinder
{
    /// <summary>Sweeps every mod given, reporting per mod. Honours cancellation per file.</summary>
    public static OrphanReport Sweep(
        IReadOnlyList<ModRecord> mods,
        string modRoot,
        int parallelism,
        CancellationToken token,
        Action<int>? progress = null)
    {
        if (modRoot.Length == 0 || !Directory.Exists(modRoot))
            return OrphanReport.Skipped("Penumbra's mod folder could not be read");

        var results = new ModOrphans[mods.Count];
        var done = 0;

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(parallelism, 1, 8),
            CancellationToken = token,
        };

        Parallel.For(0, mods.Count, options, i =>
        {
            results[i] = One(mods[i], modRoot, token);

            // Reported rather than counted at the end, because this is the slow half of a scan on
            // a library this size and a bar that does not move reads as a hang.
            progress?.Invoke(Interlocked.Increment(ref done));
        });

        var kept = new List<ModOrphans>();
        long folderBytes = 0;
        long referencedBytes = 0;
        var folderFiles = 0;

        foreach (var result in results)
        {
            if (result is null) continue;

            folderBytes += result.FolderBytes;
            referencedBytes += result.ReferencedBytes;
            folderFiles += result.FolderFiles;

            // Only mods with something to say are kept. Eight hundred empty rows would make the
            // report useless and the snapshot bigger for nothing.
            if (result.Files.Count > 0 || result.Problem.Length > 0) kept.Add(result);
        }

        kept.Sort((a, b) => b.ReclaimableBytes.CompareTo(a.ReclaimableBytes));

        return new OrphanReport
        {
            Ran = true,
            Mods = kept,
            FolderBytes = folderBytes,
            ReferencedBytes = referencedBytes,
            FolderFiles = folderFiles,
        };
    }

    /// <summary>One mod's folder against one mod's references.</summary>
    private static ModOrphans One(ModRecord mod, string modRoot, CancellationToken token)
    {
        var folder = Path.Combine(modRoot, mod.Directory);

        // A mod that would not parse has an incomplete picture of what it refers to, so every file
        // in it would look spare. The same rule the duplicate detectors follow, for the same
        // reason: not knowing a mod's file set means saying nothing about it.
        if (mod.Disk.Completeness != Completeness.Complete)
            return new ModOrphans
            {
                Directory = mod.Directory,
                Name = mod.Name,
                Problem = "this mod did not read cleanly, so what it refers to is not known",
            };

        var referenced = OrphanRules.Referenced(mod.Disk.Containers);
        var preview = mod.Disk.Meta.Image;
        var files = new List<OrphanFile>();

        long folderBytes = 0;
        long referencedBytes = 0;
        var folderFiles = 0;

        try
        {
            var info = new DirectoryInfo(folder);

            if (!info.Exists)
                return new ModOrphans
                {
                    Directory = mod.Directory,
                    Name = mod.Name,
                    Problem = "the folder is not there any more",
                };

            // EnumerateFiles over the DirectoryInfo rather than the string overload: the FileInfo
            // it yields already carries the length, so this is one pass over the directory rather
            // than a pass plus a stat per file. On forty-seven thousand files that is the
            // difference between a second and several.
            foreach (var file in info.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();

                folderFiles++;
                folderBytes += file.Length;

                var relative = OrphanRules.Normalise(
                    Path.GetRelativePath(folder, file.FullName));

                var kind = OrphanRules.Classify(relative, referenced, preview);

                if (kind is null)
                {
                    referencedBytes += file.Length;
                    continue;
                }

                files.Add(new OrphanFile(relative, file.Length, kind.Value));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ModOrphans
            {
                Directory = mod.Directory,
                Name = mod.Name,
                Problem = ex.Message,
            };
        }

        files.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));

        return new ModOrphans
        {
            Directory = mod.Directory,
            Name = mod.Name,
            Files = files,
            FolderBytes = folderBytes,
            ReferencedBytes = referencedBytes,
            FolderFiles = folderFiles,
        };
    }
}
