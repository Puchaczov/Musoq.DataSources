# Provider qualification matrix

Use these checks alongside schema discovery, parameter binding, empty input, multi-chunk reads, cancellation and early disposal for each method and its overloads. Compare accepted plans with engine-side evaluation before declaring new guarantees.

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

For a repeatable range sample, set `MUSOQ_MEASURE_RANGE=1` and run
`dotnet test Musoq.DataSources.System.Tests -c Release --filter FullyQualifiedName~RangeCharacterization --logger "console;verbosity=detailed"`.
The output records row count, pass, first-row and elapsed time in 100 ns ticks, and total process allocations in bytes. Zero first-row time indicates an empty result. Exclude warmup passes and compare isolated runs on the same machine.
