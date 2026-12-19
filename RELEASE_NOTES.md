# Datasource releases for Musoq Core 17.1.0

Requires Musoq Core **17.1.0** and .NET 10 for runtime plugin archives.
Upgrade the host Core packages together before installing the new datasource versions.

For offline .NET performance and heap analysis, opt in to the DotNetDiagnostics prerelease.
The other 16 plugins are stable releases.

Each registered datasource is available on NuGet and as a runtime plugin
archive for Windows x64, Linux x64, macOS ARM64, and Alpine x64.

## Versions

| Datasource | Version |
| --- | --- |
| Archives | 6.0.16 |
| CANBus | 4.0.15 |
| Docker | 5.0.15 |
| DotNetDiagnostics | 0.0.1-alpha.1 |
| FlatFile | 8.0.15 |
| Git | 4.0.8 |
| GitHub | 2.0.15 |
| Jira | 2.0.15 |
| Json | 10.0.15 |
| Ollama | 5.0.15 |
| OpenAI | 6.0.15 |
| Os | 9.0.15 |
| Roslyn | 3.0.16 |
| Search | 1.0.13 |
| SeparatedValues | 11.0.12 |
| System | 8.0.15 |
| Time | 8.0.15 |

## Search 2.0.0

Upgrade Search for workloads that scan large UTF-8 files, sparse literal hits, or many literal patterns. This version improves throughput for those workloads and uses bounded buffering for dense match results. Query syntax and row contracts remain compatible, so existing Search queries need no migration. Results depend on the input corpus and host.
