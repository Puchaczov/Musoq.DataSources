# Provider qualification matrix

Use these checks alongside schema discovery, parameter binding, empty input, multi-chunk reads, cancellation and early disposal for each method and its overloads. Compare accepted plans with engine-side evaluation before declaring new guarantees.

## Check a method

Find the complete overload in the [capability matrix](ProviderCapabilities.md).
S means supported, C means conditional, N means intentionally unsupported
and ? means unverified. A missing row is a registration error. An unknown
row count gives the optimizer no usable bound. Unique applies to the whole
natural key. Replay describes the stream, Share permits a single complete
read on first demand, and Identity concerns preparation across stock
provider instances. Check the actual execution plan for selection.

| Evidence | Condition and executable checks |
| --- | --- |
| Inventory | `RegisteredConstructors_HaveExactly112ConcreteAnd15DynamicCases` verifies signatures. Leave untested cells unverified. Live inputs cannot be shared. |
| Range | `SystemRuntimeV2PushdownTests` and `EnumerationReuseTests` cover Value comparisons and the separate dual path. Fixed bounds give the emitted count after accepted filters and paging when representable. An accepted TAKE bounds unresolved input. |
| CAN | `CANBusRuntimeV2ProjectionTests` checks metadata predicates, dynamic signals and native byte order. A direct ID filter can avoid message resolution only after mandatory payload validation. Signal comparisons remain residual. |
| Time | `TimeRuntimeV2PushdownTests` covers DateTime comparisons. Sharing requires complete round-trip instants and a known resolution. Seconds through days use the inclusive tolerance and offset for exact counts with fixed endpoints and proven bounds. Progress counts visited timestamps, excluding steps skipped arithmetically. Calendar steps and exclusions remain iterative. |
| Flat | `FlatFileRuntimeV2PushdownTests` covers LineNumber comparisons and natural ascending order. |
| Path | `CapabilityPlans_RespectKeysAndResidualWork` and `GraphTests` cover retentionPath. Both order keys must survive projection. Ties are allowed. |
| Index | `PlanningTests` and `SqlTests` check relation-specific fields, compatible scalar types and integral ordering. |
| Search | `SearchOrderingAndSlicingTests` covers per-method field selection, residual order and filtering. The audit method filters completed results by text pattern and always completes its count scan. `SearchOrderingAndSlicingTests` checks both order policies, in-flight reads and global demand. A short accepted window bounds published prefixes after filtering. Exhaustion and cancellation have distinct outcomes. |
| CSV | `SeparatedValuesRuntimeV2ProjectionTests` and `ComputedProjectionIntegrationTests` require compatible typed slots. Only complete discovery can establish a total. `CsvProbeTests` checks optional hash membership for unsliced declared scans with one nullable Int32 and string outputs. Keep numeric validation even on rejected rows. |
| JSON | `JsonRuntimeV2ProjectionTests` and `ComputedProjectionIntegrationTests` require a compatible layout. A filter can reduce the discovery count to zero. `JsonTraversalMeasurements` checks last-value replacement during filtering and projection. Verify selective and dense inputs independently. |
| Git payload | `GitPayloadMeasurements` separates raw paths, counts, patch text and blob reads for both backends. `DetachedReadTests` checks query cancellation after outer disposal. Text-first native reads share up to 64 KiB with byte access per blob. |
| OS payload | `OsPayloadMeasurements` compares Name and Length with explicit image metadata. Metadata getters can run before a bounded sort. Repeated reads on one file entity share successful metadata. |
| Patterns | Run the package's `NativePatternTests` for bound string columns, including negation and regex. Entry adds Key and IsDirectory equality and Size comparisons. Line adds integral LineNumber. Names adds selected file and directory equality. Project equality requires an unambiguous project field. Git accepts only the fields in its table-specific filter map, with additional string pattern bindings except on worktrees. |
| Remote | Run `NativePatternTests` with strict mock APIs. Text means a pattern evaluated on returned data. Fields adds method-specific comparisons. Check issue state, commit author and repository visibility on the GitHub request. Check Jira issues separately from comments and projects. Docker filters selected daemon attributes. Provider acceptance alone does not establish a smaller network response. |
| Volatile | Check the dynamic constructor exclusions. Model calls can observe external state and must retain their invocation count. |

Use `PredicateMeasurements` with full profiling to distinguish a missing offer
from a declined term. Inspect the alias and required columns at planning, then
the accepted expression at the actual read. Compare the input to
`ChunkedForEach` with the rows appended after any `PhysicalFilter`.
For a nullable BETWEEN, a single accepted lower bound leaves the upper
comparison in Core. A type mismatch must stay residual. A callable branch
of an OR can prevent the entire offer. Keep the callable's input available
in derived tables and named CTEs. A right-only LEFT JOIN guard belongs in
ON, even if the source can use the same test to reduce its rows.

Clean paging requires a valid nonnegative window and no outstanding filter
or order. Fixed sharing excludes accepted predicates and slices. Check
`CompilationIdentityTests` before relying on a stock provider identity.

## Trace a compiled scan

