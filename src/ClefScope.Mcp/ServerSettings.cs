using System.Globalization;

namespace ClefScope.Mcp;

/// <summary>
/// Settings: the log root (CLEFSCOPE_ROOT or --root, default: current directory)
/// and the maximum file size in MB (CLEFSCOPE_MAX_MB or --max-mb, default 500).
/// </summary>
public sealed record ServerSettings(string Root, long MaxBytes)
{
    public const int DefaultMaxMb = 500;

    public static ServerSettings FromEnvironment(string[] args)
    {
        var root = Environment.GetEnvironmentVariable("CLEFSCOPE_ROOT");
        var maxMbText = Environment.GetEnvironmentVariable("CLEFSCOPE_MAX_MB");

        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--root") { root = args[i + 1]; }
            if (args[i] == "--max-mb") { maxMbText = args[i + 1]; }
        }

        var maxMb = DefaultMaxMb;
        if (!string.IsNullOrWhiteSpace(maxMbText) &&
            (!int.TryParse(maxMbText, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxMb) || maxMb < 1))
        {
            throw new ArgumentException($"Max size '{maxMbText}' is not a positive whole number of MB.");
        }

        return new ServerSettings(
            string.IsNullOrWhiteSpace(root) ? Directory.GetCurrentDirectory() : root,
            maxMb * 1_048_576L);
    }
}
