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
    // QPC milliseconds: the clock other processes (frame capture tools) read too
    private static double Now => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
    private static readonly StringBuilder Pending = new();
    private static string? _path;
    private static TimeSpan _lastFrame;
    private static double _lastBeat;
    // Dispatcher operations longer than this are named in the trace; VP_FRAME_TRACE_OP overrides it.
    private static double OpThreshold = 30;
    // Phases of the current dispatcher operation, for render passes: when Rendering and the last layout pass ran.
    private static double _renderingAt, _layoutAt, _earlyLayoutAt;
    private static readonly System.Windows.UIElement LayoutProbe = new();

    public static bool On => _path != null;

    public static void Start()
    {
        _path = Environment.GetEnvironmentVariable("VP_FRAME_TRACE");
        if (string.IsNullOrWhiteSpace(_path)) return;
        File.WriteAllText(_path, "kind,at_ms,interval_ms\n");
        CompositionTarget.Rendering += OnRendering;
        if (double.TryParse(Environment.GetEnvironmentVariable("VP_FRAME_TRACE_OP"), out var threshold)) OpThreshold = threshold;
        Mark($"render tier={RenderCapability.Tier >> 16} mode={System.Windows.Media.RenderOptions.ProcessRenderMode}");

        // Clicks and key presses, so a transition can be read from the input that caused it.
        System.Windows.Input.InputManager.Current.PreProcessInput += (_, e) =>
        {
            var routed = e.StagingItem.Input.RoutedEvent;
            if (routed == System.Windows.Input.Mouse.PreviewMouseDownEvent || routed == System.Windows.Input.Mouse.PreviewMouseUpEvent
                || routed == System.Windows.Input.Keyboard.PreviewKeyDownEvent)
                Pending.Append($"input,{Now:F1},{routed.Name}\n");
        };

        // A 4 ms heartbeat at input priority: a late beat is time the UI thread could not respond.
        var beat = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(4) };
        beat.Tick += (_, _) =>
        {
            var now = Now;
            if (_lastBeat > 0 && now - _lastBeat > 34) Pending.Append($"stall,{now:F1},{now - _lastBeat:F1},gc2={GC.CollectionCount(2)} gc1={GC.CollectionCount(1)} gc0={GC.CollectionCount(0)} {DescribeGc()}\n");
            _lastBeat = now;
        };
        beat.Start();

        // Names every dispatcher operation that holds the UI thread long enough to drop a frame.
        var started = new System.Collections.Generic.Dictionary<DispatcherOperation, double>();
        var hooks = Dispatcher.CurrentDispatcher.Hooks;
        hooks.OperationStarted += (_, e) => { started[e.Operation] = Now; _renderingAt = _layoutAt = _earlyLayoutAt = 0; };
        // any element hears every layout pass of its dispatcher
        LayoutProbe.LayoutUpdated += (_, _) => { if (_renderingAt == 0) _earlyLayoutAt = Now; else _layoutAt = Now; };
        hooks.OperationCompleted += (_, e) =>
        {
            if (!started.Remove(e.Operation, out var at)) return;
            var took = Now - at;
            if (took <= OpThreshold) return;
            // a render pass: animation tick, then Rendering handlers and layout, then drawing the tree
            var phases = _renderingAt > 0
                ? $" before={_renderingAt - at:F1} layoutEnd={(_earlyLayoutAt > 0 ? _earlyLayoutAt - at : -1):F1} layout={(_layoutAt > _renderingAt ? _layoutAt - _renderingAt : 0):F1} draw={at + took - Math.Max(_renderingAt, _layoutAt):F1}"
                : "";
            Pending.Append($"op,{at:F1},{took:F1},{e.Operation.Priority} {DescribeOperation(e.Operation)}{phases}\n");
        };

        var flush = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        flush.Tick += (_, _) => Flush();
        flush.Start();
    }

    /// <summary>Marks an interaction in the trace, so frames can be read relative to it.</summary>
    public static void Mark(string name)
    {
        if (_path != null) Pending.Append($"mark,{Now:F1},{name}\n");
    }

    /// <summary>Times a block of UI work: <c>using (FrameTrace.Time("switch")) { ... }</c>.</summary>
    public static Span Time(string name) => new(name, _path != null ? Now : -1);

    public readonly struct Span(string name, double start) : IDisposable
    {
        public void Dispose()
        {
            if (start < 0) return;
            var now = Now;
            Pending.Append($"span,{start:F1},{now - start:F1},{name}\n");
        }
    }

    private static string DescribeGc()
    {
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        var pauses = string.Join('+', info.PauseDurations.ToArray().Select(p => p.TotalMilliseconds.ToString("F0")));
        return $"last=gen{info.Generation} concurrent={info.Concurrent} compacted={info.Compacted} pause={pauses} total={GC.GetTotalPauseDuration().TotalMilliseconds:F0} heap={info.HeapSizeBytes >> 20}MB load={info.MemoryLoadBytes >> 20}/{info.TotalAvailableMemoryBytes >> 20}MB";
    }

    private static string DescribeOperation(DispatcherOperation operation)
    {
        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        if (typeof(DispatcherOperation).GetField("_method", Private)?.GetValue(operation) is not Delegate method) return "?";
        var name = $"{method.Method.DeclaringType?.FullName}.{method.Method.Name}";
        // an await continuation: name the async method it resumes, not the runtime's posting lambda
        if (typeof(DispatcherOperation).GetField("_args", Private)?.GetValue(operation) is Delegate { Target: { } box }
            && box.GetType().GetGenericArguments() is { Length: > 0 } machine)
            name += " -> " + machine[^1].FullName;
        return name.Replace(',', ' ');
    }

    private static void OnRendering(object? sender, EventArgs args)
    {
        // Rendering fires more than once per frame; only a new RenderingTime is a new frame.
        var time = ((RenderingEventArgs)args).RenderingTime;
        if (_renderingAt == 0) _renderingAt = Now;
        if (time == _lastFrame) return;
        if (_lastFrame != TimeSpan.Zero)
        {
            var busy = RenderThread.Busy();
            Pending.Append($"frame,{Now:F1},{(time - _lastFrame).TotalMilliseconds:F2},{busy:F1}\n");
        }
        _lastFrame = time;
    }

    /// <summary>
    /// CPU time of WPF's native render thread (the threads started in wpfgfx), which draws and
    /// presents what the UI thread handed over: a frame can be late there while the UI thread idles.
    /// </summary>
    private static class RenderThread
    {
        private static IntPtr[]? _threads;
        private static ulong _last;
        private static double _cyclesPerMs;

        /// <summary>Milliseconds the render threads ran since the previous call.</summary>
        public static double Busy()
        {
            if (_threads == null && !Find()) return -1;
            ulong total = 0;
            foreach (var thread in _threads!) if (QueryThreadCycleTime(thread, out var cycles)) total += cycles;
            var busy = _last == 0 ? 0 : (total - _last) / _cyclesPerMs;
            _last = total;
            return busy;
        }

        private static bool Find()
        {
            var process = Process.GetCurrentProcess();
            var module = process.Modules.Cast<ProcessModule>().FirstOrDefault(m => m.ModuleName.StartsWith("wpfgfx", StringComparison.OrdinalIgnoreCase));
            if (module == null) return false;
            long start = module.BaseAddress, end = start + module.ModuleMemorySize;
            var found = new System.Collections.Generic.List<IntPtr>();
            foreach (ProcessThread thread in process.Threads)
            {
                var handle = OpenThread(0x0840, false, thread.Id); // query information + limited information
                if (handle == IntPtr.Zero) continue;
                if (NtQueryInformationThread(handle, 9, out var address, IntPtr.Size, IntPtr.Zero) == 0
                    && (long)address >= start && (long)address < end) found.Add(handle);
                else CloseHandle(handle);
            }
            if (found.Count == 0) return false;
            // cycles per millisecond, from a short spin of this thread
            var me = GetCurrentThread();
            QueryThreadCycleTime(me, out var c0);
            var t0 = Now;
            while (Now - t0 < 20) { }
            QueryThreadCycleTime(me, out var c1);
            _cyclesPerMs = (c1 - c0) / (Now - t0);
            _threads = found.ToArray();
            Mark($"render threads={found.Count} cycles/ms={_cyclesPerMs:F0}");
            return true;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr OpenThread(int access, bool inherit, int id);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);
        [System.Runtime.InteropServices.DllImport("ntdll.dll")] private static extern int NtQueryInformationThread(IntPtr thread, int type, out IntPtr info, int length, IntPtr returned);
    }

    private static void Flush()
    {
        if (_path == null || Pending.Length == 0) return;
        try { File.AppendAllText(_path, Pending.ToString()); }
        catch (IOException) { return; }
        Pending.Clear();
    }
}