Use `CompiledScanMeasurements` with `Core18ExecutionTests` for the CSV,
JSON and Search matrix rows. Compare the alias, columns, accepted predicate
and page with the plan at the reader. Count rows in delivered chunks and
compare with an unwrapped execution and its physical operators. Search
requires typed constructor forwarding. Filtering text in Core or sorting
globally must leave TAKE outside the scan.

Check both metadata and observed values when reloading an artifact.
Recompile after CSV header changes or JSON type changes. With the layout
present, incompatible binding raises a schema change diagnostic. Without
a layout, incompatible JSON values can fail at typed conversion instead.
The planner can request a computed projection for an isolated null check
and keep that same computation in Core when combined with a filter.

For matched full and preview comparisons see the
[provider probe instructions](ProviderProbe/README.md).

## Check compilation identity

Use the public stock `OsSchemaProvider` for direct OS compilation in the
default load context. Its scope includes build, platform and culture.
All method signatures and row shapes come from static registrations.
File filters transfer name and extension values, never runtime readers.
A subclass, mutable culture or isolated plugin load requires validation.
Use `PreparationBoundaryTests` and `CompilationIdentityTests` to check
activation and revision changes. `PreparationMeasurements` separates
cold compilation, repeat calls, settings, profiling and reading.

Search declares worker and buffering settings even for default scans.
Keep validation for every call. An empty custom resolver result can allow
emitted code reuse for OS after validation. Supplied settings and profiling
still require the regular path. CSV and JSON shape depends on input, and
DBC columns can change. A host combining providers must cover the whole
set of bindings before exposing an identity. A wrapper that returns the
stock schema alone does not carry its provider identity.

## Check enumeration reuse

`ReuseMeasurements` compares the same compilation with and without the
reuse key. Alpha.2 can summarize fixed integral inputs to eligible quantified
comparisons. A fixed interval can have permission while its string arguments
still prevent selection. Correlated scalar lookup requires the argument-free
form tested in `EnumerationReuseTests`. Outer-dependent bounds, accepted
filters and slices must remain independent. Check the planning result and
execution plan for matching replayability.

`ReuseLifetimeTests` checks first demand, cancellation, disposal, nested and
concurrent executions. `CapabilityPlans_KeepLiveOrUnpinnedSourcesIndependent`
checks refusals. File paths in CSV, JSON, archives, FlatFile, diagnostics and
CAN do not pin the contents. Search and OS can observe changing directory
entries. Roslyn and Git can load new workspace or ref state. Docker, GitHub
and Jira can report distinct remote results and errors. Invoking a model can
have an external effect. Never use a credential or a path as a reuse key.

## Check discovery counts

`DiscoveryCountTests` and `DiscoveryMeasurements` check JSON and separated
values. The estimate describes successful scan output. Subtract accepted
SKIP from the complete count with a floor of zero, then cap it at accepted
TAKE. An accepted filter makes this a maximum with a lower bound of zero.
Exclude residual filters, ordering and pagination from the calculation.
Sampled inference or a stale CSV descriptor can still use an accepted TAKE
as an upper limit. Check the existing snapshot identity again on a new
plan. Changing a file during execution remains subject to layout validation.

Other than the fixed generators, keep unknown totals for live files and
directories, workspaces, refs, frame streams, archives, searched content,
index relations and API results. A partition length, file size, collection
materialized during execution or single response page cannot establish a
planning-time total for all inputs. Run `RemoteCardinalityRemainsUnknownWithoutACountRequest`
to check that GitHub planning performs no remote count.

## Check ordering and uniqueness

Run `OrderMeasurements` and `OrderBoundaryTests`. Inspect the requested
order separately from the guaranteed key. A range or interval advances
one key at a time in a single sequence. FlatFile numbers lines across the
whole stream with checked increments. For retentionPath, dropping the
suffix invalidates the pair and equal depths can occur in one runtime.
An integral ORDER BY on other diagnostics is request-specific.

Git tags accept ascending CanonicalName on request. The provider does
not promise a default key across ref backends. Git accepts clean windows
for tags, remotetags, stashes, worktrees, commits and filehistory. Commit
timestamps can tie. Do not infer global order from traversal in archives,
OS, Roslyn, CAN frames or Search workers. Remote page boundaries and
service-defined sorting can change. JSON and separated values can preserve
record positions while carrying duplicate, null or overlapping data keys.
Keep the engine sort for those keys. A streaming ordered window also needs
the complete unique key and an eligible frame.

## Maintain the matrix

Register new packages in the release catalog and the conformance schema map.
Add a concrete signature with arguments or a dynamic exclusion with a reason.
Define capability conditions in `ProviderCapabilityTests`, splitting overloads
when their contracts differ. Add an executable positive and refusal case
for each new guarantee. Regenerate from the repository root and inspect the
diff. CI checks the file without writing it.

```powershell
$previous = $env:MUSOQ_WRITE_CAPABILITIES
try {
    $env:MUSOQ_WRITE_CAPABILITIES = '1'
    dotnet test Musoq.DataSources.RepresentativeTests -c Release --filter FullyQualifiedName~CapabilityMatrix
} finally { $env:MUSOQ_WRITE_CAPABILITIES = $previous }
dotnet test Musoq.DataSources.RepresentativeTests -c Release --filter FullyQualifiedName~ConcreteDatasourceConformanceTests
```

