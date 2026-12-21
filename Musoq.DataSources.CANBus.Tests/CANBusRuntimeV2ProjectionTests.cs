using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.CANBus.Messages;
using Musoq.DataSources.CANBus.Components;
using Musoq.DataSources.CANBus.Signals;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.CANBus.Tests;

[TestClass]
public class CANBusRuntimeV2ProjectionTests
{
    [TestMethod]
    public void TryPlanSource_WhenSeparatedValuesDynamicRequiredColumnsAndFramePredicateArePresent_AcceptsProjectionAndPredicate()
    {
        var schema = new CANBusSchema();
        var predicate = Equal("ID", 292u);
        var request = CreateRequest(predicate, [new SourceColumnRef("Engine")]);

        var result = schema.TryPlanSource("separatedvalues", request, "frames.csv", "frames.dbc");

        Assert.AreEqual(1, result.AcceptedColumns.Count);
        Assert.AreEqual("Engine", result.AcceptedColumns[0].Name);
        Assert.AreEqual(1, result.ExecutionPlan.AcceptedColumns.Count);
        Assert.AreSame(predicate, result.AcceptedPredicate);
        Assert.AreSame(predicate, result.ExecutionPlan.AcceptedPredicate);
        Assert.IsNull(result.ResidualPredicate);
        Assert.AreEqual(request.Skip, result.ResidualSkip);
        Assert.AreEqual(request.Take, result.ResidualTake);
    }

    [TestMethod]
    public void TryPlanSource_WhenSeparatedValuesBaseColumnsOnlyArePresent_DoesNotAcceptProjection()
    {
        var schema = new CANBusSchema();
        var request = CreateRequest(null, [new SourceColumnRef("ID")]);

        var result = schema.TryPlanSource("separatedvalues", request, "frames.csv", "frames.dbc");

        Assert.AreEqual(0, result.AcceptedColumns.Count);
        Assert.AreEqual(0, result.ExecutionPlan.AcceptedColumns.Count);
    }

    [TestMethod]
    public void TryPlanSource_WhenTypedCanTablesRequiredColumnsArePresent_DoesNotAcceptProjection()
    {
        var schema = new CANBusSchema();
        var request = CreateRequest(null, [new SourceColumnRef("Name")]);

        var result = schema.TryPlanSource("messages", request, "frames.dbc");

        Assert.AreEqual(0, result.AcceptedColumns.Count);
        Assert.AreEqual(0, result.ExecutionPlan.AcceptedColumns.Count);
    }

    [TestMethod]
    public void TryPlanSource_WhenSeparatedValuesDlcPredicateIsRequested_AcceptsPredicate()
    {
        var schema = new CANBusSchema();
        var predicate = Equal("DLC", (byte)8);
        var request = CreateRequest(predicate, []);

        var result = schema.TryPlanSource("separatedvalues", request, "frames.csv", "frames.dbc");

        Assert.AreSame(predicate, result.AcceptedPredicate);
        Assert.AreSame(predicate, result.ExecutionPlan.AcceptedPredicate);
        Assert.IsNull(result.ResidualPredicate);
    }

    [TestMethod]
    public void TryPlanSource_WhenSeparatedValuesDynamicSignalPredicateIsRequested_LeavesPredicateResidual()
    {
        var schema = new CANBusSchema();
        var predicate = Equal("Engine.Oil_Temperature", 124d);
        var request = CreateRequest(predicate, [new SourceColumnRef("Engine")]);

        var result = schema.TryPlanSource("separatedvalues", request, "frames.csv", "frames.dbc");

        Assert.IsNull(result.AcceptedPredicate);
        Assert.AreSame(predicate, result.ResidualPredicate);
    }

    [TestMethod]
    public void TryPlanSource_WhenMessagesIdentityPredicateIsRequested_AcceptsPredicateOnly()
    {
        var schema = new CANBusSchema();
        var predicate = Equal("Name", "Engine");
        var request = CreateRequest(predicate, []);

        var result = schema.TryPlanSource("messages", request, "frames.dbc");

        Assert.AreSame(predicate, result.AcceptedPredicate);
        Assert.AreSame(predicate, result.ExecutionPlan.AcceptedPredicate);
        Assert.IsNull(result.ResidualPredicate);
        Assert.AreEqual(0, result.AcceptedColumns.Count);
        Assert.AreEqual(0, result.ExecutionPlan.AcceptedColumns.Count);
        Assert.AreEqual(request.Skip, result.ResidualSkip);
        Assert.AreEqual(request.Take, result.ResidualTake);
    }

