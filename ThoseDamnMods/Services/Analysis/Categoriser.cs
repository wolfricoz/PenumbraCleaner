using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Analysis;

/// <summary>Decides what a mod mostly changes, for filing it by type.</summary>
//
// Two sources, in order. Penumbra's changed-item icons are authoritative when we can read them, but
// their payload shape is undocumented, so the fallback has to be good on its own: game paths.
//
// Path matching is the more reliable of the two in practice. An icon tells you a mod touches a
// body slot; the path tells you it is a hair model rather than a hat, which is the distinction
// somebody browsing a folder tree actually wants.
//
// Pure, so the tests cover the whole table without a game running.
public static class Categoriser
{
    /// <summary>What a mod was categorised as, and how confidently.</summary>
    public readonly record struct Verdict(ModCategory Category, string Subcategory, string Basis);

    /// <summary>
    /// Categorises a mod from its icons and its game paths.
    ///
    /// Icons decide only when the paths say nothing, because a mod's paths describe what it replaces
    /// while an icon describes which item that affects - and the same icon covers a hat and a hairpin.
    /// </summary>
    public static Verdict Categorise(IReadOnlyList<string> gamePaths, IReadOnlyList<ChangedItemIcon> icons)
    {
        var byPath = FromPaths(gamePaths);

        if (byPath.Category != ModCategory.Unknown) return byPath;

        var byIcon = FromIcons(icons);

        return byIcon.Category != ModCategory.Unknown ? byIcon : byPath;
    }

    // ------------------------------------------------------------------ game paths

    /// <summary>
    /// Counts every path against the pattern table and takes the category covering the most.
    ///
    /// A mod is routinely a hair model plus its textures plus a metadata edit, so the modal
    /// category is the honest answer rather than whatever the first path happened to be.
    /// </summary>
    public static Verdict FromPaths(IReadOnlyList<string> gamePaths)
    {
        if (gamePaths.Count == 0) return new Verdict(ModCategory.Unknown, "", "no files");

        var counts = new Dictionary<ModCategory, int>();
        var subcounts = new Dictionary<(ModCategory, string), int>();
        var swapOnly = true;
        var metaOnly = true;

        foreach (var raw in gamePaths)
        {
            // Entries are tagged by group and option and may describe a swap or a metadata digest
            // rather than a file. Take the part that looks like a game path.
            var path = LastPathLike(raw);

            if (path.Length == 0) continue;

            var isSwap = raw.Contains("=>", StringComparison.Ordinal);
            var isMeta = raw.Contains("\u001fmeta\u001f", StringComparison.Ordinal);

            if (!isSwap) swapOnly = false;
            if (!isMeta) metaOnly = false;
            if (isMeta) continue;

            var (category, sub) = Classify(path);

            if (category == ModCategory.Unknown) continue;

            counts[category] = counts.GetValueOrDefault(category) + 1;

            if (sub.Length > 0)
                subcounts[(category, sub)] = subcounts.GetValueOrDefault((category, sub)) + 1;
        }

        if (counts.Count == 0)
        {
            if (metaOnly) return new Verdict(ModCategory.Metadata, "", "metadata only");
            if (swapOnly) return new Verdict(ModCategory.Swap, "", "file swaps only");

            return new Verdict(ModCategory.Unknown, "", "no recognised paths");
        }

        var best = ModCategory.Unknown;
        var bestCount = -1;

        // Ties break on the enum's own order, so the answer does not depend on dictionary ordering.
        foreach (var pair in counts)
        {
            if (pair.Value < bestCount) continue;
            if (pair.Value == bestCount && (int)pair.Key >= (int)best) continue;

            best = pair.Key;
            bestCount = pair.Value;
        }

        var bestSub = "";
        var bestSubCount = 0;

        foreach (var pair in subcounts)
        {
            if (pair.Key.Item1 != best) continue;
            if (pair.Value < bestSubCount) continue;
            if (pair.Value == bestSubCount
                && string.CompareOrdinal(pair.Key.Item2, bestSub) >= 0) continue;

            bestSub = pair.Key.Item2;
            bestSubCount = pair.Value;
        }

        return new Verdict(best, bestSub, $"{bestCount} of {gamePaths.Count} path(s)");
    }

