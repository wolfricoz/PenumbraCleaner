using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Analysis;

/// <summary>Decides whether a file in a mod folder is referred to, and what it is if not.</summary>
//
// Pure, and separated from the disk walk for the usual reason: the rules are where the mistakes
// would be, and a rule that decides a file is disposable had better be testable without needing a
// hundred and forty gigabytes of mods to hand.
//
// The one rule that matters more than the rest: anything this cannot confidently classify comes
// back as referenced. A file wrongly called an orphan is a file somebody might delete.
public static class OrphanRules
{
    /// <summary>Files Penumbra itself owns, which are never orphans whatever refers to them.</summary>
    //
    // meta.json is the mod. default_mod.json and the group files are the legacy layout, which this
    // library no longer uses but other people's do. sort_order.json and the filesystem files turn
    // up in folders copied out of older Penumbra installs.
    private static readonly HashSet<string> PenumbrasOwn = new(StringComparer.OrdinalIgnoreCase)
    {
        "meta.json",
        "default_mod.json",
        "sort_order.json",
        "mod.json",
    };

    /// <summary>Extensions the game cannot load, so a file with one is never in use.</summary>
    //
    // These are the find that makes the sweep worth running. Authors leave their working files in
    // the mod folder - a layered .psd beside the .tex it was flattened into, the original download
    // .zip, a .blend of the mesh - and every one of them is dead weight that Penumbra ships around
    // in its mod directory forever. They are also usually the biggest files in the folder.
    private static readonly HashSet<string> NeverLoadable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".psd", ".psb", ".xcf", ".blend", ".blend1", ".fbx", ".obj", ".max", ".ma", ".mb",
        ".zip", ".7z", ".rar", ".pmp", ".ttmp", ".ttmp2", ".gz", ".tar",
        ".txt", ".md", ".rtf", ".pdf", ".doc", ".docx", ".url", ".lnk", ".html", ".htm",
        ".db", ".ini", ".log", ".bat", ".cmd", ".ps1", ".exe", ".dll",
        ".xlsx", ".csv", ".ds_store",
    };

    /// <summary>Image formats that are preview art rather than anything the game reads.</summary>
    //
    // Kept apart from NeverLoadable only so the reason shown to the user is accurate: the game
    // reads .tex and .atex, never .png or .jpg, so a loose image is preview art or a working file.
    private static readonly HashSet<string> PreviewImages = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tga", ".tiff", ".tif",
    };

    /// <summary>
    /// What one file in a mod folder is, given everything the mod's options refer to.
    ///
    /// Returns null for a file that is referred to, or that belongs to Penumbra, in which case it
    /// is not an orphan at all and nothing should be said about it.
    /// </summary>
    public static OrphanKind? Classify(
        string relative,
        IReadOnlySet<string> referenced,
        string previewImage)
    {
        var path = Normalise(relative);

        if (path.Length == 0) return null;

        if (referenced.Contains(path)) return null;

        var name = Leaf(path);

        if (PenumbrasOwn.Contains(name)) return null;

        // The legacy option files, whose names Penumbra builds from a sanitised group name. Matched
        // by shape rather than reconstructed, because the sanitised half is Penumbra's business and
        // guessing at it is how a real option file gets called junk.
        if (name.StartsWith("group_", StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return null;

        // meta.json names its own preview, and no container ever refers to it. Compared after
        // normalising both sides because meta.json writes relative paths with backslashes.
        if (previewImage.Length > 0
            && string.Equals(path, Normalise(previewImage), StringComparison.OrdinalIgnoreCase))
            return OrphanKind.Preview;

        var extension = Extension(name);

        // Penumbra writes these when it migrates a mod's format. The file is the only remaining
        // copy of what the mod was before, which is exactly why it is reported and never tidied.
        if (extension.Equals(".bak", StringComparison.OrdinalIgnoreCase))
            return OrphanKind.PenumbraBackup;

        if (NeverLoadable.Contains(extension) || PreviewImages.Contains(extension))
            return OrphanKind.SourceMaterial;

        return OrphanKind.Unreferenced;
    }

    /// <summary>Every mod-relative path a mod's options refer to, normalised for comparing.</summary>
    //
    // Built from the containers rather than from the measured file sizes, because a referenced file
    // that is missing from disk still counts as referenced: it means the mod is broken, which the
    // Problems tab already says, not that some other file is spare.
    public static HashSet<string> Referenced(IReadOnlyList<ModContainer> containers)
    {
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var container in containers)
        foreach (var relative in container.Files.Values)
        {
            var path = Normalise(relative);

            if (path.Length > 0) referenced.Add(path);
        }

        return referenced;
    }

    /// <summary>A mod-relative path in one form, so the two sides can be compared at all.</summary>
    //
    // meta.json writes "textures\\body\\skin.tex" and a directory walk produces the same path with
    // forward slashes, or the other way round depending on who wrote it. Leading separators and
    // "./" turn up in hand-edited files.
    public static string Normalise(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return "";

        var path = relative.Trim().Replace('\\', '/');

        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];

        path = path.TrimStart('/');

        // Collapse doubled separators, which a concatenated path picks up and which would make two
        // spellings of the same file look like two files.
        while (path.Contains("//", StringComparison.Ordinal))
            path = path.Replace("//", "/", StringComparison.Ordinal);

        return path.TrimEnd('/');
    }

    private static string Leaf(string path)
    {
        var slash = path.LastIndexOf('/');

        return slash >= 0 ? path[(slash + 1)..] : path;
    }

    private static string Extension(string name)
    {
        var dot = name.LastIndexOf('.');

        return dot > 0 ? name[dot..] : "";
    }

    /// <summary>A short reason, so every row in the report explains itself.</summary>
    public static string Why(OrphanKind kind) => kind switch
    {
        OrphanKind.SourceMaterial =>
            "the game cannot load this format, so nothing has ever read it",
        OrphanKind.Unreferenced =>
            "a game asset that none of this mod's options refer to",
        OrphanKind.PenumbraBackup =>
            "Penumbra's own copy of this mod from before a format change — the only one left",
        OrphanKind.Preview =>
            "the preview image meta.json names, shown in Penumbra's own list",
        _ => "",
    };

    public static string Label(OrphanKind kind) => kind switch
    {
        OrphanKind.SourceMaterial => "not loadable",
        OrphanKind.Unreferenced => "unreferenced",
        OrphanKind.PenumbraBackup => "Penumbra backup",
        OrphanKind.Preview => "preview",
        _ => "?",
    };
}
