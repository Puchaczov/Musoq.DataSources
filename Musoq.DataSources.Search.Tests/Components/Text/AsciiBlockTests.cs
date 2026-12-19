using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Search.Components.Text;

namespace Musoq.DataSources.Search.Tests.Components.Text;

[TestClass]
public sealed class AsciiBlockTests
{
    [TestMethod]
    public void Inspect_ShouldAgreeWithScalarAtEveryLaneAndTail()
    {
        var input = new byte[200];
        foreach (var width in new[] { 0, 16, 32, 64 })
        foreach (var countLines in new[] { true, false })
        for (var length = 0; length <= 132; length++)
        {
            var bytes = input.AsSpan(length % 64, length);
            bytes.Fill(10);
            Assert.AreEqual(new AsciiBlock(true, false, countLines ? length : 0),
                AsciiBlock.Inspect(bytes, 78, countLines, width));
            for (var i = 0; i < length; i++)
            {
                foreach (var value in "N\0é"u8)
                {
                    bytes[i] = value;
                    Assert.AreEqual(new AsciiBlock(value == 78, value == 78, countLines ? length - 1 : 0),
                        AsciiBlock.Inspect(bytes, 78, countLines, width));
                }
                bytes[i] = 10;
            }
        }
    }
}
