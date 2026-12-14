using ClefScope.Core;

namespace ClefScope.Core.Tests;

public class CatalogAndModelTests
{
    private const string Line = """{"@t":"2026-11-03T00:00:00Z","@mt":"a"}""";

    [Fact]
    public void Catalog_reuses_parsed_file_until_it_changes()
    {
        using var dir = new TempDir();
        var path = dir.Write("app.clef", Line + "\n");
        var catalog = new LogCatalog(new PathGuard(dir.Path), 1_048_576);

        var first = catalog.Get("app.clef");
        Assert.Same(first, catalog.Get("app.clef"));

        File.AppendAllText(path, Line + "\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        var reloaded = catalog.Get("app.clef");

        Assert.NotSame(first, reloaded);
        Assert.Equal(2, reloaded.Events.Count);
    }

    [Fact]
    public void Catalog_applies_the_path_guard()
    {
        using var dir = new TempDir();
        var catalog = new LogCatalog(new PathGuard(dir.Path), 1_048_576);

        Assert.Throws<UnauthorizedAccessException>(() => catalog.Get("../x.clef"));
    }

    [Fact]
    public void Events_without_timestamp_are_counted_and_never_match_time_filters()
    {
        using var dir = new TempDir();
        var file = LogFile.Load(dir.Write("app.json", """{"LogLevel":"Warning","Category":"C","Message":"no time"}""" + "\n"), 1_048_576);

        var summary = LogQueries.Summarize(file, "app.json");
        Assert.Equal(1, summary.EventsWithoutTimestamp);
        Assert.Null(summary.From);
        Assert.Equal(0, LogQueries.Search(file, new EventFilter { From = DateTimeOffset.UnixEpoch }, 10, 0, false).TotalMatches);
    }

    [Fact]
    public void Pseudo_properties_are_available_for_filters()
    {
        var e = new LogEvent(1, LogFormat.Clef, null, EventLevel.Error, "Src", null, "m", null, "tr", "sp",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Custom"] = "x" });

        Assert.Equal("Error", e.GetValue("level"));
        Assert.Equal("Src", e.GetValue("SourceContext"));
        Assert.Equal("Src", e.GetValue("Category"));
        Assert.Equal("tr", e.GetValue("TraceId"));
        Assert.Equal("sp", e.GetValue("spanid"));
        Assert.Equal("x", e.GetValue("custom"));
        Assert.Null(e.GetValue("missing"));
    }

    [Fact]
    public void Unknown_or_empty_level_names_are_rejected()
    {
        Assert.False(EventLevels.TryParse(null, out _));
        Assert.False(EventLevels.TryParse("  ", out _));
        var ex = Assert.Throws<ArgumentException>(() => EventLevels.ParseOrThrow("loud"));
        Assert.Contains("Unknown level", ex.Message);
    }

    [Fact]
    public void Long_values_are_shortened()
    {
        var longValue = new string('a', 5_000);
        var line = $$"""{"@t":"2026-11-03T00:00:00Z","@mt":"{V}","V":"{{longValue}}"}""";

        Assert.True(LogLineParser.TryParse(line, 1, out var e));
        Assert.Equal(2_001, e!.Properties["V"].Length);

        using var dir = new TempDir();
        var file = LogFile.Load(dir.Write("a.clef", line + "\n"), 1_048_576);
        var view = LogQueries.Search(file, new EventFilter(), 1, 0, false).Events.Single();
        Assert.Equal(401, view.Message.Length);
    }

    [Fact]
    public void Long_stack_traces_are_shortened_in_results()
    {
        var stack = "System.Exception: x" + string.Concat(Enumerable.Range(0, 10).Select(i => $"\\n   at F{i}()"));
        var line = $$"""{"@t":"2026-11-03T00:00:00Z","@mt":"e","@l":"Error","@x":"{{stack}}"}""";
        using var dir = new TempDir();
        var file = LogFile.Load(dir.Write("a.clef", line + "\n"), 1_048_576);

        var view = LogQueries.Search(file, new EventFilter(), 1, 0, false).Events.Single();

        Assert.Equal(5, view.Exception!.Split('\n').Length);
        Assert.EndsWith("7 more lines", view.Exception);
    }
}
