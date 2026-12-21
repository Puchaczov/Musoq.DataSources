using System;
using System.Collections.Generic;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Managers;
using Musoq.Schema.Optimization;
using Musoq.Schema.Reflection;

namespace Musoq.DataSources.Time;

/// <description>
///     Recognized datasource failures provide structured errors with suggested fixes; supported fallbacks report non-throwing warnings.
///     Provides schema to work with time.
/// </description>
/// <short-description>
///     Provides schema to work with time.
/// </short-description>
/// <project-url>https://github.com/Puchaczov/Musoq.DataSources</project-url>
public class TimeSchema : SchemaBase
{
    private const string Interval = "interval";

    public TimeSchema() : base("time", CreateLibrary())
    {
    }

    public override ISchemaTable GetTableByName(
        string name,
        SourceMetadataContext metadataContext,
        params object[] parameters)
    {
        return name.ToLowerInvariant() switch
        {
            Interval => new TimeTable(),
            _ => throw new NotSupportedException($"Table {name} not found.")
        };
    }

    public override RowSource<T> GetRowSource<T, TArguments>(
        string name,
        SourceExecutionContext executionContext,
        TArguments parameters)
    {
        return name.ToLowerInvariant() switch
        {
            Interval => EnsureSourceType<T, TimeEntity>(name, new TimeSource(
                TimeDiagnostics.ReadDate(parameters.GetValue<string>(0), "startDateTime", 0),
                TimeDiagnostics.ReadDate(parameters.GetValue<string>(1), "stopDateTime", 1),
                parameters.GetValue<string>(2),
                executionContext)),
            _ => throw new NotSupportedException($"Table {name} not found.")
        };
    }

    public override SourceDescriptor DescribeSource(
        string name,
        SourceDescribeContext context,
        params object[] parameters)
    {
        var table = GetTableByName(name, context.MetadataContext, parameters);

        return new SourceDescriptor
        {
            Identity = context.Identity,
            Columns = table.Columns,
            RowType = table.Metadata.TableEntityType,
            Diagnostics = [],
            ContractDiagnostics = []
        };
    }

    public override IReadOnlyList<SourceRuntimeSettingRequirement> DescribeSourceRuntimeSettings(
        string name,
        SourceRuntimeSettingsDescribeContext context,
        params object[] parameters)
    {
        return [];
    }

    public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object[] parameters)
    {
        var plan = TimeSourcePlanner.Plan(name, request);
        // Only fully specified instants are independent of the current date and local time zone.
        if (!name.Equals(Interval, StringComparison.OrdinalIgnoreCase) ||
            parameters is not [string start, string stop, string resolution] ||
            resolution is not ("seconds" or "minutes" or "hours" or "days" or "months" or "years") ||
            !TimeSourcePlanner.TryFixedInstant(start, out var from) ||
            !TimeSourcePlanner.TryFixedInstant(stop, out var to)) return plan;

        if (plan.ResidualPredicate is null &&
            TimeSourcePlanner.TryWindow(from, TimeSource.InclusiveStop(to, resolution), resolution,
                plan.ExecutionPlan, out _, out var count, out _))
            plan = plan with { Cardinality = CardinalityEstimate.Exact(count) };

        if (plan.AcceptedPredicate != null || plan.AcceptedSkip != null || plan.AcceptedTake != null)
            return plan;

        return plan with
        {
            Replayability = RowStreamReplayability.Replayable,
            ExecutionPlan = plan.ExecutionPlan with { Replayability = RowStreamReplayability.Replayable },
            EnumerationReuseKey = $"time.interval({start},{stop},{resolution})"
        };
    }

    public override SchemaMethodInfo[] GetConstructors()
    {
        return [CreateIntervalMethodInfo()];
    }

    public override SchemaMethodInfo[] GetRawConstructors(
        string methodName,
        SourceMetadataContext metadataContext)
    {
        return methodName.ToLowerInvariant() switch
        {
            Interval => [CreateIntervalMethodInfo()],
            _ => throw new NotSupportedException(
                $"Data source '{methodName}' is not supported by time schema. Available data sources: {Interval}")
        };
    }

    public override SchemaMethodInfo[] GetRawConstructors(SourceMetadataContext metadataContext)
    {
        return [CreateIntervalMethodInfo()];
    }

    private static SchemaMethodInfo CreateIntervalMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("startDateTime", typeof(string)),
                ("stopDateTime", typeof(string)),
                ("interval", typeof(string))
            ]);

        return new SchemaMethodInfo(Interval, constructorInfo);
    }

    private static MethodsAggregator CreateLibrary()
    {
        var methodsManager = new MethodsManager();
        var library = new TimeLibrary();

        methodsManager.RegisterLibraries(library);

        return new MethodsAggregator(methodsManager);
    }
}
