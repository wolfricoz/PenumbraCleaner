using System;
using System.Collections;
using System.Collections.Generic;

namespace ThoseDamnMods.Services.Penumbra;

/// <summary>How one mod is set in one collection, read out of Penumbra's tuple.</summary>
public readonly record struct RawModSetting(bool Enabled, int Priority, bool Inherited, bool Temporary);

/// <summary>Unpacks GetAllModSettings, whose tuple elements are unnamed upstream.</summary>
//
// The call returns (PenumbraApiEc, Dictionary<string, (bool, int, Dictionary<string, List<string>>,
// bool, bool)>?). None of those five elements is named in Penumbra's own source, so the readings
// below - enabled, priority, settings, inherited, temporary - are inferred from position and from
// what the surrounding API does with them.
//
// Which is why the probe prints one row in full. A mod the user can see is enabled in Penumbra's own
// window must come back with Enabled true here, and until that has been checked by eye the unused
// detection is not to be trusted. Reading it wrong would call used mods unused, which is the one
// mistake in this plugin that could lose someone's work.
//
// One call per collection, not per mod: sixteen calls instead of eight hundred, and it sidesteps
// GetSettingsInAllCollections, whose out-parameter a call gate cannot express.
public static class ModSettingsReader
{
    /// <summary>Reads the whole payload into mod folder name to settings.</summary>
    public static Dictionary<string, RawModSetting> Read(object? payload, out string note)
    {
        var result = new Dictionary<string, RawModSetting>(StringComparer.OrdinalIgnoreCase);

        if (payload is null)
        {
            note = "Penumbra returned nothing";
            return result;
        }

        // Element 1 is the error code, element 2 the dictionary.
        var code = Ipc.AsInt(Ipc.ReadMember(payload, "Item1"));
        var dictionary = Ipc.ReadMember(payload, "Item2");

        if (dictionary is null)
        {
            note = code is null
                ? $"could not read a dictionary out of {Ipc.Describe(payload)}"
                : $"Penumbra answered with code {code} and no settings";
            return result;
        }

        if (dictionary is not IDictionary map)
        {
            note = $"the settings came back as {Ipc.Describe(dictionary)}, which is not a dictionary";
            return result;
        }

        foreach (DictionaryEntry entry in map)
        {
            if (entry.Key is not string directory || entry.Value is null) continue;

            result[directory] = ReadOne(entry.Value);
        }

        note = $"{result.Count} mod(s)";
        return result;
    }

    /// <summary>Reads the five-element settings tuple for one mod.</summary>
    public static RawModSetting ReadOne(object value)
    {
        var enabled = Ipc.ReadMember(value, "Item1") as bool? ?? false;
        var priority = Ipc.AsInt(Ipc.ReadMember(value, "Item2")) ?? 0;

        // Elements 4 and 5 are two bools whose order is not documented, so these two readings are
        // inferred from position. Nothing may depend on them: UsageAnalyser.Judge consults Enabled
        // and nothing else, precisely so that reading these the wrong way round stays cosmetic.
        // Whether inheritance counts as usage is settled by the ignoreInheritance flag we pass
        // Penumbra, which needs no inference at all.
        var inherited = Ipc.ReadMember(value, "Item4") as bool? ?? false;
        var temporary = Ipc.ReadMember(value, "Item5") as bool? ?? false;

        return new RawModSetting(enabled, priority, inherited, temporary);
    }

    /// <summary>Spells out one raw row for the probe, so the element order can be checked by eye.</summary>
    public static string DescribeOne(object value)
    {
        var parts = new List<string>(5);

        for (var i = 1; i <= 5; i++)
        {
            var element = Ipc.ReadMember(value, "Item" + i);
            parts.Add($"Item{i}={Ipc.AsName(element)}");
        }

        return string.Join(", ", parts);
    }
}
