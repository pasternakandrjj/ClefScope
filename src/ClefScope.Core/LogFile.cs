using System.Collections.Concurrent;

namespace ClefScope.Core;

/// <summary>A log file parsed into memory.</summary>
public sealed class LogFile
{
    internal LogFile(string path, long sizeBytes, long totalLines, IReadOnlyList<LogEvent> events,
        long unparsedLines, IReadOnlyList<long> unparsedSample)
    {
        Path = path;
        SizeBytes = sizeBytes;
        TotalLines = totalLines;
        Events = events;
        UnparsedLines = unparsedLines;
        UnparsedSample = unparsedSample;
    }

    public string Path { get; }
    public long SizeBytes { get; }
    public long TotalLines { get; }
    public IReadOnlyList<LogEvent> Events { get; }
    public long UnparsedLines { get; }
    public IReadOnlyList<long> UnparsedSample { get; }

    public static LogFile Load(string path, long maxBytes)
    {
        var info = new FileInfo(path);
        if (info.Length > maxBytes)
        {
            throw new InvalidOperationException(
                $"Log file is {info.Length / 1_048_576.0:F1} MB, above the {maxBytes / 1_048_576} MB limit. " +
                "Split the file or raise CLEFSCOPE_MAX_MB.");
        }

        var events = new List<LogEvent>();
        var unparsedSample = new List<long>();
        long lineNumber = 0, unparsed = 0;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (LogLineParser.TryParse(line, lineNumber, out var e))
            {
                events.Add(e!);
            }
            else
            {
                unparsed++;
                if (unparsedSample.Count < 5)
                {
                    unparsedSample.Add(lineNumber);
                }
            }
        }

        return new LogFile(path, info.Length, lineNumber, events, unparsed, unparsedSample);
    }
}

/// <summary>Caches parsed files; a file is re-read when its size or last write time changes.</summary>
public sealed class LogCatalog(PathGuard guard, long maxBytes)
{
    private const int MaxCachedFiles = 4;
    private readonly ConcurrentDictionary<string, (DateTime WriteTime, long Length, LogFile File)> _cache = new();

    public PathGuard Guard => guard;

    public LogFile Get(string path)
    {
        var full = guard.ResolveFile(path);
        var info = new FileInfo(full);
        if (_cache.TryGetValue(full, out var hit) && hit.WriteTime == info.LastWriteTimeUtc && hit.Length == info.Length)
        {
            return hit.File;
        }

        var file = LogFile.Load(full, maxBytes);
        if (_cache.Count >= MaxCachedFiles)
        {
            _cache.Clear();
        }

        _cache[full] = (info.LastWriteTimeUtc, info.Length, file);
        return file;
    }
}
