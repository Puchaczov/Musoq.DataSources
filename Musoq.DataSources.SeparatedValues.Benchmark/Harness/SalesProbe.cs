using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.DataSources.SeparatedValues.Components.Planning;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;

namespace Musoq.DataSources.SeparatedValues.Benchmark.Harness;

/// <summary>Compiled queries over identical sales records, with expected results calculated before timing.</summary>
internal static class SalesProbe
{
    private const int Customers = 65_537;
    private static readonly DateTime Epoch = new(2025, 1, 1);

    internal static int Run(string directory, int rows, int repetitions, string delimiter, bool patternsOnly)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(repetitions, 1);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var folder = Directory.CreateTempSubdirectory("musoq-sales-");
        try
        {
            Directory.CreateDirectory(directory);
            var sales = Path.Combine(folder.FullName, delimiter == "tab" ? "sales.tsv" : "sales.csv");
            var shops = Path.Combine(folder.FullName, "shops.csv");
            var expected = WriteSales(sales, shops, rows, delimiter == "tab" ? '\t' : ',');
            var source = $"OrdersIn('{SqlPath(sales)}',true,0)";
            var lookup = $"ShopsIn('{SqlPath(shops)}',true,0)";
            var size = new FileInfo(sales).Length;
            var log = Path.Combine(directory, $"sales-{Guid.NewGuid():N}.jsonl");
            using var output = new StreamWriter(log) { AutoFlush = true };
            Console.WriteLine(log);
            if (patternsOnly)
            {
                var countByRegion = $"select Count(*) from {source} where Region";
                void VerifyLondon(List<IReadOnlyRow> result) =>
                    Check(result.Single().GetValue<long>(0) == expected.LondonRows);

                Measure("like", $"{countByRegion} like '%DON'", VerifyLondon);
                Measure("rlike", $"{countByRegion} rlike 'don$'", VerifyLondon);
                Measure("rlike-lookbehind", $"{countByRegion} rlike '(?<=n)don$'", VerifyLondon);
                Measure("like-serial", $"{countByRegion} like '%DON'", VerifyLondon, serial: true);
                return 0;
            }

            var group = $"select Customer, Count(*), Sum(Amount) from {source} group by Customer";
            var filter = $"select Count(*), Sum(Amount) from {source} where Units >= 997";
            var dates = $"select Booked, Region, Count(*), Sum(Amount) from {source} group by Booked, Region";
            var join = $"select Count(*), Sum(s.Amount) from {source} s inner join {lookup} l on s.Shop = l.Shop";
            var count = $"select Count(*) from {source}";

            Measure("count", count, result => Check(result.Single().GetValue<long>(0) == rows));
            Measure("selective", filter, result => expected.Filter.CheckRow(result.Single(), 0));
            Measure("join", join, result => expected.Join.CheckRow(result.Single(), 0));
            Measure("many-keys", group, result => CheckGroups(result, expected.Customer,
                row => row.GetValue<int?>(0)!.Value, 1));
            Measure("date-region", dates, result => CheckGroups(result, expected.Day,
                row => (row.GetValue<DateTime?>(0)!.Value, row.GetValue<string>(1)), 2));
            Measure("concurrent", filter, result => expected.Filter.CheckRow(result.Single(), 0), true);
            return 0;

            void Measure(string name, string select, Action<List<IReadOnlyRow>> verify, bool concurrent = false,
                bool serial = false)
            {
                var declarations = $$"""
                    table Sales { Customer: int?, Shop: int?, Booked: DateTime?, Region: string, Units: int?, Amount: decimal? };
                    table Shops { Shop: int?, Label: string };
                    couple separatedvalues.{{delimiter}} with table Sales as OrdersIn;
                    couple separatedvalues.comma with table Shops as ShopsIn;

                    """;
                var sql = declarations + select;
                var options = new Dictionary<string, string>
                {
                    [SeparatedValuesInferenceOptions.MaximumTimeMillisecondsSettingName] = "1000"
                };
                if (serial) options[SeparatedValuesParallelScanOptions.MaximumParallelismSettingName] = "1";
                var settings = EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables(options);
                using var first = InstanceCreatorHelpers.CompileForExecution(sql, Guid.NewGuid().ToString("N"), new Provider(), settings);
                using var second = concurrent
                    ? InstanceCreatorHelpers.CompileForExecution(sql, Guid.NewGuid().ToString("N"), new Provider(), settings)
                    : null;
                using var process = Process.GetCurrentProcess();
                for (var round = -2; round < repetitions; round++)
                {
                    var before = process.TotalProcessorTime;
                    var allocated = GC.GetTotalAllocatedBytes(true);
                    var start = Stopwatch.GetTimestamp();
                    var other = second is null ? null : Task.Run(() => second.Run().ToList());
                    List<IReadOnlyRow> result;
                    List<IReadOnlyRow>? concurrentResult;
                    try { result = first.Run().ToList(); }
                    finally { concurrentResult = other?.GetAwaiter().GetResult(); }
                    var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
                    var cpuMs = (process.TotalProcessorTime - before).TotalMilliseconds;
                    verify(result);
                    if (concurrentResult is not null)
                        verify(concurrentResult);
                    output.WriteLine(JsonSerializer.Serialize(new
                    {
                        name, round, rows, size, sql, scans = concurrent ? 2 : 1, ms, cpuMs, bytes, groups = result.Count
                    }));
                }
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static string SqlPath(string path) => path.Replace('\\', '/').Replace("'", "''");

    private static Expected WriteSales(string sales, string shops, int rows, char separator)
    {
        var expected = new Expected();
        File.WriteAllText(shops, "Shop,Label\n1,One\n1,Two\n7,Three\n");
        using var output = new StreamWriter(sales);
        output.WriteLine($"Customer{separator}Shop{separator}Booked{separator}Region{separator}Units{separator}Amount");
        string[] regions = ["Łódź", "London", "香港", "Málaga", "Paris"];
        for (var i = 0; i < rows; i++)
        {
            var customer = i % Customers;
            var shop = i % 31;
            var day = Epoch.AddDays(i % 73);
            var region = regions[i % regions.Length];
            if (region == "London")
                expected.LondonRows++;
            int? units = i % 17 == 0 ? null : i % 1000;
            decimal? amount = i % 19 == 0 ? null : (i % 90_001 - 45_000) / (i % 3 == 0 ? 10000m : 100m);
            output.WriteLine(FormattableString.Invariant($"{customer}{separator}{shop}{separator}{day:yyyy-MM-dd}{separator}{region}{separator}{units}{separator}{amount}"));
            Add(expected.Customer, customer, amount);
            Add(expected.Day, (day, region), amount);
            if (units >= 997)
                expected.Filter.Add(amount);
            if (shop is 1 or 7)
                expected.Join.Add(amount);
            if (shop == 1)
                expected.Join.Add(amount);
        }
        return expected;
    }

    private static void Add<TKey>(Dictionary<TKey, Total> groups, TKey key, decimal? amount) where TKey : notnull
    {
        if (!groups.TryGetValue(key, out var total))
            groups.Add(key, total = new Total());
        total.Add(amount);
    }

    private static void CheckGroups<TKey>(List<IReadOnlyRow> rows, Dictionary<TKey, Total> expected,
        Func<IReadOnlyRow, TKey> key, int index) where TKey : notnull
    {
        Check(rows.Count == expected.Count);
        var seen = new HashSet<TKey>();
        foreach (var row in rows)
        {
            var value = key(row);
            Check(seen.Add(value));
            expected[value].CheckRow(row, index);
        }
    }

    private sealed class Expected
    {
        public Dictionary<int, Total> Customer { get; } = [];
        public Dictionary<(DateTime, string), Total> Day { get; } = [];
        public Total Join { get; } = new();
        public Total Filter { get; } = new();
        public long LondonRows { get; set; }
    }

    private sealed class Total
    {
        private long _count;
        private decimal? _sum;

        public void Add(decimal? amount)
        {
            _count++;
            if (amount.HasValue)
                _sum = _sum.GetValueOrDefault() + amount.Value;
        }

        public void CheckRow(IReadOnlyRow row, int index)
        {
            var count = row.GetValue<long>(index);
            var sum = row.GetValue<decimal?>(index + 1);
            if (count != _count || sum != _sum)
                throw new InvalidDataException(
                    $"Expected {_count} orders totaling {_sum?.ToString() ?? "NULL"}, " +
                    $"received {count} totaling {sum?.ToString() ?? "NULL"}.");
        }
    }

    private static void Check(bool success)
    {
        if (!success)
            throw new InvalidDataException("Sales query disagrees with the generated records.");
    }

    private sealed class Provider : SeparatedValuesSchema, ISchemaProvider
    {
        public ISchema GetSchema(string _) => this;
    }
}
