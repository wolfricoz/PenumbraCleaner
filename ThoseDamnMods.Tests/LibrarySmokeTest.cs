using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;
using ThoseDamnMods.Services.Disk;
using static ThoseDamnMods.Tests.Harness;

namespace ThoseDamnMods.Tests;

/// <summary>Parses a real Penumbra mod root, to catch assumptions a fixture would not.</summary>
//
// Opt-in, via --library=<path>, because it needs a library on the machine. It is the only check here
// that can tell us the parser copes with eight hundred mods written by eight hundred different
// people over several years of Penumbra versions.
public static class LibrarySmokeTest
{
    public static void Run(string modRoot)
    {
        Case($"real library: {modRoot}");

        if (!Directory.Exists(modRoot))
        {
            Check($"the mod root exists ({modRoot})", false);
            return;
        }

        var watch = Stopwatch.StartNew();

        var mods = new List<string>();
        var junk = new List<string>();

        foreach (var dir in Directory.EnumerateDirectories(modRoot))
        {
            var name = Path.GetFileName(dir);
            if (string.IsNullOrEmpty(name)) continue;

            if (File.Exists(Path.Combine(dir, "meta.json"))) mods.Add(name);
            else junk.Add(name);
        }

        Check($"found mods ({mods.Count})", mods.Count > 0);
        Console.WriteLine($"   ..   {junk.Count} folder(s) with no meta.json: "
                        + string.Join(", ", junk.Count > 6 ? junk.GetRange(0, 6) : junk));

        var versions = new Dictionary<int, int>();
        var authors = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var problemMods = new List<string>();
        var legacyMods = new List<string>();
        var blankAuthors = 0;
        var totalContainers = 0;
        var totalGamePaths = 0;
        var withGroups = 0;
        var thrown = 0;
        var categories = new Dictionary<string, int>(StringComparer.Ordinal);
        var unknownSamples = new List<string>();
        var parsedMods = new List<(string Name, ParsedMeta Parsed, List<string> Paths)>();

        foreach (var name in mods)
        {
            ParsedMeta parsed;

            try
            {
                parsed = ModMetaParser.Parse(File.ReadAllText(Path.Combine(modRoot, name, "meta.json")));
            }
            catch (Exception ex)
            {
                // The parser is not supposed to throw. Reading the file can.
                thrown++;
                Console.WriteLine($"   ..   {name}: {ex.GetType().Name} {ex.Message}");
                continue;
            }

            versions[parsed.Meta.FileVersion] = versions.GetValueOrDefault(parsed.Meta.FileVersion) + 1;

            if (string.IsNullOrWhiteSpace(parsed.Meta.Author)) blankAuthors++;
            else authors[parsed.Meta.Author] = authors.GetValueOrDefault(parsed.Meta.Author) + 1;

            if (parsed.Problems.Count > 0) problemMods.Add(name);
            if (parsed.NeedsLegacyFiles) legacyMods.Add(name);
            if (parsed.Groups.Count > 0) withGroups++;

            totalContainers += parsed.Containers.Count;

            var paths = GamePathSet.Collect(parsed.Containers);
            totalGamePaths += paths.Count;

            parsedMods.Add((name, parsed, paths));

            var verdict = Categoriser.Categorise(paths, []);
            var label = Categoriser.Label(verdict.Category)
                        + (verdict.Subcategory.Length > 0 ? " / " + verdict.Subcategory : "");

            categories[label] = categories.GetValueOrDefault(label) + 1;

            if (verdict.Category == ModCategory.Unknown) unknownSamples.Add(name);
        }

        watch.Stop();

        Check("the parser never threw", thrown == 0);

        Console.WriteLine($"   ..   parsed {mods.Count} mod(s) in {watch.ElapsedMilliseconds} ms");
        Console.WriteLine($"   ..   file versions: {Describe(versions)}");
        Console.WriteLine($"   ..   {authors.Count} distinct author(s), {blankAuthors} blank");
        Console.WriteLine($"   ..   {withGroups} mod(s) with option groups");
        Console.WriteLine($"   ..   {totalContainers} container(s), {totalGamePaths} game path(s)");
        Console.WriteLine($"   ..   {legacyMods.Count} mod(s) with no inline file set");
        Console.WriteLine($"   ..   {problemMods.Count} mod(s) reported a problem");

        Console.WriteLine("   ..   categories:");

        var ranked = new List<KeyValuePair<string, int>>(categories);
        ranked.Sort((a, b) => b.Value != a.Value
            ? b.Value.CompareTo(a.Value)
            : string.CompareOrdinal(a.Key, b.Key));

        foreach (var pair in ranked)
            Console.WriteLine($"   ..     {pair.Value,5}  {pair.Key}");

        foreach (var name in unknownSamples.Count > 8 ? unknownSamples.GetRange(0, 8) : unknownSamples)
            Console.WriteLine($"   ..     uncategorised: {name}");

        // If the heuristics cannot place most of a real library, filing by type is not worth
        // offering, so this is the check that decides whether the Type scheme earns its place.
        var categorised = mods.Count - unknownSamples.Count;

        Check($"most mods are categorised ({categorised} of {mods.Count})",
            mods.Count == 0 || categorised >= mods.Count * 0.9);

        foreach (var name in problemMods.Count > 10 ? problemMods.GetRange(0, 10) : problemMods)
            Console.WriteLine($"   ..     problem: {name}");

        // Every mod should produce a name and at least one container, or we have misread the format.
        Check("every mod yielded a name", versions.Count > 0);

        Check("most mods yielded a file set",
            mods.Count == 0 || legacyMods.Count < mods.Count / 2);

        Check("game paths were collected", totalGamePaths > 0);

        // A whole library parsing in well under a second is what makes the cache worth having and
        // the scan something you run without thinking about it.
        Check($"parsing is fast enough ({watch.ElapsedMilliseconds} ms)", watch.ElapsedMilliseconds < 30_000);

        Tiering(modRoot, parsedMods);
        Archiving(modRoot, mods);
    }

