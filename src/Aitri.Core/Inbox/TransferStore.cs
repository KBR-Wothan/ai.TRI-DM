using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Aitri
{
    /// <summary>
    /// Zustand einer Datei im Transferordner (Konzept 5.3, 5.8): <see cref="New"/> wartet auf einen Vorschlag, <see cref="Proposed"/> hat einen,
    /// <see cref="Deferred"/> bleibt auf Wunsch im Transfer, <see cref="Filing"/> wird gerade abgelegt, <see cref="Filed"/> ist abgelegt (der
    /// Eintrag bleibt für Rückgängig), <see cref="AlreadyInArchive"/>: eine inhaltsgleiche Datei liegt schon am Ziel.
    /// </summary>
    public enum TransferState { New, Proposed, Deferred, Filing, Filed, AlreadyInArchive }

    /// <summary>
    /// Markierungen eines Eintrags in der Vorschlagsliste (Konzept 5.2, 5.5, 5.8); in Transfer.json als Text. <see cref="Returned"/>: nach
    /// Rückgängig aus dem Archiv zurückgekehrt – bleibt auch bei einem neuen Vorschlag, der dann nie „sicher“ ist (nie automatisch abgelegt,
    /// nicht vorbelegt; R29). <see cref="DataCheck"/>: die Belegdaten sind zu prüfen (<see cref="DocData.NeedsReview"/> oder unbrauchbar) –
    /// nie „sicher“.
    /// </summary>
    [Flags]
    public enum Marks
    {
        None = 0, NewSender = 1, NewFolder = 2, DateMissing = 4, DateYearOnly = 8, Collision = 16, TooLong = 32, PathTooLong = 64,
        CharsReplaced = 128, RightsRemoved = 256, Signed = 512, BlankPages = 1024, OldSettings = 2048, Invalid = 4096, AlreadyInArchive = 8192, EInvoice = 16384,
        Returned = 32768, DataCheck = 65536,
    }

    /// <summary>
    /// Vorschlag für eine Datei: Name (mit Endung) und Ordner relativ zur Archivwurzel, wie sie jetzt gelten (von Hand änderbar), dazu der
    /// ursprüngliche Vorschlag der KI, ihre Begründung, ein neuer Absender (Lang-/Kurzform), ein Problem der Prüfung, „sicher“ und „neuer Ordner“.
    /// <see cref="Manual"/>: in der Vorschlagsliste von Hand geändert und lokal geprüft (<see cref="InboxList.ApplyManual"/>), nicht von der KI.
    /// <see cref="Data"/>: die geprüften Belegdaten (Stufe A), mit der Freigabe gespeichert (<see cref="DocStore"/>); <see cref="DataProblem"/>:
    /// warum die KI keine brauchbaren lieferte.
    /// </summary>
    public sealed class Proposal
    {
        public string Name = "", Folder = "", KiName = "", KiFolder = "", Reason = "";
        public string? NewSenderLong, NewSenderShort, Problem, DataProblem;
        public bool Safe, NewFolder, Manual;
        public DocData? Data;

        /// <summary>Eine unabhängige Kopie (auch der Belegdaten).</summary>
        public Proposal Copy()
        {
            var p = (Proposal)MemberwiseClone();
            p.Data = Data?.Copy();
            return p;
        }
    }

    /// <summary>
    /// Eintrag zu einer Datei im Transferordner (Konzept 5.3). <see cref="File"/>: vollständiger Pfad der Datei im Transfer (auch in einem
    /// bisherigen Transferordner). <see cref="Sha"/>: SHA-256 (Hex, klein) dieser Datei – nach der Texterkennung, also nicht die des Scans; nach
    /// ihr heißt der erkannte Text &lt;Job-Ordner&gt;\Text\&lt;Sha&gt;.txt. <see cref="SourceSha"/>: SHA-256 des Scans im Eingang, unter der er in
    /// <see cref="ProcessedList"/> steht (für <see cref="ProcessedRecord.FinalPath"/> beim Ablegen); leer bei Dateien, die von Hand in den
    /// Transferordner gelegt wurden. <see cref="OriginalName"/>: Name des Scans im Eingang. <see cref="SettingsVersion"/>: Fassung der
    /// Einstellungen beim Vorschlag (<see cref="InboxJob.SettingsVersion"/>). <see cref="FiledPath"/>: Ziel nach dem Ablegen.
    /// <see cref="KiAttempts"/>: bezahlte Antworten der KI ohne brauchbaren Vorschlag (Ablehnung, unbrauchbare Antwort) seit dem letzten
    /// Vorschlag; ab <see cref="InboxRunner.MaxKiAttempts"/> fragt ein Lauf nicht mehr von selbst (R30), „Neu vorschlagen“ schon.
    /// </summary>
    public sealed class TransferEntry
    {
        public string File = "", Sha = "", OriginalName = "";
        public TransferState State;
        public DateTime AddedUtc;
        public Proposal? Proposal;
        public Marks Marks;
        public string? Note, SettingsVersion, FiledPath;
        public string SourceSha = "";
        public int KiAttempts;
    }

    /// <summary>
    /// Die Einträge des Transferordners eines Jobs: &lt;Job-Ordner&gt;\Transfer.json. Geschrieben vom Lauf (Infobereich-Prozess) und vom
    /// Fenster (Freigabe, Neu vorschlagen): <see cref="Update"/> liest unter <see cref="FileLock"/> neu, ändert und ersetzt die Datei atomar – so
    /// geht kein Eintrag eines anderen Prozesses verloren. Eine kaputte Datei gilt als leer und bleibt beim nächsten Schreiben als
    /// „Transfer.json.defekt-&lt;Zeit&gt;“ erhalten (die Dateien im Transfer werden dann neu erkannt und neu vorgeschlagen). Dateizugriffe: nicht
    /// auf dem UI-Thread.
    /// </summary>
    public sealed class TransferStore
    {
        public const string FileName = @"Transfer.json";

        readonly string _dir, _path;

        public TransferStore(string jobDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            _dir = jobDir;
            _path = Path.Combine(jobDir, FileName);
        }

        /// <summary>Die Einträge (frisch gelesen, eigene Kopien); fehlt die Datei oder ist sie kaputt: keine. Legt nichts an.</summary>
        public IReadOnlyList<TransferEntry> Read() => JobLedger.Load(_path, Parse) ?? [];

        /// <summary>Wie <see cref="Read"/>, aber kaputt → null (zum Aufräumen: dann nichts entscheiden); fehlt die Datei: keine Einträge.</summary>
        internal IReadOnlyList<TransferEntry>? ReadIntact() => File.Exists(_path) ? JobLedger.Load(_path, Parse) : [];

        /// <summary>Liest unter der Sperre neu, ändert mit <paramref name="change"/> und ersetzt die Datei atomar. Sperre nicht erhalten → IOException.</summary>
        public void Update(Action<List<TransferEntry>> change)
        {
            ArgumentNullException.ThrowIfNull(change);
            JobLedger.Change(_dir, _path, Parse, () => new List<TransferEntry>(), list =>
            {
                change(list);
                list.RemoveAll(e => e == null);
                return list;
            });
        }

        /// <summary>Inhalt der Datei; kaputt (kein JSON dieser Form) → null. Fehlende Werte einer von Hand bearbeiteten Datei werden ergänzt.</summary>
        static List<TransferEntry>? Parse(string text)
        {
            List<TransferEntry>? list = JobLedger.Deserialize<List<TransferEntry>>(text);
            if (list == null) return null;
            list.RemoveAll(e => e == null);
            foreach (TransferEntry e in list)
            {
                e.File ??= "";
                e.Sha ??= "";
                e.OriginalName ??= "";
                e.SourceSha ??= "";
                if (e.KiAttempts < 0) e.KiAttempts = 0;
                if (e.AddedUtc.Kind == DateTimeKind.Local) e.AddedUtc = e.AddedUtc.ToUniversalTime();
                if (e.Proposal is { } p)
                {
                    p.Name ??= "";
                    p.Folder ??= "";
                    p.KiName ??= "";
                    p.KiFolder ??= "";
                    p.Reason ??= "";
                    if (p.Data is { } d)
                    {
                        d.Type ??= DocTypes.Other;
                        if (string.IsNullOrWhiteSpace(d.Client)) d.Client = DocTypes.DefaultClient;
                        d.Addressee ??= "";
                        d.AddresseeKind ??= @"unbekannt";
                        d.Fields ??= [];
                        d.Fields.RemoveAll(f => f == null);
                        foreach (DocField f in d.Fields)
                        {
                            f.Name ??= "";
                            f.Value ??= "";
                            f.Excerpt ??= "";
                        }
                        d.Notes ??= [];
                        d.Findings ??= [];
                    }
                }
            }
            return list;
        }
    }

    /// <summary>
    /// Listen im Job-Ordner, die mehrere Prozesse schreiben (Transfer.json, Verarbeitet.json, Versuche.json): Lesen und Ändern unter
    /// <see cref="FileLock"/> (&lt;Datei&gt;.lock), atomar ersetzt über eine eigene „.tmp“-Datei (<see cref="JobFiles.WriteAtomic"/>). Eine kaputte
    /// Datei wird nie still überschrieben: vor dem ersten Schreiben bleibt sie als &lt;Datei&gt;.defekt-&lt;Zeit&gt; erhalten.
    /// </summary>
    internal static class JobLedger
    {
        /// <summary>Großzügig: zwei Prozesse ändern in schneller Folge, und der Job-Ordner kann auf einem langsamen Datenträger liegen.</summary>
        internal static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);
        const int MaxBrokenCopies = 1000;

        /// <summary>JSON wie die Job-Dateien; leerer Text oder „null“ → null, ungültig → null.</summary>
        internal static T? Deserialize<T>(string text) where T : class
        {
            try
            {
                return JsonSerializer.Deserialize<T>(text, JobFiles.Json);
            }
            catch (JsonException) { return null; }
        }

        /// <summary>Unter der Sperre gelesen: der Inhalt; fehlt die Datei: null ohne Sperre (es entsteht keine Sperrdatei); kaputt: null.</summary>
        internal static T? Load<T>(string path, Func<string, T?> parse) where T : class
        {
            if (!File.Exists(path)) return null;
            using (FileLock.Acquire(path, LockTimeout))
                return File.Exists(path) ? parse(File.ReadAllText(path, Encoding.UTF8)) : null;
        }

        /// <summary>
        /// Unter der Sperre: lesen (fehlt die Datei: <paramref name="empty"/>; kaputt: beiseitelegen, dann <paramref name="empty"/>),
        /// <paramref name="change"/> anwenden und – wenn es nicht null zurückgibt – atomar schreiben. Legt den Ordner bei Bedarf an.
        /// </summary>
        internal static void Change<T>(string dir, string path, Func<string, T?> parse, Func<T> empty, Func<T, T?> change) where T : class
        {
            Directory.CreateDirectory(dir);
            using (FileLock.Acquire(path, LockTimeout))
            {
                T? data = null;
                if (File.Exists(path))
                {
                    data = parse(File.ReadAllText(path, Encoding.UTF8));
                    if (data == null) KeepBroken(path);
                }
                T? result = change(data ?? empty());
                if (result != null) JobFiles.WriteAtomic(path, JsonSerializer.Serialize(result, JobFiles.Json), overwrite: true);
            }
        }

        /// <summary>Unter der Sperre: kaputte Datei als „&lt;Datei&gt;.defekt-&lt;Zeit&gt;“ kopieren. Gelingt das nicht: IOException – nie still überschreiben.</summary>
        internal static void KeepBroken(string path)
        {
            string stamp = DateTime.UtcNow.ToString(@"yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            for (int n = 1; n <= MaxBrokenCopies; n++)
            {
                string copy = path + @".defekt-" + stamp + (n == 1 ? "" : "-" + n.ToString(CultureInfo.InvariantCulture));
                if (File.Exists(copy)) continue;
                File.Copy(path, copy, overwrite: false);
                return;
            }
            throw new IOException(L.F("Die beschädigte Datei {0} ließ sich nicht sichern.", path));
        }
    }
}
