using ClefScope.Core;
using ClefScope.Generator;

namespace ClefScope.Core.Tests;

/// <summary>Checks that the synthetic log is reproducible and that the planted incidents can be found with the queries.</summary>
public class GeneratorScenarioTests
{
    private static byte[] Render(int events, int seed, OutputFormat format)
    {
        using var stream = new MemoryStream();
        SyntheticLog.Write(SyntheticLog.Generate(events, seed), format, stream);
        return stream.ToArray();
    }

    private static LogFile LoadGenerated(TempDir dir, OutputFormat format, int events = 20_000)
    {
        var path = System.IO.Path.Combine(dir.Path, "gen.log");
        File.WriteAllBytes(path, Render(events, 42, format));
        return LogFile.Load(path, 200 * 1_048_576L);
    }

    [Fact]
    public void Same_seed_gives_identical_bytes()
    {
        Assert.Equal(Render(5_000, 7, OutputFormat.Clef), Render(5_000, 7, OutputFormat.Clef));
        Assert.NotEqual(Render(5_000, 7, OutputFormat.Clef), Render(5_000, 8, OutputFormat.Clef));
    }

    [Theory]
    [InlineData(OutputFormat.Clef)]
    [InlineData(OutputFormat.Mel)]
    public void Every_line_parses(OutputFormat format)
    {
        using var dir = new TempDir();
        var file = LoadGenerated(dir, format);

        Assert.Equal(0, file.UnparsedLines);
        Assert.True(file.Events.Count > 19_000);
        Assert.All(file.Events.Where(e => e.Source == "Microsoft.AspNetCore.Hosting.Diagnostics"), e => Assert.NotNull(e.TraceId));
    }

    [Fact]
    public void Both_formats_give_the_same_error_groups()
    {
        using var dir = new TempDir();
        var errors = new EventFilter { MinLevel = EventLevel.Error };
        var clef = LogQueries.GroupErrors(LoadGenerated(dir, OutputFormat.Clef), errors, 20);
        var mel = LogQueries.GroupErrors(LoadGenerated(dir, OutputFormat.Mel), errors, 20);

        Assert.Equal(clef.Groups.Select(g => (g.Id, g.Count)), mel.Groups.Select(g => (g.Id, g.Count)));
    }

    [Fact]
    public void Planted_incidents_are_in_the_top_error_groups()
    {
        using var dir = new TempDir();
        var file = LoadGenerated(dir, OutputFormat.Clef, 100_000);
        var groups = LogQueries.GroupErrors(file, new EventFilter { MinLevel = EventLevel.Error }, 5).Groups;

        // The red herring is the biggest exception group, listed first...
        Assert.Equal(Incidents.CoverTimeoutType, groups[0].ExceptionType);
        Assert.Equal(LogQueries.ExceptionKind, groups[0].Kind);

        // ...and both real incidents still show up among the top groups, starting at the planted times.
        var pool = Assert.Single(groups, g => g.ExceptionType == Incidents.PoolExceptionType && g.TopFrame!.Contains("ConnectionFactory"));
        Assert.InRange(pool.FirstSeen!.Value, Incidents.PoolOutageStart, Incidents.PoolOutageStart.AddMinutes(1));
        Assert.True(pool.LastSeen < Incidents.PoolOutageEnd.AddMinutes(1));

        var nullRef = Assert.Single(groups, g => g.ExceptionType == Incidents.NullRefType);
        Assert.Equal(Incidents.NullRefFrame, nullRef.TopFrame);
        Assert.True(nullRef.FirstSeen >= Incidents.DeployAt);
    }

    [Fact]
    public void Deploy_and_export_job_are_visible_as_properties()
    {
        using var dir = new TempDir();
        var file = LoadGenerated(dir, OutputFormat.Clef);

        var versions = LogQueries.TopValues(file, "Version", new EventFilter(), 10).Values.Select(v => v.Value);
        Assert.Equal(new[] { Incidents.BadVersion, Incidents.OldVersion }.Order(), versions.Order());

        var jobs = LogQueries.Search(file, new EventFilter { Properties = new Dictionary<string, string> { ["JobName"] = Incidents.ExportJobName } }, 10, 0, false);
        Assert.Equal(Incidents.ExportJobStart, jobs.Events[0].Time);
    }
}
