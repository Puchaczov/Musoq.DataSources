# From an EventPipe trace to a testable performance hypothesis

Check `musoq describe schema dotnet` for `captureQuality` and `hotspots`. Use a local
server with access to the authorized inputs. Each source can read a trace directly.
For repeated analysis, index once to avoid decoding the same events for every query.
Keep the original trace and use a new private destination.

Run these examples from this directory. Replace the sample file paths with your own.

```powershell
musoq dotnet index capture.nettrace --output capture.midx --preset full
musoq dotnet inspect capture.midx
$inputFile = (Resolve-Path ./capture.midx).Path
$bindings = @{capture=$inputFile} | ConvertTo-Json -Compress
musoq run ./quality.sql --from-file --params-json $bindings --format json
musoq run ./hotspots.sql --from-file --params-json $bindings --format json
```

## Decide what the recording can support

[Quality](quality.sql) checks provider observations, loss, unresolved leaf methods and
stack coverage. `CoveragePercent` counts observations with a resolved leaf among all
observations of that kind. `measurements(path)` lists retained relations, observed
providers and selected payload fields. A selected field with zero matches differs
from a field omitted during indexing. `NoObservations` alone cannot establish that an
operation never occurred. Inspect `diagnostics` and `eventTypes` for gaps.

A profile index keeps thread samples, allocations, pauses, activities, reachable frames
and basic metadata. Its event headers cover only selected markers. Choose a full index
for CPU samples, waits, contention, collection counts, large-object ticks, JIT or source
mapping. Older full indexes can answer basic queries. Reindex the original to obtain
missing optional details. If the recording lacks events, change the capture settings.

## Find the work

| Question | SQL and interpretation |
|---|---|
| Which paths dominate? | [Hotspots](hotspots.sql) shows exclusive leaves and inclusive frames. Each recursive method counts once per observation. Null leaves remain in the denominator. Separate processes and measurements before ranking. |
| Who calls the method? | [Callers](callers.sql) accepts an additional `method` string. Both `callers` and `callees` match a case-sensitive substring. Check the returned module and qualified method. Edge counts deduplicate recursion within a sample. |
| Which operation is slow? | [Operations](operations.sql) returns activity intervals. Pass its process and endpoints to [phase hotspots](phase.sql) as integer `pid`, `startUs` and `endUs`. Overlap indicates concurrent work. |
| Where do allocations originate? | [Allocators](allocators.sql) attributes sampled bytes to leaf methods and types. `allocationSummary` adds rates and unknown amounts. Large-object counts use the runtime category. Use heap evidence for retention. |
| Did GC suspend execution? | [Pauses](pauses.sql) shows unioned suspension time and nearest-rank percentiles. Collection counts use starts by generation. Missing collections and missing pauses have separate nullable totals. |
| Is the application blocked? | [Blocking](blocking.sql) shows runtime waits and lock contention by thread. Follow up with `waitSummary` or `contentionHotspots`. Summed thread time can exceed wall time. |
| Is the first execution compiling code? | [Startup](startup.sql) groups completed JIT intervals by method and tier. Compare equivalent cold and warm scopes using `jitEvents`. Check `methodVersions` and `inliningDecisions` for recorded evidence. |
| Which lines are involved? | [Source lines](lines.sql) needs additional `assembly` and `symbols` paths. Check the status before using the line number. |
| What changed? | [Comparability](comparability.sql), [hotspot changes](regression.sql) and [operation changes](before-after.sql) accept `baseline` and candidate `capture`. Review lost coverage and unmatched rows before deltas. |

`threadSamples` includes blocked threads. `cpuSamples` requires recorded kernel samples.
Percentages are scoped to one process and measurement. Inclusive shares may add up to
more than 100%. For the complete hierarchy, `callTree(path)` returns root-first nodes.
Join by process, measurement and parent ID within one result. `foldedStacks(path)`
returns semicolon-separated display labels and weights for external renderers.

## Select a window

Append `processId, startUs, endUs` after the normal arguments of a scoped source.
Intervals are half-open in microseconds relative to the recording. Use the same
scope for the competing explanations. Point observations and JIT starts use their
timestamp. Activities, suspensions, waits and contention are clipped to the interval.
`timeline(path, bucketUs)` groups by trace-aligned start time, including interval starts.
Empty buckets have no rows. A process ID is local to one capture.

```sql
select MethodName, ExclusiveSamples, InclusivePercent
from dotnet.hotspots('capture.midx', 1, 0, 1000000)
where Measurement = 'threadSamples'
order by ExclusiveSamples desc
take 10
```

`executionWindows` uses paired activities, including cross-thread completions.
For explicit payload correlation use `markerWindows(path, provider, operation, field)`.
For example, retain both `--payload App:Work/Start:Key` and `--payload App:Work/Stop:Key`
and supply `'App', 'Work', 'Key'`. Use unique keys. Reused overlapping keys, missing
values and unpaired markers can prevent a reliable duration. Check status and the
coverage of both selectors. Never infer ownership from overlapping intervals alone.

## Compare runs

Use the same inputs, work count, runtime settings and sampling configuration.
All comparison sources accept two paths. Append six arguments for independent windows
in baseline then candidate order, each with a process ID, start and exclusive end.
`comparisonQuality` reports capture-wide observation counts and the selected durations.

| Source | Value and useful comparison |
|---|---|
| `compareHotspots` | Exclusive samples and percentage-point changes, with separate inclusive shares |
| `compareAllocations` | Sampled bytes by type and method, rates and shares |
| `compareGc` | Unioned suspension microseconds and share of the interval |
| `compareContention` | Summed thread microseconds by method |
| `compareActivities` | Mean operation duration in microseconds and observed calls |
| `compareJit` | Compiled time in microseconds and compilation count |

Deltas subtract baseline from candidate. Positive means larger. Check units,
denominators and call counts. Only matched rows support a delta. Added and removed
labels remain visible. Missing measurements or ambiguous process and method matches
require investigation. Confirm any proposed improvement in independent unprofiled runs.

## Interpret optional method evidence

`methodVersions` includes recorded method loads and rundown records. Count compilations
using `jitSummary` or `jitEvents` instead. ReJIT IDs, OSR, ReadyToRun and instrumented
tiers describe different properties. An instrumented version cannot prove that dynamic
PGO influenced a later compilation. Unsupported evidence stays null.

`sourceLocations(path, assembly, symbols)` maps stack frames with an IL offset and
matching module identity to a trusted local assembly and Portable PDB. The assembly
and PDB must match each other and the trace. Hidden, absent or invalid sequence points
yield a status without a line. `sourceHotspots` groups leaf samples by source location.
Only document basenames are returned. The reader opens the files supplied by the
caller and does not download symbols or read source text.
