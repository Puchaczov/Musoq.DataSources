#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Search.Components.Diagnostics;

using Musoq.DataSources.Search.Components.Bytes;

namespace Musoq.DataSources.Search.Tests.Components.Bytes;

[TestClass]
public sealed class SearchBytePatternTests
{
    [TestMethod]
    public void MaskedFind_ShouldMatchScalarForEveryWidthAndTail()
    {
        var random = new Random(174);
        var data = new byte[471];
        random.NextBytes(data);
        for (var length = 15; length <= 133; length++)
        foreach (var anchored in new[] { false, true })
        foreach (var offset in new[] { 0, 17, 64, 199, data.Length - length })
        {
            var bytes = data.AsSpan(offset, length).ToArray();
            var masks = new byte[length];
            random.NextBytes(masks);
            for (var i = 0; i < length; i++)
                masks[i] &= 0xfe;
            if (anchored)
                masks.AsSpan(3, 5).Fill(255);
            foreach (var mismatch in new[] { false, true })
            {
                if (mismatch)
                    bytes[^1] ^= 255;
                var pattern = new SearchBytePattern(bytes, masks);
                var expected = -1;
                for (var i = 0; i <= data.Length - length; i++)
                {
                    if (!SearchByteScanner.Matches(data.AsSpan(i, length), bytes, masks))
                        continue;
                    expected = i;
                    break;
                }
                Assert.AreEqual(expected, pattern.Find(data));
            }
        }
    }

