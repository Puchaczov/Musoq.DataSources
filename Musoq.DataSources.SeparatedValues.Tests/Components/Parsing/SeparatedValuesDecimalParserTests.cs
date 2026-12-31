#nullable enable

using System;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Musoq.DataSources.SeparatedValues.Components.Parsing;

namespace Musoq.DataSources.SeparatedValues.Tests.Components.Parsing;

[TestClass]
public class SeparatedValuesDecimalParserTests
{
    [DataTestMethod]
    [DataRow("0.0")]
    [DataRow("-0.0000")]
    [DataRow("+10.0123400")]
    [DataRow("99999999.9")]
    [DataRow("9.999999999")]
    [DataRow("0000000.01")]
    [DataRow("1.234x")]
    [DataRow("--1.2")]
    [DataRow("-9.9")]
    [DataRow("+12.50")]
    [DataRow(".5")]
    [DataRow("1.")]
    [DataRow("79228162514264337593543950335")]
    [DataRow("79228162514264337593543950335.0")]
    [DataRow("0.0000000000000000000000000001")]
    [DataRow("79228162514264337593543950336")]
    [DataRow("1e2")]
    [DataRow("1.2.3")]
    public void TryParse_MatchesUtf8Parser(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var expectedSuccess = Utf8Parser.TryParse(bytes, out decimal expected, out var consumed) &&
                              consumed == bytes.Length;

        var actualSuccess = SeparatedValuesDecimalParser.TryParse(bytes, out var actual);

        Assert.AreEqual(expectedSuccess, actualSuccess, text);
        if (expectedSuccess)
        {
            Assert.AreEqual(expected, actual, text);
            Assert.AreEqual(expected.Scale, actual.Scale, text);
        }
    }

    [TestMethod]
    public void FiniteDouble_FractionAndFallbackMatchUtf8ParserBits()
    {
        string[] samples =
        [
            "", "+", "-", ".", ".0", "-.0", "0.", "-0.00", "+0.12345678", "99999999.9", "1.234567890",
            "000000000.0", "1.2.3", "123_456", "1,23", " 12", "12 ", "-.5e+2", "1E-324", "5E-324",
            "-1e-500", "1e309", "1.7976931348623157E308", "NaN", "Infinity", "-Infinity", "é", "12\0",
            "0.49999999999999994", "9007199254740993", "1.2345678901234567890123456789"
        ];
        foreach (var sample in samples)
            VerifyDouble(sample);

        var random = new Random(6579);
        for (var length = 1; length <= 9; length++)
        for (var point = 0; point <= length; point++)
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var digits = random.Next(1_000_000_000).ToString("D9", CultureInfo.InvariantCulture)[..length];
            var sign = (iteration % 3) switch { 0 => "-", 1 => "+", _ => "" };
            VerifyDouble(sign + digits.Insert(point, "."));
        }
    }

    private static void VerifyDouble(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var success = Utf8Parser.TryParse(bytes, out double expected, out var consumed) &&
                      consumed == bytes.Length && double.IsFinite(expected);
        Assert.AreEqual(success, SeparatedValuesDecimalParser.TryParseFiniteDouble(bytes, out var actual), text);
        if (success)
            Assert.AreEqual(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(actual), text);
        else
            Assert.AreEqual(0d, actual, text);
    }

    [TestMethod]
    public void TryParse_RandomPlainDecimals_MatchesInvariantDecimalParser()
    {
        var random = new Random(13_731);
        for (var iteration = 0; iteration < 10_000; iteration++)
        {
            var whole = random.NextInt64(0, 1_000_000_000_000);
            var fraction = random.Next(0, 1_000_000);
            var sign = random.Next(2) == 0 ? string.Empty : "-";
            var text = string.Create(
                CultureInfo.InvariantCulture,
                $"{sign}{whole}.{fraction:D6}");
            var bytes = Encoding.UTF8.GetBytes(text);

            Assert.IsTrue(SeparatedValuesDecimalParser.TryParse(bytes, out var actual), text);
            Assert.AreEqual(decimal.Parse(text, CultureInfo.InvariantCulture), actual, text);
        }
    }
}
