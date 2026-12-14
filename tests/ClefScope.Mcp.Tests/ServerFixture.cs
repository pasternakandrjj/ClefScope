using ClefScope.Generator;
using ModelContextProtocol.Client;

namespace ClefScope.Mcp.Tests;

/// <summary>Starts the real server process over stdio with a temporary log root holding a generated log.</summary>
public sealed class ServerFixture : IAsyncLifetime
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "clefscope-mcp-" + Guid.NewGuid().ToString("N"));
    public string Outside { get; } = Path.Combine(Path.GetTempPath(), "clefscope-out-" + Guid.NewGuid().ToString("N"));
    public McpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(Root, "logs"));
        Directory.CreateDirectory(Outside);
        SyntheticLog.Write(new GeneratorOptions(Path.Combine(Root, "logs", "booknook.clef"), 20_000, 42, OutputFormat.Clef));
        await File.WriteAllTextAsync(Path.Combine(Outside, "secret.clef"), """{"@t":"2026-11-03T00:00:00Z","@mt":"secret"}""");
        await File.WriteAllTextAsync(Path.Combine(Root, "logs", "big.clef"), new string(' ', 11 * 1_048_576));

        var serverDll = Path.Combine(AppContext.BaseDirectory, "ClefScope.Mcp.dll");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "clefscope",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["CLEFSCOPE_ROOT"] = Root,
                ["CLEFSCOPE_MAX_MB"] = "10",
            },
        });

        Client = await McpClient.CreateAsync(transport);
    }

    public async Task DisposeAsync()
    {
        await Client.DisposeAsync();
        foreach (var dir in new[] { Root, Outside })
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
