using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Windows.Threading;

namespace ValorantPorting.AppUtils;

/// <summary>
/// Development probe. When VP_FRAME_TRACE names a file, every composition frame interval and every
/// dispatcher stall is appended to it so transitions can be measured on the real build. Off otherwise.
/// </summary>
internal static class FrameTrace
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly StringBuilder Pending = new();
    private static string? _path;
    private static TimeSpan _lastFrame;
    private static double _lastBeat;

    public static void Start()
    {
        _path = Environment.GetEnvironmentVariable("VP_FRAME_TRACE");
        if (string.IsNullOrWhiteSpace(_path)) return;
        File.WriteAllText(_path, "kind,at_ms,interval_ms\n");
        CompositionTarget.Rendering += OnRendering;

        // A 4 ms heartbeat at input priority: a late beat is time the UI thread could not respond.
        var beat = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(4) };
        beat.Tick += (_, _) =>
        {
            var now = Clock.Elapsed.TotalMilliseconds;
            if (_lastBeat > 0 && now - _lastBeat > 34) Pending.Append($"stall,{now:F1},{now - _lastBeat:F1},gc2={GC.CollectionCount(2)} gc1={GC.CollectionCount(1)} gc0={GC.CollectionCount(0)} {DescribeGc()}\n");
            _lastBeat = now;
        };
        beat.Start();

        // Names every dispatcher operation that holds the UI thread long enough to drop a frame.
        var started = new System.Collections.Generic.Dictionary<DispatcherOperation, double>();
        var hooks = Dispatcher.CurrentDispatcher.Hooks;
        hooks.OperationStarted += (_, e) => started[e.Operation] = Clock.Elapsed.TotalMilliseconds;
        hooks.OperationCompleted += (_, e) =>
        {
            if (!started.Remove(e.Operation, out var at)) return;
            var took = Clock.Elapsed.TotalMilliseconds - at;
            if (took > 30) Pending.Append($"op,{at:F1},{took:F1},{e.Operation.Priority} {DescribeOperation(e.Operation)}\n");
        };

        var flush = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        flush.Tick += (_, _) => Flush();
        flush.Start();
    }

    /// <summary>Marks an interaction in the trace, so frames can be read relative to it.</summary>
    public static void Mark(string name)
    {
        if (_path != null) Pending.Append($"mark,{Clock.Elapsed.TotalMilliseconds:F1},{name}\n");
    }

    private static string DescribeGc()
    {
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        var pauses = string.Join('+', info.PauseDurations.ToArray().Select(p => p.TotalMilliseconds.ToString("F0")));
        return $"last=gen{info.Generation} concurrent={info.Concurrent} compacted={info.Compacted} pause={pauses} total={GC.GetTotalPauseDuration().TotalMilliseconds:F0} heap={info.HeapSizeBytes >> 20}MB load={info.MemoryLoadBytes >> 20}/{info.TotalAvailableMemoryBytes >> 20}MB";
    }

    private static string DescribeOperation(DispatcherOperation operation)
    {
        var field = typeof(DispatcherOperation).GetField("_method",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        return field?.GetValue(operation) is Delegate method
            ? $"{method.Method.DeclaringType?.FullName}.{method.Method.Name}".Replace(',', ' ')
            : "?";
    }

    private static void OnRendering(object? sender, EventArgs args)
    {
        // Rendering fires more than once per frame; only a new RenderingTime is a new frame.
        var time = ((RenderingEventArgs)args).RenderingTime;
        if (time == _lastFrame) return;
        if (_lastFrame != TimeSpan.Zero)
            Pending.Append($"frame,{Clock.Elapsed.TotalMilliseconds:F1},{(time - _lastFrame).TotalMilliseconds:F2}\n");
        _lastFrame = time;
    }

    private static void Flush()
    {
        if (_path == null || Pending.Length == 0) return;
        try { File.AppendAllText(_path, Pending.ToString()); }
        catch (IOException) { return; }
        Pending.Clear();
    }
}
