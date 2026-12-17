using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Aitri.Resilienz
{
    /// <summary>Einstellungen eines Sicherungslaufs.</summary>
    public sealed class RunOptions
    {
        public bool Full;
        public bool DryRun;
        public DateTime Now = DateTime.Now;
        /// <summary>Nur für Tests: "move" bricht nach dem Versionieren ab, "copy" nach dem Kopieren, "sync" nach dem Abgleich;
        /// "diskfull" wirft beim Kopieren bzw. Abgleichen eine IOException mit HResult 0x80070070 (Datenträger voll).</summary>
        public string FailAfter;
        /// <summary>Darf der Lauf einen Zielordner ohne Job-Kennung (_archivemanager/job.txt) für diesen Job übernehmen? Nur ein Lauf von
        /// Hand (F1): ein Lauf ohne Fenster endet sonst mit <see cref="RunReport.Unclaimed"/>, ohne etwas zu schreiben – so landen keine
        /// Daten auf einem fremden Laufwerk, das denselben Buchstaben bekommen hat. Ein Probelauf darf immer (er schreibt nichts).
        /// Vorgabe false (sicher): Wer übernehmen lassen will, setzt es ausdrücklich (TargetJobRunner: nur bei RunReason.Manual ohne NoClaim).</summary>
        public bool MayClaim;
        /// <summary>Verschlüsseltes Ziel: das Kennwort des Jobs (gelesen vom Aufrufer über IJobSecrets); null = keins – dann läuft ein
        /// verschlüsseltes Ziel nicht (<see cref="BackupResult.PasswordMissing"/>). Geht nur über die Umgebung an restic, nie in Protokolle,
        /// Verlauf oder Meldungen.</summary>
        public string Password;
    }

    /// <summary>Ergebnis eines Laufs. Nur verschlüsselte Ziele: PasswordMissing (Kennwort fehlt, ist nicht lesbar oder passt nicht),
    /// RepoMismatch (Sicherung am Ziel fehlt oder ist eine andere). Im Verlauf stehen die Namen – neue Werte nur am Ende, nie umbenennen.</summary>
    public enum BackupResult { Ok, Warnings, Failed, TargetUnreachable, AuthExpired, AuthMissing, QuotaFull, Blocked, AlreadyRunning, PasswordMissing, RepoMismatch }

    /// <summary>Bericht eines Sicherungslaufs.</summary>
    public sealed class RunReport
    {
        public string JobId, JobName, TargetId, TargetName, Stamp;
        public DateTime Start, End;
        public int New, Changed, Versioned, Deleted, Skipped, Online;
        public long Bytes;
        public List<string> Warnings = new List<string>();
        public List<string> Errors = new List<string>();
        /// <summary>Probelauf: geplante Änderungen ("+ " neu, "* " geändert, "- " gelöscht).</summary>
        public List<string> Planned = new List<string>();
        /// <summary>Spiegel, Abgleichlauf: Dateien, die am Ziel vom letzten Stand abwichen (dort geändert, gelöscht oder
        /// hinzugefügt) und auf den Stand der Quelle gebracht wurden – Anzahl und Pfade ("&lt;Quellname&gt;/…").</summary>
        public int Corrected;
        public List<string> CorrectedRels = new List<string>();
        public bool Full, DryRun;
        /// <summary>Verschlüsseltes Ziel: Kennung des Stands, den dieser Lauf angelegt hat (leer: keiner), und die Anzahl der Stände des
        /// Jobs am Ziel danach (0: unbekannt).</summary>
        public string Snapshot = "";
        public int Snapshots;
        public BackupResult Result;
        /// <summary>Der Lauf wurde abgebrochen (Ergebnis Failed mit „Abgebrochen.“): gefahrlos, der nächste Lauf setzt fort –
        /// die Oberfläche zeigt das nicht als Fehler.</summary>
        public bool Cancelled;
        /// <summary>Der Zielordner gehört noch keinem Job (keine Job-Kennung), und der Lauf durfte ihn nicht übernehmen
        /// (<see cref="RunOptions.MayClaim"/>): Ergebnis Failed, am Ziel nichts geändert.</summary>
        public bool Unclaimed;
    }

    /// <summary>Feste, sprachunabhängige Ordnernamen im Ziel.</summary>
    public static class TargetLayout
    {
        public const string Current = "aktuell", Versions = "versionen", Meta = "_archivemanager";
        public const string States = "staende", Moved = "verschoben", Readme = "LIESMICH.txt", Logs = "protokolle";
        /// <summary>In _archivemanager: zu welchem Job der Zielordner gehört.</summary>
        public const string JobMarker = "job.txt";
        /// <summary>Spiegel: die einzige Verwaltungsdatei, direkt im Zielordner (Bindung, Stempel, Lesetext).</summary>
        public const string MirrorMarker = "_ArchiveManager-Spiegel.txt";
    }

    /// <summary>
    /// Führt einen Sicherungslauf ins normale Format aus (aktuell / versionen / _archivemanager); Ziele mit der Ablageart
    /// „Spiegel“ übergibt Run nach der gemeinsamen Prüfung (Sperre, Anmeldung, Check) an MirrorRunner. Jeder Zugriff aufs Ziel
    /// geht über TargetFs (rclone) – für lokale, Netz- und Cloud-Ziele gleich; Pfade am Ziel sind relativ zur Zielwurzel,
    /// mit '/'. Der lokale Zustand je Auftrag und Ziel (letzter.tsv.gz, offen.tsv, abgleich.txt, lauf.lock) liegt im
    /// Datenordner. Größe und Zeit am Ziel werden je Teilbaum bzw. je Dateiliste gebündelt geholt, nie je Datei.
    ///
    /// Grenze von TargetFs: Fehlt die Zielwurzel oder ist sie gerade nicht erreichbar (z. B. Netzfreigabe mitten im Lauf
    /// weg), liefern Stat und List „leer“ statt eines Fehlers. Der Lauf prüft das Ziel deshalb vorher mit Check und
    /// leitet aus „fehlt am Ziel“ nie eine Löschung oder ein Verwerfen ab: Fehlt eine Fassung, wird sie nicht versioniert
    /// (Warnung) bzw. nicht in den Stand aufgenommen, und der nächste Lauf versucht es erneut. Gelöscht wird am Ziel nur,
    /// was eine Abfrage dort vorgefunden hat.
    /// </summary>
    public static class BackupRunner
    {
        // Was MirrorRunner (MirrorRun.cs) mitbenutzt, ist internal.
        internal const string LastFile = "letzter.tsv.gz", ListFile = "liste.txt";
        const string OpenFile = "offen.tsv";
        // FullMark: Stempel eines begonnenen, noch nicht abgeschlossenen Abgleichlaufs
        internal const string FullMark = "abgleich.txt", FilterFile = "filter.txt";
        const string LockFile = "lauf.lock";
        internal const string StampFormat = "yyyy-MM-dd_HHmmss";
        // Erste Zeile von _archivemanager/job.txt (Format, Version)
        const string JobMarkerHeader = "#CSAM-JOB 1";

        // Bewusst nicht übersetzt: muss unabhängig von der Sprache der Oberfläche gleich sein.
        const string ReadmeText =
"ai.TRI – Sicherung\r\n" +
"==================\r\n" +
"\r\n" +
"Aufbau dieses Ordners:\r\n" +
"  aktuell\\<Quelle>\\…                 der aktuelle Stand aller gesicherten Dateien\r\n" +
"  versionen\\<Datum>\\<Quelle>\\…       ältere Fassungen geänderter und gelöschter Dateien;\r\n" +
"                                     <Datum> (JJJJ-MM-TT_HHMMSS) ist der Lauf, der sie dorthin verschoben hat\r\n" +
"  _archivemanager\\staende            welche Datei zu welchem Stand gehörte (eine Liste je Lauf)\r\n" +
"  _archivemanager\\verschoben         welche Dateien ein Lauf nach versionen verschoben hat\r\n" +
"  _archivemanager\\job.txt            zu welchem Job dieser Ordner gehört; jeder Job braucht einen eigenen Zielordner\r\n" +
"\r\n" +
"Wiederherstellen ohne Programm (z. B. im Explorer):\r\n" +
"  Den aktuellen Stand einfach aus „aktuell“ kopieren.\r\n" +
"  Ältere Versionen liegen in „versionen\\<Datum>“: Eine Datei, die am Datum X geändert oder\r\n" +
"  gelöscht wurde, findet sich dort in ihrer Fassung von vor diesem Lauf.\r\n" +
"  Welche Datei zu welchem Stand gehörte, steht in „_archivemanager\\staende“.\r\n" +
"\r\n" +
"Bitte in diesem Ordner nichts von Hand ändern.\r\n" +
"\r\n" +
"\r\n" +
"ai.TRI – Backup\r\n" +
"===============\r\n" +
"\r\n" +
"Layout of this folder:\r\n" +
"  aktuell\\<source>\\…                 the current state of all backed-up files\r\n" +
"  versionen\\<date>\\<source>\\…       older versions of changed and deleted files;\r\n" +
"                                     <date> (YYYY-MM-DD_HHMMSS) is the run that moved them there\r\n" +
"  _archivemanager\\staende            which file belonged to which state (one list per run)\r\n" +
"  _archivemanager\\verschoben         which files a run moved to versionen\r\n" +
"  _archivemanager\\job.txt            which job this folder belongs to; each job needs its own target folder\r\n" +
"\r\n" +
"Restoring without the program (e.g. in Explorer):\r\n" +
"  Simply copy the current state from \"aktuell\".\r\n" +
"  Older versions are in \"versionen\\<date>\": a file that was changed or deleted on date X\r\n" +
"  can be found there as it was before that run.\r\n" +
"  Which file belonged to which state is listed in \"_archivemanager\\staende\".\r\n" +
"\r\n" +
"Please do not change anything in this folder by hand.\r\n";

        /// <summary>Schwerer Fehler: Lauf endet, nichts wird abgeschlossen. Problem: von rclone erkannte Fehlerart, sie
        /// bestimmt das Ergebnis (Anmeldung abgelaufen, Speicher voll …); None = Failed.</summary>
        internal sealed class RunFailed : Exception
        {
            public RcloneProblem Problem { get; }
            /// <summary>Der rclone-Aufruf, an dem der Lauf scheiterte (aus Call), sonst null – z. B. für die Aktionen, die
            /// rclone bis zum Fehler schon ausgeführt hat.</summary>
            public RcloneResult Result { get; }
            public RunFailed(string msg, RcloneProblem problem = RcloneProblem.None, RcloneResult result = null) : base(msg)
            {
                Problem = problem;
                Result = result;
            }
        }

        /// <summary>Zielordner ohne Job-Kennung, den der Lauf nicht übernehmen darf (RunOptions.MayClaim).</summary>
        internal sealed class NotClaimed : Exception
        {
            public NotClaimed(string msg) : base(msg) { }
        }

        /// <summary>Der Lauf endet mit einem bestimmten Ergebnis (verschlüsselte Ziele: Kennwort, Sicherung am Ziel); RunLocked übernimmt
        /// Meldung und Ergebnis.</summary>
        internal sealed class RunStopped : Exception
        {
            public BackupResult Result { get; }
            public RunStopped(BackupResult result, string message) : base(message) { Result = result; }
        }

        /// <summary>So viel Platz muss am Ziel über die zu kopierenden Bytes hinaus frei bleiben (Verwaltungsdateien, Protokoll); darunter
        /// gilt ein lokales oder Netz-Ziel nach einem Fehler als voll.</summary>
        internal const long FreeReserve = 64L * 1024 * 1024;

        static readonly IFileSystem WinFs = OperatingSystem.IsWindows() ? new global::Aitri.Platform.Windows.WinFileSystem() : null;

        /// <summary>Freier Platz eines lokalen oder Netz-Pfads (auch UNC; fehlt der Ordner, zählt der nächste vorhandene darüber) in Bytes;
        /// null = unbekannt. Tests: ersetzbar (Sammlung „BackupPaths“).</summary>
        internal static Func<string, long?> FreeBytes = DefaultFreeBytes;

        /// <summary>Der freie Platz über die Dateisystem-Schicht von Windows (Aitri.Platform.Windows).</summary>
        internal static long? DefaultFreeBytes(string path)
        {
            if (WinFs == null || string.IsNullOrEmpty(path)) return null;
            try
            {
                long f = WinFs.FreeSpace(path);
                return f < 0 ? null : f;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Ist das der Windows-Fehler „Datenträger voll“ (0x70 ERROR_DISK_FULL bzw. 0x27 ERROR_HANDLE_DISK_FULL)?</summary>
        internal static bool IsDiskFull(Exception ex)
        {
            return ex is IOException && (ex.HResult == unchecked((int)0x80070070) || ex.HResult == unchecked((int)0x80070027));
        }

        // Freier Platz am lokalen oder Netz-Ziel (null: Cloud oder unbekannt)
        static long? FreeAt(Dest d)
        {
            if (!d.Fs.IsLocal) return null;
            try { return FreeBytes(d.Path); }
            catch (Exception) { return null; }
        }

        // U17: Vorabprüfung vor dem ersten Verschieben oder Kopieren – reicht der freie Platz am lokalen oder Netz-Ziel nicht für die zu
        // kopierenden Bytes und die Reserve, endet der Lauf als „Ziel voll“, ohne am Ziel etwas zu ändern.
        static void CheckFreeSpace(Dest d, long bytes)
        {
            long? free = FreeAt(d);
            if (free == null || free.Value >= bytes + FreeReserve)
            {
                // ab hier ändert der Lauf das Ziel: erst jetzt heißt „kaum noch Platz nach einem Fehler“ auch „Ziel voll“
                d.Changing = true;
                return;
            }
            throw new RunFailed(BackupLog.TargetFullText(StoreMode.TimeTravel) + " "
                + L.F("Frei: {0}, nötig: {1}.", Fmt.Size(free.Value), Fmt.Size(bytes + FreeReserve)), RcloneProblem.QuotaFull);
        }

        // Ein Schreibfehler „Datenträger voll“ (Windows 0x70/0x27) beim Schreiben ans Ziel: „Ziel voll“. Heute schreibt der Lauf ans Ziel nur
        // über rclone (Fehlertext, Call) – diesen Weg nimmt nur der Testhaken FailAfter = "diskfull" beim Kopieren bzw. Abgleichen.
        static RunFailed TargetDiskFull()
        {
            return new RunFailed(BackupLog.TargetFullText(StoreMode.TimeTravel), RcloneProblem.QuotaFull);
        }

        internal sealed class Source
        {
            public string Root, Name;
            public bool Readable;
            // relativ zur Quelle, Ordner mit '/' am Ende ("" = die Quelle selbst)
            public List<string> Skipped = new List<string>(), Unreadable = new List<string>();
        }

        // Ergebnis des Einlesens aller Quellen
        internal sealed class Scanned
        {
            public ExcludeRules Rules;
            public List<Source> Sources = new List<Source>();
            public List<IndexEntry> Now = new List<IndexEntry>();
            // letzter Stand ohne die Einträge nicht lesbarer Quellen und Ordner
            public Dictionary<string, IndexEntry> LastForDiff;
            // Einträge nicht lesbarer Quellen und Ordner: bleiben wie sie sind
            public List<IndexEntry> Carried = new List<IndexEntry>();
            public int Skipped;
        }

        // Das Ziel eines Laufs: Zugriff über TargetFs, rclone für Übertragungen, Warnungen zu doppelten Namen.
        internal sealed class Dest
        {
            public readonly TargetFs Fs;
            public readonly Rclone Rc;
            public readonly TargetKind Kind;
            // Pfad des Ziels (lokal, UNC; bei Cloud-Zielen der Ordner beim Anbieter) – für den freien Platz
            public readonly string Path;
            // Zeitreise: die Vorabprüfung ist bestanden, der Lauf ändert das Ziel (CheckFreeSpace)
            public bool Changing;
            readonly RunReport rep;
            readonly HashSet<string> dups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> stands;

            public Dest(TargetFs fs, Rclone rc, TargetKind kind, RunReport rep)
            {
                Fs = fs;
                Rc = rc;
                Kind = kind;
                Path = fs.TargetPath;
                this.rep = rep;
            }

            // Einträge in relDir (ein rclone-Aufruf; fehlt der Ordner: leer)
            public Dictionary<string, TargetEntry> List(string relDir, bool recursive)
            {
                var m = Fs.List(relDir, recursive);
                Dups(relDir);
                return m;
            }

            // Größe und Zeit der genannten Dateien unter relDir (ein rclone-Aufruf; fehlende fehlen, Ordner ebenso)
            public Dictionary<string, TargetEntry> Stat(string relDir, IEnumerable<string> rels)
            {
                var m = Fs.Stat(relDir, rels);
                Dups(relDir);
                return m;
            }

            // Wie Stat, dieselben Dateien in mehreren Ordnern auf einmal (ein rclone-Aufruf); je Ordner ein Ergebnis
            public Dictionary<string, TargetEntry>[] StatIn(string[] dirs, List<string> rels)
            {
                var all = new List<string>();
                foreach (var dir in dirs) foreach (var r in rels) all.Add(dir + "/" + r);
                var m = Stat("", all);
                var res = new Dictionary<string, TargetEntry>[dirs.Length];
                for (int i = 0; i < dirs.Length; i++)
                {
                    res[i] = new Dictionary<string, TargetEntry>(StringComparer.OrdinalIgnoreCase);
                    string pre = dirs[i] + "/";
                    foreach (var kv in m)
                        if (kv.Key.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) res[i][kv.Key.Substring(pre.Length)] = kv.Value;
                }
                return res;
            }

            // Doppelte Namen am Ziel (nur durch Eingriffe von Hand, z. B. bei Google Drive): Warnung, es gilt der erste
            // Eintrag, der Lauf geht weiter.
            void Dups(string relDir)
            {
                foreach (var d in Fs.Duplicates)
                {
                    string rel = relDir.Length == 0 ? d : relDir + "/" + d;
                    if (dups.Add(rel)) rep.Warnings.Add(L.F("Am Ziel gibt es diesen Namen mehrfach: {0}", rel));
                }
            }

            // Stempel der Stände im Ziel (_archivemanager/staende), aufsteigend. Einmal je Lauf aufgelistet: Seinen
            // eigenen Stand schreibt der Lauf erst ganz am Ende (Finish).
            public List<string> Stands()
            {
                if (stands != null) return stands;
                var l = new List<string>();
                foreach (var kv in List(TargetLayout.Meta + "/" + TargetLayout.States, false))
                {
                    if (kv.Value.IsDir) continue;
                    string n = kv.Key;
                    DateTime dt;
                    if (n.EndsWith(".tsv.gz", StringComparison.OrdinalIgnoreCase)
                        && DateTime.TryParseExact(n.Substring(0, n.Length - 7), StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                        l.Add(n.Substring(0, n.Length - 7));
                }
                l.Sort(StringComparer.Ordinal);
                stands = l;
                return l;
            }
        }

        public static RunReport Run(BackupJob job, BackupTarget target, RunOptions o, Progress p)
        {
            return Run(job, target, o, p, null);
        }

        /// <summary>heldLock: die Sperre von BackupRunLock.TryAcquire, die der Aufrufer schon hält (z. B. --cli job, das danach
        /// unter derselben Sperre die Protokolle schreibt); null = Run holt sie selbst und gibt sie am Ende frei.</summary>
        internal static RunReport Run(BackupJob job, BackupTarget target, RunOptions o, Progress p, IDisposable heldLock)
        {
            if (o == null) o = new RunOptions();
            if (p == null) p = new Progress();
            // Mengen plant der Lauf selbst (Gesamtmenge vor der Übertragung, über alle rclone-Aufrufe zusammengezählt)
            p.Planned = true;
            var rep = new RunReport
            {
                JobId = job.Id,
                JobName = job.Name,
                TargetId = target.Id,
                TargetName = target.Name,
                Start = DateTime.Now,
                Full = o.Full,
                DryRun = o.DryRun,
                Stamp = o.Now.ToString(StampFormat, CultureInfo.InvariantCulture),
            };

            // 0. Nur ein Lauf je Windows-Benutzer (Oberfläche und --cli job zusammen) – sonst nichts anfassen
            if (heldLock != null) return RunLocked(job, target, o, p, rep);
            IDisposable userLock;
            try { userLock = BackupRunLock.TryAcquire(); }
            catch (Exception ex) { return Stop(rep, BackupResult.Failed, ex.Message); }
            if (userLock == null) return Stop(rep, BackupResult.AlreadyRunning, L.T("Lauf läuft bereits"));
            using (userLock) return RunLocked(job, target, o, p, rep);
        }

        /// <summary>Zugriff aufs Ziel für Lauf und Vergleichsansicht: rclone mit der Konfiguration des Ziels und dem Testhaken
        /// des Laufs. null bei einem Cloud-Ziel ohne nutzbare Anmeldung – das Kennwort der Konfiguration ist nicht lesbar, oder
        /// das Konto (Remote) fehlt in der Konfiguration (z. B. nach dem Zurücksetzen einer verlorenen Konfiguration).</summary>
        internal static TargetFs OpenTarget(BackupTarget target, Progress p, out Rclone rc)
        {
            rc = null;
            if (target.IsCloud && (RcloneConfig.PasswordLost() || !RcloneConfig.Remotes().Contains(target.Remote ?? ""))) return null;
            rc = Rclone.For(target);
            rc.AfterRun = TestAfterCall;
            return new TargetFs(target, rc) { Progress = p };
        }

        static RunReport RunLocked(BackupJob job, BackupTarget target, RunOptions o, Progress p, RunReport rep)
        {
            // Bis feststeht, dass der Zielordner erreichbar ist und diesem Job gehört, bleibt der Stempel leer: Endet der
            // Lauf vorher, schreibt auch das Protokoll nichts ins Ziel (nie in einen ungeprüften oder fremden Ordner).
            string stamp = rep.Stamp;
            rep.Stamp = null;

            // Quelle ohne Namen (von Hand angelegt statt über AddSource): ihre Dateien lägen sonst direkt in aktuell.
            // Namen vergeben wie beim Laden einer alten Auftragsdatei.
            if (job.Sources.Exists(s => string.IsNullOrEmpty(s.Name))) BackupJobStore.Normalize(job);
            // Jeder Quellname muss ein einzelner Ordnername sein (R26), vor jedem Zugriff aufs Ziel
            string bad = InvalidSourceName(job);
            if (bad != null) return Stop(rep, BackupResult.Failed, bad);
            // M10: die Prüfungen des Auftragsfensters für Ziele noch einmal (--cli job, von Hand bearbeitete Job-Dateien): Ziel
            // in einer Quelle oder eine Quelle darin, Ziele ineinander – auch mit denen anderer gespeicherter Aufträge (I1: deren
            // Abgleich löschte bzw. versionierte diese Sicherung). Sind die Aufträge nicht lesbar, läuft der Lauf mit Warnung.
            List<BackupJob> others = null;
            try { others = BackupJobStore.LoadForConflicts(); }
            catch (Exception ex)
            {
                rep.Warnings.Add(L.F("Die Aufträge sind nicht lesbar – ob ein Ziel eines anderen Auftrags in diesem Ziel liegt, wurde nicht geprüft: {0}", ex.Message));
            }
            bad = JobCheck.RunConflict(job, target, others);
            if (bad != null) return Stop(rep, BackupResult.Failed, bad);

            // Verschlüsseltes Ziel ohne Kennwort: nicht einmal das Ziel ansehen (der Aufrufer liest es; ohne Kennwort startet restic nie)
            if (target.Mode == StoreMode.Encrypted && string.IsNullOrEmpty(o.Password))
                return Stop(rep, BackupResult.PasswordMissing, ResticRunner.PasswordMissingText);

            // 1. Ziel prüfen – bei Misserfolg nichts anfassen, auch lokal nicht
            Dest d;
            try
            {
                // Cloud-Ziel ohne nutzbare Anmeldung: Kennwort der Konfiguration nicht lesbar, oder das Konto (Remote) fehlt
                // in der Konfiguration (z. B. nach dem Zurücksetzen einer verlorenen Konfiguration)
                Rclone rc;
                var fs = OpenTarget(target, p, out rc);
                if (fs == null) return Stop(rep, BackupResult.AuthMissing, RcloneErrors.MissingText(target.Kind));
                var check = fs.Check();
                if (!check.Ok) return Stop(rep, ResultOf(check.Problem), check.Message);
                d = new Dest(fs, rc, target.Kind, rep);
            }
            catch (OperationCanceledException) { rep.Cancelled = true; return Stop(rep, BackupResult.Failed, L.T("Abgebrochen.")); }
            catch (Exception ex) { return Stop(rep, BackupResult.Failed, ex.Message); }

            FileStream runLock = null;
            var problem = RcloneProblem.None;
            BackupResult? stopped = null;
            try
            {
                string state = BackupPaths.TargetState(job.Id, target.Id);
                // Nur ein Lauf je Auftrag und Ziel: liste.txt, filter.txt, offen.tsv und abgleich.txt
                // haben feste Namen. Die Sperre gilt bis zum Ende des Laufs. Seit BackupRunLock (ein Lauf je Benutzer) greift
                // sie nur noch, wenn ein älteres Programm (Stufe 1, ohne BackupRunLock) gleichzeitig läuft – deshalb bleibt sie.
                runLock = LockRun(state);

                // Spiegel: eigene Zielbindung über die Verwaltungsdatei statt _archivemanager/job.txt, eigener Ablauf. Den
                // Stempel setzt MirrorRunner erst nach der Prüfung der Bindung (Protokolle schreibt ein Spiegel ohnehin
                // nur lokal). Verschlüsselt: restic-Repository, gebunden über repo.txt im lokalen Stand (ResticRunner).
                switch (target.Mode)
                {
                    case StoreMode.Mirror: MirrorRunner.Run(job, d.Fs, state, o, p, rep); break;
                    case StoreMode.TimeTravel: RunTimeTravel(job, d, state, stamp, o, p, rep); break;
                    case StoreMode.Encrypted: ResticRunner.Run(job, target, state, o, p, rep); break;
                    default: throw new NotSupportedException(@"StoreMode " + target.Mode);
                }
            }
            catch (NotClaimed ex) { rep.Errors.Add(ex.Message); rep.Unclaimed = true; }
            catch (RunStopped ex) { rep.Errors.Add(ex.Message); stopped = ex.Result; }
            catch (RunFailed ex) { rep.Errors.Add(ex.Message); problem = ex.Problem; }
            catch (TargetException ex) { rep.Errors.Add(ex.Message); problem = ex.Problem; }
            catch (OperationCanceledException) { rep.Cancelled = true; rep.Errors.Add(L.T("Abgebrochen.")); }
            catch (Exception ex)
            {
                // „Datenträger voll“ direkt aus System.IO betrifft nur dieses Laufwerk (Datenordner mit dem Zwischenstand, Temp-Dateien) – das
                // Ziel schreibt der Lauf nur über rclone. Eigener Text, Ergebnis bleibt „Fehlgeschlagen“ (nicht „Ziel voll“)
                rep.Errors.Add(IsDiskFull(ex)
                    ? L.F("Auf dem eigenen Laufwerk ist kein Platz für den Zwischenstand der Sicherung (Datenordner oder Temp-Ordner): {0}", ex.Message)
                    : ex.Message);
            }
            finally
            {
                if (runLock != null) runLock.Dispose();
                p.EndAmounts();    // auch nach einem Fehler mitten in der Übertragung: keine Mengenangabe mehr
            }

            // F3: Ziel voll, sprachunabhängig – gescheitert ohne erkannte Fehlerart, und am lokalen oder Netz-Ziel ist (fast) kein Platz mehr frei
            // Nur, wenn der Lauf das Ziel schon änderte (Vorabprüfung bestanden): nie bei Ablehnungen der Zielbindung, Probeläufen, Spiegeln
            if (rep.Errors.Count > 0 && problem == RcloneProblem.None && !rep.Cancelled && !rep.Unclaimed && d.Changing)
            {
                long? free = FreeAt(d);
                if (free != null && free.Value < FreeReserve) problem = RcloneProblem.QuotaFull;
            }
            // Ziel voll am lokalen oder Netz-Ziel: der Hinweis (bei Zeitreise: ältere Fassungen in „versionen“) als erste Meldung
            if (problem == RcloneProblem.QuotaFull && d.Fs.IsLocal)
            {
                string full = BackupLog.TargetFullText(target.Mode), first = BackupLog.TargetFullText(StoreMode.Mirror);
                if (!rep.Errors.Exists(e => e.StartsWith(full, StringComparison.Ordinal)))
                {
                    // die Meldung von rclone beginnt schon mit dem ersten Satz („Am Ziel ist kein Platz mehr frei.“): einmal, mit dem Hinweis
                    int i = rep.Errors.FindIndex(e => e.StartsWith(first, StringComparison.Ordinal));
                    if (i < 0) rep.Errors.Insert(0, full);
                    else
                    {
                        string rest = rep.Errors[i].Substring(first.Length);
                        rep.Errors.RemoveAt(i);
                        rep.Errors.Insert(0, full + rest);
                    }
                }
            }

            rep.End = DateTime.Now;
            rep.Result = rep.Errors.Count > 0 ? stopped ?? ResultOf(problem)
                : rep.Warnings.Count > 0 ? BackupResult.Warnings : BackupResult.Ok;
            return rep;
        }

        // R26: Der Name einer Quelle ist ihr Ordner am Ziel (aktuell/<Name> bzw. <Ziel>/<Name>) und muss deshalb ein einzelner,
        // gewöhnlicher Ordnername sein. ".", ".." oder ein Pfad schickten Abgleich, Kopieren und Löschen in die Zielwurzel,
        // darüber oder in einen fremden Unterordner; der Name der Verwaltungsdatei eines Spiegels ist ebenso tabu. Rückgabe:
        // Fehlermeldung für den ersten solchen Namen, sonst null. (Nur von Hand bearbeitete Aufträge können so etwas enthalten;
        // SourceScan.SourceName vergibt solche Namen nie. '|' trennt die Namen in der Verwaltungsdatei des Spiegels.)
        // R27: ebenso zwei Quellen mit demselben Namen (ohne Groß-/Kleinschreibung): Sie teilten sich einen Ordner am Ziel, und
        // jeder Abgleich löschte die Dateien der anderen (AddSource vergibt nie doppelte Namen).
        // M9: auch ein Name mit Leerzeichen oder Punkt am Ende – als Wurzel einer Übertragung (Address) kürzt rclone ihn bei
        // lokalen Zielen, die Übertragung ginge in einen anderen Ordner.
        // Endet ein Namensteil des Pfads mit Leerzeichen oder Punkt? ("." und ".." als ganze Teile zählen nicht: Path.GetFullPath
        // löst sie auf; Laufwerk "C:" und der Vorsatz "\\?\" ebenso nicht.)
        internal static bool OddPath(string path)
        {
            foreach (var part in (path ?? "").Split('\\', '/'))
            {
                if (part.Length == 0 || part == "." || part == ".." || part == "?") continue;
                char c = part[part.Length - 1];
                if (c == ' ' || c == '.') return true;
            }
            return false;
        }

        internal static string InvalidSourceName(BackupJob job)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in job.Sources)
            {
                string n = s.Name ?? "";
                // Ein Quellordner, dessen Pfad einen Namen mit Leerzeichen oder Punkt am Ende enthält: rclone kürzt einen
                // solchen Pfad als Wurzel einer Übertragung und läse einen anderen Ordner (oder keinen). Der Name der Quelle
                // käme beim erneuten Hinzufügen wieder genauso heraus – deshalb hier der Hinweis, der wirklich hilft.
                if (OddPath(s.Path))
                    return L.F("Der Quellordner „{0}“ kann nicht gesichert werden: Ein Ordnername in seinem Pfad endet mit einem Leerzeichen oder Punkt. Bitte diesen Ordner umbenennen oder den Ordner darüber als Quelle wählen.", s.Path);
                if (n.Trim().Trim('.').Length == 0 || n.IndexOfAny(invalid) >= 0 || n.EndsWith(" ", StringComparison.Ordinal) || n.EndsWith(".", StringComparison.Ordinal)
                    || string.Equals(n, TargetLayout.MirrorMarker, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(n, TargetLayout.MirrorMarker + ".tmp", StringComparison.OrdinalIgnoreCase))
                    return L.F("Der Name der Quelle „{0}“ ist als Ordnername am Ziel nicht zulässig – bitte die Quelle im Auftrag entfernen und neu hinzufügen.", n);
                if (!seen.Add(n))
                    return L.F("Zwei Quellen haben denselben Namen „{0}“ – bitte eine davon im Auftrag entfernen und neu hinzufügen.", n);
            }
            return null;
        }

        // Lauf mit Zeitreise (aktuell / versionen / _archivemanager); stamp: Stempel aus RunOptions.Now.
        static void RunTimeTravel(BackupJob job, Dest d, string state, string stamp, RunOptions o, Progress p, RunReport rep)
        {
            // Gehört der Zielordner diesem Job? Vor jedem Blick auf die Stände und vor jeder Änderung.
            // Scheitert die Prüfung, bleibt der Stempel leer: dann schreibt auch das Protokoll nichts ins Ziel.
            CheckOwner(job, d, state, o.DryRun, o.MayClaim);
            rep.Stamp = stamp;
            // Halbe Dateien eines hart beendeten Laufs (I5) – vor allem anderen, nicht im Probelauf
            if (!o.DryRun) CleanPartial(d, state);

            StateIndex last = ReadLast(Path.Combine(state, LastFile));
            // Abgleichlauf: angefordert, kein lokaler Stand (erster Lauf, Datenordner geleert)
            // oder ein abgebrochener Abgleichlauf wartet auf seine Fortsetzung.
            rep.Full = o.Full || last == null || File.Exists(Path.Combine(state, FullMark));
            // Der reguläre Lauf vertraut dem lokalen Stand und schaut nicht ins Ziel. Kennt das Ziel
            // diesen Stand nicht (geleert, neu aufgebaut, anderer Datenträger) oder hat es einen
            // neueren (lokaler Datenordner aus einer alten Sicherung), passt beides nicht zusammen.
            if (last != null && !TargetKnows(d, last.Stamp))
            {
                rep.Warnings.Add(L.T("Ziel passt nicht zum lokalen Stand – Abgleichlauf"));
                rep.Full = true;
            }
            if (rep.Full) RunFull(job, d, state, last, o, p, rep);
            else RunRegular(job, d, state, last, o, p, rep);
        }

        // Lauf endet, bevor er etwas anfasst. Ohne Stempel schreibt auch das Protokoll nichts ins Ziel.
        static RunReport Stop(RunReport rep, BackupResult result, string message)
        {
            rep.Stamp = null;
            rep.Errors.Add(message);
            rep.End = DateTime.Now;
            rep.Result = result;
            return rep;
        }

        // Ergebnis eines schweren Fehlers nach der erkannten Fehlerart
        static BackupResult ResultOf(RcloneProblem p)
        {
            switch (p)
            {
                case RcloneProblem.AuthExpired: return BackupResult.AuthExpired;
                case RcloneProblem.QuotaFull: return BackupResult.QuotaFull;
                case RcloneProblem.Blocked: return BackupResult.Blocked;
                case RcloneProblem.Unreachable: return BackupResult.TargetUnreachable;
                default: return BackupResult.Failed;
            }
        }

        // Regulärer Lauf. Fehler werfen eine Ausnahme; dann bleiben Ziel-Metadaten, letzter.tsv.gz
        // und offen.tsv unberührt, so dass der nächste Lauf dort weitermacht.
        static void RunRegular(BackupJob job, Dest d, string state, StateIndex last, RunOptions o, Progress p, RunReport rep)
        {
            string openPath = Path.Combine(state, OpenFile);
            const string akt = TargetLayout.Current;

            // 2. letzter Stand (fehlt er, ist Run schon auf den Abgleichlauf ausgewichen)
            var lastFiles = last != null ? last.Files : new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);

            // 3. abgebrochener Lauf? Dessen Stempel und Verschiebeliste übernehmen.
            List<MoveRecord> open = ReadOpen(openPath, last);
            rep.Stamp = open != null ? open[0].Stamp : NextStamp(o.Now, last, d);
            var openRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (open != null) foreach (var m in open) openRels.Add(m.Rel);
            string ver = TargetLayout.Versions + "/" + rep.Stamp;

            // 4. Quellen einlesen und mit dem letzten Stand vergleichen
            var sc = ScanSources(job, lastFiles, p, rep);
            var sources = sc.Sources;
            var carried = sc.Carried;
            var cs = ChangeSet.Diff(sc.LastForDiff, sc.Now);

            // Geänderte Datei, die in der Quelle gesperrt ist: Würde die alte Fassung verschoben und das
            // Kopieren scheiterte, fehlte die Datei in aktuell, solange die Sperre dauert. Deshalb weder
            // verschieben noch kopieren; der alte Eintrag bleibt gültig, der nächste Lauf holt es nach.
            var locked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in cs.Changed)
            {
                var src = sources.Find(x => x.Name == Prefix(n.Rel));
                if (CanOpen(Full(src.Root, Strip(n.Rel)))) continue;
                locked.Add(n.Rel);
                rep.Warnings.Add(L.F("Datei gesperrt, die bisherige Fassung bleibt gesichert: {0}", n.Rel));
            }

            // Nach einem Abbruch: unveränderte Dateien (z. B. Quelle zurückgesetzt), deren Fassung schon
            // verschoben wurde, fehlen in aktuell oder dort liegt die neuere Fassung des abgebrochenen
            // Laufs. Sie müssen neu kopiert werden. (Größe und Zeit in aktuell: eine Abfrage für alle)
            var redo = new List<IndexEntry>();
            if (open != null)
            {
                var moved = new List<IndexEntry>();
                foreach (var n in cs.Unchanged) if (openRels.Contains(n.Rel)) moved.Add(n);
                if (moved.Count > 0)
                {
                    var at = d.Stat(akt, moved.ConvertAll(n => n.Rel));
                    foreach (var n in moved) if (!Matches(at, n.Rel, n.Size, n.WriteTime)) redo.Add(n);
                }
            }

            // Verschiebeliste: Changed + Deleted in der alten Schreibweise, dazu die des abgebrochenen Laufs
            var planned = new List<MoveRecord>();
            var plannedRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string, long, long> plan = (rel, size, wt) =>
            {
                if (plannedRels.Add(rel)) planned.Add(new MoveRecord { Stamp = rep.Stamp, Rel = rel, Size = size, WriteTime = wt });
            };
            if (open != null) foreach (var m in open) plan(m.Rel, m.Size, m.WriteTime);
            foreach (var n in cs.Changed)
            {
                if (locked.Contains(n.Rel)) continue;
                var old = cs.LastOf(n.Rel);
                plan(old.Rel, old.Size, old.WriteTime);
            }
            foreach (var del in cs.Deleted)
                if (!del.Online) plan(del.Rel, del.Size, del.WriteTime);   // Platzhalter lag nie in aktuell

            // Neue Datei, deren Pfad in aktuell schon belegt ist (Löschung eines Abgleichs ausstehend,
            // Datei von Hand abgelegt …): die vorhandene Datei erst versionieren, nie überschreiben –
            // sonst zeigte ein älterer Stand auf einmal auf den neuen Inhalt. (Je eine Abfrage in aktuell
            // und in versionen/<Stempel> für alle neuen Dateien; ein Ordner unter dem Namen belegt nichts.)
            var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fresh = new List<IndexEntry>();
            foreach (var n in cs.New) if (!plannedRels.Contains(n.Rel)) fresh.Add(n);
            if (fresh.Count > 0)
            {
                var inAkt = d.Stat(akt, fresh.ConvertAll(n => n.Rel));
                var occupied = new List<KeyValuePair<IndexEntry, TargetEntry>>();
                foreach (var n in fresh)
                {
                    TargetEntry e;
                    if (!inAkt.TryGetValue(n.Rel, out e)) continue;
                    if (SameVersion(e.Size, e.WriteTime, n.Size, n.WriteTime)) continue;   // genau diese Fassung liegt schon dort
                    occupied.Add(new KeyValuePair<IndexEntry, TargetEntry>(n, e));
                }
                if (occupied.Count > 0)
                {
                    var inVer = d.Stat(ver, occupied.ConvertAll(kv => kv.Key.Rel));
                    foreach (var kv in occupied)
                    {
                        // Platz in versionen/<Stempel> schon belegt (fortgesetzter Lauf): diesmal nicht kopieren
                        if (inVer.ContainsKey(kv.Key.Rel)) { blocked.Add(kv.Key.Rel); continue; }
                        plan(kv.Key.Rel, kv.Value.Size, kv.Value.WriteTime);
                    }
                }
            }

            Count(cs, sc, rep);

            // 9. Probelauf: nur berichten
            if (o.DryRun)
            {
                rep.Versioned = planned.Count;
                Plan(cs, rep);
                return;
            }

            string listPath = Path.Combine(state, ListFile);

            // U17: reicht der Platz am lokalen oder Netz-Ziel für die neuen und geänderten Dateien? Sonst „Ziel voll“, bevor etwas verschoben
            // wird (Verschieben nach versionen braucht auf demselben Datenträger keinen Platz)
            long need = 0;
            foreach (var n in cs.New) if (!blocked.Contains(n.Rel)) need += n.Size;
            foreach (var n in cs.Changed) if (!locked.Contains(n.Rel)) need += n.Size;
            need += SizeOf(redo);
            CheckFreeSpace(d, need);

            // 5. Verschiebeliste sichern, dann versionieren
            if (o.FailAfter == @"localfull") throw DiskFullForTest();   // Testhaken: eigenes Laufwerk voll (Datenordner)
            if (planned.Count > 0) WriteLocalAtomic(openPath, s => MoveJournal.Write(s, planned));
            var moveFailed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            p.Text = L.T("Versioniere geänderte und gelöschte Dateien …");
            var journal = MoveToVersions(d, p, listPath, ver, planned, moveFailed, rep);
            rep.Versioned = journal.Count;
            if (o.FailAfter == "move") throw new RunFailed("FailAfter=move");

            // 6. Neue und geänderte Dateien kopieren
            var newIdx = new StateIndex { Stamp = rep.Stamp };
            var toCopy = new List<IndexEntry>();
            foreach (var n in cs.New)
            {
                // Pfad noch von einer nicht versionierten Datei belegt: nicht überschreiben, nächster Lauf
                if (blocked.Contains(n.Rel)) rep.Warnings.Add(L.F("Datei nicht übertragen: {0}", n.Rel));
                else if (!moveFailed.Contains(n.Rel)) toCopy.Add(n);
            }
            foreach (var n in cs.Changed)
            {
                var old = cs.LastOf(n.Rel);
                if (locked.Contains(n.Rel))
                {
                    // Gesperrt: nicht kopiert. Alter Eintrag bleibt, solange die alte Fassung noch in
                    // aktuell liegt – hat ein abgebrochener Lauf sie schon verschoben, fehlt die Datei
                    // im neuen Stand und der nächste Lauf sieht sie als neu.
                    if (!plannedRels.Contains(old.Rel) || moveFailed.Contains(old.Rel)) newIdx.Files[old.Rel] = old;
                    else rep.Warnings.Add(L.F("Datei nicht übertragen: {0}", n.Rel));
                }
                // Alte Fassung liegt noch in aktuell: nicht überschreiben, alter Eintrag bleibt gültig.
                else if (moveFailed.Contains(old.Rel)) newIdx.Files[old.Rel] = old;
                else toCopy.Add(n);
            }
            toCopy.AddRange(redo);
            var copied = new HashSet<IndexEntry>();
            p.Text = L.T("Übertrage Dateien …");
            // Gesamtmenge vor der ersten Übertragung: genau die Dateien, die als Listen an rclone gehen (je Quelle ein Aufruf)
            p.BeginAmounts(SizeOf(toCopy));
            foreach (var grp in ByPrefix(toCopy, n => n.Rel))
            {
                var src = sources.Find(x => x.Name == grp.Key);
                var lines = new List<string>();
                foreach (var n in grp.Value) lines.Add(Strip(n.Rel));
                string dest = akt + "/" + grp.Key;
                var args = new List<string> { "copy", src.Root, d.Fs.Address(dest) };
                args.AddRange(PartialArgs(d));
                var r = Transfer(d, state, PartialRules(dest, lines), () =>
                {
                    if (o.FailAfter == @"diskfull") throw TargetDiskFull();
                    return Counted(p, SizeOf(grp.Value), false, () => RunWithList(d, p, listPath, lines, args, rep));
                });
                var failed = new HashSet<string>(r.FailedRel, StringComparer.OrdinalIgnoreCase);
                // Erfolg nur, wenn in aktuell genau die erwartete Fassung liegt (Größe und Zeit; eine Abfrage je Quelle)
                var sent = new List<string>();
                foreach (var n in grp.Value) if (!failed.Contains(Strip(n.Rel))) sent.Add(n.Rel);
                var at = d.Stat(akt, sent);
                foreach (var n in grp.Value)
                {
                    if (!failed.Contains(Strip(n.Rel)) && Matches(at, n.Rel, n.Size, n.WriteTime)) copied.Add(n);
                    // Nicht übertragen: Eine neue Datei hatte nie einen Eintrag; bei einer geänderten
                    // wurde die alte Fassung schon nach versionen verschoben und liegt nicht mehr in
                    // aktuell. In beiden Fällen fehlt die Datei im neuen Stand; der nächste Lauf sieht
                    // sie als neu und versucht es erneut.
                    else rep.Warnings.Add(L.F("Datei nicht übertragen: {0}", n.Rel));
                }
                if (job.Hash)
                {
                    p.Text = L.T("Berechne Prüfsummen …");
                    foreach (var n in grp.Value)
                    {
                        if (!copied.Contains(n)) continue;
                        if (p.Cancel) throw new OperationCanceledException();
                        try { n.Hash = "sha256:" + Engine.Sha256Hex(Full(src.Root, Strip(n.Rel))); }
                        catch (Exception ex)
                        {
                            n.Hash = "";
                            rep.Warnings.Add(L.F("Prüfsumme nicht berechnet: {0} ({1})", n.Rel, ex.Message));
                        }
                    }
                }
            }
            p.EndAmounts(L.T("Schreibe Stand …"));
            if (o.FailAfter == "copy") throw new RunFailed("FailAfter=copy");

            // 7. Neuer Stand
            var redoSet = new HashSet<IndexEntry>(redo);
            foreach (var n in cs.Unchanged)
                if (!redoSet.Contains(n)) newIdx.Files[n.Rel] = cs.LastOf(n.Rel) ?? n;   // alter Eintrag mit Prüfsumme
            var journalRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in journal) journalRels.Add(m.Rel);
            foreach (var n in cs.Online)
            {
                // Nur aufnehmen, wenn die Sicherung eine echte Fassung in aktuell hat; ein Platzhalter
                // ohne solche wird nur gezählt (sonst gälte er nach dem Herunterladen als unverändert).
                // Hat dieser Lauf (bzw. der fortgesetzte) die Fassung schon verschoben, liegt sie
                // nicht mehr in aktuell.
                var lo = cs.LastOf(n.Rel);
                if (lo != null && !lo.Online && !journalRels.Contains(lo.Rel)) newIdx.Files[lo.Rel] = lo;
            }
            foreach (var c in carried)
                if (!journalRels.Contains(c.Rel)) newIdx.Files[c.Rel] = c;   // schon verschoben: nicht mehr in aktuell
            foreach (var del in cs.Deleted)
                if (moveFailed.Contains(del.Rel)) newIdx.Files[del.Rel] = del;    // liegt noch in aktuell
            foreach (var n in copied) newIdx.Files[n.Rel] = n;

            // 8. Erst das Ziel, dann lokal abschließen
            Finish(d, state, newIdx, journal, p, rep);
        }

        // Abgleichlauf: je Quelle „rclone sync“ nach aktuell/<Q>, verdrängte Fassungen nach
        // versionen/<Stempel>/<Q>. Findet auch Abweichungen im Ziel (von Hand gelöscht oder
        // geändert), die der reguläre Lauf nicht sieht. Fehler werfen eine Ausnahme; dann bleiben
        // Ziel-Metadaten und letzter.tsv.gz unberührt, abgleich.txt bleibt liegen und der nächste
        // Lauf setzt den Abgleich mit demselben Stempel fort.
        static void RunFull(BackupJob job, Dest d, string state, StateIndex last, RunOptions o, Progress p, RunReport rep)
        {
            string openPath = Path.Combine(state, OpenFile);
            string markPath = Path.Combine(state, FullMark);
            const string akt = TargetLayout.Current;

            // letzter Stand: der neuere aus lokalem Stand und neuestem Stand im Ziel – für die Untergrenze
            // des Stempels, Prüfsummen, Journalzeiten und Zählung. Fehlt er lokal (Datenordner geleert)
            // oder ist er älter (lokaler Datenordner aus einer alten Sicherung), gilt der im Ziel.
            // Fehlen beide: erster Lauf.
            StateIndex inTarget = ReadNewestTargetStand(d, rep);
            if (inTarget != null && (last == null || string.CompareOrdinal(inTarget.Stamp, last.Stamp) > 0)) last = inTarget;
            var lastFiles = last != null ? last.Files : new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);

            // Stempel: abgebrochener Abgleichlauf, sonst abgebrochener regulärer Lauf (dessen schon
            // verschobene Dateien liegen dann in versionen/<Stempel> und kommen so ins Journal), sonst neu.
            rep.Stamp = null;
            if (File.Exists(markPath))
            {
                string s = File.ReadAllText(markPath).Trim();
                DateTime dt;
                // veraltet, wenn der Lauf schon abgeschlossen wurde (nur die Marke blieb liegen)
                if (DateTime.TryParseExact(s, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)
                    && (last == null || string.CompareOrdinal(s, last.Stamp) > 0)) rep.Stamp = s;
            }
            if (rep.Stamp == null)
            {
                var open = ReadOpen(openPath, last);
                rep.Stamp = open != null ? open[0].Stamp : NextStamp(o.Now, last, d);
            }
            string ver = TargetLayout.Versions + "/" + rep.Stamp;

            var sc = ScanSources(job, lastFiles, p, rep);
            var cs = ChangeSet.Diff(sc.LastForDiff, sc.Now);
            Count(cs, sc, rep);

            // Probelauf: nur berichten
            if (o.DryRun)
            {
                rep.Versioned = cs.Changed.Count;
                foreach (var del in cs.Deleted) if (!del.Online) rep.Versioned++;
                Plan(cs, rep);
                return;
            }

            // U17: reicht der Platz am lokalen oder Netz-Ziel für den Abgleich (neue und geänderte Dateien laut letztem Stand)? Sonst
            // „Ziel voll“ vor der ersten Änderung
            var estimate = SyncEstimate(sc, cs);
            long planned = 0;
            foreach (var kv in estimate) planned += kv.Value;
            CheckFreeSpace(d, planned);

            // Vor der ersten Änderung im Ziel: Stempel sichern, damit ein Abbruch fortgesetzt wird
            WriteLocalAtomic(markPath, s => { var b = Encoding.UTF8.GetBytes(rep.Stamp); s.Write(b, 0, b.Length); });

            var nowFiles = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
            var nowAll = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in sc.Now)
            {
                nowAll.Add(n.Rel);
                if (!n.Online) nowFiles[n.Rel] = n;
            }

            // Fasst der Abgleich diesen Pfad in aktuell an?
            Func<string, bool> touchedBySync = SyncScope(job, sc);

            // Fortsetzung: Was schon in versionen/<Stempel> liegt, ist die gesicherte Fassung des
            // letzten Stands. Liegt unter demselben Pfad in aktuell eine andere Datei (Fassung des
            // abgebrochenen Laufs, nie in einem Stand) und fasst der Abgleich sie an, würde rclone sie auf
            // die gesicherte Fassung verschieben und diese überschreiben. Nur solche Dateien vorher
            // entfernen; was genau der jetzigen Quelle entspricht oder vom Abgleich ausgenommen ist
            // (Platzhalter, nicht lesbarer Ordner …), bleibt – es kann die einzige lesbare Kopie sein.
            // (Eine Auflistung von versionen/<Stempel>, eine Abfrage in aktuell, ein gebündelter
            // Inhaltsvergleich, ein Löschaufruf.)
            var saved = new List<string>();
            foreach (var kv in d.List(ver, true)) if (!kv.Value.IsDir) saved.Add(kv.Key);
            if (saved.Count > 0)
            {
                var inAktuell = d.Stat(akt, saved);
                // Gleiche Fassung wie die Quelle: Zeit genau gleich, oder nur bis auf TimeTolerance (Ziel mit
                // grober Zeitauflösung) – dann aber nur bei gleichem Inhalt. Eine andere Datei gleicher
                // Größe und fast gleicher Zeit ersetzte rclone sonst und schöbe sie dabei über die
                // gesicherte Fassung.
                var compare = new List<KeyValuePair<string, string>>();
                foreach (var rel in saved)
                {
                    TargetEntry a;
                    IndexEntry n;
                    if (inAktuell.TryGetValue(rel, out a) && nowFiles.TryGetValue(rel, out n)
                        && !(n.Size == a.Size && n.WriteTime == a.WriteTime) && SameVersion(n.Size, n.WriteTime, a.Size, a.WriteTime))
                        compare.Add(new KeyValuePair<string, string>(akt + "/" + rel, Full(sc.Sources.Find(x => x.Name == Prefix(n.Rel)).Root, Strip(n.Rel))));
                }
                var same = compare.Count > 0 ? d.Fs.SameContent(compare) : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                var remove = new List<string>();
                foreach (var rel in saved)
                {
                    TargetEntry a;
                    if (!inAktuell.TryGetValue(rel, out a)) continue;
                    IndexEntry n;
                    bool eq;
                    if (nowFiles.TryGetValue(rel, out n) && (n.Size == a.Size && n.WriteTime == a.WriteTime
                        || SameVersion(n.Size, n.WriteTime, a.Size, a.WriteTime) && same.TryGetValue(akt + "/" + rel, out eq) && eq))
                        continue;
                    if (!touchedBySync(rel)) continue;
                    remove.Add(rel);
                }
                RemoveFromCurrent(d, remove);
            }

            // Quellen, die nicht mehr zum Auftrag gehören: ihre Fassungen wie gelöschte Dateien versionieren
            // (der Abgleich fasst aktuell/<Q> solcher Quellen nicht an)
            var removed = new List<MoveRecord>();
            foreach (var lo in lastFiles.Values)
            {
                bool known = false;
                foreach (var src in sc.Sources) if (string.Equals(src.Name, Prefix(lo.Rel), StringComparison.OrdinalIgnoreCase)) { known = true; break; }
                if (!known && !lo.Online) removed.Add(new MoveRecord { Stamp = rep.Stamp, Rel = lo.Rel, Size = lo.Size, WriteTime = lo.WriteTime });
            }
            if (removed.Count > 0)
            {
                p.Text = L.T("Versioniere geänderte und gelöschte Dateien …");
                // Ergebnis zählt über das Auflisten von versionen/<Stempel> unten; Fehlschläge bleiben in aktuell
                MoveToVersions(d, p, Path.Combine(state, ListFile), ver, removed, new HashSet<string>(StringComparer.OrdinalIgnoreCase), rep);
            }

            // Abgleich je Quelle
            string filterPath = Path.Combine(state, FilterFile);
            var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            p.Text = L.T("Gleiche Ziel mit der Quelle ab …");
            // Gesamtmenge vor dem ersten Abgleich, je Quelle geschätzt (SyncEstimate); rclone prüft mit --check-first erst
            // alles und überträgt dann – ab da gilt je Quelle seine feste Summe
            p.BeginAmounts(planned);
            foreach (var src in sc.Sources)
            {
                // Nicht lesbare Quelle: kein Abgleich, sonst gälte ihr ganzer Inhalt als gelöscht
                if (!src.Readable || src.Unreadable.Contains("")) continue;
                File.WriteAllText(filterPath, SyncFilter(sc, src, d.Fs.IsLocal), new UTF8Encoding(false));
                RcloneResult r;
                try
                {
                    // --retries 1: ein Dateifehler wiederholte sonst den ganzen Abgleich dreimal; der
                    // nächste Lauf versucht es ohnehin erneut. --check-first: erst alle Prüfungen, dann die Übertragung –
                    // sonst wüchse rclones Gesamtmenge während der Übertragung (Fortschrittsanzeige)
                    string dest = akt + "/" + src.Name;
                    var args = new List<string> { "sync", src.Root, d.Fs.Address(dest),
                        "--backup-dir", d.Fs.Address(ver + "/" + src.Name), "--filter-from", filterPath,
                        "--ignore-case", "--fix-case", "--retries", "1", "--check-first" };
                    args.AddRange(PartialArgs(d));
                    r = Transfer(d, state, PartialRules(dest, null), () =>
                    {
                        if (o.FailAfter == @"diskfull") throw TargetDiskFull();
                        return Counted(p, estimate[src.Name], true, () => Call(d, p, args, rep));
                    });
                }
                finally { try { File.Delete(filterPath); } catch (Exception) { } }
                foreach (var f in r.FailedRel) failed.Add(src.Name + "/" + f);
                // z. B. „not deleting files as there were IO errors“: Löschungen holt der nächste Abgleich nach
                if (r.ExitCode != 0)
                    rep.Warnings.Add(L.F("rclone meldet Fehler beim Abgleich von „{0}“: {1}", src.Name, RcloneErrors.Detail(r)));
            }
            p.EndAmounts(L.T("Lese den Stand am Ziel …"));
            if (o.FailAfter == "sync") throw new RunFailed("FailAfter=sync");

            // Journal: alles, was jetzt in versionen/<Stempel> liegt (eine Auflistung; Namen und Änderungszeiten
            // wie am Ziel – bei lokalen Zielen genau die Namen auf dem Datenträger und die Zeit auf 100 ns)
            var journal = new List<MoveRecord>();
            foreach (var kv in d.List(ver, true))
            {
                if (kv.Value.IsDir) continue;
                var m = new MoveRecord { Stamp = rep.Stamp, Rel = kv.Key, Size = kv.Value.Size, WriteTime = kv.Value.WriteTime };
                // Ziel mit gröberer Zeitauflösung: Zeit wie im letzten Stand, damit die Zeitreise sie findet
                IndexEntry lo;
                if (lastFiles.TryGetValue(m.Rel, out lo) && SameVersion(m.Size, m.WriteTime, lo.Size, lo.WriteTime)) m.WriteTime = lo.WriteTime;
                journal.Add(m);
            }
            rep.Versioned = journal.Count;
            var journalRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in journal) journalRels.Add(m.Rel);

            // Neuer Stand: Einlesen der Quelle; Platzhalter und nicht lesbare Ordner wie im regulären Lauf
            var cand = new List<IndexEntry>();
            foreach (var n in sc.Now)
            {
                if (n.Online)
                {
                    // nur mit echter Fassung in aktuell, die dieser Lauf nicht verschoben hat
                    IndexEntry lo;
                    if (lastFiles.TryGetValue(n.Rel, out lo) && !lo.Online && !journalRels.Contains(lo.Rel)) cand.Add(lo);
                    continue;
                }
                // Nicht übertragen: fehlt im neuen Stand, der nächste Lauf versucht es erneut
                if (failed.Contains(n.Rel)) { rep.Warnings.Add(L.F("Datei nicht übertragen: {0}", n.Rel)); continue; }
                cand.Add(n);
            }
            foreach (var c in sc.Carried)
                if (!journalRels.Contains(c.Rel)) cand.Add(c);

            // Erfolg am Ziel prüfen: Im Stand steht nur, was genau so in aktuell liegt
            // (beim ersten Bedarf eine Auflistung von aktuell – der Abgleich hat es ohnehin ganz gelesen)
            Dictionary<string, TargetEntry> current = null;
            Func<IndexEntry, bool> inAkt = c =>
            {
                if (current == null) current = d.List(akt, true);
                return Matches(current, c.Rel, c.Size, c.WriteTime);
            };
            var newIdx = new StateIndex { Stamp = rep.Stamp };
            foreach (var c in cand)
            {
                if (p.Cancel) throw new OperationCanceledException();
                if (inAkt(c)) newIdx.Files[c.Rel] = c;
                else if (!failed.Contains(c.Rel))
                    rep.Warnings.Add(L.F("In „aktuell“ fehlt die erwartete Fassung, sie steht nicht im Stand: {0}", c.Rel));
            }

            // Fassungen des letzten Stands, die dieser Lauf weder ersetzt noch versioniert hat, die aber
            // noch genau so in aktuell liegen (rclone löscht nach einem Dateifehler gar nichts; nicht
            // verschiebbare Dateien entfernter Quellen; geänderte Datei, deren Übertragung scheiterte):
            // bleiben im Stand, wie die nicht verschobenen im regulären Lauf. Sonst zeigte kein Stand mehr
            // auf sie, und eine spätere neue Datei unter demselben Pfad überschriebe sie unversioniert.
            // Der nächste Lauf versioniert sie.
            foreach (var lo in lastFiles.Values)
            {
                if (lo.Online || newIdx.Files.ContainsKey(lo.Rel) || journalRels.Contains(lo.Rel) || !inAkt(lo)) continue;
                newIdx.Files[lo.Rel] = lo;
                if (!nowAll.Contains(lo.Rel))
                    rep.Warnings.Add(L.F("Löschung steht aus, die Datei bleibt bis zum nächsten Lauf in „aktuell“: {0}", lo.Rel));
            }

            // Prüfsummen: aus dem letzten Stand, wenn Größe und Zeit gleich sind, sonst aus der Quelle
            p.Text = L.T("Berechne Prüfsummen …");
            foreach (var n in sc.Now)
            {
                IndexEntry e;
                if (n.Online || !newIdx.Files.TryGetValue(n.Rel, out e) || !ReferenceEquals(e, n)) continue;
                IndexEntry lo;
                if (lastFiles.TryGetValue(n.Rel, out lo) && !string.IsNullOrEmpty(lo.Hash) && lo.Size == n.Size && lo.WriteTime == n.WriteTime)
                {
                    n.Hash = lo.Hash;
                    continue;
                }
                if (!job.Hash) continue;
                if (p.Cancel) throw new OperationCanceledException();
                var src = sc.Sources.Find(x => x.Name == Prefix(n.Rel));
                try { n.Hash = "sha256:" + Engine.Sha256Hex(Full(src.Root, Strip(n.Rel))); }
                catch (Exception ex)
                {
                    n.Hash = "";
                    rep.Warnings.Add(L.F("Prüfsumme nicht berechnet: {0} ({1})", n.Rel, ex.Message));
                }
            }

            Finish(d, state, newIdx, journal, p, rep);
            if (File.Exists(markPath)) File.Delete(markPath);
        }

        // Entfernt Dateien aus aktuell (ein rclone-Aufruf) und prüft das Ergebnis am Ziel. Meldet rclone einen Fehler
        // oder liegt danach noch eine dort, bricht der Abgleich ab – sonst schöbe rclone sie über die gesicherte Fassung.
        static void RemoveFromCurrent(Dest d, List<string> rels)
        {
            if (rels.Count == 0) return;
            const string akt = TargetLayout.Current;
            string detail = null;
            try { d.Fs.Delete(rels.ConvertAll(rel => akt + "/" + rel)); }
            catch (TargetException ex) when (ex.Problem == RcloneProblem.None) { detail = ex.Message; }
            var left = d.Stat(akt, rels);
            foreach (var rel in rels)
                if (left.ContainsKey(rel))
                    throw new RunFailed(L.F("Datei in „aktuell“ nicht entfernbar, Abgleich abgebrochen: {0} ({1})", rel, detail ?? L.T("ohne Meldung")));
            if (detail != null) throw new RunFailed(detail);
        }

        internal static StateIndex ReadLast(string lastPath)
        {
            if (!File.Exists(lastPath)) return null;
            using (var f = File.OpenRead(lastPath)) return StateIndex.Read(f);
        }

        // Verschiebeliste eines abgebrochenen regulären Laufs; null = keine oder veraltet
        // (leer, oder der Lauf wurde schon abgeschlossen und nur offen.tsv blieb liegen).
        static List<MoveRecord> ReadOpen(string openPath, StateIndex last)
        {
            if (!File.Exists(openPath)) return null;
            List<MoveRecord> open;
            using (var f = File.OpenRead(openPath)) open = MoveJournal.Read(f);
            if (open.Count == 0 || (last != null && string.CompareOrdinal(open[0].Stamp, last.Stamp) <= 0)) return null;
            return open;
        }

        // Quellen einlesen. Einträge nicht lesbarer Quellen und Ordner bleiben wie sie sind – sie
        // dürfen nicht als „gelöscht“ gelten und aus aktuell verschoben werden.
        internal static Scanned ScanSources(BackupJob job, Dictionary<string, IndexEntry> lastFiles, Progress p, RunReport rep)
        {
            return ScanSources(job, lastFiles, p, rep.Warnings, true);
        }

        // Wie oben, für Lauf und Vergleichsansicht gemeinsam (gleiche Regeln, gleicher Testhaken). warnings: Ziel der
        // Meldungen; keepsState: Die Meldung zu einer nicht lesbaren Quelle nennt, dass ihr Stand erhalten bleibt (Lauf).
        internal static Scanned ScanSources(BackupJob job, Dictionary<string, IndexEntry> lastFiles, Progress p, List<string> warnings, bool keepsState)
        {
            p.Text = L.T("Lese Quelle …");
            var sc = new Scanned
            {
                Rules = new ExcludeRules(job.Excludes, job.ExcludeJunk, null),
                LastForDiff = new Dictionary<string, IndexEntry>(lastFiles, StringComparer.OrdinalIgnoreCase),
            };
            foreach (var s in job.Sources)
                sc.Sources.Add(new Source { Root = Path.GetFullPath(s.Path), Name = s.Name });
            Action<string> carry = pre =>
            {
                foreach (var kv in lastFiles)
                    if (kv.Key.StartsWith(pre, StringComparison.OrdinalIgnoreCase) && sc.LastForDiff.Remove(kv.Key)) sc.Carried.Add(kv.Value);
            };
            foreach (var src in sc.Sources)
            {
                int e;
                if (!Native.CanList(src.Root, out e))
                {
                    warnings.Add(keepsState
                        ? L.F("Quelle nicht lesbar, ihr bisheriger Stand bleibt erhalten: {0} ({1})", src.Root, Native.ErrText(e))
                        : L.F("Quelle nicht lesbar: {0} ({1})", src.Root, Native.ErrText(e)));
                    carry(src.Name + "/");
                    continue;
                }
                src.Readable = true;
                sc.Now.AddRange(SourceScan.Scan(src.Root, src.Name, sc.Rules, job.DownloadOnline, p, warnings, src.Skipped, TestLister, src.Unreadable));
                foreach (var u in src.Unreadable) carry(src.Name + "/" + u);
                sc.Skipped += src.Skipped.Count;
            }
            return sc;
        }

        internal static void Count(ChangeSet cs, Scanned sc, RunReport rep)
        {
            rep.New = cs.New.Count;
            rep.Changed = cs.Changed.Count;
            rep.Deleted = cs.Deleted.Count;
            rep.Online = cs.Online.Count;
            rep.Skipped = sc.Skipped;
        }

        // Probelauf: geplante Änderungen
        internal static void Plan(ChangeSet cs, RunReport rep)
        {
            foreach (var n in cs.New) rep.Planned.Add("+ " + n.Rel);
            foreach (var n in cs.Changed) rep.Planned.Add("* " + n.Rel);
            foreach (var del in cs.Deleted) rep.Planned.Add("- " + del.Rel);
        }

        // Fasst der Abgleich (rclone sync je Quelle mit SyncFilter) diesen Pfad am Ziel an? Nein bei Quellen ohne Abgleich
        // (nicht lesbar, nicht mehr im Auftrag) und bei allem, was die Filterdatei ausschließt: Muster (Datenmüll steht dort
        // nicht als Muster), Platzhalter, übersprungene Dateien/Ordner und nicht lesbare Ordner.
        internal static Func<string, bool> SyncScope(BackupJob job, Scanned sc)
        {
            var nowFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nowAll = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in sc.Now)
            {
                nowAll.Add(n.Rel);
                if (!n.Online) nowFiles.Add(n.Rel);
            }
            var synced = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
            foreach (var src in sc.Sources) if (src.Readable && !src.Unreadable.Contains("")) synced[src.Name] = src;
            var patterns = new ExcludeRules(job.Excludes, false, null);
            return rel =>
            {
                Source src;
                if (!synced.TryGetValue(Prefix(rel), out src)) return false;
                if (nowAll.Contains(rel) && !nowFiles.Contains(rel)) return false;    // Platzhalter
                string r = Strip(rel);
                if (patterns.Matches(r, false, null)) return false;
                foreach (var x in src.Skipped)
                    if (x.EndsWith("/") ? r.StartsWith(x, StringComparison.OrdinalIgnoreCase) : string.Equals(r, x, StringComparison.OrdinalIgnoreCase)) return false;
                foreach (var x in src.Unreadable)
                    if (r.StartsWith(x, StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            };
        }

        // Filterdatei für den Abgleich einer Quelle: die Muster, dazu genau ausgeschlossen (bleibt am Ziel unberührt, da
        // ohne --delete-excluded): Platzhalter, beim Einlesen übersprungene Dateien/Ordner und nicht lesbare Ordner. Bei
        // lokalen und Netz-Zielen (local) zuerst die halben Dateien abgebrochener Übertragungen (I5): Der Abgleich verschiebt
        // sie weder nach versionen noch löscht er sie – das Aufräumen (CleanPartial) entfernt sie.
        internal static string SyncFilter(Scanned sc, Source src, bool local)
        {
            var exact = new List<string>();
            foreach (var n in sc.Now)
                if (n.Online && Prefix(n.Rel) == src.Name) exact.Add(Strip(n.Rel));
            exact.AddRange(src.Skipped);
            exact.AddRange(src.Unreadable);
            var sb = new StringBuilder();
            if (local) sb.Append(@"- *").Append(PartialSuffix).Append('\n');
            foreach (var l in sc.Rules.ToRcloneFilter(exact)) sb.Append(l).Append('\n');
            return sb.ToString();
        }

        // Verschiebt die geplanten Fassungen aus aktuell nach versionen/<Stempel> (je Quelle ein
        // rclone move) und prüft das Ergebnis am Ziel. Rückgabe: tatsächlich verschoben
        // (auch schon von einem abgebrochenen Lauf); nicht verschobene stehen in moveFailed.
        static List<MoveRecord> MoveToVersions(Dest d, Progress p, string listPath, string ver,
            List<MoveRecord> planned, HashSet<string> moveFailed, RunReport rep)
        {
            const string akt = TargetLayout.Current;
            var journal = new List<MoveRecord>();
            // Ins Journal kommt die Fassung, die wirklich verschoben wurde. Lag in aktuell eine andere als
            // erwartet (Ziel von Hand geändert …), fände die Zeitreise sonst unter dem Eintrag des Stands, der
            // wirklich auf diese Datei zeigte, nichts – und unter dem erwarteten die falsche Fassung.
            Action<MoveRecord, MoveRecord> add = (m, rec) =>
            {
                journal.Add(rec);
                if (!ReferenceEquals(rec, m))
                    rep.Warnings.Add(L.F("In „aktuell“ lag eine andere Fassung als erwartet; versioniert wurde diese: {0}", m.Rel));
            };
            if (planned.Count == 0) return journal;
            // Größe und Zeit in aktuell und versionen/<Stempel>: eine Abfrage für alle geplanten Dateien
            var before = d.StatIn(new[] { akt, ver }, planned.ConvertAll(m => m.Rel));
            var inAktAll = before[0];
            var inVerAll = before[1];
            foreach (var grp in ByPrefix(planned, m => m.Rel))
            {
                // geplanter Eintrag → tatsächlich vorgefundene Fassung (Größe, Zeit)
                var toMove = new List<KeyValuePair<MoveRecord, MoveRecord>>();
                foreach (var m in grp.Value)
                {
                    TargetEntry a, v;
                    bool inAkt = inAktAll.TryGetValue(m.Rel, out a);
                    bool inVer = inVerAll.TryGetValue(m.Rel, out v);
                    if (inAkt && (!inVer || SameVersion(a.Size, a.WriteTime, m.Size, m.WriteTime)))
                        // liegt noch in aktuell (ggf. halb verschoben: rclone räumt auf)
                        toMove.Add(new KeyValuePair<MoveRecord, MoveRecord>(m, Actual(m, a.Size, a.WriteTime)));
                    else if (inVer)
                        // schon verschoben (abgebrochener Lauf); in aktuell liegt höchstens die neue Fassung
                        add(m, Actual(m, v.Size, v.WriteTime));
                    else
                        rep.Warnings.Add(L.F("Im Ziel fehlt die bisherige Fassung, sie kann nicht versioniert werden: {0}", m.Rel));
                }
                if (toMove.Count == 0) continue;
                var lines = new List<string>();
                foreach (var kv in toMove) lines.Add(Strip(kv.Key.Rel));
                RunRclone(d, p, listPath, lines, "move", d.Fs.Address(akt + "/" + grp.Key), d.Fs.Address(ver + "/" + grp.Key), rep);
                // Ergebnis am Ziel prüfen, nicht nur an der Meldung von rclone (eine Abfrage in aktuell und versionen)
                var after = d.StatIn(new[] { akt, ver }, toMove.ConvertAll(kv => kv.Key.Rel));
                var stillAkt = after[0];
                var nowVer = after[1];
                foreach (var kv in toMove)
                {
                    var m = kv.Key;
                    if (!stillAkt.ContainsKey(m.Rel) && nowVer.ContainsKey(m.Rel)) add(m, kv.Value);
                    else
                    {
                        moveFailed.Add(m.Rel);
                        rep.Warnings.Add(L.F("Bisherige Fassung nicht versioniert, sie bleibt in „aktuell“: {0}", m.Rel));
                    }
                }
            }
            return journal;
        }

        // Eintrag für die tatsächlich vorgefundene Fassung: m selbst, wenn sie die erwartete ist (Zeit bis auf
        // TimeTolerance – dann zählt die Zeit des Stands, damit die Zeitreise sie findet), sonst ein neuer.
        static MoveRecord Actual(MoveRecord m, long size, long writeTime)
        {
            if (SameVersion(size, writeTime, m.Size, m.WriteTime)) return m;
            return new MoveRecord { Stamp = m.Stamp, Rel = m.Rel, Size = size, WriteTime = writeTime };
        }

        // Passt das Ziel zum lokalen Stand? Ja, wenn es genau diesen Stand hat und keinen neueren.
        static bool TargetKnows(Dest d, string stamp)
        {
            var stamps = d.Stands();
            return stamps.Count > 0 && stamps[stamps.Count - 1] == stamp;
        }

        // Neuester Stand im Ziel (_archivemanager/staende); null = keiner lesbar.
        static StateIndex ReadNewestTargetStand(Dest d, RunReport rep)
        {
            string dir = TargetLayout.Meta + "/" + TargetLayout.States;
            var stamps = d.Stands();
            for (int i = stamps.Count - 1; i >= 0; i--)
            {
                string name = stamps[i] + ".tsv.gz";
                byte[] b;
                // Anmeldung abgelaufen u. ä. (erkannte Fehlerart) beendet den Lauf; sonst gilt der Stand als nicht lesbar
                try { b = d.Fs.Read(dir + "/" + name); }
                catch (TargetException ex) when (ex.Problem == RcloneProblem.None)
                {
                    rep.Warnings.Add(L.F("Stand im Ziel nicht lesbar: {0} ({1})", name, ex.Message));
                    continue;
                }
                if (b == null)
                {
                    rep.Warnings.Add(L.F("Stand im Ziel nicht lesbar: {0} ({1})", name, L.T("ohne Meldung")));
                    continue;
                }
                try
                {
                    using (var f = new MemoryStream(b)) return StateIndex.Read(f);
                }
                catch (Exception ex)
                {
                    rep.Warnings.Add(L.F("Stand im Ziel nicht lesbar: {0} ({1})", name, ex.Message));
                }
            }
            return null;
        }

        // Gehört der Zielordner diesem Job (_archivemanager/job.txt)? Sonst RunFailed, ohne etwas zu ändern.
        // Fehlt die Kennung, wird sie geschrieben (nicht im Probelauf; nur mit mayClaim, sonst NotClaimed): bei einem
        // neuen Ziel (noch kein Stand) und bei einem Ziel aus der Zeit vor der Kennung, wenn der lokale Stand dort liegt.
        // Ein Spiegel oder eine verschlüsselte Sicherung (restic) im Ordner: immer RunFailed.
        static void CheckOwner(BackupJob job, Dest d, string state, bool dryRun, bool mayClaim)
        {
            // Ein Spiegel (Verwaltungsdatei oder ihre .tmp, R13) im selben Ordner: nie mischen (R25)
            if (d.Fs.Exists(TargetLayout.MirrorMarker))
                throw new RunFailed(L.F("Der Zielordner ist ein Spiegel ({0}) – bitte einen eigenen Zielordner wählen.", d.Fs.Display(TargetLayout.MirrorMarker)));
            // Eine verschlüsselte Sicherung (restic-Repository: Datei „config“ und Ordner „keys“ in der Wurzel): nie mischen, auch nicht von Hand
            var top = d.List("", false);
            TargetEntry cfg, keys;
            if (top.TryGetValue(@"config", out cfg) && !cfg.IsDir && top.TryGetValue(@"keys", out keys) && keys.IsDir)
                throw new RunFailed(L.T("Im Zielordner liegt eine verschlüsselte Sicherung (restic) – bitte einen eigenen Zielordner wählen."));

            const string rel = TargetLayout.Meta + "/" + TargetLayout.JobMarker;
            string path = d.Fs.Display(rel);
            byte[] raw;
            // Anmeldung abgelaufen u. ä. (erkannte Fehlerart) beendet den Lauf mit diesem Ergebnis
            try { raw = d.Fs.Read(rel); }
            catch (TargetException ex) when (ex.Problem == RcloneProblem.None)
            {
                throw new RunFailed(L.F("Die Job-Kennung im Zielordner ist nicht lesbar: {0} ({1})", path, ex.Message));
            }
            if (raw != null)
            {
                string[] lines = Decode(raw).Replace("\r", "").Split('\n');
                // Nie überschreiben: eine kaputte Kennung muss der Benutzer ansehen
                if (lines.Length < 2 || lines[0].Trim() != JobMarkerHeader || lines[1].Trim().Length == 0)
                    throw new RunFailed(L.F("Die Job-Kennung im Zielordner ist nicht lesbar: {0} ({1})", path, L.T("unbekanntes Format")));
                string id = lines[1].Trim();
                if (id == job.Id) return;
                string name = lines.Length > 2 ? lines[2].Trim() : "";
                throw new RunFailed(L.F("Der Zielordner gehört zum Job „{0}“ ({1}) – bitte einen eigenen Zielordner wählen.", name, id));
            }

            // F1: ohne Kennung übernimmt nur ein Lauf von Hand den Ordner (auch einen aus der Zeit vor der Kennung) – ein Lauf ohne Fenster
            // schriebe sonst auf ein fremdes Laufwerk, das denselben Buchstaben bekommen hat. Der Probelauf schreibt nichts und darf.
            if (!mayClaim && !dryRun)
                throw new NotClaimed(L.T("Der Zielordner ist noch nicht für diesen Job eingerichtet – ein Lauf ohne Fenster übernimmt keinen Ordner."));

            var stands = d.Stands();
            if (stands.Count > 0)
            {
                // Ziel aus der Zeit vor der Kennung: Beweis, dass es diesem Job gehört, ist sein lokaler Stand im Ziel
                StateIndex last = ReadLast(Path.Combine(state, LastFile));
                if (last == null || !stands.Contains(last.Stamp))
                    throw new RunFailed(L.T("Im Zielordner liegt eine Sicherung ohne Job-Kennung – bitte einen eigenen Zielordner wählen."));
            }
            if (dryRun) return;
            // Name nur zur Information (eine Zeile)
            string text = JobMarkerHeader + "\r\n" + job.Id + "\r\n" + (job.Name ?? "").Replace('\r', ' ').Replace('\n', ' ') + "\r\n";
            d.Fs.WriteAtomic(rel, new UTF8Encoding(false).GetBytes(text));
        }

        // Text wie File.ReadAllText(…, Encoding.UTF8): ein BOM am Anfang wird erkannt und entfernt
        internal static string Decode(byte[] b)
        {
            using (var r = new StreamReader(new MemoryStream(b), Encoding.UTF8, true)) return r.ReadToEnd();
        }

        // Sperrt den Zustandsordner für die Dauer des Laufs; ein zweiter Lauf scheitert sofort.
        static FileStream LockRun(string state)
        {
            try
            {
                return new FileStream(Path.Combine(state, LockFile), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33)
            {
                // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION: ein anderer Lauf hält die Sperre
                throw new RunFailed(L.T("Lauf läuft bereits"));
            }
        }

        // Lässt sich die Quelldatei jetzt lesen (nicht von einem anderen Programm gesperrt)?
        static bool CanOpen(string path)
        {
            try
            {
                using (new FileStream(Native.Lp(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1)) return true;
            }
            catch (Exception) { return false; }
        }

        // Abschluss: erst das Ziel (Journal, Stand, LIESMICH), dann lokal (letzter.tsv.gz, offen.tsv).
        // Das Journal vor dem Stand: Gibt es im Ziel einen Stand, gibt es auch sein Journal – ein Abbruch
        // dazwischen ließe sonst verschobene Fassungen ohne Eintrag zurück (der nächste Lauf vergibt nach
        // einem schon geschriebenen Stand einen neuen Stempel und schriebe das Journal nicht nach).
        static void Finish(Dest d, string state, StateIndex newIdx, List<MoveRecord> journal, Progress p, RunReport rep)
        {
            p.Text = L.T("Schreibe Stand …");
            const string meta = TargetLayout.Meta;
            if (journal.Count > 0)
                d.Fs.WriteAtomic(meta + "/" + TargetLayout.Moved + "/" + rep.Stamp + ".tsv", Bytes(s => MoveJournal.Write(s, journal)));
            d.Fs.WriteAtomic(meta + "/" + TargetLayout.States + "/" + rep.Stamp + ".tsv.gz", Bytes(s => newIdx.Write(s)));
            // LIESMICH nur anlegen, nie ersetzen
            if (!d.Stat("", new[] { TargetLayout.Readme }).ContainsKey(TargetLayout.Readme))
                d.Fs.WriteAtomic(TargetLayout.Readme, Bytes(s => { var b = new UTF8Encoding(true).GetPreamble(); s.Write(b, 0, b.Length); var t = Encoding.UTF8.GetBytes(ReadmeText); s.Write(t, 0, t.Length); }));
            WriteLocalAtomic(Path.Combine(state, LastFile), s => newIdx.Write(s));
            string openPath = Path.Combine(state, OpenFile);
            if (File.Exists(openPath)) File.Delete(openPath);
        }

        // Startet rclone mit einer Dateiliste. Abbruch oder nicht zuzuordnende Fehler beenden den Lauf.
        static RcloneResult RunRclone(Dest d, Progress p, string listPath, List<string> lines,
            string verb, string from, string to, RunReport rep)
        {
            return RunWithList(d, p, listPath, lines, new List<string> { verb, from, to }, rep);
        }

        // Wie Call, mit "--files-from-raw <Liste> --no-traverse" hinter args (jede Datei einzeln angesprochen, keine
        // Auflistung); die Liste liegt nur für die Dauer des Aufrufs unter listPath.
        internal static RcloneResult RunWithList(Dest d, Progress p, string listPath, IEnumerable<string> lines,
            List<string> args, RunReport rep)
        {
            if (p.Cancel) throw new OperationCanceledException();
            var sb = new StringBuilder();
            foreach (var l in lines) sb.Append(l).Append('\n');
            File.WriteAllText(listPath, sb.ToString(), new UTF8Encoding(false));
            try
            {
                args.AddRange(new[] { "--files-from-raw", listPath, "--no-traverse" });
                return Call(d, p, args, rep);
            }
            finally { try { File.Delete(listPath); } catch (Exception) { } }
        }

        // ---------- Fortschritt: Mengen ----------

        // Übertragung mit Mengenangabe: meldet den rclone-Aufruf mit seinem Anteil an der Gesamtmenge an (planned; checkFirst:
        // Aufruf mit --check-first – sobald er überträgt, gilt rclones feste Summe) und zählt ihn danach ganz als erledigt.
        internal static RcloneResult Counted(Progress p, long planned, bool checkFirst, Func<RcloneResult> run)
        {
            p.BeginCall(planned, checkFirst);
            var r = run();
            p.EndCall();
            return r;
        }

        // Summe der Größen
        internal static long SizeOf(IEnumerable<IndexEntry> files)
        {
            long s = 0;
            foreach (var n in files) s += n.Size;
            return s;
        }

        // Geschätzte Menge des Abgleichs je Quelle (Name → Bytes), für jede Quelle, die abgeglichen wird (lesbar, nicht als
        // Ganzes unlesbar): neue und geänderte Dateien laut letztem Stand. Beim ersten Lauf in einen leeren Zielordner ist das
        // genau die Menge; weicht das Ziel ab (fortgesetzter Abgleich, Änderungen von Hand), ersetzt rclones Summe nach den
        // Prüfungen (--check-first) die Schätzung dieser Quelle.
        internal static Dictionary<string, long> SyncEstimate(Scanned sc, ChangeSet cs)
        {
            var est = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var src in sc.Sources)
                if (src.Readable && !src.Unreadable.Contains("")) est[src.Name] = 0;
            foreach (var list in new[] { cs.New, cs.Changed })
                foreach (var n in list)
                {
                    string q = Prefix(n.Rel);
                    if (!n.Online && est.ContainsKey(q)) est[q] += n.Size;
                }
            return est;
        }

        // Startet rclone. Abbruch oder nicht zuzuordnende Fehler beenden den Lauf; eine dabei erkannte Fehlerart
        // (Anmeldung abgelaufen, Speicher voll, gesperrt, nicht erreichbar) bestimmt das Ergebnis. actions: rclones
        // Aktionen je Datei sammeln (RcloneResult.Actions, nur auf Anforderung).
        internal static RcloneResult Call(Dest d, Progress p, List<string> args, RunReport rep, bool actions = false)
        {
            if (p.Cancel) throw new OperationCanceledException();
            var r = d.Rc.Run(args, p, actions);
            rep.Bytes += r.Bytes;
            if (r.ExitCode == -1) throw new OperationCanceledException();
            if (r.ExitCode != 0)
            {
                // Fehler einzelner Dateien (object gesetzt) sind Warnungen; alles andere ist ein schwerer Fehler.
                bool unexplained = r.FailedRel.Count == 0;
                foreach (var e in r.Errors)
                {
                    if (RcloneErrors.IsAttemptLine(e)) continue;
                    bool own = false;
                    foreach (var f in r.FailedRel) if (e.StartsWith(f + ": ", StringComparison.Ordinal)) { own = true; break; }
                    if (!own) { unexplained = true; break; }
                }
                // Anmeldung abgelaufen, Speicher voll, vom Unternehmen gesperrt: gilt für den ganzen Lauf, auch wenn rclone
                // den Fehler einer Datei zuordnet (geprüft werden nur die Meldungen, nicht die Dateinamen). Der Lauf endet
                // sofort, ohne abzuschließen; der nächste setzt fort.
                var problem = RcloneErrors.Classify(r);
                // F3: Ziel voll, auch wenn rclone den Fehler einer Datei zuordnet und der Text unbekannt ist (Sprache): am lokalen oder
                // Netz-Ziel ist (fast) kein Platz mehr frei. Nur, wenn der Lauf das Ziel schon ändert (Vorabprüfung bestanden; Dest.Changing)
                if (problem == RcloneProblem.None && d.Changing)
                {
                    long? free = FreeAt(d);
                    if (free != null && free.Value < FreeReserve) problem = RcloneProblem.QuotaFull;
                }
                bool account = problem == RcloneProblem.AuthExpired || problem == RcloneProblem.QuotaFull || problem == RcloneProblem.Blocked;
                if (unexplained || account)
                    throw new RunFailed(RcloneErrors.Describe(r, problem, d.Kind), problem, r);
            }
            return r;
        }

        // ---------- Halbe Dateien bei lokalen und Netz-Zielen (I5) ----------

        /// <summary>Suffix halber Dateien einer Übertragung an ein lokales oder Netz-Ziel (rclone --partial-suffix). Mit rclone
        /// 1.76.0 geprüft: Ein abgebrochenes copy hinterlässt sonst z. B. „big.bin.ce85cd40.partial“, mit dem Suffix
        /// „big.bin.5eab9d55.csam-partial“. Eindeutig: Eine Quelldatei „x.partial“ fasst die Aufräumung nie an. Der Abgleich
        /// (SyncFilter) und die Vergleichsansicht übergehen solche Dateien.</summary>
        internal const string PartialSuffix = @".csam-partial";

        // Im lokalen Zustand: die Filterregeln der Ordner, in denen eine laufende Übertragung halbe Dateien hinterlassen kann
        // (eine Regel je Zeile). Liegt die Datei bei Beginn eines Laufs da, endete ein früherer Lauf hart (oder das Aufräumen
        // scheiterte): dann räumt dieser Lauf dort zuerst auf.
        const string PartialFile = @"teildateien.txt";

        // Ab so vielen Ordnern deckt eine einzige Regel den ganzen Zielordner der Übertragung ab: rclone prüft jede Regel an
        // jedem Eintrag der Ordner, die es betritt.
        const int PartialDirsMax = 100;

        // Zusätzliche Argumente einer Übertragung (copy/sync) ans Ziel: bei lokalen und Netz-Zielen das eigene Suffix
        internal static List<string> PartialArgs(Dest d)
        {
            return d.Fs.IsLocal ? new List<string> { @"--partial-suffix", PartialSuffix } : new List<string>();
        }

        // Regeln für das Aufräumen einer Übertragung nach dest (relativ zur Zielwurzel): je Ordner der Dateiliste (rels relativ
        // zu dest, '/') "+ /<dest>/<Ordner>/*.csam-partial"; ohne Dateiliste (Abgleich: rclone schreibt überall in dest) oder
        // bei mehr als PartialDirsMax Ordnern eine Regel für dest samt allem darunter.
        internal static List<string> PartialRules(string dest, IEnumerable<string> rels)
        {
            var dirs = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool all = rels == null;
            if (!all)
                foreach (var r in rels)
                {
                    int k = r.LastIndexOf('/');
                    string dir = k < 0 ? "" : r.Substring(0, k);
                    if (seen.Add(dir)) dirs.Add(dir);
                    if (dirs.Count > PartialDirsMax) { all = true; break; }
                }
            var rules = new List<string>();
            if (all) rules.Add(@"+ /" + TargetFs.Glob(dest) + @"/**" + PartialSuffix);
            else foreach (var dir in dirs) rules.Add(@"+ /" + TargetFs.Glob(dir.Length == 0 ? dest : dest + "/" + dir) + @"/*" + PartialSuffix);
            return rules;
        }

        /// <summary>Hat die Zeile die Form einer Regel aus PartialRules – "+ /&lt;Ordner&gt;/*.csam-partial" oder
        /// "+ /&lt;Ordner&gt;/**.csam-partial"? Der letzte Namensteil ist dann wörtlich "*.csam-partial" bzw. der Schluss
        /// "**.csam-partial": Eine solche Regel trifft nur Dateien mit diesem Suffix, was auch immer davor steht. Eine
        /// Mengenklammer "{…}" (in ihr trennte ein Komma Alternativen) lässt PartialRules nie ungeschützt stehen; eine Zeile
        /// damit gilt nicht.</summary>
        internal static bool IsPartialRule(string line)
        {
            if (string.IsNullOrEmpty(line) || !line.StartsWith(@"+ /", StringComparison.Ordinal)) return false;
            if (!line.EndsWith(@"/*" + PartialSuffix, StringComparison.Ordinal) && !line.EndsWith(@"/**" + PartialSuffix, StringComparison.Ordinal)) return false;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '\\') { i++; continue; }      // geschütztes Zeichen
                if (line[i] == '{' || line[i] == '}') return false;
            }
            return true;
        }

        // Übertragung (copy/sync) an ein lokales oder Netz-Ziel: Vor dem Aufruf notiert der Lauf die Regeln ihrer Ordner im
        // lokalen Zustand (endet der Prozess hart, räumt der nächste Lauf auf). Endet rclone nicht sauber (Abbruch, Fehler,
        // Ausnahme), räumt der Lauf sofort auf; sonst gibt es keine halben Dateien, und die Notiz entfällt (außer sie enthielt
        // noch Regeln eines früheren, nicht aufgeräumten Laufs). Cloud-Ziele: nur run.
        internal static RcloneResult Transfer(Dest d, string state, List<string> rules, Func<RcloneResult> run)
        {
            if (!d.Fs.IsLocal) return run();
            string mark = Path.Combine(state, PartialFile);
            bool earlier = File.Exists(mark);
            var all = new List<string>();
            if (earlier) foreach (var l in File.ReadAllLines(mark, Encoding.UTF8)) if (IsPartialRule(l) && !all.Contains(l)) all.Add(l);
            foreach (var l in rules) if (!all.Contains(l)) all.Add(l);
            WriteLocalAtomic(mark, s => { var b = new UTF8Encoding(false).GetBytes(string.Join("\n", all) + "\n"); s.Write(b, 0, b.Length); });
            RcloneResult r;
            try { r = run(); }
            catch (Exception)
            {
                CleanPartial(d, state);
                throw;
            }
            if (r.ExitCode != 0) CleanPartial(d, state);
            else if (!earlier) { try { File.Delete(mark); } catch (Exception) { } }
            return r;
        }

        // Entfernt halbe Dateien (*.csam-partial) in den notierten Ordnern: ein rclone delete von der Zielwurzel mit Filter –
        // rclone betritt nur Ordner, in denen eine Regel treffen kann (kein Auflisten des ganzen Ziels; mit 1.76.0 geprüft).
        // Mit eigenem Fortschritt: Ein Abbruch des Laufs bricht das Aufräumen nicht mit ab. Gelingt es, entfällt die Notiz;
        // sonst bleibt sie für den nächsten Lauf. Ändert das Ergebnis des Laufs nie. Nur lokale und Netz-Ziele.
        internal static void CleanPartial(Dest d, string state)
        {
            if (!d.Fs.IsLocal) return;
            string mark = Path.Combine(state, PartialFile);
            try
            {
                if (!File.Exists(mark)) return;
                var rules = new List<string>();
                // Nur Zeilen in der Form, die PartialRules schreibt: Eine verfälschte Zeile (z. B. "+ /aktuell/**") träfe sonst
                // echte Dateien. Andere Zeilen werden übergangen und verschwinden mit der Notiz.
                foreach (var l in File.ReadAllLines(mark, Encoding.UTF8)) if (IsPartialRule(l)) rules.Add(l);
                if (rules.Count > 0)
                {
                    rules.Add(@"- **");
                    var r = TargetFs.WithList(rules, f => d.Rc.Run(new List<string> { @"delete", d.Fs.Address(""), @"--filter-from", f, @"--ignore-case" }, new Progress()));
                    if (r.ExitCode != 0) return;
                }
                File.Delete(mark);
            }
            catch (Exception) { }   // der nächste Lauf versucht es erneut
        }

        // Gruppiert nach Quellname (erstes Segment von Rel), Reihenfolge wie vorgefunden.
        internal static List<KeyValuePair<string, List<T>>> ByPrefix<T>(IEnumerable<T> items, Func<T, string> rel)
        {
            var res = new List<KeyValuePair<string, List<T>>>();
            var map = new Dictionary<string, List<T>>(StringComparer.Ordinal);
            foreach (var it in items)
            {
                string r = rel(it);
                string q = r.Substring(0, r.IndexOf('/'));
                List<T> l;
                if (!map.TryGetValue(q, out l)) { l = new List<T>(); map[q] = l; res.Add(new KeyValuePair<string, List<T>>(q, l)); }
                l.Add(it);
            }
            return res;
        }

        // Testhaken FailAfter = "diskfull": wie Windows bei vollem Datenträger (ERROR_DISK_FULL)
        static IOException DiskFullForTest()
        {
            return new IOException(@"FailAfter=diskfull", unchecked((int)0x80070070));
        }

        /// <summary>Nur für Tests: ersetzt das Auflisten der Quellordner (null = Dateisystem).
        /// Statisch: Tests, die BackupRunner.Run aufrufen, müssen zur xUnit-Collection "BackupPaths" gehören.</summary>
        internal static Func<string, List<FsEntry>> TestLister;

        /// <summary>Nur für Tests: wird nach jedem rclone-Aufruf des Laufs (auch denen über TargetFs) auf dessen Ergebnis
        /// angewendet und darf es ersetzen. Statisch wie TestLister.</summary>
        internal static Func<RcloneResult, RcloneResult> TestAfterCall;

        // Stempel eines neuen Laufs: nie gleich oder kleiner als der letzte (zwei Läufe in derselben
        // Sekunde, Uhr zurückgestellt) und nie einer, den das Ziel schon kennt – sonst würden
        // versionen/<Stempel>, staende und verschoben eines früheren Laufs überschrieben.
        static string NextStamp(DateTime now, StateIndex last, Dest d)
        {
            var t = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second);
            DateTime lt;
            if (last != null && DateTime.TryParseExact(last.Stamp, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out lt)
                && t <= lt) t = lt.AddSeconds(1);
            var states = new HashSet<string>(d.Stands(), StringComparer.OrdinalIgnoreCase);
            var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in d.List(TargetLayout.Versions, false)) if (kv.Value.IsDir) versions.Add(kv.Key);
            while (true)
            {
                string s = t.ToString(StampFormat, CultureInfo.InvariantCulture);
                if (!states.Contains(s) && !versions.Contains(s)) return s;
                t = t.AddSeconds(1);
            }
        }

        // Zulässige Abweichung der Änderungszeit im Ziel (FILETIME, 100 ns): FAT32 speichert nur
        // 2-Sekunden-Schritte, manche NAS/SMB-Freigaben runden ähnlich grob. Die Größe muss genau stimmen.
        const long TimeTolerance = 2 * 10000000L;

        // Gleiche Fassung? Größe genau, Zeit bis auf TimeTolerance.
        internal static bool SameVersion(long sizeA, long timeA, long sizeB, long timeB)
        {
            return sizeA == sizeB && Math.Abs(timeA - timeB) <= TimeTolerance;
        }

        // Liegt dort (Ergebnis von Stat/List) unter rel eine Datei mit dieser Größe und (bis auf TimeTolerance) dieser
        // Änderungszeit?
        internal static bool Matches(Dictionary<string, TargetEntry> at, string rel, long size, long writeTime)
        {
            TargetEntry e;
            return at.TryGetValue(rel, out e) && !e.IsDir && SameVersion(e.Size, e.WriteTime, size, writeTime);
        }

        // "Q/a/b.txt" → "a/b.txt"
        internal static string Strip(string rel) { return rel.Substring(rel.IndexOf('/') + 1); }

        // "Q/a/b.txt" → "Q"
        internal static string Prefix(string rel) { return rel.Substring(0, rel.IndexOf('/')); }

        // Pfad in einer Quelle
        internal static string Full(string dir, string rel) { return Native.Join(dir, rel.Replace('/', '\\')); }

        // Inhalt einer Verwaltungsdatei fürs Ziel
        internal static byte[] Bytes(Action<Stream> write)
        {
            using (var m = new MemoryStream())
            {
                write(m);
                return m.ToArray();
            }
        }

        // Lokaler Zustand: schreibt über eine temporäre Datei im selben Ordner; die endgültige Datei ist nie halb geschrieben.
        internal static void WriteLocalAtomic(string path, Action<Stream> write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                write(f);
                f.Flush(true);
            }
            File.Move(tmp, path, true);
        }
    }
}
