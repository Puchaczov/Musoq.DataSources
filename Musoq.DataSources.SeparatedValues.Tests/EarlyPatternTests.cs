using System;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.DataSources.SeparatedValues.Tests.Infrastructure;
using System.Collections.Generic;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Diagnostics;
using Musoq.Schema.Optimization;
using Musoq.DataSources.SeparatedValues.Components.Planning;
using Musoq.DataSources.SeparatedValues.Components.Contracts;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.DataSources.Structured;

namespace Musoq.DataSources.SeparatedValues.Tests;

[TestClass]
[DoNotParallelize]
public class EarlyPatternTests
{
    private static readonly TimeSpan PatternMatchTimeout = TimeSpan.FromSeconds(2);

    [TestMethod]
    public void SparseSlots_AreClearedAfterMaterializationAndRejection()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".csv");
        File.WriteAllText(path, "Name,Other\n\"keep\"\"one\",other\nreject,other2\n");
        try
        {
            using var kernel = CreateNameKernel(path);
            var projector = kernel.CreateQueryProjector<string, NameMaterializer>();
            using var reader = new SeparatedValuesUtf8Reader(path, (byte)',');
            reader.TryRead(out _);
            Assert.IsTrue(reader.TryRead(out var first));
            Assert.IsTrue(kernel.Prepare(first, 1));
            Assert.AreEqual(1, kernel.ReuseSlots);
            Assert.AreEqual(1, kernel.RetainedDecodedStrings);
            Assert.AreEqual("keep\"one", projector.Materialize(first, 1));
            Assert.AreEqual(0, kernel.RetainedDecodedStrings);
            Assert.IsTrue(reader.TryRead(out var rejected));
            Assert.IsFalse(kernel.Prepare(rejected, 2));
            Assert.AreEqual(0, kernel.RetainedDecodedStrings);
            var malformedPath = path + ".malformed";
            File.WriteAllText(malformedPath, "reject,other,extra\n");
            try
            {
                using var malformed = new SeparatedValuesUtf8Reader(malformedPath, (byte)',');
                Assert.IsTrue(malformed.TryRead(out var bad));
                var failed = false;
                try { kernel.Prepare(bad, 3); }
                catch (StructuredSchemaDriftException) { failed = true; }
                Assert.IsTrue(failed, "Rejected records must still fail width validation.");
                Assert.AreEqual(0, kernel.RetainedDecodedStrings);
            }
            finally { File.Delete(malformedPath); }
        }
        finally { File.Delete(path); }
    }

    private static SeparatedValuesRecordKernel CreateNameKernel(string path)
    {
        var schema = new SeparatedValuesSchema();
        var plan = schema.TryPlanSource("comma", new() { Identity = SourceIdentity.Empty,
            SourceRuntimeSettings = new Dictionary<string, string> { [SeparatedValuesInferenceOptions.MaximumTimeMillisecondsSettingName] = "1000" },
            Predicate = new SourcePredicateRegexMatch(new("Name"), "^keep", PatternMatchTimeout), RequiredColumns = [new("Name"), new("Other")] }, path, true, 0);
        var context = RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan.ExecutionPlan,
            allColumns: [new SchemaColumn("Name", 0, typeof(string)), new SchemaColumn("Other", 1, typeof(string))]);
        var contract = SeparatedValuesSourceContract.From(plan.ExecutionPlan);
        var shape = new QueryRowShape([new QueryRowField(0, 0, "Name", typeof(string), true), new QueryRowField(1, 1, "Other", typeof(string), true)]);
        Assert.IsTrue(SeparatedValuesQueryShapeMapping.TryCreate(contract,
            (StructuredExecutionLayout)plan.ExecutionPlan.Properties[SeparatedValuesPlanning.LayoutPropertyName]!, context.AllColumns, shape, out var mapping, out var reason), reason);
        return SeparatedValuesRecordProgram.CompileQuery(contract, context, mapping!).CreateExecutor();
    }

    [TestMethod]
    public void ShortRegex_MatchesDotNetForAnchorsEscapesAndFallbacks()
    {
        string[] values =
        [
            "", "ab", "AB", "ab\n", "ab\r\n", "ab\n\n", "\nab", "a\nb", "ab$", "ab.", "a\"b", "a^b",
            "ab東京", "café", "Łódź-ab", "ab-ab", "a", "^", "$", " ", "7", "a+b",
            new string('x', 254) + "ab", new string('x', 255) + "ab"
        ];
        foreach (var pattern in new[]
        {
            "ab", "^ab", "ab$", "^ab$", "^", "$", "^$", "", "^a|b$", @"ab\$", @"\Aab\z", @"ab\Z",
            @"ab\.", @"a\+b", @"a\^b", "ab\n$", "a.b", "a.*b", "(?m)^ab$", "(?i)^ab$", "[ab]+",
            "a\"b", "^東京", "é$", "(?<=a)b$", "(?:ab){1,2}", @"\d", " "
        })
        foreach (var negated in new[] { false, true })
        {
            var regex = new Regex(pattern, RegexOptions.None, PatternMatchTimeout);
            var matcher = new SeparatedValuesUtf8Pattern(new SourcePredicateRegexMatch(
                new("Name"), pattern, PatternMatchTimeout, isNegated: negated));
            Assert.AreEqual(negated, matcher.Matches(new SeparatedValuesUtf8Field([], 0, false, false), null, -1));
            foreach (var value in values.Concat(values.Reverse()))
            {
                var encoded = System.Text.Encoding.UTF8.GetBytes(value.Replace("\"", "\"\""));
                var field = new SeparatedValuesUtf8Field(encoded, 0, true, value.Contains('"'));
                Assert.AreEqual(regex.IsMatch(value) != negated, matcher.Matches(field, null, -1, indexed: true),
                    $"{pattern} on {value}");
            }
        }
    }

    [TestMethod]
    public void RepeatedRegex_RespectsCurrentCultureAcrossWorkers()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var matcher = new SeparatedValuesUtf8Pattern(new SourcePredicateRegexMatch(
                new("Name"), "(?i)^i$", PatternMatchTimeout));
            Assert.IsTrue(matcher.Matches(new SeparatedValuesUtf8Field("I"u8, 0, false, false), null, -1));
            System.Threading.Tasks.Parallel.For(0, 64, i =>
            {
                var english = i % 2 == 0;
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(english ? "en-US" : "tr-TR");
                var expected = new Regex("(?i)^i$", RegexOptions.NonBacktracking, PatternMatchTimeout);
                foreach (var text in new[] { "I", "ı", "i", "İ" })
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(text);
                    var field = new SeparatedValuesUtf8Field(bytes, 0, false, false);
                    Assert.AreEqual(expected.IsMatch(text), matcher.Matches(field, null, -1));
                }
            });
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [TestMethod]
    public void RepeatedRegex_ChecksWholeValuesWhenBuffersAndBucketsAreReused()
    {
        var matcher = new SeparatedValuesUtf8Pattern(new SourcePredicateRegexMatch(
            new("Name"), "[02468]$", PatternMatchTimeout));
        var buffer = new byte[8];
        foreach (var count in new[] { 400, 400, 4096, 400 })
        for (var i = 0; i < count; ++i)
        {
            var length = System.Text.Encoding.ASCII.GetBytes(i.ToString(CultureInfo.InvariantCulture), buffer);
            var field = new SeparatedValuesUtf8Field(buffer.AsSpan(0, length), 0, false, false);
            Assert.AreEqual(i % 2 == 0, matcher.Matches(field, null, -1));
        }
    }

    [TestMethod]
    public void IndexedRegex_UsesShortTextBeforeProjectionAndReusesLongDecodedValues()
    {
        var path = Path.GetTempFileName();
        File.WriteAllText(path, "Name,Other\nkeep,x\nskip,x\n");
        try
        {
            using var kernel = CreateNameKernel(path);
            var projector = kernel.CreateQueryProjector<string, NameMaterializer>();
            Assert.IsTrue(kernel.CanFilterIndexed);
            Assert.AreEqual(1, kernel.ReuseSlots);

            void Check(string name, bool expectedMatch, int retained)
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(name + ",x");
                ReadOnlySpan<int> starts = [0, bytes.Length - 1];
                Assert.AreEqual(expectedMatch, kernel.MatchesIndexed(bytes, starts), name);
                Assert.AreEqual(retained, kernel.RetainedDecodedStrings, name);
                if (expectedMatch)
                    Assert.AreEqual(name, projector.MaterializePlain(bytes, starts, 1));
                kernel.ClearRecord();
                Assert.AreEqual(0, kernel.RetainedDecodedStrings);
            }

            Check("skip-Łódź", false, 0);
            Check("keep-東京", true, 0);
            Check("keep" + new string('a', 252), true, 0);
            Check("keep" + new string('b', 253), true, 1);
            Check("keep-after-long", true, 0);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void EscapedPredicateAndOutput_ShareOnlyOverlappingDecodedValues()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".csv");
        File.WriteAllText(path, "Name,Age\n\"keep\"\"value\",1\nreject,2\n");
        try
        {
            var metrics = new PatternWorkMetrics();
            var source = Open(path, metrics, new SourcePredicateLogical(SourcePredicateLogicalOperator.And,
                new SourcePredicateRegexMatch(new("Name"), "^keep", PatternMatchTimeout),
                new SourcePredicateStringMatch(new("Name"), SourceStringMatchKind.Contains, "%value%", "value")));
            CollectionAssert.AreEqual(new[] { "keep\"value" }, source.Chunks.SelectMany(chunk => chunk).ToArray());
            Assert.AreEqual(1L, metrics["Pattern.ReuseSlots"]);
            Assert.AreEqual(2L, metrics["Pattern.DecodedStrings"]);
            Assert.AreEqual(2L, metrics["Pattern.ReusedStrings"]);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void LikeSuffix_RejectsOnEncodedBytesAndProjectsOriginalSpelling()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".csv");
        File.WriteAllText(path, "Name,Age\nNorth.HQ,1\nSão.hQ,2\nsouth-branch,3\n\"East.Hq\",4\n\"West\"\"Tower.Hq\",5\n\"Remote\"\"Branch\",6\n");
        try
        {
            var metrics = new PatternWorkMetrics();
            var source = Open(path, metrics, new SourcePredicateStringMatch(
                new("Name"), SourceStringMatchKind.Suffix, "%.hq", ".hq"));
            CollectionAssert.AreEqual(new[] { "North.HQ", "São.hQ", "East.Hq", "West\"Tower.Hq" },
                source.Chunks.SelectMany(chunk => chunk).ToArray());
            Assert.AreEqual(1L, metrics["Pattern.ReuseSlots"]);
            Assert.AreEqual(0L, metrics["Pattern.DecodedStrings"]);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void EscapedLike_UsesOnlyUnaffectedEdgesAndFallsBackAcrossEscapes()
    {
        foreach (var (encoded, escape, quote) in new[]
        {
            ("a||b||Cd", SeparatedValuesEscapeMode.Double, (byte)'|'),
            ("a||bc||d", SeparatedValuesEscapeMode.Double, (byte)'|'),
            ("a\\|b\\Cd", SeparatedValuesEscapeMode.Backslash, (byte)'|'),
            ("a\\\\bc\\\\d", SeparatedValuesEscapeMode.Backslash, (byte)'|'),
            ("Äß\"\"東京\\a", SeparatedValuesEscapeMode.Double, (byte)'"')
        })
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(encoded);
            var field = new SeparatedValuesUtf8Field(bytes, 0, true, true, escape, quote: quote);
            var decoded = field.Decode();
            foreach (var kind in new[] { SourceStringMatchKind.Prefix, SourceStringMatchKind.Suffix })
            foreach (var needle in new[] { "a", "d", "cd", "a|", "a|b", "|cd", "|d", "\\d", "a\\", "a\\b", "AB", "abcde", "a||bc||d", "a|bc|d" })
            {
                var prefix = kind == SourceStringMatchKind.Prefix;
                var pattern = new SourcePredicateStringMatch(new("Name"), kind, prefix ? needle + "%" : "%" + needle, needle);
                var matcher = new SeparatedValuesUtf8Pattern(pattern);
                var expected = new Regex((prefix ? @"\A" : "") + Regex.Escape(needle) + (prefix ? "" : @"\z"),
                    RegexOptions.IgnoreCase | RegexOptions.Singleline, PatternMatchTimeout);
                Assert.AreEqual(expected.IsMatch(decoded), matcher.Matches(field, null, -1), $"{kind} {encoded} {needle}");
            }
        }
    }

    [TestMethod]
    [DataRow("en-US")]
    [DataRow("tr-TR")]
    [DataRow("az-Latn-AZ")]
    public void LiteralLike_MatchesTheCultureAwareRegexAcrossFieldBoundaries(string culture)
    {
        var original = CultureInfo.CurrentCulture;
        var path = Path.GetTempFileName();
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            string[] values =
            [
                "i", "I", "İ", "ı", "İzmir", "IZMIR", "K", "K", "k", "a.K", "A.K", "東京.k",
                "K.A", "AB", "ab", "cab", "ba", "é", "É", "e\u0301", "a\nb", "ab\n", "a\"b", "",
                new string('x', 254) + "AB", new string('x', 255) + "AB"
            ];
            File.WriteAllLines(path, new[] { "Name,Age" }.Concat(values.Select(value =>
                "\"" + value.Replace("\"", "\"\"") + "\",1")));
            foreach (var (kind, needle) in new[]
            {
                (SourceStringMatchKind.Exact, "i"), (SourceStringMatchKind.Prefix, "I"),
                (SourceStringMatchKind.Exact, "k"), (SourceStringMatchKind.Prefix, "K."),
                (SourceStringMatchKind.Suffix, ".k"), (SourceStringMatchKind.Suffix, "ab"),
                (SourceStringMatchKind.Contains, "i"), (SourceStringMatchKind.Contains, "AB"),
                (SourceStringMatchKind.Contains, "\""), (SourceStringMatchKind.Exact, "é")
            })
            {
                var prefix = kind is SourceStringMatchKind.Prefix or SourceStringMatchKind.Exact;
                var suffix = kind is SourceStringMatchKind.Suffix or SourceStringMatchKind.Exact;
                var pattern = (prefix ? "" : "%") + needle + (suffix ? "" : "%");
                var regex = new Regex((prefix ? @"\A" : "") + Regex.Escape(needle) + (suffix ? @"\z" : ""),
                    RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, PatternMatchTimeout);
                var predicate = new SourcePredicateStringMatch(new("Name"), kind, pattern, needle);
                var source = Open(path, new PatternWorkMetrics(), predicate);
                CollectionAssert.AreEqual(values.Where(value => regex.IsMatch(value)).ToArray(),
                    source.Chunks.SelectMany(chunk => chunk).ToArray(), pattern);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
            File.Delete(path);
        }
    }

    [TestMethod]
    public void RejectedRecord_StillValidatesSampledNumericTail()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".csv");
        File.WriteAllText(path, "Name,Age\nkeep,1\nreject,invalid\n");
        try
        {
            var metrics = new PatternWorkMetrics();
            var source = Open(path, metrics, new SourcePredicateRegexMatch(new("Name"), "^keep", PatternMatchTimeout),
                new Dictionary<string, string> { [SeparatedValuesInferenceOptions.MaximumRowsSettingName] = "1", [SeparatedValuesInferenceOptions.MaximumTimeMillisecondsSettingName] = "1000" });
            var failure = Assert.ThrowsException<FormatException>(() => source.Chunks.ToArray());
            StringAssert.Contains(failure.Message, "Age");
            Assert.AreEqual(2L, metrics["Pattern.DecodedStrings"]);
        }
        finally { File.Delete(path); }
    }

    private static RowSource<string> Open(string path, PatternWorkMetrics metrics, SourcePredicateExpression predicate, IReadOnlyDictionary<string, string>? settings = null)
    {
        var schema = new SeparatedValuesSchema();
        var plan = schema.TryPlanSource("comma", new() { Identity = new("separatedvalues", "s", "s", "comma"), Predicate = predicate,
            RequiredColumns = [new("Name")], SourceRuntimeSettings = settings ?? new Dictionary<string, string>() }, path, true, 0);
        var context = RuntimeV2TestContexts.CreateExecutionContext(allColumns: [new SchemaColumn("Name", 0, typeof(string))],
            executionPlan: plan.ExecutionPlan, sourceRuntimeSettings: settings, sourceDiagnostics: new SourceDiagnostics(metrics));
        return NativeSourceCalls.Query((IQueryScopedRowSourceSchema)schema, SourceArguments.Create(path, SourceArguments.Create(true, SourceArguments.Create(0, SourceArguments.Empty))))
            .Read<string, NameMaterializer>("comma", new QueryScopedRowSourceRequest(context, new QueryRowShape([new QueryRowField(0, 0, "Name", typeof(string), true)])));
    }
    private readonly struct NameMaterializer : IQueryRowMaterializer<string>
    {
        public static string Materialize<TReader>(scoped ref TReader reader) where TReader : IQuerySourceFieldReader, allows ref struct => reader.Read<string>(0);
    }

    [TestMethod]
    public void MeasurePatternSelectivity()
    {
        var path = Path.Combine(Path.GetTempPath(), "musoq-reuse-" + Guid.NewGuid().ToString("N") + ".separatedvalues");
        File.WriteAllText(path, "Name\n" + string.Join("\n", Enumerable.Range(0, 1000).Select(i => "\"" + i.ToString("D4") + "\"\"" + new string('x', 1024) + "\"")));
        try
        {
            var queryPath = path.Replace('\\', '/');
            foreach (var (pattern, expected) in new[] { ("^000", 10), ("^0[0-4]", 500), ("^0", 1000) })
            {
                using var compiled = InstanceCreatorHelpers.CompileForExecution(
                    $"select d.Name from separatedvalues.comma('{queryPath}', true, 0) d where d.Name rlike '{pattern}'",
                    "Reuse_" + Guid.NewGuid().ToString("N"), new CsvSchemaProvider(), EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
                Assert.AreEqual(expected, compiled.Run().Count());
                var allocated = GC.GetTotalAllocatedBytes(true);
                var timer = Stopwatch.StartNew();
                for (var i = 0; i < 5; i++) { var result = compiled.Run().ToList(); Assert.AreEqual(expected, result.Count); }
                timer.Stop();
                Console.WriteLine($"admitted={expected}/1000; iterations=5; elapsedMs={timer.Elapsed.TotalMilliseconds}; allocatedBytes={GC.GetTotalAllocatedBytes(true) - allocated}");
            }
        }
        finally { File.Delete(path); }
    }
}
