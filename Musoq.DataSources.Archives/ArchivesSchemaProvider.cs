using Musoq.Schema;

namespace Musoq.DataSources.Archives;

/// <summary>
///     Provides the requested schema
/// </summary>
public class ArchivesSchemaProvider : ICompilationDependencyProvider
{
    /// <summary>Only the stock provider has this build's fixed binding and planning contract.</summary>
    public CompilationDependencyIdentity? CompilationIdentity =>
        GetType() == typeof(ArchivesSchemaProvider) ? Contract : null;

    private static readonly CompilationDependencyIdentity Contract =
        new(typeof(ArchivesSchemaProvider).Module.ModuleVersionId.ToString("N"), 1);

    /// <summary>
    ///     Get schema based on provided name
    /// </summary>
    /// <param name="schema">Schema name</param>
    /// <returns>Requested schema</returns>
    public ISchema GetSchema(string schema)
    {
        return new ArchivesSchema();
    }
}