using ValorantPorting.Infrastructure.Catalogs;

namespace ValorantPorting.Tests.Catalogs;

public sealed class RunOnceTests
{
    [Fact]
    public async Task Callers_during_and_after_a_load_share_it()
    {
        var once = new RunOnce();
        var release = new TaskCompletionSource();
        var starts = 0;
        Task Start() { Interlocked.Increment(ref starts); return release.Task; }

        var first = once.Run(Start);
        var second = once.Run(Start);
        release.SetResult();
        await Task.WhenAll(first, second);

        Assert.Same(first, second);
        Assert.Same(first, once.Run(Start));
        Assert.Equal(1, starts);
    }

    [Fact]
    public async Task A_failed_load_runs_again_on_the_next_call()
    {
        var once = new RunOnce();
        var starts = 0;

        await Assert.ThrowsAsync<IOException>(() => once.Run(() => { starts++; return Task.FromException(new IOException("busy")); }));
        await once.Run(() => { starts++; return Task.CompletedTask; });
        await once.Run(() => { starts++; return Task.CompletedTask; });

        Assert.Equal(2, starts);
    }

    [Fact]
    public async Task A_cancelled_load_runs_again_on_the_next_call()
    {
        var once = new RunOnce();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => once.Run(() => Task.FromCanceled(new CancellationToken(true))));
        var retried = false;
        await once.Run(() => { retried = true; return Task.CompletedTask; });

        Assert.True(retried);
    }

    [Fact]
    public async Task Concurrent_callers_after_a_failure_start_a_single_new_load()
    {
        var once = new RunOnce();
        await Assert.ThrowsAsync<IOException>(() => once.Run(() => Task.FromException(new IOException())));
        var starts = 0;
        var release = new TaskCompletionSource();

        // StartNew rather than Run: each caller must report the task it was handed, not wait for it.
        var callers = Enumerable.Range(0, 32).Select(_ => Task.Factory.StartNew(() =>
            once.Run(() => { Interlocked.Increment(ref starts); return release.Task; }))).ToArray();
        var loads = await Task.WhenAll(callers);
        release.SetResult();
        await Task.WhenAll(loads);

        Assert.Equal(1, starts);
        Assert.All(loads, load => Assert.Same(loads[0], load));
    }
}
