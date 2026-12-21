using System.Text;
using System.Text.Json;

internal static class Fixture
{
    internal static void Generate(int size, bool original)
    {
        if (!original)
        {
            using var csv = new StreamWriter("otel100k.csv");
            csv.WriteLine("Id,TimestampNs,ServiceName,SeverityText,SeverityNumber,TraceId,Body");
            for (var i = 0; i < size; i++)
            {
                var service = (i % 4) switch { 0 or 1 => "frontend", 2 => "payment", _ => "store" };
                var trace = i / 4 % 13 == 0 ? "\"\"" : $"id-{i / 4}";
                var body = i / 4 % 5 == 0 ? "failed" : "unfailed";
                csv.WriteLine($"{i},{i + 1},{service},INFO,2,{trace},{body} {new string('x', 128)}");
            }
        }

        foreach (var first in new[] { true, false })
        {
            using var stream = File.Create(first ? "early.json" : "late.json");
            using var json = new Utf8JsonWriter(stream);
            json.WriteStartArray();
            for (var i = 0; i < size; i++)
            {
                json.WriteStartObject();
                if (first) json.WriteNumber("KeepRow", i % 5);
                json.WriteNumber("RowId", i / 2);
                if (i % 3 == 0) json.WriteNull("Name");
                if (i % 3 == 1) json.WriteString("Name", "a\"b");
                json.WriteString("Body", new string('x', 128));
                json.WriteNumber("Value", i);
                json.WriteStartArray("Unused");
                json.WriteStringValue(new string('y', 128));
                json.WriteEndArray();
                if (!first) json.WriteNumber("KeepRow", i % 5);
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }

        foreach (var name in new[] { "early", "late", "absent" })
        {
            Directory.CreateDirectory(name);
            using var file = new StreamWriter($"{name}/source.txt", false, new UTF8Encoding(false));
            for (var i = 0; i < size; i++)
                file.WriteLine(name == "early" && i < 32 || name == "late" && i >= size - 32
                    ? "TODO1 TODO2" : "ordinary text");
        }
    }

    // Expected values are computed without loading a provider.
    internal static IEnumerable<Workload> Cases(int size, bool original)
    {
        var count = original ? 286 : Enumerable.Range(0, size / 4).Count(i => i % 5 == 0 && i % 13 != 0);
        foreach (var kind in new[] { "original", "prefilter" })
            yield return new($"csv-{kind}", File.ReadAllText(kind + ".sql"), "count", [count.ToString()]);

        foreach (var position in new[] { "early", "late" })
        foreach (var wide in new[] { false, true })
        {
            var fields = wide ? "RowId, Name, Body, Value" : "RowId";
            var expected = Enumerable.Range(0, size).Where(i => i % 5 == 1)
                .Select(i => wide ? $"{i / 2}|{(i % 3 == 1 ? "a\"b" : "<null>")}|{new string('x',128)}|{i}" : (i / 2).ToString());
            yield return new($"json-{position}-{(wide ? "wide" : "narrow")}",
                $"select {fields} from json.file('./{position}.json') where KeepRow = 1",
                wide ? "wide" : "narrow", expected.ToArray());
        }
        foreach (var position in new[] { "early", "late", "absent" })
        foreach (var regex in new[] { false, true })
        foreach (var take in new[] { false, true })
        {
            var pattern = regex ? "'TODO[0-9]', (Text: (Mode: 'regex'))" : "'TODO'";
            var expected = Enumerable.Range(position == "early" ? 1 : size - 31, position == "absent" ? 0 : take ? 10 : 32)
                .Select(i => $"source.txt|{i}|2").ToArray();
            yield return new($"search-{position}-{(regex ? "regex" : "literal")}-{(take ? "take" : "all")}",
                $"select Path, LineNumber, OccurrenceCount from search.lines('./{position}', {pattern})" +
                (take ? " take 10" : ""), "search", expected);
        }
        yield return new("git-history", "select Sha from git.commits('./history')", "text", File.ReadAllLines("history.txt"));
        yield return new("git-patch", "select p.Content from git.repository('./history') r " +
            "cross apply r.PatchBetween(r.CommitFrom('HEAD~1'), r.CommitFrom('HEAD')) p",
            "patch", [File.ReadAllText("patch.txt").ReplaceLineEndings("\n").TrimEnd()]);
    }
}

internal sealed record Workload(string Name, string Sql, string Shape, string[] Expected);
