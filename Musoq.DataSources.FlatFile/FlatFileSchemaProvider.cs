using Musoq.Schema;

namespace Musoq.DataSources.FlatFile;

/// <summary>
///     Provides the requested schema
/// </summary>
public class FlatFileSchemaProvider : ICompilationDependencyProvider
{
    /// <summary>Only the stock provider has this build's fixed binding and planning contract.</summary>
    public CompilationDependencyIdentity? CompilationIdentity =>
        GetType() == typeof(FlatFileSchemaProvider) ? Contract : null;

    private static readonly CompilationDependencyIdentity Contract =
        new(typeof(FlatFileSchemaProvider).Module.ModuleVersionId.ToString("N"), 1);

    /// <summary>
    ///     Get schema based on provided name
    /// </summary>
    /// <param name="schema">Schema name</param>
    /// <returns>Requested schema</returns>
    public ISchema GetSchema(string schema)
    {
        return new FlatFileSchema();
    }
}