# Measuring grouped scans

Run the component benchmarks from the repository root with a Release build and the same SDK and CPU budget on both revisions.

```powershell
dotnet run -c Release --project Musoq.DataSources.SeparatedValues.Benchmark -- --filter '*AggregationComponentBenchmarks*' --job short --inProcess
```

Setup generates signed amounts with one to four fractional digits and 512 repeated UTF-8 keys. It checks every result before measurement. Parsing includes addition. The average pair isolates the decimal merge guard. Merging measures one partial containing 128 contributions per operation. The other methods measure one input value per operation.

## Inspecting a recorded execution

Use a local DotNetDiagnostics provider compatible with the host. Bind $capture to an offline trace or a matching profile index. Check event loss, available providers, stack coverage and process count before interpreting samples. These queries assume one workload process. Use a separate capture for each run.

Bind $startUs and $endUs to the measured execution boundaries in microseconds from the start of this trace. Exclude compilation and warmup. Run each SQL block separately.

### Check the sample count and stack coverage

```sql
param(capture: string, startUs: long, endUs: long)
select Count(*) as Samples, Count(s.StackId) as WithStacks
from dotnet.threadSamples($capture) s
where s.TimestampUs >= $startUs and s.TimestampUs < $endUs
```

### Find threads doing partial aggregation

```sql
param(capture: string, startUs: long, endUs: long)
select s.ThreadId, Count(1) as Hits
from dotnet.threadSamples($capture) s
inner join dotnet.stackFrames($capture) f
    on s.TraceId = f.TraceId and s.StackId = f.StackId
where s.TimestampUs >= $startUs and s.TimestampUs < $endUs
    and f.MethodName like '%TryAdd%'
    and f.MethodName like '%PartitionedAggregate%'
group by s.ThreadId
order by Hits desc
```

A hit is a matching stack frame. Repeated frames can contribute several hits per sample. Threads may be blocked or may run at different times. Use untraced runs for elapsed-time comparisons.

### Rank allocation samples

```sql
param(capture: string, startUs: long, endUs: long)
select a.TypeName, Sum(a.AllocationAmountBytes) as SampledBytes, Count(*) as Ticks
from dotnet.allocations($capture) a
where a.TimestampUs >= $startUs and a.TimestampUs < $endUs
group by a.TypeName
order by SampledBytes desc take 15
```

Allocation ticks estimate bytes. An empty result can mean that the trace lacks allocation events. Compare with total managed bytes allocated during the same operation. Check final results, time and allocation on complete queries before attributing an improvement to a component.

## Check extraction, key reuse and empty projections

Run `--filter '*StructuredScan*' --job short --inProcess` with the same project above.
The field cases compare general capture, capture after width validation and general capture
with a typed decimal read. The key cases
start a new pool for each 65,536-row scan and include mixed UTF-8 lengths, ordered and
random keys, a hot subset, and all-distinct input. Setup checks the values before timing.

Use `--filter '*ZeroColumnCeiling*' --job short --inProcess` for a file-read control and an empty projection on
both sides of the parallel scan threshold. Compare allocated bytes per scan alongside
elapsed time. Check that the generated file crosses the threshold before interpreting a
difference as parallel execution.

## Comparing partition scans

Run the Release benchmark with `dotnet run -c Release --project Musoq.DataSources.SeparatedValues.Benchmark -- partition-probe 1000000 wide 4 8`.
The arguments select row count, shape (repeated, distinct, wide or quoted), I/O depth and repetitions.
Each process creates its own input and checks the row count and typed checksum during setup.
The timed passes use a counting consumer. Scan skips field reads while typed delivery reads every selected slot.
Seconds, process CPU seconds, allocated bytes and committed blocks are totals across repetitions.
Empty seconds count gaps between the last outstanding commit and the next partition creation.
They exclude startup and final drain and do not measure individual worker waits.

Use the same inputs and processor budget on each revision, reverse process order on a second pass,
and compare elapsed and CPU time separately. Run the SeparatedValuesPartitionBenchmarks class
through BenchmarkDotNet for allocation and timing distributions.
