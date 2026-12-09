using System.Collections.Generic;

namespace ThoseDamnMods.Models;

/// <summary>One set of redirections: the game paths a mod replaces and what it points them at.</summary>
//
// Penumbra calls this a container. A mod has one for its default data plus one per option of every
// group, and the mod's real file set is the union of all of them. Treating only the default data as
// "the mod" would call two mods identical when their options differ completely.
public sealed class ModContainer
{
    /// <summary>Group this container belongs to, or empty for the mod's default data.</summary>
    public string GroupName { get; init; } = "";

    /// <summary>Option within the group, or empty for the mod's default data.</summary>
    public string OptionName { get; init; } = "";

    /// <summary>Game path to the mod-relative file that replaces it.</summary>
    public Dictionary<string, string> Files { get; init; } = [];

    /// <summary>Game path to another game path it is served from instead.</summary>
    public Dictionary<string, string> FileSwaps { get; init; } = [];

    /// <summary>
    /// A stable digest of the manipulations array, rather than the array itself.
    ///
    /// Manipulations are metadata edits — EQP, EQDP, GMP, EST entries and the like. They matter for
    /// identity (two mods with the same textures but different EQDP edits are not the same mod) but
    /// nothing here needs to interpret them, so they are reduced to a digest at parse time.
    /// </summary>
    public string ManipulationDigest { get; init; } = "";

    public int ManipulationCount { get; init; }

    public bool IsEmpty => Files.Count == 0 && FileSwaps.Count == 0 && ManipulationCount == 0;
}

/// <summary>An option group read off a mod, with its options' containers.</summary>
public sealed class ModGroupFacts
{
    public string Name { get; init; } = "";

    /// <summary>Single, Multi, Imc or Combining. Kept as text; we do not act on it.</summary>
    public string Type { get; init; } = "";

    public int Priority { get; init; }

    public List<string> OptionNames { get; init; } = [];
}
