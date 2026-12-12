using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Disk;

namespace ThoseDamnMods.Tests;

/// <summary>Checks the backup really carries where each mod was switched on.</summary>
//
// The resolver that works the answer out is tested next door in PriorUseTests. This suite is about
// the part that can fail silently instead: getting the answer into the zip and back out again. A
// field the writer calls one thing and the reader looks for under another name produces no error
// anywhere - every mod simply comes back switched off, and the only symptom is a restore that
// looks like it worked.
//
// So a real archive is written to a real folder here, with real files in it, and read back.
public static class BackupRecordTests
{
    private static readonly Guid Alice = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Bob = new("22222222-2222-2222-2222-222222222222");

    public static void Run()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "tdmd-backup-" + Guid.NewGuid());

        try
        {
            RoundTrip(scratch);
            TheReaderLooksForWhatTheWriterWrote();
            ProgressIsReportedPerMod(scratch);
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch { /* a temp folder */ }
        }
    }

    private static void RoundTrip(string scratch)
    {
        Harness.Case("a backup carries the collections a mod was switched on in");

        var modRoot = Path.Combine(scratch, "mods");

        var one = Mod("alice-hair", "Alice's Hair", "Someone");
        var two = Mod("plain-boots", "Plain Boots", "Nobody");

        Write(modRoot, one);
        Write(modRoot, two);

        var destination = Path.Combine(scratch, "deleted-test.zip");

        // One mod on in two collections, the other with an entry that is deliberately empty: a
        // mod that was on in nothing is a different thing from a mod nobody wrote down, and the
        // manifest has to keep them apart.
        var prior = new Dictionary<string, List<PriorCollection>>(StringComparer.OrdinalIgnoreCase)
        {
            ["alice-hair"] = [new PriorCollection(Alice, "Alice"), new PriorCollection(Bob, "Bob")],
            ["plain-boots"] = [],
        };

        var result = new ModArchiver((_, _) => { })
            .Archive([one, two], modRoot, destination, CancellationToken.None, prior);

        Harness.Check("the archive was written", result.Ok);
        Harness.Equal("both mods are in it", 2, result.Backed.Count);

        var mods = ManifestRows(destination);

        Harness.Check("the manifest has a row for each", mods.Count == 2);

        var hair = Row(mods, "alice-hair");
        var boots = Row(mods, "plain-boots");

        Harness.Check("the mod that was on somewhere has an EnabledIn array",
            hair.TryGetProperty("EnabledIn", out var on)
            && on.ValueKind == JsonValueKind.Array);

        hair.TryGetProperty("EnabledIn", out on);

        Harness.Equal("with both collections", 2, on.GetArrayLength());

        var first = on[0];

        Harness.Equal("the id is written out",
            Alice.ToString(), first.GetProperty("Id").GetString());

        Harness.Equal("and the name with it", "Alice", first.GetProperty("Name").GetString());

        // The empty entry has to survive as an empty array. Written as null or left out, it would
        // read back as "no record" and the restore would say it does not know where the mod went.
        Harness.Check("a mod recorded as on in nothing keeps an empty array",
            boots.TryGetProperty("EnabledIn", out var none)
            && none.ValueKind == JsonValueKind.Array
            && none.GetArrayLength() == 0);
    }

    /// <summary>
    /// The writer and the reader have to agree on the field names, and nothing else checks that.
    /// </summary>
    //
    // BackupReader cannot be linked into this project - it reaches for Svc and Storage - so the
    // round-trip above can only prove the writing half. This reads the reader's source and
    // insists the names it looks for are the names just written, which is the whole of the
    // coupling between them.
    private static void TheReaderLooksForWhatTheWriterWrote()
    {
        Harness.Case("the reader looks for the fields the writer writes");

        var root = FindRoot();

        if (root is null)
        {
            Harness.Check("the repository root was found", false);
            return;
        }

        var reader = Path.Combine(
            root, "ThoseDamnMods", "Services", "Disk", "BackupReader.cs");

        Harness.Check("BackupReader.cs is where it was", File.Exists(reader));

        if (!File.Exists(reader)) return;

        var text = File.ReadAllText(reader);

        foreach (var field in new[] { "\"EnabledIn\"", "\"Id\"", "\"Name\"" })
            Harness.Check($"the reader names {field}",
                text.Contains(field, StringComparison.Ordinal));
    }

    /// <summary>
    /// The packing reports progress, because without it the UI cannot show any.
    /// </summary>
    //
    // Worth a check of its own after what this cost: deleting 254 mods compresses every byte of
    // every one of them, which is minutes of work, and it used to run inside the button press with
    // no way to see it or stop it. The game froze hard enough to look crashed. A silent callback
    // is now the difference between a progress bar and that, so it is held to counting exactly the
    // mods that really went in - the ones the backup will let you delete.
    private static void ProgressIsReportedPerMod(string scratch)
    {
        Harness.Case("packing reports each mod as it goes in");

        var modRoot = Path.Combine(scratch, "progress", "mods");

        var mods = new List<ModRecord>();

        for (var i = 0; i < 5; i++)
        {
            var mod = Mod($"mod-{i}", $"Mod {i}", "Someone");

            Write(modRoot, mod);
            mods.Add(mod);
        }

        var ticks = 0;

        var result = new ModArchiver((_, _) => { }).Archive(
            mods, modRoot, Path.Combine(scratch, "progress", "out.zip"),
            CancellationToken.None, null, () => ticks++);

        Harness.Check("the archive was written", result.Ok);
        Harness.Equal("one tick per mod packed", 5, ticks);
        Harness.Equal("which is every mod it says it backed up", result.Backed.Count, ticks);
    }

    // ------------------------------------------------------------------ fixtures

    private static List<JsonElement> ManifestRows(string zip)
    {
        using var archive = ZipFile.OpenRead(zip);

        var rows = new List<JsonElement>();

        foreach (var entry in archive.Entries)
        {
            if (!entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;

            using var stream = entry.Open();
            using var reader = new StreamReader(stream);

            var document = JsonDocument.Parse(reader.ReadToEnd());

            if (!document.RootElement.TryGetProperty("Mods", out var list)) continue;

            foreach (var row in list.EnumerateArray()) rows.Add(row);

            return rows;
        }

        return rows;
    }

    private static JsonElement Row(List<JsonElement> rows, string directory)
    {
        foreach (var row in rows)
            if (row.TryGetProperty("Directory", out var d)
                && string.Equals(d.GetString(), directory, StringComparison.OrdinalIgnoreCase))
                return row;

        throw new InvalidOperationException($"no manifest row for \"{directory}\"");
    }

    private static ModRecord Mod(string directory, string name, string author) => new()
    {
        Directory = directory,
        Ipc = new ModIpcFacts { SortPath = "_Unused/" + name },
        Disk = new ModDiskFacts
        {
            Directory = directory,
            Meta = new MetaFacts { Name = name, Author = author, Version = "1.0" },
        },
    };

    /// <summary>Puts a believable little mod folder on disk for the archiver to pack.</summary>
    private static void Write(string modRoot, ModRecord mod)
    {
        var folder = Path.Combine(modRoot, mod.Directory);

        Directory.CreateDirectory(Path.Combine(folder, "files"));

        File.WriteAllText(Path.Combine(folder, "meta.json"),
            $"{{\"FileVersion\":4,\"Name\":\"{mod.Disk.Meta.Name}\"}}");

        File.WriteAllText(Path.Combine(folder, "files", "thing.tex"), "not really a texture");
    }

    private static string? FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ThoseDamnMods.sln")))
                return directory.FullName;

            directory = directory.Parent;
        }

        return null;
    }
}
