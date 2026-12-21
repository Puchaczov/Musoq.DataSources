using Musoq.Schema;

namespace Musoq.DataSources.System;

/// <summary>
///     Provides the requested schema
/// </summary>
public class SystemSchemaProvider : ICompilationDependencyProvider
{
    /// <summary>Only the stock provider has this build's fixed binding and planning contract.</summary>
    public CompilationDependencyIdentity? CompilationIdentity =>
        GetType() == typeof(SystemSchemaProvider) ? Contract : null;

    private static readonly CompilationDependencyIdentity Contract =
        new(typeof(SystemSchemaProvider).Module.ModuleVersionId.ToString("N"), 2);

    /// <summary>
    ///     Get schema based on provided name
    /// </summary>
    /// <param name="schema">Schema name</param>
    /// <returns>Requested schema</returns>
    public ISchema GetSchema(string schema)
    {
        return new SystemSchema();
    }
}
