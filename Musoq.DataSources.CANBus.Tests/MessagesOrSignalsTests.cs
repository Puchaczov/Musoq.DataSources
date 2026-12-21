using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;

namespace Musoq.DataSources.CANBus.Tests;

[TestClass]
public class MessagesOrSignalsTests
{
    static MessagesOrSignalsTests()
    {
        Culture.ApplyWithDefaultCulture();
    }

    [TestMethod]
    public void WhenDbcFileHasUnnecessarySpaceBeforeTheSemicolon_AndSignalsToRetrieve_ShouldSuccess()
    {
        const string query = "select Name from can.signals('./Data/4/4.dbc')";

        using var vm = CreateAndRunVirtualMachine(query);

        var table = vm.Run().ToList();

        Assert.IsTrue(table.Count == 3, "Table should have 3 entries");

        Assert.IsTrue(table.Any(row =>
            (string)row.ReadValues()[0] == "Exhaust_Gas_Temperature"
        ), "First entry should be Exhaust_Gas_Temperature");

        Assert.IsTrue(table.Any(row =>
            (string)row.ReadValues()[0] == "Oil_Temperature"
        ), "Second entry should be Oil_Temperature");

        Assert.IsTrue(table.Any(row =>
            (string)row.ReadValues()[0] == "Is_Turned_On"
        ), "Third entry should be Is_Turned_On");
    }

    [TestMethod]
    public async global::System.Threading.Tasks.Task SignalOrderSurvivesEarlyAsyncDisposalAndReplay()
    {
        using var query = CreateAndRunVirtualMachine("select MessageOrder from can.signals('./Data/1/1.dbc')");
        var expected = query.Run().Select(row => row.GetValue<int>(0)).ToArray();
        Assert.AreEqual(3, expected.Length);
        await foreach (var row in query.RunAsync())
        {
            Assert.AreEqual(expected[0], row.GetValue<int>(0));
            break;
        }

        var seen = 0;
        await foreach (var row in query.RunAsync())
            Assert.AreEqual(expected[seen++], row.GetValue<int>(0));
        Assert.AreEqual(expected.Length, seen);
    }

    [TestMethod]
    public void WhenSignalOrderRetrieved_ShouldSuccess()
    {
        const string query = "select MessageOrder, Name from can.signals('./Data/1/1.dbc') s";

        using var vm = CreateAndRunVirtualMachine(query);

        var table = vm.Run().ToList();

        Assert.IsTrue(table.Count == 3, "Table should contain exactly 3 records");

        Assert.IsTrue(table.Any(r =>
                (int)r.ReadValues()[0] == 0 && (string)r.ReadValues()[1] == "Exhaust_Gas_Temperature"),
            "Missing Exhaust Gas Temperature sensor record with index 0");

        Assert.IsTrue(table.Any(r =>
                (int)r.ReadValues()[0] == 0 && (string)r.ReadValues()[1] == "Oil_Temperature"),
            "Missing Oil Temperature sensor record with index 0");

        Assert.IsTrue(table.Any(r =>
                (int)r.ReadValues()[0] == 1 && (string)r.ReadValues()[1] == "Is_Turned_On"),
            "Missing Is Turned On sensor record with index 1");
    }

    [TestMethod]
    public void WhenDbcFileHasUnnecessarySpaceBeforeTheSemicolon_AndMessagesToRetrieve_ShouldSuccess()
    {
        const string query = "select Name from can.messages('./Data/4/4.dbc')";

        using var vm = CreateAndRunVirtualMachine(query);

        var table = vm.Run().ToList();

        Assert.IsTrue(table.Count == 2, "Table should contain exactly 2 records");

        Assert.IsTrue(table.Any(r => (string)r.ReadValues()[0] == "Exhaust_System"), "Missing Exhaust_System record");
        Assert.IsTrue(table.Any(r => (string)r.ReadValues()[0] == "Engine"), "Missing Engine record");
    }

