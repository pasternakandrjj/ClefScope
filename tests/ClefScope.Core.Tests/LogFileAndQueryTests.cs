using ClefScope.Core;

namespace ClefScope.Core.Tests;

public class LogFileAndQueryTests
{
    private const string Sample = """
        {"@t":"2026-11-03T00:00:01Z","@mt":"Request finished {RequestPath} - {StatusCode}","RequestPath":"/a","StatusCode":200,"SourceContext":"Web"}
        not a json line
        {"@t":"2026-11-03T00:00:02Z","@mt":"Request finished {RequestPath} - {StatusCode}","@l":"Error","RequestPath":"/b","StatusCode":500,"@tr":"t1","SourceContext":"Web","@x":"System.InvalidOperationException: pool\n   at Db.Open() in /db.cs:line 1"}

        {"@t":"2026-11-03T00:00:03Z","@mt":"Request finished {RequestPath} - {StatusCode}","@l":"Error","RequestPath":"/b","StatusCode":500,"@tr":"t2","SourceContext":"Web","@x":"System.InvalidOperationException: pool\n   at Db.Open() in /db.cs:line 1"}
        {"@t":"2026-11-03T00:01:00Z","@mt":"Cache miss {Key}","@l":"Debug","Key":"k","@tr":"t1","SourceContext":"Cache"}
        """;

    private static LogFile Load(TempDir dir) => LogFile.Load(dir.Write("app.clef", Sample), 1_048_576);

    [Fact]
    public void Load_counts_lines_and_unparsed_lines()
    {
        using var dir = new TempDir();
        var file = Load(dir);

        Assert.Equal(6, file.TotalLines);
        Assert.Equal(4, file.Events.Count);
        Assert.Equal(1, file.UnparsedLines);
        Assert.Equal([2L], file.UnparsedSample);
    }

    [Fact]
    public void Load_rejects_files_over_the_limit()
    {
        using var dir = new TempDir();
        var path = dir.Write("big.clef", new string('x', 2_000));

        var ex = Assert.Throws<InvalidOperationException>(() => LogFile.Load(path, 1_000));
        Assert.Contains("limit", ex.Message);
    }

    [Fact]
    public void Summary_reports_levels_range_and_busiest_error_minute()
    {
        using var dir = new TempDir();
        var summary = LogQueries.Summarize(Load(dir), "app.clef");

        Assert.Equal(4, summary.Events);
        Assert.Equal(2, summary.Levels["Error"]);
        Assert.Equal(new DateTimeOffset(2026, 11, 3, 0, 0, 1, TimeSpan.Zero), summary.From);
        Assert.Equal(new DateTimeOffset(2026, 11, 3, 0, 1, 0, TimeSpan.Zero), summary.To);
        Assert.Equal(new MinuteCount(new DateTimeOffset(2026, 11, 3, 0, 0, 0, TimeSpan.Zero), 2), summary.BusiestErrorMinutes.Single());
        Assert.Equal("Web", summary.TopSources[0].Value);
        Assert.Contains(summary.PropertyNames, p => p.Value == "StatusCode");
    }

    [Fact]
    public void Search_filters_and_pages()
    {
        using var dir = new TempDir();
        var file = Load(dir);
        var filter = new EventFilter { Properties = new Dictionary<string, string> { ["StatusCode"] = "500" } };

        var page = LogQueries.Search(file, filter, limit: 1, offset: 0, includeProperties: false);

        Assert.Equal(2, page.TotalMatches);
        Assert.Equal(1, page.Returned);
        Assert.Contains("offset=1", page.Hint);
        Assert.Null(page.Events[0].Properties);
        Assert.StartsWith("System.InvalidOperationException: pool", page.Events[0].Exception);
    }

    [Fact]
    public void Search_by_text_level_time_and_trace()
    {
        using var dir = new TempDir();
        var file = Load(dir);

        Assert.Equal(2, LogQueries.Search(file, new EventFilter { Text = "POOL" }, 50, 0, false).TotalMatches);
        Assert.Equal(1, LogQueries.Search(file, new EventFilter { MinLevel = EventLevel.Information, To = new DateTimeOffset(2026, 11, 3, 0, 0, 1, TimeSpan.Zero) }, 50, 0, false).TotalMatches);
        Assert.Equal(2, LogQueries.Search(file, new EventFilter { TraceId = "T1" }, 50, 0, false).TotalMatches);
        Assert.Equal(1, LogQueries.Search(file, new EventFilter { Properties = new Dictionary<string, string> { ["Source"] = "cache" } }, 50, 0, false).TotalMatches);
    }

    [Fact]
    public void Errors_are_grouped_and_group_id_filters_search()
    {
        using var dir = new TempDir();
        var file = Load(dir);

        var groups = LogQueries.GroupErrors(file, new EventFilter { MinLevel = EventLevel.Error }, 10);
        var group = Assert.Single(groups.Groups);
        Assert.Equal(2, group.Count);
        Assert.Equal(2, group.DistinctTraces);
        Assert.Equal("Db.Open()", group.TopFrame);

        var events = LogQueries.Search(file, new EventFilter { ErrorGroup = group.Id }, 50, 0, false);
        Assert.Equal(2, events.TotalMatches);
    }

    [Fact]
    public void Exception_groups_come_before_message_groups_and_can_be_filtered()
    {
        using var dir = new TempDir();
        var path = dir.Write("mixed.clef", string.Join('\n',
            """{"@t":"2026-11-03T00:00:01Z","@mt":"Request failed {Code}","@l":"Error","Code":500}""",
            """{"@t":"2026-11-03T00:00:02Z","@mt":"Request failed {Code}","@l":"Error","Code":500}""",
            """{"@t":"2026-11-03T00:00:03Z","@mt":"Request failed {Code}","@l":"Error","Code":500}""",
            """{"@t":"2026-11-03T00:00:04Z","@mt":"Boom","@l":"Error","@x":"System.Exception: boom\n   at App.Run()"}""") + "\n");
        var file = LogFile.Load(path, 1_048_576);
        var errors = new EventFilter { MinLevel = EventLevel.Error };

        var all = LogQueries.GroupErrors(file, errors, 10).Groups;
        Assert.Equal([LogQueries.ExceptionKind, LogQueries.MessageKind], all.Select(g => g.Kind));
        Assert.Equal(3, all[1].Count);

        var onlyExceptions = LogQueries.GroupErrors(file, errors, 10, exceptionsOnly: true);
        Assert.Equal(1, onlyExceptions.MatchingEvents);
        Assert.Equal("System.Exception", Assert.Single(onlyExceptions.Groups).ExceptionType);
    }

    [Fact]
    public void Timeline_by_trace_and_by_window()
    {
        using var dir = new TempDir();
        var file = Load(dir);

        var trace = LogQueries.TraceTimeline(file, "t1", 100);
        Assert.Equal([3L, 6L], trace.Events.Select(e => e.Line));
        Assert.NotNull(trace.Events[0].Properties);

        var window = LogQueries.AroundTime(file, new DateTimeOffset(2026, 11, 3, 0, 0, 2, TimeSpan.Zero), TimeSpan.FromSeconds(1), EventLevel.Error, 100);
        Assert.Equal(2, window.TotalMatches);
    }

    [Fact]
    public void Top_values_counts_property_values()
    {
        using var dir = new TempDir();
        var result = LogQueries.TopValues(Load(dir), "RequestPath", new EventFilter(), 10);

        Assert.Equal(3, result.EventsWithProperty);
        Assert.Equal(new ValueCount("/b", 2, 0.6667), result.Values[0]);
    }
}
