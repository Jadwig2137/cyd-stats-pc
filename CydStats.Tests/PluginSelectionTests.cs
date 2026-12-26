using System.Text.Json;
using System.Text.Json.Nodes;

namespace CydStats.Tests;

public class PluginSelectionTests
{
    internal static PluginPage Page(string id, string title = "Demo") =>
        new(id, title, JsonSerializer.SerializeToElement(new[] { new { type = "text", text = "Hello" } }));
    internal static PluginAlert Alert(string plugin, string level = "slow", string key = "k", long since = 1, string detail = "") =>
        new(plugin, key, level, "Title", detail, false, since);

    readonly List<AgentState> sessions = [];
    int nudges;

    PluginFeed Feed(int seconds = 15) => new(seconds, () => nudges++, () => sessions);
    static void Show(PluginFeed feed, PluginPage[] pages, params PluginAlert[] alerts) => feed.Show(new(pages, alerts), ["a", "b", "c", "agent-status"]);
    static JsonNode Read(PluginFeed feed, long now) => JsonNode.Parse(feed.Current(now))!;
    static string? Id(PluginFeed feed, long now) => (string?)Read(feed, now)["page"]?["id"];

    [Fact]
    public void NoPagesSendTheExplicitEmptySnapshot() =>
        Assert.Equal("""{"version":2,"page":null,"alert":null}""", System.Text.Encoding.UTF8.GetString(Feed().Current(0)));

    [Fact]
    public void OnePageStaysAndTheSecondDoesNotFollowAtOnce()
    {
        var feed = Feed();
        Show(feed, [Page("a")]);
        var first = feed.Current(0);
        Assert.Same(first, feed.Current(100_000));
        Show(feed, [Page("a"), Page("b")]);
        Assert.Equal("a", Id(feed, 101_000));
        Assert.Equal("a", Id(feed, 114_999));
        Assert.Equal("b", Id(feed, 115_000));
    }

    [Fact]
    public void SeveralPagesRotateInOrderAndSurviveWithdrawals()
    {
        var feed = Feed(5);
        Show(feed, [Page("a"), Page("b"), Page("c")]);
        Assert.Equal(["a", "a", "b", "c", "a", "b"], new long[] { 0, 4999, 5000, 10000, 15000, 20000 }.Select(t => Id(feed, t)));
        var page = Read(feed, 20001)["page"]!;
        Assert.Equal((2, 3), ((int)page["position"]!, (int)page["count"]!));
        Show(feed, [Page("a"), Page("c")]);
        Assert.Equal("c", Id(feed, 21000));
        Assert.Equal("c", Id(feed, 25999));
        Assert.Equal("a", Id(feed, 26000));
        Show(feed, []);
        Assert.Null(Id(feed, 27000));
    }

    [Fact]
    public void WinnerPinsItsPageAndReleaseStartsAFreshInterval()
    {
        var feed = Feed();
        PluginPage[] pages = [Page("a"), Page("b"), Page("c")];
        Show(feed, pages);
        Assert.Equal("a", Id(feed, 0));
        Show(feed, pages, Alert("c"));
        Assert.Equal(1, nudges);
        var pinned = Read(feed, 14_000)["page"]!;
        Assert.Equal(("c", 3), ((string)pinned["id"]!, (int)pinned["position"]!));
        Assert.Equal("c", Id(feed, 90_000));
        Show(feed, pages);
        Assert.Equal(2, nudges);
        Assert.Null(Read(feed, 90_001)["alert"]);
        Assert.Equal("a", Id(feed, 104_999));
        Assert.Equal("b", Id(feed, 105_000));
        // An alert without a page leaves the rotation alone.
        Show(feed, pages[..2], Alert("c"));
        Assert.Equal("a", Id(feed, 120_000));
        Assert.NotNull(Read(feed, 120_001)["alert"]);
    }

    [Fact]
    public void LevelThenNewestThenOrderDecides()
    {
        var feed = Feed();
        string Winner(params PluginAlert[] alerts)
        {
            Show(feed, [], alerts);
            return (string)Read(feed, 0)["alert"]!["detail"]!;
        }
        Assert.Equal("b", Winner(Alert("a", "finished", since: 9, detail: "a"), Alert("b", "slow", detail: "b")));
        Assert.Equal("c", Winner(Alert("b", "slow", since: 9, detail: "b"), Alert("c", "needs_you", detail: "c")));
        Assert.Equal("b", Winner(Alert("a", since: 1, detail: "a"), Alert("b", since: 2, detail: "b")));
        Assert.Equal("a", Winner(Alert("a", detail: "a"), Alert("b", detail: "b")));
    }

