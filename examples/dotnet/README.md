# Investigate .NET performance with Musoq

Start with the [SQL investigation guide](analysis/README.md) to check measurement quality,
rank methods, isolate an operation and compare runs. Check the installed schema for
available relations and the [host migration guide](../../MIGRATION.md) for compatibility.
Use the packaged CLI module for local inspection and indexing. SQL reads paths on
the server, so give the server access to the files or use a local server.

## Choose an input

Use an existing EventPipe `.nettrace` to investigate time, allocations and runtime
events. For object retention, use a heap-capable .NET process dump from a trusted source.
The reader needs a matching runtime diagnostic component (DAC), operating system and
process architecture. An index created on a compatible machine is portable.

Treat traces, dumps and indexes as private. Even a synthetic application can expose
host information. Keep files outside source control and use a private temporary directory.
Collect only in a disposable test environment with synthetic data when possible.
A heap dump can pause the target and contain credentials and application data.

If a trace is missing, use [dotnet-trace](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-trace)
in the test environment. For example, launch an isolated workload with the runtime,
sampling, contention, exception and counter providers enabled.

```powershell
dotnet-trace collect --profile dotnet-sampled-thread-time --providers 'Microsoft-Windows-DotNETRuntime:0x4004001C019:5,System.Runtime:0:4:EventCounterIntervalSec=1,System.Threading.Tasks.TplEventSource:0xC3:5' -o capture.nettrace -- dotnet Example.dll
```

Append your own EventSource provider to the comma-separated list to capture application
operations. Use paired Start/Stop events with activity IDs. Missing providers cannot
be reconstructed. A normal thread profile estimates sampled thread time, including
blocked threads. Use a CPU profiler when you need actual CPU usage.

For an existing, authorized dump, see [dotnet-dump collection formats](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-dump).
Use Heap or Full. A `.gcdump` is a different format.

## Inspect and query

```powershell
musoq dotnet inspect capture.nettrace
musoq run "select * from #dotnet.providers('capture.nettrace')"
musoq run "select * from #dotnet.diagnostics('capture.nettrace')"
```

Direct reads decode the capture into temporary storage for each source and discard
that storage after enumeration. For repeated queries and joins, create an index
once. Allow extra disk space for the temporary conversion, index and stack tables.

```powershell
musoq dotnet index capture.nettrace --output capture.midx
musoq dotnet inspect capture.midx
musoq run --from-file hot-leaves.sql
```

Run the examples from this directory with the index files accessible at the indicated
paths, or replace the literals with absolute paths such as `r'C:\lab\capture.midx'`.
Use `--overwrite` to replace an existing index after a successful build. Compare
the source SHA-256 with the fingerprint returned by inspect. Rebuild stale or
incompatible indexes from the original capture.

Generic event metadata omits payload values. To access one event field, specify
the provider, event and field with exact casing. To retain that field in an index,
include `--payload Diagnostics-Workload:Operation/Start:iteration` at creation.
Repeat `--payload` to retain additional fields. Identical selectors are stored once.
The index and inspect receipts list each selector in `payloads` with its
`MatchedRows`, optional `Warning` and any known `IndexedEvent` spelling.
For example, if the TPL wait selector reports `TaskWait/Send`, rebuild using
`--payload System.Threading.Tasks.TplEventSource:TaskWait/Send:Behavior`.

Zero matches means no values were stored for that selector. Check spelling,
provider settings and capture loss before drawing conclusions about event counts.
A missing selector requires rebuilding from the capture. SQL reports
`DOTNET.PayloadNotMaterialized` for omitted fields in indexes with coverage.
A null `payloads` in inspect means the index has no selector coverage metadata.

```sql
select e.EventIndex, e.FieldValue
from #dotnet.eventPayloads('capture.nettrace', 'Diagnostics-Workload', 'Operation/Start', 'iteration') e
take 10
```

## Choose a profiling index

Use `musoq dotnet index capture.nettrace --output capture.midx --preset profile`
for sampled thread hotspots, allocation sites, activities and GC pauses. The
profile keeps trace, process, thread and module metadata, capture diagnostics
and the stacks and methods reached by these observations. Use the default
`--preset full` for heap dumps, complete event history and other relations.

Add `--payload` selectors for execution markers. A profile then includes only
the selected fields and event headers for the selected provider/event pairs.
Check `markerEventsOnly` in inspect before using event counts. Queries over
these partial headers produce `DOTNET.MarkerEventsOnly`.

Inspect lists available relations in `retained`. A zero in `counts` means the
relation was indexed with no rows. An omitted relation produces
`DOTNET.NotIndexed` in SQL. Rebuild from the trace using the full preset for
that data. Profiling indexes use format version 2. Use a full index for readers
that accept only version 1. Both formats require temporary conversion space.

## Profile one execution or phase

Start with `musoq dotnet inspect capture.midx`. Use the trace fingerprint as
`trace` and the target process ID as `pid`. Check loss and incomplete interval
diagnostics first. Open spans are excluded. Use a known window for an older
trace without markers.

