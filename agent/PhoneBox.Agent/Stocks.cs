using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

public sealed record StockQuote(
    string Code, string Name, double Price, double PrevClose,
    double Change, double ChangePct, string Market, string Time, string? EnglishName = null,
    string? NativeName = null, string? Currency = null);

/// <summary>Live quotes for the Stocks widget, for the watchlist in Config.Stocks. The Quote source setting
/// (Config.StockSource) chooses the feed: "tencent" asks Tencent, and TWSE for the tw codes, and never Yahoo;
/// "yahoo" asks Yahoo first for the codes it covers (US, KR, TW, HK) and keeps Tencent for the A-share markets.
/// A code Yahoo has no answer for falls back to the other feed. Quotes are fetched on demand and cached for
/// ~15 s; a failed fetch serves the last good answer with a flag.</summary>
public sealed partial class StockService(ConfigStore config, ILogger<StockService> log)
{
    private const int TimeoutMs = 6000;

    static StockService() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private readonly Lock _gate = new();
    private readonly HttpClient _http = Http;
    private Dictionary<string, StockQuote> _cache = [];
    private long _lastAttempt;
    private long _updatedAt;
    private string? _error;
    private string _symbolsKey = "";
    // One warning when a source starts failing, not one per refresh: the flag says the source's last
    // attempt threw; a success clears it, so the next failure warns again
    // (concurrent: the feeds are asked side by side)
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _failingSources = new(StringComparer.Ordinal);
    private void NoteSourceFailure(string source, Exception? ex)
    {
        if (_failingSources.TryAdd(source, true)) log.LogWarning(ex, "stocks: {Source} fetch failed", source);
    }
    private void NoteSourceSuccess(string source) => _failingSources.TryRemove(source, out _);

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromMilliseconds(TimeoutMs), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
        return client;
    }

    // Yahoo asks for a browser user agent; Tencent and TWSE do not get one (their answers are the same either way)
    private async Task<string> GetYahooAsync(string url)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        using var resp = await _http.SendAsync(req).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
    }

    internal StockService(ConfigStore config, ILogger<StockService> log, HttpClient http) : this(config, log)
        => _http = http;

    [GeneratedRegex(@"v_(\w+)=""([^""]*)""")]
    private static partial Regex LineRe();

    [GeneratedRegex(@"\A(?:(?:sh|sz|bj)[0-9]{6}|hk[0-9]{5}|kr[0-9]{6}|tw[0-9]{4,6}[a-z]?|us[a-z][a-z0-9]{0,7})\z", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    private static bool IsTaiwan(string code) => code.StartsWith("tw", StringComparison.Ordinal);

    /// <summary>The market group of a watchlist code, from its prefix: the user's code already says the
    /// market — the A-share boards group as A, and HK, US, KR and TW as themselves. The feed's own
    /// exchange field is not needed and not trusted: an unrecognised exchange code would otherwise form
    /// its own group (an ETF on NYSE Arca would sit in a group called "PCX").</summary>
    private static string MarketOf(string code) => code[..2] switch
    {
        "hk" => "HK",
        "us" => "US",
        "kr" => "KR",
        "tw" => "TW",
        _ => "A",
    };

    internal static string? NormalizeCode(string? code)
    {
        var value = code?.Trim().ToLowerInvariant();
        return value is not null && CodePattern().IsMatch(value) ? value : null;
    }

    /// <summary>
    /// The Yahoo Finance symbol of a watchlist code (US: plain ticker, KR: <c>.KS</c>, TW: <c>.TW</c>, HK: <c>.HK</c>),
    /// or null when Yahoo has no page for it (the A-share markets).
    /// </summary>
    internal static string? YahooSymbol(string? code)
    {
        var n = NormalizeCode(code);
        return n is null ? null : n[..2] switch
        {
            "us" => n[2..].ToUpperInvariant(),
            "kr" => n[2..] + ".KS",
            "tw" => n[2..].ToUpperInvariant() + ".TW",
            // Yahoo spells Hong Kong with four digits (0700.HK), not the local five (00700); a code that uses all
            // five (80700, the yuan counter) is another listing, left to Tencent
            "hk" => n[2] == '0' ? n[3..] + ".HK" : null,
            _ => null,
        };
    }

    /// <summary>
    /// The quote page a watchlist code opens on this computer: Yahoo's page where Yahoo has one, and
    /// Tencent's web quote where only Tencent's feed covers the code (the A-share boards and a five-digit
    /// HK counter). Null when the code is not a watchlist code, so the endpoint refuses rather than
    /// opening an address the phone invented.
    /// </summary>
    internal static Uri? QuotePage(string? code)
    {
        var n = NormalizeCode(code);
        if (n is null) return null;
        var yahoo = YahooSymbol(n);
        var address = yahoo is null
            ? "https://gu.qq.com/" + n // Tencent's web quote: the A-share code is its own address there
            : "https://finance.yahoo.com/quote/" + Uri.EscapeDataString(yahoo) + "/";
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri : null;
    }

    /// <summary>Whether the code is one the saved watchlist carries, normalized on both sides: the
    /// quote opener may only open pages for symbols the computer agreed to watch, so a validly
    /// shaped code that is not on the list is refused like a malformed one.</summary>
    internal static bool InWatchlist(ConfigStore cfg, string? code)
    {
        var n = NormalizeCode(code);
        return n is not null && cfg.Get().Stocks.Select(NormalizeCode).OfType<string>().Contains(n);
    }

    /// <summary>Quotes for the watchlist saved on the agent.</summary>
    public (List<StockQuote> Quotes, long Updated, string? Error) Snapshot()
    {
        var list = config.Get().Stocks.ToArray();
        if (list.Length == 0) return ([], 0, null);

        var key = config.Get().StockSource + ":" + string.Join(",", list); // another source is asked at once
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (key != _symbolsKey || now - _lastAttempt > 15_000)
            {
                foreach (var stale in _cache.Keys.Except(list).ToList()) _cache.Remove(stale);
                Fetch(list, now);
                _symbolsKey = key;
                _lastAttempt = now;
            }
            var quotes = list.Select(c => _cache.TryGetValue(c, out var q) ? q : null).Where(q => q is not null).Cast<StockQuote>().ToList();
            return (quotes, _updatedAt, _error);
        }
    }

    private void Fetch(string[] symbols, long now)
    {
        var next = new Dictionary<string, StockQuote>();
        // The stock source is a setting (stockSource): "yahoo" leads with Yahoo for the codes it covers and keeps
        // Tencent for the A-share markets; "tencent" stays on Tencent and TWSE and never asks Yahoo.
        // A code whose first source fails falls back to the other one.
        var source = config.Get().StockSource;
        var yahoo = source == "yahoo" ? symbols.Where(s => YahooSymbol(s) is not null).ToArray() : [];
        var tencent = source == "yahoo" ? symbols.Where(s => !IsTaiwan(s) && YahooSymbol(s) is null).ToArray() : symbols.Where(s => !IsTaiwan(s)).ToArray();
        var tw = symbols.Where(IsTaiwan).ToArray();
        // the feeds run side by side, one batched request each: a slow or blocked host holds its own codes only
        var tYahoo = Task.Run(() => FetchYahoo(yahoo));
        var tTencent = Task.Run(() => FetchTencentBatch(tencent));
        var tTaiwan = Task.Run(() => FetchTaiwanBatch(source == "yahoo" ? [] : tw));
        try { Task.WaitAll(tYahoo, tTencent, tTaiwan); }
        catch (Exception ex) { log.LogDebug("stocks: a source fetch failed: {Msg}", ex.Message); }
        var got = new HashSet<string>(StringComparer.Ordinal);
        foreach (var q in tYahoo.Result) { next[q.Code] = q; got.Add(q.Code); }
        foreach (var q in tTencent.Result) next[q.Code] = q;
        foreach (var q in tTaiwan.Result) next[q.Code] = q;
        var missed = yahoo.Where(c => !got.Contains(c)).ToArray();
        if (missed.Any(c => !IsTaiwan(c)))
        {
            // one batched Tencent request for every covered code Yahoo failed, not one per code
            foreach (var q in FetchTencentBatch(missed.Where(c => !IsTaiwan(c)).ToArray())) next[q.Code] = q;
        }
        if (source == "yahoo")
        {
            // the codes Yahoo failed for that Tencent also cannot answer still get their TWSE page
            var failedTw = missed.Where(IsTaiwan).ToArray();
            if (failedTw.Length > 0)
                foreach (var q in FetchTaiwanBatch(failedTw)) next[q.Code] = q;
        }
        if (next.Count == 0)
        {
            _error = "no quotes";
            return;
        }
        foreach (var (code, q) in next) _cache[code] = q;
        if (next.Count == symbols.Length)
        {
            _updatedAt = now;
            _error = null;
        }
        else _error = "incomplete quotes";
    }

    /// <summary>Yahoo Finance quotes for the codes Yahoo covers, all at once; a code Yahoo fails for returns nothing
    /// and the caller falls back to the old source for it.</summary>
    private List<StockQuote> FetchYahoo(IReadOnlyList<string> codes)
    {
        if (codes.Count == 0) return [];
        var pending = codes.Select(async c =>
        {
            try { return await FetchYahooOneAsync(c).ConfigureAwait(false); }
            catch (Exception ex) { log.LogDebug("yahoo quote fetch failed: {Msg}", ex.Message); return null; }
        }).ToList();
        var quotes = new List<StockQuote>();
        foreach (var p in pending)
        {
            var q = p.GetAwaiter().GetResult();
            if (q is not null) quotes.Add(q);
        }
        // the source failed as a whole when every code it was asked for came back empty
        if (quotes.Count == 0) NoteSourceFailure("yahoo", null); else NoteSourceSuccess("yahoo");
        return quotes;
    }

    private async Task<StockQuote?> FetchYahooOneAsync(string code)
    {
        var symbol = YahooSymbol(code);
        if (symbol is null) return null;
        var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(symbol)}?range=1d&interval=1d";
        var json = await GetYahooAsync(url).ConfigureAwait(false);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var results = doc.RootElement.GetProperty("chart").GetProperty("result");
        if (results.ValueKind != JsonValueKind.Array || results.GetArrayLength() == 0) return null;
        var meta = results[0].GetProperty("meta");
        var price = ParseJsonD(meta, "regularMarketPrice");
        if (price <= 0) return null;
        var prev = ParseJsonD(meta, "chartPreviousClose");
        if (prev <= 0) prev = ParseJsonD(meta, "previousClose");
        var name = meta.TryGetProperty("shortName", out var sn) && sn.ValueKind == JsonValueKind.String ? sn.GetString() : code;
        if (string.IsNullOrWhiteSpace(name)) name = code;
        var currency = meta.TryGetProperty("currency", out var cur) && cur.ValueKind == JsonValueKind.String ? cur.GetString() : null;
        var pct = ParseJsonD(meta, "regularMarketChangePercent");
        if (pct == 0 && prev > 0) pct = (price - prev) / prev * 100;
        // the market comes from the user's code prefix — the code already says the market
        var market = MarketOf(code);
        // Yahoo's quote carries no time of its own: regularMarketTime (epoch seconds) with gmtoffset is it
        var time = "";
        if (meta.TryGetProperty("regularMarketTime", out var rmt) && rmt.TryGetInt64(out var rts) && rts > 0)
        {
            var offset = meta.TryGetProperty("gmtoffset", out var gm) && gm.TryGetInt32(out var off) ? off : 0;
            time = DateTimeOffset.FromUnixTimeSeconds(rts).ToOffset(TimeSpan.FromSeconds(offset))
                .ToString("yyyyMMdd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        return new StockQuote(code, name, price, prev, price - prev, pct, market, time, Currency: currency);
    }

    /// <summary>One batched qt.gtimg.cn request for the codes Tencent leads with (and the fallback when Yahoo
    /// fails): a slow or blocked host holds one request, not one per code.</summary>
    private List<StockQuote> FetchTencentBatch(string[] codes)
    {
        var quotes = new List<StockQuote>();
        if (codes.Length == 0) return quotes;
        try
        {
            var url = "https://qt.gtimg.cn/q=" + string.Join(",", codes.Select(Sanitize));
            var bytes = _http.GetByteArrayAsync(url).ConfigureAwait(false).GetAwaiter().GetResult();
            var text = Encoding.GetEncoding("GB18030").GetString(bytes);
            foreach (Match m in LineRe().Matches(text))
            {
                var q = Parse(m.Groups[1].Value, m.Groups[2].Value.Split('~'));
                if (q is not null && codes.Contains(q.Code, StringComparer.Ordinal)) quotes.Add(q);
            }
            NoteSourceSuccess("tencent");
        }
        catch (Exception ex)
        {
            NoteSourceFailure("tencent", ex);
        }
        return quotes;
    }

    /// <summary>One batched TWSE request for the given codes: ex_ch takes a |-separated list, so a rate-limited
    /// or blocked host holds one request, not one per code. tse_ names the main board and otc_ the OTC market;
    /// TWSE takes both in one request.</summary>
    private List<StockQuote> FetchTaiwanBatch(string[] codes)
    {
        var quotes = new List<StockQuote>();
        if (codes.Length == 0) return quotes;
        try
        {
            var exCh = string.Join("|", codes.SelectMany(c => new[] { "tse_" + c[2..].ToUpperInvariant() + ".tw", "otc_" + c[2..].ToUpperInvariant() + ".tw" }));
            var url = "https://mis.twse.com.tw/stock/api/getStockInfo.jsp?ex_ch=" + Uri.EscapeDataString(exCh);
            var bytes = _http.GetByteArrayAsync(url).ConfigureAwait(false).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(bytes);
            NoteSourceSuccess("twse");
            if (!doc.RootElement.TryGetProperty("msgArray", out var arr) || arr.ValueKind != JsonValueKind.Array) return quotes;
            var wanted = new HashSet<string>(codes.Select(c => c[2..].ToUpperInvariant()), StringComparer.OrdinalIgnoreCase);
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var q = ParseTaiwanEntry(item, wanted);
                if (q is not null) quotes.Add(q);
            }
        }
        catch (Exception ex)
        {
            // TWSE rate-limits and blocks foreign addresses: a failure must not take the whole snapshot down
            NoteSourceFailure("twse", ex);
        }
        return quotes;
    }

    private static StockQuote? ParseTaiwanEntry(JsonElement item, HashSet<string> wanted)
    {
        var c = item.TryGetProperty("c", out var cp) && cp.ValueKind == JsonValueKind.String ? cp.GetString() : null;
        if (c is null || !wanted.Contains(c)) return null;
        // the watchlist's own spelling: TWSE answers 00631L for tw00631l, and the quotes are looked up by the saved code
        var code = "tw" + c.ToLowerInvariant();
        var price = ParseJsonD(item, "z");
        if (price <= 0) price = ParseJsonD(item, "pz");
        if (price <= 0) return null;
        var prev = ParseJsonD(item, "y");
        if (prev <= 0) prev = price;
        var change = price - prev;
        var pct = prev > 0 ? change / prev * 100 : 0;
        var name = item.TryGetProperty("n", out var np) && np.ValueKind == JsonValueKind.String ? np.GetString()?.Trim() : null;
        var time = item.TryGetProperty("%", out var tp) && tp.ValueKind == JsonValueKind.String ? tp.GetString() ?? "" : "";
        var date = item.TryGetProperty("d", out var dp) && dp.ValueKind == JsonValueKind.String ? dp.GetString() ?? "" : "";
        // the market comes from the code's prefix (tw → TW), not from TWSE's exchange field
        return new StockQuote(code, string.IsNullOrWhiteSpace(name) ? code : name, price, prev, change, pct,
            MarketOf(code), string.IsNullOrEmpty(date) ? time : $"{date} {time}");
    }

    private static double ParseJsonD(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number)
            return v.TryGetDouble(out var n) && double.IsFinite(n) ? n : 0;
        if (v.ValueKind == JsonValueKind.String &&
            double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
            return d;
        return 0;
    }

    /// <summary>Intraday minute prices ("分时图") for one symbol, as [hhmm, price] pairs,
    /// plus the previous close (the 0% baseline). Served through the agent so the phone
    /// never talks to the quote feed itself.</summary>
    public Task<MinuteResult> MinutesAsync(string code)
    {
        var selected = NormalizeCode(code);
        var watchlist = config.Get().Stocks;
        if (selected is null || !watchlist.Contains(selected, StringComparer.Ordinal))
            return Task.FromResult(new MinuteResult(null, 0, "", 0, "code not in watchlist"));
        lock (_minuteGate)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var stale in _minutes.Keys.Except(watchlist).ToList()) _minutes.Remove(stale);
            foreach (var stale in _lastGood.Keys.Except(watchlist).ToList()) _lastGood.Remove(stale);
            if (config.Get().StockSource is var source && source != _minutesSource)
            {
                // what the other source gave is not this one's answer
                _minutesSource = source;
                _minutes.Clear();
                _lastGood.Clear();
            }
            if (_minutes.TryGetValue(selected, out var cached) && now - cached.Attempted < 30_000)
                return cached.Request;
            var fetch = FetchMinutesAsync(selected, now);
            _ = fetch.ContinueWith(t =>
            {
                if (t is { Status: TaskStatus.RanToCompletion, Result: { Error: null, Points: { Count: >= 1 } } })
                {
                    lock (_minuteGate)
                        if (_minutesSource == source) _lastGood[selected] = t.Result;
                }
            }, TaskScheduler.Default);
            _minutes[selected] = (now, fetch);
            return fetch;
        }
    }

    public sealed record MinuteResult(List<object[]>? Points, double PrevClose, string Date, long Updated, string? Error);
    private readonly Lock _minuteGate = new();
    private string? _minutesSource;
    private readonly Dictionary<string, (long Attempted, Task<MinuteResult> Request)> _minutes = [];
    // the last good series per code: a failed fetch serves it flagged stale instead of blanking the tile
    private readonly Dictionary<string, MinuteResult> _lastGood = [];

    /// <summary>The trend graph follows the quote source the same way the quotes do: "yahoo" asks Yahoo first and
    /// falls back to Tencent; "tencent" never asks Yahoo. Tencent has no TW minute series and keeps only the last
    /// minute for some markets, so there the graph is as empty as the feed.</summary>
    private async Task<MinuteResult> FetchMinutesAsync(string code, long now)
    {
        var lead = config.Get().StockSource == "yahoo" ? "yahoo" : "tencent";
        // Tencent has no TW minute series: under the settings that lead with it, a TW code's chart is
        // answered "no chart" without a request, instead of one that can only come back empty
        if (lead == "tencent" && IsTaiwan(code)) return new MinuteResult([], 0, "", 0, "no chart");
        var yahooOk = YahooSymbol(code) is not null;
        if (lead == "yahoo" && yahooOk)
        {
            var r = await TryMinutes(FetchYahooMinutesAsync(code, now));
            if (r is not null) { NoteSourceSuccess("yahoo charts"); return r; }
            NoteSourceFailure("yahoo charts", null);
        }
        var t = await TryMinutes(FetchTencentMinutesAsync(code, now));
        if (t is not null) return t;
        MinuteResult? good = null;
        lock (_minuteGate) good = _lastGood.TryGetValue(code, out var last) ? last with { Error = "stale" } : null;
        return good ?? new(null, 0, "", 0, "fetch failed");
    }

    /// <summary>Runs one source's minute fetch: null when it fails or answers with no usable price, so the
    /// dispatcher can fall through to the other source; a single valid price still serves (the widget draws
    /// its own placeholder under two points).</summary>
    private async Task<MinuteResult?> TryMinutes(Task<MinuteResult> fetch)
    {
        try
        {
            var r = await fetch.ConfigureAwait(false);
            return r.Points is { Count: >= 1 } ? r : null;
        }
        catch (Exception ex)
        {
            log.LogDebug("stock minutes fetch failed: {Error}", ex.GetType().Name);
            return null;
        }
    }

    private async Task<MinuteResult> FetchTencentMinutesAsync(string code, long now)
    {
        // The general endpoint returns only the most recent minute for US symbols.
        // Both feeds include the qt block with the previous close.
        var marketPath = code.StartsWith("us", StringComparison.Ordinal) ? "UsMinute" : "minute";
        var symbol = Sanitize(code);
        var url = $"https://proxy.finance.qq.com/ifzqgtimg/appstock/app/{marketPath}/query?code={symbol}";
        var json = await _http.GetStringAsync(url);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var node = doc.RootElement.GetProperty("data").GetProperty(symbol);
        var root = node.GetProperty("data");
        var date = root.TryGetProperty("date", out var dt) ? dt.GetString() ?? "" : "";
        var pts = new List<object[]>();
        foreach (var row in root.GetProperty("data").EnumerateArray())
        {
            // each row: "hhmm price volume amount"
            var parts = row.GetString()?.Split(' ') ?? [];
            if (parts.Length >= 2 && double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var p) && double.IsFinite(p) && p > 0)
                pts.Add([parts[0], p]);
        }
        if (pts.Count == 0) throw new InvalidDataException("No usable minute prices");
        double prev = 0;
        if (node.TryGetProperty("qt", out var qt) &&
            qt.TryGetProperty(symbol, out var qa) && qa.GetArrayLength() > 4 &&
            double.TryParse(qa[4].GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var pv) && double.IsFinite(pv) && pv > 0)
            prev = pv;
        return new MinuteResult(pts, prev, date, now, null);
    }

    private async Task<MinuteResult> FetchYahooMinutesAsync(string code, long now)
    {
        var local = code[2..].ToUpperInvariant();
        // the symbol mapping lives in YahooSymbol (us plain, kr .KS, tw .TW, hk .HK); a kr/other binary
        // here would send us and hk codes to a .TW symbol that Yahoo answers with nothing
        var symbol = YahooSymbol(code) ?? local + ".TW";
        var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(symbol)}?range=1d&interval=1m";
        var json = await GetYahooAsync(url).ConfigureAwait(false);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var results = doc.RootElement.GetProperty("chart").GetProperty("result");
        if (results.ValueKind != JsonValueKind.Array || results.GetArrayLength() == 0)
            throw new InvalidDataException("no chart result");
        var root = results[0];
        var meta = root.GetProperty("meta");
        var offset = TimeSpan.FromSeconds(meta.TryGetProperty("gmtoffset", out var gm) && gm.TryGetInt32(out var g) ? g : 0);
        var prev = ParseJsonD(meta, "chartPreviousClose");
        if (prev <= 0) prev = ParseJsonD(meta, "previousClose");
        var pts = new List<object[]>();
        var date = "";
        if (root.TryGetProperty("timestamp", out var tsNode) && tsNode.ValueKind == JsonValueKind.Array &&
            root.TryGetProperty("indicators", out var ind) && ind.TryGetProperty("quote", out var quotes) &&
            quotes.ValueKind == JsonValueKind.Array && quotes.GetArrayLength() > 0 &&
            quotes[0].TryGetProperty("close", out var closes) && closes.ValueKind == JsonValueKind.Array)
        {
            var stamps = tsNode.EnumerateArray().ToArray();
            var values = closes.EnumerateArray().ToArray();
            var count = Math.Min(stamps.Length, values.Length);
            for (var i = 0; i < count; i++)
            {
                if (!stamps[i].TryGetInt64(out var sec)) continue;
                if (values[i].ValueKind != JsonValueKind.Number || !values[i].TryGetDouble(out var price)) continue;
                if (!double.IsFinite(price) || price <= 0) continue;
                var localTime = DateTimeOffset.FromUnixTimeSeconds(sec).ToOffset(offset);
                if (date.Length == 0) date = localTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                pts.Add([localTime.ToString("HHmm", CultureInfo.InvariantCulture), price]);
            }
        }
        if (pts.Count == 0) throw new InvalidDataException("No usable minute prices");
        if (prev <= 0) prev = ParseJsonD(meta, "regularMarketPrice");
        return new MinuteResult(pts, prev, date, now, null);
    }

    private static string Sanitize(string code) =>
        // the feed expects lowercase exchange prefixes and a plain symbol
        code.StartsWith("us") ? "us" + code[2..].ToUpperInvariant() : code;

    private static StockQuote? Parse(string code, string[] f)
    {
        // fields: 1 name, 3 price, 4 prev close, 31 change, 32 change %, 30 quote time (A-shares)
        var normalized = NormalizeCode(code);
        if (normalized is null || f.Length < 34) return null;
        try
        {
            var name = f[1].Trim();
            var price = ParseD(f[3]);
            var prev = ParseD(f[4]);
            if (price <= 0) return null;
            var change = ParseD(f[31]);
            var pct = ParseD(f[32]);
            // the market comes from the user's code prefix — the code already says the market
            var market = MarketOf(normalized);
            var englishName = (market is "HK" or "US" or "KR") && f.Length > 46 ? f[46].Trim() : "";
            // the feed's own name field (f[1]) is the native name: Chinese for the A-share/HK/US codes, English for KR
            return new StockQuote(normalized, name, price, prev, change, pct, market, f[30],
                englishName.Length > 0 ? englishName : null, name);
        }
        catch { return null; }
    }

    private static double ParseD(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : 0;
}
