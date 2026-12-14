# ClefScope.Mcp

A read-only MCP server that lets AI agents investigate structured .NET logs: Serilog CLEF and
Microsoft.Extensions.Logging JSON console output.

Tools: `open_log`, `search_events`, `group_errors`, `trace_timeline`, `top_values`.

Settings:

- `CLEFSCOPE_ROOT`: the only directory the server reads from (default: current directory).
- `CLEFSCOPE_MAX_MB`: the largest file it loads, in MB (default 500).

The server never writes files, runs commands or uses the network. Paths outside the root, including through
symbolic links, are refused.

Documentation and source: https://github.com/pasternakandrjj/ClefScope
