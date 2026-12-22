using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Diagnostics.CodeAnalysis;
using Musoq.DataSources.Search;
using Musoq.DataSources.Search.Entities;
using Musoq.DataSources.Search.Sources;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.Plugins;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;
using Musoq.Schema.Reflection;

namespace Musoq.DataSources.RepresentativeTests.Components;

public sealed class ScanTrace
{
    internal readonly ConcurrentDictionary<string, (SourcePlanRequest Request, SourcePlanResult Result)> Plans = new();
    internal readonly ConcurrentDictionary<string, SourceExecutionPlan> Delivered = new();
    internal readonly ConcurrentDictionary<string, int> Rows = new();
    internal bool OmitJsonLayout { get; init; }

    internal RepresentativeSchemaProvider Provider => new()
    {
        Decorate = s => s is IQueryScopedRowSourceSchema scoped
            ? new Structured(s, scoped, this) : new SearchRecording(s, this)
    };

    internal SourceExecutionPlan Check(string alias)
    {
        var read = Delivered[alias];
        var (request, result) = Plans[alias];
        Console.WriteLine($"{alias} requested {string.Join(",", request.RequiredColumns.Select(c => c.Name))} " +
            $"predicate={request.Predicate} order={request.OrderBy.Count} skip={request.Skip} take={request.Take} " +
            $"requestedComputed={request.RequestedComputedProjections.Count} accepted={read.AcceptedPredicate} computed={read.AcceptedComputedProjections.Count} " +
            $"skip={read.AcceptedSkip} take={read.AcceptedTake} residual={result.ResidualPredicate} " +
            $"order={result.ResidualOrderBy.Count} rows={Rows.GetValueOrDefault(alias)}");
        CollectionAssert.AreEqual(result.AcceptedColumns.ToArray(), read.AcceptedColumns.ToArray());
        Assert.AreEqual(result.AcceptedPredicate, read.AcceptedPredicate);
        Assert.AreEqual(result.AcceptedSkip, read.AcceptedSkip);
        Assert.AreEqual(result.AcceptedTake, read.AcceptedTake);
        Assert.AreEqual(result.AcceptedComputedProjections.Count, read.AcceptedComputedProjections.Count);
        return read;
    }

    private sealed class Structured(ISchema schema, IQueryScopedRowSourceSchema scoped, ScanTrace trace)
        : Recording(schema, trace), IQueryScopedRowSourceSchema
    {
        RowSource<T> IQueryScopedRowSourceSchema.GetQueryScopedRowSource<T, TMaterializer, TArguments>(
            string name, QueryScopedRowSourceRequest request, TArguments arguments)
            => Observe(request.ExecutionContext.Plan,
                scoped.GetQueryScopedRowSource<T, TMaterializer, TArguments>(name, request, arguments));
    }

    // Core constructs typed Search sources directly. Retain the registered contracts
    // and delegate each public constructor to the actual production source.
    private sealed class SearchRecording(ISchema schema, ScanTrace trace) : Recording(schema, trace), ITypedSourceSchema
    {
        public bool TryGetTypedSourceRegistration(string name, out TypedSourceRegistration registration)
        {
            if (!((ITypedSourceSchema)Inner).TryGetTypedSourceRegistration(name, out registration)) return false;
            if (registration.SourceType == typeof(SearchLinesTypedSource))
                registration = new TypedSourceRegistration(registration.Name, typeof(Lines), registration.RowType,
                    registration.Overloads.Select(o => new TypedSourceOverloadDescriptor(o.StableId,
                        typeof(Lines).GetConstructor(o.Constructor.GetParameters().Select(p => p.ParameterType).ToArray())!,
                        o.Contract, o.InjectsExecutionContext)));
            return true;
        }
    }

    public sealed class Lines : RowSource<SearchLine>
    {
        private readonly RowSource<SearchLine> _source;

        public Lines(string root, string pattern, SourceExecutionContext context)
            : this(new SearchLinesTypedSource(root, pattern, context), context.Plan) { }

        public Lines(string root, string pattern, SearchScanOptionsInput options, SourceExecutionContext context)
            : this(new SearchLinesTypedSource(root, pattern, options, context), context.Plan) { }

        private Lines(RowSource<SearchLine> source, SourceExecutionPlan plan)
        {
            var trace = (ScanTrace)plan.Properties[nameof(ScanTrace)]!;
            trace.Delivered[plan.Identity.Alias] = plan;
            _source = new Counted<SearchLine>(source, trace, plan.Identity.Alias);
        }

