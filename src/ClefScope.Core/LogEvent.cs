namespace ClefScope.Core;

public enum LogFormat
{
    Clef,
    MelJson,
}

/// <summary>One parsed log event. Property values are kept as strings: scalars as text, objects and arrays as raw JSON.</summary>
public sealed record LogEvent(
    long Line,
    LogFormat Format,
    DateTimeOffset? Timestamp,
    EventLevel Level,
    string? Source,
    string? MessageTemplate,
    string Message,
    string? Exception,
    string? TraceId,
    string? SpanId,
    IReadOnlyDictionary<string, string> Properties)
{
    /// <summary>Looks up a property, including the built-in pseudo properties Level, Source, TraceId and SpanId.</summary>
    public string? GetValue(string name)
    {
        if (Properties.TryGetValue(name, out var value))
        {
            return value;
        }

        return name.ToLowerInvariant() switch
        {
            "level" => Level.ToString(),
            "source" or "sourcecontext" or "category" => Source,
            "traceid" => TraceId,
            "spanid" => SpanId,
            _ => null,
        };
    }
}
