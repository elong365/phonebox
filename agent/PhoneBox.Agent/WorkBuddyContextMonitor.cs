using System.Text;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// FR-10: context window monitoring for WorkBuddy AI sessions. Reads
/// <c>context-usage</c> records from a session's transcript to report
/// how full the context window is, and warns when it approaches the
/// limit. Off by default, gated by <see cref="WorkBuddyConfig.ContextMonitor"/>.
/// </summary>
public static class WorkBuddyContextMonitor
{
    /// <summary>
    /// Default context window size (tokens) when the model's own limit is
    /// not known. 128K is a common default for many modern LLMs.
    /// </summary>
    internal const long DefaultContextWindow = 128 * 1024;

    /// <summary>
    /// Percentage at which a warning is issued.
    /// </summary>
    internal const double WarningThresholdPercent = 80.0;

    /// <summary>
    /// Percentage at which a critical warning is issued.
    /// </summary>
    internal const double CriticalThresholdPercent = 95.0;

    /// <summary>
    /// A snapshot of context usage from a <c>context-usage</c> record.
    /// </summary>
    /// <param name="ContextTokens">Total tokens in the context window right now.</param>
    /// <param name="Timestamp">Unix ms timestamp of the record.</param>
    /// <param name="UsageByCategory">Breakdown by category, or null.</param>
    public sealed record ContextUsage(long ContextTokens, long Timestamp,
        IReadOnlyDictionary<string, long>? UsageByCategory);

    /// <summary>
    /// The monitoring result for one session.
    /// </summary>
    /// <param name="Enabled">The context monitor switch.</param>
    /// <param name="Available">A context-usage record was found.</param>
    /// <param name="ContextTokens">The latest context token count, or null.</param>
    /// <param name="ContextWindow">The context window size used for the calculation.</param>
    /// <param name="Percent">How full the context window is (0-100), or null.</param>
    /// <param name="Warning">A warning text when the context is near the limit, or null.</param>
    public sealed record Result(bool Enabled, bool Available,
        long? ContextTokens, long ContextWindow,
        double? Percent, string? Warning)
    {
        internal static readonly Result Disabled = new(false, false, null, DefaultContextWindow, null, null);
        internal static readonly Result Unavailable = new(true, false, null, DefaultContextWindow, null, null);
    }

    /// <summary>
    /// Read the latest <c>context-usage</c> record from a transcript file.
    /// Only the tail of the file is scanned (up to 64 KB), which is where the
    /// newest records live.
    /// </summary>
    internal static ContextUsage? ReadLatestContextUsage(string path)
    {
        FileInfo info;
        try { info = new FileInfo(path); }
        catch { return null; }
        if (!info.Exists || info.Length == 0) return null;

        var length = info.Length;
        // Read from the tail, same approach as ReadWorkBuddyTranscriptTail
        var take = (int)Math.Min(length, 64 * 1024);
        ContextUsage? latest = null;

        while (true)
        {
            byte[] bytes;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Seek(length - take, SeekOrigin.Begin);
                bytes = new byte[take];
                var read = 0;
                while (read < take)
                {
                    var n = stream.Read(bytes, read, take - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read < take) Array.Resize(ref bytes, read);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return latest; }

            var text = Encoding.UTF8.GetString(bytes);
            var lines = text.Split('\n');
            var start = take < length ? 1 : 0;

            for (var i = lines.Length - 1; i >= start; i--)
            {
                var line = lines[i].Trim();
                if (line.Length == 0) continue;
                JsonDocument? doc = null;
                try { doc = JsonDocument.Parse(line); }
                catch (JsonException) { continue; }
                try
                {
                    var root = doc.RootElement;
                    if (Str(root, "type") != "context-usage") continue;
                    if (!root.TryGetProperty("contextTokens", out var ct) || ct.ValueKind != JsonValueKind.Number
                        || !ct.TryGetInt64(out var tokens) || tokens < 0) continue;
                    var ts = root.TryGetProperty("timestamp", out var tse) && tse.ValueKind == JsonValueKind.Number
                        && tse.TryGetInt64(out var tsVal) && tsVal > 0 ? tsVal : 0L;

                    IReadOnlyDictionary<string, long>? byCategory = null;
                    if (root.TryGetProperty("usageByCategory", out var ubc) && ubc.ValueKind == JsonValueKind.Object)
                    {
                        var dict = new Dictionary<string, long>();
                        foreach (var kv in ubc.EnumerateObject())
                        {
                            if (kv.Value.ValueKind == JsonValueKind.Number && kv.Value.TryGetInt64(out var n) && n >= 0)
                                dict[kv.Name] = n;
                        }
                        if (dict.Count > 0) byCategory = dict;
                    }

                    latest = new ContextUsage(tokens, ts, byCategory);
                    // Found the newest context-usage record; stop scanning.
                    // Since we scan newest-first, the first match is the latest.
                    return latest;
                }
                finally { doc.Dispose(); }
            }

            // If we found nothing and there's more file to read, expand the window.
            if (latest is not null || take >= length) return latest;
            take = (int)Math.Min(length, (long)take * 4);
        }
    }

    /// <summary>
    /// Compute the context window percentage and generate a warning if needed.
    /// </summary>
    internal static (double? Percent, string? Warning) Compute(long contextTokens, long contextWindow)
    {
        if (contextWindow <= 0) return (null, null);
        var pct = (double)contextTokens / contextWindow * 100.0;
        string? warning = null;
        if (pct >= CriticalThresholdPercent)
            warning = $"The context window is {pct:F0}% full — it is critically close to the limit.";
        else if (pct >= WarningThresholdPercent)
            warning = $"The context window is {pct:F0}% full — consider starting a new chat.";
        return (pct, warning);
    }

    /// <summary>Same helper as SessionMonitor uses.</summary>
    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
