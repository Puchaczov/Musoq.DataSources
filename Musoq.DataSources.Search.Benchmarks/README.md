# Measure Search over synthetic files

Build against a Musoq.Schema that includes `IExactCountSource`. Run from the DataSources repository root.
Choose a fresh output directory for each invocation.

~~~powershell
dotnet build Musoq.DataSources.Search.Benchmarks -c Release
$probe = 'Musoq.DataSources.Search.Benchmarks/bin/Release/net10.0/Musoq.DataSources.Search.Benchmarks.dll'
dotnet $probe measure-workloads .artifacts/search-small 1000 all 0 7
dotnet $probe measure-workloads .artifacts/search-medium 10000 S04,S05,S06 0 7
dotnet $probe measure-workloads .artifacts/search-large 100000 all 0 7
dotnet $probe measure-workloads .artifacts/search-stages 100000 stages 0 9
~~~

Arguments after the output directory select the row count, cases, worker limit and measured repetitions.
Use `0` for the provider default. Compare directory workloads at 1, 2, 4 and 8 workers. The case argument
is a single comma-separated list or `all`. Use `stages` to compare decoded scanning, per-file totals and
line production for S04–S06. These stages are independent executions and their times do not add up.

[SearchWorkloads](Measurements/SearchWorkloads.cs) constructs a local UTF-8 log with varying line lengths,
LF and CRLF, and an unterminated final line. It also writes 25 records per source file across 13 directories,
including non-ASCII text and multiple occurrences on one line. Empty, hidden and ignored files check scope.
The harness checks expected results on every execution and removes its generated input directory at exit.

| Cases | What they exercise |
| --- | --- |
| S01, S02, S03 | Absent, rare and frequent case-sensitive literals |
| S04 | Dense case-insensitive literal |
| S05, S06 | Sparse regex and anchored fixed-width regex |
| S11, S13 | All lines or rare lines across a directory |
| S15, S16, S17 | Matching files, sum of per-file matching lines, individual occurrences |
| S18 | First matching line |
| Full, Residual, Ordered, Late | Projected text, filtering, descending top one and a final-line hit |
| Totals, Sensitive, Regex | Per-file totals for the corresponding patterns |

## Read results

Compilation and input generation precede timing. Each line of `results.jsonl` describes one fully consumed
query. Trials -3 through -1 are warmups. Only the first collects work counters. Compare trials 0 onward
using median elapsed milliseconds, first-row milliseconds and process-wide allocated bytes. The latter
includes background activity. Check the returned value and input size before comparing durations.
For stable comparisons, repeat in fresh processes, reverse the order of the builds and rerun unexpected
changes with just the affected cases. Keep machine, runtime, worker limit and JIT settings constant.

For diagnostic runs only, set `MUSOQ_SEARCH_INSPECT=1` to save the SQL, plans, generated C# and emitted
assembly for each selected query. The `Musoq-Observation-Probe` event source brackets the measured trials.
Use one case per trace. Inspect allocation samples and stacks within the marker interval. Keep raw traces
and path-bearing SQL local.
