using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class IndexLifecycleTests
{
    private static void Change(string path, string sql)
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
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    [DataTestMethod]
    [DataRow("drop table metadata")]
    [DataRow("delete from metadata")]
    [DataRow("update metadata set version=100")]
    [DataRow("update metadata set version=2")]
    [DataRow("update metadata set version=2; create table retained(name text); insert into retained values ('events')")]
    [DataRow("update metadata set version=null")]
    [DataRow("update metadata set heap=7")]
    [DataRow("update metadata set fingerprint=null")]
    [DataRow("insert into metadata select * from metadata")]
    [DataRow("drop table stacks")]
    public void DamagedIndexRejectedAtOpen(string sql)
    {
        using var f = new Fixture();
        var path = f.Index(_ => { });
        Change(path, sql);
        Assert.ThrowsException<InvalidDataException>(() =>
        {
            using var store = Store.Read(path, default);
        });
        using var unlocked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [DataTestMethod]
    [DataRow("index.db")]
    [DataRow("index")]
    [DataRow("index.nettrace")]
    public void RequireExtension(string name)
    {
        using var f = new Fixture();
        Assert.ThrowsException<ArgumentException>(() => f.Index(_ => { }, name));
    }

    [TestMethod]
    public void CannotIndexAnIndex()
    {
        using var f = new Fixture();
        var path = f.Index(_ => { });
        Assert.ThrowsException<ArgumentException>(() =>
            Store.Index(path, f.FilePath("out.midx"), false, null, default)
        );
    }

    [TestMethod]
    public void CannotReplaceSource()
    {
        using var f = new Fixture();
        var path = f.FilePath("input.nettrace");
        Assert.ThrowsException<ArgumentException>(() =>
            Store.Index(path, path, true, null, default)
        );
    }

    [DataTestMethod]
    [DataRow("cancel")]
    [DataRow("before")]
    [DataRow("error")]
    [DataRow("refuse")]
    public void AtomicReplacement(string failure)
    {
        using var f = new Fixture();
        var path = f.Index(db => db.Add("processes", new ProcessRow("t", 1, "before")));
        var before = File.ReadAllBytes(path);
        using var token = new CancellationTokenSource();
        if (failure == "before")
            token.Cancel();
        void Write() => Store.WriteIndex(path, failure != "refuse", token.Token, db =>
            {
                db.Add("processes", new ProcessRow("t", 2, "after"));
                if (failure == "cancel")
                    token.Cancel();
                if (failure == "error")
                    throw new InvalidDataException();
            });
        if (failure == "error")
            Assert.ThrowsException<InvalidDataException>(Write);
        else if (failure == "refuse")
            Assert.ThrowsException<IOException>(Write);
        else
            Assert.ThrowsException<OperationCanceledException>(Write);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        Assert.AreEqual(1, Directory.GetFiles(Path.GetDirectoryName(path)!).Length);
        Store.WriteIndex(path, true, default, _ => { });
        using var reopened = Store.Read(path, default);
        Assert.AreEqual(0L, reopened.Counts()["processes"]);
    }

    [TestMethod]
    public void ReadOnlyStoreRejectsWrites()
    {
        using var f = new Fixture();
        using var db = Store.Read(f.Index(_ => { }), default);
        Assert.ThrowsException<Microsoft.Data.Sqlite.SqliteException>(() =>
            db.Execute("delete from threads")
        );
    }

    [TestMethod]
    public void ReadersReleaseLocks()
    {
        using var f = new Fixture();
        var path = f.Index(db => db.Add("threads", new ThreadRow("T", 1, 2)));
        using (var a = Store.Read(path, default))
        using (var b = Store.Read(path, default))
        {
            using var cursor = a.Rows<ThreadRow>(Relation.Find("threads")).GetEnumerator();
            Assert.IsTrue(cursor.MoveNext());
            Assert.AreEqual(cursor.Current, b.Rows<ThreadRow>(Relation.Find("threads")).Single());
        }
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [TestMethod]
    public void CancelBetweenRows()
    {
        using var f = new Fixture();
        using var token = new CancellationTokenSource();
        var path = f.Index(db =>
        {
            for (int i = 1; i <= 2; i++)
                db.Add("threads", new ThreadRow("t", 1, i));
        });
        using var store = Store.Read(path, token.Token);
        using var rows = store.Rows<ThreadRow>(Relation.Find("threads")).GetEnumerator();
        Assert.IsTrue(rows.MoveNext());
        token.Cancel();
        Assert.ThrowsException<OperationCanceledException>(() => rows.MoveNext());
    }

    [DataTestMethod]
    [DataRow("space λ.MIDX", long.MaxValue)]
    [DataRow("très long.midx", long.MinValue)]
    public void RoundTrip(string name, long number)
    {
        using var f = new Fixture();
        var row = new AllocationRow("ą", 1, 2, number, null, null, null);
        var path = f.Index(
            db =>
            {
                db.Add("allocations", row);
                db.Add("allocations", row);
            },
            name
        );
        using var store = Store.Read(path, default);
        CollectionAssert.AreEqual(
            new[] { row, row },
            store.Rows<AllocationRow>(Relation.Find("allocations")).ToArray()
        );
    }

    [TestMethod]
    public void FingerprintIsPreserved()
    {
        using var f = new Fixture();
        var path = f.Index(_ => { });
        var hash = new string('A', 64);
        Change(path, $"update metadata set fingerprint='{hash}'");
        using var store = Store.Read(path, default);
        Assert.AreEqual(hash, store.Fingerprint);
    }

    [TestMethod]
    public void RemovedInput()
    {
        using var f = new Fixture();
        Assert.ThrowsException<FileNotFoundException>(() =>
            Store.Read(f.FilePath("gone.midx"), default)
        );
    }
}
