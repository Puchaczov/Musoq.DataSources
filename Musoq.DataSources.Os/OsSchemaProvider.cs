using System;
using System.Globalization;
using System.Runtime.Loader;
using Musoq.Schema;

namespace Musoq.DataSources.Os;

/// <summary>Provides the stock OS schema for direct compilation in a single-provider host.</summary>
public class OsSchemaProvider : ICompilationDependencyProvider
{
    private static readonly Type ProviderType = typeof(OsSchemaProvider);

    /// <summary>
    /// Identifies the fixed bindings of this build. Custom providers, mutable cultures
    /// and isolated plugin load contexts require normal validation.
    /// </summary>
    public CompilationDependencyIdentity? CompilationIdentity
    {
        get
        {
            var culture = CultureInfo.CurrentCulture;
            if (GetType() != ProviderType || !culture.IsReadOnly || culture.GetType() != typeof(CultureInfo) ||
                AssemblyLoadContext.GetLoadContext(ProviderType.Assembly) != AssemblyLoadContext.Default)
                return null;

            return new CompilationDependencyIdentity(
                $"os/{ProviderType.Module.ModuleVersionId:N}/{Environment.OSVersion.Platform}/{culture.Name}", 1);
        }
    }

    /// <summary>Creates a schema for the current compilation or activation.</summary>
    public ISchema GetSchema(string schema) => new OsSchema();
}
