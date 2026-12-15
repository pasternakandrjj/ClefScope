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

These are sizes, not model results. How a model actually performs with and without ClefScope still needs real agent
runs, and only numbers from real runs go here.