    /// <summary>Pulls the rightmost game-path-looking piece out of a tagged set entry.</summary>
    private static string LastPathLike(string entry)
    {
        var parts = entry.Split('\u001f');

        for (var i = parts.Length - 1; i >= 0; i--)
        {
            var part = parts[i];

            if (part.Length == 0 || part == "=>" || part == "meta") continue;
            if (part.Contains('/')) return part;
        }

        return parts.Length > 0 ? parts[^1] : "";
    }

    /// <summary>
    /// The pattern table. First match wins, so the order is the specification.
    ///
    /// Equipment is checked before the generic character paths because a hat lives under
    /// chara/equipment while a hairstyle lives under chara/human, and both start with "chara/".
    /// </summary>
    public static (ModCategory Category, string Subcategory) Classify(string path)
    {
        // Extension first, because a few of them settle the matter whatever folder they sit in.
        // An animation lives under chara/human for the race it animates, and a weapon's effects
        // live under chara/weapon - so matching the folder first would call a .pap a skin mod and
        // a .avfx a weapon.
        if (path.EndsWith(".pap", StringComparison.Ordinal)) return (ModCategory.Animation, "");
        if (path.EndsWith(".avfx", StringComparison.Ordinal)) return (ModCategory.Vfx, "");
        if (path.EndsWith(".scd", StringComparison.Ordinal)) return (ModCategory.Audio, "");

        if (path.EndsWith(".shpk", StringComparison.Ordinal)
            || path.StartsWith("shader/", StringComparison.Ordinal)
            || path.StartsWith("penumbra/shpk_devkit/", StringComparison.Ordinal))
            return (ModCategory.Shader, "");

        if (path.StartsWith("chara/equipment/", StringComparison.Ordinal)
            || path.StartsWith("chara/accessory/", StringComparison.Ordinal))
            return (ModCategory.Gear, GearSlot(path));

        if (path.StartsWith("chara/weapon/", StringComparison.Ordinal))
            return (ModCategory.Weapon, "");

        if (path.StartsWith("chara/human/", StringComparison.Ordinal))
        {
            if (path.Contains("/obj/hair/", StringComparison.Ordinal)) return (ModCategory.Hair, "");
            if (path.Contains("/obj/face/", StringComparison.Ordinal)) return (ModCategory.Face, "");
            if (path.Contains("/obj/tail/", StringComparison.Ordinal)) return (ModCategory.Tail, "");
            if (path.Contains("/obj/zear/", StringComparison.Ordinal)) return (ModCategory.Ears, "");
            if (path.Contains("/skeleton/", StringComparison.Ordinal)) return (ModCategory.Skeleton, "");

            return (ModCategory.Customisation, "");
        }

        if (path.StartsWith("chara/common/", StringComparison.Ordinal))
            return (ModCategory.Customisation, "");

        if (path.StartsWith("chara/monster/", StringComparison.Ordinal))
            return (ModCategory.Monster, "");

        if (path.StartsWith("chara/demihuman/", StringComparison.Ordinal))
            return (ModCategory.Demihuman, "");

        if (path.StartsWith("chara/action/", StringComparison.Ordinal)
            || path.StartsWith("chara/animation/", StringComparison.Ordinal))
            return (ModCategory.Animation, "");

        if (path.StartsWith("chara/xls/", StringComparison.Ordinal))
            return (ModCategory.Metadata, "");

        // Anything else under chara/ is still a change to a character. This catches the virtual
        // paths the body-mod ecosystems invent for their own overlays - "chara/bibo_viera_base.tex"
        // and the like - which are skin and tattoo textures and belong with customisation rather
        // than in an Unknown bucket.
        if (path.StartsWith("chara/", StringComparison.Ordinal))
            return (ModCategory.Customisation, "");

        if (path.StartsWith("bgcommon/hou/", StringComparison.Ordinal))
            return (ModCategory.Housing, "");

        if (path.StartsWith("bg/", StringComparison.Ordinal)
            || path.StartsWith("bgcommon/", StringComparison.Ordinal))
            return (ModCategory.Environment, "");

        if (path.StartsWith("ui/icon/", StringComparison.Ordinal))
            return (ModCategory.UiIcon, "");

        if (path.StartsWith("ui/", StringComparison.Ordinal))
            return (ModCategory.Ui, "");

        if (path.StartsWith("vfx/", StringComparison.Ordinal))
            return (ModCategory.Vfx, "");

        if (path.StartsWith("sound/", StringComparison.Ordinal)
            || path.StartsWith("music/", StringComparison.Ordinal))
            return (ModCategory.Audio, "");

        if (path.StartsWith("common/font/", StringComparison.Ordinal))
            return (ModCategory.Font, "");

        return (ModCategory.Unknown, "");
    }

