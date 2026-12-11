using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Abgelaufene Originale ohne Papierkorb (Konzept 5.3): ein Lauf merkt sie nur vor; das Hauptfenster fragt und löscht erst danach endgültig.
    /// Vorgemerkt sind nur Pfade – vor dem Fragen und unmittelbar vor dem Löschen wird jeder erneut geprüft, und nichts anderes wird gelöscht.
    /// Am echten Dateisystem (Temp-Ordner), Uhr als Fälschung. In der Sprach-Sammlung, weil das Protokoll wörtlich verglichen wird.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public sealed class ExpiredOriginalsTests : IDisposable
    {
        readonly TempTree _t = new("aitri-originals-");
        readonly FakeClock _clock = new(new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc));
        readonly IFileSystem _fs = new Aitri.Platform.Windows.WinFileSystem();
        readonly JobStore _store;
        readonly InboxJob _job;

        public ExpiredOriginalsTests()
        {
            L.Init("de");
            _store = new JobStore(new SettingsPlace(_t.Dir("Einstellungen"), false, true, null));
            _job = new InboxJob { Name = "Belege", InputDir = _t.Dir("Eingang"), ArchiveRoot = _t.Dir("Archiv") };
            _store.Save(_job, null);
        }

        public void Dispose()
        {
            L.Init("de");   // die Sprache des Konstruktors wiederherstellen (nicht die des Systems)
            _t.Dispose();
        }

        string JobDir => _store.DirOf(_job.Name);

        /// <summary>Eine Datei mit Erstellungs- und Änderungszeit <paramref name="age"/> vor der Uhr, und – wenn angegeben – ihr Vermerk „liegt seit“.</summary>
        string File(string rel, TimeSpan age, TimeSpan? since)
        {
            DateTime t = _clock.UtcNow - age;
            string p = _t.File(rel, rel, t);
            System.IO.File.SetCreationTimeUtc(p, t);
            if (since is TimeSpan s) new OriginalsSince(JobDir, StringComparer.OrdinalIgnoreCase).Mark(p, _clock.UtcNow - s);
            return p;
        }

        void Queue(params string[] paths)
        {
            JobStatus s = JobStatus.Load(JobDir);
            s.OriginalsToDelete.AddRange(paths);
            s.Save(JobDir);
        }

        /// <summary>
        /// I1: „Verschieben“ eines Ordners der Originale (Job-Fenster) vermerkt die verschobenen Originale an ihrem neuen Ort – nur die, die vor
        /// dem Verschieben vermerkt waren (also der Eingang selbst dorthin gebracht hat), ab dem Verschieben. Fremde Dateien bleiben ohne
        /// Vermerk (laufen nie ab); was nicht verschoben wurde, wird nicht vermerkt.
        /// </summary>
        [Fact]
        public void MovedOriginals_RecordedAtNewPlace_OnlyRecordedOnes()
        {
            string mine = File("Alt/Originale/Scan1.pdf", TimeSpan.FromDays(10), since: TimeSpan.FromDays(10));
            string stays = File("Alt/Originale/Scan2.pdf", TimeSpan.FromDays(10), since: TimeSpan.FromDays(10));
            string foreign = File("Alt/Originale/Fremd.pdf", TimeSpan.FromDays(400), since: null);
            IReadOnlyCollection<string> recorded = ExpiredOriginals.Recorded(_fs, JobDir, [mine, stays, foreign]);
            Assert.Equal([mine, stays], recorded.OrderBy(p => p, StringComparer.Ordinal));

            string newMine = _t.P("Neu/Originale/Scan1 (2).pdf"), newForeign = _t.P("Neu/Originale/Fremd.pdf");
            ExpiredOriginals.RecordMoved(_fs, JobDir, recorded, [(mine, newMine), (foreign, newForeign)], _clock.UtcNow);

            Dictionary<string, DateTime> since = new OriginalsSince(JobDir, StringComparer.OrdinalIgnoreCase).Read();
            Assert.Equal(_clock.UtcNow, since[newMine]);
            Assert.False(since.ContainsKey(newForeign));
            Assert.False(since.ContainsKey(mine));                       // der alte Ort gilt nicht mehr
            Assert.Equal(_clock.UtcNow - TimeSpan.FromDays(10), since[stays]);   // nicht verschoben: bleibt, wie es war
        }

        /// <summary>
        /// Rückfrage und Protokollgrund: Einzahl und Mehrzahl für die Originale und für die Tage – nie „älter als 1 Tage“ (R27); auch auf
        /// Englisch übersetzt (nicht der deutsche Text).
        /// </summary>
        [Theory]
        [InlineData(1, 1, "1 Original älter als 1 Tag endgültig löschen?", "Delete 1 original older than 1 day permanently?")]
        [InlineData(1, 30, "1 Original älter als 30 Tage endgültig löschen?", "Delete 1 original older than 30 days permanently?")]
        [InlineData(3, 1, "3 Originale älter als 1 Tag endgültig löschen?", "Delete 3 originals older than 1 day permanently?")]
        [InlineData(3, 30, "3 Originale älter als 30 Tage endgültig löschen?", "Delete 3 originals older than 30 days permanently?")]
        public void Question_SingularAndPlural_ForOriginalsAndDays(int count, int days, string de, string en)
        {
            Assert.Equal(de, ExpiredOriginals.Question(count, days));
            L.Init("en");
            Assert.Equal(en, ExpiredOriginals.Question(count, days));
        }

        [Theory]
        [InlineData(1, "älter als 1 Tag", "older than 1 day")]
        [InlineData(30, "älter als 30 Tage", "older than 30 days")]
        public void OlderThan_SingularAndPlural(int days, string de, string en)
        {
            Assert.Equal(de, ExpiredOriginals.OlderThan(days));
            L.Init("en");
            Assert.Equal(en, ExpiredOriginals.OlderThan(days));
        }

        [Fact]
        public void Due_OnlyOldUnchangedFilesInOriginals_OthersDropped()
        {
            TimeSpan days(int n) => TimeSpan.FromDays(n);
            string alt1 = File("Eingang/Originale/Alt1.pdf", days(41), days(40));
            string alt2 = File("Eingang/Originale/Alt2.pdf", days(400), days(35));     // Rechnung aus einer E-Mail: Datei viel älter als der Vermerk
            string young = File("Eingang/Originale/Jung.pdf", days(12), days(10));     // erst 10 Tage in „Originale“
            string replaced = File("Eingang/Originale/Ersetzt.pdf", days(2), days(40)); // inzwischen durch eine neue Datei gleichen Namens ersetzt
            string unmarked = File("Eingang/Originale/Ohne.pdf", days(90), null);       // ohne Vermerk: Alter unbekannt
            string outside = File("Eingang/Wichtig.pdf", days(90), days(90));          // nicht in „Originale“
            string deeper = File("Eingang/Originale/Unter/Tief.pdf", days(90), days(90));
            string gone = Path.Combine(_job.OriginalsPath(), "Weg.pdf");
            Queue(alt1, alt2, young, replaced, unmarked, outside, deeper, gone);

            IReadOnlyList<string> due = ExpiredOriginals.Due(_fs, _job, JobDir, _clock);

            Assert.Equal([alt1, alt2], due);
            Assert.Equal([alt1, alt2], JobStatus.Load(JobDir).OriginalsToDelete);   // was nicht (mehr) passt, fällt aus der Liste
            foreach (string p in new[] { alt1, alt2, young, replaced, unmarked, outside, deeper }) Assert.True(System.IO.File.Exists(p));

            // längere Liegezeit eingestellt: noch nicht fällig
            _job.KeepDays = 60;
            Assert.Empty(ExpiredOriginals.Due(_fs, _job, JobDir, _clock));
        }

        [Fact]
        public void Delete_RechecksEachFile_DeletesOnlyThose_LogAndListsUpdated()
        {
            string alt1 = File("Eingang/Originale/Alt1.pdf", TimeSpan.FromDays(41), TimeSpan.FromDays(40));
            string alt2 = File("Eingang/Originale/Alt2.pdf", TimeSpan.FromDays(41), TimeSpan.FromDays(40));
            _job.Legacy.Originals = _t.Dir("AlteOriginale");
            string legacy = File("AlteOriginale/Frueher.pdf", TimeSpan.FromDays(50), TimeSpan.FromDays(45));
            Queue(alt1, alt2, legacy);
            IReadOnlyList<string> due = ExpiredOriginals.Due(_fs, _job, JobDir, _clock);
            Assert.Equal([alt1, alt2, legacy], due);

            // zwischen Rückfrage und Löschen ersetzt jemand Alt2 durch eine neue Datei gleichen Namens: die bleibt
            System.IO.File.Delete(alt2);
            System.IO.File.WriteAllText(alt2, "neu");

            OriginalsDeletion r = ExpiredOriginals.Delete(_fs, _job, JobDir, due, _clock);

            Assert.Equal(2, r.Deleted);
            Assert.Empty(r.Problems);
            Assert.False(System.IO.File.Exists(alt1));
            Assert.False(System.IO.File.Exists(legacy));
            Assert.Equal("neu", System.IO.File.ReadAllText(alt2));
            Assert.Empty(JobStatus.Load(JobDir).OriginalsToDelete);
            Dictionary<string, DateTime> since = new OriginalsSince(JobDir, StringComparer.OrdinalIgnoreCase).Read();
            Assert.False(since.ContainsKey(alt1));
            Assert.False(since.ContainsKey(legacy));
            string log = System.IO.File.ReadAllText(r.LogPath!);
            Assert.Contains("Alt1.pdf", log);
            Assert.Contains("Frueher.pdf", log);
            Assert.Contains(L.T("endgültig gelöscht"), log);
            Assert.Contains(L.T("nach Rückfrage im Fenster"), log);

            // Pfade, die nie geprüft wurden (nicht in der Vormerkliste), löscht es auch auf Zuruf nicht
            string other = File("Eingang/Originale/Fremd.pdf", TimeSpan.FromDays(90), TimeSpan.FromDays(90));
            r = ExpiredOriginals.Delete(_fs, _job, JobDir, [other], _clock);
            Assert.Equal(0, r.Deleted);
            Assert.True(System.IO.File.Exists(other));
        }
    }
}
