# Test .NET performance investigations

Use PowerShell 7 from the repository root with a local Linux x64 Docker engine.
Allow Docker two CPUs and at least 4 GiB of memory. The image build needs access
to Microsoft Container Registry and NuGet on the first run. The test phase runs
offline. Ordinary datasource tests require the .NET 10 SDK and no Docker.

```powershell
dotnet test Musoq.DataSources.DotNetDiagnostics.Tests
dotnet test Musoq.DataSources.DotNetDiagnostics.CommandLineArguments.Tests
./scripts/Test-DotNetDiagnostics.ps1 -Suite Smoke
./scripts/Test-DotNetDiagnostics.ps1 -Scenario LockContention
./scripts/Test-DotNetDiagnostics.ps1 -Suite Full
./scripts/Test-DotNetDiagnostics.ps1 -Scenario SharedGraph -IncludeHeapDumps
./scripts/Test-DotNetDiagnostics.ps1 -Suite Full -IncludeHeapDumps
```

Smoke runs calibration, a mixed runtime trace, a slow counterpart and the Musoq
interval join. Full adds nine paired trace investigations and four more engine
queries. A named scenario runs only its pair. The heap switch enables all six
heap pairs for a suite or the requested heap pair for a named scenario.
Without the switch no process dump is collected. Outside Docker the datasource
and command projects each skip one test that requires controlled trace inputs.

## Compare scan costs

Run the synthetic matrix in Release mode from the repository root.

```powershell
dotnet run -c Release --project Musoq.DataSources.DotNetDiagnostics.Benchmarks -- matrix
```

Compare runs on the same machine with other workloads idle. Each size builds a
temporary synthetic index, measures one reopen and warms each compiled query
before three measured executions. Compare the median elapsed milliseconds and
allocated bytes within each size and query. Check result counts first. Build
and open times are single observations. CPU time has limited resolution for
short queries. The SQLite plan describes the equivalent process timeline query.
The heap cases rank synthetic object summaries and retained sizes. Use the
opt-in Docker heap suite to exercise graph construction.

Docker suite output includes `SCAN` lines for direct and indexed GC pause reads.
The six numbers after the input kind give row count, open time, total time,
process CPU time, managed bytes allocated and SQLite database bytes. Times are
in microseconds. Database size excludes temporary trace conversion files.
Capture timing varies between runs. Compare row counts within the same pair.

## Choose a regression test

| Behavior under test | Where to add the case |
|---|---|
| Relation signatures, CLR nullability, storage | [Contract tests](../../Musoq.DataSources.DotNetDiagnostics.Tests/ContractTests.cs) |
| Activity, GC or JIT ordering | [Correlation](../../Musoq.DataSources.DotNetDiagnostics.Tests/CorrelationTests.cs), [memory](../../Musoq.DataSources.DotNetDiagnostics.Tests/MemoryEventTests.cs) or [execution](../../Musoq.DataSources.DotNetDiagnostics.Tests/ExecutionTests.cs) tests |
| Reachability, ownership or shortest paths | [Graph tests](../../Musoq.DataSources.DotNetDiagnostics.Tests/GraphTests.cs) |
| Corruption, replacement or cancellation | [Index lifecycle tests](../../Musoq.DataSources.DotNetDiagnostics.Tests/IndexLifecycleTests.cs) |
| Planning, filtering or intervals | [Compiled SQL tests](../../Musoq.DataSources.DotNetDiagnostics.Tests/SqlTests.cs) |
| Command grammar, JSON or errors | [Command module tests](../../Musoq.DataSources.DotNetDiagnostics.CommandLineArguments.Tests/ModuleTests.cs) |

Use the [fixture helper](../../Musoq.DataSources.DotNetDiagnostics.Tests/Fixture.cs)
for per-test temporary storage. Give each data row a distinct behavior and
derive the expected values independently. First reproduce a defect with a
focused assertion. Then rerun the affected tests with the fix and check the
real decoder in Docker when changing event mapping.

## Measure coverage

Add `-Coverage` to a suite run to instrument temporary copies of the test
assemblies. The runner prints covered and valid line and branch counts for
each project and discards the reports inside the container. The CLI numbers
exclude linked reader code already measured by the datasource tests.

```powershell
./scripts/Test-DotNetDiagnostics.ps1 -Suite Full -IncludeHeapDumps -Coverage
```

For local synthetic coverage, run the following from the repository root.
Compare the same build configuration and test selection across revisions.
The Docker suite uses Release builds and exercises additional decoding paths.

```powershell
dotnet test Musoq.DataSources.DotNetDiagnostics.Tests --collect:"XPlat Code Coverage" --results-directory .artifacts/coverage/datasource
dotnet test Musoq.DataSources.DotNetDiagnostics.CommandLineArguments.Tests --collect:"XPlat Code Coverage" --results-directory .artifacts/coverage/cli -- 'DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Exclude=[Musoq.DataSources.DotNetDiagnostics.CommandLineArguments]Musoq.DataSources.DotNetDiagnostics.Reader.*'
```

