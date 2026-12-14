namespace ClefScope.Generator;

public enum OutputFormat
{
    Clef,
    Mel,
}

public sealed record GeneratorOptions(string Output, int Events, int Seed, OutputFormat Format)
{
    public static GeneratorOptions Parse(string[] args)
    {
        string output = "samples/booknook.clef";
        int events = 100_000, seed = 42;
        var format = OutputFormat.Clef;

        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"Missing value for {args[i]}");
            switch (args[i])
            {
                case "--out": output = value; break;
                case "--events": events = int.Parse(value); break;
                case "--seed": seed = int.Parse(value); break;
                case "--format": format = Enum.Parse<OutputFormat>(value, ignoreCase: true); break;
                default: throw new ArgumentException($"Unknown option {args[i]}");
            }

            i++;
        }

        if (events < 1_000)
        {
            throw new ArgumentException("--events must be at least 1000 so that every incident appears.");
        }

        return new GeneratorOptions(output, events, seed, format);
    }
}
