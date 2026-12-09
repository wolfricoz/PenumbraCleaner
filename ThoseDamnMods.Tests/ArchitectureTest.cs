using System;
using System.Collections.Generic;
using System.IO;

namespace ThoseDamnMods.Tests;

/// <summary>Proves one file, and only one, can change anything in Penumbra or on disk.</summary>
//
// Everything else in this suite tests what the code decides. This tests where the code is allowed
// to live, which no amount of reasoning about behaviour can establish: a second mutating call added
// in a hurry six months from now is a correct-looking line in the wrong file, and nothing but a
// scan of the sources will notice.
//
// Plain string matching rather than a regular expression, for the reason the Retainers suite gives:
// a pattern that is subtly wrong matches nothing, and a check that matches nothing passes. That has
// already happened once in these repos.
//
// HOW TO PROVE THIS TEST ACTUALLY FAILS. It is decoration until all four have been seen red.
// Do each, run "dotnet run --project ThoseDamnMods.Tests", then revert.
//
//   a) Paste
//        Svc.PluginInterface.GetIpcSubscriber<string, string, string, int>("Penumbra.SetModPath.V5");
//      into any file under Windows\Tabs\. The run must name that file three times - once for
//      GetIpcSubscriber, once for Penumbra.SetModPath, once for SetModPath - and exit non-zero.
//      (Confirmed 2026-12-07: three named offences, exit code 1.)
//
//   b) Rename PenumbraGateway.cs to something else without touching Allowed or Gateway below.
//      "the gateway still exists and names every mutator" and "every allow-list entry names a
//      file that exists" must both fail. (Confirmed 2026-12-07: both do, and so does the offender
//      check, because the renamed file is no longer the exempt one.)
//
//   c) Change SolutionFile to a name that does not exist. The run must fail on "the plugin
//      sources were found" and stop there - not pass with zero offenders found in zero files.
//      (Confirmed 2026-12-07: it fails there and the case's other checks never run, so a broken
//      root cannot read as a clean library.)
//
//   d) Typo one entry of Banned - "SetModPatth", say. "every banned token is bitten by its own
//      sample" must fail, because Samples is written out independently of Banned. (Confirmed
//      2026-12-07: 12 of 13 bitten, and the run names the sample the matcher stopped catching.)
public static class ArchitectureTest
{
    /// <summary>Changed deliberately for break-it-first step (c).</summary>
    private const string SolutionFile = "ThoseDamnMods.sln";

    private const string Gateway = "PenumbraGateway.cs";

    /// <summary>
    /// Everything that can change Penumbra's state or touch a file that is not ours.
    /// </summary>
    //
    // Reads are not listed: a read cannot leave anything in a state nobody asked for. The four
    // file and directory operations are here because this plugin's promise is that it never writes
    // inside Penumbra's mod directory, and a stray File.Delete is how that promise breaks.
    private static readonly string[] Banned =
    [
        "Penumbra.SetModPath",
        "Penumbra.TrySetMod",
        "Penumbra.DeleteMod",
        "Penumbra.ReloadMod",
        "Penumbra.TryInheritMod",
        "Penumbra.InstallMod",
        "Penumbra.AddMod",
        "SetModPath",
        "TrySetMod",
        "TryInheritMod",
        "DeleteMod",
        "ReloadMod",

        // Installing creates rather than changes, which makes it no less a mutation: it is the one
        // call here that can put a folder into Penumbra's mod directory. AddMod is banned beside it
        // even though nothing calls it, so that reaching for it later has to go through the door.
        "InstallMod",
        "AddMod",
        "GetIpcSubscriber",
        "File.Delete",
        "Directory.Delete",
        "File.Move",
        "Directory.Move",
    ];

    /// <summary>
    /// Per file and per token, never per file alone.
    /// </summary>
    //
    // A blanket exemption for PenumbraIpc.cs would let it grow a DeleteMod subscriber without a
    // word of complaint, which is exactly the thing being prevented. It gets GetIpcSubscriber,
    // because that is how a read is subscribed, and nothing else.
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        [Gateway] =
        [
            "Penumbra.SetModPath", "Penumbra.TrySetMod", "Penumbra.DeleteMod", "Penumbra.ReloadMod",
            "Penumbra.TryInheritMod", "SetModPath", "TrySetMod", "TryInheritMod", "DeleteMod",
            "ReloadMod", "Penumbra.InstallMod", "InstallMod", "GetIpcSubscriber",
        ],

        ["PenumbraIpc.cs"] = ["GetIpcSubscriber"],

        // The temp-file half of every atomic write this plugin makes.
        ["Storage.cs"] = ["File.Move"],

        // Deletes its own copy of Penumbra's database, and sweeps copies a crash left behind.
        ["LocalDataSnapshot.cs"] = ["File.Delete"],

        // Removes the one-mod .pmp it just streamed into the backup zip, and the half-written zip
        // when a backup fails. Both are files this plugin created in its own temp folder moments
        // earlier; nothing here touches anything inside Penumbra's mod directory, which is read
        // only ever through ZipFile.CreateFromDirectory.
        ["ModArchiver.cs"] = ["File.Delete"],

