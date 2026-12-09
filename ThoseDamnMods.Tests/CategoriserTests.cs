using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;
using static ThoseDamnMods.Tests.Harness;

namespace ThoseDamnMods.Tests;

/// <summary>Checks the path table and the icon fallback agree with real game paths.</summary>
public static class CategoriserTests
{
    public static void Run()
    {
        Paths();
        GearSlots();
        Modal();
        Icons();
        Precedence();
    }

    private static void Paths()
    {
        Case("categoriser: the path table");

        Expect("a hat is gear", ModCategory.Gear,
            "chara/equipment/e0123/model/c0101e0123_met.mdl");

        Expect("a ring is gear", ModCategory.Gear,
            "chara/accessory/a0001/model/c0101a0001_rir.mdl");

        Expect("a weapon", ModCategory.Weapon, "chara/weapon/w0101/obj/body/b0001/model/w0101b0001.mdl");

        // The distinction the whole table exists for: a hairstyle and a hat both start "chara/".
        Expect("hair", ModCategory.Hair, "chara/human/c0101/obj/hair/h0001/model/c0101h0001_hir.mdl");
        Expect("a face", ModCategory.Face, "chara/human/c0101/obj/face/f0001/model/c0101f0001_fac.mdl");
        Expect("a tail", ModCategory.Tail, "chara/human/c0101/obj/tail/t0001/model/c0101t0001_til.mdl");
        Expect("viera ears", ModCategory.Ears, "chara/human/c1801/obj/zear/z0001/model/c1801z0001_zer.mdl");
        Expect("a skeleton", ModCategory.Skeleton, "chara/human/c0101/skeleton/base/b0001/skl_c0101b0001.sklb");

        Expect("skin textures", ModCategory.Customisation, "chara/common/texture/skin_m.tex");
        Expect("other human paths", ModCategory.Customisation, "chara/human/c0101/obj/body/b0001/texture/x.tex");

        Expect("a monster", ModCategory.Monster, "chara/monster/m0001/obj/body/b0001/model/m0001b0001.mdl");
        Expect("a demihuman", ModCategory.Demihuman, "chara/demihuman/d0001/obj/equipment/e0001/model/x.mdl");

        Expect("an animation by folder", ModCategory.Animation, "chara/action/idle.pap");
        Expect("an animation by extension", ModCategory.Animation, "chara/human/c0101/animation/a0001/x.pap");

        Expect("game metadata", ModCategory.Metadata, "chara/xls/equipmentparameter/equipmentparameter.eqp");

        Expect("housing", ModCategory.Housing, "bgcommon/hou/indoor/general/0001/asset/x.sgb");
        Expect("a zone", ModCategory.Environment, "bg/ffxiv/sea_s1/fld/s1f1/texture/x.tex");

        Expect("a UI icon", ModCategory.UiIcon, "ui/icon/051000/051474.tex");
        Expect("other UI", ModCategory.Ui, "ui/uld/charamake.uld");

        Expect("vfx by folder", ModCategory.Vfx, "vfx/common/eff/x.avfx");
        Expect("vfx by extension", ModCategory.Vfx, "chara/weapon/w0101/vfx/eff/vw0001.avfx");

        Expect("audio", ModCategory.Audio, "sound/battle/x.scd");
        Expect("music", ModCategory.Audio, "music/ffxiv/bgm_x.scd");
        Expect("a font", ModCategory.Font, "common/font/font1.tex");

        // Seen in a real library: the Bibo+ ecosystem invents its own virtual paths for skin and
        // tattoo overlays, which match none of the specific chara/ rules.
        Expect("a bibo body overlay", ModCategory.Customisation, "chara/bibo_viera_base.tex");
        Expect("and its normal map", ModCategory.Customisation, "chara/bibo_raen_norm.tex");

        Expect("a shader package", ModCategory.Shader, "shader/sm5/shpk/character.shpk");
        Expect("penumbra's own shader devkit", ModCategory.Shader,
            "penumbra/shpk_devkit/characterglass.json");

        // A .shpk sits under chara/ in some mods, and is still a shader.
        Expect("a shader beats the chara catch-all", ModCategory.Shader, "chara/x/character.shpk");

        Expect("something unrecognised", ModCategory.Unknown, "no/idea/what/this/is.bin");
    }

    private static void Expect(string what, ModCategory expected, string path) =>
        Equal(what, expected, Categoriser.Classify(path).Category);

