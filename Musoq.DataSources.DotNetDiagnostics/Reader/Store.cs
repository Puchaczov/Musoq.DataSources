using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace Musoq.DataSources.DotNetDiagnostics.Reader;

internal sealed record Relation(string Name, Type Row, bool Heap = false)
{
    internal PropertyInfo[] Fields { get; } = Row.GetProperties();
    internal static readonly Relation[] All =
    [
        new("processes", typeof(ProcessRow)),
        new("threads", typeof(ThreadRow)),
        new("providers", typeof(ProviderRow)),
        new("eventTypes", typeof(EventTypeRow)),
        new("events", typeof(EventRow)),
        new("eventPayloads", typeof(PayloadRow)),
        new("stacks", typeof(StackRow)),
        new("stackFrames", typeof(FrameRow)),
        new("methods", typeof(MethodRow)),
        new("modules", typeof(ModuleRow)),
        new("assemblies", typeof(AssemblyRow)),
        new("jit", typeof(JitRow)),
        new("cpuSamples", typeof(SampleRow)),
        new("gcPauses", typeof(PauseRow)),
        new("gcHeapStats", typeof(HeapStatsRow)),
        new("finalizers", typeof(FinalizerRow)),
        new("counters", typeof(CounterRow)),
        new("activities", typeof(SpanRow)),
        new("contentions", typeof(SpanRow)),
        new("waits", typeof(SpanRow)),
        new("tasks", typeof(TaskRow)),
        new("threadPool", typeof(WorkerRow)),
        new("exceptions", typeof(ExceptionRow)),
        new("segments", typeof(SegmentRow), true),
        new("objects", typeof(ObjectRow), true),
        new("types", typeof(TypeRow), true),
        new("references", typeof(ReferenceRow), true),
        new("roots", typeof(RootRow), true),
        new("handles", typeof(HandleRow), true),
        new("dominators", typeof(DominatorRow), true),
        new("retentionPath", typeof(PathRow), true),
        new("traces", typeof(TraceRow)),
        new("diagnostics", typeof(DiagnosticRow)),
        new("heaps", typeof(HeapRow), true),
        new("allocations", typeof(AllocationRow)),
        new("threadSamples", typeof(SampleRow)),
        new("gcCollections", typeof(CollectionRow)),
    ];

    internal static Relation Find(string name) =>
        All.SingleOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Unknown #dotnet relation '{name}'.");
}

