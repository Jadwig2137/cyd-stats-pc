using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace CydStats.Tests;

public class WeatherTests
{
    // Stands in for Open-Meteo.
    sealed class Server(string forecast) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Urls.Add(url);
            var body = url.Contains("geocoding")
                ? """{"results":[{"name":"Town","country":"Land","latitude":1.5,"longitude":2.5}]}""" : forecast;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    const long Now = 1798842600;

    static string Answer(string? minutely = null, int code = 3) =>
        "{\"current\":{\"temperature_2m\":4.5,\"apparent_temperature\":1.5,\"weather_code\":" + code
        + ",\"wind_speed_10m\":12,\"is_day\":1}" + (minutely == null ? "" : ",\"minutely_15\":" + minutely) + "}";

    static async Task<(Conditions Weather, List<string> Urls)> Get(string forecast, int refresh = 10)
    {
        var server = new Server(forecast);
        using var http = new HttpClient(server);
        var weather = await Weather.Get(http, new Forecast { Location = "Town, Land", RefreshMinutes = refresh }, default);
        return (weather, server.Urls);
    }

    [Theory]
    [InlineData(1, 8)]
    [InlineData(10, 8)]
    [InlineData(15, 8)]
    [InlineData(16, 9)]
    [InlineData(60, 11)]
    [InlineData(180, 19)]
    [InlineData(1440, 96)]
    public async Task AsksForEnoughStepsToLastUntilTheNextRefresh(int refresh, int steps)
    {
        var (_, urls) = await Get(Answer(), refresh);
        Assert.Equal("https://api.open-meteo.com/v1/forecast?latitude=1.5&longitude=2.5"
            + "&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m,is_day&temperature_unit=celsius"
            + "&minutely_15=precipitation,snowfall&forecast_minutely_15=" + steps.ToString(CultureInfo.InvariantCulture)
            + "&timeformat=unixtime", urls[1]);
    }

    [Fact]
    public async Task KeepsOnlyWetIntervalsAndDatesThemFromTheirStart()
    {
        // A value is the sum of the 15 minutes before its time. Nulls and a trace below 0.1 mm are dry.
        var (weather, _) = await Get(Answer($$"""
            {"time":[{{Now}},{{Now + 900}},{{Now + 1800}},{{Now + 2700}},{{Now + 3600}}],
             "precipitation":[0.09,null,0.1,0.5,0.0],"snowfall":[0.0,null,null,0.07,0.0]}
            """));
        Assert.Equal([new Wet(Now + 900, false), new Wet(Now + 1800, true)], weather.Rain);
        Assert.Equal(["temperature", "apparent_temperature", "wind_kmh", "is_day", "units", "location", "weather_code", "description"],
            weather.Current.Select(x => x.Key));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("{}")]
    [InlineData("""{"time":[1798842600]}""")]
    [InlineData("""{"time":["2027-01-01T12:00"],"precipitation":[1]}""")]
    [InlineData("""{"time":[1798842600,1798843500],"precipitation":[1]}""")]
    [InlineData("""{"time":[1798842600],"precipitation":["much"]}""")]
    public async Task WeatherWorksWithoutAUsableForecast(string? minutely)
    {
        var (weather, _) = await Get(Answer(minutely));
        Assert.Empty(weather.Rain);
        Assert.Equal(4.5, (double)weather.Current["temperature"]!);
        Assert.Equal("Overcast", (string?)weather.Current["description"]);
        Assert.Equal("Town, Land", (string?)weather.Current["location"]);
    }

    static Precipitation? Soon(long now, int code = 3, params Wet[] rain) => Weather.Soon(rain, code, now);

    [Theory]
    [InlineData(3601, null)]
    [InlineData(3660, null)]
    [InlineData(3600, 60)]
    [InlineData(1380, 25)] // 23 minutes.
    [InlineData(1320, 20)]
    [InlineData(1350, 25)]
    [InlineData(300, 5)]
    [InlineData(299, 0)]
    [InlineData(240, 0)]
    [InlineData(0, 0)]
    public void CountsMinutesToTheStartOfRain(int ahead, int? minutes) =>
        Assert.Equal(minutes is { } m ? new Precipitation(m, "rain") : null, Soon(Now, rain: new Wet(Now + ahead, false)));

    [Fact]
    public void NothingIsAnnouncedWhileItAlreadyRains()
    {
        Wet current = new(Now - 900, false), later = new(Now + 1800, false);
        // The interval covers (start, start + 900], and a later one does not matter then.
        Assert.Null(Soon(Now - 1, 3, current, later));
        Assert.Null(Soon(Now, 3, current, later));
        Assert.Equal(new Precipitation(30, "rain"), Soon(Now + 1, 3, current, later));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(48, true)]
    [InlineData(51, false)]
    [InlineData(95, false)]
    public void TheCurrentWeatherCodeAlsoMeansItRains(int code, bool announced) =>
        Assert.Equal(announced, Soon(Now, code, new Wet(Now + 900, false)) != null);

    [Fact]
    public void TheFirstWetIntervalDecidesTheKind()
    {
        Assert.Equal(new Precipitation(15, "snow"), Soon(Now, 3, new Wet(Now + 900, true), new Wet(Now + 1800, false)));
        Assert.Equal(new Precipitation(15, "rain"), Soon(Now, 3, new Wet(Now + 900, false), new Wet(Now + 1800, true)));
    }

    [Fact]
    public void OldForecastsAnnounceNothing()
    {
        Assert.Null(Soon(Now + 86400, 3, new Wet(Now + 900, false), new Wet(Now + 1800, true)));
        Assert.Null(Soon(Now));
    }

    static JsonObject Sent(Conditions weather, long now) => JsonNode.Parse(Sender.Payload(Sample.Empty, new(), weather, 1, null,
        now: DateTimeOffset.FromUnixTimeSeconds(now)))!["weather"]!.AsObject();

    [Fact]
    public void TheMessageCarriesTheAnnouncementButNotTheForecast()
    {
        var weather = new Conditions(new JsonObject { ["temperature"] = 4.5, ["weather_code"] = 3 }, [new(Now + 1500, false)]);
        Assert.Equal("""{"temperature":4.5,"weather_code":3,"precipitation":{"minutes":25,"kind":"rain"}}""",
            Sent(weather, Now).ToJsonString());
        // The shared object stays as it was, and the next send computes the minutes again.
        Assert.False(weather.Current.ContainsKey("precipitation"));
        Assert.Equal(10, (int)Sent(weather, Now + 900)["precipitation"]!["minutes"]!);
        Assert.Equal("""{"temperature":4.5,"weather_code":3}""", Sent(weather, Now + 86400).ToJsonString());
        Assert.Empty(Sent(new(), Now));
    }
}
