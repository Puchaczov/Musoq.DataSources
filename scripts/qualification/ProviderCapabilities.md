# Provider capabilities by registered overload

See [Provider contracts](ProviderContracts.md) for conditions, evidence and regeneration.

| Package | Schema and method | Projection | Computed | Predicate | Natural order | Unique | Paging | Rows | Replay | Share | Identity | Evidence |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| archives | `archives.file(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | C stock | Inventory |
| canbus | `can.messages(String)` | N | N | C metadata | N | N | N | N | ? | N | ? | CAN |
| canbus | `can.signals(String)` | N | N | C metadata | N | N | N | N | ? | N | ? | CAN |
| docker | `docker.containers()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| docker | `docker.images()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| docker | `docker.networks()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| docker | `docker.volumes()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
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
| flatfile | `flatfile.file(String)` | N | N | C integral | S LineNumber ↑ | S | C clean | N | ? | N | C stock | Flat |
| git | `git.repository(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.worktrees(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.tags(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.stashes(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.remotetags(String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.commits(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.branches(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.filehistory(String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.filehistory(String, String, Int32)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.filehistory(String, String, Int32, Int32)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.status(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.remotes(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.blame(String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| git | `git.blame(String, String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| github | `github.repositories()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| github | `github.repositories(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| github | `github.issues(String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| github | `github.pullrequests(String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| github | `github.commits(String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| github | `github.commits(String, String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| github | `github.branchcommits(String, String, String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| github | `github.branches(String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| github | `github.releases(String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| jira | `jira.issues(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| jira | `jira.projects()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| jira | `jira.comments(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.file(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.files(String, Boolean)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.directories(String, Boolean)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.zip(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.processes()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.dlls(String, Boolean)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.dirscompare(String, String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.cultures()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.currentculture()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.encodings()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.timezones()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.runtime()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.drives()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.specialfolders()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.fileattributes()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.environmentvariables()` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.pathinfo(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.metadata(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.metadata(String, Boolean)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| os | `os.metadata(String, Boolean, Boolean)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| search | `search.matches(String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.matches(String, String, SearchMatchOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.many(String, IReadOnlyList<SearchPatternInput>)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.many(String, IReadOnlyList<SearchPatternInput>, SearchManyOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.lines(String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.lines(String, String, SearchScanOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.files(String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.files(String, String, SearchScanOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.counts(String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.counts(String, String, SearchScanOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.paths(String)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.paths(String, SearchPathsOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.bytes(String, String)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.bytes(String, String, SearchBytesOptionsInput)` | C fields | N | C fields | N | N | C clean | N | ? | N | ? | Search |
| search | `search.audit(String, String)` | C fields | N | N | N | N | C clean | N | ? | N | ? | Search |
| search | `search.audit(String, String, SearchScanOptionsInput)` | C fields | N | N | N | N | C clean | N | ? | N | ? | Search |
| roslyn | `roslyn.solution(String)` | ? | ? | ? | ? | ? | ? | N | ? | N | ? | Inventory |
| system | `system.dual()` | N | N | N | N | N | N | N | S | S | C stock | Range |
| system | `system.range(Int64)` | N | N | C integral | S Value ↑ | S | C clean | C bounds | C fixed | C fixed | C stock | Range |
| system | `system.range(Int64, Int64)` | N | N | C integral | S Value ↑ | S | C clean | C bounds | C fixed | C fixed | C stock | Range |
| time | `time.interval(String, String, String)` | N | N | C instant | S DateTime ↑ | S | C clean | C fixed | C fixed | C fixed | ? | Time |
| json | `json.file(String)` | C layout | C layout | C typed | N | N | C clean | C discovery | ? | N | ? | JSON |
| separatedvalues | `separatedvalues.comma(String, Boolean, Int32)` | C layout | C layout | C typed + int probe | N | N | C clean | C complete | ? | N | ? | CSV |
| separatedvalues | `separatedvalues.tab(String, Boolean, Int32)` | C layout | C layout | C typed + int probe | N | N | C clean | C complete | ? | N | ? | CSV |
| separatedvalues | `separatedvalues.semicolon(String, Boolean, Int32)` | C layout | C layout | C typed + int probe | N | N | C clean | C complete | ? | N | ? | CSV |
| separatedvalues | `separatedvalues.delimited(String, String, Boolean, Int32)` | C layout | C layout | C typed + int probe | N | N | C clean | C complete | ? | N | ? | CSV |
| canbus | `can.separatedvalues(String, String)` | C dynamic | N | C frame | N | N | N | N | ? | N | ? | CAN |
| canbus | `can.separatedvalues(String, String, String)` | C dynamic | N | C frame | N | N | N | N | ? | N | ? | CAN |
| canbus | `can.separatedvalues(String, String, String, String)` | C dynamic | N | C frame | N | N | N | N | ? | N | ? | CAN |
| openai | `openai.gpt()` | ? | ? | ? | N | N | ? | ? | ? | N | ? | Volatile |
| openai | `openai.gpt(String)` | ? | ? | ? | N | N | ? | ? | ? | N | ? | Volatile |
| openai | `openai.gpt(String, Int32)` | ? | ? | ? | N | N | ? | ? | ? | N | ? | Volatile |
| openai | `openai.gpt(String, Int32, Single)` | ? | ? | ? | N | N | ? | ? | ? | N | ? | Volatile |
| openai | `openai.gpt(String, Int32, Single, Single, Single)` | ? | ? | ? | N | N | ? | ? | ? | N | ? | Volatile |
| ollama | `ollama.llm(String)` | ? | ? | ? | N | N | ? | ? | ? | N | ? | Volatile |
| ollama | `ollama.llm(String, Decimal)` | ? | ? | ? | N | N | ? | ? | ? | N | ? | Volatile |
