using System.Globalization;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// WorkBuddy totals every model call it ever made into ~/.workbuddy/model-usage-transcripts.json, one
/// file per home. The card reads the aggregates only — the day's and the month's calls, tokens and
/// credit, plus the busiest models. The per-project section is never read, let alone sent: a
/// project's path names the user's home folder, and which projects someone works in is not the
/// phone's business.
/// </summary>
public static class WorkBuddyUsage
{
    private static readonly object Gate = new();

    // WorkFeed.Build runs every two seconds and the file is ~230 KB of aggregates that only move when
    // WorkBuddy itself rewrites it, so a parsed summary is held until the file's own write time or
    // length moves — or the day turns, which changes what "today" means without the file moving at all.
    private static readonly Dictionary<string, Cached> Cache = new(StringComparer.Ordinal);

    // The file holds every day's, model's and project's aggregates, so it grows with history: real
    // files are ~230 KB, and 4 MB is far above any file the aggregates live in (the same cap the
    // changes-index records get). Above it the card says nothing rather than walking a file that
    // large on every frame.
    private const long MaxFileBytes = 4 * 1024 * 1024;

    // The busiest models the card names: three lines the panel can draw, not every model ever used.
    private const int MaxModels = 3;

    // A model's name is a name, not a sentence, and the panel draws it on one line; a longer string
    // in that field is something else wearing it, and is clipped the way a step's subject is.
    private const int MaxModelName = 40;

    // One file per home: a cache holding more than a handful of homes is a test run, not a computer,
    // and emptying it costs one re-parse on the next frame.
    private const int MaxCachedHomes = 8;

    private readonly record struct Cached(string Stamp, WorkBuddyUsageSummary? Value);

    /// <summary>What the file aggregates, or null when there is nothing to read: no file, one this
    /// user cannot open, bytes that are not a document, or a file over the size cap.</summary>
    public static WorkBuddyUsageSummary? Latest(string? homeDir = null) => Latest(homeDir, Day());

    /// <summary>The clock behind "today", as a field rather than a call so the tests can pin
    /// it: a fixture written with a hard-coded date would drift one midnight after the test
    /// was written, and tests must not depend on the machine they run on.</summary>
    internal static Func<string> Day { get; set; } = GregorianToday;

    /// <summary>The transcript's own dates are Gregorian ("2026-12-03"), so the day is
    /// formatted invariantly: a Windows culture whose calendar is not Gregorian (th-TH)
    /// would otherwise answer with its own year (2569-…), and "today" would read zero.</summary>
    private static string GregorianToday() => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static WorkBuddyUsageSummary? Latest(string? homeDir, string day)
    {
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return null;
        var path = Path.Combine(home, ".workbuddy", "model-usage-transcripts.json");
        // the agent's own date decides which day "today" is and which month sums: midnight turns
        // the same file into a different answer, so the date rides in the cache stamp
        return Read(path, day);
    }

