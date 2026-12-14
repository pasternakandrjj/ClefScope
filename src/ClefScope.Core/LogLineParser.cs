using System.Globalization;
using System.Text.Json;

namespace ClefScope.Core;

/// <summary>
/// Parses one line of a structured log. Supported formats:
/// CLEF (Serilog compact JSON: @t, @m, @mt, @l, @x, @tr, @sp) and
/// the Microsoft.Extensions.Logging JSON console format (Timestamp, LogLevel, Category, Message, Exception, State, Scopes).
/// </summary>
public static class LogLineParser
{
    private const int MaxPropertyLength = 2_000;
    private const int MaxExceptionLength = 16_000;

    public static bool TryParse(string line, long lineNumber, out LogEvent? logEvent)
    {
        logEvent = null;
        var trimmed = line.AsSpan().Trim();
        if (trimmed.Length < 2 || trimmed[0] != '{')
        {
            return false;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("@t", out _) || root.TryGetProperty("@mt", out _) || root.TryGetProperty("@m", out _))
            {
                logEvent = ParseClef(root, lineNumber);
                return true;
            }

            if (root.TryGetProperty("LogLevel", out _) &&
                (root.TryGetProperty("Message", out _) || root.TryGetProperty("Category", out _)))
            {
                logEvent = ParseMelJson(root, lineNumber);
                return true;
            }

            return false;
        }
    }

    private static LogEvent ParseClef(JsonElement root, long lineNumber)
    {
        DateTimeOffset? timestamp = null;
        string? message = null, template = null, exception = null, traceId = null, spanId = null;
        var level = EventLevel.Information; // CLEF: a missing @l means Information.
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in root.EnumerateObject())
        {
            switch (p.Name)
            {
                case "@t": timestamp = ParseTimestamp(p.Value); break;
                case "@m": message = AsString(p.Value); break;
                case "@mt": template = AsString(p.Value); break;
                case "@l": if (EventLevels.TryParse(AsString(p.Value), out var l)) { level = l; } break;
                case "@x": exception = AsString(p.Value, MaxExceptionLength); break;
                case "@tr": traceId = AsString(p.Value); break;
                case "@sp": spanId = AsString(p.Value); break;
                case "@i": case "@r": break;
                default:
                    // "@@Name" is an escaped user property called "@Name".
                    var name = p.Name.StartsWith("@@", StringComparison.Ordinal) ? p.Name[1..] : p.Name;
                    properties[name] = AsString(p.Value);
                    break;
            }
        }

        properties.TryGetValue("SourceContext", out var source);
        message ??= template is null ? string.Empty : MessageTemplate.Render(template, properties);

        return new LogEvent(lineNumber, LogFormat.Clef, timestamp, level, source, template, message, exception,
            traceId, spanId, properties);
    }

    private static LogEvent ParseMelJson(JsonElement root, long lineNumber)
    {
        DateTimeOffset? timestamp = null;
        string? message = null, template = null, exception = null, category = null, traceId = null, spanId = null;
        var level = EventLevel.Information;
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in root.EnumerateObject())
        {
            switch (p.Name)
            {
                case "Timestamp": timestamp = ParseTimestamp(p.Value); break;
                case "LogLevel": if (EventLevels.TryParse(AsString(p.Value), out var l)) { level = l; } break;
                case "Category": category = AsString(p.Value); break;
                case "Message": message = AsString(p.Value); break;
                case "Exception": exception = AsString(p.Value, MaxExceptionLength); break;
                case "EventId": properties["EventId"] = AsString(p.Value); break;
                case "State" when p.Value.ValueKind == JsonValueKind.Object:
                    foreach (var s in p.Value.EnumerateObject())
                    {
                        if (s.Name == "{OriginalFormat}") { template = AsString(s.Value); }
                        else if (s.Name != "Message") { properties[s.Name] = AsString(s.Value); }
                    }
                    break;
                case "Scopes" when p.Value.ValueKind == JsonValueKind.Array:
                    foreach (var scope in p.Value.EnumerateArray())
                    {
                        if (scope.ValueKind != JsonValueKind.Object) { continue; }
                        foreach (var s in scope.EnumerateObject())
                        {
                            if (s.Name is "Message" or "{OriginalFormat}") { continue; }
                            properties.TryAdd(s.Name, AsString(s.Value));
                        }
                    }
                    break;
                default:
                    properties[p.Name] = AsString(p.Value);
                    break;
            }
        }

        if (properties.Remove("TraceId", out var t)) { traceId = t; }
        if (properties.Remove("SpanId", out var s2)) { spanId = s2; }

        message ??= template is null ? string.Empty : MessageTemplate.Render(template, properties);
        return new LogEvent(lineNumber, LogFormat.MelJson, timestamp, level, category, template, message, exception,
            traceId, spanId, properties);
    }

    private static DateTimeOffset? ParseTimestamp(JsonElement value) =>
        value.ValueKind == JsonValueKind.String &&
        DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var ts)
            ? ts
            : null;

    private static string AsString(JsonElement value, int maxLength = MaxPropertyLength)
    {
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Null => "null",
            _ => value.GetRawText(),
        };
        return text.Length > maxLength ? text[..maxLength] + "…" : text;
    }
}
