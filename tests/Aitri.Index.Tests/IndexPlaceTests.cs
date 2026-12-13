using System;
using Aitri.Core.Tests;
using Xunit;

namespace Aitri;

/// <summary>
/// Wo der Suchindex liegt (Konzept 5.2): neben den Einstellungen, wenn diese lokal liegen; liegt der Einstellungsordner auf einem Netz- oder
/// Wechsellaufwerk, im lokalen Programmdatenordner (SQLite ist dort nicht verlässlich).
/// </summary>
public class IndexPlaceTests
{
    const string LocalAppData = @"C:\Daten\Lokal";

    static FakeFileSystem Fs(params DriveEntry[] drives) => new() { DriveList = drives };

    static DriveEntry Drive(string root, DriveKind kind) => new(root, "", kind, 1L << 30, 1L << 31);

    [Fact]
    public void Place_LocalSettings_IndexNextToSettings()
    {
        FakeFileSystem fs = Fs(Drive(@"C:\", DriveKind.Fixed), Drive(@"D:\", DriveKind.Fixed), Drive(@"E:\", DriveKind.Removable));
        IndexPlace p = IndexPlace.Resolve(@"D:\Programme\ai.TRI\Einstellungen", fs, LocalAppData);
        Assert.Equal(@"D:\Programme\ai.TRI\Einstellungen\Index", p.Dir);
        Assert.False(p.Fallback);
        Assert.Equal(@"D:\Programme\ai.TRI\Einstellungen\Index\index.db", p.DbFile);
        Assert.Equal(@"D:\Programme\ai.TRI\Einstellungen\Index\Ocr", p.OcrDir);

        // ein Laufwerk, das die Liste nicht kennt, gilt als lokal
        Assert.Equal(new IndexPlace(@"F:\Einstellungen\Index", false), IndexPlace.Resolve(@"F:\Einstellungen", Fs(), LocalAppData));
    }

    [Fact]
    public void Place_NetworkSettings_LocalAppData()
    {
        FakeFileSystem fs = Fs(Drive(@"C:\", DriveKind.Fixed));
        fs.NetworkTest = p => p.StartsWith(@"\\", StringComparison.Ordinal);
        IndexPlace p = IndexPlace.Resolve(@"\\Server\Freigabe\ai.TRI\Einstellungen", fs, LocalAppData);
        Assert.Equal(new IndexPlace(@"C:\Daten\Lokal\ai.TRI\Index", true), p);
        Assert.Equal(@"C:\Daten\Lokal\ai.TRI\Index\index.db", p.DbFile);

        // verbundenes Netzlaufwerk, das nur die Laufwerksliste als Netz meldet
        IndexPlace z = IndexPlace.Resolve(@"Z:\ai.TRI\Einstellungen", Fs(Drive(@"C:\", DriveKind.Fixed), Drive(@"Z:\", DriveKind.Network)), LocalAppData);
        Assert.Equal(new IndexPlace(@"C:\Daten\Lokal\ai.TRI\Index", true), z);
    }

    [Fact]
    public void Place_RemovableSettings_LocalAppData()
    {
        FakeFileSystem fs = Fs(Drive(@"C:\", DriveKind.Fixed), Drive(@"E:\", DriveKind.Removable));
        Assert.Equal(new IndexPlace(@"C:\Daten\Lokal\ai.TRI\Index", true), IndexPlace.Resolve(@"E:\ai.TRI\Einstellungen", fs, LocalAppData));
        // Laufwerksbuchstabe in anderer Schreibweise
        Assert.Equal(new IndexPlace(@"C:\Daten\Lokal\ai.TRI\Index", true), IndexPlace.Resolve(@"e:\ai.TRI\Einstellungen", fs, LocalAppData));
        // der lokale Ordner daneben bleibt lokal
        Assert.Equal(new IndexPlace(@"C:\ai.TRI\Einstellungen\Index", false), IndexPlace.Resolve(@"C:\ai.TRI\Einstellungen", fs, LocalAppData));
    }
}
