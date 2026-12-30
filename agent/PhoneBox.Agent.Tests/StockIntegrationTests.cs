using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

public sealed class StockIntegrationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("phonebox-markets-").FullName;

    [Fact]
    public void NormalizesTheWatchlist()
    {
        var path = Path.Combine(_root, "config.json");
        File.WriteAllText(path, """
            {"stocks":[" SH000001 ","sh000001","HK00700","usAAPL","hk5","usMicrosoft","sh123456?"]}
            """);
        var cfg = new ConfigStore(path).Get();

        Assert.Equal(["sh000001", "hk00700", "usaapl"], cfg.Stocks);
    }

    [Fact]
    public async Task ChartRequestsOutsideTheWatchlistDoNotReachTheFeed()
    {
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        var stocks = new StockService(store, NullLogger<StockService>.Instance);
        var rejected = await stocks.MinutesAsync("sh000001");
        Assert.Null(rejected.Points);
        Assert.Equal("code not in watchlist", rejected.Error);
    }

    [Fact]
    public void PartialRefreshRetainsPreviousQuoteAndRejectsInvalidPrices()
    {
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["sh000001","hk00700"]}"""));
        using var feed = new QuoteFeed();
        using var http = new HttpClient(feed);
        var stocks = new StockService(store, NullLogger<StockService>.Instance, http);

        feed.Body = Quote("sh000001", "3375.21") + Quote("hk00700", "410.8");
        var first = stocks.Snapshot();
        Assert.Equal(2, first.Quotes.Count);
        Assert.Null(first.Error);

        Assert.Null(store.Save("""{"stocks":["sh000001","hk00700","usaapl"]}"""));
        feed.Body = Quote("sh000001", "3377.25") + Quote("usAAPL", "0");
        var partial = stocks.Snapshot();
        Assert.Equal("incomplete quotes", partial.Error);
        Assert.Equal(first.Updated, partial.Updated);
        Assert.Collection(partial.Quotes,
            quote => Assert.Equal(3377.25, quote.Price),
            quote => Assert.Equal(first.Quotes[1], quote));
    }

    [Fact]
    public void QuotesCarryEnglishNamesForUsAndHongKongSymbols()
    {
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["usaapl","hk00700","sh000001"]}"""));
        using var feed = new QuoteFeed
        {
            Body = Quote("usAAPL", "355.58", "苹果", "Apple Inc.")
                + Quote("hk00700", "352.4", "腾讯控股", "TENCENT")
                + Quote("sh000001", "3375.21", "上证指数")
        };
        using var http = new HttpClient(feed);
        var stocks = new StockService(store, NullLogger<StockService>.Instance, http);

        var snapshot = stocks.Snapshot();

        Assert.Collection(snapshot.Quotes,
            quote =>
            {
                Assert.Equal("苹果", quote.Name);
                Assert.Equal("Apple Inc.", quote.EnglishName);
            },
            quote =>
            {
                Assert.Equal("腾讯控股", quote.Name);
                Assert.Equal("TENCENT", quote.EnglishName);
            },
            quote =>
            {
                Assert.Equal("上证指数", quote.Name);
                Assert.Null(quote.EnglishName);
            });
    }

    private static string Quote(string code, string price, string? name = null, string? englishName = null)
    {
        var fields = new string[47];
        fields[1] = name ?? code;
        fields[3] = price;
        fields[45] = "123456.78"; // market value, never a fallback share price
        if (englishName is not null) fields[46] = englishName;
        return $"v_{code}=\"{string.Join('~', fields)}\";\n";
    }

    [Fact]
    public async Task MinuteDataDropsInvalidPricesAndRejectsAnEmptySeries()
    {
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["sh000001","hk00700"]}"""));
        using var feed = new QuoteFeed
        {
            Body = """
                {"data":{
                  "sh000001":{"data":{"date":"20261125","data":["0930 0 0 0","0931 -1 0 0","0932 3375.21 0 0"]}},
                  "hk00700":{"data":{"date":"20261125","data":["0930 0 0 0"]}}
                }}
                """
        };
        using var http = new HttpClient(feed);
        var stocks = new StockService(store, NullLogger<StockService>.Instance, http);

        var minutes = await stocks.MinutesAsync("sh000001");
        Assert.Null(minutes.Error);
        Assert.Equal(new object[] { "0932", 3375.21 }, Assert.Single(minutes.Points!));
        var unavailable = await stocks.MinutesAsync("hk00700");
        Assert.Null(unavailable.Points);
        Assert.NotNull(unavailable.Error);
    }

    [Fact]
    public async Task UsChartUsesTheFullSessionFeedWithTheProviderTickerCasing()
    {
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["usnvda"]}"""));
        using var feed = new QuoteFeed
        {
            Reply = uri => uri.PathAndQuery.EndsWith("/UsMinute/query?code=usNVDA", StringComparison.Ordinal)
                ? """{"data":{"usNVDA":{"data":{"date":"20261209","data":["0930 130.92 19150526","0931 131.10 20000000"]},"qt":{"usNVDA":["200","NVIDIA","NVDA","131.10","130.14"]}}}}"""
                : """{"data":{"usNVDA":{"data":{"date":"","data":["0931 131.10 20000000"]}}}}"""
        };
        using var http = new HttpClient(feed);
        var stocks = new StockService(store, NullLogger<StockService>.Instance, http);

        var minutes = await stocks.MinutesAsync("usnvda");

        Assert.Null(minutes.Error);
        Assert.Collection(minutes.Points!,
            point => Assert.Equal(new object[] { "0930", 130.92 }, point),
            point => Assert.Equal(new object[] { "0931", 131.10 }, point));
        Assert.Equal("20261209", minutes.Date);
        Assert.Equal(130.14, minutes.PrevClose);
    }

    private sealed class QuoteFeed : HttpMessageHandler
    {
        public string Body { get; set; } = "";
        public Func<Uri, string>? Reply { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.GetEncoding("GB18030").GetBytes(Reply?.Invoke(request.RequestUri!) ?? Body)) });
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void StockSourceTencentKeepsTheTencentFeedForUsCodes()
    {
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["usnvda"],"stockSource":"tencent"}"""));
        using var feed = new QuoteFeed { Body = Quote("usNVDA", "130.10", "NVDA") };
        using var http = new HttpClient(feed);
        var stocks = new StockService(store, NullLogger<StockService>.Instance, http);
        var snap = stocks.Snapshot();
        Assert.Equal("NVDA", snap.Quotes.Single().Name);
        // the feed's own name field is the native name — no second request to get it
        Assert.Equal("NVDA", snap.Quotes.Single().NativeName);
    }

    [Fact]
    public void StockSourceDefaultKeepsTheTencentFeedForUsCodes()
    {
        // the default keeps today's behaviour: no request to a new service on its own
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["usnvda"]}"""));
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var feed = new QuoteFeed
        {
            Reply = uri => { asked.Enqueue(uri.Host); return Quote("usNVDA", "130.10", "NVDA"); }
        };
        using var http = new HttpClient(feed);
        var stocks = new StockService(store, NullLogger<StockService>.Instance, http);
        var snap = stocks.Snapshot();
        Assert.Equal("NVDA", snap.Quotes.Single().Name);
        Assert.DoesNotContain(asked, h => h.Contains("yahoo"));
    }

    [Fact]
    public void StockSourceYahooUsesYahooForCoveredCodesAndTencentForTheRest()
    {
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["usnvda","sh600000"],"stockSource":"yahoo"}"""));
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var feed = new QuoteFeed
        {
            Reply = uri =>
            {
                asked.Enqueue(uri.Host);
                return uri.Host.Contains("query1.finance.yahoo.com")
                    ? YahooJson("NVIDIA Corp", 130.1, 128.9)
                    : Quote("sh600000", "10.00");
            }
        };
        using var http = new HttpClient(feed);
        var stocks = new StockService(store, NullLogger<StockService>.Instance, http);
        var snap = stocks.Snapshot();
        Assert.Contains(asked, h => h.Contains("query1.finance.yahoo.com"));
        Assert.Equal(2, snap.Quotes.Count);
        Assert.Equal("NVIDIA Corp", snap.Quotes.First(q => q.Code == "usnvda").Name);
        // regularMarketTime with gmtoffset gives the row its time
        Assert.Equal("20250101 00:00:00", snap.Quotes.First(q => q.Code == "usnvda").Time);
    }

    [Fact]
    public async Task StockSourceDefaultKeepsYahooOutOfTheMinutes()
    {
        // the chart follows the setting the same way the quotes do: the default never asks Yahoo
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["usnvda"]}"""));
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var feed = new QuoteFeed { Reply = uri => { asked.Enqueue(uri.Host); return Quote("usNVDA", "130.10", "NVDA"); } };
        using var http = new HttpClient(feed);
        var stocks = new StockService(store, NullLogger<StockService>.Instance, http);
        var result = await stocks.MinutesAsync("usnvda");
        Assert.NotNull(result);
        Assert.DoesNotContain(asked, h => h.Contains("yahoo"));
    }

    [Fact]
    public void StockSourceDefaultAsksTwseOnceForSeveralTaiwanCodes()
    {
        // one batched TWSE request, not one per code: a blocked host holds one request, not a minute per code
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["tw2330","tw2317"]}"""));
        var twse = new List<string>();
        using var feed = new QuoteFeed
        {
            Reply = uri =>
            {
                if (uri.Host.Contains("twse")) twse.Add(uri.Query);
                return """{"msgArray":[{"c":"2330","z":"100","y":"99","n":"TSMC","ex":"tse"},{"c":"2317","z":"50","y":"49","n":"Hon Hai","ex":"tse"}]}""";
            }
        };
        using var http = new HttpClient(feed);
        var stocks = new StockService(store, NullLogger<StockService>.Instance, http);
        var snap = stocks.Snapshot();
        Assert.Single(twse);
        Assert.Contains("2330", twse[0]);
        Assert.Contains("2317", twse[0]);
        // tse_ names the main board, otc_ the OTC market; TWSE takes both in the one request
        Assert.Contains("tse_2330.tw", twse[0]);
        Assert.Contains("otc_2330.tw", twse[0]);
        Assert.Equal(2, snap.Quotes.Count);
    }

    [Theory]
    [InlineData("hk00700", "0700.HK")]
    [InlineData("hk80700", null)] // its last four digits are another listing's
    [InlineData("tw00631l", "00631L.TW")]
    [InlineData("sh000001", null)]
    public void AYahooSymbolIsTheSameListing(string code, string? symbol) => Assert.Equal(symbol, StockService.YahooSymbol(code));

    [Theory]
    [InlineData("usAAPL", "https://finance.yahoo.com/quote/AAPL/")]
    [InlineData("hk00700", "https://finance.yahoo.com/quote/0700.HK/")]
    [InlineData("kr005930", "https://finance.yahoo.com/quote/005930.KS/")]
    [InlineData("sh000001", "https://gu.qq.com/sh000001")] // Yahoo has no A-share page; Tencent's does
    [InlineData("hk80700", "https://gu.qq.com/hk80700")]   // and none for the five-digit HK counter
    [InlineData("not-a-code", null)]                       // a code that is not a watchlist code opens nothing
    public void AQuotePageIsOneOfTwoFixedPages(string code, string? page) => Assert.Equal(page, StockService.QuotePage(code)?.AbsoluteUri);

    /// <summary>The opener may only open pages for codes the saved watchlist carries, normalized on
    /// both sides: a validly shaped symbol that is not watched is refused like a malformed one.</summary>
    [Fact]
    public void AQuoteOpensOnlyForWatchedCodes()
    {
        var store = new ConfigStore(Path.Combine(_root, "quote.json"));
        Assert.Null(store.Save("""{"stocks":["tw2330"," sh000001 "],"pages":[{"id":"p","title":"P","enabled":true,"widgets":[{"id":"w","type":"stocks","options":{"open":true}}]}]}"""));
        Assert.True(StockService.InWatchlist(store, "tw2330"));
        Assert.True(StockService.InWatchlist(store, " SH000001 ")); // normalized on both sides
        Assert.False(StockService.InWatchlist(store, "usAAPL"));   // valid shape, not watched
        Assert.False(StockService.InWatchlist(store, "not-a-code"));
    }

    [Fact]
    public async Task AnotherSourceDoesNotGetTheFirstOnesChart()
    {
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["tw2330"],"stockSource":"yahoo"}"""));
        using var feed = new QuoteFeed { Body = """{"chart":{"result":[{"meta":{"gmtoffset":0,"chartPreviousClose":99},"timestamp":[1735689600,1735689660],"indicators":{"quote":[{"close":[100,101]}]}}]}}""" };
        using var http = new HttpClient(feed);
        var stocks = new StockService(store, NullLogger<StockService>.Instance, http);
        Assert.Equal(2, (await stocks.MinutesAsync("tw2330")).Points!.Count);
        Assert.Null(store.Save("""{"stocks":["tw2330"],"stockSource":"tencent"}"""));
        Assert.Equal("no chart", (await stocks.MinutesAsync("tw2330")).Error);
    }

    [Fact]
    public void ATaiwanCodeWithALetterKeepsTheWatchlistsSpelling()
    {
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["TW00631L"]}"""));
        using var feed = new QuoteFeed { Body = """{"msgArray":[{"c":"00631L","z":"200","y":"190","n":"ETF","ex":"tse"}]}""" };
        using var http = new HttpClient(feed);
        var snap = new StockService(store, NullLogger<StockService>.Instance, http).Snapshot();
        Assert.Equal("tw00631l", Assert.Single(snap.Quotes).Code);
        Assert.Null(snap.Error);
    }

    [Fact]
    public async Task StockSourceDefaultAnswersNoChartForTwCodesWithoutARequest()
    {
        // Tencent has no TW minute series: by default the chart is answered "no chart" without asking
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":["tw2330"]}"""));
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var feed = new QuoteFeed { Reply = uri => { asked.Enqueue(uri.Host); return Quote("tw2330", "100"); } };
        using var http = new HttpClient(feed);
        var stocks = new StockService(store, NullLogger<StockService>.Instance, http);
        var result = await stocks.MinutesAsync("tw2330");
        Assert.Equal("no chart", result.Error);
        Assert.Empty(result.Points!); // an answer, not a failure
        Assert.Empty(asked);
    }

    [Fact]
    public void StockSourceNormalizesGarbageToTencent()
    {
        var store = new ConfigStore(Path.Combine(_root, "config.json"));
        Assert.Null(store.Save("""{"stocks":[],"stockSource":"garbage"}"""));
        Assert.Equal("tencent", store.Get().StockSource);
        Assert.Null(store.Save("""{"stocks":[],"stockSource":"YAHOO"}"""));
        Assert.Equal("tencent", store.Get().StockSource);
        Assert.Null(store.Save("""{"stocks":[],"stockSource":"yahoo"}"""));
        Assert.Equal("yahoo", store.Get().StockSource);
    }

    private static string YahooJson(string shortName, double price, double prev) =>
        "{\"chart\":{\"result\":[{\"meta\":{\"shortName\":\"" + shortName
        + "\",\"regularMarketPrice\":" + price.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ",\"regularMarketTime\":1735689600,\"gmtoffset\":0"
        + ",\"chartPreviousClose\":" + prev.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}}]}}";
}
