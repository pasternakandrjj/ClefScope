using ClefScope.Generator;

// Writes a deterministic synthetic log of a fictional library lending API ("BookNook").
// Usage: dotnet run --project tools/ClefScope.Generator -- --out samples/booknook.clef [--events 100000] [--seed 42] [--format clef|mel]
var options = GeneratorOptions.Parse(args);
var count = SyntheticLog.Write(options);
Console.Error.WriteLine($"Wrote {count} events to {options.Output} (seed {options.Seed}, format {options.Format}).");
