using System;
using System.IO;

namespace Aitri;

/// <summary>
/// Schreibsperre des Suchindex (Konzept 5.2): Den Index schreibt immer nur ein Prozess – wer die Sperre hält, öffnet ihn schreibend
/// (<see cref="IndexStore.Open"/> mit writer: true), alle anderen nur lesend. Wie <c>run.lock</c> des Job-Modells über
/// <see cref="FileLock.TryAcquire"/>, die Datei heißt <c>&lt;Dir&gt;/writer.lock</c>.
/// </summary>
public static class IndexLock
{
    /// <summary>Ein Versuch ohne Warten; null = ein anderer Prozess (oder ein anderes Fenster) schreibt schon. Legt den Ordner des Index an.</summary>
    public static IDisposable? TryAcquireWriter(IndexPlace p)
    {
        Directory.CreateDirectory(p.Dir);
        return FileLock.TryAcquire(FsPath.Combine(p.Dir, @"writer"));
    }
}
