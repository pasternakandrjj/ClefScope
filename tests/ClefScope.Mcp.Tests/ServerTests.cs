using System.Text.Json;
using ClefScope.Generator;
using ModelContextProtocol.Protocol;

namespace ClefScope.Mcp.Tests;

public class ServerTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private const string Log = "logs/booknook.clef";

    private async Task<(bool IsError, string Text)> Call(string tool, Dictionary<string, object?> args)
    {
        var result = await server.Client.CallToolAsync(tool, args);
        var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        return (result.IsError == true, text);
    }

    private async Task<JsonElement> CallOk(string tool, Dictionary<string, object?> args)
    {
        var (isError, text) = await Call(tool, args);
        Assert.False(isError, text);
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public async Task Lists_the_five_read_only_tools()
    {
        var tools = await server.Client.ListToolsAsync();

        Assert.Equal(
            new[] { "group_errors", "open_log", "search_events", "top_values", "trace_timeline" },
            tools.Select(t => t.Name).Order());
        Assert.All(tools, t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint));
    }

    [Fact]
    public async Task Open_log_returns_overview()
    {
        var summary = await CallOk("open_log", new() { ["path"] = Log });

        Assert.True(summary.GetProperty("events").GetInt32() > 19_000);
        Assert.Equal(0, summary.GetProperty("unparsedLines").GetInt32());
        Assert.True(summary.GetProperty("levels").GetProperty("Error").GetInt32() > 0);
    }

    [Fact]
    public async Task Investigation_flow_finds_the_bad_deploy()
    {
        var groups = await CallOk("group_errors", new() { ["path"] = Log, ["from"] = Incidents.DeployAt.ToString("O") });
        var nullRef = groups.GetProperty("groups").EnumerateArray()
            .Single(g => g.GetProperty("exceptionType").GetString() == Incidents.NullRefType);

        var events = await CallOk("search_events", new()
        {
            ["path"] = Log,
            ["errorGroup"] = nullRef.GetProperty("id").GetString(),
            ["limit"] = 1,
        });
        var traceId = events.GetProperty("events")[0].GetProperty("traceId").GetString();

        var timeline = await CallOk("trace_timeline", new() { ["path"] = Log, ["traceId"] = traceId });
        var messages = timeline.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("message").GetString()).ToList();
        Assert.Contains(messages, m => m!.Contains("/renew") && m.Contains("500"));

        var versions = await CallOk("top_values", new()
        {
            ["path"] = Log,
            ["property"] = "Version",
        });
        Assert.Equal(2, versions.GetProperty("values").GetArrayLength());
    }

    [Fact]
    public async Task Results_are_not_unicode_escaped()
    {
        var (isError, text) = await Call("group_errors", new() { ["path"] = Log, ["top"] = 3 });

        Assert.False(isError, text);
        Assert.DoesNotContain("\\u0022", text);
        Assert.DoesNotContain("\\u003C", text);
        Assert.Contains("\"kind\":\"exception\"", text);
    }

    [Fact]
    public async Task Window_mode_returns_events_around_a_moment()
    {
        var timeline = await CallOk("trace_timeline", new()
        {
            ["path"] = Log,
            ["around"] = Incidents.ExportJobStart.ToString("O"),
            ["windowSeconds"] = 5,
        });

        Assert.Equal("window", timeline.GetProperty("mode").GetString());
        Assert.Contains(timeline.GetProperty("events").EnumerateArray(),
            e => e.GetProperty("message").GetString()!.Contains(Incidents.ExportJobName));
    }

    [Theory]
    [InlineData("../secret.clef")]
    [InlineData("logs/../../secret.clef")]
    public async Task Paths_outside_root_are_refused(string path)
    {
        var (isError, text) = await Call("open_log", new() { ["path"] = path });

        Assert.True(isError);
        Assert.Contains("outside the log root", text);
        Assert.DoesNotContain("secret\"", text);
    }

    [Fact]
    public async Task Absolute_path_outside_root_is_refused()
    {
        var (isError, text) = await Call("open_log", new() { ["path"] = Path.Combine(server.Outside, "secret.clef") });

        Assert.True(isError);
        Assert.Contains("outside the log root", text);
    }

    [Fact]
    public async Task File_over_size_limit_is_refused()
    {
        var (isError, text) = await Call("open_log", new() { ["path"] = "logs/big.clef" });

        Assert.True(isError);
        Assert.Contains("limit", text);
    }

    [Theory]
    [InlineData("minLevel", "loud", "Unknown level")]
    [InlineData("from", "yesterday", "not an ISO 8601 time")]
    public async Task Bad_arguments_give_clear_errors(string name, string value, string expected)
    {
        var (isError, text) = await Call("search_events", new() { ["path"] = Log, [name] = value });

        Assert.True(isError);
        Assert.True(text.Contains(expected), text);
    }

    [Fact]
    public async Task Bad_property_filter_and_missing_timeline_target_give_clear_errors()
    {
        var (isError, text) = await Call("search_events", new() { ["path"] = Log, ["properties"] = new[] { "NoEquals" } });
        Assert.True(isError);
        Assert.Contains("Name=Value", text);

        (isError, text) = await Call("trace_timeline", new() { ["path"] = Log });
        Assert.True(isError);
        Assert.Contains("traceId", text);
    }
}
