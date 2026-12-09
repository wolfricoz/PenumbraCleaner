using System;
using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>What kind of file is sitting in a mod folder that no option refers to.</summary>
//
// The split exists because "unreferenced" covers four quite different things and only one of them
// is junk. Penumbra's own .bak files are the sole surviving copy of a mod as it was before a format
// migration. The preview image is referenced by meta.json rather than by a container, so it only
// looks unreferenced. An author's .psd or a nested .zip is source material the game cannot load at
// all - large, definitely unused, and the single best thing to clear out. Everything else is a game
// asset that some option used to point at and no longer does.
//
// Ordered so that the most clearly disposable comes first.
public enum OrphanKind
{
    /// <summary>A file the game cannot load: .psd, .zip, .txt and the like.</summary>
    SourceMaterial,

    /// <summary>A game asset no option refers to any more.</summary>
    Unreferenced,

    /// <summary>Penumbra's own pre-migration copy. The only one left of what a mod used to be.</summary>
    PenumbraBackup,

    /// <summary>The image meta.json names, which no container refers to by design.</summary>
    Preview,
}

/// <summary>One file in a mod folder that nothing refers to.</summary>
public readonly record struct OrphanFile(string Relative, long Bytes, OrphanKind Kind);

/// <summary>What one mod's folder holds beyond what its options actually use.</summary>
public sealed class ModOrphans
{
    public string Directory { get; init; } = "";

    public string Name { get; init; } = "";

    public List<OrphanFile> Files { get; init; } = [];

    /// <summary>Every byte in the folder, which is not what the rest of the plugin measures.</summary>
    //
    // Worth stating plainly: the scan's own size figure is the total of the files a mod's options
    // refer to, because that is what it walks. This is the folder as the file system sees it, and
    // on a library with much source material left in it the two are a long way apart.
    public long FolderBytes { get; init; }

    public long ReferencedBytes { get; init; }

    public int FolderFiles { get; init; }

    /// <summary>Set when the folder could not be walked, in which case nothing here is complete.</summary>
    public string Problem { get; init; } = "";

    public long Bytes(OrphanKind kind)
    {
        long total = 0;

        foreach (var file in Files)
            if (file.Kind == kind) total += file.Bytes;

        return total;
    }

    public int Count(OrphanKind kind)
    {
        var n = 0;

        foreach (var file in Files)
            if (file.Kind == kind) n++;

        return n;
    }

    /// <summary>Bytes in the two kinds that are actually safe to clear out.</summary>
    //
    // Backups and the preview are excluded deliberately. One is irreplaceable and the other is
    // what the mod looks like in Penumbra's own list.
    public long ReclaimableBytes => Bytes(OrphanKind.SourceMaterial) + Bytes(OrphanKind.Unreferenced);

    public int ReclaimableCount =>
        Count(OrphanKind.SourceMaterial) + Count(OrphanKind.Unreferenced);
}

/// <summary>Everything the orphan sweep found across the library.</summary>
public sealed class OrphanReport
{
    public List<ModOrphans> Mods { get; init; } = [];

    /// <summary>False when the sweep did not run, in which case the UI says so rather than "none".</summary>
    //
    // The distinction matters more than it looks. "No orphans found" and "nobody looked" are the
    // same empty list, and reporting the second as the first would be telling someone their
    // library is clean on the strength of having not checked.
    public bool Ran { get; init; }

    public string Note { get; init; } = "";

    /// <summary>Every byte in every mod folder, as opposed to every byte any option refers to.</summary>
    public long FolderBytes { get; init; }

    public long ReferencedBytes { get; init; }

    public int FolderFiles { get; init; }

    public long ReclaimableBytes
    {
        get
        {
            long total = 0;

            foreach (var mod in Mods) total += mod.ReclaimableBytes;

            return total;
        }
    }

    public int ReclaimableCount
    {
        get
        {
            var n = 0;

            foreach (var mod in Mods) n += mod.ReclaimableCount;

            return n;
        }
    }

    /// <summary>How many mods have anything worth clearing out.</summary>
    public int ModsWithOrphans
    {
        get
        {
            var n = 0;

            foreach (var mod in Mods)
                if (mod.ReclaimableCount > 0) n++;

            return n;
        }
    }

    public static OrphanReport Skipped(string note) => new() { Note = note };
}
