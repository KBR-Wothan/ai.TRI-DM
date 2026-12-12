using System;
using System.IO;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aitri;

public class SqliteTests
{
    static string NewDbFile() => Path.Combine(Path.GetTempPath(), "aitri-idx-" + Guid.NewGuid().ToString("N") + ".db");

    static void Cleanup(string file)
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { file, file + "-wal", file + "-shm" })
            try { File.Delete(f); } catch { }
    }

    [Fact]
    public void Sqlite_Version_AtLeast_3_34()
    {
        var file = NewDbFile();
        try
        {
            using var c = IndexDb.Open(file, readOnly: false);
            Assert.True(Version.Parse(IndexDb.SqliteVersion(c)) >= new Version(3, 34));
        }
        finally { Cleanup(file); }
    }

    static long Count(SqliteConnection c, string match)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"SELECT count(*) FROM t WHERE t MATCH $m";
        cmd.Parameters.AddWithValue("$m", match);
        return (long)cmd.ExecuteScalar()!;
    }

    static SqliteConnection WithText(string file)
    {
        var c = IndexDb.Open(file, readOnly: false);
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"CREATE VIRTUAL TABLE t USING fts5(x, tokenize='trigram');
INSERT INTO t(x) VALUES ('Kündigungsfrist drei Monate');";
        cmd.ExecuteNonQuery();
        return c;
    }

    [Fact]
    public void Fts5_Trigram_FindsWordPart()
    {
        var file = NewDbFile();
        try
        {
            using var c = WithText(file);
            Assert.Equal(1, Count(c, "\"kündig\""));
        }
        finally { Cleanup(file); }
    }

    [Fact]
    public void Fts5_Trigram_CaseInsensitive_UmlautNotFolded()
    {
        var file = NewDbFile();
        try
        {
            using var c = WithText(file);
            Assert.Equal(1, Count(c, "\"KÜNDIG\""));
            Assert.Equal(0, Count(c, "\"kuendig\""));
        }
        finally { Cleanup(file); }
    }

    [Fact]
    public void ReadOnlyConnection_CannotWrite()
    {
        var file = NewDbFile();
        try
        {
            using (var w = WithText(file)) { }
            using var r = IndexDb.Open(file, readOnly: true);
            using var cmd = r.CreateCommand();
            cmd.CommandText = @"INSERT INTO t(x) VALUES ('neu')";
            SqliteException e = Assert.Throws<SqliteException>((Action)(() => cmd.ExecuteNonQuery()));
            Assert.Equal(8, e.SqliteErrorCode);   // SQLITE_READONLY: am Nur-Lesen gescheitert, nicht an etwas anderem
        }
        finally { Cleanup(file); }
    }

    /// <summary>
    /// Lässt sich WAL nicht einstellen (z. B. auf einem Laufwerk ohne gemeinsamen Speicher), meldet der Schreiber das deutlich, statt still in
    /// einer anderen Betriebsart weiterzumachen. Nachgestellt mit einer Datenbank im Speicher: dort bleibt die Betriebsart „memory“.
    /// </summary>
    [Fact]
    public void Writer_WalNotPossible_Throws()
    {
        IOException e = Assert.Throws<IOException>(() => IndexDb.Open(@":memory:", readOnly: false).Dispose());
        Assert.Contains("WAL", e.Message);
        Assert.Contains("memory", e.Message);
    }
}

