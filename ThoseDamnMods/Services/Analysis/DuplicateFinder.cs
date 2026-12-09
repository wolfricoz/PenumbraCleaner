using System;
using System.Collections.Generic;
using System.Threading;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Analysis;

/// <summary>The three duplicate detectors, and the tiering that keeps them affordable. Pure.</summary>
//
// 144 GB and 47,000 files cannot be hashed to answer "are any of these the same", and do not need
// to be. Four tiers, each one cheaper than the next, and nothing reaches an expensive tier unless a
// cheap one already said it might be a duplicate:
//
//   1. the set of things the mod changes, digested          one dictionary pass, no IO
//   2. the size of each of those things, as a vector        one FileInfo per file, already read
//   3. a quick digest: size plus both ends of each file     a few KiB read per file
//   4. the full content digest                              every byte
//
// Groups of one are discarded after tier 1, which is the whole reason this is affordable: in a real
// library almost every mod is alone in its tier-1 group and is never opened at all.
//
// The two hashing tiers arrive as functions rather than being called directly, so every tier - the
// decision about what gets hashed included - is testable without a disk. A counting double proves
// the thing that matters: that a mod alone in its group is never hashed.
public static class DuplicateFinder
{
    /// <summary>Separates a size vector's components. Not legal in a game path.</summary>
    private const char Unit = '\u001f';

    // ------------------------------------------------------------------ tier one and two

    /// <summary>
    /// Mods that might be copies of each other: same set of changes, same size at each one.
    /// </summary>
    //
    // A mod we could not read completely is excluded, on both sides of every comparison. Not
    // knowing its whole file set means it can neither be called a copy of something nor be called
    // the thing that already covers something else. It still appears in the library list.
    public static List<List<ModRecord>> Candidates(IReadOnlyList<ModRecord> mods)
    {
        var byPathSet = new Dictionary<ulong, List<ModRecord>>();

        foreach (var mod in mods)
        {
            if (mod.Disk.Completeness != Completeness.Complete) continue;
            if (mod.Disk.GamePaths.Count == 0) continue;

            var key = GamePathSet.DigestOf(mod.Disk.GamePaths);

            if (!byPathSet.TryGetValue(key, out var list))
            {
                list = [];
                byPathSet[key] = list;
            }

            list.Add(mod);
        }

        var groups = new List<List<ModRecord>>();

        foreach (var pair in byPathSet)
        {
            if (pair.Value.Count < 2) continue;

            // The digest narrowed it down; this confirms it. A 64-bit collision is unlikely and
            // comparing the lists costs nothing next to what the later tiers would spend on a
            // group that was never a group.
            foreach (var exact in SplitByPathSet(pair.Value))
            foreach (var sized in SplitBySizeVector(exact))
                if (sized.Count >= 2)
                    groups.Add(sized);
        }

        // Ordered so a re-scan produces the same report, and the largest reclaimable first.
        groups.Sort(CompareGroups);

        return groups;
    }

    private static List<List<ModRecord>> SplitByPathSet(List<ModRecord> candidates)
    {
        var buckets = new List<List<ModRecord>>();

        foreach (var mod in candidates)
        {
            var placed = false;

            foreach (var bucket in buckets)
            {
                if (!SamePathSet(bucket[0], mod)) continue;

                bucket.Add(mod);
                placed = true;
                break;
            }

            if (!placed) buckets.Add([mod]);
        }

        return buckets;
    }

    private static bool SamePathSet(ModRecord a, ModRecord b)
    {
        if (a.Disk.GamePaths.Count != b.Disk.GamePaths.Count) return false;

        for (var i = 0; i < a.Disk.GamePaths.Count; i++)
            if (!string.Equals(a.Disk.GamePaths[i], b.Disk.GamePaths[i], StringComparison.Ordinal))
                return false;

        return true;
    }

    private static List<List<ModRecord>> SplitBySizeVector(List<ModRecord> candidates)
    {
        if (candidates.Count < 2) return [candidates];

        var byVector = new Dictionary<ulong, List<ModRecord>>();

        foreach (var mod in candidates)
        {
            var key = SizeVector(mod.Disk);

            if (!byVector.TryGetValue(key, out var list))
            {
                list = [];
                byVector[key] = list;
            }

            list.Add(mod);
        }

        return new List<List<ModRecord>>(byVector.Values);
    }

