# Design decisions

Why ClefScope is built the way it is, what else was considered, and where its limits are.
Each section ends with the questions a reviewer or interviewer is likely to ask.

## 1. Five focused tools instead of "give the agent grep"

**Decision.** The server exposes `open_log`, `search_events`, `group_errors`, `trace_timeline` and `top_values`. Each
one answers one investigation question and returns compact JSON.

**Why.** An agent with `grep` reads raw lines into its context. On the sample log (102,250 events, 40 MB), the
3,146 error lines alone are 2.3 MB of text, far beyond a useful context window. `group_errors` answers "which distinct
errors happened, how often, since when" in about 2.4 KB of JSON (measured, see [BENCHMARKS.md](BENCHMARKS.md)). The
model spends its context on reasoning instead of scrolling.

**Alternatives.** A single `query` tool with a mini query language (flexible, but models write it badly and the
results are unbounded); returning raw lines with a filter (still too big); an embedding search (good for "similar
messages", not for counts and time ranges).

**Questions.** *How did you pick these five?* They follow a real incident workflow: overview, distinct errors, the
events of one error, one request end to end, then "where does it concentrate". *Why are tool descriptions so long?*
The description is the only manual the model gets; it says, for example, that the most frequent group is not always
the cause and to compare first-seen times.

## 2. Error fingerprints, stable across runs

**Decision.** An error's group is SHA-1 (first 8 hex) of: exception type + message template (or the message with
numbers, GUIDs, timestamps, quoted values and hex replaced by placeholders) + the first stack frame outside
`System.*`/`Microsoft.*`, without file and line.

**Why.** "Same error" must survive different ids, users and times in the message, and must split errors that share a
message but come from different code. The top **application** frame is what a developer would look at first. A hash
of normalized parts gives the same id on every run, so the agent (or a person) can refer to a group by id in
follow-up calls.

**Trade-offs.** Normalisation can merge two genuinely different messages that differ only in a number; templates
(Serilog `@mt`) avoid that, which is why the template wins when the log has one. SHA-1 is used as a short stable id,
not for security.

## 3. Load the whole file into memory, cache up to four files

**Decision.** The first call on a file parses all of it into an in-memory list; later calls reuse it until the file's
size or modification time changes. At most four files are cached.

**Why.** Investigations are many small queries on one file. Parsing once (about 0.5 s for 40 MB) and then answering
each query in 1–10 ms is much faster than re-reading the file per call, and much simpler than building an index on
disk. A size limit (`CLEFSCOPE_MAX_MB`, default 500) protects the process.

**Cost.** Memory: the 40 MB sample takes about 150 MB once parsed. That is fine for a developer machine and a day of
logs, not for months of logs. For that the right answer is a log store (Seq, Elasticsearch, Loki) with its own MCP
server, or a streaming design.

**Questions.** *Why not stream?* Grouping and top values need the whole file; streaming would re-read it on every
call. *Why clear the whole cache when it is full?* Four files is a small number; a full LRU was not worth the code.

## 4. Read-only and locked to one root directory

**Decision.** No tool writes, runs commands or opens network connections; all are marked `readOnlyHint`. Every path is
resolved against `CLEFSCOPE_ROOT`; `..`, absolute paths outside it and symbolic links that lead outside it are refused
(`PathGuard` resolves link targets before checking).

**Why.** An MCP server runs with the user's permissions and takes arguments from a model, which can be steered by
prompt injection hidden in the very logs it reads. The server must assume hostile arguments.

**Questions.** *Why check symlinks?* `logs/today.json -> /home/me/.ssh/id_rsa` would pass a plain prefix check on the
path string.

## 5. Two formats, strict parsing, no guessing

**Decision.** CLEF (Serilog compact JSON) and Microsoft.Extensions.Logging JSON console, one object per line. Other
lines are counted and skipped; `open_log` reports how many.

**Why.** These are the two structured formats .NET services write most. Guessing plain-text formats produces wrong
levels and timestamps, and wrong data is worse than missing data for an agent that trusts it. The tests check that
both formats of the same log give the same error groups.

## 6. Bounded, relaxed JSON output

**Decision.** Results are capped (500 events, 100 groups or values), long messages and stack traces are shortened, and a
hint says how to narrow the query. JSON uses relaxed escaping, so quotes and `<` are not written as `"`.

**Why.** The output goes into a model's context: every escape sequence and every extra event costs tokens. A hint
such as "1240 more matches. Narrow the filter (level, from/to, text, property) or page with offset=50." teaches the
model to narrow down instead of paging blindly.

## 7. Official MCP C# SDK, stdio, started from the built DLL

**Decision.** `ModelContextProtocol` 2.4.1 over stdio. The docs start the server with `dotnet <dll>`, not `dotnet run`.

**Why.** Stdio is what local MCP clients (Claude Code, VS Code, Cursor) use. With stdio, stdout **is** the protocol, so
any stray output (build messages from `dotnet run`, a `Console.WriteLine`) corrupts it; logging goes to stderr.

## 8. A synthetic log with planted incidents

**Decision.** `tools/ClefScope.Generator` writes a reproducible log of a fictional library API with three planted
problems: a noisy but harmless cover-image timeout (a red herring), a connection-pool exhaustion caused by a
background job, and a bad deploy that breaks renewals.

**Why.** Real logs cannot be published. Planted incidents with known causes turn "the tools work" into tests: the test
suite checks that the tools surface all three with first-seen times matching the planted times. The red herring is the
biggest group on purpose: the real causes are found by comparing first-seen times, not by picking the loudest error.

## How it is proven

- Core tests (parsers, templates, fingerprints, path checks, queries, generator scenarios) and MCP tests that start the
  real server over stdio with the official client.
- Speed and memory in [BENCHMARKS.md](BENCHMARKS.md).
