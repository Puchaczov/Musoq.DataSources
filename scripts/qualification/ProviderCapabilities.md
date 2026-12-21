# Provider capabilities by registered overload

See [Provider contracts](ProviderContracts.md) for conditions, evidence and regeneration.

| Package | Schema and method | Projection | Computed | Predicate | Natural order | Unique | Paging | Rows | Replay | Share | Identity | Evidence |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| archives | `archives.file(String)` | N | N | C entry | N | N | N | N | ? | N | C stock | Patterns |
| canbus | `can.messages(String)` | N | N | C metadata | N | N | N | N | ? | N | N | CAN |
| canbus | `can.signals(String)` | N | N | C metadata | N | N | N | N | ? | N | N | CAN |
| docker | `docker.containers()` | N | N | C fields | N | N | ? | N | ? | N | ? | Remote |
| docker | `docker.images()` | N | N | C fields | N | N | ? | N | ? | N | ? | Remote |
| docker | `docker.networks()` | N | N | C fields | N | N | ? | N | ? | N | ? | Remote |
| docker | `docker.volumes()` | N | N | C fields | N | N | ? | N | ? | N | ? | Remote |
| dotnet | `dotnet.processes(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.threads(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.providers(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.eventTypes(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.events(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.eventPayloads(String, String, String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.stacks(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.stackFrames(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.methods(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.modules(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.assemblies(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.jit(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.cpuSamples(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.gcPauses(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.gcHeapStats(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.finalizers(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.counters(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.activities(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.contentions(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.waits(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.tasks(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.threadPool(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.exceptions(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.segments(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.objects(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.types(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.references(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.roots(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.handles(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.dominators(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.retentionPath(String, Int64)` | C fields | N | C fields | C RuntimeId, Depth ↑ | N | N | N | ? | N | C stock | Path |
| dotnet | `dotnet.traces(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.diagnostics(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.heaps(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.allocations(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.threadSamples(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| dotnet | `dotnet.gcCollections(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | C stock | Index |
| flatfile | `flatfile.file(String)` | N | N | C line | S LineNumber ↑ | S | C clean | N | ? | N | C stock | Flat |
| git | `git.repository(String)` | C fields | N | C text | N | N | N | N | ? | N | ? | Patterns |
| git | `git.worktrees(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Patterns |
| git | `git.tags(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Patterns |
| git | `git.stashes(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Patterns |
| git | `git.remotetags(String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Patterns |
| git | `git.commits(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Patterns |
| git | `git.branches(String)` | C fields | N | C fields | N | N | N | N | ? | N | ? | Patterns |
| git | `git.filehistory(String, String)` | C fields | N | C text | N | N | C clean | N | ? | N | ? | Patterns |
| git | `git.filehistory(String, String, Int32)` | C fields | N | C text | N | N | C clean | N | ? | N | ? | Patterns |
| git | `git.filehistory(String, String, Int32, Int32)` | C fields | N | C text | N | N | C clean | N | ? | N | ? | Patterns |
| git | `git.status(String)` | C fields | N | C fields | N | N | N | N | ? | N | ? | Patterns |
| git | `git.remotes(String)` | C fields | N | C fields | N | N | N | N | ? | N | ? | Patterns |
| git | `git.blame(String, String)` | C fields | N | C text | N | N | N | N | ? | N | ? | Patterns |
| git | `git.blame(String, String, String)` | C fields | N | C text | N | N | N | N | ? | N | ? | Patterns |
| github | `github.repositories()` | N | N | C fields | N | N | ? | N | ? | N | ? | Remote |
| github | `github.repositories(String)` | N | N | C fields | N | N | ? | N | ? | N | ? | Remote |
| github | `github.issues(String, String)` | N | N | C fields | N | N | ? | N | ? | N | ? | Remote |
| github | `github.pullrequests(String, String)` | N | N | C fields | N | N | ? | N | ? | N | ? | Remote |
| github | `github.commits(String, String)` | N | N | C fields | N | N | ? | N | ? | N | ? | Remote |
| github | `github.commits(String, String, String)` | N | N | C fields | N | N | ? | N | ? | N | ? | Remote |
| github | `github.branchcommits(String, String, String, String)` | N | N | C text | N | N | ? | N | ? | N | ? | Remote |
| github | `github.branches(String, String)` | N | N | C text | N | N | ? | N | ? | N | ? | Remote |
| github | `github.releases(String, String)` | N | N | C text | N | N | ? | N | ? | N | ? | Remote |
| jira | `jira.issues(String)` | N | N | C fields | N | N | ? | N | ? | N | ? | Remote |
| jira | `jira.projects()` | N | N | C text | N | N | ? | N | ? | N | ? | Remote |
| jira | `jira.comments(String)` | N | N | C text | N | N | ? | N | ? | N | ? | Remote |
| os | `os.file(String)` | N | N | C names | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.files(String, Boolean)` | N | N | C names | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.directories(String, Boolean)` | N | N | C names | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.zip(String)` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.processes()` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.dlls(String, Boolean)` | N | N | C names | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.dirscompare(String, String)` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.cultures()` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.currentculture()` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.encodings()` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.timezones()` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.runtime()` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.drives()` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.specialfolders()` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.fileattributes()` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.environmentvariables()` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.pathinfo(String)` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.metadata(String)` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.metadata(String, Boolean)` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| os | `os.metadata(String, Boolean, Boolean)` | N | N | C text | N | N | N | N | ? | N | C stock | Patterns |
| search | `search.matches(String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.matches(String, String, SearchMatchOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.many(String, IReadOnlyList<SearchPatternInput>)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.many(String, IReadOnlyList<SearchPatternInput>, SearchManyOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.lines(String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.lines(String, String, SearchScanOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.files(String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.files(String, String, SearchScanOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.counts(String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.counts(String, String, SearchScanOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.paths(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.paths(String, SearchPathsOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.bytes(String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.bytes(String, String, SearchBytesOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | N | Search |
| search | `search.audit(String, String)` | C fields | N | C text | N | N | C clean | N | ? | N | N | Search |
| search | `search.audit(String, String, SearchScanOptionsInput)` | C fields | N | C text | N | N | C clean | N | ? | N | N | Search |
| roslyn | `roslyn.solution(String)` | N | N | C project | N | N | N | N | ? | N | ? | Patterns |
| system | `system.dual()` | N | N | N | N | N | N | N | S | S | C stock | Range |
| system | `system.range(Int64)` | N | N | C integral | S Value ↑ | S | C clean | C bounds | C fixed | C fixed | C stock | Range |
| system | `system.range(Int64, Int64)` | N | N | C integral | S Value ↑ | S | C clean | C bounds | C fixed | C fixed | C stock | Range |
| time | `time.interval(String, String, String)` | N | N | C instant | S DateTime ↑ | S | C clean | C fixed | C fixed | C fixed | ? | Time |
| json | `json.file(String)` | C layout | C layout | C typed | N | N | C clean | C page | ? | N | N | JSON |
| separatedvalues | `separatedvalues.comma(String, Boolean, Int32)` | C layout | C layout | C typed + int probe | N | N | C clean | C page | ? | N | N | CSV |
| separatedvalues | `separatedvalues.tab(String, Boolean, Int32)` | C layout | C layout | C typed + int probe | N | N | C clean | C page | ? | N | N | CSV |
| separatedvalues | `separatedvalues.semicolon(String, Boolean, Int32)` | C layout | C layout | C typed + int probe | N | N | C clean | C page | ? | N | N | CSV |
| separatedvalues | `separatedvalues.delimited(String, String, Boolean, Int32)` | C layout | C layout | C typed + int probe | N | N | C clean | C page | ? | N | N | CSV |
| canbus | `can.separatedvalues(String, String)` | C dynamic | N | C frame | N | N | N | N | ? | N | N | CAN |
| canbus | `can.separatedvalues(String, String, String)` | C dynamic | N | C frame | N | N | N | N | ? | N | N | CAN |
| canbus | `can.separatedvalues(String, String, String, String)` | C dynamic | N | C frame | N | N | N | N | ? | N | N | CAN |
| openai | `openai.gpt()` | N | N | N | N | N | N | N | ? | N | ? | Volatile |
| openai | `openai.gpt(String)` | N | N | N | N | N | N | N | ? | N | ? | Volatile |
| openai | `openai.gpt(String, Int32)` | N | N | N | N | N | N | N | ? | N | ? | Volatile |
| openai | `openai.gpt(String, Int32, Single)` | N | N | N | N | N | N | N | ? | N | ? | Volatile |
| openai | `openai.gpt(String, Int32, Single, Single, Single)` | N | N | N | N | N | N | N | ? | N | ? | Volatile |
| ollama | `ollama.llm(String)` | N | N | N | N | N | N | N | ? | N | ? | Volatile |
| ollama | `ollama.llm(String, Decimal)` | N | N | N | N | N | N | N | ? | N | ? | Volatile |
