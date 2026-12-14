using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClefScope.Core;

namespace ClefScope.Generator;

/// <summary>
/// Ground truth of the incidents planted in the synthetic log. Used by tests; not written to the log.
/// </summary>
public static class Incidents
{
    public static readonly DateTimeOffset Start = new(2026, 11, 3, 0, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan Duration = TimeSpan.FromHours(6);

    /// <summary>Red herring: the cover image service times out all night, but users still get a placeholder (HTTP 200).</summary>
    public const string CoverTimeoutType = "System.Threading.Tasks.TaskCanceledException";

    /// <summary>Incident 1: a report export job holds database connections and exhausts the pool.</summary>
    public const string ExportJobName = "LoanReportExportJob";
    public static readonly DateTimeOffset ExportJobStart = Start.AddHours(2).AddMinutes(8);
    public static readonly DateTimeOffset PoolOutageStart = Start.AddHours(2).AddMinutes(10);
    public static readonly DateTimeOffset PoolOutageEnd = Start.AddHours(2).AddMinutes(25);
    public const string PoolExceptionType = "System.InvalidOperationException";

    /// <summary>Incident 2: version 1.8.3 deployed at 04:30 breaks loan renewals with a NullReferenceException.</summary>
    public const string OldVersion = "1.8.2";
    public const string BadVersion = "1.8.3";
    public static readonly DateTimeOffset DeployAt = Start.AddHours(4).AddMinutes(30);
    public const string RenewPath = "/api/loans/{id}/renew";
    public const string NullRefType = "System.NullReferenceException";
    public const string NullRefFrame = "BookNook.Loans.RenewalPolicy.CalculateDueDate(Loan loan)";
}

internal sealed record GenEvent(
    DateTimeOffset Time,
    EventLevel Level,
    string Source,
    string Template,
    List<KeyValuePair<string, object>> Props,
    string? Exception = null,
    string? TraceId = null,
    string? SpanId = null);

public static class SyntheticLog
{
    private static readonly string[] Endpoints =
    [
        "GET /api/books/{id}",
        "GET /api/books/search",
        "GET /api/books/{id}/cover",
        "POST /api/loans",
        "POST /api/loans/{id}/renew",
        "GET /api/members/{id}/loans",
    ];

    private static readonly int[] EndpointWeights = [30, 20, 18, 10, 8, 14];

    public static int Write(GeneratorOptions options)
    {
        var events = Generate(options.Events, options.Seed);
        var dir = Path.GetDirectoryName(Path.GetFullPath(options.Output));
        if (dir is not null)
        {
            Directory.CreateDirectory(dir);
        }

        using var stream = File.Create(options.Output);
        Write(events, options.Format, stream);
        return events.Count;
    }

    internal static void Write(IReadOnlyList<GenEvent> events, OutputFormat format, Stream stream)
    {
        var writerOptions = new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var newline = "\n"u8.ToArray();
        foreach (var e in events)
        {
            using (var writer = new Utf8JsonWriter(stream, writerOptions))
            {
                if (format == OutputFormat.Clef) { WriteClef(writer, e); }
                else { WriteMel(writer, e); }
            }

            stream.Write(newline);
        }
    }

    internal static List<GenEvent> Generate(int targetEvents, int seed)
    {
        var rng = new Random(seed);
        var events = new List<GenEvent>(targetEvents + 1_000);
        var end = Incidents.Start + Incidents.Duration;

        AddLifecycle(events, rng);

        // Each request writes about 2 events on average; background noise adds the rest.
        var requests = (int)(targetEvents / 2.15);
        var step = Incidents.Duration.TotalMilliseconds / requests;
        for (var i = 0; i < requests; i++)
        {
            var at = Incidents.Start.AddMilliseconds(i * step + rng.NextDouble() * step);
            AddRequest(events, rng, at);
        }

        for (var t = Incidents.Start.AddSeconds(15); t < end; t = t.AddSeconds(30))
        {
            events.Add(new GenEvent(t, EventLevel.Debug, "BookNook.Api.HealthChecks", "Health check {Check} is {Status}",
                [new("Check", "database"), new("Status", "Healthy")]));
        }

        // Stable order by time; ties keep the order in which they were generated.
        return events.Select((e, i) => (e, i)).OrderBy(x => x.e.Time).ThenBy(x => x.i).Select(x => x.e).ToList();
    }

