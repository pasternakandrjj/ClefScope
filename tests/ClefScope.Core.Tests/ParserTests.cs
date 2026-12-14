using ClefScope.Core;

namespace ClefScope.Core.Tests;

public class ParserTests
{
    [Fact]
    public void Clef_event_is_parsed_with_rendered_message()
    {
        const string line = """{"@t":"2026-11-03T02:10:00.5Z","@mt":"Slow query on {Table} took {Elapsed} ms","@l":"Warning","@tr":"abc","@sp":"def","Table":"Loans","Elapsed":1234.5,"SourceContext":"BookNook.Data.Db"}""";

        Assert.True(LogLineParser.TryParse(line, 7, out var e));
        Assert.NotNull(e);
        Assert.Equal(7, e.Line);
        Assert.Equal(LogFormat.Clef, e.Format);
        Assert.Equal(new DateTimeOffset(2026, 11, 3, 2, 10, 0, 500, TimeSpan.Zero), e.Timestamp);
        Assert.Equal(EventLevel.Warning, e.Level);
        Assert.Equal("BookNook.Data.Db", e.Source);
        Assert.Equal("Slow query on Loans took 1234.5 ms", e.Message);
        Assert.Equal("abc", e.TraceId);
        Assert.Equal("def", e.SpanId);
        Assert.Equal("Loans", e.Properties["Table"]);
    }

    [Fact]
    public void Clef_without_level_means_information_and_rendered_message_wins()
    {
        const string line = """{"@t":"2026-11-03T00:00:00Z","@m":"already rendered","@mt":"ignored {X}","X":1}""";

        Assert.True(LogLineParser.TryParse(line, 1, out var e));
        Assert.Equal(EventLevel.Information, e!.Level);
        Assert.Equal("already rendered", e.Message);
    }

    [Fact]
    public void Clef_escaped_at_property_is_unescaped()
    {
        const string line = """{"@t":"2026-11-03T00:00:00Z","@mt":"x","@@Name":"value"}""";

        Assert.True(LogLineParser.TryParse(line, 1, out var e));
        Assert.Equal("value", e!.Properties["@Name"]);
    }

    [Fact]
    public void Clef_exception_keeps_full_stack()
    {
        const string line = """{"@t":"2026-11-03T00:00:00Z","@mt":"boom","@l":"Error","@x":"System.InvalidOperationException: bad\n   at A.B.C() in /src/a.cs:line 1"}""";

        Assert.True(LogLineParser.TryParse(line, 1, out var e));
        Assert.Equal(EventLevel.Error, e!.Level);
        Assert.Contains("at A.B.C()", e.Exception);
    }

    [Fact]
    public void Mel_json_console_event_is_parsed()
    {
        const string line = """{"Timestamp":"2026-11-03T04:31:00.0000000Z","EventId":0,"LogLevel":"Critical","Category":"BookNook.Api","Message":"Renew failed for 42","Exception":"System.NullReferenceException: x","State":{"Message":"Renew failed for 42","LoanId":42,"{OriginalFormat}":"Renew failed for {LoanId}"},"Scopes":[{"Message":"SpanId:s1, TraceId:t1","SpanId":"s1","TraceId":"t1"}]}""";

        Assert.True(LogLineParser.TryParse(line, 3, out var e));
        Assert.Equal(LogFormat.MelJson, e!.Format);
        Assert.Equal(EventLevel.Fatal, e.Level);
        Assert.Equal("BookNook.Api", e.Source);
        Assert.Equal("Renew failed for {LoanId}", e.MessageTemplate);
        Assert.Equal("Renew failed for 42", e.Message);
        Assert.Equal("42", e.Properties["LoanId"]);
        Assert.Equal("t1", e.TraceId);
        Assert.Equal("s1", e.SpanId);
        Assert.False(e.Properties.ContainsKey("TraceId"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain text log line")]
    [InlineData("{not json")]
    [InlineData("""{"some":"other json"}""")]
    [InlineData("[1,2,3]")]
    public void Unsupported_lines_are_rejected(string line)
    {
        Assert.False(LogLineParser.TryParse(line, 1, out var e));
        Assert.Null(e);
    }

    [Theory]
    [InlineData("Hello {Name}", "Hello World")]
    [InlineData("Hello {@Name}", "Hello World")]
    [InlineData("Hello {$Name}", "Hello World")]
    [InlineData("Took {Elapsed:0.00} ms", "Took 1.5 ms")]
    [InlineData("{{literal}} {Name}", "{literal} World")]
    [InlineData("Missing {Other}", "Missing {Other}")]
    [InlineData("Unclosed {Name", "Unclosed {Name")]
    public void Message_template_is_rendered(string template, string expected)
    {
        var props = new Dictionary<string, string> { ["Name"] = "World", ["Elapsed"] = "1.5" };
        Assert.Equal(expected, MessageTemplate.Render(template, props));
    }

    [Theory]
    [InlineData("err", EventLevel.Error)]
    [InlineData("Critical", EventLevel.Fatal)]
    [InlineData("trace", EventLevel.Verbose)]
    [InlineData("WARN", EventLevel.Warning)]
    public void Level_names_are_mapped(string name, EventLevel expected)
    {
        Assert.True(EventLevels.TryParse(name, out var level));
        Assert.Equal(expected, level);
    }
}
