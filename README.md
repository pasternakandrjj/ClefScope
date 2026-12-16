# ClefScope

A read-only [Model Context Protocol](https://modelcontextprotocol.io/) server that lets AI agents investigate structured .NET logs.

Point your agent (Claude Code, GitHub Copilot, Gemini CLI or any MCP client) at a log file and it gets five focused tools instead of
`grep` and a 100,000-line context window: an overview, filtered search, error grouping, a timeline per request and value counts.

Supported formats, one JSON object per line:

- **CLEF** (Serilog compact JSON: `@t`, `@mt`, `@m`, `@l`, `@x`, `@tr`, `@sp`), as written by `Serilog.Formatting.Compact`
- **Microsoft.Extensions.Logging JSON console** (`Timestamp`, `LogLevel`, `Category`, `Message`, `Exception`, `State`, `Scopes`)

Lines in other formats are counted and skipped, not guessed at.

## How it works

```mermaid
flowchart LR
    Agent(["AI agent<br/>(Claude Code, Copilot, ...)"]) -- "MCP over stdio" --> Server["ClefScope.Mcp<br/>5 read-only tools"]
    Server --> Guard{"PathGuard<br/>only CLEFSCOPE_ROOT"}
    Guard --> Catalog["LogCatalog<br/>cache, up to 4 files"]
    Catalog -- "first call: parse" --> File[("log file<br/>CLEF / MEL JSON")]
    Catalog --> Queries["LogQueries<br/>filter, fingerprint, group, count"]
    Queries -- "compact JSON,<br/>capped + hints" --> Agent
```

On a 102,250-event (40 MB) log: the first call parses the file in about 0.5 s, then each tool answers in 1–100 ms,
and `group_errors` returns 2.4 KB instead of 2.3 MB of raw error lines ([benchmarks](docs/BENCHMARKS.md)).
In six Claude Code runs on that log, the agent found all three planted problems with and without ClefScope, and
with it finished about 2.3x faster using about 2.8x fewer tokens
([agent runs](docs/BENCHMARKS.md#agent-runs-claude-code-with-and-without-clefscope)).
Why it is built this way and what it does not do: [docs/DECISIONS.md](docs/DECISIONS.md).

## Tools

| Tool | What it answers |
| --- | --- |
| `open_log` | What is in this file? Event count, time range, events per level, top sources, the three minutes with the most errors, property names to filter on. |
| `search_events` | Which events match? Filters: minimum level, time range, text, `Name=Value` properties, trace id, error group. Paged, 50 events by default, 500 at most. |
| `group_errors` | Which distinct errors happened, how often, and since when? Groups by exception type + normalized message + top application stack frame. Exception groups come first, then plain error messages such as failed-request logs; `exceptionsOnly` hides the latter. |
| `trace_timeline` | What happened in one request (by trace id), or around one moment (time window)? |
| `top_values` | Where do problems concentrate? Counts values of one property (for example `RequestPath`, `StatusCode`, `Version`) among matching events. |

A typical investigation: `open_log` → `group_errors` → `search_events` with `errorGroup` → `trace_timeline` for one trace → `top_values` to confirm the pattern.

### How errors are grouped

Each event at the chosen level gets a fingerprint from:

1. the exception type (`System.NullReferenceException`),
2. the message template if the log has one (`Unhandled exception for {RequestPath}`), otherwise the message with
   numbers, GUIDs, timestamps, quoted values and long hex strings replaced by `#num`, `#guid`, `#time`, `#str`, `#hex`,
   plus the normalized exception message,
3. the first stack frame that is not `System.*` or `Microsoft.*` code, without file and line.

The fingerprint id is the first 8 hex characters of its SHA-1, so the same error keeps the same id between runs.

Tool results are JSON without Unicode escaping of quotes and `<`, to keep them short for the model.

## Quick start

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/pasternakandrjj/ClefScope.git
cd ClefScope
dotnet build -c Release

# Optional: generate a synthetic sample log (about 100,000 events, 40 MB) with planted incidents.
dotnet run --project tools/ClefScope.Generator -c Release -- --out samples/booknook.clef
```

### Claude Code

```bash
claude mcp add --env CLEFSCOPE_ROOT=/absolute/path/to/ClefScope/samples --transport stdio clefscope \
  -- dotnet /absolute/path/to/ClefScope/src/ClefScope.Mcp/bin/Release/net10.0/ClefScope.Mcp.dll
```

### VS Code (`.vscode/mcp.json`)

```json
{
  "servers": {
    "clefscope": {
      "type": "stdio",
      "command": "dotnet",
      "args": ["/absolute/path/to/ClefScope/src/ClefScope.Mcp/bin/Release/net10.0/ClefScope.Mcp.dll"],
      "env": { "CLEFSCOPE_ROOT": "/absolute/path/to/logs" }
    }
  }
}
```

The server is started with the built DLL rather than `dotnet run`, so that no build output can reach stdout, which carries the protocol.

Then ask the agent something like: *"Open booknook.clef and find out what caused the 500 errors after 04:00."*

## Configuration

| Setting | Environment variable | Argument | Default |
| --- | --- | --- | --- |
| Log root: the only directory the server reads from | `CLEFSCOPE_ROOT` | `--root <dir>` | current directory |
| Largest file it will load, in MB | `CLEFSCOPE_MAX_MB` | `--max-mb <n>` | 500 |

Paths passed to the tools are relative to the log root.

## Security model

- **Read-only.** No tool writes files, runs commands or opens network connections. All tools are marked `readOnlyHint`.
- **One root directory.** Paths are resolved against the root; `..`, absolute paths outside it and symbolic links
  that lead outside it are refused.
- **Bounded output.** Files above the size limit are refused; results are capped (500 events, 100 groups or values),
  long messages and stack traces are shortened, and a hint says how to narrow the query.
- Logs can contain personal data. ClefScope sends whatever the tools return to the model you use, so point it only
  at logs you are allowed to share with that model.

## The sample log

`tools/ClefScope.Generator` writes a reproducible log of a fictional library lending API ("BookNook"): the same seed
always gives the same bytes. It contains six hours of normal traffic and three planted problems:

- a noisy but harmless failure: the cover image service times out all night and users get a placeholder;
- a connection pool exhaustion between 02:10 and 02:25, caused by a background export job;
- a bad deploy at 04:30 that breaks loan renewals with a `NullReferenceException`.

The tests check that the tools can find all three. All data in it is made up.

```bash
dotnet run --project tools/ClefScope.Generator -- --out samples/booknook.json --format mel --events 20000 --seed 7
```

## Tests

```bash
dotnet test
```

- `tests/ClefScope.Core.Tests`: parsers, message templates, fingerprints, path checks, queries, and the generator
  scenarios (reproducibility, both formats giving the same groups, planted incidents found).
- `tests/ClefScope.Mcp.Tests`: starts the real server over stdio with the official C# client and checks the tool list,
  an end-to-end investigation, refused paths, the size limit and error messages for bad arguments.

## Project layout

```
src/ClefScope.Core        parsing, in-memory index, fingerprints, queries (no MCP dependency)
src/ClefScope.Mcp         MCP server: stdio host and the five tools
tools/ClefScope.Generator synthetic log generator
tests/                    xUnit tests
```

Built on the official [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) (`ModelContextProtocol` 2.4.1) and .NET 10.

## Limitations

- Plain-text logs (for example Serilog's default console template) are not parsed.
- The whole file is loaded into memory. Up to four parsed files are kept; a file is read again when its size or modification time changes.
- Times are compared in UTC. Times without an offset are treated as UTC.

## Ideas for later

- Compare two time windows (new error groups, changed rates).
- Seq JSON export and plain-text templates.
- Several files at once (rolling log files).

## License

[MIT](LICENSE)
