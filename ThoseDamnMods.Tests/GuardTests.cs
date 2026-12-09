using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Tests;

/// <summary>Every refusal the gateway relies on, hammered without a game.</summary>
//
// These are the rules that stop the plugin doing damage, and they are also the rules least able to
// be checked by running it once and watching it work. A guard that silently allows something is
// indistinguishable from a guard that works, right up until the day it matters.
public static class GuardTests
{
    private static readonly Guid Collection = Guid.Parse("11111111-2222-3333-4444-555555555555");

    public static void Run()
    {
        ArgumentOrderGatesEverything();
        PathsThatWouldBreakTheTree();
        PathsThatAreFine();
        EnablingRefusesUntilTheFlagIsUnderstood();
        DeletingNeedsAFreshTicket();
        DeletingNeedsABackup();
        PrefixesAreComparedBySegment();
        FoldersAreMatchedBySegment();
        RehearsalFindsTheSameRefusals();
    }

    // ------------------------------------------------------------------ SetPath

    private static void ArgumentOrderGatesEverything()
    {
        Harness.Case("no path is sent until the probe has settled the argument order");

        var unconfirmed = Guards.SetPath("Mod", "Authors/Someone/Mod", "", false);

        Harness.Check("a perfectly good path is still refused", !unconfirmed.Ok);
        Harness.Check("and the refusal says to run the probe",
            unconfirmed.Refusal.Contains("probe", StringComparison.OrdinalIgnoreCase));

        // The order check comes before everything else on purpose: a refusal for a bad path would
        // hide the fact that the plugin was about to guess at the argument order.
        var alsoBad = Guards.SetPath("", "", "", false);

        Harness.Check("and it is reported before any other fault",
            !alsoBad.Ok && alsoBad.Refusal.Contains("probe", StringComparison.OrdinalIgnoreCase));
    }

    private static void PathsThatWouldBreakTheTree()
    {
        Harness.Case("paths Penumbra should never be asked to take");

        Refused("no mod folder", Guards.SetPath("", "Authors/A/M", "", true));
        Refused("a folder name that is really a path", Guards.SetPath("a/b", "Authors/A/M", "", true));
        Refused("a folder name with a backslash", Guards.SetPath("a\\b", "Authors/A/M", "", true));
        Refused("an empty target", Guards.SetPath("Mod", "", "", true));
        Refused("whitespace as a target", Guards.SetPath("Mod", "   ", "", true));
        Refused("a backslash in the target", Guards.SetPath("Mod", "Authors\\A\\M", "", true));
        Refused("a leading separator", Guards.SetPath("Mod", "/Authors/A/M", "", true));
        Refused("a trailing separator", Guards.SetPath("Mod", "Authors/A/M/", "", true));
        Refused("an empty folder in the middle", Guards.SetPath("Mod", "Authors//M", "", true));

        var deep = string.Join("/", Repeat("a", PathRules.MaxSegments + 1));

        Refused($"{PathRules.MaxSegments + 1} folders deep", Guards.SetPath("Mod", deep, "", true));

        // Deliberately under the segment cap so it is the whole-path cap that bites, not a long
        // folder name. Penumbra writes these paths into its own JSON, so both caps are real.
        var wide = string.Join("/", Repeat(new string('a', 60), 5));

        Refused($"{wide.Length} characters long", Guards.SetPath("Mod", wide, "", true));

        // Not a sanitiser. If a path arrives that the path rules would have changed, something built
        // it without going through them, and that is a bug to show rather than to quietly fix.
        Refused("a folder with a colon in it", Guards.SetPath("Mod", "Authors/A:B/M", "", true));
        Refused("a folder ending in a dot", Guards.SetPath("Mod", "Authors/A./M", "", true));
        Refused("a reserved Windows name", Guards.SetPath("Mod", "Authors/CON/M", "", true));

        Refused("a move to where the mod already is",
            Guards.SetPath("Mod", "Authors/A/M", "Authors/A/M", true));
    }

