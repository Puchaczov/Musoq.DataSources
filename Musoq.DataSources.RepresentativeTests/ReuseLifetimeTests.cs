using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using static Musoq.DataSources.RepresentativeTests.ReuseMeasurements;

namespace Musoq.DataSources.RepresentativeTests;

[TestClass]
public sealed class ReuseLifetimeTests
{
    [TestMethod]
    public void EmptyOuterDoesNotOpenInner()
    {
        var reads = new Reads();
        using var query = InstanceCreatorHelpers.CompileWithoutSettings(Fixed.Replace("64l", "0l"), new Provider(true, reads));
        Assert.AreEqual(0, query.Run().Count());
        Assert.AreEqual(0, reads.Opens);
    }

    [TestMethod]
    public void RepeatedKeysAndChangedBounds()
    {
        foreach (var bound in new[] { 0, 3, 6 })
        {
            var reads = new Reads();
            var sql = Fixed.Replace("6l", $"{bound}l").Replace("a.Value >", "(a.Value % 5) >");
            using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, new Provider(true, reads));
            var expected = Enumerable.Range(0, 64).Select(i => (bool?)(i % 5 >= bound)).ToArray();
            CollectionAssert.AreEqual(expected, query.Run().Select(r => r.GetValue<bool?>(0)).ToArray());
            Assert.AreEqual(1, reads.Opens);
            Assert.AreEqual(bound, reads.Rows);
        }
    }

    [TestMethod]
    public void DependentArgumentNeverShares()
    {
        const string sql = "select a.Value > all (select b.Value from system.range(a.Value) b) as Result from system.range(8l) a";
        var reads = new Reads();
        using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, new Provider(true, reads));
        Assert.AreEqual(8, query.Run().Count(r => r.GetValue<bool?>(0) == true));
        Assert.AreEqual(8, reads.Opens);
        Assert.AreEqual(28, reads.Rows);
    }

    [TestMethod]
    public void NestedExecutionOwnsItsOwnSummary()
    {
        var reads = new Reads();
        var provider = new Provider(true, reads);
        using var outer = InstanceCreatorHelpers.CompileWithoutSettings(Fixed, provider);
        using var nested = InstanceCreatorHelpers.CompileWithoutSettings(Fixed, provider);
        reads.BeforeRead = () =>
        {
            reads.BeforeRead = null;
            Assert.AreEqual(58, nested.Run().Count(r => r.GetValue<bool?>(0) == true));
        };
        Assert.AreEqual(58, outer.Run().Count(r => r.GetValue<bool?>(0) == true));
        Assert.AreEqual(2, reads.Opens);
        Assert.AreEqual(2, reads.Disposed);
        Assert.AreEqual(12, reads.Rows);
    }

    [TestMethod]
    public async Task IsolatedOverlappingExecutionsAndFailureRecovery()
    {
        var reads = new Reads();
        var provider = new Provider(true, reads);
        using var first = InstanceCreatorHelpers.CompileWithoutSettings(Fixed, provider);
        using var second = InstanceCreatorHelpers.CompileWithoutSettings(Fixed, provider);
        reads.BeforeRead = () => throw new InvalidDataException("read failed");
        var failure = Assert.Throws<Exception>(() => first.Run().ToArray());
        StringAssert.Contains(failure.ToString(), "read failed");
        using var cancellation = new CancellationTokenSource();
        reads.BeforeRead = () =>
        {
            cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
        };
        Assert.Throws<OperationCanceledException>(() => first.Run(cancellation.Token).ToArray());
        reads.BeforeRead = null;

        using var barrier = new Barrier(2);
        reads.BeforeRead = () => Assert.IsTrue(barrier.SignalAndWait(TimeSpan.FromSeconds(15)));
        var counts = await Task.WhenAll(Task.Run(() => first.Run().Count(r => r.GetValue<bool?>(0) == true)),
            Task.Run(() => second.Run().Count(r => r.GetValue<bool?>(0) == true)));
        CollectionAssert.AreEqual(new[] { 58, 58 }, counts);
        reads.BeforeRead = null;
        Assert.AreEqual(false, first.Run().First().GetValue<bool?>(0));
        Assert.AreEqual(64, first.Run().Count());
        Assert.AreEqual(6, reads.Opens);
        Assert.AreEqual(6, reads.Disposed);
        Assert.AreEqual(24, reads.Rows);
    }
}