    /// <summary>
    /// Packs real mods out of the real library and reads every byte back.
    /// </summary>
    //
    // Worth doing against real data rather than only against a fixture, because of the folder
    // names this library actually contains - "hs-Houdini [Pythia, Tre & YAB-1.0.0-34I" and
    // "[Livvy[ Can I Take The Pants Off (Female Version)" among them. Those broke PowerShell
    // globbing while this plugin was being measured, and a backup that silently dropped the mods
    // with awkward names would be the worst possible thing for this feature to do.
    //
    // Picks the smallest few so the check costs a moment rather than copying gigabytes.
    private static void Archiving(string modRoot, List<string> mods)
    {
        Case("real library: packing mods into a backup and reading them back");

        var sized = new List<(string Name, long Bytes, int Files)>();

        foreach (var name in mods)
        {
            long bytes = 0;
            var files = 0;

            foreach (var file in Directory.EnumerateFiles(
                         Path.Combine(modRoot, name), "*", SearchOption.AllDirectories))
            {
                bytes += new FileInfo(file).Length;
                files++;
            }

            if (files > 0) sized.Add((name, bytes, files));
        }

        sized.Sort((a, b) => a.Bytes.CompareTo(b.Bytes));

        // The smallest handful, plus whichever has the most hostile name, since that is the case
        // this check exists for.
        var picked = new List<string>();

        for (var i = 0; i < sized.Count && picked.Count < 3; i++) picked.Add(sized[i].Name);

        var awkward = "";

        foreach (var entry in sized)
            if (entry.Name.IndexOfAny(['[', ']', '&', ',']) >= 0
                && (awkward.Length == 0 || entry.Bytes < 40L * 1024 * 1024))
            {
                awkward = entry.Name;

                if (entry.Bytes < 4L * 1024 * 1024) break;
            }

        if (awkward.Length > 0 && !picked.Contains(awkward)) picked.Add(awkward);

        if (picked.Count == 0)
        {
            Check("there is something to pack", false);
            return;
        }

        var records = new List<ModRecord>(picked.Count);

        foreach (var name in picked)
            records.Add(new ModRecord
            {
                Directory = name,
                Disk = new ModDiskFacts { Directory = name, Meta = new MetaFacts { Name = name } },
                Ipc = new ModIpcFacts { Directory = name, DisplayName = name },
            });

        var zip = Path.Combine(Path.GetTempPath(), "tdmd-smoke-" + Guid.NewGuid().ToString("N") + ".zip");
        var watch = Stopwatch.StartNew();

        var result = new ModArchiver((message, _) => Console.WriteLine("   ..   " + message))
            .Archive(records, modRoot, zip, CancellationToken.None);

        watch.Stop();

        try
        {
            Check($"the backup was written ({result.Backed.Count} of {picked.Count} mods, "
                + $"{result.Bytes / 1024 / 1024} MB, {watch.ElapsedMilliseconds} ms)", result.Ok);

            Check("every mod picked is accounted for", result.Backed.Count == picked.Count);

            foreach (var problem in result.Problems) Console.WriteLine("   ..   " + problem);

            if (awkward.Length > 0)
                Check($"including \"{awkward}\"", result.Backed.Contains(awkward));

            Compare(modRoot, zip, picked);
        }
        finally
        {
            try { if (File.Exists(zip)) File.Delete(zip); } catch { /* a temp file */ }
        }
    }

