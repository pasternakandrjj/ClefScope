# Benchmarks

Real runs on **one 4-vCPU cloud VM** (Intel Xeon @ 2.30 GHz, 16 GB RAM, Linux, .NET 10, BenchmarkDotNet 0.15.8),
measured 15 Dec 2026. Other hardware will give other numbers.

Input: the sample log from `tools/ClefScope.Generator`, seed 42: **102,250 events**, 40 MB as CLEF and 74 MB as
Microsoft.Extensions.Logging JSON. The benchmark writes it to the temp folder on first run.

```bash
dotnet run -c Release --project benchmarks/ClefScope.Benchmarks -- --filter '*'
```

## First call on a file: load and parse

| Format | File size | Mean | Allocated during load | Memory kept after load |
|---|---|---|---|---|
| CLEF | 40 MB | 519 ms | 377 MB | ~148 MB |
| MEL JSON | 74 MB | 561 ms | 495 MB | ~182 MB |

"Memory kept" was measured separately with `GC.GetTotalMemory(true)` before and after `LogFile.Load`.

## Every later call: one tool on a loaded file

| Tool call | Mean | Allocated |
|---|---|---|
| `open_log` (counts, levels, top sources, error peaks, property names) | 97.1 ms | 22.1 MB |
| `group_errors` (Error and above) | 8.1 ms | 11.1 MB |
| `search_events` (text "renew", Warning and above, first 50) | 1.3 ms | 76 KB |
| `trace_timeline` (one trace id) | 2.2 ms | 3.5 KB |
| `top_values` (`RequestPath` of errors) | 2.0 ms | 341 KB |

So an investigation pays about half a second once, then milliseconds per question.

## What the agent has to read

Measured on the same file:

| Way to look at the errors | Size |
|---|---|
| All Error and Fatal lines, what a `grep` for the level returns (3,146 lines) | 2.3 MB |
| `group_errors` result as JSON (4 groups with counts, first/last seen, top frame) | 2.4 KB |
| `open_log` result as JSON | 1.8 KB |

These are sizes, not model results. How a model performed with and without ClefScope is in the next section.

## Agent runs: Claude Code with and without ClefScope

Real runs on 14 and 16 Dec 2026 on a Windows PC: Claude Code 2.1.346 with model `claude-opus-5-5`, headless
(`claude -p`), in a clean profile with no plugins, skills or user instructions. Six runs, alternating without and with
ClefScope, the same prompt each time:

> The file booknook.clef is a production log of a web API (Serilog CLEF, one JSON event per line). Users complained
> about errors during the night. Find what went wrong, when each problem started and ended, and the most likely root
> cause of each. Say which errors are harmless. Answer in at most 10 bullet points.

- The working folder held only the sample log above (seed 42, 102,250 events). The log is synthetic, and its three
  incidents were planted by the author of ClefScope: harmless cover image timeouts all night, a connection pool
  outage from 02:10 to 02:25 caused by an export job, and a deploy at 04:30 that broke renewals.
- Without ClefScope the agent could read the file only with the built-in Read, Grep and Glob tools (no shell).
  With ClefScope it had the same tools plus the ClefScope MCP server over stdio.
- Each answer was scored 0–6 against the generator's ground truth, with rules fixed before the first run, and every
  factual claim in it was checked in code against the log.

| Metric | Without ClefScope | With ClefScope |
|---|---|---|
| Score (0–6), each run | 6, 6, 6 | 6, 6, 6 |
| Runs with a false factual claim | 2 of 3 | 1 of 3 |
| Wall time, median (each run) | 122 s (89, 125, 122) | 53 s (36, 53, 110) |
| Tool calls, median | 40 | 18 |
| Output tokens, median | 8,341 | 3,497 |
| All tokens processed, median (input, cache reads and writes, output) | 804,867 | 283,359 |

The false claims: without ClefScope, one run reported 26 HTTP 500s on the cover image endpoint (the log has none),
and one said renewals started failing 3 seconds after the new version started (it was 33 s). With ClefScope, one run
said there were no renewal 500s before the deploy (there were 68, during the pool outage).

What this shows: on this log, ClefScope did not make the agent more accurate. It reached the same answer about 2.3x
faster and with about 2.8x fewer tokens. What it does not show: 3 runs per condition, one model and one synthetic log
written by the tool's author make a demo, not a study.

Flags for the second condition (the first drops `mcp__clefscope` and uses an MCP config with no servers):

```bash
claude -p "<the prompt above>" --model claude-opus-5-5 --strict-mcp-config --mcp-config mcp-with.json \
  --allowedTools "Read,Grep,Glob,mcp__clefscope" \
  --disallowedTools "Bash,Write,Edit,MultiEdit,NotebookEdit,WebFetch,WebSearch,Task"
```

`mcp-with.json` starts the server with `CLEFSCOPE_ROOT` set to the folder that holds the log.