    private static void AddLifecycle(List<GenEvent> events, Random rng)
    {
        events.Add(new GenEvent(Incidents.Start, EventLevel.Information, "BookNook.Api.Program",
            "Application started. Version {Version}, environment {Environment}",
            [new("Version", Incidents.OldVersion), new("Environment", "Production")]));

        // Hourly reminder job: normal background noise.
        for (var h = 0; h < Incidents.Duration.TotalHours; h++)
        {
            var at = Incidents.Start.AddHours(h).AddMinutes(1);
            AddJob(events, at, "OverdueReminderJob", TimeSpan.FromSeconds(20 + rng.Next(40)), rng.Next(20, 90), "Sent {Count} overdue reminders");
        }

        // Incident 1: the export job that exhausts the connection pool.
        AddJob(events, Incidents.ExportJobStart, Incidents.ExportJobName,
            Incidents.PoolOutageEnd - Incidents.ExportJobStart + TimeSpan.FromSeconds(31), 1_284_930, "Exported {Count} loan records");
        events.Add(new GenEvent(Incidents.ExportJobStart.AddSeconds(2), EventLevel.Information, "BookNook.Jobs." + Incidents.ExportJobName,
            "Opening {Connections} parallel database readers for export", [new("Connections", 40)]));

        // Incident 2: the deploy.
        events.Add(new GenEvent(Incidents.DeployAt.AddSeconds(-5), EventLevel.Information, "BookNook.Api.Program",
            "Application is shutting down", []));
        events.Add(new GenEvent(Incidents.DeployAt, EventLevel.Information, "BookNook.Api.Program",
            "Application started. Version {Version}, environment {Environment}",
            [new("Version", Incidents.BadVersion), new("Environment", "Production")]));
    }

    private static void AddJob(List<GenEvent> events, DateTimeOffset at, string job, TimeSpan duration, int count, string resultTemplate)
    {
        var source = "BookNook.Jobs." + job;
        events.Add(new GenEvent(at, EventLevel.Information, source, "Job {JobName} started", [new("JobName", job)]));
        events.Add(new GenEvent(at + duration - TimeSpan.FromMilliseconds(5), EventLevel.Information, source, resultTemplate, [new("Count", count)]));
        events.Add(new GenEvent(at + duration, EventLevel.Information, source, "Job {JobName} finished in {Elapsed} ms",
            [new("JobName", job), new("Elapsed", Math.Round(duration.TotalMilliseconds, 1))]));
    }