    /// <summary>The parsed summary of <paramref name="path"/> for <paramref name="day"/>, from the
    /// cache while the stamp holds. The file is parsed only when its write time, length or the day
    /// has moved since the last read: two hundred kilobytes re-walked every two seconds to answer
    /// with the same three numbers is what the cache is for.</summary>
    private static WorkBuddyUsageSummary? Read(string path, string day)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists)
            {
                // the file was removed: drop the entry so a later file of the same name is read afresh
                lock (Gate) Cache.Remove(path);
                return null;
            }
            // above the cap the aggregates are not worth the walk; the card simply shows nothing
            if (info.Length > MaxFileBytes) return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }

        var stamp = info.LastWriteTimeUtc.Ticks + "." + info.Length + "." + day;
        lock (Gate)
        {
            if (Cache.TryGetValue(path, out var hit) && hit.Stamp == stamp) return hit.Value;
            WorkBuddyUsageSummary? parsed;
            try { parsed = Parse(File.ReadAllBytes(path), day); }
            // a file being rewritten, or one this user cannot open: the card shows nothing, and the
            // stamp is deliberately not cached here — a lock can clear without the file moving, so
            // the next frame tries again. Malformed JSON is different: Parse catches JsonException
            // and answers null, which IS cached with the stamp below — the same bytes fail the same
            // way until something writes the file.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            // a read that raced a write would otherwise stick: the caller sees this parse, and the
            // next call with a moved stamp reads again. Only a settled read is remembered.
            var settled = new FileInfo(path);
            if (settled.Exists && settled.LastWriteTimeUtc.Ticks == info.LastWriteTimeUtc.Ticks && settled.Length == info.Length)
            {
                if (Cache.Count >= MaxCachedHomes) Cache.Clear();
                Cache[path] = new Cached(stamp, parsed);
            }
            return parsed;
        }
    }

    /// <summary>The aggregates of a usage document for <paramref name="day"/>: the day's own entry,
    /// every entry of its month summed, and the busiest models. A day with no entry yet answers
    /// zero — that is what the file says — while a document without a byDay section is not a usage
    /// document at all, and answers null.</summary>
    internal static WorkBuddyUsageSummary? Parse(ReadOnlySpan<byte> json, string day)
    {
        // JsonDocument rather than a streaming reader, as the changes-index parse does: the file is
        // written by another program, and a reader that tracks its own depth breaks on any shape it
        // did not anticipate. A malformed document is the caller's "nothing to show", not an error.
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json.ToArray()); }
        catch (JsonException) { return null; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty("byDay", out var days) || days.ValueKind != JsonValueKind.Array) return null;
            var month = day.Length >= 7 ? day[..7] : day;
            long todayCalls = 0, todayTokens = 0, monthCalls = 0, monthTokens = 0;
            var todayCredit = 0d;
            var monthCredit = 0d;
            // every entry the tool writes carries its date; a document whose entries name no day at all
            // is not one this read understood, and zeros would claim "you used nothing" — the fail-loud
            // answer is nothing. One bad entry among good ones is skipped, as the changes-index read does.
            var dated = false;
            foreach (var entry in days.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (Str(entry, "date") is not { Length: > 0 } date) continue;
                dated = true;
                var calls = Number(entry, "calls");
                var tokens = Number(entry, "total");
                var credit = Double(entry, "credit");
                // the day's own entry is the answer for "today"; the month sums every entry it
                // holds, today's included — a day belongs to its month by construction
                if (date == day) { todayCalls = calls; todayTokens = tokens; todayCredit = credit; }
                if (date.StartsWith(month, StringComparison.Ordinal))
                {
                    monthCalls += calls;
                    monthTokens += tokens;
                    monthCredit += credit;
                }
            }
            var models = new List<WorkBuddyUsageModel>();
            if (doc.RootElement.TryGetProperty("byModel", out var byModel) && byModel.ValueKind == JsonValueKind.Array)
                foreach (var entry in byModel.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    if (Str(entry, "model") is not { Length: > 0 } name) continue;
                    models.Add(new WorkBuddyUsageModel(Clip(name), Number(entry, "calls"), Number(entry, "total"), Double(entry, "credit")));
                }
            // the file lists its models busiest-first; the sort only guards a file that is not
            // sorted, and ties keep the file's own order
            var top = models.OrderByDescending(m => m.Calls).Take(MaxModels).ToList();
            // the per-project section is not read: its paths name the user's home folder, and the
            // phone has no use for them the day's and month's totals do not already serve
            return dated ? new WorkBuddyUsageSummary(new WorkBuddyUsagePeriod(todayCalls, todayTokens, todayCredit),
                new WorkBuddyUsagePeriod(monthCalls, monthTokens, monthCredit), top) : null;
        }
    }

    private static string Clip(string name) => name.Length > MaxModelName ? name[..MaxModelName] + "…" : name;

    private static long Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    private static double Double(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : 0d;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <param name="Today">The day's calls, tokens and credit; zero when the file has no entry for it.</param>
/// <param name="Month">Every entry of the day's month, summed.</param>
/// <param name="Models">The busiest models, capped at three.</param>
public sealed record WorkBuddyUsageSummary(WorkBuddyUsagePeriod Today, WorkBuddyUsagePeriod Month, IReadOnlyList<WorkBuddyUsageModel> Models);

/// <param name="Calls">Model calls in the period.</param>
/// <param name="Tokens">Input and output tokens together, as the tool totals them.</param>
/// <param name="Credit">The tool's own credit total for the period.</param>
public sealed record WorkBuddyUsagePeriod(long Calls, long Tokens, double Credit);

/// <param name="Name">The model's name as the tool wrote it — a name, not a path.</param>
/// <param name="Calls">Calls made to the model.</param>
/// <param name="Tokens">Input and output tokens together.</param>
/// <param name="Credit">The tool's own credit total for the model.</param>
public sealed record WorkBuddyUsageModel(string Name, long Calls, long Tokens, double Credit);
