using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ThoseDamnMods.Models;

namespace ThoseDamnMods.Services.Llm;

/// <summary>Works through the library asking a local model to tag each mod.</summary>
//
// One mod at a time, on purpose. A local model is the slowest thing this plugin ever waits for -
// seconds per mod on a small one, much longer on a large - and firing eight hundred requests at a
// server that is also using the GPU the game is drawing with would be a poor trade for a column of
// labels. The queue runs in the background, saves as it goes, and can be stopped and picked up
// later without losing what it has done.
//
// Nothing here blocks the game. The request is awaited on a task; the framework tick only looks at
// whether the task has finished.
public sealed class Tagger
{
    private readonly LlmClient client;
    private readonly TagStore store;

    private readonly List<ModRecord> queue = [];
    private CancellationTokenSource? cancellation;
    private Task<LlmAnswer>? inFlight;
    private ModRecord? asking;
    private int cursor;
    private int tagged;
    private int failed;
    private string model = "";

    /// <summary>Stops after this many failures in a row, rather than grinding through the library.</summary>
    //
    // The same reasoning as the apply loop's limit. If the endpoint is wrong, or the model has been
    // unloaded, every one of eight hundred requests will fail the same way, and finding that out
    // three times is enough.
    private const int GiveUpAfter = 3;

    private int consecutiveFailures;

    public Tagger(LlmClient client, TagStore store)
    {
        this.client = client;
        this.store = store;
    }

    public bool IsRunning { get; private set; }

    public int Done => cursor;

    public int Total => queue.Count;

    public string Current => asking?.Name ?? "";

    public string LastResult { get; private set; } = "";

    public bool LastWasTrouble { get; private set; }

    /// <summary>Starts tagging. Set redoAll to re-ask about mods that already have tags.</summary>
    public bool Start(IReadOnlyList<ModRecord> mods, bool redoAll)
    {
        if (IsRunning) return false;

        var refusal = LlmClient.Refuse(
            Plugin.Config.LlmEndpoint, Plugin.Config.LlmModel, Plugin.Config.LlmAllowRemote);

        if (refusal.Length > 0)
        {
            LastResult = "Not started: " + refusal + ".";
            LastWasTrouble = true;
            return false;
        }

        queue.Clear();

        foreach (var mod in mods)
        {
            if (store.Excluded.Contains(mod.Directory)) continue;
            if (!redoAll && store.IsCurrent(mod.Directory)) continue;

            // A mod that would not parse has no useful facts to describe, and asking a model to
            // label something on the strength of its folder name is how a library fills up with
            // confident nonsense.
            if (mod.Disk.Completeness != Completeness.Complete) continue;

            queue.Add(mod);
        }

        if (queue.Count == 0)
        {
            LastResult = redoAll
                ? "There are no mods to tag."
                : "Every mod already has tags. Use \"tag everything again\" to redo them.";

            LastWasTrouble = false;
            return false;
        }

        model = Plugin.Config.LlmModel;
        cancellation = new CancellationTokenSource();
        cursor = 0;
        tagged = 0;
        failed = 0;
        consecutiveFailures = 0;
        asking = null;
        inFlight = null;
        LastResult = "";
        LastWasTrouble = false;
        IsRunning = true;

        Svc.Log.Information(
            $"TDMD: tagging {queue.Count} mod(s) with \"{model}\" at {Plugin.Config.LlmEndpoint}.");

        return true;
    }

    public void Stop()
    {
        if (!IsRunning) return;

        Finish($"Stopped. {tagged} mod(s) tagged, {failed} failed.", failed > 0);
    }

    /// <summary>Starts the next request, or collects the one in flight. Called from the tick.</summary>
    public void Tick()
    {
        if (!IsRunning) return;

        store.Tick();

        if (inFlight is not null)
        {
            if (!inFlight.IsCompleted) return;

            Collect();
            return;
        }

        if (cursor >= queue.Count)
        {
            Finish(failed == 0
                ? $"Tagged {tagged} mod(s)."
                : $"Tagged {tagged} mod(s); {failed} could not be tagged.", failed > 0);
            return;
        }

        var mod = queue[cursor];

        asking = mod;

        var token = cancellation?.Token ?? CancellationToken.None;

        inFlight = client.TagAsync(
            mod,
            Plugin.Config.LlmEndpoint,
            model,
            Plugin.Config.LlmApiStyle,
            Plugin.Config.LlmAllowRemote,
            token);
    }

    private void Collect()
    {
        var mod = asking;
        var task = inFlight;

        inFlight = null;
        asking = null;
        cursor++;

        if (task is null || mod is null) return;

        if (task.IsCanceled)
        {
            Finish($"Stopped. {tagged} mod(s) tagged.", false);
            return;
        }

        if (task.IsFaulted)
        {
            failed++;
            consecutiveFailures++;

            Svc.Log.Warning(task.Exception, $"TDMD: tagging \"{mod.Directory}\" threw.");

            GiveUpIfHopeless();
            return;
        }

        var answer = task.Result;

        if (!answer.Ok)
        {
            failed++;
            consecutiveFailures++;

            Svc.Log.Information($"TDMD: no tags for \"{mod.Directory}\" — {answer.Why}.");

            GiveUpIfHopeless(answer.Why);
            return;
        }

        consecutiveFailures = 0;
        tagged++;

        store.Set(mod.Directory, answer.Tags, model);
    }

    private void GiveUpIfHopeless(string why = "")
    {
        if (consecutiveFailures < GiveUpAfter) return;

        var detail = why.Length > 0 ? " Last reason: " + why + "." : "";

        Finish($"Gave up after {GiveUpAfter} failures in a row. {tagged} mod(s) were tagged "
             + $"before that.{detail}", true);
    }

    private void Finish(string message, bool trouble)
    {
        IsRunning = false;

        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already gone, which is fine: nothing is waiting on it.
        }

        cancellation?.Dispose();
        cancellation = null;
        inFlight = null;
        asking = null;
        queue.Clear();
        cursor = 0;

        store.Save();

        LastResult = message;
        LastWasTrouble = trouble;

        if (Plugin.Config.ReportToChat)
        {
            if (trouble) Svc.Chat.PrintError("[TDMD] " + message);
            else Svc.Chat.Print("[TDMD] " + message);
        }
    }

    /// <summary>Cancels anything in flight, for plugin unload.</summary>
    public void Dispose()
    {
        try
        {
            cancellation?.Cancel();
            cancellation?.Dispose();
        }
        catch (Exception ex)
        {
            Svc.Log.Debug(ex, "TDMD: tagger cancellation on dispose.");
        }

        cancellation = null;
        IsRunning = false;

        store.Save();
    }
}