    private static void PathsThatAreFine()
    {
        Harness.Case("paths that are fine are allowed through");

        Allowed("an ordinary three-folder path", Guards.SetPath("Mod", "Authors/A/M", "", true));
        Allowed("a single folder", Guards.SetPath("Mod", "M", "", true));

        // The author "Applenzo | Holo" sanitises to one segment, and the guard must agree that the
        // result is already clean rather than object to the underscores it produced.
        Allowed("a sanitised author with a pipe in it",
            Guards.SetPath("Mod", "Authors/" + PathRules.Sanitise("Applenzo | Holo") + "/M", "", true));

        Allowed("a square-bracketed folder name of the kind this library is full of",
            Guards.SetPath("Mod", "Authors/A/[Pocky] Chainveil Halter [LavaBod]", "", true));

        // A probe calls SetModPath with the mod's own current path, so the no-change refusal has to
        // be waivable. That one call is the whole point of the probe.
        Allowed("the probe's deliberate no-op",
            Guards.SetPath("Mod", "Authors/A/M", "Authors/A/M", true, expectChange: false));
    }

    // ------------------------------------------------------------------ SetEnabled

    private static void EnablingRefusesUntilTheFlagIsUnderstood()
    {
        Harness.Case("nothing is switched off until TrySetMod's flag is understood");

        var unknown = Guards.SetEnabled(Collection, "Mod", TrySetModMeaning.Unknown);

        Harness.Check("an unsettled flag refuses outright", !unknown.Ok);

        // The dangerous case, and the reason this guard exists: if the flag means inherit, passing
        // false to switch a mod off would stop it inheriting and leave it on - across a library of
        // eight hundred, hundreds switched on at once in collections the user is wearing.
        var inherit = Guards.SetEnabled(Collection, "Mod", TrySetModMeaning.Inherit);

        Harness.Check("a flag that turned out to mean inheritance also refuses", !inherit.Ok);
        Harness.Check("and says so rather than blaming the probe",
            inherit.Refusal.Contains("inheritance", StringComparison.OrdinalIgnoreCase));

        Refused("Penumbra's empty collection",
            Guards.SetEnabled(Guid.Empty, "Mod", TrySetModMeaning.Enabled));

        Refused("a folder name that is really a path",
            Guards.SetEnabled(Collection, "a/b", TrySetModMeaning.Enabled));

        Refused("no folder name at all",
            Guards.SetEnabled(Collection, " ", TrySetModMeaning.Enabled));

        Allowed("a real collection and a real mod once the flag is known",
            Guards.SetEnabled(Collection, "Mod", TrySetModMeaning.Enabled));
    }

    // ------------------------------------------------------------------ Delete

    private static void DeletingNeedsAFreshTicket()
    {
        Harness.Case("deleting is step two, and the ticket is what proves step one happened");

        const long now = 1_765_000_000_000;

        Refused("no ticket at all", Guards.Delete(null, "Mod", now, Backed("Mod")));

        Refused("a ticket for a different mod",
            Guards.Delete(Ticket(now, directory: "Other"), "Mod", now, Backed("Mod")));

        Refused("a ticket from an earlier scan",
            Guards.Delete(Ticket(now - 60_000), "Mod", now, Backed("Mod")));

        Refused("a ticket with no scan behind it at all",
            Guards.Delete(Ticket(0), "Mod", now, Backed("Mod")));

        Refused("a mod that is still in service",
            Guards.Delete(Ticket(now, usage: UnusedTier.Used), "Mod", now, Backed("Mod")));

        // Tier two is the genuinely forgotten pile, and it is still switched on somewhere. Deleting
        // one of those is a different decision from deleting something switched off everywhere.
        Refused("a mod on only in a collection nothing is assigned to",
            Guards.Delete(Ticket(now, usage: UnusedTier.OnlyInUnassigned), "Mod", now, Backed("Mod")));

        Refused("a mod that has not been filed away yet",
            Guards.Delete(Ticket(now, path: "Authors/Someone/Mod"), "Mod", now, Backed("Mod")));

        Refused("no unused folder configured to check against",
            Guards.Delete(Ticket(now, prefix: ""), "Mod", now, Backed("Mod")));

        Refused("a mod sat at the top of the tree with no folder at all",
            Guards.Delete(Ticket(now, path: "Mod"), "Mod", now, Backed("Mod")));

        Allowed("switched off everywhere and filed under the unused folder",
            Guards.Delete(Ticket(now), "Mod", now, Backed("Mod")));

        Allowed("and from a deeper spot under the same folder",
            Guards.Delete(Ticket(now, path: "_Unused/Authors/Someone/Mod"), "Mod", now, Backed("Mod")));
    }

