using System;
using System.Collections.Generic;
using Dalamud.Plugin.Ipc;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Penumbra;

/// <summary>Every question we ask Penumbra. Holds no call that changes anything.</summary>
//
// Subscribed by hand rather than through the Penumbra.Api NuGet package, the same way Those Damn
// Moogles talks to Lifestream. The package would pull its own dependencies into our load context
// for no gain: we need ten calls, and the labels are stable strings.
//
// The split from PenumbraGateway is deliberate and enforced by a test. This file may read anything
// and is safe to call freely; the gateway is the only place that can change Penumbra's state.
public sealed class PenumbraIpc : IDisposable
{
    public const string InternalName = "Penumbra";

    /// <summary>The API major we were written against. A different one is treated as fatal.</summary>
    public const int ExpectedBreaking = 5;

    private readonly ICallGateSubscriber<(int Breaking, int Features)> apiVersion;
    private readonly ICallGateSubscriber<bool> enabledState;
    private readonly ICallGateSubscriber<string> modDirectory;
    private readonly ICallGateSubscriber<Dictionary<string, string>> modList;
    private readonly ICallGateSubscriber<Dictionary<Guid, string>> collections;
    private readonly ICallGateSubscriber<string, string, (int, string, bool, bool)> modPath;
    private readonly ICallGateSubscriber<string, string, Dictionary<string, object?>> changedItems;
    /// <summary>
    /// Spelled out in full because Dalamud matches a call gate's delegate type exactly.
    /// </summary>
    //
    // This cost a whole evening of every mod reading as unused, so it is worth stating plainly.
    // Subscribing with "object" as the return type compiles, and looks like the defensive choice,
    // but Dalamud casts its stored delegate to exactly Func<Guid, bool, bool, int, TRet>. The
    // return here is a ValueTuple - a struct - and delegate variance does not apply to structs, so
    // the cast throws on every single call and the whole thing degrades to "Penumbra said nothing".
    // Which is indistinguishable, from the outside, from a library where nothing is switched on.
    //
    // Every type in it is Penumbra's own shape but ours by name: all BCL, so nothing foreign
    // crosses into our load context.
    private readonly ICallGateSubscriber<Guid, bool, bool, int,
        (int Code, Dictionary<string, (bool Enabled, int Priority,
            Dictionary<string, List<string>> Settings, bool Inherited, bool Temporary)> Settings)>
        allModSettings;
    private readonly ICallGateSubscriber<int, string, string, int> openMainWindow;

    private readonly ICallGateSubscriber<string, bool, object> modDirectoryChanged;
    private readonly ICallGateSubscriber<object> initialized;
    private readonly ICallGateSubscriber<object> disposed;

    private Action? onLibraryInvalidated;

    public PenumbraIpc()
    {
        var pi = Svc.PluginInterface;

        apiVersion = pi.GetIpcSubscriber<(int, int)>("Penumbra.ApiVersion.V5");
        enabledState = pi.GetIpcSubscriber<bool>("Penumbra.GetEnabledState");
        modDirectory = pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
        modList = pi.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList");
        collections = pi.GetIpcSubscriber<Dictionary<Guid, string>>("Penumbra.GetCollections.V5");
        modPath = pi.GetIpcSubscriber<string, string, (int, string, bool, bool)>("Penumbra.GetModPath.V5");
        changedItems = pi.GetIpcSubscriber<string, string, Dictionary<string, object?>>("Penumbra.GetChangedItems.V5");
        allModSettings = pi.GetIpcSubscriber<Guid, bool, bool, int,
            (int, Dictionary<string, (bool, int, Dictionary<string, List<string>>, bool, bool)>)>(
            "Penumbra.GetAllModSettings");
        openMainWindow = pi.GetIpcSubscriber<int, string, string, int>("Penumbra.OpenMainWindow.V5");

        modDirectoryChanged = pi.GetIpcSubscriber<string, bool, object>("Penumbra.ModDirectoryChanged");
        initialized = pi.GetIpcSubscriber<object>("Penumbra.Initialized");
        disposed = pi.GetIpcSubscriber<object>("Penumbra.Disposed");
    }

