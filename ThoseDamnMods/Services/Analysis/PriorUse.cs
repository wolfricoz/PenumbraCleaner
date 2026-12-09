using System;
using System.Collections.Generic;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Analysis;

/// <summary>Works out what a mod was switched on in, from the record kept before it was.</summary>
//
// A mod can only be deleted once it has been switched off everywhere, so by the time a deletion
// happens there is nothing live left to read: the only account of where the mod used to be on is
// the one written down when it was filed away. That account lives in the layout snapshots, which
// are pruned to the last ten - and a backup zip is kept forever. So the answer is resolved here
// and copied into the backup's own manifest, where it outlives the snapshot it came from.
//
// Pure, and tested, because getting it wrong is how a restore quietly switches a mod on in the
// wrong collection.
public static class PriorUse
{
    /// <summary>
    /// For each mod, the collections the newest record says it was switched on in.
    /// </summary>
    //
    // Newest wins outright rather than merging. The records are stacked history: a mod filed away
    // in March, taken back out, and filed away again in June was switched on in whatever June
    // found, and March's list is simply out of date. Merging the two would re-enable it somewhere
    // it had deliberately been turned off in between.
    public static Dictionary<string, List<PriorCollection>> Resolve(
        IReadOnlyList<string> directories,
        IReadOnlyList<IReadOnlyDictionary<string, List<string>>> newestFirst,
        IReadOnlyDictionary<Guid, string> collectionNames)
    {
        var found = new Dictionary<string, List<PriorCollection>>(StringComparer.OrdinalIgnoreCase);

        foreach (var directory in directories)
        {
            if (directory.Length == 0) continue;
            if (found.ContainsKey(directory)) continue;

            foreach (var record in newestFirst)
            {
                if (!record.TryGetValue(directory, out var ids)) continue;

                // An entry that exists and is empty is an answer, not a miss: it means the mod was
                // on in nothing when it was filed. Stopping here is the point - looking further
                // back would find an older, truer-looking list and act on it.
                found[directory] = Collections(ids, collectionNames);
                break;
            }
        }

        return found;
    }

    /// <summary>Turns the stored id strings into collections, naming them where we still can.</summary>
    private static List<PriorCollection> Collections(
        List<string>? ids, IReadOnlyDictionary<Guid, string> names)
    {
        var collections = new List<PriorCollection>();

        if (ids is null) return collections;

        var seen = new HashSet<Guid>();

        foreach (var text in ids)
        {
            if (!Guid.TryParse(text, out var id)) continue;

            // The empty GUID is Penumbra's "no collection" and is never something to switch a mod
            // on in. It reaching this far would be a bug upstream of here, not a thing to obey.
            if (id == Guid.Empty) continue;

            if (!seen.Add(id)) continue;

            collections.Add(new PriorCollection(id, names.GetValueOrDefault(id, "")));
        }

        return collections;
    }
}