    /// <summary>
    /// Nothing is deleted that is not already sitting in a backup we wrote and read back.
    /// </summary>
    //
    // The last line of defence, and the only one that survives the plugin being wrong about
    // everything else. A mod that was switched off everywhere, filed away, ticked, confirmed and
    // typed out is still not deleted if it is not in the archive — so a backup that silently
    // skipped a mod costs that mod nothing.
    private static void DeletingNeedsABackup()
    {
        Harness.Case("nothing is deleted unless it is proved to be in a backup");

        const long now = 1_765_000_000_000;

        // Every other condition is satisfied in all three of these; only the backup differs.
        Refused("a perfect ticket with nothing backed up at all",
            Guards.Delete(Ticket(now), "Mod", now, new HashSet<string>()));

        Refused("a backup that holds some other mod",
            Guards.Delete(Ticket(now), "Mod", now, Backed("Other")));

        Harness.Check("and the refusal says what is missing",
            Guards.Delete(Ticket(now), "Mod", now, Backed("Other"))
                .Refusal.Contains("backup", StringComparison.OrdinalIgnoreCase));

        Allowed("a mod the backup accounted for", Guards.Delete(Ticket(now), "Mod", now, Backed("Mod")));

        // The archive names mods by Penumbra's folder, which comes off a filesystem, so the set it
        // is checked against has to be case-insensitive or a correct backup would read as missing.
        Allowed("however the folder name was cased",
            Guards.Delete(Ticket(now), "Mod", now, Backed("mod")));
    }

    /// <summary>A backup holding exactly these mod folders, as the archiver reports one.</summary>
    private static HashSet<string> Backed(params string[] directories) =>
        new(directories, StringComparer.OrdinalIgnoreCase);

    private static void PrefixesAreComparedBySegment()
    {
        Harness.Case("the unused folder is matched as a folder, not as a prefix of a string");

        Harness.Check("the folder itself counts", Guards.UnderPrefix("_Unused/Mod", "_Unused"));
        Harness.Check("case does not matter", Guards.UnderPrefix("_unused/Mod", "_Unused"));

        // The reason this is not StartsWith. A folder somebody happened to call "_Unusedish" would
        // otherwise be treated as the plugin's own quarantine folder, and its mods deletable.
        Harness.Check("a folder that merely starts the same does not",
            !Guards.UnderPrefix("_Unusedish/Mod", "_Unused"));

        Harness.Check("nor does the folder deeper down",
            !Guards.UnderPrefix("Authors/_Unused/Mod", "_Unused"));

        Harness.Check("a bare name with no folder is not under anything",
            !Guards.UnderPrefix("_Unused", "_Unused"));

        Harness.Check("an empty path is not under anything", !Guards.UnderPrefix("", "_Unused"));
        Harness.Check("nor is anything under an empty prefix", !Guards.UnderPrefix("_Unused/M", ""));
    }