    /// <summary>
    /// Which body slot an equipment path is for, from the suffix the game uses.
    ///
    /// These five-letter suffixes are the game's own naming, not a guess: a model path ends
    /// _met for head, _top for body, _glv for hands, _dwn for legs, _sho for feet.
    /// </summary>
    public static string GearSlot(string path)
    {
        if (path.Contains("_met", StringComparison.Ordinal)) return "Head";
        if (path.Contains("_top", StringComparison.Ordinal)) return "Body";
        if (path.Contains("_glv", StringComparison.Ordinal)) return "Hands";
        if (path.Contains("_dwn", StringComparison.Ordinal)) return "Legs";
        if (path.Contains("_sho", StringComparison.Ordinal)) return "Feet";
        if (path.Contains("_ear", StringComparison.Ordinal)) return "Ears";
        if (path.Contains("_nek", StringComparison.Ordinal)) return "Neck";
        if (path.Contains("_wrs", StringComparison.Ordinal)) return "Wrists";
        if (path.Contains("_rir", StringComparison.Ordinal)
            || path.Contains("_ril", StringComparison.Ordinal)) return "Rings";

        return "";
    }

    // ------------------------------------------------------------------ icons

    /// <summary>Falls back to the modal changed-item icon when the paths said nothing.</summary>
    public static Verdict FromIcons(IReadOnlyList<ChangedItemIcon> icons)
    {
        if (icons.Count == 0) return new Verdict(ModCategory.Unknown, "", "no changed items");

        var counts = new Dictionary<ChangedItemIcon, int>();

        foreach (var icon in icons)
        {
            if (icon == ChangedItemIcon.None) continue;

            counts[icon] = counts.GetValueOrDefault(icon) + 1;
        }

        if (counts.Count == 0) return new Verdict(ModCategory.Unknown, "", "no usable icons");

        var best = ChangedItemIcon.Unknown;
        var bestCount = -1;

        foreach (var pair in counts)
        {
            if (pair.Value < bestCount) continue;
            if (pair.Value == bestCount && (int)pair.Key >= (int)best) continue;

            best = pair.Key;
            bestCount = pair.Value;
        }

        var (category, sub) = MapIcon(best);

        return new Verdict(category, sub, $"icon {best} on {bestCount} of {icons.Count} item(s)");
    }

    public static (ModCategory Category, string Subcategory) MapIcon(ChangedItemIcon icon) => icon switch
    {
        ChangedItemIcon.Head => (ModCategory.Gear, "Head"),
        ChangedItemIcon.Body => (ModCategory.Gear, "Body"),
        ChangedItemIcon.Hands => (ModCategory.Gear, "Hands"),
        ChangedItemIcon.Legs => (ModCategory.Gear, "Legs"),
        ChangedItemIcon.Feet => (ModCategory.Gear, "Feet"),
        ChangedItemIcon.Ears => (ModCategory.Gear, "Ears"),
        ChangedItemIcon.Neck => (ModCategory.Gear, "Neck"),
        ChangedItemIcon.Wrists => (ModCategory.Gear, "Wrists"),
        ChangedItemIcon.Finger => (ModCategory.Gear, "Rings"),
        ChangedItemIcon.Mainhand => (ModCategory.Weapon, "Mainhand"),
        ChangedItemIcon.Offhand => (ModCategory.Weapon, "Offhand"),
        ChangedItemIcon.Customization => (ModCategory.Customisation, ""),
        ChangedItemIcon.Monster => (ModCategory.Monster, ""),
        ChangedItemIcon.Demihuman => (ModCategory.Demihuman, ""),
        ChangedItemIcon.Action => (ModCategory.Animation, "Action"),
        ChangedItemIcon.Emote => (ModCategory.Animation, "Emote"),
        _ => (ModCategory.Unknown, ""),
    };

    /// <summary>A short label for the UI and for folder names.</summary>
    public static string Label(ModCategory category) => category switch
    {
        ModCategory.UiIcon => "UI icon",
        ModCategory.Ui => "UI",
        ModCategory.Vfx => "VFX",
        _ => category.ToString(),
    };
}
