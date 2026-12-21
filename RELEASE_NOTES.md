# Datasource releases for Musoq Core 17.2.0

Requires Musoq Core **17.2.0** and .NET 10 for runtime plugin archives.
Upgrade the host Core packages together before installing the new datasource versions.

Install DotNetDiagnostics 0.1.0 from the stable channel for offline .NET performance and heap analysis.
When creating a diagnostic index, use `--preset profile` for profiling observations or keep the default `full` preset for all relations.

Each registered datasource is available on NuGet and as a runtime plugin
archive for Windows x64, Linux x64, macOS ARM64, and Alpine x64.

## Versions

| Datasource | Version |
| --- | --- |
| Archives | 6.0.17 |
| CANBus | 4.0.16 |
| Docker | 5.0.16 |
| DotNetDiagnostics | 0.1.0 |
| FlatFile | 8.0.16 |
| Git | 4.0.9 |
| GitHub | 2.0.16 |
| Jira | 2.0.16 |
| Json | 10.0.16 |
| Ollama | 5.0.16 |
| OpenAI | 6.0.16 |
| Os | 9.0.16 |
| Roslyn | 3.0.17 |
| Search | 2.0.1 |
| SeparatedValues | 11.0.13 |
| System | 8.0.16 |
| Time | 8.0.16 |

## Search 2.0.0

Upgrade Search for workloads that scan large UTF-8 files, sparse literal hits, or many literal patterns. This version improves throughput for those workloads and uses bounded buffering for dense match results. Query syntax and row contracts remain compatible, so existing Search queries need no migration. Results depend on the input corpus and host.
