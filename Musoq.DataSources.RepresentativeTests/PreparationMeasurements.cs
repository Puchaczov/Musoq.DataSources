using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.Converter;
using Musoq.DataSources.Os;
using Musoq.DataSources.Search;
using Musoq.DataSources.Tests.Common;
using Musoq.Evaluator;
using Musoq.Runtime;
using Musoq.Schema;

namespace Musoq.DataSources.RepresentativeTests;

[TestClass]
[DoNotParallelize]
public sealed class PreparationMeasurements
{
    [TestMethod]
    public void PrepareAndActivate()
    {
        if (global::System.Diagnostics.Debugger.IsAttached) Assert.Inconclusive("Run outside a debugger.");
        var root = Directory.CreateTempSubdirectory("prepare-");
        try
        {
            var path = root.FullName.Replace('\\', '/');
            var file = Path.Combine(root.FullName, "one.txt");
            File.WriteAllText(file, "TODO");
            foreach (var search in new[] { false, true })
            {
                var prefix = search ? "search" : "os";
                var sql = search ? $"select l.LineText from search.lines('{path}', 'TODO') l"
                    : $"select f.Name from os.files('{path}', false) f where f.Extension = '.txt'";
                var create = Factory(search);
                Console.WriteLine(create().GetType().FullName);
                var index = 0;
                foreach (var mode in new[] { "cold", "repeat", "empty", "settings", "profile", "run" })
                {
                    CompiledQuery Compile() => mode switch
                    {
                        "empty" => InstanceCreatorHelpers.CompileForExecution(sql, Guid.NewGuid().ToString(),
                            create(), EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables(new Dictionary<string, string>())),
                        "settings" => InstanceCreatorHelpers.CompileForExecution(sql, Guid.NewGuid().ToString(),
                            create(), EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables()),
                        "profile" => InstanceCreator.CompileForExecution(sql, Guid.NewGuid().ToString(), create(),
                            new SilentLogger(), new CompilationOptions(instrumentationMode: QueryInstrumentationMode.Full)),
                        "cold" => InstanceCreatorHelpers.CompileWithoutSettings(
                            sql.Replace(" from ", $" as Fresh{++index} from "), create()),
                        _ => InstanceCreatorHelpers.CompileWithoutSettings(sql, create())
                    };
                    using var query = Compile();
                    Assert.AreEqual(search ? "TODO" : "one.txt", query.Run().Single().GetValue<string>(0));
                    if (mode == "run")
                        ProviderMeasurement.Run(prefix + "-run", () => query.Run().Single().GetValue<string>(0).Length,
                            search ? 4 : 7, 5);
                    else
                        ProviderMeasurement.Run(prefix + "-" + mode, () =>
                        {
                            using var prepared = Compile();
                            return 1;
                        }, 1);
                }
            }
        }
        finally { root.Delete(true); }
    }

    // The parent archive only has schema classes. Resolve a public adapter once outside timings.
    private static Func<ISchemaProvider> Factory(bool search)
    {
        var schema = search ? typeof(SearchSchema) : typeof(OsSchema);
        var adapter = schema.Assembly.GetType(schema.FullName + "Provider");
        if (adapter == null) return () => new Wrapper(search);
        return global::System.Linq.Expressions.Expression.Lambda<Func<ISchemaProvider>>(
            global::System.Linq.Expressions.Expression.New(adapter)).Compile();
    }

    public sealed class Wrapper(bool search) : ISchemaProvider
    {
        public ISchema GetSchema(string schema) => search ? new SearchSchema() : new OsSchema();
    }

    private sealed class SilentLogger : ILoggerResolver
    {
        public ILogger ResolveLogger() => NullLogger.Instance;
        public ILogger<T> ResolveLogger<T>() => NullLogger<T>.Instance;
    }
}
