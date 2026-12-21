using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using Moq;
using Musoq.Converter;
using Musoq.Evaluator;
using Musoq.Runtime;
using Musoq.Schema;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Tests.Common;

public static class InstanceCreatorHelpers
{
    private static ILoggerResolver DefaultLoggerResolver => new VoidLoggerResolver();

    public static CompiledQuery CompileWithoutSettings(string script, ISchemaProvider provider) =>
        InstanceCreator.CompileForExecution(script, global::System.Guid.NewGuid().ToString("N"),
            provider, DefaultLoggerResolver);

    public static string InspectPhysicalPlan(string script, ISchemaProvider provider) =>
        InstanceCreator.CompileForInspection(script, global::System.Guid.NewGuid().ToString("N"),
            provider, DefaultLoggerResolver, new CompilationOptions(ParallelizationMode.Full,
                usePrimitiveTypeValidation: true)).PhysicalPlanText;

    public static CompiledQuery CompileForExecution(
        string script,
        string assemblyName,
        ISchemaProvider schemaProvider,
        IReadOnlyDictionary<uint, IReadOnlyDictionary<string, string>> environmentVariables,
        ILoggerResolver loggerResolver = null,
        bool directConsumption = false)
    {
        loggerResolver ??= DefaultLoggerResolver;

        var compilationOptions = new CompilationOptions(
            ParallelizationMode.Full,
            usePrimitiveTypeValidation: true,
            sourceRuntimeSettingsResolver: new EnvironmentVariablesRuntimeSettingsResolver(environmentVariables));

        return InstanceCreator.CompileForExecution(
            script,
            assemblyName,
            schemaProvider,
            loggerResolver,
            directConsumption ? compilationOptions.WithDirectConsumption() : compilationOptions);
    }

    private sealed class EnvironmentVariablesRuntimeSettingsResolver(
        IReadOnlyDictionary<uint, IReadOnlyDictionary<string, string>> environmentVariables)
        : ISourceRuntimeSettingsResolver
    {
        public IReadOnlyDictionary<string, string> Resolve(SourceRuntimeSettingsResolutionRequest request)
        {
            return environmentVariables.Values.FirstOrDefault() ?? new Dictionary<string, string>();
        }
    }

    private class VoidLoggerResolver : ILoggerResolver
    {
        public ILogger ResolveLogger()
        {
            var logger = new Mock<ILogger>();

            return logger.Object;
        }

        public ILogger<T> ResolveLogger<T>()
        {
            var logger = new Mock<ILogger<T>>();

            return logger.Object;
        }
    }
}
