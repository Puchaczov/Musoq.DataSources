using System.Diagnostics;
using System.Text.Json;
using Musoq.DataSources.DotNetDiagnostics;
using Musoq.DataSources.DotNetDiagnostics.Reader;

internal static class Matrix
{
    internal static void Run()
    {
        foreach (var size in new[] { 1000, 10000, 50000 })
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".midx");
            try
            {
                void Measure(string name, Func<long> run, int round = 0)
                {
                    using var process = Process.GetCurrentProcess();
                    var cpu = process.TotalProcessorTime;
                    var start = GC.GetTotalAllocatedBytes(true);
                    var timer = Stopwatch.StartNew();
                    var count = run();
                    timer.Stop();
                    Console.WriteLine(
                        JsonSerializer.Serialize(
                            new
                            {
                                size,
                                name,
                                round,
                                count,
                                ms = timer.Elapsed.TotalMilliseconds,
                                cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds,
                                allocated = GC.GetTotalAllocatedBytes(true) - start,
                                bytes = new FileInfo(path).Length,
                            }
                        )
                    );
                }
                Measure("build", () =>
                {
                    Store.WriteIndex(path, false, default, db =>
                    {
                        for (int i = 0; i < size; i++)
                        {
                            db.Add(
                                "allocations",
                                new AllocationRow("a", i % 10, i % 100, i, "Type" + i % 100, 64, i)
                            );
                            db.Add("stackFrames", new FrameRow("a", i, 0, i, "M", "F", "0"));
                            db.Add("dominators", new DominatorRow(0, i, null, i * 64L, 1));
                            if (i < 100)
                                db.Add(
                                    "types",
                                    new TypeRow(0, "Type" + i, size / 100, size * 64 / 100)
                                );
                        }
                    });
                    return size;
                });
                Measure("open", () =>
                {
                    using var db = Store.Read(path, default);
                    return db.Bytes;
                });
                foreach (
                    var (name, sql) in new Dictionary<string, string>
                    {
                        ["wide"] = "select * from @",
                        ["narrow"] = "select TimestampUs from @",
                        ["equal"] = "select TimestampUs from @ where ProcessId=2",
                        ["range"] =
                            "select TimestampUs from @ where TimestampUs>=100 and TimestampUs<200",
                        ["top"] =
                            "select TimestampUs from @ where ProcessId=2 order by TimestampUs desc take 10",
                        ["stack"] =
                            "select f.MethodName from @ a inner join #dotnet.stackFrames(?) f on a.StackId=f.StackId",
                        ["heap"] =
                            "select TypeName, TotalBytes from #dotnet.types(?) order by TotalBytes desc",
                        ["retained"] =
                            "select Address from #dotnet.dominators(?) order by RetainedBytes desc take 20",
                    }
                )
                {
                    if (name is "heap" or "top")
                    {
                        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                            {
                                DataSource = path,
                                Pooling = false,
                            }.ToString()
                        );
                        connection.Open();
                        using var cmd = connection.CreateCommand();
                        if (name == "top")
                        {
                            cmd.CommandText =
                                "explain query plan select TimestampUs from allocations where ProcessId=2 order by TimestampUs desc,rowid limit 10";
                            using var reader = cmd.ExecuteReader();
                            while (reader.Read())
                                Console.WriteLine(
                                    JsonSerializer.Serialize(
                                        new { size, plan = reader.GetString(3) }
                                    )
                                );
                        }
                        else
                        {
                            cmd.CommandText = "update metadata set heap=1";
                            cmd.ExecuteNonQuery();
                        }
                    }
                    using var query = Musoq.Converter.InstanceCreator.CompileForExecution(
                        sql.Replace("@", "#dotnet.allocations(?)").Replace("?", $"r'{path}'"),
                        Guid.NewGuid().ToString(),
                        new DotNetSchemaProvider(),
                        new SilentLogger(),
                        new Musoq.Evaluator.CompilationOptions(
                            Musoq.Evaluator.ParallelizationMode.Full,
                            usePrimitiveTypeValidation: true
                        )
                    );
                    var expected = query.Run().Count();
                    for (int round = 1; round <= 3; round++)
                        Measure(
                            name,
                            () =>
                                query.Run().Count() == expected
                                    ? expected
                                    : throw new InvalidOperationException(name),
                            round
                        );
                }
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