    [TestMethod]
    public void WhenDescMessages_ShouldSucceed()
    {
        const string query = @"desc can.messages('./Data/1/1.dbc')";

        using var vm = CreateAndRunVirtualMachine(query);

        var table = vm.Run().ToList();

        Assert.IsTrue(table.Count > 7);

        var row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Id");
        Assert.IsNotNull(row);

        Assert.AreEqual(0, row.ReadValues()[1]);
        Assert.AreEqual("System.UInt32", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "IsExtId");
        Assert.IsNotNull(row);

        Assert.AreEqual(1, row.ReadValues()[1]);
        Assert.AreEqual("System.Boolean", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Name");
        Assert.IsNotNull(row);

        Assert.AreEqual(2, row.ReadValues()[1]);
        Assert.AreEqual("System.String", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "DLC");
        Assert.IsNotNull(row);

        Assert.AreEqual(3, row.ReadValues()[1]);
        Assert.AreEqual("System.UInt16", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Transmitter");
        Assert.IsNotNull(row);

        Assert.AreEqual(4, row.ReadValues()[1]);
        Assert.AreEqual("System.String", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Comment");
        Assert.IsNotNull(row);

        Assert.AreEqual(5, row.ReadValues()[1]);
        Assert.AreEqual("System.String", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "CycleTime");
        Assert.IsNotNull(row);

        Assert.AreEqual(6, row.ReadValues()[1]);
        Assert.AreEqual("System.Int32", row.ReadValues()[2]);
    }

    [TestMethod]
    public void WhenDescSignals_ShouldSucceed()
    {
        const string query = @"desc can.signals('./Data/1/1.dbc')";

        using var vm = CreateAndRunVirtualMachine(query);

        var table = vm.Run().ToList();

        Assert.IsTrue(table.Count > 15);

        var row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Id");
        Assert.IsNotNull(row);

        Assert.AreEqual(0, row.ReadValues()[1]);
        Assert.AreEqual("System.UInt32", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Name");
        Assert.IsNotNull(row);

        Assert.AreEqual(1, row.ReadValues()[1]);
        Assert.AreEqual("System.String", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "StartBit");
        Assert.IsNotNull(row);

        Assert.AreEqual(2, row.ReadValues()[1]);
        Assert.AreEqual("System.UInt16", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Length");
        Assert.IsNotNull(row);

        Assert.AreEqual(3, row.ReadValues()[1]);
        Assert.AreEqual("System.UInt16", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "ByteOrder");
        Assert.IsNotNull(row);

        Assert.AreEqual(4, row.ReadValues()[1]);
        Assert.AreEqual("System.Byte", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "InitialValue");
        Assert.IsNotNull(row);

        Assert.AreEqual(5, row.ReadValues()[1]);
        Assert.AreEqual("System.Double", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Factor");
        Assert.IsNotNull(row);

        Assert.AreEqual(6, row.ReadValues()[1]);
        Assert.AreEqual("System.Double", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "IsInteger");
        Assert.IsNotNull(row);

        Assert.AreEqual(7, row.ReadValues()[1]);
        Assert.AreEqual("System.Boolean", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Offset");
        Assert.IsNotNull(row);

        Assert.AreEqual(8, row.ReadValues()[1]);
        Assert.AreEqual("System.Double", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Minimum");
        Assert.IsNotNull(row);

        Assert.AreEqual(9, row.ReadValues()[1]);
        Assert.AreEqual("System.Double", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Maximum");
        Assert.IsNotNull(row);

        Assert.AreEqual(10, row.ReadValues()[1]);
        Assert.AreEqual("System.Double", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Unit");
        Assert.IsNotNull(row);

        Assert.AreEqual(11, row.ReadValues()[1]);
        Assert.AreEqual("System.String", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Receiver");
        Assert.IsNotNull(row);

        Assert.AreEqual(12, row.ReadValues()[1]);
        Assert.AreEqual("System.String[]", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Comment");
        Assert.IsNotNull(row);

        Assert.AreEqual(13, row.ReadValues()[1]);
        Assert.AreEqual("System.String", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "Multiplexing");
        Assert.IsNotNull(row);

        Assert.AreEqual(14, row.ReadValues()[1]);
        Assert.AreEqual("System.String", row.ReadValues()[2]);

        row = table.SingleOrDefault(f => f.ReadValues()[0].ToString() == "MessageName");
        Assert.IsNotNull(row);

        Assert.AreEqual(15, row.ReadValues()[1]);
        Assert.AreEqual("System.String", row.ReadValues()[2]);
    }

    [TestMethod]
    public void WhenDbcFileSignalsDoesNotOverlap_ShouldSucceed()
    {
        const string query = @"
select 
    1
from 
    can.messages('./Data/2/2.dbc') m1
inner join
    can.signals('./Data/2/2.dbc') s1 on m1.Name = s1.MessageName
inner join
    can.signals('./Data/2/2.dbc') s2 on m1.Name = s2.MessageName
where
    s1.Name <> s2.Name and
    (
        s1.StartBit <= s2.StartBit + s2.Length and
        s1.StartBit + s1.Length >= s2.StartBit
    )";

        using var vm = CreateAndRunVirtualMachine(query);

        var table = vm.Run().ToList();

        Assert.AreEqual(0, table.Count);
    }

    [TestMethod]
    public void WhenDbcSignalsOverlaps_S2InsideS1_ShouldDetectIt()
    {
        const string query = @"
select 
    s1.Name,
    s2.Name
from 
    can.messages('./Data/3/3.dbc') m1
inner join
    can.signals('./Data/3/3.dbc') s1 on m1.Name = s1.MessageName
inner join
    can.signals('./Data/3/3.dbc') s2 on m1.Name = s2.MessageName
where
    s1.Name <> s2.Name and
    (
        s1.StartBit <= s2.StartBit + s2.Length and
        s1.StartBit + s1.Length >= s2.StartBit
    )";

        using var vm = CreateAndRunVirtualMachine(query);

        var table = vm.Run().ToList();

        Assert.IsTrue(table.Count == 2, "Table should contain exactly 2 records");

        Assert.IsTrue(table.Any(r =>
                (string)r.ReadValues()[0] == "Oil_Temperature" &&
                (string)r.ReadValues()[1] == "Is_Turned_On"),
            "Missing record with Oil_Temperature and Is_Turned_On values");
    }

    [TestMethod]
    public void WhenEncodedMessageMustBeDecoded_ShouldDecodeToTheSameValue()
    {
        var queryEncode = @"
select 
    messages.EncodeMessage('Exhaust_Gas_Temperature', 124) 
from can.messages('./Data/1/1.dbc') messages where messages.Name = 'Exhaust_System'";

        var vm = CreateAndRunVirtualMachine(queryEncode);

        var table = vm.Run().ToList();

        var queryDecode = $@"
select 
    messages.DecodeMessage('Exhaust_Gas_Temperature', {(ulong)table[0].ReadValues()[0]})
from can.messages('./Data/1/1.dbc') messages where messages.Name = 'Exhaust_System'";

        vm = CreateAndRunVirtualMachine(queryDecode);

        table = vm.Run().ToList();

        var decodedValue = (double)table[0].ReadValues()[0];

        Assert.AreEqual(124d, decodedValue);
    }

    [TestMethod]
    public void WhenAllMessageColumnsAccessed_ShouldReturnValues()
    {
        const string query = @"
select
    Id,
    IsExtId,
    Name,
    DLC,
    Transmitter,
    Comment,
    CycleTime
from can.messages('./Data/1/1.dbc')
where Id = 293";

        using var vm = CreateAndRunVirtualMachine(query);

        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);

        Assert.AreEqual(293u, table[0].ReadValues()[0]);
        Assert.AreEqual(false, table[0].ReadValues()[1]);
        Assert.AreEqual("Exhaust_System", table[0].ReadValues()[2]);
        Assert.AreEqual((ushort)1, table[0].ReadValues()[3]);
        Assert.AreEqual("Vector__XXX", table[0].ReadValues()[4]);
        Assert.AreEqual(null, table[0].ReadValues()[5]);
        Assert.AreEqual(0, table[0].ReadValues()[6]);
    }

    [TestMethod]
    public void WhenAllSignalColumnsAccessed_ShouldReturnValues()
    {
        const string query = @"
select
    Id,
    Name,
    StartBit,
    Length,
    ByteOrder,
    InitialValue,
    Factor,
    IsInteger,
    Offset,
    Minimum,
    Maximum,
    Unit,
    Comment,
    Multiplexing,
    MessageName
from can.signals('./Data/1/1.dbc')
where Name = 'Oil_Temperature'";

        using var vm = CreateAndRunVirtualMachine(query);

        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);

        Assert.AreEqual(292u, table[0].ReadValues()[0]);
        Assert.AreEqual("Oil_Temperature", table[0].ReadValues()[1]);
        Assert.AreEqual((ushort)2, table[0].ReadValues()[2]);
        Assert.AreEqual((ushort)8, table[0].ReadValues()[3]);
        Assert.AreEqual((byte)1, table[0].ReadValues()[4]);
        Assert.AreEqual(0d, table[0].ReadValues()[5]);
        Assert.AreEqual(1d, table[0].ReadValues()[6]);
        Assert.AreEqual(true, table[0].ReadValues()[7]);
        Assert.AreEqual(0d, table[0].ReadValues()[8]);
        Assert.AreEqual(-50d, table[0].ReadValues()[9]);
        Assert.AreEqual(100d, table[0].ReadValues()[10]);
        Assert.AreEqual("CelciusDegree", table[0].ReadValues()[11]);
        Assert.AreEqual(null, table[0].ReadValues()[12]);
        Assert.AreEqual(string.Empty, table[0].ReadValues()[13]);
        Assert.AreEqual("Engine", table[0].ReadValues()[14]);

        const string receiverQuery = @"
select
    r.Value
from can.signals('./Data/1/1.dbc') s
cross apply s.Receiver r
where s.Name = 'Oil_Temperature'";

        using var receiverTableQuery = CreateAndRunVirtualMachine(receiverQuery);
        var receiverTable = receiverTableQuery.Run().ToList();

        Assert.AreEqual(1, receiverTable.Count);
        Assert.AreEqual("Vector__XXX", receiverTable[0].ReadValues()[0]);
    }

    [TestMethod]
    public void WhenMessagesCrossAppliedWithSignals_ShouldPass()
    {
        const string query = "select m.Name, s.Name from can.messages('./Data/1/1.dbc') m cross apply m.Signals s";

        using var vm = CreateAndRunVirtualMachine(query);

        var table = vm.Run().ToList();

        Assert.IsTrue(table.Count == 3, "Table should contain exactly 3 records");

        Assert.IsTrue(table.Any(r =>
                (string)r.ReadValues()[0] == "Exhaust_System" &&
                (string)r.ReadValues()[1] == "Exhaust_Gas_Temperature"),
            "Missing Exhaust_System with Exhaust_Gas_Temperature record");

        Assert.IsTrue(table.Any(r =>
                (string)r.ReadValues()[0] == "Engine" &&
                (string)r.ReadValues()[1] == "Oil_Temperature"),
            "Missing Engine with Oil_Temperature record");

        Assert.IsTrue(table.Any(r =>
                (string)r.ReadValues()[0] == "Engine" &&
                (string)r.ReadValues()[1] == "Is_Turned_On"),
            "Missing Engine with Is_Turned_On record");
    }

    private static CompiledQuery CreateAndRunVirtualMachine(string script)
    {
        return InstanceCreatorHelpers.CompileForExecution(script, Guid.NewGuid().ToString(), new CANBusSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }
}
