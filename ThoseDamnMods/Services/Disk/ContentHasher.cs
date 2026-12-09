using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using ThoseDamnMods.Models;
using ThoseDamnMods.Services.Analysis;

namespace ThoseDamnMods.Services.Disk;

/// <summary>Reads files and digests them. The only file that names XxHash128.</summary>
//
// XXH3 rather than a cryptographic hash, deliberately. This is a de-duplication heuristic that a
// person confirms in a preview before anything happens, not a security boundary, so the question is
// which hash keeps the pipeline waiting on the disk rather than on the CPU. SHA-256 manages perhaps
// 2 GB/s even with hardware acceleration and would become the bottleneck on multi-gigabyte texture
// sets; XXH3 runs several times faster than any consumer NVMe can feed it. It is also what Penumbra
// itself uses, so the numbers are at least conceptually comparable.
//
// Containment, for the same reason LocalDataSnapshot has it: no type from System.IO.Hashing appears
// in a field, a parameter or a return, so if the dll ever failed to reach the packaged zip the
// failure is one catchable exception from inside one method rather than a plugin that will not load
// over a column in a table. Everything here returns our own ulong.
//
// The 128-bit digest is folded into 64 bits, because that is what the grouping dictionaries are
// keyed on. A collision would put two different mods in one candidate group, where the next tier or
// the person reading the preview throws it out; it can cost a wasted comparison, never a lost mod.
public static class ContentHasher
{
    /// <summary>Read in chunks this size, so cancelling mid-file is immediate.</summary>
    private const int ChunkBytes = 1024 * 1024;

    /// <summary>What a pass cost, so the UI can say and the report can record it.</summary>
    public sealed class Tally
    {
        private long files;
        private long bytes;

        public int Files => (int)Interlocked.Read(ref files);

        public long Bytes => Interlocked.Read(ref bytes);

        public void Add(long read)
        {
            Interlocked.Increment(ref files);
            Interlocked.Add(ref bytes, read);
        }
    }

    /// <summary>False when System.IO.Hashing did not reach the build, which is a packaging bug.</summary>
    public static bool Available
    {
        get
        {
            if (available is not null) return available.Value;

            try
            {
                Probe();
                available = true;
            }
            catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException
                                           or BadImageFormatException)
            {
                Svc.Log.Error(ex, "TDMD: System.IO.Hashing is missing from the build, so duplicate "
                                + "detection by content is unavailable. This is a packaging bug.");
                available = false;
            }
            catch (Exception ex)
            {
                Svc.Log.Error(ex, "TDMD: the hasher would not start.");
                available = false;
            }

            return available.Value;
        }
    }

    private static bool? available;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Probe()
    {
        var hash = new System.IO.Hashing.XxHash128();

        hash.Append(new byte[] { 1, 2, 3 });
        hash.GetCurrentHash();
    }

    // ------------------------------------------------------------------ tier three

    /// <summary>
    /// A digest of each file's size and both of its ends, rather than all of it.
    /// </summary>
    //
    // Almost always decisive, and cheap where it matters most: a 40 MB texture costs two 64 KiB
    // reads instead of 40 MB. Two files that differ anywhere usually differ in a header or a
    // trailer, and anything that gets past this is settled by tier four reading the lot.
    public static ulong Quick(
        string root, ModRecord mod, int window, Tally tally, CancellationToken token)
    {
        return Digest(root, mod, tally, token, (stream, length, read) =>
            QuickFile(stream, length, window, read));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong QuickFile(Stream stream, long length, int window, Action<long> read)
    {
        var hash = new System.IO.Hashing.XxHash128();

        hash.Append(BitConverter.GetBytes(length));

        var buffer = new byte[Math.Min(window, ChunkBytes)];

        var head = Fill(stream, buffer);

        hash.Append(buffer.AsSpan(0, head));

        long counted = head;

        if (length > buffer.Length)
        {
            stream.Seek(Math.Max(0, length - buffer.Length), SeekOrigin.Begin);

            var tail = Fill(stream, buffer);

            hash.Append(buffer.AsSpan(0, tail));
            counted += tail;
        }

        read(counted);

        return Fold(hash.GetCurrentHash());
    }

    // ------------------------------------------------------------------ tier four

    /// <summary>Every byte of every file, in chunks, so cancelling is immediate.</summary>
    public static ulong Full(string root, ModRecord mod, Tally tally, CancellationToken token)
    {
        return Digest(root, mod, tally, token, (stream, length, read) =>
            FullFile(stream, read, token));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong FullFile(Stream stream, Action<long> read, CancellationToken token)
    {
        var hash = new System.IO.Hashing.XxHash128();
        var buffer = new byte[ChunkBytes];
        long counted = 0;

        while (true)
        {
            // Once per megabyte, so cancelling halfway through a 500 MB mod takes effect at once
            // rather than when the file happens to end.
            token.ThrowIfCancellationRequested();

            var got = stream.Read(buffer, 0, buffer.Length);

            if (got <= 0) break;

            hash.Append(buffer.AsSpan(0, got));
            counted += got;
        }

        read(counted);

        return Fold(hash.GetCurrentHash());
    }

    // ------------------------------------------------------------------ shared

    /// <summary>
    /// Digests every file the mod has, tagged by where in the mod it sits.
    /// </summary>
    //
    // The combining is DuplicateFinder's, not this file's: what "the same content" means is part of
    // the detection logic and belongs where it can be tested without a disk. This only reads bytes.
    private static ulong Digest(
        string root,
        ModRecord mod,
        Tally tally,
        CancellationToken token,
        Func<Stream, long, Action<long>, ulong> digestOne)
    {
        var folder = Path.Combine(root, mod.Directory);
        var files = new List<(string Tagged, ulong Digest)>();

        foreach (var entry in GamePathSet.Entries(mod.Disk.Containers))
        {
            token.ThrowIfCancellationRequested();

            // A swap or a metadata edit has no file. Its identity is already in the tag itself,
            // which is part of the path set that got this mod into a candidate group at all.
            if (entry.Relative.Length == 0)
            {
                files.Add((entry.Tagged, 0UL));
                continue;
            }

            try
            {
                using var stream = new FileStream(
                    Path.Combine(folder, entry.Relative), FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, ChunkBytes);

                files.Add((entry.Tagged, digestOne(stream, stream.Length, tally.Add)));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // A file that will not open makes this mod's digest unlike any other mod's, which
                // is the honest answer: we do not know what it holds, so it is not a known copy of
                // anything. The unreadable path goes into the digest so it is at least stable.
                Svc.Log.Debug(ex, $"TDMD: could not hash {entry.Relative} in {mod.Directory}.");

                files.Add((entry.Tagged, Models.Digest.Of("unreadable:" + ex.GetType().Name)));
            }
        }

        return DuplicateFinder.CombineAll("content", files);
    }

    private static int Fill(Stream stream, byte[] buffer)
    {
        var total = 0;

        while (total < buffer.Length)
        {
            var got = stream.Read(buffer, total, buffer.Length - total);

            if (got <= 0) break;

            total += got;
        }

        return total;
    }

    /// <summary>Folds the 128-bit digest into the 64 bits everything here groups on.</summary>
    private static ulong Fold(byte[] hash)
    {
        if (hash.Length < 16) return Models.Digest.Of(Convert.ToHexString(hash));

        var low = BitConverter.ToUInt64(hash, 0);
        var high = BitConverter.ToUInt64(hash, 8);

        return Models.Digest.Combine(low, high);
    }
}
