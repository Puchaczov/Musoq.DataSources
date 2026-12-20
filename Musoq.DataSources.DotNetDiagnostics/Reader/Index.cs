using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Musoq.DataSources.DotNetDiagnostics.Reader;

internal sealed partial class Store
{
    internal const int Version = 1;
    internal string Fingerprint { get; private set; } = "";
    internal bool IsHeap { get; private set; }

    internal static void Index(
        string path,
        string output,
        bool overwrite,
        Selection? fields,
        CancellationToken token
    )
        => IndexSelected(path, output, overwrite, fields == null ? [] : [fields], token);

    internal static PayloadCoverage[] IndexSelected(
        string path, string output, bool overwrite, Selection[] fields, CancellationToken token)
    {
        if (path.EndsWith(".midx", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Index the original capture.");
        if (
            string.Equals(
                Path.GetFullPath(path),
                Path.GetFullPath(output),
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new ArgumentException("Choose a different output file.");
        PayloadCoverage[] result = [];
        WriteIndex(output, overwrite, token, db =>
        {
            db.Decode(path, fields.Distinct().ToArray());
            result = db.Coverage ?? [];
            db.Execute("create table payloadCoverage(provider text,event text,field text,matched integer,hint text)");
            foreach (var item in result)
            {
                using var cmd = db.Command("insert into payloadCoverage values (@p,@e,@f,@n,@h)");
                cmd.Parameters.AddWithValue("@p", item.Provider);
                cmd.Parameters.AddWithValue("@e", item.Event);
                cmd.Parameters.AddWithValue("@f", item.Field);
                cmd.Parameters.AddWithValue("@n", item.MatchedRows);
                cmd.Parameters.AddWithValue("@h", (object?)item.IndexedEvent ?? DBNull.Value);
                cmd.ExecuteNonQuery();
            }
        });
        return result;
    }

    internal static void WriteIndex(
        string output,
        bool overwrite,
        CancellationToken token,
        Action<Store> populate
    )
    {
        if (!output.EndsWith(".midx", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a .midx output path.");
        if (!overwrite && File.Exists(output))
            throw new IOException("Output exists. Choose another file or use --overwrite.");
        token.ThrowIfCancellationRequested();
        var staged = Path.GetFullPath(output) + "-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (
                var file = new FileStream(
                    staged,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            ) { }
            using (var db = new Store(staged, false, false, token))
            {
                populate(db);
                foreach (var r in Relation.All)
                foreach (var f in r.Fields)
                {
                    if (
                        f.Name
                        is not (
                            "ProcessId"
                            or "StartUs"
                            or "TimestampUs"
                            or "StackId"
                            or "EventName"
                            or "Address"
                            or "SourceAddress"
                            or "TargetAddress"
                            or "ObjectAddress"
                        )
                    )
                        continue;
                    token.ThrowIfCancellationRequested();
                    var key =
                        f.Name == "ProcessId" && r.Fields.Any(x => x.Name == "TimestampUs")
                            ? "[ProcessId],[TimestampUs] DESC"
                            : $"[{f.Name}]";
                    db.Execute($"create index [{r.Name}_{f.Name}] on [{r.Name}]({key})");
                }
                db.Execute(
                    "create table metadata(version integer, fingerprint text, heap integer)"
                );
                using var meta = db.Command("insert into metadata values (@v,@hash,@heap)");
                meta.Parameters.AddWithValue("@v", Version);
                meta.Parameters.AddWithValue("@hash", db.Fingerprint);
                meta.Parameters.AddWithValue("@heap", db.IsHeap);
                meta.ExecuteNonQuery();
                db.Commit();
            }
            token.ThrowIfCancellationRequested();
            File.Move(staged, output, overwrite);
        }
        finally
        {
            File.Delete(staged);
        }
    }

    internal PayloadCoverage[]? Coverage { get; set; }

    private void Decode(string path, Selection[] selections)
    {
        using var source = File.OpenRead(path);
        if (path.EndsWith(".gcdump", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "A GC summary is not a process dump. Use a Heap or Full dump."
            );
        if (path.EndsWith(".nettrace", StringComparison.OrdinalIgnoreCase) && source.Length < 16)
            throw new InvalidDataException("Truncated EventPipe header.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var block = new byte[65536];
        int n;
        while ((n = source.Read(block)) > 0)
        {
            Token.ThrowIfCancellationRequested();
            hash.AppendData(block, 0, n);
        }
        Fingerprint = Convert.ToHexString(hash.GetHashAndReset());
        IsHeap = !path.EndsWith(".nettrace", StringComparison.OrdinalIgnoreCase);
        if (IsHeap)
            HeapReader.Decode(path, this);
        else
            TraceReader.Decode(path, this, selections);
    }

    private static readonly string RequiredTables = string.Join(
        ",",
        Relation.All.Select(r => $"'{r.Name}'")
    );

    private void ValidateIndex()
    {
        using var meta = Command(
            $"""
            select version,fingerprint,heap from metadata
            where typeof(version)='integer' and typeof(fingerprint)='text'
            and heap in (0,1) and (select count(*) from metadata)=1
            and (select count(*) from sqlite_schema where type='table' and name in ({RequiredTables}))={Relation.All.Length}
            """
        );
        using var reader = meta.ExecuteReader();
        if (!reader.Read() || reader.GetInt64(0) != Version)
            throw new InvalidDataException(
                "Unsupported or incomplete index. Rebuild from the original capture."
            );
        Fingerprint = reader.GetString(1);
        IsHeap = reader.GetBoolean(2);
        reader.Close();
        using var check = Command("select count(*) from sqlite_schema where type='table' and name='payloadCoverage'");
        if ((long)check.ExecuteScalar()! == 0)
            return;
        using var query = Command("select provider,event,field,matched,hint from payloadCoverage");
        using var rows = query.ExecuteReader();
        var items = new List<PayloadCoverage>();
        while (rows.Read())
        {
            Token.ThrowIfCancellationRequested();
            items.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2),
                rows.GetInt64(3), rows.IsDBNull(4) ? null : rows.GetString(4)));
        }
        Coverage = items.ToArray();
    }

    private void Commit()
    {
        _transaction!.Commit();
        _transaction.Dispose();
        _transaction = null;
    }

    internal Dictionary<string, long> Counts()
    {
        var counts = new Dictionary<string, long>();
        foreach (var r in Relation.All)
        {
            using var cmd = Command($"select count(*) from [{r.Name}]");
            counts[r.Name] = (long)cmd.ExecuteScalar()!;
        }
        return counts;
    }
}

internal readonly record struct FilterValue(long Number, string? Text = null);

internal sealed record ReadOptions(Selection? Selection, string[] Columns)
{
    internal IReadOnlyList<Func<string?, bool>> Patterns { get; init; } = [];
    internal (string Name, bool Descending)[] Order { get; init; } = [];
    internal long? Skip { get; init; }
    internal long? Take { get; init; }
    internal string? Where { get; init; }
    internal IReadOnlyList<FilterValue> Parameters { get; init; } = [];
}

internal sealed record PayloadCoverage(
    string Provider, string Event, string Field, long MatchedRows, string? IndexedEvent)
{
    public string? Warning => MatchedRows == 0
        ? "No matching values indexed. Check the recorded provider, event and field names."
        : null;

    internal bool Matches(Selection s) => Provider == s.Provider && Event == s.Event && Field == s.Field;
}