    /// <summary>
    /// A digest of how big each thing the mod changes is, in the set's own sorted order.
    /// </summary>
    //
    // The cheapest tier that can tell two different mods apart, and in a real library it does most
    // of the work: two mods replacing the same game paths with files of different sizes cannot be
    // the same mod, and establishing that costs no reads at all. A swap or a metadata edit has no
    // file, and is recorded as -1 rather than 0, so "a file of zero bytes" stays distinguishable
    // from "not a file".
    public static ulong SizeVector(ModDiskFacts disk)
    {
        var hash = Digest.Of("sizes");

        foreach (var entry in GamePathSet.Entries(disk.Containers))
        {
            var size = entry.Relative.Length == 0
                ? -1L
                : disk.FileSizes.GetValueOrDefault(entry.Relative, -1L);

            hash = Digest.Combine(hash, Digest.Of($"{entry.Tagged}{Unit}{size}"));
        }

        return hash;
    }

    // ------------------------------------------------------------------ detector one

    /// <summary>
    /// Mods that are the same files, byte for byte, across every option of every group.
    /// </summary>
    //
    // Tiers three and four run only inside a group that survived one and two, and four runs only
    // inside a group that survived three. The hashers are handed in: in the plugin they read files,
    // and in the tests they count how often they were asked, which is how "a mod alone in its
    // group is never hashed" is a fact rather than an intention.
    public static List<DuplicateGroup> Identical(
        IReadOnlyList<ModRecord> mods,
        Func<ModRecord, ulong> quick,
        Func<ModRecord, ulong> full,
        CancellationToken token = default)
    {
        var groups = new List<DuplicateGroup>();

        foreach (var candidates in Candidates(mods))
        {
            token.ThrowIfCancellationRequested();

            foreach (var byQuick in Regroup(candidates, quick, token))
            {
                if (byQuick.Count < 2) continue;

                foreach (var byFull in Regroup(byQuick, full, token))
                {
                    if (byFull.Count < 2) continue;

                    groups.Add(Build(byFull));
                }
            }
        }

        groups.Sort(CompareByReclaim);

        return groups;
    }

    private static List<List<ModRecord>> Regroup(
        List<ModRecord> candidates, Func<ModRecord, ulong> digest, CancellationToken token)
    {
        var byDigest = new Dictionary<ulong, List<ModRecord>>();

        foreach (var mod in candidates)
        {
            token.ThrowIfCancellationRequested();

            var key = digest(mod);

            if (!byDigest.TryGetValue(key, out var list))
            {
                list = [];
                byDigest[key] = list;
            }

            list.Add(mod);
        }

        return new List<List<ModRecord>>(byDigest.Values);
    }

    /// <summary>
    /// Turns a confirmed group into a card, with the one to keep marked.
    /// </summary>
    //
    // Keep the one something actually uses. A mod switched on in three collections is referenced by
    // three collection files, and deleting it to keep a byte-identical copy nothing uses would
    // break three collections to save nothing. Failing that, keep the earliest import: it is the
    // one that has been there longest and is likeliest to be what other things point at.
    private static DuplicateGroup Build(List<ModRecord> group)
    {
        group.Sort(Preference);

        var members = new List<DuplicateMember>(group.Count);

        for (var i = 0; i < group.Count; i++)
        {
            var mod = group[i];
            var keeper = i == 0;

            members.Add(new DuplicateMember
            {
                Directory = mod.Directory,
                Name = mod.Name,
                Author = mod.Author,
                Version = mod.Disk.Meta.Version,
                SizeOnDisk = mod.Disk.SizeOnDisk,
                FileCount = mod.Disk.FileCount,
                EnabledInCount = mod.EnabledInCount,
                Added = mod.Added,
                Usage = mod.Usage,
                Keeper = keeper,
                Note = Reason(mod, keeper),

                // A copy that something has switched on is not pre-selected, however identical it
                // is. Identical files do not make it the same entry in somebody's collection.
                Selected = !keeper && mod.EnabledInCount == 0,
            });
        }

        return new DuplicateGroup
        {
            Kind = DuplicateKind.Identical,
            Key = group[0].Name,
            Members = members,
            Confidence = ContentConfidence.SameContent,
            Why = $"the same {group[0].Disk.FileCount} file(s), byte for byte, replacing the same "
                + $"{group[0].Disk.GamePaths.Count} game path(s) — options and metadata edits included.",
        };
    }

