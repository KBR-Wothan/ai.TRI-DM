using System;

namespace Aitri
{
    /// <summary>Merkmale eines Eintrags zum Zeitpunkt der Aktion; erkennt später, ob er seither verändert wurde.</summary>
    public sealed record FileStamp(long Size, DateTime ModifiedUtc, bool IsDir)
    {
        public static FileStamp From(FileEntry e) => new(e.Size, e.ModifiedUtc, e.IsDir);

        /// <summary>Gleich, wenn Art und Größe übereinstimmen und die Änderungszeit höchstens 2 s abweicht.</summary>
        public bool Matches(FileStamp other) =>
            IsDir == other.IsDir && Size == other.Size && (ModifiedUtc - other.ModifiedUtc).Duration() <= TimeSpan.FromSeconds(2);
    }
}
