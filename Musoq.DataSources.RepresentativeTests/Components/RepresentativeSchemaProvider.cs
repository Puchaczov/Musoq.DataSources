using Musoq.DataSources.Archives;
using Musoq.DataSources.Git;
using Musoq.DataSources.Json;
using Musoq.DataSources.Os;
using Musoq.DataSources.Roslyn;
using Musoq.DataSources.Search;
using Musoq.DataSources.SeparatedValues;
using Musoq.DataSources.System;
using Musoq.DataSources.Time;
using Musoq.Schema;

namespace Musoq.DataSources.RepresentativeTests.Components;

public class RepresentativeSchemaProvider : ISchemaProvider
{
    internal Func<ISchema, ISchema>? Decorate { get; init; }

    public ISchema GetSchema(string schema)
    {
        var source = Create(schema);
        return Decorate?.Invoke(source) ?? source;
    }

    private static ISchema Create(string schema)
    {
        return schema.ToLowerInvariant() switch
        {
            "#os" or "#disk" => new OsSchema(),
            "#separatedvalues" or "#csv" => new SeparatedValuesSchema(),
            "#time" => new TimeSchema(),
            "#system" => new SystemSchema(),
            "#archives" => new ArchivesSchema(),
            "#json" => new JsonSchema(),
            "#git" => new GitSchema(),
            "#search" => new SearchSchema(),
            "#csharp" => CreateCSharpSchema(),
            _ => throw new Exception($"Schema '{schema}' not found")
        };
    }

    private static ISchema CreateCSharpSchema()
    {
        LifecycleHooks.LoadRequiredDependencies();
        return new CSharpSchema();
    }
}
