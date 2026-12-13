using System;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Aitri;

/// <summary>Öffnet die SQLite-Datenbank des Suchindex (nur lokal, jederzeit neu aufbaubar).</summary>
internal static class IndexDb
{
    static readonly object InitLock = new();
    static bool _inited;

    static void EnsureInit()
    {
        lock (InitLock)
        {
            if (_inited) return;
            Batteries_V2.Init();
            _inited = true;
        }
    }

    /// <summary>
    /// Öffnet die Datenbank. Der Schreiber legt sie an und stellt WAL ein; der Leser öffnet nur lesend. Lässt sich WAL nicht einstellen
    /// (z. B. auf einem Laufwerk ohne gemeinsamen Speicher), gibt es eine <see cref="IOException"/> – nie still eine andere Betriebsart, denn
    /// ohne WAL könnten Leser und Schreiber nicht gleichzeitig arbeiten.
    /// </summary>
    public static SqliteConnection Open(string file, bool readOnly)
    {
        EnsureInit();
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = file,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();
        var c = new SqliteConnection(cs);
        try
        {
            c.Open();
            Exec(c, @"PRAGMA busy_timeout=5000");
            Exec(c, @"PRAGMA foreign_keys=ON");
            if (!readOnly)
            {
                string mode;
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = @"PRAGMA journal_mode=WAL";
                    mode = Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
                }
                if (!string.Equals(mode, @"wal", StringComparison.OrdinalIgnoreCase))
                    throw new IOException(L.F("Der Suchindex lässt sich in {0} nicht anlegen: Das Laufwerk erlaubt den nötigen Schreibmodus (WAL) nicht (gemeldet: {1}).",
                        file, mode));
                // WAL und ein jederzeit neu aufbaubarer Index: NORMAL ist sicher genug und deutlich schneller
                Exec(c, @"PRAGMA synchronous=NORMAL");
            }
            return c;
        }
        catch { c.Dispose(); throw; }
    }

    public static string SqliteVersion(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"SELECT sqlite_version()";
        return (string)cmd.ExecuteScalar()!;
    }

    static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