    [TestMethod]
    public void Scan_ShouldMatchScalarSelectionAcrossBlockSizesAndWindows()
    {
        var path = Path.GetTempFileName();
        var random = new Random(1733);
        try
        {
            var input = Enumerable.Range(0, 257).Select(_ => (byte)random.Next(4)).ToArray();
            File.WriteAllBytes(path, input);
            foreach (var mask in new[] { "ffffffff", "0000ffff", "ff00ff00", "0f0f0f0f", "00ffff00" })
            {
                var masks = Convert.FromHexString(mask);
                var bytes = input[15..19];
                var expected = new List<long>();
                for (var start = 0; start <= input.Length - bytes.Length; start++)
                {
                    if (Enumerable.Range(0, bytes.Length).Any(i =>
                        (input[start + i] & masks[i]) != (bytes[i] & masks[i])))
                        continue;
                    expected.Add(start);
                    start += bytes.Length - 1;
                }

                foreach (var window in new[] { SearchByteWindowOptions.None, SearchByteWindowOptions.Create(7, 9, bytes.Length) })
                foreach (var block in new[] { 1, 3, 4, 17, 256 })
                {
                    var found = new List<long>();
                    SearchByteScanner.ScanFile(path, new SearchBytePattern(bytes, masks, window), true, true,
                        (offset, value, _) =>
                        {
                            found.Add(offset);
                            CollectionAssert.AreEqual(input.AsSpan((int)offset, bytes.Length).ToArray(), value!);
                        }, null, default, block);
                    CollectionAssert.AreEqual(expected, found, $"{mask} block {block}");
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ParseHex_ShouldCompileExactBytesWithAnImplicitFullMask()
    {
        var pattern = SearchBytePatternParser.ParseHex("48 8b c0", mask: null);

        CollectionAssert.AreEqual(new byte[] { 0x48, 0x8B, 0xC0 }, pattern.Bytes.ToArray());
        CollectionAssert.AreEqual(new byte[] { 0xFF, 0xFF, 0xFF }, pattern.Masks.ToArray());
    }

    [TestMethod]
    public void ParseHex_ShouldCompileNibbleWildcardsIntoBitMasks()
    {
        var pattern = SearchBytePatternParser.ParseHex("4? ?f ??", mask: null);

        CollectionAssert.AreEqual(new byte[] { 0x40, 0x0F, 0x00 }, pattern.Bytes.ToArray());
        CollectionAssert.AreEqual(new byte[] { 0xF0, 0x0F, 0x00 }, pattern.Masks.ToArray());
    }

    [TestMethod]
    public void ParseHex_ShouldCompileAnExplicitNibbleMask()
    {
        var pattern = SearchBytePatternParser.ParseHex("4f 90", "f0 0f");

        CollectionAssert.AreEqual(new byte[] { 0x4F, 0x90 }, pattern.Bytes.ToArray());
        CollectionAssert.AreEqual(new byte[] { 0xF0, 0x0F }, pattern.Masks.ToArray());
    }

    [TestMethod]
    public void ParseHex_ShouldRejectOddHexDigitsWithAnActionableDiagnostic()
    {
        var exception = Assert.ThrowsException<SearchPatternException>(() =>
            SearchBytePatternParser.ParseHex("ABC", mask: null));

        Assert.AreEqual(SearchDiagnosticCodes.InvalidBytePattern, exception.Diagnostic.Code);
        Assert.AreEqual(SearchDiagnosticPhase.Argument, exception.Diagnostic.Phase);
        Assert.AreEqual("patternHex", exception.Diagnostic.Location?.ArgumentName);
        StringAssert.Contains(exception.Diagnostic.Explanation, "even number of hex nibbles");
    }

    [TestMethod]
    public void ParseHex_ShouldRejectInvalidBytesNumericLikePrefixesAndJsonShapedInput()
    {
        var invalid = Assert.ThrowsException<SearchPatternException>(() =>
            SearchBytePatternParser.ParseHex("GG", mask: null));
        StringAssert.Contains(invalid.Diagnostic.Explanation, "invalid hex nibble");

        var numericLike = Assert.ThrowsException<SearchPatternException>(() =>
            SearchBytePatternParser.ParseHex("0x90", mask: null));
        StringAssert.Contains(numericLike.Diagnostic.Explanation, "0x prefix is not accepted");

        var jsonShaped = Assert.ThrowsException<SearchPatternException>(() =>
            SearchBytePatternParser.ParseHex("{\"bytes\":\"90\"}", mask: null));
        StringAssert.Contains(jsonShaped.Diagnostic.Explanation, "invalid hex nibble");
    }

    [TestMethod]
    public void ParseHex_ShouldRejectEmptyPatternsAndPreserveAllWildcardMasks()
    {
        var empty = Assert.ThrowsException<SearchPatternException>(() =>
            SearchBytePatternParser.ParseHex("   ", mask: null));
        StringAssert.Contains(empty.Diagnostic.Explanation, "at least one byte value");

        var wildcardOnly = SearchBytePatternParser.ParseHex("??", mask: null);
        CollectionAssert.AreEqual(new byte[] { 0x00 }, wildcardOnly.Bytes.ToArray());
        CollectionAssert.AreEqual(new byte[] { 0x00 }, wildcardOnly.Masks.ToArray());
    }

    [TestMethod]
    public void ParseHex_ShouldRejectConflictingWildcardAndExplicitMaskOptions()
    {
        var exception = Assert.ThrowsException<SearchPatternException>(() =>
            SearchBytePatternParser.ParseHex("4? 90", "f0 ff"));

        StringAssert.Contains(exception.Diagnostic.Explanation, "cannot be combined");
        Assert.AreEqual("options.maskHex", exception.Diagnostic.Location?.ArgumentName);
    }

    [TestMethod]
    public void ParseHex_ShouldCompileBoundedWindowOptions()
    {
        var pattern = SearchBytePatternParser.ParseHex("90 91", null, 7, 11);

        Assert.IsTrue(pattern.Window.IsEnabled);
        Assert.AreEqual(7, pattern.Window.BeforeBytes);
        Assert.AreEqual(11, pattern.Window.AfterBytes);
    }

    [TestMethod]
    public void ParseHex_ShouldRejectMismatchedMasksAndOverBudgetWindows()
    {
        var mismatch = Assert.ThrowsException<SearchPatternException>(() =>
            SearchBytePatternParser.ParseHex("90 91", "ff", 0, 0));
        StringAssert.Contains(mismatch.Diagnostic.Explanation, "exactly 2 byte values");

        var overBudget = Assert.ThrowsException<SearchResourceLimitException>(() =>
            SearchBytePatternParser.ParseHex("90", null, 1_048_576, 0));
        Assert.AreEqual(SearchDiagnosticCodes.ResourceLimit, overBudget.Diagnostic.Code);
    }
}
