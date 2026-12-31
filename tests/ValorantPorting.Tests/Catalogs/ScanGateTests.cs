using ValorantPorting.Infrastructure.Catalogs;

namespace ValorantPorting.Tests.Catalogs;

public sealed class ScanGateTests
{
    [Fact]
    public void Starts_open()
    {
        var gate = new ScanGate();

        Assert.False(gate.IsPaused);
        Assert.True(gate.WaitAsync().IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Paused_workers_wait_until_unpaused()
    {
        var gate = new ScanGate();
        gate.Pause();
        var waiting = gate.WaitAsync();

        Assert.True(gate.IsPaused);
        await Task.Delay(50);
        Assert.False(waiting.IsCompleted);

        gate.Unpause();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(gate.IsPaused);
    }

    [Fact]
    public void Pausing_twice_needs_a_single_unpause()
    {
        var gate = new ScanGate();
        gate.Pause();
        var first = gate.WaitAsync();
        gate.Pause();

        Assert.Same(first, gate.WaitAsync());
        gate.Unpause();
        Assert.True(gate.WaitAsync().IsCompletedSuccessfully);
    }

    [Fact]
    public void A_new_pause_does_not_hold_workers_released_earlier()
    {
        var gate = new ScanGate();
        gate.Pause();
        var released = gate.WaitAsync();
        gate.Unpause();
        gate.Pause();

        Assert.True(released.IsCompletedSuccessfully);
        Assert.False(gate.WaitAsync().IsCompleted);
    }

    [Fact]
    public async Task Unpause_does_not_run_waiting_workers_on_its_own_thread()
    {
        var gate = new ScanGate();
        gate.Pause();
        var worker = Task.Run(async () =>
        {
            await gate.WaitAsync();
            return Environment.CurrentManagedThreadId;
        });
        await Task.Delay(50);

        // A dedicated thread is never lent to the thread pool, and it stays alive until the worker has resumed so its
        // id cannot be reused: the worker can only run on it if Unpause ran the continuation inline. Not joined: with
        // an inline continuation the rest of this test can run on that thread too, so the event is not disposed either.
        var resumed = new ManualResetEventSlim();
        var unpauser = new Thread(() =>
        {
            gate.Unpause();
            resumed.Wait(TimeSpan.FromSeconds(5));
        }) { IsBackground = true };
        unpauser.Start();
        var workerThread = await worker.WaitAsync(TimeSpan.FromSeconds(5));
        resumed.Set();

        Assert.NotEqual(unpauser.ManagedThreadId, workerThread);
    }

    [Fact]
    public async Task Every_worker_is_released_after_concurrent_pauses()
    {
        var gate = new ScanGate();
        var workers = Enumerable.Range(0, 64).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 200; i++) await gate.WaitAsync();
        })).ToArray();
        var toggler = Task.Run(() =>
        {
            for (var i = 0; i < 2000; i++)
            {
                gate.Pause();
                gate.Unpause();
            }
        });

        await toggler;
        gate.Unpause();
        await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(10));
    }
}