    private static void AddRequest(List<GenEvent> events, Random rng, DateTimeOffset at)
    {
        var endpoint = Pick(rng, Endpoints, EndpointWeights);
        var parts = endpoint.Split(' ');
        var method = parts[0];
        var route = parts[1];
        var id = rng.Next(1, 50_000);
        var path = route.Replace("{id}", id.ToString(CultureInfo.InvariantCulture));
        if (route.EndsWith("search", StringComparison.Ordinal))
        {
            path += "?q=" + Pick(rng, ["tolkien", "python", "history", "cooking", "dune"], [1, 1, 1, 1, 1]);
        }

        var traceId = Hex(rng, 16);
        var requestSpan = Hex(rng, 8);
        var memberId = rng.Next(1, 20_000);
        var t = at;
        var status = 200;
        var elapsed = 8 + rng.NextDouble() * 40;

        GenEvent Ev(EventLevel level, string source, string template, List<KeyValuePair<string, object>> props, string? exception = null)
        {
            props.Add(new("RequestPath", path));
            props.Add(new("RequestMethod", method));
            props.Add(new("Endpoint", endpoint));
            props.Add(new("MemberId", memberId));
            return new GenEvent(t, level, source, template, props, exception, traceId, requestSpan);
        }

        events.Add(Ev(EventLevel.Information, "Microsoft.AspNetCore.Hosting.Diagnostics",
            "Request starting {RequestMethod} {RequestPath}", []));

        var inPoolOutage = at >= Incidents.PoolOutageStart && at < Incidents.PoolOutageEnd;
        var beforeOutage = at >= Incidents.ExportJobStart && at < Incidents.PoolOutageStart;
        var touchesDb = !route.EndsWith("cover", StringComparison.Ordinal);
        var afterDeploy = at >= Incidents.DeployAt;

        if (rng.NextDouble() < 0.05)
        {
            t = t.AddMilliseconds(1);
            events.Add(Ev(EventLevel.Debug, "BookNook.Api.Caching", "Cache miss for {CacheKey}",
                [new("CacheKey", $"book:{id}")]));
        }

        if (touchesDb && (beforeOutage || inPoolOutage) && rng.NextDouble() < (inPoolOutage ? 0.5 : 0.25))
        {
            t = t.AddMilliseconds(900 + rng.Next(2_000));
            events.Add(Ev(EventLevel.Warning, "BookNook.Data.Db", "Slow query on {Table} took {Elapsed} ms",
                [new("Table", route.Contains("loans") ? "Loans" : "Books"), new("Elapsed", Math.Round(900 + rng.NextDouble() * 4_000, 1))]));
        }

        if (touchesDb && inPoolOutage && rng.NextDouble() < 0.45)
        {
            t = t.AddMilliseconds(15_000);
            elapsed = 15_000 + rng.NextDouble() * 50;
            status = 500;
            events.Add(Ev(EventLevel.Error, "Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware",
                "Unhandled exception for {RequestPath}", [], PoolException(route)));
        }
        else if (route == Incidents.RenewPath && afterDeploy && rng.NextDouble() < 0.35)
        {
            t = t.AddMilliseconds(12);
            status = 500;
            events.Add(Ev(EventLevel.Error, "Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware",
                "Unhandled exception for {RequestPath}", [], NullRefException()));
        }
        else if (route.EndsWith("cover", StringComparison.Ordinal) && rng.NextDouble() < 0.12)
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                t = t.AddMilliseconds(2_000);
                events.Add(Ev(EventLevel.Warning, "BookNook.Covers.CoverImageClient",
                    "Cover service call failed, retry {Attempt} of {MaxAttempts}",
                    [new("Attempt", attempt), new("MaxAttempts", 3)], CoverException()));
            }

            t = t.AddMilliseconds(3);
            elapsed = 6_000 + rng.NextDouble() * 20;
            events.Add(Ev(EventLevel.Error, "BookNook.Covers.CoverImageClient",
                "Cover image unavailable for book {BookId}, serving placeholder",
                [new("BookId", id)], CoverException()));
        }
        else if (rng.NextDouble() < 0.004)
        {
            status = 429;
            events.Add(Ev(EventLevel.Warning, "BookNook.Api.RateLimiting", "Rate limit reached for member {MemberId}", []));
        }