## Read the output

`PASS LockContention METRIC 0 240000` means the control recorded zero
microseconds of overlapping contention and the candidate recorded 240,000.
The numbers are aggregate observations. Compare within a pair. Changes in
machine load, scheduling, runtime and sampling affect values across runs.

Each [trace case](cases.txt) lists the scenario, number of measured operations
and minimum increase. Each [heap case](heaps.txt) lists the scenario and minimum
increase in reachable matching objects. Each [lab query](../../examples/dotnet/lab)
returns a single numeric column. Both original and indexed inputs must return
the same sorted observations including duplicates. The runner sums them for
each side and checks the difference.

| Trace scenario | What the score measures |
|---|---|
| Calibration | Total operation duration in microseconds with a known delay |
| CpuHotspot | Managed thread samples containing HotKernel, including time a thread could be blocked |
| AllocationStorm | Sampled allocation bytes attributed to byte arrays |
| LargeObjects | Sum of reported large object heap sizes across GC snapshots, which can count live bytes repeatedly |
| GcPressure | GC pauses overlapping measured operations |
| LockContention | Microseconds of lock contention overlapping measured operations |
| ThreadPoolStarvation | Maximum sampled worker queue length, with separate worker, wait and task checks |
| ExceptionStorm | InvalidOperationException events |
| AsyncBottleneck | Total operation duration in microseconds for parallel versus sequential requests |
| JitPressure | Generated methods compiled during the measured interval after warm or cold setup |

| Heap scenario | Ownership check |
|---|---|
| MemoryRetention | Strong references keep blocks and their buffers alive |
| EventHandlerLeak | A publisher retains subscribed listeners |
| UnboundedCache | A growing dictionary retains more entries than a bounded one |
| DynamicAssemblyRetention | A collectible load context survives while held |
| SharedGraph | Two branches share a payload dominated by their common owner |
| CyclicReferences | A rooted cycle retains both nodes and an unrooted cycle is collected |

## Interpret Musoq measurements

The `MUSOQ` rows show compilation microseconds, total execution microseconds
for 20 runs, sampled allocation bytes during execution and overlapping GC pause
microseconds during execution. Each query uses 4,096 input rows. The execution
interval includes the first run. Compilation can include one-time setup,
especially for the first query. A zero sample count cannot establish zero
allocation. Use these measurements to choose what to investigate.

| Query | Expected rows per execution |
|---|---:|
| B33_OverlapsJoin | 8,191 |
| B05_Membership | 2,048 |
| B14_Group | 4 |
| B07_EqualityJoin | 4,096 |
| B01_Wide | 4,096 |

Use the [datasource recipes](../../examples/dotnet/README.md) with your own
authorized input to investigate stacks, allocation sites and GC overlap.

## Keep captures private

Build inputs are restricted by [Dockerfile.dockerignore](Dockerfile.dockerignore).
Review changes to the included source before building. Docker caches the image
and build inputs. The capture container uses a fixed hostname, an empty initial
application environment with explicit runtime settings, a non-root user, a
read-only root filesystem and temporary storage. It receives no bind mounts,
Docker socket, host process namespace or network access. The heap collector
targets only the synthetic child started by the runner after its GC checkpoint.

The container discards traces, indexes, dumps and internal logs on removal.
Only scenario identifiers, aggregate measurements and limited test diagnostics
are printed during capture. Docker shares machine resources and temporary
memory can be paged by the host. Use a disposable separate machine if that is
outside your privacy requirements.

Run `./scripts/Test-DiagnosticArtifacts.ps1` before committing. It checks paths
in the Git index, including staged additions. It cannot recognize renamed
captures. Keep all diagnostic binaries out of the repository.

## Troubleshoot and extend

- For a local context error, use a local Docker socket or named pipe and its
  default builder. Explicit Docker host and builder overrides are rejected.
- For a collection failure, check Docker memory and local support for the
  .NET dump helper. Keep collection inside the isolated environment. A blocked
  heap helper fails the requested test.
- For a missing signal, rerun the named pair and check provider keywords in
  [run.sh](run.sh). Check marker pairing and sampling duration before changing
  the threshold. A timeout ends the container after 20 minutes.
- To add a case, implement a matched control and candidate in the
  [benchmark project](../../Musoq.DataSources.DotNetDiagnostics.Benchmarks),
  add a numeric SQL recipe and catalog entry, and update the catalog count
  check in the [runner](../../scripts/Test-DotNetDiagnostics.ps1). Repeat the
  pair and verify that reversing the expected effect fails.