    /// <summary>
    /// Raised when the mod directory moves, or Penumbra starts or stops.
    ///
    /// Every path and every mod name we hold becomes wrong at that moment, so the engine cancels
    /// whatever it is doing and marks its results stale rather than carrying on with stale data.
    /// </summary>
    public void SubscribeLibraryInvalidated(Action handler)
    {
        onLibraryInvalidated = handler;

        try
        {
            modDirectoryChanged.Subscribe(OnModDirectoryChanged);
            initialized.Subscribe(OnPenumbraLifecycle);
            disposed.Subscribe(OnPenumbraLifecycle);
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "TDMD: could not subscribe to Penumbra's events; "
                              + "a moved mod directory will need a manual rescan.");
        }
    }

    public void Dispose()
    {
        try
        {
            modDirectoryChanged.Unsubscribe(OnModDirectoryChanged);
            initialized.Unsubscribe(OnPenumbraLifecycle);
            disposed.Unsubscribe(OnPenumbraLifecycle);
        }
        catch (Exception ex)
        {
            Svc.Log.Debug(ex, "TDMD: could not unsubscribe from Penumbra's events.");
        }

        onLibraryInvalidated = null;
    }

    private void OnModDirectoryChanged(string path, bool valid)
    {
        Svc.Log.Information($"TDMD: Penumbra's mod directory changed to \"{path}\" (valid: {valid}).");
        onLibraryInvalidated?.Invoke();
    }

    private void OnPenumbraLifecycle() => onLibraryInvalidated?.Invoke();

    // ------------------------------------------------------------------ readiness

    public bool Installed => Ipc.IsLoaded(InternalName);

    /// <summary>
    /// Whether we may talk to Penumbra at all, and if not, why.
    ///
    /// The version check is strict on purpose. A breaking bump is exactly the release where
    /// argument orders and tuple shapes move, and this plugin writes to Penumbra's sort tree, so
    /// guessing wrong is worse than doing nothing until the plugin is updated.
    /// </summary>
    public PenumbraState State
    {
        get
        {
            if (!Installed) return PenumbraState.Missing;

            var version = ApiVersion();

            if (version is null) return PenumbraState.Missing;
            if (version.Value.Breaking != ExpectedBreaking) return PenumbraState.VersionMismatch;

            return GetEnabledState() ? PenumbraState.Ready : PenumbraState.LoadedButDisabled;
        }
    }

    public bool Ready => State == PenumbraState.Ready;

    /// <summary>A sentence for the header bar saying exactly what is wrong.</summary>
    public string StateDescription => State switch
    {
        PenumbraState.Ready => "Penumbra is ready.",
        PenumbraState.Missing => "Penumbra is not installed, or not loaded.",
        PenumbraState.LoadedButDisabled => "Penumbra is loaded but its mods are switched off.",
        PenumbraState.VersionMismatch =>
            $"Penumbra's API is v{ApiVersion()?.Breaking.ToString() ?? "?"}; "
            + $"this plugin was written for v{ExpectedBreaking} and will not touch it.",
        _ => "Penumbra's state is unknown.",
    };

    public (int Breaking, int Features)? ApiVersion() =>
        Call<(int, int)?>(() => apiVersion.InvokeFunc(), null, nameof(ApiVersion));

    public bool GetEnabledState() => Call(() => enabledState.InvokeFunc(), false, nameof(GetEnabledState));

    // ------------------------------------------------------------------ the library

    public string GetModDirectory() => Call(() => modDirectory.InvokeFunc(), "", nameof(GetModDirectory));

    /// <summary>
    /// Every mod Penumbra knows, as folder name to display name.
    ///
    /// The orientation of this dictionary is not documented upstream, so the probe checks it by
    /// testing whether the keys exist as folders under the mod root. Everything in this plugin is
    /// keyed by the folder name, so getting it backwards would break all of it at once.
    /// </summary>
    public Dictionary<string, string> GetModList() =>
        Call(() => modList.InvokeFunc(), [], nameof(GetModList));

    public Dictionary<Guid, string> GetCollections() =>
        Call(() => collections.InvokeFunc(), [], nameof(GetCollections));

    /// <summary>Where a mod sits in the sort tree, and whether it was ever moved or renamed by hand.</summary>
    public (PenumbraEc Code, string FullPath, bool FullDefault, bool NameDefault) GetModPath(string directory)
    {
        var fallback = (PenumbraEc.UnknownError, "", true, true);

        try
        {
            var (code, path, fullDefault, nameDefault) = modPath.InvokeFunc(directory, "");

            return ((PenumbraEc)code, path ?? "", fullDefault, nameDefault);
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: Penumbra.GetModPath failed for \"{directory}\".");
            return fallback;
        }
    }

    /// <summary>
    /// The changed items for one mod, in the shape Penumbra chose to hand them over in.
    ///
    /// Keys are item names. Values are undocumented upstream, which is why this returns them raw
    /// for <see cref="ChangedItemReader"/> to make sense of rather than pretending to a type.
    /// </summary>
    public Dictionary<string, object?> GetChangedItems(string directory) =>
        Call(() => changedItems.InvokeFunc(directory, ""), [], nameof(GetChangedItems));

    /// <summary>
    /// Every mod's settings in one collection, in one call.
    /// </summary>
    //
    // One call per collection rather than per mod: sixteen instead of eight hundred, and it
    // sidesteps GetSettingsInAllCollections, whose out-parameter a call gate cannot express.
    //
    // The tuple's elements are (Enabled, Priority, Settings, Inherited, Temporary), keyed by mod
    // folder name, and mods with no settings at all are left out. That is not inferred: it is what
    // Penumbra's own documentation for this call states, and it is checked against a real
    // collection by the probe before the unused verdicts are trusted.
    //
    // ignoreTemporary is true, so a mod switched on by another plugin for the length of a cutscene
    // does not read as something the user is using.
    public (PenumbraEc Code, Dictionary<string, RawModSetting> Settings, string Note)
        GetAllModSettings(Guid collectionId, bool ignoreInheritance)
    {
        var settings = new Dictionary<string, RawModSetting>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var (code, raw) = allModSettings.InvokeFunc(collectionId, ignoreInheritance, true, 0);

            if (raw is null)
                return ((PenumbraEc)code, settings, $"code {(PenumbraEc)code} and no settings");

            foreach (var pair in raw)
                settings[pair.Key] = new RawModSetting(
                    pair.Value.Item1, pair.Value.Item2, pair.Value.Item4, pair.Value.Item5);

            return ((PenumbraEc)code, settings, $"{settings.Count} mod(s)");
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: Penumbra.GetAllModSettings failed for {collectionId}.");

            return (PenumbraEc.UnknownError, settings, $"the call itself failed: {ex.Message}");
        }
    }

    /// <summary>The same answer unopened, so the probe can print one row exactly as it arrived.</summary>
    public object? GetAllModSettingsRaw(Guid collectionId, bool ignoreInheritance) =>
        Call<object?>(() => allModSettings.InvokeFunc(collectionId, ignoreInheritance, true, 0),
            null, nameof(GetAllModSettingsRaw));

    /// <summary>
    /// Opens Penumbra's own window on a mod.
    ///
    /// Changes nothing about the mod, so it belongs here rather than behind the gateway. It is also
    /// the single most useful thing this plugin can do with a row the user is looking at: finding
    /// one mod by hand in a tree of eight hundred is the problem, not reading its settings.
    /// </summary>
    public PenumbraEc OpenModInPenumbra(string directory)
    {
        try
        {
            return (PenumbraEc)openMainWindow.InvokeFunc((int)PenumbraTab.Mods, directory, "");
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: could not open Penumbra on \"{directory}\".");
            return PenumbraEc.UnknownError;
        }
    }

    private static T Call<T>(Func<T> action, T fallback, string what)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, $"TDMD: Penumbra.{what} failed.");
            return fallback;
        }
    }
}