        public override IEnumerable<IReadOnlyList<SearchLine>> Chunks => _source.Chunks;
    }

    private class Recording(ISchema schema, ScanTrace trace) : ISchema
    {
        protected ISchema Inner => schema;

        protected RowSource<T> Observe<T>(SourceExecutionPlan plan, RowSource<T> source)
        {
            trace.Delivered[plan.Identity.Alias] = plan;
            return new Counted<T>(source, trace, plan.Identity.Alias);
        }

        public SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object?[] parameters)
        {
            var result = schema.TryPlanSource(name, request, parameters);
            if (trace.OmitJsonLayout && result.ExecutionPlan.Properties.ContainsKey("JsonStructuredLayout"))
            {
                var properties = result.ExecutionPlan.Properties.ToDictionary();
                properties.Remove("JsonStructuredLayout");
                result = result with { ExecutionPlan = result.ExecutionPlan with { Properties = properties } };
            }
            if (schema is SearchSchema)
            {
                var properties = result.ExecutionPlan.Properties.ToDictionary();
                properties[nameof(ScanTrace)] = trace;
                result = result with { ExecutionPlan = result.ExecutionPlan with { Properties = properties } };
            }
            trace.Plans[request.Identity.Alias] = (request, result);
            return result;
        }

        public RowSource<T> GetRowSource<T, TArgs>(string name, SourceExecutionContext context, TArgs args)
            where TArgs : struct, ISourceArguments =>
            Observe(context.Plan, schema.GetRowSource<T, TArgs>(name, context, args));

        public string Name => schema.Name;
        public ISchemaTable GetTableByName(string name, SourceMetadataContext context, params object?[] args) =>
            schema.GetTableByName(name, context, args);
        public SourceDescriptor DescribeSource(string name, SourceDescribeContext context, params object?[] args) =>
            schema.DescribeSource(name, context, args);
        public IReadOnlyList<SourceRuntimeSettingRequirement> DescribeSourceRuntimeSettings(
            string name, SourceRuntimeSettingsDescribeContext context, params object?[] args) =>
            schema.DescribeSourceRuntimeSettings(name, context, args);
        public SchemaMethodInfo[] GetRawConstructors(SourceMetadataContext context) => schema.GetRawConstructors(context);
        public SchemaMethodInfo[] GetRawConstructors(string name, SourceMetadataContext context) =>
            schema.GetRawConstructors(name, context);
        public bool TryResolveMethod(string name, Type[] args, Type? entity, [NotNullWhen(true)] out MethodInfo? method) =>
            schema.TryResolveMethod(name, args, entity, out method);
        public bool TryResolveRawMethod(string name, Type[] args, [NotNullWhen(true)] out MethodInfo? method) =>
            schema.TryResolveRawMethod(name, args, out method);
        public bool TryResolveAggregationMethod(string name, Type[] args, Type? entity, [NotNullWhen(true)] out MethodInfo? method) =>
            schema.TryResolveAggregationMethod(name, args, entity, out method);
        public bool TryResolveAggregationMethod(string name, Type[] args, Type? entity, Func<MethodInfo, bool> filter,
            [NotNullWhen(true)] out MethodInfo? method) => schema.TryResolveAggregationMethod(name, args, entity, filter, out method);
        public bool TryResolveWindowFunction(string name, [NotNullWhen(true)] out MethodInfo? method) =>
            schema.TryResolveWindowFunction(name, out method);
        public bool TryResolveWindowFunction(string name, Type[] args, [NotNullWhen(true)] out MethodInfo? method) =>
            schema.TryResolveWindowFunction(name, args, out method);
        public IReadOnlyDictionary<string, IReadOnlyList<MethodInfo>> GetAllLibraryMethods() => schema.GetAllLibraryMethods();
        public ImmutableArray<SqlFunctionDescriptor> GetAllLibraryFunctions() => schema.GetAllLibraryFunctions();
    }

    private sealed class Counted<T>(RowSource<T> inner, ScanTrace trace, string alias) : RowSource<T>
    {
        public override IEnumerable<IReadOnlyList<T>> Chunks
        {
            get
            {
                foreach (var chunk in inner.Chunks)
                {
                    trace.Rows.AddOrUpdate(alias, chunk.Count, (_, rows) => rows + chunk.Count);
                    yield return chunk;
                }
            }
        }
    }
}