    [TestMethod]
    public void TryPlanSource_WhenSignalsIdentityPredicateIsRequested_AcceptsPredicateOnly()
    {
        var schema = new CANBusSchema();
        var predicate = Equal("MessageName", "Engine");
        var request = CreateRequest(predicate, []);

        var result = schema.TryPlanSource("signals", request, "frames.dbc");

        Assert.AreSame(predicate, result.AcceptedPredicate);
        Assert.AreSame(predicate, result.ExecutionPlan.AcceptedPredicate);
        Assert.IsNull(result.ResidualPredicate);
        Assert.AreEqual(0, result.AcceptedColumns.Count);
        Assert.AreEqual(0, result.ExecutionPlan.AcceptedColumns.Count);
        Assert.AreEqual(request.Skip, result.ResidualSkip);
        Assert.AreEqual(request.Take, result.ResidualTake);
    }

    [TestMethod]
    public void MessageFrameRows_WhenProjectionIsAccepted_PreserveNativeFrameIdentity()
    {
        var columns = new ISchemaColumn[]
        {
            new SchemaColumn("ID", 0, typeof(uint)),
            new SchemaColumn("Data", 4, typeof(ulong)),
            new SchemaColumn("Engine", 7, typeof(SignalFrameEntity))
        };
        var executionContext = RuntimeV2TestContexts.CreateExecutionContext(
            CancellationToken.None,
            columns,
            executionPlan: CreateExecutionPlan([new SourceColumnRef("ID")]));
        var schema = new CANBusSchema();
        var source = NativeSourceCalls.Source(schema, SourceArguments.Create("./Data/1/1.csv", SourceArguments.Create("./Data/1/1.dbc", SourceArguments.Create("dec", SourceArguments.Create("big", SourceArguments.Empty))))).Read<MessageFrameEntity>("separatedvalues", executionContext);

        var rows = source.Chunks.SelectMany(chunk => chunk).ToArray();

        Assert.AreEqual(4, rows.Length);
        CollectionAssert.AreEqual(new uint[] { 292, 292, 293, 115 }, rows.Select(row => row.ID).ToArray());
        Assert.IsInstanceOfType<MessageFrameEntity>(rows[0]);
    }

    [TestMethod]
    public void MessageFrameRows_WhenPredicateIsAccepted_EmitsFilteredNativeRows()
    {
        var columns = new ISchemaColumn[]
        {
            new SchemaColumn("ID", 0, typeof(uint)),
            new SchemaColumn("Data", 4, typeof(ulong)),
            new SchemaColumn("Engine", 7, typeof(SignalFrameEntity))
        };
        var predicate = Equal("ID", 292u);
        var executionContext = RuntimeV2TestContexts.CreateExecutionContext(
            CancellationToken.None,
            columns,
            executionPlan: CreateExecutionPlan([], predicate));
        var schema = new CANBusSchema();
        var source = NativeSourceCalls.Source(schema, SourceArguments.Create("./Data/1/1.csv", SourceArguments.Create("./Data/1/1.dbc", SourceArguments.Create("dec", SourceArguments.Create("big", SourceArguments.Empty))))).Read<MessageFrameEntity>("separatedvalues", executionContext);

        var rows = source.Chunks.SelectMany(chunk => chunk).ToArray();

        Assert.AreEqual(2, rows.Length);
        Assert.IsTrue(rows.All(row => row.ID == 292u));
    }

    [TestMethod]
    public void MessagesRows_WhenPredicateIsAccepted_EmitsFilteredRows()
    {
        var predicate = Equal("Name", "Engine");
        var executionContext = RuntimeV2TestContexts.CreateExecutionContext(
            executionPlan: CreateExecutionPlan([], predicate));
        var source = NativeSourceCalls.Source(new CANBusSchema(), SourceArguments.Create("./Data/1/1.dbc", SourceArguments.Empty)).Read<MessageEntity>("messages", executionContext);

        var rows = source.Chunks.SelectMany(chunk => chunk).ToArray();

        Assert.AreEqual(1, rows.Length);
        Assert.AreEqual("Engine", rows[0].Name);
    }

