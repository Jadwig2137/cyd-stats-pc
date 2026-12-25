namespace CydStats.Tests;

public class ArtworkRetryTests
{
    [Fact]
    public void BacksOffPerCoverAndResetsForNewTrack()
    {
        var retry = new ArtworkRetry();
        Assert.True(retry.Ready("a", 0));
        retry.Failed("a", 0);
        Assert.False(retry.Ready("a", 4999));
        Assert.True(retry.Ready("a", 5000));
        retry.Failed("a", 5000);
        Assert.False(retry.Ready("a", 14999));
        Assert.True(retry.Ready("a", 15000));
        Assert.True(retry.Ready("b", 5001));
        long now = 15000;
        for (int i = 0; i < 10; i++) retry.Failed("a", now);
        Assert.False(retry.Ready("a", now + 59999));
        Assert.True(retry.Ready("a", now + 60000));
        retry.Succeeded();
        Assert.True(retry.Ready("a", now));
    }

    [Fact]
    public void NewCoverStartsAgainAtFiveSeconds()
    {
        var retry = new ArtworkRetry();
        retry.Failed("a", 0);
        retry.Failed("a", 5000);
        retry.Failed("b", 6000);
        Assert.False(retry.Ready("b", 10999));
        Assert.True(retry.Ready("b", 11000));
    }
}
