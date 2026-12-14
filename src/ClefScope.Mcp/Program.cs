using System.Text.Encodings.Web;
using System.Text.Json;
using ClefScope.Core;
using ClefScope.Mcp;
using ModelContextProtocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);

// stdout carries the MCP protocol, so every log goes to stderr.
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

var settings = ServerSettings.FromEnvironment(args);
builder.Services.AddSingleton(new LogCatalog(new PathGuard(settings.Root), settings.MaxBytes));

// Results are read by language models: keep quotes, '<' and non-ASCII text unescaped to save tokens.
// The output is never embedded in HTML, so relaxed escaping is safe here.
var json = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions)
{
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
};

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<LogTools>(json);

await builder.Build().RunAsync();
