using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Disk;

namespace ThoseDamnMods.Tests;

/// <summary>The backup taken before a deletion, against a real filesystem.</summary>
//
// The only test in this suite that touches a disk, and deliberately so. Everything else here is a
// claim about a pure function; this is a claim about bytes surviving a round trip, and a backup
// that is wrong is discovered at exactly the moment the mod it was protecting is already gone.
//
// Builds a little mod library in a temp folder, packs it, and then reads the bytes back out of the
// archive and compares them. Nothing is asserted about what the archiver reports that is not also
// checked against what is actually in the zip.
public static class ArchiveTests
{
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "tdmd-tests-" + Guid.NewGuid().ToString("N"));

        try
        {
            TheBytesSurviveTheRoundTrip(root);
            AModThatCannotBePackedIsNotReportedAsBacked(root);
            NamesAreUniqueWithinTheArchive();
        }
        finally
        {
            Scrub(root);
        }
    }

    /// <summary>
    /// A packed mod can be taken back out of the archive byte for byte.
    /// </summary>
    //
    // The whole promise, stated as a check. A .pmp is a zip of the mod's own folder - which is what
    // Penumbra's own ModBackup.Create does - so this reads the inner archive out of the outer one
    // and compares every file against what was written, including one in a subfolder and one with
    // the kind of awkward name this library is full of.
    private static void TheBytesSurviveTheRoundTrip(string root)
    {
        Harness.Case("a mod packed into the backup comes back out byte for byte");

        var library = Path.Combine(root, "library");
        var meta = "{\"FileVersion\":4,\"Name\":\"A Mod\",\"Author\":\"Someone\"}";
        var texture = RandomishBytes(300_000);

        var mod = WriteMod(library, "mod-one", meta, new Dictionary<string, byte[]>
        {
            ["files/thing.tex"] = texture,
            ["files/deeper/other [bracketed].mdl"] = Encoding.UTF8.GetBytes("model bytes"),
        });

        var zip = Path.Combine(root, "backup.zip");

        var result = new ModArchiver().Archive([mod], library, zip, CancellationToken.None);

        Harness.Check("the archive reports success", result.Ok);
        Harness.Check("and it is on disk", File.Exists(zip));
        Harness.Check("the mod is accounted for", result.Backed.Contains("mod-one"));
        Harness.Equal("with nothing to report about it", 0, result.Problems.Count);

        using var outer = ZipFile.OpenRead(zip);

        // The manifest is in there too, so the .pmp files are counted rather than the entries.
        var pmps = new List<ZipArchiveEntry>();

        foreach (var candidate in outer.Entries)
            if (candidate.FullName.EndsWith(".pmp", StringComparison.OrdinalIgnoreCase))
                pmps.Add(candidate);

        Harness.Equal("the archive holds one .pmp", 1, pmps.Count);

        Harness.Check("and a manifest describing it",
            outer.GetEntry("backup.json") is not null);

        var entry = pmps[0];

        Harness.Check("named after the mod and its folder, brackets and all",
            entry.FullName.Contains("A Mod", StringComparison.Ordinal)
            && entry.FullName.Contains("mod-one", StringComparison.Ordinal)
            && entry.FullName.EndsWith(".pmp", StringComparison.Ordinal));

        // Copied out first: an entry stream inside a zip cannot be seeked, and reading a zip needs
        // to seek. This is the same reason the archiver inspects each .pmp before adding it.
        var inner = Path.Combine(root, "inner.pmp");

        using (var from = entry.Open())
        using (var to = File.Create(inner))
            from.CopyTo(to);

        using var pmp = ZipFile.OpenRead(inner);

        Harness.Equal("the .pmp holds all three files", 3, pmp.Entries.Count);

        Harness.Equal("meta.json is at its root, which is what Penumbra insists on",
            meta, Read(pmp, "meta.json"));

        Harness.Check("a large file is identical, byte for byte",
            Same(texture, ReadBytes(pmp, "files/thing.tex")));

        Harness.Equal("and so is one in a subfolder with an awkward name",
            "model bytes", Read(pmp, "files/deeper/other [bracketed].mdl"));
    }

    /// <summary>
    /// A mod the backup could not capture is never reported as backed up.
    /// </summary>
    //
    // This is the case that protects against the worst outcome available: a backup that looks like
    // it worked, and a mod deleted on the strength of it that was never in the file. The guards are
    // handed the Backed set and nothing else, so a mod missing from it cannot be deleted.
    private static void AModThatCannotBePackedIsNotReportedAsBacked(string root)
    {
        Harness.Case("a mod the backup could not capture is not reported as captured");

        var library = Path.Combine(root, "partial");

        var good = WriteMod(library, "good", "{\"FileVersion\":4,\"Name\":\"Good\"}",
            new Dictionary<string, byte[]> { ["a.tex"] = Encoding.UTF8.GetBytes("a") });

        // A folder with no meta.json is not a mod Penumbra would take back, so an archive of it is
        // not a backup. Penumbra says so itself: "Invalid mod archive: No meta.json contained."
        Directory.CreateDirectory(Path.Combine(library, "no-meta"));
        File.WriteAllText(Path.Combine(library, "no-meta", "readme.txt"), "nothing useful");

        var noMeta = Mod("no-meta", "No Meta");

        // And a mod the scan knows about whose folder has since gone. Reachable in practice: the
        // scan is a snapshot, and someone may have deleted the folder by hand since it was taken.
        var vanished = Mod("vanished", "Vanished");

        var zip = Path.Combine(root, "partial.zip");

        var result = new ModArchiver().Archive(
            [good, noMeta, vanished], library, zip, CancellationToken.None);

        Harness.Check("the archive still succeeds for what it could take", result.Ok);
        Harness.Check("the good mod is accounted for", result.Backed.Contains("good"));

        Harness.Check("the one with no meta.json is not",
            !result.Backed.Contains("no-meta"));

        Harness.Check("nor is the one whose folder has gone",
            !result.Backed.Contains("vanished"));

        Harness.Equal("both are reported", 2, result.Problems.Count);

        Harness.Check("and each problem says the mod will not be deleted",
            result.Problems.TrueForAll(p => p.Contains("not be deleted", StringComparison.Ordinal)));

        // The join to the guard: Backed is exactly what decides, so the two that failed are refused
        // even though nothing else about them is wrong.
        Harness.Check("so the guard refuses the one with no meta.json",
            !Guards.Delete(Ticket("no-meta"), "no-meta", 1, result.Backed).Ok);

        Harness.Check("while the good one is allowed",
            Guards.Delete(Ticket("good"), "good", 1, result.Backed).Ok);
    }

    /// <summary>Two mods with the same name do not become one entry in the zip.</summary>
    //
    // A zip can hold two entries with the same name, and what comes out when you extract it is one
    // file. Two mods called "Hair" by two authors is ordinary, so collapsing them would quietly
    // halve a backup.
    private static void NamesAreUniqueWithinTheArchive()
    {
        Harness.Case("two mods wanting the same file name each get their own");

        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var first = ModArchiver.EntryName(Mod("one", "Hair"), taken);
        var second = ModArchiver.EntryName(Mod("two", "Hair"), taken);

        // The names in this library are full of brackets and ampersands, all of them legal in a
        // file name. Penumbra's own path rules would strip them; a backup keeps them.
        var hostile = ModArchiver.EntryName(
            Mod("hs-Houdini", "hs-Houdini [Pythia, Tre & YAB-1.0.0-34I"), taken);

        Harness.Check("an awkward name survives into the file name",
            hostile.Contains("[Pythia, Tre & YAB", StringComparison.Ordinal));

        // These are the ones Windows will not accept, and they have to go somewhere.
        var illegal = ModArchiver.EntryName(Mod("slashes", "a/b:c*d?e"), taken);

        Harness.Check("while the ones a filesystem refuses are replaced",
            !illegal.Contains('/') && !illegal.Contains(':')
            && !illegal.Contains('*') && !illegal.Contains('?'));

        Harness.Check("the first is named for the mod", first.Contains("Hair", StringComparison.Ordinal));
        Harness.Check("the names differ", first != second);

        // The folder is in the name precisely so this is normally enough on its own: Penumbra
        // identifies a mod by its folder and no two mods share one.
        Harness.Check("and each names its own folder",
            first.Contains("one", StringComparison.Ordinal)
            && second.Contains("two", StringComparison.Ordinal));

        var third = ModArchiver.EntryName(Mod("one", "Hair"), taken);

        Harness.Check("an outright repeat is suffixed rather than overwriting",
            third != first && third.EndsWith(".pmp", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ fixtures

    private static ModRecord WriteMod(
        string library, string directory, string meta, Dictionary<string, byte[]> files)
    {
        var folder = Path.Combine(library, directory);

        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "meta.json"), meta);

        foreach (var pair in files)
        {
            var path = Path.Combine(folder, pair.Key.Replace('/', Path.DirectorySeparatorChar));

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, pair.Value);
        }

        return Mod(directory, "A Mod");
    }

    private static ModRecord Mod(string directory, string name) => new()
    {
        Directory = directory,
        Disk = new ModDiskFacts
        {
            Directory = directory,
            Meta = new MetaFacts { Name = name },
        },
        Ipc = new ModIpcFacts { Directory = directory, DisplayName = name },
    };

    private static DeleteTicket Ticket(string directory) => new()
    {
        Directory = directory,
        ModName = directory,
        CurrentPath = "_Unused/Thing",
        Usage = UnusedTier.DisabledEverywhere,
        UnusedPrefix = "_Unused",
        SnapshotUnixMs = 1,
    };

    /// <summary>Compressible but not uniform, so a real deflate happens rather than a trivial one.</summary>
    private static byte[] RandomishBytes(int count)
    {
        var bytes = new byte[count];
        var random = new Random(1234);

        random.NextBytes(bytes);

        for (var i = 0; i < count; i += 64) bytes[i] = 0;

        return bytes;
    }

    private static bool Same(byte[] expected, byte[] actual)
    {
        if (expected.Length != actual.Length) return false;

        for (var i = 0; i < expected.Length; i++)
            if (expected[i] != actual[i]) return false;

        return true;
    }

    private static string Read(ZipArchive archive, string name) =>
        Encoding.UTF8.GetString(ReadBytes(archive, name));

    private static byte[] ReadBytes(ZipArchive archive, string name)
    {
        foreach (var entry in archive.Entries)
        {
            // Zips written on Windows still use "/" inside, but the comparison is spelled out
            // rather than assumed.
            if (!string.Equals(entry.FullName.Replace('\\', '/'), name, StringComparison.Ordinal))
                continue;

            using var stream = entry.Open();
            using var memory = new MemoryStream();

            stream.CopyTo(memory);

            return memory.ToArray();
        }

        Harness.Check($"the archive holds \"{name}\"", false);

        return [];
    }

    private static void Scrub(string root)
    {
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"   note: could not clean up \"{root}\" — {ex.Message}");
        }
    }
}
