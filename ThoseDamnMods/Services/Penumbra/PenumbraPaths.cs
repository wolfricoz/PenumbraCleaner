using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ThoseDamnMods.Services.Penumbra;

/// <summary>Finds Penumbra's own folders and files on disk.</summary>
//
// The config folder is deliberately derived rather than hardcoded. %AppData%\XIVLauncher\
// pluginConfigs\Penumbra is where it normally sits, but that is wrong for a portable install and
// wrong again for XLCore on Wine. Our own config directory is a sibling of Penumbra's, so going up
// one level and across is correct wherever the launcher put things.
//
// Nothing in here writes. The plugin never writes inside Penumbra's config folder or its mod
// directory, and the architecture test keeps it that way.
public sealed class PenumbraPaths
{
    private string? cachedConfigDir;

    /// <summary>Penumbra's config folder, or null when we cannot find it.</summary>
    public string? ConfigDir
    {
        get
        {
            var over = Plugin.Config.PenumbraConfigDirOverride;

            if (!string.IsNullOrWhiteSpace(over))
                return LooksLikePenumbra(over) ? over : null;

            if (cachedConfigDir is not null) return cachedConfigDir;

            foreach (var candidate in Candidates())
            {
                if (!LooksLikePenumbra(candidate)) continue;

                cachedConfigDir = candidate;
                return candidate;
            }

            return null;
        }
    }

    /// <summary>Everywhere worth looking, best guess first.</summary>
    public IEnumerable<string> Candidates()
    {
        // The sibling of our own config directory. Correct for every launcher layout, because
        // Dalamud puts every plugin's config in the same parent.
        string? sibling = null;

        try
        {
            var parent = Svc.PluginInterface.ConfigDirectory.Parent;
            if (parent is not null) sibling = Path.Combine(parent.FullName, "Penumbra");
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: could not work out where plugin configs live.");
        }

        if (sibling is not null) yield return sibling;

        string? roaming = null;

        try
        {
            roaming = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "XIVLauncher", "pluginConfigs", "Penumbra");
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: could not read the roaming app data path.");
        }

        if (roaming is not null) yield return roaming;
    }

    /// <summary>A folder is Penumbra's if it holds the config file Penumbra always writes.</summary>
    public static bool LooksLikePenumbra(string dir)
    {
        try
        {
            return File.Exists(Path.Combine(dir, "config", "penumbra.json"));
        }
        catch (Exception)
        {
            return false;
        }
    }

    public string? MainConfigFile =>
        ConfigDir is { } dir ? Path.Combine(dir, "config", "penumbra.json") : null;

    public string? ModDataDb =>
        ConfigDir is { } dir ? Path.Combine(dir, "mod_data.db") : null;

    public string? CollectionsDir =>
        ConfigDir is { } dir ? Path.Combine(dir, "collections") : null;

    public string? ActiveCollectionsFile =>
        ConfigDir is { } dir ? Path.Combine(dir, "active_collections.json") : null;

    /// <summary>
    /// The mod root as Penumbra's own config file records it.
    ///
    /// Only a fallback. Asking Penumbra over IPC is better, because the config file on disk lags
    /// behind a change made in the current session until Penumbra next saves.
    /// </summary>
    public string? ModDirectoryFromConfig()
    {
        if (MainConfigFile is not { } file) return null;

        try
        {
            if (!File.Exists(file)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(file));

            if (!doc.RootElement.TryGetProperty("ModDirectory", out var value)) return null;

            var path = value.GetString();

            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: could not read ModDirectory out of {file}.");
            return null;
        }
    }
}