    [Fact]
    public void IdAndSlotLastForTheOccurrence()
    {
        var feed = Feed();
        (string Id, int Slot) Address(params PluginAlert[] alerts)
        {
            Show(feed, [], alerts);
            var alert = Read(feed, 0)["alert"]!;
            return ((string)alert["id"]!, (int)alert["slot"]!);
        }
        var first = Address(Alert("a"));
        Assert.Matches("^[0-9a-f]{32}$", first.Id);
        var other = Address(Alert("a"), Alert("b", "needs_you"));
        Assert.NotEqual(first.Slot, other.Slot);
        Assert.Equal(first, Address(Alert("b", "finished"), Alert("a", detail: "changed")));
        var again = Address(Alert("a", since: 2));
        Assert.Equal(first.Slot, again.Slot);
        Assert.NotEqual(first.Id, again.Id);
        // Removing the plugin frees its slot.
        feed.Show(new([], []), ["b"]);
        Assert.Equal(first.Slot, Address(Alert("c")).Slot);
    }

    [Fact]
    public void AgentAlertsUseTheSlotOfTheirSession()
    {
        var feed = Feed();
        sessions.AddRange([new("one", "needs_you", 100, 16), new("two", "needs_you", 200, 79)]);
        JsonNode? Shown(string key, long since)
        {
            Show(feed, [], Alert("agent-status", "needs_you", key, since));
            return Read(feed, 0)["alert"]?.DeepClone();
        }
        var first = Shown("100", 1)!;
        Assert.Equal(16, (int)first["slot"]!);
        Assert.Equal(79, (int)Shown("200", 2)!["slot"]!);
        // The other session only took its place for a while.
        Assert.Equal((string)first["id"]!, (string)Shown("100", 3)!["id"]!);
        sessions.RemoveAt(0);
        Assert.Null(Read(feed, 0)["alert"]);
        Assert.Null(Shown("100", 4));
    }

    [Fact]
    public void LargestMessageFitsTheWire()
    {
        var feed = Feed();
        var page = new PluginPage("a", "T", JsonSerializer.SerializeToElement(new string('x', 3072 - 80)));
        Assert.InRange(page.Wire(16, 16).GetRawText().Length, 3000, 3072);
        var alert = Alert("a", detail: new string('x', 768 - 150));
        Assert.InRange(alert.Wire(new('0', 32), 79).GetRawText().Length, 700, 768);
        Show(feed, [page], alert);
        Assert.InRange(feed.Current(0).Length, 3700, 4096);
    }

    [Fact]
    public void StatusNeedsCompleteLimits()
    {
        static DisplayFeatures Read(string json) => DisplayFeatures.Read(System.Text.Encoding.UTF8.GetBytes(json));
        var full = Read("""
            {"capabilities":["plugin_pages",1],"display":{"alert_thresholds":
             {"cpu_percent":91,"gpu_percent":92,"memory_percent":93,"gpu_temperature_c":80}}}
            """);
        Assert.Equal(new DisplayFeatures(false, true, new(91, 92, 93, 80)), full);
        Assert.Null(Read("""{"display":{"alert_thresholds":{"cpu_percent":91}}}""").Limits);
        foreach (string bad in new[] { "", "[]", "{", "null", "{\"capabilities\":5,\"display\":[]}" })
            Assert.Equal(new DisplayFeatures(), Read(bad));
    }

    [Fact]
    public void ScriptsReadWhatTheSenderKnows()
    {
        var track = new Track(new Song("T", "A", "B", State: "unknown"));
        var sample = new Sample(new(1, 2, 3, 4, 5, 6, 7, 8, 9), new(10, 11));
        PluginLimits? limits = null;
        var sources = new SenderSources(() => sample, () => track, () => limits);
        Assert.Equal(new PluginReadings(1, 10, 3, 11, null), sources.Readings());
        limits = new(1, 2, 3, 4);
        Assert.Equal(limits, sources.Readings().Limits);
        Assert.Equal(new PluginTrack("T", "A", "B", "stopped"), sources.Track());
        track = new(new());
        Assert.Null(sources.Track());
    }

    [Fact]
    public void NewRotationTimeAppliesToTheCurrentPage()
    {
        var feed = Feed(300);
        Show(feed, [Page("a"), Page("b")]);
        Assert.Equal("a", Id(feed, 0));
        Assert.Equal("a", Id(feed, 6000));
        feed.RotationSeconds = 5;
        Assert.Equal("b", Id(feed, 6001));
        Assert.Equal("b", Id(feed, 11000));
        Assert.Equal("a", Id(feed, 11001));
    }
}