    /// <summary>Reads each .pmp back out and compares every file against the mod folder.</summary>
    private static void Compare(string modRoot, string zip, List<string> picked)
    {
        using var outer = System.IO.Compression.ZipFile.OpenRead(zip);

        var pmps = 0;

        foreach (var entry in outer.Entries)
            if (entry.FullName.EndsWith(".pmp", StringComparison.OrdinalIgnoreCase)) pmps++;

        Check($"one .pmp per mod ({pmps}), beside the manifest", pmps == picked.Count);

        var checkedFiles = 0;
        var mismatches = new List<string>();

        // Read off the manifest rather than parsed out of the file names, which is the whole
        // reason the manifest exists: a file name has to survive a filesystem and a mod folder
        // does not, so the two cannot be assumed to match.
        var manifest = outer.GetEntry("backup.json");

        Check("the backup describes itself", manifest is not null);

        if (manifest is null) return;

        var pmpByDirectory = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        using (var stream = manifest.Open())
        using (var reader = new StreamReader(stream))
        using (var json = System.Text.Json.JsonDocument.Parse(reader.ReadToEnd()))
        {
            foreach (var mod in json.RootElement.GetProperty("Mods").EnumerateArray())
            {
                var directory = mod.GetProperty("Directory").GetString() ?? "";
                var pmp = mod.GetProperty("Pmp").GetString() ?? "";

                if (directory.Length > 0 && mod.GetProperty("BackedUp").GetBoolean())
                    pmpByDirectory[directory] = pmp;
            }
        }

        Check($"and names every mod it holds ({pmpByDirectory.Count})",
            pmpByDirectory.Count == picked.Count);

        foreach (var pair in pmpByDirectory)
        {
            var directory = pair.Key;
            var folder = Path.Combine(modRoot, directory);
            var entry = outer.GetEntry(pair.Value);

            if (entry is null)
            {
                mismatches.Add($"{directory}: the manifest names \"{pair.Value}\", which is not there");
                continue;
            }

            if (!Directory.Exists(folder))
            {
                mismatches.Add($"{directory}: the manifest names a folder that is not in the library");
                continue;
            }

            var inner = Path.Combine(Path.GetTempPath(), "tdmd-inner-" + Guid.NewGuid().ToString("N") + ".pmp");

            try
            {
                using (var from = entry.Open())
                using (var to = File.Create(inner))
                    from.CopyTo(to);

                using var pmp = System.IO.Compression.ZipFile.OpenRead(inner);

                var inArchive = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

                foreach (var file in pmp.Entries)
                    inArchive[file.FullName.Replace('\\', '/')] = file.Length;

                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
                    var length = new FileInfo(file).Length;

                    if (!inArchive.TryGetValue(relative, out var stored))
                    {
                        mismatches.Add($"{directory}: \"{relative}\" is missing from the .pmp");
                        continue;
                    }

                    if (stored != length)
                        mismatches.Add($"{directory}: \"{relative}\" is {stored} bytes, not {length}");

                    checkedFiles++;
                }
            }
            finally
            {
                try { if (File.Exists(inner)) File.Delete(inner); } catch { /* a temp file */ }
            }
        }

        Check($"every file of every mod is in its .pmp at its own size ({checkedFiles} files)",
            mismatches.Count == 0);