    private static string Reason(ModRecord mod, bool keeper)
    {
        if (keeper)
            return mod.EnabledInCount > 0
                ? $"kept: switched on in {mod.EnabledInCount} collection(s)"
                : "kept: the earliest of these to arrive";

        return mod.EnabledInCount > 0
            ? $"switched on in {mod.EnabledInCount} collection(s), so not pre-selected"
            : "a copy nothing uses";
    }

    /// <summary>Most used first, then earliest, then by folder name so it never varies.</summary>
    private static int Preference(ModRecord a, ModRecord b)
    {
        var byUse = b.EnabledInCount.CompareTo(a.EnabledInCount);

        if (byUse != 0) return byUse;

        var byAge = Order(a.Added).CompareTo(Order(b.Added));

        if (byAge != 0) return byAge;

        return string.CompareOrdinal(a.Directory, b.Directory);
    }

    /// <summary>A date for sorting, with "no date" placed last rather than in 1970.</summary>
    private static long Order(DateTimeOffset? when) =>
        when?.ToUnixTimeMilliseconds() ?? long.MaxValue;

    // ------------------------------------------------------------------ detector two

    /// <summary>
    /// The same mod by name and author, at more than one version.
    /// </summary>
    //
    // An empty author never groups. Otherwise every mod nobody credited becomes one enormous
    // family of unrelated things. The literal author "Unknown" is a real author string and does
    // group, which is a different case and a real one: fourteen mods in the library this was
    // written against are credited exactly that.
    public static List<DuplicateGroup> Superseded(IReadOnlyList<ModRecord> mods)
    {
        var families = new Dictionary<string, List<ModRecord>>(StringComparer.Ordinal);

        foreach (var mod in mods)
        {
            if (mod.Disk.Completeness == Completeness.Unreadable) continue;

            var author = NormaliseAuthor(mod.Author);

            if (author.Length == 0) continue;

            var name = NormaliseName(mod.Name);

            if (name.Length == 0) continue;

            var key = name + Unit + author;

            if (!families.TryGetValue(key, out var list))
            {
                list = [];
                families[key] = list;
            }

            list.Add(mod);
        }

        var groups = new List<DuplicateGroup>();

        foreach (var family in families.Values)
        {
            if (family.Count < 2) continue;

            var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var mod in family)
            {
                var parsed = VersionNumber.Parse(mod.Disk.Meta.Version);

                if (parsed.Parsed) versions.Add(parsed.ToString());
            }

            // Two copies at the same version are not a version problem, they are the first
            // detector's business - and it compares bytes rather than guessing from a label.
            if (versions.Count < 2) continue;

            groups.Add(BuildSuperseded(family));
        }

        groups.Sort(CompareByReclaim);