    [TestMethod]
    public void SignalsRows_WhenPredicateIsAccepted_EmitsFilteredRows()
    {
        var predicate = Equal("MessageName", "Engine");
        var executionContext = RuntimeV2TestContexts.CreateExecutionContext(
            executionPlan: CreateExecutionPlan([], predicate));
        var source = NativeSourceCalls.Source(new CANBusSchema(), SourceArguments.Create("./Data/1/1.dbc", SourceArguments.Empty)).Read<SignalEntity>("signals", executionContext);

        var rows = source.Chunks.SelectMany(chunk => chunk).ToArray();

        Assert.AreEqual(2, rows.Length);
        Assert.IsTrue(rows.All(row => row.MessageName == "Engine"));
    }

    [TestMethod]
    public async global::System.Threading.Tasks.Task EarlyDisposalAndCancellation_ReleaseFrameStream()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, Enumerable.Repeat("1,292,8,0x6901000000000000", RowChunking.DefaultChunkSize * 4)
                .Prepend("Timestamp,ID,DLC,Data"));
            foreach (var cancel in new[] { false, true })
            {
                using var token = new CancellationTokenSource();
                var context = RuntimeV2TestContexts.CreateExecutionContext(token.Token,
                    executionPlan: CreateExecutionPlan([], Equal("ID", 292u)));
                var source = NativeSourceCalls.Source(new CANBusSchema(), SourceArguments.Create(path,
                    SourceArguments.Create("./Data/1/1.dbc", SourceArguments.Create("dec",
                        SourceArguments.Create("big", SourceArguments.Empty))))).Read<MessageFrameEntity>("separatedvalues", context);
                var stream = (IAsyncRowSource<MessageFrameEntity>)source;
                await using (var chunks = stream.ChunksAsync.GetAsyncEnumerator())
                {
                    Assert.IsTrue(await chunks.MoveNextAsync());
                    Assert.AreEqual(RowChunking.DefaultChunkSize, chunks.Current.Count);
                    if (cancel)
                    {
                        token.Cancel();
                        await Assert.ThrowsAsync<OperationCanceledException>(async () => await chunks.MoveNextAsync());
                    }
                }
                using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            }
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void RepeatedSignalAndResidual_AgreeWithReference()
    {
        const string query = "select Timestamp, Engine.Oil_Temperature as A, Engine.Oil_Temperature as B " +
            "from can.separatedvalues('./Data/1/1.csv', './Data/1/1.dbc', 'dec', 'big') " +
            "where ID = 292 and Engine.Oil_Temperature > 91";
        using var compiled = InstanceCreatorHelpers.CompileWithoutSettings(query, new CANBusSchemaProvider());
        var row = compiled.Run().Single();
        Assert.AreEqual(1UL, row.GetValue<ulong>(0));
        Assert.AreEqual(95d, row.GetValue<double?>(1));
        Assert.AreEqual(95d, row.GetValue<double?>(2));
    }

    [TestMethod]
    public void ExtendedAndUnknownFrames_PreserveBytesAndSignedScale()
    {
        var path = Path.GetTempFileName();
        var dbc = Path.GetTempFileName();
        try
        {
            File.WriteAllText(dbc, """
                VERSION ""

                BO_ 2147487744 Extended: 8 Vector__XXX
                 SG_ Mode M : 0|8@1+ (1,0) [0|255] "" Vector__XXX
                 SG_ Scaled m1 : 8|8@1- (2,1) [-255|255] "" Vector__XXX

                """);
            File.WriteAllText(path, "Timestamp,ID,DLC,Data\n1,4096,8,0xFE01\n2,9,4,0b10\n3,4096,8,65025\n");
            MessageFrameEntity[] Read(string order, SourcePredicateExpression? filter)
            {
                var context = RuntimeV2TestContexts.CreateExecutionContext(executionPlan: CreateExecutionPlan([], filter));
                return NativeSourceCalls.Source(new CANBusSchema(), SourceArguments.Create(path,
                    SourceArguments.Create(dbc, SourceArguments.Create("dec", SourceArguments.Create(order, SourceArguments.Empty)))))
                    .Read<MessageFrameEntity>("separatedvalues", context).Chunks.SelectMany(c => c).ToArray();
            }

            var all = Read("little", null);
            var filtered = Read("little", Equal("ID", 4096u));
            Assert.AreEqual(3, all.Length);
            Assert.AreEqual(2, filtered.Length);
            Assert.IsFalse(all[1].IsWellKnown);
            CollectionAssert.AreEqual(new byte[] { 2, 0, 0, 0 }, all[1].DataAsBytes);
            for (var i = 0; i < 2; i++)
            {
                Assert.AreEqual(all[2 * i].Timestamp, filtered[i].Timestamp);
                Assert.IsTrue(filtered[i].IsWellKnown);
                Assert.AreEqual(1d, filtered[i]["Extended"]!["Mode"]);
                Assert.AreEqual(-3d, filtered[i]["Extended"]!["Scaled"]);
                Assert.IsNull(filtered[i]["Extended"]!["Missing"]);
                CollectionAssert.AreEqual(all[2 * i].DataAsBytes, filtered[i].DataAsBytes);
            }
            CollectionAssert.AreEqual(filtered[0].DataAsBytes.Reverse().ToArray(),
                Read("big", Equal("ID", 4096u))[0].DataAsBytes);
        }
        finally
        {
            File.Delete(path);
            File.Delete(dbc);
        }
    }

    [TestMethod]
    public void RejectedMalformedPayload_StillFailsBeforeIdConversion()
    {
        var path = Path.GetTempFileName();
        try
        {
            string? firstError = null;
            foreach (var id in new[] { "293", "invalid" })
            {
                File.WriteAllText(path, $"Timestamp,ID,DLC,Data\n1,{id},8,0xNOTHEX\n");
                var context = RuntimeV2TestContexts.CreateExecutionContext(executionPlan:
                    CreateExecutionPlan([], Equal("ID", 292u)));
                var source = NativeSourceCalls.Source(new CANBusSchema(), SourceArguments.Create(path,
                    SourceArguments.Create("./Data/1/1.dbc", SourceArguments.Create("dec",
                        SourceArguments.Create("big", SourceArguments.Empty))))).Read<MessageFrameEntity>("separatedvalues", context);
                var error = Assert.Throws<Exception>(() => source.Chunks.ToList());
                Assert.IsInstanceOfType<FormatException>(error.GetBaseException(), error.ToString());
                firstError ??= error.GetBaseException().Message;
                Assert.AreEqual(firstError, error.GetBaseException().Message);
            }
        }
        finally { File.Delete(path); }
    }

    private static SourcePlanRequest CreateRequest(
        SourcePredicateExpression? predicate,
        IReadOnlyList<SourceColumnRef> requiredColumns)
    {
        return new SourcePlanRequest
        {
            Identity = new SourceIdentity("can", "can", "can", "separatedvalues"),
            RequiredColumns = requiredColumns,
            SourceRuntimeSettings = new Dictionary<string, string>(),
            Predicate = predicate,
            OrderBy = [],
            Skip = 1,
            Take = 2
        };
    }

    private static SourceExecutionPlan CreateExecutionPlan(
        IReadOnlyList<SourceColumnRef> acceptedColumns,
        SourcePredicateExpression? acceptedPredicate = null)
    {
        return new SourceExecutionPlan
        {
            Identity = new SourceIdentity("can", "can", "can", "separatedvalues"),
            AcceptedColumns = acceptedColumns,
            AcceptedPredicate = acceptedPredicate,
            AcceptedOrderBy = []
        };
    }

    private static SourcePredicateComparison Equal(string columnName, object value)
    {
        return new SourcePredicateComparison(
            SourcePredicateComparisonOperator.Equal,
            new SourcePredicateColumn(new SourceColumnRef(columnName)),
            new SourcePredicateLiteral(value));
    }
}
