using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ValorantPorting.AppUtils;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Services;

/// <summary>
/// Loads every category while the startup splash is shown, so the workspace opens complete.
/// Only light data stays in memory: card metadata and the prop and animation indexes. Thumbnails
/// go to the disk cache, and meshes, previews and clips are still read on demand.
/// <para>
/// A game streamed from Riot is different: everything read is downloaded, so only the default tab is
/// loaded. The other tabs load when they are opened and thumbnails when their cards are shown.
/// </para>
/// </summary>
public static class AssetPreloader
{
    // The splash never waits longer than this. Whatever is left keeps loading behind the
    // workspace, or is loaded when its tab is opened, exactly as without the preload.
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(75);

    // With plenty of free RAM the GC lets the scans' garbage pile up to several GB before it
    // collects. Past this much growth, a background collection keeps the peak close to what is used.
    private const long TrimStep = 512L << 20;
    private static int _trimRequest = -1;
    private static int _settling;
    // A first visit's scan is collected once its tab has arrived, not during the slide.
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(2);
    private static bool _preloading;

    public static async Task Run(CollectionLoaders handlers, GameSession game, IProgress<StartupProgress>? progress)
    {
        // The preload releases its memory once at the end, not after every category.
        _preloading = true;
        try { await Preload(handlers, game, progress); }
        finally { _preloading = false; }
    }

    private static async Task Preload(CollectionLoaders handlers, GameSession game, IProgress<StartupProgress>? progress)
    {
        var clock = Stopwatch.StartNew();
        using var deadline = new CancellationTokenSource(Budget);
        var token = deadline.Token;

        var characters = handlers.Characters;
        var complete = await Track(characters.Execute(), StartupStage.Agents, () => characters.Progress.Fraction, progress, token);

        if (game.Source == EGameSource.Online)
        {
            if (complete) ReleaseScanMemory();
            AppLog.Information(complete
                ? $"Loaded the agents in {clock.Elapsed.TotalSeconds:F1}s; other tabs stream when opened ({MemoryInUse()})."
                : $"Agents still loading after {Budget.TotalSeconds:F0}s; they keep streaming behind the workspace.");
            return;
        }

        var others = handlers.Handlers.Values.Distinct().Where(handler => handler != characters).ToArray();
        if (complete)
            complete = await Track(Task.WhenAll(others.Select(handler => handler.Execute())), StartupStage.Collection, () =>
            {
                // Weighted by item count: weapon skins dominate the time, maps barely count.
                var total = others.Sum(handler => handler.Progress.Total);
                return total == 0 ? 0 : (double)others.Sum(handler => handler.Progress.Done) / total;
            }, progress, token);

        if (complete)
        {
            var props = new WorkCounter();
            complete = await Track(PropCatalog.LoadAsync(game, props), StartupStage.Props, () => props.Fraction, progress, token);
        }

        if (complete)
        {
            var agents = AnimationEntry.AgentNames(characters.Scanner.Agents.Select(a => (a.MainPath, a.Name)));
            var animations = new WorkCounter();
            complete = await Track(AnimationEntry.LoadAsync(game, agents, animations), StartupStage.Animations,
                () => animations.Fraction, progress, token);
        }

        var written = 0;
        if (complete)
        {
            var cards = Application.Current.Dispatcher.Invoke(() => handlers.Handlers.Values.Distinct()
                .SelectMany(handler => handler.TargetCollection).ToArray());
            var thumbnails = new WorkCounter { Total = cards.Length };
            var warm = Parallel.ForEachAsync(cards,
                new ParallelOptions { MaxDegreeOfParallelism = IndexCache.Workers, CancellationToken = token },
                async (card, cancel) =>
                {
                    try { if (await card.WarmThumbnail(cancel)) Interlocked.Increment(ref written); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { AppLog.Warning($"Thumbnail of {card.ID}: {ex.Message}"); }
                    finally { thumbnails.Add(); }
                });
            complete = await Track(warm, StartupStage.Thumbnails, () => thumbnails.Fraction, progress, token);
        }

        ReleaseScanMemory();

        var memory = MemoryInUse();
        AppLog.Information(complete
            ? $"Preloaded every category in {clock.Elapsed.TotalSeconds:F1}s ({written} new thumbnails, {memory})."
            : $"Preload reached its {Budget.TotalSeconds:F0}s budget after {clock.Elapsed.TotalSeconds:F1}s; the rest loads on demand ({memory}).");
    }

    // The scans read thousands of packages once. Return that memory to the system now,
    // while the splash is still up, instead of carrying it for the whole session.
    private static void ReleaseScanMemory()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
    }

    /// <summary>
    /// Returns the garbage of a scan run after startup, such as a tab opened for the first time
    /// on a streamed game, so each category browsed does not add hundreds of MB that stay reserved.
    /// A background collection, once the tab has finished arriving: the compacting one used at
    /// startup stops every thread, and here froze the app for ~250 ms on each first visit.
    /// </summary>
    public static void SettleAfterScan()
    {
        if (_preloading || Interlocked.Exchange(ref _settling, 1) == 1) return; // a pending collection covers this scan too
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(SettleDelay);
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
                AppLog.Information($"Released scan memory in the background ({MemoryInUse()}).");
            }
            finally { Volatile.Write(ref _settling, 0); }
        });
    }

    private static string MemoryInUse() =>
        $"{Process.GetCurrentProcess().WorkingSet64 >> 20} MB in use, {GC.GetGCMemoryInfo().HeapSizeBytes >> 20} MB managed";

    private static void Trim()
    {
        var collections = GC.CollectionCount(GC.MaxGeneration);
        if (collections == _trimRequest) return; // the last request has not run yet
        var settled = Math.Max(GC.GetGCMemoryInfo(GCKind.Background).HeapSizeBytes,
            GC.GetGCMemoryInfo(GCKind.FullBlocking).HeapSizeBytes);
        if (GC.GetTotalMemory(false) - settled < TrimStep) return;
        _trimRequest = collections;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
    }

    // Reports the stage while its work runs. Returns false when the work failed or the budget ran out.
    private static async Task<bool> Track(Task work, StartupStage stage, Func<double> fraction,
        IProgress<StartupProgress>? progress, CancellationToken deadline)
    {
        try
        {
            while (!work.IsCompleted && !deadline.IsCancellationRequested)
            {
                progress?.Report(new StartupProgress(stage, fraction()));
                Trim();
                await Task.WhenAny(work, Task.Delay(120, deadline));
            }
            if (!work.IsCompleted) return false;
            await work;
            progress?.Report(new StartupProgress(stage, 1));
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Preload stopped at {stage}: {ex.Message}");
            return false;
        }
    }
}
