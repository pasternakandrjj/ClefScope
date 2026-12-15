using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using ClefScope.Core;
using ClefScope.Generator;

BenchmarkSwitcher.FromAssembly(typeof(LoadBenchmarks).Assembly).Run(args);

/// <summary>The sample log used by every benchmark: about 100,000 events (~40 MB), seed 42, written once.</summary>
internal static class Sample
{
    public static string PathFor(OutputFormat format)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"clefscope-bench-100k-42.{format.ToString().ToLowerInvariant()}");
        if (!File.Exists(path)) SyntheticLog.Write(new GeneratorOptions(path, 100_000, 42, format));
        return path;
    }
}

/// <summary>Reading and indexing a whole file: what the first tool call on a file pays. Later calls use the cache.</summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 2, iterationCount: 8)]
public class LoadBenchmarks
{
    private string _path = "";

    [Params(OutputFormat.Clef, OutputFormat.Mel)]
    public OutputFormat Format { get; set; }

    [GlobalSetup]
    public void Setup() => _path = Sample.PathFor(Format);

    [Benchmark(Description = "Load and parse ~100k events")]
    public int Load() => LogFile.Load(_path, long.MaxValue).Events.Count;
}

/// <summary>One tool call on a file that is already loaded: the cost the agent pays per question.</summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 10)]
public class ToolBenchmarks
{
    private LogFile _file = null!;
    private string _traceId = "";

    [GlobalSetup]
    public void Setup()
    {
        _file = LogFile.Load(Sample.PathFor(OutputFormat.Clef), long.MaxValue);
        _traceId = _file.Events.First(e => e.Exception?.Contains("NullReferenceException", StringComparison.Ordinal) == true && e.TraceId is not null).TraceId!;
    }

    [Benchmark(Description = "open_log (summary)")]
    public object OpenLog() => LogQueries.Summarize(_file, "booknook.clef");

    [Benchmark(Description = "group_errors (Error and above)")]
    public object GroupErrors() => LogQueries.GroupErrors(_file, new EventFilter { MinLevel = EventLevel.Error }, top: 20);

    [Benchmark(Description = "search_events (text \"renew\", Warning+)")]
    public object Search() => LogQueries.Search(_file, new EventFilter { MinLevel = EventLevel.Warning, Text = "renew" }, limit: 50, offset: 0, includeProperties: false);

    [Benchmark(Description = "trace_timeline (one trace id)")]
    public object Timeline() => LogQueries.TraceTimeline(_file, _traceId, limit: 200);

    [Benchmark(Description = "top_values (RequestPath of errors)")]
    public object TopValues() => LogQueries.TopValues(_file, "RequestPath", new EventFilter { MinLevel = EventLevel.Error }, top: 10);
}
