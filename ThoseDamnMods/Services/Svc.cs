using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace ThoseDamnMods.Services;

/// <summary>Dalamud service locator, filled once from PluginInterface.Create.</summary>
//
// Same shape as the other three plugins. This one needs far fewer services than they do: nothing
// here reads the game's memory or watches addons, because everything comes from Penumbra's IPC and
// from files on disk.
public class Svc
{
    [PluginService] public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] public static ICommandManager Commands { get; private set; } = null!;
    [PluginService] public static IChatGui Chat { get; private set; } = null!;
    [PluginService] public static IFramework Framework { get; private set; } = null!;
    [PluginService] public static IPluginLog Log { get; private set; } = null!;

    /// <summary>The game's own data sheets. Needed only to turn an item id into a model.</summary>
    //
    // Glamourer designs store item row ids and nothing else - no name, no model. Going from one of
    // those to the mods that could change it means reading ModelMain out of the Item sheet, and
    // there is no other source for that. This is the only service here that touches game data.
    [PluginService] public static IDataManager Data { get; private set; } = null!;
}
