using System;
using System.IO;

namespace ThoseDamnMods.Services.Glamourer;

/// <summary>Finds Glamourer's own config folder, the same way Penumbra's is found.</summary>
//
// Derived rather than hardcoded, for the reason PenumbraPaths gives: our config directory is a
// sibling of every other plugin's, so going up one and across is right wherever the launcher put
// things. Nothing here writes, and nothing here needs Glamourer to be loaded.
public static class GlamourerPaths
{
    private static string? cached;

    /// <summary>Glamourer's config folder, or an empty string when it is not there.</summary>
    public static string ConfigDir
    {
        get
        {
            if (cached is not null) return cached;

            try
            {
                var parent = Svc.PluginInterface.ConfigDirectory.Parent;

                if (parent is not null)
                {
                    var candidate = Path.Combine(parent.FullName, "Glamourer");

                    if (Directory.Exists(Path.Combine(candidate, "designs")))
                        return cached = candidate;
                }
            }
            catch (Exception ex)
            {
                Svc.Log.Warning(ex, "TDMD: could not work out where Glamourer keeps its designs.");
            }

            return cached = "";
        }
    }

    public static bool Installed => ConfigDir.Length > 0;
}
