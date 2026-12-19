namespace CydStats.Tests;

public class DesktopInstanceTests
{
    [Fact]
    public async Task EarlyLaunchIsDeliveredAfterTrayStartup()
    {
        var name = Guid.NewGuid().ToString();
        using var owner = new DesktopInstance(true, name);
        Assert.True(owner.IsPrimary);
        using (var second = new DesktopInstance(false, name)) Assert.False(second.IsPrimary);
        using var restored = new SemaphoreSlim(0);
        owner.Listen(() => restored.Release());
        Assert.True(await restored.WaitAsync(3000));

        using (var third = new DesktopInstance(false, name)) Assert.False(third.IsPrimary);
        Assert.True(await restored.WaitAsync(3000));
    }

    [Fact]
    public async Task DuplicateTrayLaunchIsQuietAndExitAllowsRestart()
    {
        var name = Guid.NewGuid().ToString();
        using (var owner = new DesktopInstance(false, name))
        {
            var restored = new TaskCompletionSource();
            owner.Listen(() => restored.TrySetResult());
            using var duplicate = new DesktopInstance(true, name);
            Assert.False(duplicate.IsPrimary);
            await Task.Delay(200);
            Assert.False(restored.Task.IsCompleted);
        }
        Assert.True(SpinWait.SpinUntil(() =>
        {
            using var next = new DesktopInstance(true, name);
            return next.IsPrimary;
        }, 3000));
    }

    [Fact]
    public void ConcurrentLaunchesElectOneDashboard()
    {
        var name = Guid.NewGuid().ToString();
        var instances = Enumerable.Range(0, 12).AsParallel().Select(_ => new DesktopInstance(false, name)).ToList();
        try { Assert.Single(instances, instance => instance.IsPrimary); }
        finally { foreach (var instance in instances) instance.Dispose(); }
    }
}