        t = at.AddMilliseconds(elapsed);
        events.Add(Ev(status >= 500 ? EventLevel.Error : EventLevel.Information, "Microsoft.AspNetCore.Hosting.Diagnostics",
            "Request finished {RequestMethod} {RequestPath} - {StatusCode} in {Elapsed} ms",
            [new("StatusCode", status), new("Elapsed", Math.Round(elapsed, 4))]));
    }

    private static string PoolException(string route)
    {
        var (repo, method) = route.Contains("loans")
            ? ("LoanRepository", "GetActiveLoansAsync(Int32 memberId)")
            : ("BookRepository", "FindAsync(Int32 bookId)");
        return
            "System.InvalidOperationException: Timeout expired. The timeout period elapsed prior to obtaining a connection from the pool. " +
            "This may have occurred because all pooled connections were in use and max pool size was reached.\n" +
            "   at BookNook.Data.ConnectionFactory.OpenAsync(CancellationToken ct) in /src/BookNook.Data/ConnectionFactory.cs:line 41\n" +
            $"   at BookNook.Data.{repo}.{method} in /src/BookNook.Data/{repo}.cs:line 57\n" +
            "   at BookNook.Api.Endpoints.Handle(HttpContext context) in /src/BookNook.Api/Endpoints.cs:line 88";
    }

    private static string NullRefException() =>
        "System.NullReferenceException: Object reference not set to an instance of an object.\n" +
        $"   at {Incidents.NullRefFrame} in /src/BookNook.Loans/RenewalPolicy.cs:line 23\n" +
        "   at BookNook.Loans.LoanService.RenewAsync(Int32 loanId) in /src/BookNook.Loans/LoanService.cs:line 112\n" +
        "   at BookNook.Api.Endpoints.Handle(HttpContext context) in /src/BookNook.Api/Endpoints.cs:line 88";

    private static string CoverException() =>
        "System.Threading.Tasks.TaskCanceledException: The request was canceled due to the configured HttpClient.Timeout of 2 seconds elapsing.\n" +
        " ---> System.TimeoutException: The operation was canceled.\n" +
        "   at System.Net.Http.HttpClient.HandleFailure(Exception e, Boolean telemetryStarted, HttpResponseMessage response, CancellationTokenSource cts, CancellationToken cancellationToken, CancellationTokenSource pendingRequestsCts)\n" +
        "   at BookNook.Covers.CoverImageClient.GetCoverAsync(Int32 bookId) in /src/BookNook.Covers/CoverImageClient.cs:line 34";

    private static T Pick<T>(Random rng, T[] items, int[] weights)
    {
        var roll = rng.Next(weights.Sum());
        for (var i = 0; i < items.Length; i++)
        {
            roll -= weights[i];
            if (roll < 0)
            {
                return items[i];
            }
        }

        return items[^1];
    }

    private static string Hex(Random rng, int bytes)
    {
        var buffer = new byte[bytes];
        rng.NextBytes(buffer);
        return Convert.ToHexStringLower(buffer);
    }

    private static void WriteClef(Utf8JsonWriter w, GenEvent e)
    {
        w.WriteStartObject();
        w.WriteString("@t", e.Time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        w.WriteString("@mt", e.Template);
        if (e.Level != EventLevel.Information)
        {
            w.WriteString("@l", e.Level.ToString());
        }

        if (e.Exception is not null) { w.WriteString("@x", e.Exception); }
        if (e.TraceId is not null) { w.WriteString("@tr", e.TraceId); }
        if (e.SpanId is not null) { w.WriteString("@sp", e.SpanId); }
        foreach (var (key, value) in e.Props) { WriteValue(w, key, value); }
        w.WriteString("SourceContext", e.Source);
        w.WriteEndObject();
    }

    private static void WriteMel(Utf8JsonWriter w, GenEvent e)
    {
        var props = e.Props.ToDictionary(p => p.Key, p => Convert.ToString(p.Value, CultureInfo.InvariantCulture)!);
        w.WriteStartObject();
        w.WriteString("Timestamp", e.Time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        w.WriteNumber("EventId", 0);
        w.WriteString("LogLevel", e.Level switch
        {
            EventLevel.Verbose => "Trace",
            EventLevel.Fatal => "Critical",
            _ => e.Level.ToString(),
        });
        w.WriteString("Category", e.Source);
        w.WriteString("Message", MessageTemplate.Render(e.Template, props));
        if (e.Exception is not null) { w.WriteString("Exception", e.Exception); }
        w.WriteStartObject("State");
        w.WriteString("Message", MessageTemplate.Render(e.Template, props));
        foreach (var (key, value) in e.Props) { WriteValue(w, key, value); }
        w.WriteString("{OriginalFormat}", e.Template);
        w.WriteEndObject();
        if (e.TraceId is not null)
        {
            w.WriteStartArray("Scopes");
            w.WriteStartObject();
            w.WriteString("Message", $"SpanId:{e.SpanId}, TraceId:{e.TraceId}, ParentId:0000000000000000");
            w.WriteString("SpanId", e.SpanId);
            w.WriteString("TraceId", e.TraceId);
            w.WriteString("ParentId", "0000000000000000");
            w.WriteEndObject();
            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter w, string key, object value)
    {
        switch (value)
        {
            case int i: w.WriteNumber(key, i); break;
            case double d: w.WriteNumber(key, d); break;
            default: w.WriteString(key, Convert.ToString(value, CultureInfo.InvariantCulture)); break;
        }
    }
}
