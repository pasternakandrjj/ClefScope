namespace ClefScope.Core;

/// <summary>Log levels, named as in Serilog. Microsoft.Extensions.Logging levels are mapped onto these.</summary>
public enum EventLevel
{
    Verbose = 0,
    Debug = 1,
    Information = 2,
    Warning = 3,
    Error = 4,
    Fatal = 5,
}

public static class EventLevels
{
    /// <summary>Parses Serilog, Microsoft.Extensions.Logging and common short level names (case-insensitive).</summary>
    public static bool TryParse(string? value, out EventLevel level)
    {
        level = EventLevel.Information;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        switch (value.Trim().ToLowerInvariant())
        {
            case "verbose": case "trace": case "vrb": case "trc":
                level = EventLevel.Verbose; return true;
            case "debug": case "dbg":
                level = EventLevel.Debug; return true;
            case "information": case "info": case "inf":
                level = EventLevel.Information; return true;
            case "warning": case "warn": case "wrn":
                level = EventLevel.Warning; return true;
            case "error": case "err": case "fail":
                level = EventLevel.Error; return true;
            case "fatal": case "critical": case "ftl": case "crit":
                level = EventLevel.Fatal; return true;
            default:
                return false;
        }
    }

    public static EventLevel ParseOrThrow(string value) =>
        TryParse(value, out var level)
            ? level
            : throw new ArgumentException(
                $"Unknown level '{value}'. Use one of: Verbose, Debug, Information, Warning, Error, Fatal.");
}