internal sealed partial class Store : IDisposable
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<
        Type,
        PropertyInfo[]
    > Properties = new();
    private readonly SqliteConnection _db;
    private readonly Dictionary<string, SqliteCommand> _inserts = new();
    private SqliteTransaction? _transaction;
    private readonly string? _temporary;
    internal CancellationToken Token { get; }
    internal long Bytes => new FileInfo(_db.DataSource).Length;

    private Store(string file, bool readOnly, bool temporary, CancellationToken token)
    {
        Token = token;
        _temporary = temporary ? file : null;
        _db = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = file,
                Pooling = false,
                Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            }.ToString()
        );
        try
        {
            _db.Open();
            Execute("pragma trusted_schema=off");
            if (readOnly)
            {
                ValidateIndex();
                return;
            }
            _transaction = _db.BeginTransaction();
            foreach (var r in Relation.All)
            {
                var fields = r.Fields.Select(f => $"[{f.Name}] {StorageType(f.PropertyType)}");
                Execute($"create table [{r.Name}] ({string.Join(",", fields)})");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static string StorageType(Type type) =>
        type == typeof(string) || type == typeof(DateTime) ? "text"
        : (Nullable.GetUnderlyingType(type) ?? type) == typeof(double) ? "real"
        : "integer";

    private SqliteCommand Command(string sql)
    {
        var cmd = _db.CreateCommand();
        cmd.Transaction = _transaction;
        cmd.CommandText = sql;
        return cmd;
    }

    internal void Execute(string sql)
    {
        using var cmd = Command(sql);
        cmd.ExecuteNonQuery();
    }

    internal static Store Temporary(CancellationToken token) =>
        new(Path.GetTempFileName(), false, true, token);

    internal string? Target { get; private set; }

    internal bool Wants(string name) => Retains(name) && (Target == null || Target == name);

    internal static Store Read(
        string path,
        CancellationToken token,
        Selection? selection = null,
        Relation? target = null,
        Selection[]? payloads = null
    )
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Choose a local .nettrace or managed dump file.", path);
        token.ThrowIfCancellationRequested();
        if (path.EndsWith(".midx", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return new Store(path, true, false, token);
            }
            catch (SqliteException e)
            {
                throw new InvalidDataException(
                    "Invalid index. Rebuild from the original capture.",
                    e
                );
            }
        }
        var store = Temporary(token);
        try
        {
            store.Target = target?.Name == "diagnostics" ? null : target?.Name;
            store.Decode(path, payloads ?? (selection == null ? [] : [selection]));
            store.Commit();
            return store;
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    internal IEnumerable<int> StackIds(string table)
    {
        using var cmd = Command($"select distinct StackId from [{table}] where StackId is not null");
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
            yield return rows.GetInt32(0);
    }

    internal long DecodedRows { get; private set; }
    internal long Frames { get; private set; }
    internal long Objects { get; private set; }

    // Optional evidence never participates in the raw table inventory or profile preset.
    internal bool HasEvidence(string name)
    {
        using var cmd = Command("select 1 from sqlite_schema where type='table' and name=@name");
        cmd.Parameters.AddWithValue("@name", name);
        return cmd.ExecuteScalar() != null;
    }

    internal void Evidence<T>(string name, T row) where T : class
    {
        if (Profile || Target != null)
            return;
        if (!_inserts.ContainsKey(name))
        {
            var fields = typeof(T).GetProperties().Select(f => $"[{f.Name}] {StorageType(f.PropertyType)}");
            Execute($"create table [{name}] ({string.Join(",", fields)})");
        }
        Insert(name, row);
    }

    internal void Add(string name, object row)
    {
        if (!Retains(name))
            return;
        DecodedRows++;
        if (name == "stackFrames")
            Frames++;
        if (name == "objects")
            Objects++;
        Token.ThrowIfCancellationRequested();
        if (row is HeapRow)
            IsHeap = true;
        Insert(name, row);
    }

    private void Insert(string name, object row)
    {
        var properties = Properties.GetOrAdd(row.GetType(), t => t.GetProperties());
        if (!_inserts.TryGetValue(name, out var cmd))
        {
            cmd = Command(
                $"insert into [{name}] values ({string.Join(",", properties.Select(f => "@" + f.Name))})"
            );
            foreach (var field in properties)
                cmd.Parameters.AddWithValue("@" + field.Name, DBNull.Value);
            _inserts.Add(name, cmd);
        }
        for (int i = 0; i < properties.Length; i++)
            cmd.Parameters[i].Value = properties[i].GetValue(row) ?? DBNull.Value;
        cmd.ExecuteNonQuery();
    }

    internal IEnumerable<T> Rows<T>(
        Relation relation,
        ReadOptions? options = null,
        long? address = null
    )
    {
        var ordinals = new int[relation.Fields.Length];
        var columns = new List<string>();
        for (int i = 0; i < ordinals.Length; i++)
        {
            var name = relation.Fields[i].Name;
            if (
                options?.Columns is { Length: > 0 }
                && !options.Columns.Contains(name, StringComparer.OrdinalIgnoreCase)
            )
            {
                ordinals[i] = -1;
                continue;
            }
            ordinals[i] = columns.Count;
            columns.Add($"[{name}]");
        }
        if (columns.Count == 0)
            columns.Add("1");
        using var command = Command($"select {string.Join(",", columns)} from [{relation.Name}]");
        if (address.HasValue)
        {
            // Indexed parent links make a bounded path lookup independent of the number of unrelated objects.
            command.CommandText = $"""
                with recursive chain as (
                  select *,0 as hops from retentionPath where Address=@address
                  union all
                  select p.*,c.hops+1 from retentionPath p join chain c
                    on c.ParentAddress=p.Address and c.RuntimeId=p.RuntimeId where c.hops<1023
                ) select {string.Join(",", columns)} from chain
                """;
            command.Parameters.AddWithValue("@address", address.Value);
        }
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var filters = new List<string>();
        if (options?.Where is string sql)
        {
            filters.Add(sql);
            for (int i = 0; i < options.Patterns.Count; i++)
            {
                var match = options.Patterns[i];
                _db.CreateFunction<string?, bool>("matches" + (i + 1), value =>
                {
                    try
                    {
                        Token.ThrowIfCancellationRequested();
                        return match(value);
                    }
                    catch (Exception error)
                    {
                        // SQLite wraps callback exceptions. Restore the original Core timeout or cancellation at the reader boundary.
                        failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(
                            error
                        );
                        throw;
                    }
                });
            }
            for (int i = 0; i < options.Parameters.Count; i++)
            {
                var value = options.Parameters[i];
                command.Parameters.AddWithValue(
                    "@p" + (i + 1),
                    value.Text is null ? value.Number : value.Text
                );
            }
        }

        if (options?.Selection is Selection s && relation.Name == "eventPayloads")
        {
            filters.Add("ProviderName=@provider and EventName=@event and FieldName=@field");
            command.Parameters.AddWithValue("@provider", s.Provider);
            command.Parameters.AddWithValue("@event", s.Event);
            command.Parameters.AddWithValue("@field", s.Field);
        }
        if (filters.Count > 0)
            command.CommandText += " where " + string.Join(" and ", filters);
        if (address.HasValue)
            command.CommandText += " order by RuntimeId,Depth";
        else if (options != null)
        {
            var keys = options.Order.Select(o =>
                $"[{relation.Fields.Single(f => f.Name == o.Name).Name}] {(o.Descending ? "desc" : "asc")}"
            );
            if (options.Order.Length > 0 || options.Skip != null || options.Take != null)
                command.CommandText += " order by " + string.Join(",", keys.Append("rowid"));
            if (options.Skip != null || options.Take != null)
            {
                command.CommandText += " limit @limit offset @offset";
                command.Parameters.AddWithValue("@limit", options.Take ?? -1);
                command.Parameters.AddWithValue("@offset", options.Skip ?? 0);
            }
        }
        SqliteDataReader Open()
        {
            try
            {
                return command.ExecuteReader();
            }
            catch (SqliteException) when (failure != null)
            {
                failure.Throw();
                throw;
            }
        }
        using var reader = Open();
        var create = Readers<T>.Cache.GetOrAdd(relation.Row, BuildReader<T>);
        bool Next()
        {
            try
            {
                return reader.Read();
            }
            catch (SqliteException) when (failure != null)
            {
                failure.Throw();
                throw;
            }
        }
        while (Next())
        {
            Token.ThrowIfCancellationRequested();
            yield return create(reader, ordinals);
        }
    }

    // A single delegate per row type keeps the cache bounded even for arbitrary projections.
    private static class Readers<T>
    {
        internal static readonly System.Collections.Concurrent.ConcurrentDictionary<
            Type,
            Func<SqliteDataReader, int[], T>
        > Cache = new();
    }

    private static Func<SqliteDataReader, int[], T> BuildReader<T>(Type row)
    {
        var reader = Expression.Parameter(typeof(SqliteDataReader));
        var map = Expression.Parameter(typeof(int[]));
        var ctor = row.GetConstructors().Single();
        Expression Read(ParameterInfo parameter, int index)
        {
            var ordinal = Expression.ArrayIndex(map, Expression.Constant(index));
            var type = parameter.ParameterType;
            var valueType = Nullable.GetUnderlyingType(type) ?? type;
            var absent = Expression.OrElse(
                Expression.LessThan(ordinal, Expression.Constant(0)),
                Expression.Call(reader, nameof(SqliteDataReader.IsDBNull), null, ordinal)
            );
            Expression value = Expression.Call(reader, "Get" + valueType.Name, null, ordinal);
            if (valueType == typeof(DateTime))
                value = Expression.Call(
                    typeof(DateTime),
                    nameof(DateTime.SpecifyKind),
                    null,
                    value,
                    Expression.Constant(DateTimeKind.Utc)
                );
            return Expression.Condition(
                absent,
                Expression.Default(type),
                Expression.Convert(value, type)
            );
        }
        return Expression
            .Lambda<Func<SqliteDataReader, int[], T>>(
                Expression.New(ctor, ctor.GetParameters().Select(Read)),
                reader,
                map
            )
            .Compile();
    }

    public void Dispose()
    {
        foreach (var command in _inserts.Values)
            command.Dispose();
        _transaction?.Dispose();
        _db.Dispose();
        if (_temporary != null)
            File.Delete(_temporary);
    }
}