    private static void GearSlots()
    {
        Case("categoriser: gear slots come off the game's own suffixes");

        Equal("head", "Head", Categoriser.GearSlot("c0101e0123_met.mdl"));
        Equal("body", "Body", Categoriser.GearSlot("c0101e0123_top.mdl"));
        Equal("hands", "Hands", Categoriser.GearSlot("c0101e0123_glv.mdl"));
        Equal("legs", "Legs", Categoriser.GearSlot("c0101e0123_dwn.mdl"));
        Equal("feet", "Feet", Categoriser.GearSlot("c0101e0123_sho.mdl"));
        Equal("rings", "Rings", Categoriser.GearSlot("c0101a0001_ril.mdl"));
        Equal("no suffix is no slot", "", Categoriser.GearSlot("c0101e0123.mdl"));
    }

    private static void Modal()
    {
        Case("categoriser: the modal category wins");

        // A hair mod is a model plus several textures. One stray gear path must not rename the
        // folder it ends up in.
        string[] mostlyHair =
        [
            "chara/human/c0101/obj/hair/h0001/model/c0101h0001_hir.mdl",
            "chara/human/c0101/obj/hair/h0001/texture/a.tex",
            "chara/human/c0101/obj/hair/h0001/texture/b.tex",
            "chara/equipment/e0123/model/c0101e0123_met.mdl",
        ];

        Equal("four paths, three of them hair", ModCategory.Hair,
            Categoriser.FromPaths(mostlyHair).Category);

        Equal("an empty mod is unknown", ModCategory.Unknown,
            Categoriser.FromPaths([]).Category);

        // Tagged entries carry group and option names and a swap or metadata marker. The classifier
        // has to find the game path inside them rather than choking on the tag.
        string[] tagged =
        [
            "Top\u001fCovered\u001fchara/equipment/e0123/model/c0101e0123_top.mdl",
            "Top\u001fOpen\u001fchara/equipment/e0123/model/c0101e0123_top.mdl",
        ];

        Equal("tagged entries are still classified", ModCategory.Gear,
            Categoriser.FromPaths(tagged).Category);

        Equal("and keep their slot", "Body", Categoriser.FromPaths(tagged).Subcategory);

        // A mod that only edits metadata has no files at all.
        Equal("metadata only", ModCategory.Metadata,
            Categoriser.FromPaths(["\u001fmeta\u001fabc123"]).Category);

        Equal("swaps only", ModCategory.Swap,
            Categoriser.FromPaths(["a/b.mdl\u001f=>\u001fc/d.mdl"]).Category);
    }

    private static void Icons()
    {
        Case("categoriser: the icon fallback");

        Equal("a body icon maps to gear", ModCategory.Gear,
            Categoriser.FromIcons([ChangedItemIcon.Body]).Category);

        Equal("and carries the slot", "Body",
            Categoriser.FromIcons([ChangedItemIcon.Body]).Subcategory);

        Equal("an emote is an animation", ModCategory.Animation,
            Categoriser.FromIcons([ChangedItemIcon.Emote]).Category);

        Equal("no icons is unknown", ModCategory.Unknown,
            Categoriser.FromIcons([]).Category);

        Equal("None is not a usable icon", ModCategory.Unknown,
            Categoriser.FromIcons([ChangedItemIcon.None]).Category);

        Equal("the modal icon wins", ModCategory.Weapon,
            Categoriser.FromIcons(
            [
                ChangedItemIcon.Mainhand, ChangedItemIcon.Mainhand, ChangedItemIcon.Head,
            ]).Category);
    }

    private static void Precedence()
    {
        Case("categoriser: paths outrank icons");

        // Penumbra would report a Head icon for a hat-slot hair mod. The path knows better, and the
        // path is what the user sees in the folder tree.
        string[] hair = ["chara/human/c0101/obj/hair/h0001/model/c0101h0001_hir.mdl"];

        Equal("a hair path beats a head icon", ModCategory.Hair,
            Categoriser.Categorise(hair, [ChangedItemIcon.Head]).Category);

        // But when the paths say nothing - a mod that only swaps or only edits metadata - the icon
        // is better than nothing.
        Equal("an icon is used when paths are unrecognised", ModCategory.Gear,
            Categoriser.Categorise(["no/idea.bin"], [ChangedItemIcon.Head]).Category);

        Equal("both silent is unknown", ModCategory.Unknown,
            Categoriser.Categorise(["no/idea.bin"], []).Category);
    }
}
