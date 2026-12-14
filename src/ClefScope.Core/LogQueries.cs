namespace ClefScope.Core;

/// <summary>Filter shared by the query tools. Every condition is optional; all given conditions must match.</summary>
public sealed record EventFilter
{
    public EventLevel? MinLevel { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    public string? Text { get; init; }
    public string? TraceId { get; init; }
    public string? ErrorGroup { get; init; }
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();

    public bool Matches(LogEvent e)
    {
        if (MinLevel is { } min && e.Level < min) { return false; }
        if (From is { } from && (e.Timestamp is null || e.Timestamp < from)) { return false; }
        if (To is { } to && (e.Timestamp is null || e.Timestamp > to)) { return false; }
        if (TraceId is { Length: > 0 } trace && !string.Equals(e.TraceId, trace, StringComparison.OrdinalIgnoreCase)) { return false; }

        foreach (var (name, expected) in Properties)
        {
            if (!string.Equals(e.GetValue(name), expected, StringComparison.OrdinalIgnoreCase)) { return false; }
        }

        if (Text is { Length: > 0 } text &&
            !e.Message.Contains(text, StringComparison.OrdinalIgnoreCase) &&
            !(e.Exception?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return false;
        }

        if (ErrorGroup is { Length: > 0 } group &&
            !string.Equals(ErrorFingerprint.From(e).Id, group, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }
}

public sealed record ValueCount(string Value, int Count, double Share);

public sealed record MinuteCount(DateTimeOffset Minute, int Count);

public sealed record LogSummary(
    string File,
    double SizeMb,
    long TotalLines,
    int Events,
    long UnparsedLines,
    IReadOnlyList<long> UnparsedLineSample,
    IReadOnlyDictionary<string, int> Formats,
    DateTimeOffset? From,
    DateTimeOffset? To,
    int EventsWithoutTimestamp,
    IReadOnlyDictionary<string, int> Levels,
    IReadOnlyList<ValueCount> TopSources,
    IReadOnlyList<MinuteCount> BusiestErrorMinutes,
    IReadOnlyList<ValueCount> PropertyNames);

public sealed record EventView(
    long Line,
    DateTimeOffset? Time,
    string Level,
    string? Source,
    string Message,
    string? TraceId,
    string? Exception,
    IReadOnlyDictionary<string, string>? Properties);

public sealed record SearchResult(int TotalMatches, int Skipped, int Returned, string? Hint, IReadOnlyList<EventView> Events);

public sealed record ErrorGroup(
    string Id,
    string Kind,
    string? ExceptionType,
    string Message,
    string? TopFrame,
    string HighestLevel,
    int Count,
    DateTimeOffset? FirstSeen,
    DateTimeOffset? LastSeen,
    int DistinctTraces,
    string? TopSource,
    long SampleLine,
    string SampleMessage);

public sealed record ErrorGroupsResult(int MatchingEvents, int TotalGroups, IReadOnlyList<ErrorGroup> Groups);

public sealed record TimelineResult(string Mode, int TotalMatches, int Returned, string? Hint, IReadOnlyList<EventView> Events);

public sealed record TopValuesResult(string Property, int MatchingEvents, int EventsWithProperty, IReadOnlyList<ValueCount> Values);

public static class LogQueries
{
    public const int MaxLimit = 500;
    private const int MaxMessageLength = 400;
    private const int ExceptionFrames = 3;

    public static LogSummary Summarize(LogFile file, string displayPath)
    {
        var events = file.Events;
        var withTime = events.Where(e => e.Timestamp is not null).Select(e => e.Timestamp!.Value).ToList();

        var levels = Enum.GetValues<EventLevel>()
            .ToDictionary(l => l.ToString(), l => events.Count(e => e.Level == l))
            .Where(kv => kv.Value > 0)
            .ToDictionary();

        var busiest = events
            .Where(e => e.Level >= EventLevel.Error && e.Timestamp is not null)
            .GroupBy(e => TruncateToMinute(e.Timestamp!.Value))
            .Select(g => new MinuteCount(g.Key, g.Count()))
            .OrderByDescending(m => m.Count).ThenBy(m => m.Minute)
            .Take(3)
            .ToList();

        var propertyNames = events.SelectMany(e => e.Properties.Keys)
            .GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Count: g.Count()))
            .OrderByDescending(x => x.Count).ThenBy(x => x.Name, StringComparer.Ordinal)
            .Take(30)
            .Select(x => new ValueCount(x.Name, x.Count, Share(x.Count, events.Count)))
            .ToList();

        return new LogSummary(
            displayPath,
            Math.Round(file.SizeBytes / 1_048_576.0, 2),
            file.TotalLines,
            events.Count,
            file.UnparsedLines,
            file.UnparsedSample,
            events.GroupBy(e => e.Format).ToDictionary(g => g.Key.ToString(), g => g.Count()),
            withTime.Count > 0 ? withTime.Min() : null,
            withTime.Count > 0 ? withTime.Max() : null,
            events.Count - withTime.Count,
            levels,
            CountValues(events.Select(e => e.Source), events.Count, 5),
            busiest,
            propertyNames);
    }

    public static SearchResult Search(LogFile file, EventFilter filter, int limit, int offset, bool includeProperties)
    {
        limit = Math.Clamp(limit, 1, MaxLimit);
        offset = Math.Max(0, offset);

        var matches = file.Events.Where(filter.Matches).ToList();
        var page = matches.Skip(offset).Take(limit).Select(e => ToView(e, includeProperties)).ToList();
        var remaining = matches.Count - offset - page.Count;
        var hint = remaining > 0
            ? $"{remaining} more matches. Narrow the filter (level, from/to, text, property) or page with offset={offset + page.Count}."
            : null;
        return new SearchResult(matches.Count, offset, page.Count, hint, page);
    }

    /// <summary>Kind of an error group: events that carry an exception, or plain error log messages (e.g. "request finished - 500").</summary>
    public const string ExceptionKind = "exception";
    public const string MessageKind = "message";

    public static ErrorGroupsResult GroupErrors(LogFile file, EventFilter filter, int top, bool exceptionsOnly = false)
    {
        top = Math.Clamp(top, 1, 100);
        var matches = file.Events
            .Where(e => filter.Matches(e) && (!exceptionsOnly || !string.IsNullOrWhiteSpace(e.Exception)))
            .ToList();
        var groups = matches
            .Select(e => (Event: e, Print: ErrorFingerprint.From(e)))
            .GroupBy(x => x.Print.Id)
            .Select(g =>
            {
                var first = g.First();
                var times = g.Where(x => x.Event.Timestamp is not null).Select(x => x.Event.Timestamp!.Value).ToList();
                return new ErrorGroup(
                    g.Key,
                    g.Any(x => !string.IsNullOrWhiteSpace(x.Event.Exception)) ? ExceptionKind : MessageKind,
                    first.Print.ExceptionType,
                    Truncate(first.Print.NormalizedMessage),
                    first.Print.TopFrame,
                    g.Max(x => x.Event.Level).ToString(),
                    g.Count(),
                    times.Count > 0 ? times.Min() : null,
                    times.Count > 0 ? times.Max() : null,
                    g.Select(x => x.Event.TraceId).Where(t => t is not null).Distinct().Count(),
                    g.GroupBy(x => x.Event.Source).OrderByDescending(s => s.Count()).First().Key,
                    first.Event.Line,
                    Truncate(first.Event.Message));
            })
            .OrderBy(g => g.Kind == ExceptionKind ? 0 : 1).ThenByDescending(g => g.Count).ThenBy(g => g.FirstSeen)
            .ToList();

        return new ErrorGroupsResult(matches.Count, groups.Count, groups.Take(top).ToList());
    }

    public static TimelineResult TraceTimeline(LogFile file, string traceId, int limit)
    {
        limit = Math.Clamp(limit, 1, MaxLimit);
        var matches = file.Events
            .Where(e => string.Equals(e.TraceId, traceId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Timestamp).ThenBy(e => e.Line)
            .ToList();
        return Timeline("trace", matches, limit, includeProperties: true);
    }

    public static TimelineResult AroundTime(LogFile file, DateTimeOffset at, TimeSpan window, EventLevel? minLevel, int limit)
    {
        limit = Math.Clamp(limit, 1, MaxLimit);
        var from = at - window;
        var to = at + window;
        var matches = file.Events
            .Where(e => e.Timestamp is { } t && t >= from && t <= to && (minLevel is null || e.Level >= minLevel))
            .OrderBy(e => e.Timestamp).ThenBy(e => e.Line)
            .ToList();
        return Timeline("window", matches, limit, includeProperties: false);
    }

    public static TopValuesResult TopValues(LogFile file, string property, EventFilter filter, int top)
    {
        top = Math.Clamp(top, 1, 100);
        var matches = file.Events.Where(filter.Matches).ToList();
        var values = matches.Select(e => e.GetValue(property)).Where(v => v is not null).ToList();
        return new TopValuesResult(property, matches.Count, values.Count, CountValues(values, values.Count, top));
    }

    private static TimelineResult Timeline(string mode, List<LogEvent> matches, int limit, bool includeProperties)
    {
        var page = matches.Take(limit).Select(e => ToView(e, includeProperties)).ToList();
        var hint = matches.Count > page.Count
            ? $"{matches.Count - page.Count} more events not shown. Use a smaller window or a higher minLevel."
            : null;
        return new TimelineResult(mode, matches.Count, page.Count, hint, page);
    }

    private static EventView ToView(LogEvent e, bool includeProperties) => new(
        e.Line,
        e.Timestamp,
        e.Level.ToString(),
        e.Source,
        Truncate(e.Message),
        e.TraceId,
        ShortException(e.Exception),
        includeProperties ? e.Properties : null);

    private static List<ValueCount> CountValues(IEnumerable<string?> values, int total, int top) =>
        values.Where(v => v is not null)
            .GroupBy(v => v!, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Value: g.Key, Count: g.Count()))
            .OrderByDescending(x => x.Count).ThenBy(x => x.Value, StringComparer.Ordinal)
            .Take(top)
            .Select(x => new ValueCount(x.Value, x.Count, Share(x.Count, total)))
            .ToList();

    private static double Share(int count, int total) => total == 0 ? 0 : Math.Round((double)count / total, 4);

    private static DateTimeOffset TruncateToMinute(DateTimeOffset t) =>
        new(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, t.Offset);

    private static string Truncate(string text) =>
        text.Length > MaxMessageLength ? text[..MaxMessageLength] + "…" : text;

    /// <summary>First line of the exception plus the first few stack frames.</summary>
    private static string? ShortException(string? exception)
    {
        if (string.IsNullOrWhiteSpace(exception))
        {
            return null;
        }

        var lines = exception.Replace("\r\n", "\n").Split('\n');
        var kept = lines.Take(1 + ExceptionFrames).ToList();
        if (lines.Length > kept.Count)
        {
            kept.Add($"   … {lines.Length - kept.Count} more lines");
        }

        return string.Join('\n', kept);
    }
}
