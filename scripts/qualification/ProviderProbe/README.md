# Compare provider execution

Run from the checkout with PowerShell 7.2 or newer, Git and the repository SDK.
Use one idle machine and a fresh output directory. Supply full or abbreviated
commit IDs for sources that use a matched host and provider set.

```powershell
$revisions = '25741af8','8ea0038e','2154c9a9'
./scripts/qualification/Measure-Providers.ps1 -Revision $revisions -OutputDirectory .artifacts/provider-comparison
./scripts/qualification/Measure-Providers.ps1 -Revision HEAD -OutputDirectory .artifacts/provider-check -VerifyOnly -Size 64
```

The runner archives each revision's providers, shared code and test helpers.
The same probe builds against the native result API of each revision.
Each round rotates the execution order. Use `-Prefix json-`, `-Prefix csv-`,
`-Prefix search-` or `-Prefix git-` to restrict the query set.
The independent discovery measurements still exercise both structured sources.

## Inputs and checks

* The two [trace queries](https://github.com/Puchaczov/Musoq/issues/236)
  use the same seven-column UTF-8 CSV. Every generated group of four records
  has two frontend records, one payment and one store. Every fifth group
  contains the failure word and every thirteenth group has a blank trace.
  The expected count includes only nonblank failing groups.
  Supply `-OriginalExport <path>` only for the matching 100,000-row export
  from that issue. This selects the 286-trace oracle. Keep the output
  directory private because it contains a copy of the input.
* JSON checks narrow and wide projections with early and late filter
  properties. Expected output includes typed numbers, escaped strings,
  missing fields and explicit nulls. Search checks paths, line numbers
  and occurrences for single-file literal and regex scans.
* The generated four-commit Git history has a fixed identity and dates.
  Git CLI supplies the reference commit IDs and patch independently.
  Results are compared as multisets, with duplicate counts preserved.
* The probe validates all rows outside the timed section. Measured reads
  use typed getters, a checksum and a count. Run the verification command
  after changing a query or the generator. A mismatch fails the process.

## Interpreting samples

`manifest.json` records source revisions, resolved versions, process settings
and fixture hashes. Per-round JSON lines contain exact SQL and raw samples.
Negative pass numbers are warmups. The summary gives medians, quartiles
and process-wide allocation deltas. One tick is 100 ns.
To regenerate the summary, run
`./scripts/qualification/Summarize-Providers.ps1 -Directory .artifacts/provider-comparison`.

Initial preparation includes any first-use costs in the process. Repeated
preparation includes a fresh provider and the test settings resolver.
Discovery uses a previously unseen path and a warm filesystem. It excludes
file copying. The runner fixes the .NET processor count at one and leaves
OS affinity unchanged.

Each read includes the call to Run and disposal of its enumerator.
Core 17 can materialize all rows before returning, so its first read measures
caller-visible latency and cannot isolate streaming startup. Preview stops
after ten rows. Empty executions have no first-row time. Compare full reads
for throughput and keep diagnostics out of timing runs.
Use the CSV cases for [#69](https://github.com/Puchaczov/Musoq.DataSources/issues/69),
JSON for [#68](https://github.com/Puchaczov/Musoq.DataSources/issues/68),
Search for [#67](https://github.com/Puchaczov/Musoq.DataSources/issues/67)
and Git for [#76](https://github.com/Puchaczov/Musoq.DataSources/issues/76).

## Measure one change

Use the same fixture overlay on both Git trees. Pass the parent commit
first and a staged tree from `git write-tree` for the candidate. Give
each run an unused output directory.

```powershell
./scripts/qualification/Measure-Issue.ps1 -Revision HEAD -Project Musoq.DataSources.System.Tests -Filter 'FullyQualifiedName~RangePlanningMeasurements' -Fixture Musoq.DataSources.System.Tests/RangePlanningMeasurements.cs -OutputDirectory .artifacts/range-plan
```

Compare the overlay hashes and expected checksums before interpreting
`samples.csv`. Each probe discards three warmups and keeps ten measurements.
Ticks and process-wide allocated bytes are per operation. Inspect
`test.log` for physical plans and separately profiled executions.