        return groups;
    }

    private static DuplicateGroup BuildSuperseded(List<ModRecord> family)
    {
        family.Sort(ByVersionDescending);

        var newest = family[0];
        var newestParsed = VersionNumber.Parse(newest.Disk.Meta.Version);

        // The case worth seeing rather than acting on: the old version is the one being worn and
        // the new one is not. That is usually deliberate - the update broke something - so it is
        // flagged, and nothing in the group is pre-selected.
        var oldInUse = false;

        foreach (var mod in family)
            if (mod != newest && mod.EnabledInCount > 0) oldInUse = true;

        var deliberate = oldInUse && newest.EnabledInCount == 0;

        var members = new List<DuplicateMember>(family.Count);

        for (var i = 0; i < family.Count; i++)
        {
            var mod = family[i];
            var keeper = i == 0;
            var parsed = VersionNumber.Parse(mod.Disk.Meta.Version);

            members.Add(new DuplicateMember
            {
                Directory = mod.Directory,
                Name = mod.Name,
                Author = mod.Author,
                Version = mod.Disk.Meta.Version,
                SizeOnDisk = mod.Disk.SizeOnDisk,
                FileCount = mod.Disk.FileCount,
                EnabledInCount = mod.EnabledInCount,
                Added = mod.Added,
                Usage = mod.Usage,
                Keeper = keeper,

                Note = keeper
                    ? $"kept: the highest version here ({Show(parsed, mod)})"
                    : parsed.Parsed
                        ? $"version {Show(parsed, mod)}, superseded by {Show(newestParsed, newest)}"
                        : "no version this plugin could read, so it is never the one kept",

                Selected = !keeper && !deliberate && mod.EnabledInCount == 0,
            });
        }

        return new DuplicateGroup
        {
            Kind = DuplicateKind.SupersededVersion,
            Key = $"{newest.Name} — {newest.Author}",
            Members = members,

            // Nothing was compared but the labels, and a version label is a claim by the author.
            Confidence = ContentConfidence.NotHashed,

            Why = deliberate
                ? "the same mod at several versions — and the older one is the one switched on, "
                + "which is usually on purpose, so nothing here is pre-selected."
                : "the same mod at several versions, matched on name and author. Only the labels "
                + "were compared, not the files.",
        };
    }

    private static string Show(VersionNumber parsed, ModRecord mod) =>
        parsed.Parsed ? parsed.ToString()
        : mod.Disk.Meta.Version.Length > 0 ? mod.Disk.Meta.Version
        : "no version";

    /// <summary>Highest version first; ties on date, then folder name.</summary>
    private static int ByVersionDescending(ModRecord a, ModRecord b)
    {
        var byVersion = VersionNumber.Parse(b.Disk.Meta.Version)
            .CompareTo(VersionNumber.Parse(a.Disk.Meta.Version));

        if (byVersion != 0) return byVersion;

        var byDate = Order(b.Added).CompareTo(Order(a.Added));

        if (byDate != 0) return byDate;

        return string.CompareOrdinal(a.Directory, b.Directory);
    }

    /// <summary>Trimmed, collapsed, stripped of a version-ish tail, letters and digits only.</summary>
    public static string NormaliseName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";

        var text = name.Trim();

        // A trailing version in the name itself: "My Mod v1.2", "My Mod (1.2)", "My Mod - 1.2".
        text = StripVersionTail(text);

        var builder = new System.Text.StringBuilder(text.Length);

        foreach (var ch in text)
            if (char.IsLetterOrDigit(ch))
                builder.Append(char.ToLowerInvariant(ch));

        return builder.ToString();
    }

    private static string StripVersionTail(string text)
    {
        var end = text.Length;

        while (end > 0 && (char.IsWhiteSpace(text[end - 1]) || text[end - 1] == ')'
                                                            || text[end - 1] == ']'))
            end--;

        var at = end;

        while (at > 0 && (char.IsAsciiDigit(text[at - 1]) || text[at - 1] == '.')) at--;

        // Nothing numeric at the end, so there is no version tail to take off.
        if (at == end) return text;

        while (at > 0 && (text[at - 1] == 'v' || text[at - 1] == 'V')) at--;

        while (at > 0 && (char.IsWhiteSpace(text[at - 1]) || text[at - 1] == '-'
                                                          || text[at - 1] == '('
                                                          || text[at - 1] == '['
                                                          || text[at - 1] == '_'))
            at--;

        // "1.2" on its own is not a name with a version on the end; it is the whole name.
        return at == 0 ? text : text[..at];
    }

    public static string NormaliseAuthor(string? author)
    {
        if (string.IsNullOrWhiteSpace(author)) return "";

        var builder = new System.Text.StringBuilder(author.Length);
        var space = false;

        foreach (var ch in author.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                space = true;
                continue;
            }

            if (space && builder.Length > 0) builder.Append(' ');

            space = false;
            builder.Append(char.ToLowerInvariant(ch));
        }

        return builder.ToString();
    }

    // ------------------------------------------------------------------ detector three

    /// <summary>
    /// Mods switched off everywhere whose every change is already covered by one that is on.
    /// </summary>
    //
    // Not pairwise: 854 mods pairwise is 364,000 set comparisons. An inverted index from each
    // change to the mods that make it turns it into intersecting posting lists, starting from the
    // shortest, so the cost is bounded by the rarest thing the candidate touches.
    //
    // Labelled "redundant by coverage", not "duplicate", because a path subset does not prove the
    // bytes match. Where the overlapping files differ in size the content certainly differs, and
    // that row is never pre-selected.
    public static List<DuplicateGroup> Redundant(IReadOnlyList<ModRecord> mods)
    {
        var usable = new List<ModRecord>();

        foreach (var mod in mods)
            if (mod.Disk.Completeness == Completeness.Complete && mod.Disk.GamePaths.Count > 0)
                usable.Add(mod);

        var index = new Dictionary<string, List<int>>(StringComparer.Ordinal);

        for (var i = 0; i < usable.Count; i++)
            foreach (var path in usable[i].Disk.GamePaths)
            {
                if (!index.TryGetValue(path, out var posting))
                {
                    posting = [];
                    index[path] = posting;
                }

                posting.Add(i);
            }

        var groups = new List<DuplicateGroup>();

        for (var i = 0; i < usable.Count; i++)
        {
            var candidate = usable[i];

            // Only a mod nothing has switched on. One in use is not redundant however well covered.
            if (candidate.Usage != UnusedTier.DisabledEverywhere) continue;

            var supersets = Supersets(usable, index, i);

            if (supersets.Count == 0) continue;

            groups.Add(BuildRedundant(candidate, usable, supersets));
        }

        groups.Sort(CompareByReclaim);

        return groups;
    }

    /// <summary>
    /// Which enabled mods cover everything this one touches, and more.
    /// </summary>
    //
    // Starts from the candidate's rarest change, so the first intersection is as small as it can
    // be. "And more" is the proper-subset test: an equal set is the first detector's business, not
    // this one, and a superset of the candidate is not covered by it.
    private static List<int> Supersets(
        List<ModRecord> usable, Dictionary<string, List<int>> index, int self)
    {
        var paths = usable[self].Disk.GamePaths;

        List<int>? shortest = null;
        var rarest = "";

        foreach (var path in paths)
        {
            if (!index.TryGetValue(path, out var posting)) return [];

            if (shortest is null || posting.Count < shortest.Count)
            {
                shortest = posting;
                rarest = path;
            }
        }

        if (shortest is null) return [];

        var live = new HashSet<int>();

        foreach (var other in shortest)
        {
            if (other == self) continue;

            // Only something bigger can be a proper superset, and only something in use can make
            // the candidate redundant.
            if (usable[other].Disk.GamePaths.Count <= paths.Count) continue;
            if (usable[other].EnabledInCount == 0) continue;

            live.Add(other);
        }

        foreach (var path in paths)
        {
            if (live.Count == 0) break;
            if (string.Equals(path, rarest, StringComparison.Ordinal)) continue;

            var posting = index[path];
            var present = new HashSet<int>(posting);

            live.RemoveWhere(other => !present.Contains(other));
        }

        var result = new List<int>(live);
        result.Sort();

        return result;
    }

    private static DuplicateGroup BuildRedundant(
        ModRecord candidate, List<ModRecord> usable, List<int> supersets)
    {
        var members = new List<DuplicateMember>(supersets.Count + 1);
        var confidence = ContentConfidence.NotHashed;
        var differing = 0;

        foreach (var index in supersets)
            if (OverlapDiffersInSize(candidate, usable[index])) differing++;

        if (differing == supersets.Count && supersets.Count > 0)
            confidence = ContentConfidence.DifferentContent;

        var best = usable[supersets[0]];

        foreach (var index in supersets)
            if (usable[index].EnabledInCount > best.EnabledInCount) best = usable[index];

        members.Add(new DuplicateMember
        {
            Directory = best.Directory,
            Name = best.Name,
            Author = best.Author,
            Version = best.Disk.Meta.Version,
            SizeOnDisk = best.Disk.SizeOnDisk,
            FileCount = best.Disk.FileCount,
            EnabledInCount = best.EnabledInCount,
            Added = best.Added,
            Usage = best.Usage,
            Keeper = true,
            Note = $"kept: switched on in {best.EnabledInCount} collection(s), and it covers "
                 + $"all {candidate.Disk.GamePaths.Count} of the other's change(s)",
        });

        members.Add(new DuplicateMember
        {
            Directory = candidate.Directory,
            Name = candidate.Name,
            Author = candidate.Author,
            Version = candidate.Disk.Meta.Version,
            SizeOnDisk = candidate.Disk.SizeOnDisk,
            FileCount = candidate.Disk.FileCount,
            EnabledInCount = 0,
            Added = candidate.Added,
            Usage = candidate.Usage,
            Keeper = false,

            Note = confidence == ContentConfidence.DifferentContent
                ? "covered by the above, but the shared files are different sizes, so the content "
                + "is not the same — look before you act"
                : "switched off everywhere, and everything it changes is covered",

            // Different sizes mean different bytes, with certainty. Those are never pre-selected:
            // the mod may be the one that actually looks right.
            Selected = confidence != ContentConfidence.DifferentContent,
        });

        return new DuplicateGroup
        {
            Kind = DuplicateKind.RedundantByCoverage,
            Key = candidate.Name,
            Members = members,
            Confidence = confidence,

            Why = supersets.Count == 1
                ? "everything this mod changes is also changed by one that is switched on, which "
                + "changes more besides. Compared by what they touch and by file size, not by "
                + "hashing every byte."
                : $"everything this mod changes is also changed by {supersets.Count} mods that are "
                + "switched on. Compared by what they touch and by file size.",
        };
    }

    /// <summary>
    /// True when a file both mods replace is a different size in each.
    /// </summary>
    //
    // A different size is proof of different content, and it costs nothing to know. Equal sizes
    // prove nothing, which is why the confidence stays "not hashed" rather than becoming "same":
    // claiming the stronger thing is how somebody deletes the mod that was working.
    private static bool OverlapDiffersInSize(ModRecord a, ModRecord b)
    {
        var mine = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var entry in GamePathSet.Entries(a.Disk.Containers))
            if (entry.Relative.Length > 0)
                mine[entry.Tagged] = a.Disk.FileSizes.GetValueOrDefault(entry.Relative, -1L);

        foreach (var entry in GamePathSet.Entries(b.Disk.Containers))
        {
            if (entry.Relative.Length == 0) continue;
            if (!mine.TryGetValue(entry.Tagged, out var size)) continue;

            if (size != b.Disk.FileSizes.GetValueOrDefault(entry.Relative, -1L)) return true;
        }

        return false;
    }

    // ------------------------------------------------------------------ hashing, combined purely

    /// <summary>
    /// Folds one file's digest into a mod's, tagged by where in the mod it sits.
    /// </summary>
    //
    // Tagged and order-independent on purpose. Two mods that hold the same bytes under different
    // game paths are not the same mod, and two that list the same files in a different order are.
    // This lives here, with the detectors, rather than in the file reader: it is the definition of
    // what "the same content" means, and that belongs where it can be tested.
    public static ulong CombineFile(ulong running, string taggedEntry, ulong fileDigest) =>
        Digest.Combine(running, Digest.Of($"{taggedEntry}{Unit}{Digest.ToHex(fileDigest)}"));

    /// <summary>Starts a content digest, so an empty mod still has a defined one.</summary>
    public static ulong StartContent(string label) => Digest.Of(label);

    /// <summary>
    /// Folds a set of per-file digests into one, in an order that cannot vary.
    /// </summary>
    //
    // The sort is what makes it a set rather than a list. Penumbra writes its JSON in whatever
    // order it happens to hold things, so two byte-identical re-imports can enumerate the same
    // files differently - and without this they would hash differently and never be found.
    public static ulong CombineAll(string label, IEnumerable<(string Tagged, ulong Digest)> files)
    {
        var parts = new List<string>();

        foreach (var file in files) parts.Add($"{file.Tagged}{Unit}{Digest.ToHex(file.Digest)}");

        parts.Sort(StringComparer.Ordinal);

        var hash = StartContent(label);

        foreach (var part in parts) hash = Digest.Combine(hash, Digest.Of(part));

        return hash;
    }

    // ------------------------------------------------------------------ ordering

    private static int CompareGroups(List<ModRecord> a, List<ModRecord> b)
    {
        long mine = 0;
        long theirs = 0;

        for (var i = 1; i < a.Count; i++) mine += a[i].Disk.SizeOnDisk;
        for (var i = 1; i < b.Count; i++) theirs += b[i].Disk.SizeOnDisk;

        if (mine != theirs) return theirs.CompareTo(mine);

        return string.CompareOrdinal(a[0].Directory, b[0].Directory);
    }

    private static int CompareByReclaim(DuplicateGroup a, DuplicateGroup b)
    {
        var byBytes = b.ReclaimableBytes.CompareTo(a.ReclaimableBytes);

        if (byBytes != 0) return byBytes;

        return string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
    }
}
