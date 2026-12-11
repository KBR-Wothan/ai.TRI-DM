using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Aitri
{
    /// <summary>
    /// Zustand eines Jobs nach dem letzten Lauf: &lt;Job-Ordner&gt;\Zustand.json. Geschrieben vom Infobereich-Prozess (Lauf) und vom Fenster
    /// (Meldung gezeigt, Originale gelöscht): Lesen und Schreiben unter <see cref="FileLock"/>, atomar ersetzt; wer ändert statt ersetzt,
    /// nimmt <see cref="Update"/> (liest unter der Sperre neu). Eine kaputte Datei gilt als leer – der nächste Lauf schreibt den Zustand neu.
    /// Dateizugriffe: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class JobStatus
    {
        public const string FileName = @"Zustand.json";
        static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(2);

        public DateTime? LastRunUtc;
        public string LastOutcome = "";
        public string LastSummary = "";
        public int Pending, Errors;
        /// <summary>
        /// Text der Meldung nach dem letzten Lauf, ohne den Namen des Jobs (z. B. „3 Belege warten auf Freigabe, 1 Fehler“); leer = nichts zu
        /// melden. Schreibt der Lauf (je Art des Jobs, beim Belegeingang <see cref="InboxRunner"/>); Infobereich und Hauptfenster zeigen ihn
        /// als „{Job}: {Text}“ (<see cref="JobNotices"/>).
        /// </summary>
        public string Notice = "";
        /// <summary>
        /// False: <see cref="Notice"/> wurde noch nicht gezeigt. Der Lauf setzt es, wenn seine Meldung anders ist als die gespeicherte oder er
        /// etwas Neues brachte (dieselbe Meldung ohne Neues kommt nicht bei jedem Lauf wieder); gezeigt → <see cref="MarkNotified"/>.
        /// </summary>
        public bool Notified = true;
        /// <summary>Abgelaufene Originale ohne Papierkorb: werden nur nach Rückfrage im Fenster endgültig gelöscht.</summary>
        public List<string> OriginalsToDelete = [];

        /// <summary>Der gespeicherte Zustand; fehlt die Datei (oder ist sie kaputt): Vorgaben. Legt nichts an.</summary>
        public static JobStatus Load(string jobDir)
        {
            string path = Path.Combine(jobDir, FileName);
            if (!File.Exists(path)) return new JobStatus();   // ohne Datei keine Sperre: kein Ordner, keine Sperrdatei, wo es nichts gibt
            using (FileLock.Acquire(path, LockTimeout))
                return Read(path);
        }

        /// <summary>Speichert diesen Zustand (atomar, unter der Sperre); legt den Job-Ordner bei Bedarf an.</summary>
        public void Save(string jobDir)
        {
            Directory.CreateDirectory(jobDir);
            string path = Path.Combine(jobDir, FileName);
            using (FileLock.Acquire(path, LockTimeout))
                JobFiles.WriteAtomic(path, JsonSerializer.Serialize(this, JobFiles.Json), overwrite: true);
        }

        /// <summary>Liest unter der Sperre neu, ändert und speichert – für Änderungen aus mehreren Prozessen. Gibt den gespeicherten Stand zurück.</summary>
        public static JobStatus Update(string jobDir, Action<JobStatus> change)
        {
            ArgumentNullException.ThrowIfNull(change);
            Directory.CreateDirectory(jobDir);
            string path = Path.Combine(jobDir, FileName);
            using (FileLock.Acquire(path, LockTimeout))
            {
                JobStatus s = Read(path);
                change(s);
                JobFiles.WriteAtomic(path, JsonSerializer.Serialize(s, JobFiles.Json), overwrite: true);
                return s;
            }
        }

        /// <summary>
        /// Die Meldung <paramref name="notice"/> wurde gezeigt: <see cref="Notified"/> = true – nur, wenn sie noch die gespeicherte ist (eine
        /// Meldung eines neueren Laufs bleibt ungemeldet). Liest unter der Sperre neu; fehlt die Datei, geschieht nichts.
        /// </summary>
        public static void MarkNotified(string jobDir, string notice)
        {
            ArgumentNullException.ThrowIfNull(notice);
            string path = Path.Combine(jobDir, FileName);
            if (!File.Exists(path)) return;
            using (FileLock.Acquire(path, LockTimeout))
            {
                JobStatus s = Read(path);
                if (s.Notified || !string.Equals(s.Notice, notice, StringComparison.Ordinal)) return;
                s.Notified = true;
                JobFiles.WriteAtomic(path, JsonSerializer.Serialize(s, JobFiles.Json), overwrite: true);
            }
        }

        /// <summary>Unter der Sperre: Inhalt der Datei; fehlt sie oder ist sie kaputt, die Vorgaben.</summary>
        static JobStatus Read(string path)
        {
            if (!File.Exists(path)) return new JobStatus();
            try
            {
                JobStatus s = JsonSerializer.Deserialize<JobStatus>(File.ReadAllText(path, Encoding.UTF8), JobFiles.Json) ?? new JobStatus();
                s.LastOutcome ??= "";
                s.LastSummary ??= "";
                s.Notice ??= "";
                s.OriginalsToDelete ??= [];
                s.OriginalsToDelete.RemoveAll(x => x == null);
                return s;
            }
            catch (JsonException)
            {
                return new JobStatus();
            }
        }
    }
}