        // Prunes its own scan ledgers past the thirty it keeps. Our folder, our files, named by us
        // and matched by a literal name out of a listing of that one folder.
        ["ScanLedgers.cs"] = ["File.Delete"],

        // The one exception to "this plugin never writes inside Penumbra's mod directory", and
        // named as such. FileSweeper removes leftover files from inside a mod folder, and only
        // after the whole mod has been packed into a .pmp and that .pmp verified by reopening it.
        // Every path is re-checked against the mod's own folder before the call, so a relative
        // path that has been through JSON cannot reach outside it. If this entry ever covers a
        // second token, or a second file ever appears beside it, that is the thing to argue about.
        ["FileSweeper.cs"] = ["File.Delete"],

        // Removes the temporary copy of a .pmp it took out of a backup zip to hand to Penumbra,
        // and sweeps copies an earlier session left behind. Never touches the zip, and never
        // anything inside Penumbra's mod directory.
        ["BackupReader.cs"] = ["File.Delete"],
    };

    /// <summary>
    /// A known-bad line for every banned token, written out by hand.
    /// </summary>
    //
    // Deliberately not generated from Banned. A sample built out of the token it is testing would
    // still match after the token was typoed, and the check would pass while the real matcher had
    // stopped looking for anything. These are what makes step (d) above go red.
    private static readonly (string Line, string Token)[] Samples =
    [
        ("sub = pi.GetIpcSubscriber<string, string, string, int>(\"Penumbra.SetModPath.V5\");", "Penumbra.SetModPath"),
        ("sub = pi.GetIpcSubscriber<Guid, string, string, bool, int>(\"Penumbra.TrySetMod.V5\");", "Penumbra.TrySetMod"),
        ("sub = pi.GetIpcSubscriber<string, string, int>(\"Penumbra.DeleteMod.V5\");", "Penumbra.DeleteMod"),
        ("sub = pi.GetIpcSubscriber<string, string, int>(\"Penumbra.ReloadMod.V5\");", "Penumbra.ReloadMod"),
        ("penumbra.SetModPath(directory, name, target);", "SetModPath"),
        ("penumbra.TrySetMod(collectionId, directory, name, false);", "TrySetMod"),
        ("sub = pi.GetIpcSubscriber<Guid, string, string, bool, int>(\"Penumbra.TryInheritMod.V5\");", "Penumbra.TryInheritMod"),
        ("penumbra.TryInheritMod(collectionId, directory, name, true);", "TryInheritMod"),
        ("penumbra.DeleteMod(directory, name);", "DeleteMod"),
        ("penumbra.ReloadMod(directory, name);", "ReloadMod"),
        ("sub = pi.GetIpcSubscriber<string, int>(\"Penumbra.InstallMod.V5\");", "Penumbra.InstallMod"),
        ("sub = pi.GetIpcSubscriber<string, int>(\"Penumbra.AddMod.V5\");", "Penumbra.AddMod"),
        ("penumbra.InstallMod(archivePath);", "InstallMod"),
        ("penumbra.AddMod(directory);", "AddMod"),
        ("var sub = pi.GetIpcSubscriber<int>(\"Penumbra.ApiVersion.V5\");", "GetIpcSubscriber"),
        ("File.Delete(path);", "File.Delete"),
        ("Directory.Delete(path, true);", "Directory.Delete"),
        ("File.Move(temp, path, true);", "File.Move"),
        ("Directory.Move(from, to);", "Directory.Move"),
    ];

    /// <summary>
    /// Real lines from this plugin that must not be flagged.
    /// </summary>
    //
    // The other half of self-check 1. A matcher can fail by missing an offence, and it can fail by
    // crying wolf - and the second kind is worse, because the fix everybody reaches for is to
    // delete the check or to stop writing the sentence that tripped it.
    private static readonly string[] Benign =
    [
        "public bool SetModPathArgOrderConfirmed { get; set; }",
        "if (Plugin.Config.TrySetModMeaning != TrySetModMeaning.Unknown)",
        "private void ReportTrySetMod()",
        "var (result, explanation) = gateway.ProbeSetModPathOrder(directory, name, current);",
        "var (code, detail) = gateway.ProbeTrySetMod(target.Id, directory, name, false);",
        "// Penumbra.SetModPath.V5 is subscribed in the gateway and nowhere else.",
        "Storage.Retire(from, to);",
        "if (!File.Exists(from)) continue;",
    ];

    public static void Run()
    {
        Harness.Case("nothing changes Penumbra or the disk except through one door");

        var root = FindRoot();

        if (root is null)
        {
            Harness.Check("the plugin sources were found", false);
            return;
        }

        var offenders = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scanned = 0;

        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, "ThoseDamnMods"), "*.cs", SearchOption.AllDirectories))
        {
            if (Intermediate(file)) continue;

            var name = Path.GetFileName(file);

            seen.Add(name);
            scanned++;

            var allowed = Allowed.TryGetValue(name, out var tokens) ? tokens : [];

            foreach (var line in File.ReadAllLines(file))
                foreach (var hit in Hits(line))
                {
                    if (Array.IndexOf(allowed, hit) >= 0) continue;

                    offenders.Add($"{name}: {hit}");
                }
        }

        // Self-check 2. A scan that reached nothing would otherwise report zero offenders and pass,
        // which is the failure this whole file exists to make impossible.
        Harness.Check($"the sources were actually read ({scanned} files)", scanned > 15);

        // Self-check 1.
        var bitten = 0;

        foreach (var (line, token) in Samples)
        {
            var hits = Hits(line);

            if (hits.Contains(token)) bitten++;
            else Console.WriteLine($"        the matcher missed {token} in: {line}");
        }

        Harness.Equal("every banned token is bitten by its own sample", Samples.Length, bitten);
        Harness.Equal("and there is a sample for every banned token", Banned.Length, Samples.Length);

        var crying = 0;

        foreach (var line in Benign)
        {
            var hits = Hits(line);

            if (hits.Count == 0) continue;

            crying++;
            Console.WriteLine($"        the matcher cried wolf over {string.Join(", ", hits)} in: {line}");
        }

        Harness.Equal("and it does not cry wolf over the lines that look like one", 0, crying);

        // Self-check 3. A renamed or deleted gateway must not read as "no offenders anywhere".
        var gatewayPath = Path.Combine(root, "ThoseDamnMods", "Services", "Penumbra", Gateway);
        var gatewayText = File.Exists(gatewayPath) ? File.ReadAllText(gatewayPath) : "";

        var names = 0;

        foreach (var label in new[]
                 {
                     "Penumbra.SetModPath", "Penumbra.TrySetMod",
                     "Penumbra.DeleteMod", "Penumbra.ReloadMod",
                     "Penumbra.InstallMod",
                 })
            if (gatewayText.Contains(label, StringComparison.Ordinal)) names++;

        Harness.Equal($"the gateway still exists and names every mutator ({Gateway})", 5, names);

        // Self-check 4. An allow-list entry for a file that has been renamed is a hole: the file's
        // new name is not exempt, but nothing would have said so if it had also lost the call.
        var missing = new List<string>();

        foreach (var entry in Allowed.Keys)
            if (!seen.Contains(entry)) missing.Add(entry);

        Harness.Check(
            missing.Count == 0
                ? "every allow-list entry names a file that exists"
                : "every allow-list entry names a file that exists, but these do not: "
                  + string.Join(", ", missing),
            missing.Count == 0);

        Harness.Check($"only {Gateway} changes anything", offenders.Count == 0);

        foreach (var offender in new SortedSet<string>(offenders, StringComparer.Ordinal))
            Console.WriteLine($"        {offender}");
    }

    // ------------------------------------------------------------------ the matcher

    /// <summary>
    /// Which banned tokens one line of source actually calls.
    /// </summary>
    //
    // Two boundaries, and both exist because of a real line in this plugin.
    //
    // After the token there must be "(", "<" or "." - something that makes it a call, a generic
    // subscription or a dotted label. Without that, Configuration's own
    // SetModPathArgOrderConfirmed field and every sentence in the UI explaining why TrySetMod is
    // blocked would read as offences, and the only way to stay green would be to stop writing
    // those sentences.
    //
    // Before the token there must not be a letter, digit or underscore, so the token is a whole
    // name and not the tail of a longer one. Probe.cs calls its own ReportTrySetMod(), and the
    // gateway's probe entry points are deliberately named after what they probe; none of those is
    // a call into Penumbra, and a check that flagged them would be a check somebody turns off.
    //
    // What is still caught, and is meant to be: a sentence that quotes a call with its brackets,
    // as in "it will send TrySetMod(..., false)". That is indistinguishable from a call without
    // parsing C#. The fix is to write the call's name without the brackets in the sentence - not
    // to exempt the file, which would exempt a real call in it too. One line in Probe.cs was
    // reworded for exactly this reason.
    private static List<string> Hits(string line)
    {
        var found = new List<string>();
        var trimmed = line.TrimStart();

        // A comment about the gateway is not a call to it.
        if (trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.StartsWith("*", StringComparison.Ordinal))
            return found;

        foreach (var token in Banned)
        {
            var from = 0;

            while (true)
            {
                var at = line.IndexOf(token, from, StringComparison.Ordinal);

                if (at < 0) break;

                var after = at + token.Length;

                if (Starts(line, at) && after < line.Length
                    && (line[after] == '(' || line[after] == '<' || line[after] == '.'))
                {
                    found.Add(token);
                    break;
                }

                from = at + 1;
            }
        }

        return found;
    }

    /// <summary>True when nothing identifier-ish runs into the token from the left.</summary>
    private static bool Starts(string line, int at)
    {
        if (at == 0) return true;

        var before = line[at - 1];

        return !char.IsLetterOrDigit(before) && before != '_';
    }

    private static bool Intermediate(string file)
    {
        var sep = Path.DirectorySeparatorChar;

        return file.Contains($"{sep}obj{sep}", StringComparison.Ordinal)
               || file.Contains($"{sep}bin{sep}", StringComparison.Ordinal);
    }

    private static string? FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFile))) return directory.FullName;

            directory = directory.Parent;
        }

        return null;
    }
}
