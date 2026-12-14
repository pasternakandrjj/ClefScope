using System.ComponentModel;
using System.Globalization;
using ClefScope.Core;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ClefScope.Mcp;

/// <summary>Read-only tools for investigating structured logs (Serilog CLEF and Microsoft.Extensions.Logging JSON).</summary>
[McpServerToolType]
public sealed class LogTools(LogCatalog catalog)
{
    [McpServerTool(Name = "open_log", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Start here. Loads a structured log file (Serilog CLEF or Microsoft.Extensions.Logging JSON lines) and returns an overview: " +
                 "event count, time range, counts per level, top sources, the minutes with the most errors and the property names you can filter on.")]
    public LogSummary OpenLog(
        [Description("Path of the log file, relative to the configured log root.")] string path)
        => Run(() => LogQueries.Summarize(catalog.Get(path), path));

    [McpServerTool(Name = "search_events", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Finds events that match all given filters, oldest first, with paging. Use it to read the actual events behind a count.")]
    public SearchResult SearchEvents(
        [Description("Path of the log file, relative to the log root.")] string path,
        [Description("Minimum level: Verbose, Debug, Information, Warning, Error or Fatal.")] string? minLevel = null,
        [Description("Only events at or after this time (ISO 8601, e.g. 2026-11-03T02:10:00Z).")] string? from = null,
        [Description("Only events at or before this time (ISO 8601).")] string? to = null,
        [Description("Case-insensitive text to find in the rendered message or the exception.")] string? text = null,
        [Description("Exact property filters as Name=Value, e.g. StatusCode=500 or Source=BookNook.Data.Db.")] string[]? properties = null,
        [Description("Only events with this trace id.")] string? traceId = null,
        [Description("Only events of this error group id (from group_errors).")] string? errorGroup = null,
        [Description("Maximum events to return (1-500).")] int limit = 50,
        [Description("Number of matching events to skip, for paging.")] int offset = 0,
        [Description("Include all event properties in the result.")] bool includeProperties = false)
        => Run(() => LogQueries.Search(
            catalog.Get(path),
            BuildFilter(minLevel, from, to, text, properties, traceId, errorGroup),
            limit, offset, includeProperties));

    [McpServerTool(Name = "group_errors", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Groups errors by fingerprint (exception type + normalized message + top application stack frame) and returns the largest groups " +
                 "with count, first/last seen and number of distinct traces. Groups with an exception (kind 'exception') come first, then plain " +
                 "error messages such as failed-request logs (kind 'message'). The most frequent group is not always the cause: compare first-seen times.")]
    public ErrorGroupsResult GroupErrors(
        [Description("Path of the log file, relative to the log root.")] string path,
        [Description("Minimum level to group (default Error).")] string minLevel = "Error",
        [Description("Only events at or after this time (ISO 8601).")] string? from = null,
        [Description("Only events at or before this time (ISO 8601).")] string? to = null,
        [Description("Exact property filters as Name=Value.")] string[]? properties = null,
        [Description("Maximum groups to return (1-100).")] int top = 10,
        [Description("Only group events that carry an exception.")] bool exceptionsOnly = false)
        => Run(() => LogQueries.GroupErrors(
            catalog.Get(path),
            BuildFilter(minLevel, from, to, null, properties, null, null),
            top,
            exceptionsOnly));

    [McpServerTool(Name = "trace_timeline", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Shows events in time order, either for one trace id (one request end to end) or for a time window around a moment.")]
    public TimelineResult TraceTimeline(
        [Description("Path of the log file, relative to the log root.")] string path,
        [Description("Trace id to follow. Give either this or 'around'.")] string? traceId = null,
        [Description("Moment to look around (ISO 8601). Give either this or 'traceId'.")] string? around = null,
        [Description("Seconds before and after 'around' (1-3600).")] int windowSeconds = 30,
        [Description("Minimum level for the window mode (e.g. Warning to skip routine events).")] string? minLevel = null,
        [Description("Maximum events to return (1-500).")] int limit = 100)
        => Run(() =>
        {
            var file = catalog.Get(path);
            if (!string.IsNullOrWhiteSpace(traceId))
            {
                return LogQueries.TraceTimeline(file, traceId, limit);
            }

            if (ParseTime(around, nameof(around)) is { } at)
            {
                var window = TimeSpan.FromSeconds(Math.Clamp(windowSeconds, 1, 3600));
                return LogQueries.AroundTime(file, at, window, ParseLevel(minLevel), limit);
            }

            throw new ArgumentException("Give either 'traceId' or 'around'.");
        });

    [McpServerTool(Name = "top_values", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Counts the most common values of one property among matching events, e.g. RequestPath among errors, " +
                 "or Version, StatusCode, Source. Use it to see where problems concentrate.")]
    public TopValuesResult TopValues(
        [Description("Path of the log file, relative to the log root.")] string path,
        [Description("Property to count. Also accepts Level, Source and TraceId.")] string property,
        [Description("Minimum level of events to count.")] string? minLevel = null,
        [Description("Only events at or after this time (ISO 8601).")] string? from = null,
        [Description("Only events at or before this time (ISO 8601).")] string? to = null,
        [Description("Exact property filters as Name=Value.")] string[]? properties = null,
        [Description("Maximum values to return (1-100).")] int top = 10)
        => Run(() => LogQueries.TopValues(
            catalog.Get(path),
            property,
            BuildFilter(minLevel, from, to, null, properties, null, null),
            top));

    private static EventFilter BuildFilter(string? minLevel, string? from, string? to, string? text,
        string[]? properties, string? traceId, string? errorGroup)
    {
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in properties ?? [])
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0)
            {
                throw new ArgumentException($"Property filter '{pair}' must look like Name=Value.");
            }

            props[pair[..eq].Trim()] = pair[(eq + 1)..].Trim();
        }

        return new EventFilter
        {
            MinLevel = ParseLevel(minLevel),
            From = ParseTime(from, nameof(from)),
            To = ParseTime(to, nameof(to)),
            Text = text,
            TraceId = traceId,
            ErrorGroup = errorGroup,
            Properties = props,
        };
    }

    private static EventLevel? ParseLevel(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : EventLevels.ParseOrThrow(value);

    private static DateTimeOffset? ParseTime(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t)
            ? t
            : throw new ArgumentException($"'{name}' value '{value}' is not an ISO 8601 time.");
    }

    /// <summary>Turns expected failures into tool errors with a clear message for the model.</summary>
    private static T Run<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or FileNotFoundException
                                       or DirectoryNotFoundException or InvalidOperationException or IOException)
        {
            throw new McpException(ex.Message, ex);
        }
    }
}