## Provider checks

| Package slug | Source methods | Focus |
| --- | --- | --- |
| archives | file | Bounded archive and entry lifetimes |
| canbus | messages, separatedvalues, signals | Typed signal decoding and frame filtering |
| docker | containers, images, networks, volumes | Remote daemon, cancellation and paging |
| dotnet | activities, allocations, assemblies, contentions, counters, cpuSamples, diagnostics, dominators, eventPayloads, eventTypes, events, exceptions, finalizers, gcCollections, gcHeapStats, gcPauses, handles, heaps, jit, methods, modules, objects, processes, providers, references, retentionPath, roots, segments, stackFrames, stacks, tasks, threadPool, threadSamples, threads, traces, types, waits | Immutable index only when pinned, inspect row order per relation |
| flatfile | file | Runtime layout and dynamic columns |
| git | blame, branches, commits, filehistory, remotes, remotetags, repository, stashes, status, tags, worktrees | Check tag ordering, mutable refs and worktrees |
| github | branchcommits, branches, commits, issues, pullrequests, releases, repositories | Paged API, credentials and rate limits |
| jira | comments, issues, projects | Paged API and residual issue filters |
| json | file | Dynamic shape and computed projections |
| ollama | llm | Side effects and streaming responses |
| openai | gpt | Side effects and streaming responses |
| os | cultures, currentculture, directories, dirscompare, dlls, drives, encodings, environmentvariables, file, fileattributes, files, metadata, pathinfo, processes, runtime, specialfolders, timezones, zip | Live state, platform differences and handles |
| roslyn | solution | Solution workspace ownership |
| search | audit, bytes, counts, files, lines, many, matches, paths | Traversal order, match delivery and cancellation |
| separatedvalues | comma, delimited, semicolon, tab | Dynamic headers and computed projections |
| system | dual, range | Unique ascending range, deterministic replay and plan reuse |
| time | interval | Unique ascending interval, overflow and plan reuse |

## Reproduce the range comparison

Run from the checkout using PowerShell and unused output directories.

```powershell
$revisions = '25741af8','8f40e563','ed9b98c9'
./scripts/qualification/Measure-Range.ps1 -Revision $revisions -OutputDirectory .artifacts/range-default
./scripts/qualification/Measure-Range.ps1 -Revision $revisions -OutputDirectory .artifacts/range-settings -WithSettings
```

The script overlays the same test on each source archive, builds Release and rotates
the execution order over three rounds. Each test verifies every value and count.
Discard five warmups per round and take the median of 30 retained passes per case.
`samples.csv` records time to first row, complete enumeration and a separate
recompile in 100 ns ticks. First-row time is undefined for empty results.
Allocation covers the whole process during enumeration. Peak working set is
cumulative for the test process and cannot be attributed to an individual query.
Keep the machine idle during collection. Recompile timings include creating a new
provider and assembly name. The custom settings resolver makes the default
compilation reuse path ineligible.

## Local comparison

Windows x64, .NET SDK 10.0.405, input of 100,000 integers. Times are microseconds,
allocations are bytes. Columns compare Core 17, the Core 18 port before the planner
changes and the optimized Core 18 providers, in that order.

| Settings | Result | First row | Total | Allocated | Recompile |
| --- | --- | ---: | ---: | ---: | ---: |
| Default | Upper half | 3264 / 2913 / 285 | 3520 / 4424 / 926 | 5471016 / 4421688 / 3220712 | 1280 / 1248 / 122 |
| Default | Ordered take 16 | 230 / 210 / 234 | 232 / 213 / 236 | 13200 / 12008 / 12008 | 1074 / 877 / 92 |
| Default | Empty | — | 1700 / 2191 / 258 | 2412752 / 2411880 / 11880 | 15874 / 15758 / 90 |
| Resolver | Upper half | 2762 / 1414 / 468 | 3046 / 2586 / 1422 | 5471088 / 4421992 / 3221096 | 43883 / 49709 / 52083 |
| Resolver | Ordered take 16 | 347 / 309 / 318 | 349 / 314 / 326 | 13504 / 12312 / 12312 | 40793 / 48506 / 46626 |
| Resolver | Empty | — | 1215 / 1385 / 386 | 2413056 / 2412184 / 12184 | 45045 / 56344 / 54211 |

Default median process peaks for the last case were 240, 202 and 192 MiB.
The ordered 16-row slice has no clear time improvement. Its per-round medians
overlap and it allocates the same amount as the initial port. Recompilation
with a custom resolver costs more on both Core 18 builds than on Core 17.
Do not bypass settings to obtain a cache hit. Separate first compilation from
repeated execution when investigating this cost.

Use the full signed-range seek tests to detect scanning regressions and the
window test to verify streaming across chunk boundaries. Enumeration reuse
is demonstrated with an argument-free adapter (one open versus eight).
Check integral quantified inputs separately with `ReuseMeasurements`.
Use mock request counts and cancellation tests for remote providers. These
measurements support claims about the range queries only.
