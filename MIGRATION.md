# Migrate datasources to Musoq Core 18 alpha 2

Use the [version table](RELEASE_NOTES.md) to choose one complete set of host
and datasource packages. Keep a Core 17 installation on its stable packages
until its host has been upgraded. The alpha changes binary contracts.

## Upgrade a host

1. Save the original SQL, settings, plugin versions and a separate copy of the
   current installation. Use an isolated .NET 10 host for the alpha.
2. Pin the host packages `Musoq.Abstractions`, `Musoq.Parser`, `Musoq.Plugins`,
   `Musoq.Schema`, `Musoq.Evaluator` and `Musoq.Converter` to `18.0.0-alpha.2`.
   The Evaluator package supplies `Musoq.Runtime.dll`.
3. Replace each datasource with its matching alpha package or the ZIP for the
   target platform. Keep private helpers inside their packages. Remove stale
   plugin copies from the host's discovery path before restarting.
4. Recompile saved queries from SQL, including queries from alpha 1. Both
   alphas use ordinary artifact format 12 and typed format 10. Keep each
   host's artifacts in a separate cache.
5. Check schema discovery and execute a query through completion. With System
   installed, `select Value from system.range(3l) order by Value` should return
   the three Int64 values 0, 1 and 2. Repeat a representative query against
   your own files or services, including a cancellation test.

The ZIP manifest uses `musoq-runtime-v2` and declares Schema and Plugins in
`[18.0.0-alpha.2,19.0.0)`. For this alpha, select the exact host and provider
versions together. A legacy upper bound of `18.0.0` can admit 18 prereleases
under SemVer. Reject mismatched host majors before loading plugin assemblies.

To roll back, switch to the saved Core 17.2.0 host, restore the stable versions
in the table and reopen the original cache or recompile the saved SQL.

## Update .NET consumers

Use `Musoq.Runtime.CompiledQuery`. Keep it alive until enumeration ends.
Each call to `Run()` returns a single-use stream. Read metadata from
`Columns` and consume the rows once. Another call starts a new execution
and may see different data or repeat external requests.

Given a compiled System query from step 5, use the following loop.

```csharp
using (query)
{
    var result = query.Run();
    Console.WriteLine(result.Columns[0].ColumnName);
    foreach (var row in result)
        Console.WriteLine(row.GetValue<long>(0));
}
```

For asynchronous reads, use `await foreach (var row in query.RunAsync(token))`.
Dispose manual enumerators on early exit. When later code needs indexing or
multiple passes, materialize the required values once with `ToArray()`.
For example, use `query.Run().Select(row => row.GetValue<long>(0)).ToArray()`
for this query.

Handle exceptions around both execution and enumeration. Input errors can
surface while reading later chunks. Read shared diagnostic identities from
`Musoq.Abstractions.Diagnostics` and preserve phase, domain and severity.
Treat cancellation separately from malformed input. Check warnings after
consuming the stream and avoid exposing raw input or credentials in logs.

## Rebuild a provider

Reference matching Schema and Plugins packages and exclude runtime assets.
Use the [authoring guide](MusoqPluginsDevelopment.md) for cancellation,
planning and source ownership. Validate the output against the
[ZIP contract](MusoqDotnetPluginsZipSpecification.md) and check schema
discovery in the destination host.
