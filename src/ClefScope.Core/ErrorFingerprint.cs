using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ClefScope.Core;

/// <summary>
/// Groups "the same error" across many events: exception type + normalized message + top stack frame.
/// Variable parts (ids, numbers, quoted values, timestamps) are replaced with placeholders.
/// </summary>
public sealed record ErrorFingerprint(string Id, string? ExceptionType, string NormalizedMessage, string? TopFrame)
{
    public static ErrorFingerprint From(LogEvent e)
    {
        var (type, exceptionMessage, frame) = ParseException(e.Exception);

        // Prefer the message template: it is already free of variable values.
        var message = e.MessageTemplate is { Length: > 0 } template
            ? template
            : Normalizer.Normalize(e.Message);
        if (exceptionMessage is not null)
        {
            message = message + " | " + Normalizer.Normalize(exceptionMessage);
        }

        var key = $"{type}\n{message}\n{frame}";
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(key));
        var id = Convert.ToHexStringLower(hash, 0, 4);
        return new ErrorFingerprint(id, type, message, frame);
    }

    /// <summary>Splits a .NET exception string ("Type: message\n   at Frame in file:line N") into its parts.</summary>
    internal static (string? Type, string? Message, string? TopFrame) ParseException(string? exception)
    {
        if (string.IsNullOrWhiteSpace(exception))
        {
            return (null, null, null);
        }

        var lines = exception.Replace("\r\n", "\n").Split('\n');
        var first = lines[0].Trim();
        string? type = null, message = first;
        var colon = first.IndexOf(": ", StringComparison.Ordinal);
        var candidate = colon > 0 ? first[..colon] : first;
        if (Patterns.TypeName.IsMatch(candidate))
        {
            type = candidate;
            message = colon > 0 ? first[(colon + 2)..] : null;
        }

        // The top frame is the first frame of application code; framework frames (System.*, Microsoft.*)
        // are only used when the stack has nothing else.
        var frames = lines.Skip(1)
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("at ", StringComparison.Ordinal))
            .Select(l => StripFileInfo(l[3..]))
            .ToList();
        var frame = frames.FirstOrDefault(f => !IsFrameworkFrame(f)) ?? frames.FirstOrDefault();

        return (type, message, frame);
    }

    private static string StripFileInfo(string frame)
    {
        var inFile = frame.IndexOf(" in ", StringComparison.Ordinal);
        return inFile > 0 ? frame[..inFile] : frame;
    }

    private static bool IsFrameworkFrame(string frame) =>
        frame.StartsWith("System.", StringComparison.Ordinal) ||
        frame.StartsWith("Microsoft.", StringComparison.Ordinal);
}

public static class Normalizer
{
    public static string Normalize(string text)
    {
        var s = Patterns.Guid.Replace(text, "#guid");
        s = Patterns.IsoTimestamp.Replace(s, "#time");
        s = Patterns.Quoted.Replace(s, "#str");
        s = Patterns.Hex.Replace(s, "#hex");
        s = Patterns.Number.Replace(s, "#num");
        return s.Trim();
    }
}

internal static partial class Patterns
{
    [GeneratedRegex(@"^[A-Za-z_][\w`]*(\.[A-Za-z_][\w`+]*)+$")]
    internal static partial Regex TypeName { get; }

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    internal static partial Regex Guid { get; }

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:?\d{2})?")]
    internal static partial Regex IsoTimestamp { get; }

    [GeneratedRegex(@"""[^""]*""|'[^']*'")]
    internal static partial Regex Quoted { get; }

    [GeneratedRegex(@"\b0x[0-9a-fA-F]+\b|\b[0-9a-fA-F]{16,}\b")]
    internal static partial Regex Hex { get; }

    [GeneratedRegex(@"(?<![\w#.])\d+(\.\d+)?(?![\w]|\.\d)")]
    internal static partial Regex Number { get; }
}