1. If you have an execution ID, run [execution markers](execution-markers.sql)
   with `capture`, `trace`, `pid`, `provider`, `eventName`, `field` and `execution`.
   Use the same exact selector at index creation. Run for both start and stop
   names when the ID is only in the payload. Pair only unambiguous records in
   the same process, provider and operation.
2. With a header activity ID, pass `activity` to [activity windows](activity-windows.sql)
   alongside `capture`, `trace` and `pid`. Select the desired interval from the
   activity and its direct children. Compare Compile and Execute by running
   the same report once per phase.
3. Bind `startUs` and `endUs` to the chosen trace-relative microseconds. The
   window includes its start and excludes its end. For example, from this
   directory in PowerShell, substitute your process ID and bounds.

```powershell
$path = (Resolve-Path ./capture.midx).Path
$info = musoq dotnet inspect $path | ConvertFrom-Json
$params = @{capture=$path; trace=$info.fingerprint; pid=1234; startUs=1000; endUs=8000} | ConvertTo-Json -Compress
musoq run ./window-leaves.sql --from-file --params-json $params
```

| Report | Interpretation |
|---|---|
| [Leaf methods](window-leaves.sql) | Depth-zero frames for managed thread samples. Null symbols include unknown stacks. |
| [Inclusive methods](window-inclusive.sql) | Each sampled stack contributes once per method even under recursion. Duplicate samples remain separate. |
| [Allocation types and sites](window-allocations.sql) | Allocation ticks grouped by type and leaf site. Byte totals are estimates. |
| [GC pauses](window-pauses.sql) | Each pause contributes only its intersection with the window. |

These reports measure process and time overlap. Concurrent requests can share
the same observations. Avoid attributing them exclusively to an execution or
adding totals across overlapping windows. Managed thread samples measure
sampled thread time. Use `dotnet.cpuSamples` separately for kernel CPU samples.

## Choose a query

| Question | Query | Interpretation |
|---|---|---|
| Which methods appear at sample leaves? | [Hot leaves](hot-leaves.sql) | Compare matched capture durations and sample rates. |
| Which callers appear in stacks? | [Inclusive frames](inclusive-frames.sql) | Recursive frames can occur multiple times per sample. |
| Where does Musoq spend sampled time? | [Musoq and Roslyn stacks](musoq-stacks.sql) | Inspect methods in the captured modules. Internal query phases are not inferred. |
| Which calls took longest? | [Slow operations](slow-operations.sql) | Use StartUs and EndUs to narrow the investigation to a single interval. |
| What allocated during those calls? | [Allocation windows](operation-allocations.sql) | Includes all threads of the process. Concurrent calls may include the same tick. |
| Where did exceptions originate? | [Exception sites](exception-sites.sql) | Includes only throws with a recorded leaf frame. |
| Which types occupy the heap? | [Type totals](heap-types.sql) | Compare shallow byte totals with retained owners to distinguish volume from ownership. |
| Which types and sites drive allocation? | [Allocation sites](allocation-sites.sql) | Amounts represent allocation ticks. This join excludes missing stacks. |
| Which operations coincide with GC pauses? | [GC overlap](gc-overlap.sql) | Temporal overlap alone does not establish cause. Nested spans may count the same pause repeatedly. |
| Which threads contend? | [Contention](contention.sql) | Summed thread durations may exceed wall time. |
| Did the worker pool change? | [Worker events](workers.sql) | Look for worker growth near the latency increase. |
| Which exceptions recur? | [Throws](exceptions.sql) | Includes handled exceptions. |
| Which modules incurred compilation work? | [JIT](jit.sql) | Compare cold runs separately from warm runs. |
| Are assembly load events accumulating? | [Assemblies](assemblies.sql) | Confirm retention with a heap graph. |
| Did an operation get slower? | [Comparison](compare.sql) | Use matched workloads in baseline.midx and capture.midx. Only common operation names appear. |
| What retains memory? | [Heap owners](heap-owners.sql) | Create heap.midx from a dump. Retained bytes include the owner and shared objects can belong to a higher dominator. |
| How is an object reachable? | [Root path](heap-path.sql) | Replace 4 with the object's decimal address from the same dump. |

## Interpret the results

Use TraceId, ProcessId and where relevant RuntimeId for joins. Match points with
`TimestampUs >= StartUs and TimestampUs < EndUs`. Intervals are half-open and
relative to one capture. Never join relative clocks from different captures.
Use ActivityId for cross-thread operations. Endpoint threads do not prove
continuous execution on that thread.

Check diagnostics and eventTypes before interpreting an empty result. Missing
samples and incomplete spans may reflect the capture configuration or event loss.
An unresolved frame has no reliable method name. Retention analysis uses strong
roots and dependent references, omits unreachable objects and excludes incomplete
graphs when detected. DominatedObjectCount includes the owner. The path query
returns up to 1,024 nodes closest to the target on a shortest path. A first depth
above zero indicates truncation. Group by RuntimeId when a dump contains multiple
runtimes. Object addresses must never be compared across dumps.
