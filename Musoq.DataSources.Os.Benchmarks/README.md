# Measuring file-backed binary queries

Run the Release harness from the DataSources root. Use a fresh directory for each fixture size and reuse the same
files across revisions. The harness writes only when preparing fixtures or exporting inspections. A 1,000-file
fixture occupies approximately 150 MB including the mixed corpus. A 10,000-file fixture occupies 1.5 GB.

```powershell
$project = 'Musoq.DataSources.Os.Benchmarks'
dotnet build $project -c Release
$runner = "$project/bin/Release/net10.0/$project.dll"
$root = '.artifacts/binary-files'
dotnet $runner prepare "$root/small" 1000
dotnet $runner prepare "$root/large" 10000
dotnet $runner prepare "$root/one" 1
foreach ($case in 'Header','Bits','Variable','Conditional','Nested','Malformed','Selective') {
    dotnet $runner sql "$root/small" $case 1 7
    dotnet $runner raw "$root/small" $case 1 7
}
foreach ($case in 'Header','Nested') {
    dotnet $runner sql "$root/large" $case 1 7
    dotnet $runner inspect "$root/small" $case 1 "$root/generated"
}
foreach ($mode in 'enumerate','read','resident') {
    dotnet $runner $mode "$root/small" Header 1 7
}
dotnet $runner full "$root/one" Header 1 7
```

Each file has 10,000 records. Each record contains flags, a channel byte, a signed little-endian 32-bit measurement,
a length byte and zero or one payload bytes. Starting with the second file, every seventeenth mixed file is one byte
short. Malformed uses TryInterpret and rejects every record from that file. The strict queries read the intact corpus.

The last two measurement arguments are the maximum SQL worker count and number of samples. Each process warms up
three times and checks every result against an independent span reader. Compare median wall time in milliseconds and
process-wide allocated bytes for the same mode, runtime, files and worker count. Compare separate process launches
on an idle machine with a warm filesystem cache. Compilation and reference checking are outside the measured interval.
The raw reader includes enumeration, File.ReadAllBytes and parsing. The read control uses pre-enumerated file entities.
Resident SQL uses the same binary layout over preloaded buffers. Full validates every returned field on one file,
including owned byte arrays, using the typed host with primitive-only result validation disabled.

Inspect exports SQL, plans, C# and an assembly for IL inspection. For profiles, collect a separate trace with the
Musoq-Observation-Probe provider enabled and use the CoreProbe observation queries on the interval between events
1 and 2. Keep traced samples out of timing comparisons. Record the exact Core package build and provider revision,
especially when using an isolated local feed for unreleased changes.

## Checking parallel file reductions

Use the same Release binaries and fixture directory across worker counts. Compare each median with its one-worker
counterpart. Run Header, Nested and Malformed at two workers as intermediate controls. Compare all seven cases
at one and four workers. Each process emits its own JSON line. Use the geometric mean of the seven serial-to-parallel
ratios and report individual times, CPU and allocation deltas alongside it.

```powershell
foreach ($workers in 1,2,4) {
    foreach ($case in 'Header','Nested','Malformed') {
        dotnet $runner sql "$root/small" $case $workers 7
    }
}
dotnet $runner inspect "$root/small" Header 4 "$root/parallel"
```

With a compatible Core build, check the execution plan for `OrderedBinaryRead` and the generated C# for
`OrderedBinaryBatches.Read`. The two permissions cover processing independent rows supplied by `os.files` and
concurrent calls to `GetFileBytes`. File enumeration stays serial. Core can select this path for fused binary
batches feeding a global count and an integral sum. It uses up to four readers, or three for projected nested
fields. One-worker execution, unsupported expressions, full instrumentation and full record output use the
ordinary plan. Progress and interpretation observers keep reads serial.
