# Text event execution probe

Run from the DataSources root with the Core packages under review. Use a separate output and
NuGet cache per build if both use the same package version. Verify the loaded Core binaries
before comparing two builds. The probe generates its own single-column UTF-8 CSV files.

~~~powershell
$project = 'Musoq.DataSources.SeparatedValues.Benchmark'
dotnet build $project -c Release
$program = "$project/bin/Release/net10.0/$project.dll"
New-Item .artifacts/text-events -ItemType Directory -Force | Out-Null
dotnet $program text-events .artifacts/text-events 35 > .artifacts/text-events/mixed.jsonl
dotnet $program text-events .artifacts/text-events 120 Fixed 100000 > .artifacts/text-events/fixed.jsonl
~~~

The mixed command runs 1,000, 10,000 and 100,000 rows. The last two optional arguments
select one workload and one of these sizes. Workload names are Scan (raw control),
Delimiter, Escaped, Fixed, Malformed, Optional, Regex and Unicode. Use at least three
measured rounds. Each query first runs 25 warmups. Query compilation, file creation and
result checks are outside the measured interval. Each execution includes the file scan,
conversion, query and full output enumeration. The command checks every result against a
separate count derived from row indices and removes the generated input after use.

Use one fresh process per workload and size for steady-state comparisons. Alternate builds in
both orders and retain all JSON Lines output, including elapsed milliseconds, allocated bytes,
GC counts and result counts. The mixed command helps identify sensitivity to earlier queries,
tiered compilation and collection timing. To profile one query, capture the
Musoq-Observation-Probe event source and bound the trace by events 1 and 2. Instrumented
runs are unsuitable for timing comparisons.

## Sequence and file size controls

Use the same program and output directory as above with a separate JSON Lines file per run.

~~~powershell
foreach ($order in 'reverse','shuffle','repeat','boundary') {
    dotnet $program text-sequence .artifacts/text-events 35 $order > ".artifacts/text-events/$order.jsonl"
}
~~~

Reverse visits sizes and workloads in reverse order. Shuffle uses seed 7301 with the selected
runtime. Repeat compiles and runs the same 10,000-row scan eight times in one process. Boundary
holds the row count at 10,000 and changes the payload width to produce files one byte below,
at and one byte above 1 MiB. It covers plain records and quoted records containing a comma
and escaped quotes. The truncated rows stay truncated. Use the length in bytes, quoted flag and
zero-based sequence within each file to separate observations. Do not pool rounds across cases.

## Diagnosing chunk delivery

Set the process environment variable MUSOQ_CSV_DELIVERY to 1 only in a diagnostic run.
The probe wraps the chunk source and producer. Use the same input and launch sequence as
the uninstrumented run. It requires a fully drained chunk-based query. It does not expose
partition transfer or other specialized source capabilities.

The optional delivery object reports microseconds. Startup runs from execution start to
entry into the producer scan. Producer includes publication, which measures writer calls.
Advance measures the consumer's chunk requests including waits. Drain runs from producer
exit through consumer disposal. These intervals overlap. Compare them individually. A
missing producer or an incomplete drain fails the run. Remove the variable for timing.