    /// <summary>
    /// Whether a mod is in a given folder, which is what protects another plugin's folder.
    /// </summary>
    //
    // Unlike UnderPrefix this folder may itself be several segments deep, which is what lets a sort
    // be pointed at "outfits/Lirael" rather than only at the top of the tree. The two share the
    // same reason for comparing segments: a folder that merely starts the same is a different folder.
    private static void FoldersAreMatchedBySegment()
    {
        Harness.Case("a mod is in a folder, or it is not, by whole folder names");

        Harness.Check("a mod directly in it", Guards.InFolder("Heliosphere/Mod", "Heliosphere"));

        Harness.Check("a mod further down inside it",
            Guards.InFolder("Heliosphere/packs/Mod", "Heliosphere"));

        Harness.Check("a folder several segments deep",
            Guards.InFolder("outfits/Lirael/Mod", "outfits/Lirael"));

        Harness.Check("and the folder above that one holds it too",
            Guards.InFolder("outfits/Lirael/Mod", "outfits"));

        // The case the user asked for by name, and the reason none of this is StartsWith.
        Harness.Check("a folder that merely starts the same is a different folder",
            !Guards.InFolder("Heliosphere stuff/Mod", "Heliosphere"));

        Harness.Check("so is one with the name deeper down",
            !Guards.InFolder("mine/Heliosphere/Mod", "Heliosphere"));

        Harness.Check("case does not matter on either side",
            Guards.InFolder("heliosphere/Mod", "Heliosphere"));

        // A mod's own leaf is not part of its folder. Without this, a mod that happened to be
        // named "Heliosphere" and sat at the root would read as being inside that folder.
        Harness.Check("a mod's own name is not one of its folders",
            !Guards.InFolder("Heliosphere", "Heliosphere"));

        Harness.Check("a mod Penumbra has never filed is in no folder",
            !Guards.InFolder("Mod", "Heliosphere"));

        // Empty means the whole library, which is what makes "no scope" the default rather than a
        // separate code path everywhere a scope is checked.
        Harness.Check("and an empty folder means every mod", Guards.InFolder("anything/Mod", ""));
        Harness.Check("including one that has never been filed", Guards.InFolder("Mod", ""));

        var guards = new HashSet<string>(["Heliosphere", "outfits/Lirael"],
            StringComparer.OrdinalIgnoreCase);

        Harness.Check("any of several folders counts",
            Guards.InAnyFolder("outfits/Lirael/Mod", guards));

        Harness.Check("while a mod in none of them does not",
            !Guards.InAnyFolder("outfits/Mod", guards));

        // Nothing protected has to mean nothing protected. An empty set reading as "everything"
        // would turn an empty list in the config into a plugin that moves nothing at all.
        Harness.Check("and an empty set protects nothing",
            !Guards.InAnyFolder("Heliosphere/Mod", new HashSet<string>()));
    }

    // ------------------------------------------------------------------ Reload and Rehearse

    private static void RehearsalFindsTheSameRefusals()
    {
        Harness.Case("the preview can rehearse a plan and show what would be refused");

        Refused("reloading nothing", Guards.Reload(" "));
        Allowed("reloading a real mod", Guards.Reload("Mod"));

        var rows = new List<MoveRow>
        {
            new() { Directory = "Good", To = "Authors/A/Good", Kind = MoveKind.Move },
            new() { Directory = "Bad", To = "Authors/A:B/Bad", Kind = MoveKind.Move },

            // A row that is not moving cannot be refused, so it is not rehearsed either.
            new() { Directory = "Dirty", To = "Authors/A:B/Dirty", Kind = MoveKind.Skip },
        };

        var refusals = Guards.Rehearse(rows, true);

        Harness.Equal("one refusal", 1, refusals.Count);
        Harness.Check("and it names the offending mod", refusals[0].StartsWith("Bad:", StringComparison.Ordinal));

        var unconfirmed = Guards.Rehearse(rows, false);

        Harness.Equal("without the probe, every mover is refused", 2, unconfirmed.Count);
    }

    // ------------------------------------------------------------------ helpers

    private static DeleteTicket Ticket(
        long snapshot,
        string directory = "Mod",
        UnusedTier usage = UnusedTier.DisabledEverywhere,
        string path = "_Unused/Mod",
        string prefix = "_Unused") => new()
    {
        Directory = directory,
        ModName = "A Mod",
        CurrentPath = path,
        Usage = usage,
        UnusedPrefix = prefix,
        SnapshotUnixMs = snapshot,
    };

    private static string[] Repeat(string value, int times)
    {
        var parts = new string[times];

        for (var i = 0; i < times; i++) parts[i] = value;

        return parts;
    }

    private static void Refused(string what, Verdict verdict)
    {
        Harness.Check(
            verdict.Ok ? $"refused: {what} (but it was allowed)" : $"refused: {what}",
            !verdict.Ok);

        if (!verdict.Ok) Harness.Check($"   and says why: {verdict.Refusal}", verdict.Refusal.Length > 10);
    }

    private static void Allowed(string what, Verdict verdict)
    {
        Harness.Check(
            verdict.Ok ? $"allowed: {what}" : $"allowed: {what} (refused — {verdict.Refusal})",
            verdict.Ok);
    }
}
