using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ThoseDamnMods.Services;

/// <summary>Reads and writes our own bulk files under the plugin's config directory.</summary>
//
// The analysis cache, the path snapshots and the exported reports are all far too large to live in
// the plugin configuration, so they get their own files. Writes go through a temp file and a move,
// which is the pattern the Bartenders ledger uses: a crash or a kill mid-write then leaves the
// previous file intact rather than a half-written one.
public static class Storage
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Dir => Svc.PluginInterface.ConfigDirectory.FullName;

    public static string PathFor(string relative) => Path.Combine(Dir, relative);

    /// <summary>Makes sure a subdirectory of our config directory exists, and returns it.</summary>
    public static string EnsureDir(string relative)
    {
        var full = PathFor(relative);

        try
        {
            Directory.CreateDirectory(full);
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, $"TDMD: could not create {full}.");
        }

        return full;
    }

    /// <summary>Writes text so that an interrupted write cannot corrupt the existing file.</summary>
    public static bool WriteAtomic(string target, string contents)
    {
        try
        {
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            var tmp = target + ".tmp";
            File.WriteAllText(tmp, contents);
            File.Move(tmp, target, true);
            return true;
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, $"TDMD: could not write {target}.");
            return false;
        }
    }

    public static bool WriteJsonAtomic<T>(string target, T value)
    {
        try
        {
            return WriteAtomic(target, JsonSerializer.Serialize(value, Json));
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, $"TDMD: could not serialise {typeof(T).Name} for {target}.");
            return false;
        }
    }

    /// <summary>
    /// Renames a file out of the way rather than deleting it.
    ///
    /// Used for pruning old layout snapshots. Here rather than at the call site because this is
    /// the one file permitted to move things, which keeps the list of places that can lose data
    /// short enough to read - and a snapshot of someone's whole mod layout is the last thing that
    /// should be deleted on a housekeeping pass. A few kilobytes is a cheap price for that.
    /// </summary>
    public static bool Retire(string from, string to)
    {
        try
        {
            File.Move(from, to, true);
            return true;
        }
        catch (Exception ex)
        {
            Svc.Log.Debug(ex, $"TDMD: could not move {from} aside.");
            return false;
        }
    }

    /// <summary>
    /// Loads JSON, returning null rather than throwing when the file is missing or unreadable.
    ///
    /// Everything this loads is a cache or a convenience. None of it is the user's own data, so a
    /// file we cannot parse is worth a log line and a fresh start, not an error they have to act on.
    /// </summary>
    public static T? LoadJson<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;

            var text = File.ReadAllText(path);

            return string.IsNullOrWhiteSpace(text) ? null : JsonSerializer.Deserialize<T>(text, Json);
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: could not read {path}; carrying on without it.");
            return null;
        }
    }
}