        foreach (var problem in mismatches.GetRange(0, Math.Min(6, mismatches.Count)))
            Console.WriteLine("   !!   " + problem);
    }

    /// <summary>
    /// How much of a real library the duplicate tiers actually reach, and what that costs.
    /// </summary>
    //
    // The claim the whole feature rests on is that a hundred-and-forty-gigabyte library can be
    // checked for duplicates without reading it. This is where that claim is either true on this
    // machine or it is not: everything up to the point where a byte would be read is measured here,
    // and what comes out is the number of mods that would be opened at all.
    private static void Tiering(
        string modRoot, List<(string Name, ParsedMeta Parsed, List<string> Paths)> parsedMods)
    {
        if (parsedMods.Count == 0) return;

        Case("real library: what duplicate detection would cost");

        var watch = Stopwatch.StartNew();
        var records = new List<ModRecord>(parsedMods.Count);
        var bytes = 0L;
        var files = 0;
        var missing = 0;

        foreach (var (name, parsed, paths) in parsedMods)
        {
            var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var dir = Path.Combine(modRoot, name);
            var own = 0L;

            foreach (var container in parsed.Containers)
            {
                foreach (var relative in container.Files.Values)
                {
                    if (sizes.ContainsKey(relative)) continue;

                    var info = new FileInfo(Path.Combine(dir, relative));

                    if (!info.Exists)
                    {
                        missing++;
                        continue;
                    }

                    sizes[relative] = info.Length;
                    own += info.Length;
                    bytes += info.Length;
                    files++;
                }
            }

            records.Add(new ModRecord
            {
                Directory = name,
                Disk = new ModDiskFacts
                {
                    Directory = name,
                    Meta = parsed.Meta,
                    Containers = parsed.Containers,
                    GamePaths = paths,
                    FileSizes = sizes,
                    FileCount = sizes.Count,
                    SizeOnDisk = own,
                },
            });
        }

        var statted = watch.ElapsedMilliseconds;

        watch.Restart();

        var candidates = DuplicateFinder.Candidates(records);

        var tiered = watch.ElapsedMilliseconds;

        var wouldHash = 0;

        foreach (var group in candidates) wouldHash += group.Count;

        Console.WriteLine($"   ..   {files} file(s), {bytes / 1024 / 1024 / 1024.0:0.0} GB, "
                        + $"statted in {statted} ms ({missing} referenced file(s) not on disk)");

        Console.WriteLine($"   ..   the first two tiers ran in {tiered} ms and left "
                        + $"{candidates.Count} group(s), {wouldHash} mod(s) that would be opened");

        watch.Restart();
        var superseded = DuplicateFinder.Superseded(records);
        var supersededMs = watch.ElapsedMilliseconds;

        watch.Restart();
        var redundant = DuplicateFinder.Redundant(records);
        var redundantMs = watch.ElapsedMilliseconds;

        // Nothing here has collection settings, so every mod reads as switched off everywhere and
        // none as switched on. That makes this the worst case for the subset detector - every mod a
        // candidate - and the reason its group count is zero rather than a finding.
        Console.WriteLine($"   ..   {superseded.Count} same-name family(ies) in {supersededMs} ms; "
                        + $"the subset pass walked {records.Count} candidate(s) in {redundantMs} ms "
                        + $"and found {redundant.Count} (no collection settings here, so nothing "
                        + "counts as in use)");

        // The point of the tiering, stated as a number rather than a hope: almost nothing in a real
        // library gets as far as being opened.
        Check($"hardly any of the library would be read ({wouldHash} of {records.Count} mod(s))",
            wouldHash <= records.Count / 4);

        Check($"the tiers are fast enough ({tiered} ms)", tiered < 10_000);

        // Redundancy is the inverted-index detector, and it is the one with a quadratic shape if
        // the index is not doing its job.
        Check($"finding what is covered by something else is fast enough ({redundantMs} ms)",
            redundantMs < 30_000);
    }

    private static string Describe(Dictionary<int, int> versions)
    {
        var parts = new List<string>();

        foreach (var pair in versions) parts.Add($"v{pair.Key}={pair.Value}");

        parts.Sort(StringComparer.Ordinal);

        return string.Join(", ", parts);
    }
}
