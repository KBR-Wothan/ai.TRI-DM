using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aitri
{
    /// <summary>
    /// Die Jobs im Einstellungsort: je Job &lt;Einstellungsort&gt;\Jobs\&lt;Name&gt;.json (Einstellungen, wie <see cref="SettingsStore"/>: eingerückt,
    /// Felder, Aufzählungen als Text, atomar gespeichert) und der Ordner Jobs\&lt;Name&gt;\ (Zustand, Listen, Protokolle, run.lock). Der Dateiname
    /// ist der Name des Jobs. Eine defekte Job-Datei wird gemeldet (<see cref="Problems"/>), nie gelöscht oder überschrieben; ihr Name bleibt
    /// belegt. Ohne <see cref="SettingsPlace.CanSave"/> wird nichts geschrieben. Liest bei jedem Aufruf neu (ein anderer Prozess kann geändert
    /// haben). Mehrere Prozesse: Lesen (<see cref="All"/>) und Speichern samt Prüfung geschehen ganz unter der Sperre
    /// &lt;Einstellungsort&gt;\Jobs.lock (<see cref="FileLock"/>, bis 2 s; neben dem Ordner, damit kein Jobname mit ihr zusammenstößt) –
    /// so scheitert kein Ersetzen an einem gleichzeitigen Leser, und gespeichert wird nur über eine Datei, die noch diesem Job (gleiche Id)
    /// gehört. Dateizugriffe: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class JobStore
    {
        public const string FolderName = @"Jobs";
        const string Extension = @".json";
        static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(2);

        /// <summary>Wie <see cref="SettingsStore"/>; dazu darf „art“ in einer von Hand bearbeiteten Datei auch weiter hinten stehen.</summary>
        internal static JsonSerializerOptions Json => JobFiles.Json;

        readonly string _dir;
        readonly bool _canSave;
        readonly SettingsPlace _place;
        readonly object _sync = new();
        IReadOnlyList<string> _problems = [];

        /// <summary>Jobs unter &lt;<paramref name="settingsDir"/>&gt;\Jobs; gespeichert werden darf.</summary>
        public JobStore(string settingsDir) : this(new SettingsPlace(settingsDir, false, true, null)) { }

        /// <summary>Jobs unter &lt;Einstellungsort&gt;\Jobs; ohne <see cref="SettingsPlace.CanSave"/> (Selbsttest, schreibgeschützt) wird nichts geschrieben.</summary>
        public JobStore(SettingsPlace place)
        {
            ArgumentNullException.ThrowIfNull(place);
            _dir = Path.Combine(place.Dir, FolderName);
            _canSave = place.CanSave;
            _place = place;
            SettingsDir = place.Dir;
        }

        /// <summary>Der Einstellungsort (darunter naming.json mit der Benennung für alle Jobs, <see cref="NamingStore"/>).</summary>
        public SettingsPlace Place => _place;

        /// <summary>Der Einstellungsort, unter dem die Jobs liegen (für die Datenbank der Belegdaten, <see cref="DocStore.For"/>).</summary>
        public string SettingsDir { get; }

        /// <summary>Was beim letzten <see cref="All"/> (bzw. <see cref="Get"/>) nicht geladen werden konnte, je Datei ein übersetzter Satz.</summary>
        public IReadOnlyList<string> Problems
        {
            get { lock (_sync) return _problems; }
        }

        /// <summary>Darf geschrieben werden (<see cref="SettingsPlace.CanSave"/>)? Ohne – Selbsttest, schreibgeschützt – startet auch kein Lauf.</summary>
        public bool CanSave => _canSave;

        /// <summary>
        /// Ändert den gespeicherten Job mit dieser Id auf dem frisch gelesenen Stand – lesen, <paramref name="change"/> anwenden und atomar
        /// schreiben ganz unter der Sperre der Jobs (nicht erhalten → IOException). So ändert ein Lauf nur, was er ändern will (z. B. einen
        /// geleerten bisherigen Ordner), und überschreibt nie, was das Fenster inzwischen gespeichert hat; auch ein inzwischen umbenannter Job
        /// wird gefunden. <paramref name="change"/> bekommt den gelesenen Job (Name = Dateiname) und gibt zurück, ob etwas zu schreiben ist.
        /// False ohne <see cref="CanSave"/>, wenn es den Job nicht (mehr) gibt (defekte Dateien gehören keinem Job und werden nie
        /// überschrieben) oder wenn <paramref name="change"/> nichts geändert hat.
        /// </summary>
        public bool Update(Guid id, Func<JobDefinition, bool> change)
        {
            ArgumentNullException.ThrowIfNull(change);
            if (!_canSave || !Directory.Exists(_dir)) return false;
            using (FileLock.Acquire(_dir, LockTimeout))
            {
                foreach (string file in JobFilesIn())
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (!IsValidName(name)) continue;
                    JobDefinition j;
                    try
                    {
                        j = Read(file);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException || e is NotSupportedException)
                    {
                        continue;   // defekt oder nicht lesbar: gehört keinem Job
                    }
                    if (j.Id != id) continue;
                    j.Name = name;
                    if (!change(j)) return false;
                    j.Name = name;   // der Dateiname ist der Name – umbenannt wird nur über Save
                    BeforeWrite?.Invoke(file);
                    JobFiles.WriteAtomic(file, JsonSerializer.Serialize<JobDefinition>(j, Json), overwrite: true);
                    return true;
                }
            }
            return false;
        }

        /// <summary>Nur für Tests: wird unter der Sperre unmittelbar vor dem Schreiben einer Job-Datei mit ihrem Pfad aufgerufen.</summary>
        internal Action<string>? BeforeWrite;

        /// <summary>
        /// Alle lesbaren Jobs, nach Namen sortiert. Defekte, unlesbare oder doppelte Dateien kommen nach <see cref="Problems"/>. Gelesen wird
        /// unter der Sperre der Jobs (ohne <see cref="SettingsPlace.CanSave"/> ohne sie: dort schreibt niemand); nicht erhalten → IOException.
        /// </summary>
        public IReadOnlyList<JobDefinition> All()
        {
            (List<JobDefinition> jobs, List<string> problems) r;
            if (_canSave && Directory.Exists(_dir))
            {
                using (FileLock.Acquire(_dir, LockTimeout))
                    r = Scan();
            }
            else r = Scan();
            lock (_sync) _problems = r.problems;
            ApplyNaming(r.jobs);
            return r.jobs;
        }

        /// <summary>
        /// Die Benennung gilt für alle Jobs (naming.json, Fenster „Benennung“): sie ersetzt in jedem Job des Belegeingangs, was in seiner Datei
        /// steht. Gelesen nach der Sperre der Jobs (naming.json hat ihre eigene); nicht lesbar → die Jobs behalten ihre eigene.
        /// </summary>
        void ApplyNaming(List<JobDefinition> jobs)
        {
            if (!jobs.Any(j => j is InboxJob)) return;
            NamingProfile p;
            try
            {
                p = new NamingStore(new SettingsStore(_place)).Load().Profile;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return;
            }
            foreach (InboxJob j in jobs.OfType<InboxJob>()) j.Naming = p.Clone();
        }

        /// <summary>Liest alle Job-Dateien (unter der Sperre, wo es eine gibt): lesbare Jobs und Gründe für die übrigen.</summary>
        (List<JobDefinition> jobs, List<string> problems) Scan()
        {
            var jobs = new List<JobDefinition>();
            var problems = new List<string>();
            IReadOnlyList<string> files;
            try
            {
                files = JobFilesIn();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                problems.Add(L.F("Der Ordner der Jobs ist nicht lesbar: {0}", e.Message));
                files = [];
            }
            foreach (string file in files)
            {
                string fileName = Path.GetFileName(file), name = Path.GetFileNameWithoutExtension(file);
                if (!IsValidName(name))
                {
                    problems.Add(L.F("Die Job-Datei {0} hat keinen gültigen Namen und wird nicht geladen.", fileName));
                    continue;
                }
                JobDefinition j;
                try
                {
                    j = Read(file);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    problems.Add(L.F("Die Job-Datei {0} ist nicht lesbar: {1}", fileName, e.Message));
                    continue;
                }
                catch (Exception e) when (e is JsonException || e is NotSupportedException)
                {
                    problems.Add(L.F("Die Job-Datei {0} ist beschädigt und wird nicht geladen: {1}", fileName, e.Message));
                    continue;
                }
                j.Name = name;   // der Dateiname ist der Name
                JobDefinition? same = jobs.Find(x => x.Id == j.Id);
                if (same != null)
                {
                    // sonst gälten Vorautorisierung und Zustimmungen des einen Jobs auch für den anderen
                    problems.Add(L.F("Die Job-Datei {0} hat dieselbe Kennung wie der Job „{1}“ und wird nicht geladen.", fileName, same.Name));
                    continue;
                }
                jobs.Add(j);
            }
            return (jobs, problems);
        }

        /// <summary>Unter der Sperre: Name des Jobs mit dieser Id (lesbare Dateien), sonst null.</summary>
        string? NameOfId(Guid id)
        {
            foreach (string file in JobFilesIn())
            {
                try
                {
                    if (Read(file).Id == id) return Path.GetFileNameWithoutExtension(file);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException || e is NotSupportedException)
                {
                    // defekt oder nicht lesbar: gehört keinem Job
                }
            }
            return null;
        }

        /// <summary>
        /// Die lesbaren Jobs des Belegeingangs unter &lt;<paramref name="settingsDir"/>&gt;\Jobs, nach Namen – ohne Sperre und so, wie sie in
        /// der Datei stehen (ohne die Benennung für alle Jobs); für die einmalige Übernahme in naming.json (<see cref="NamingStore"/>).
        /// </summary>
        internal static IReadOnlyList<(string Name, InboxJob Job)> InboxJobsIn(string settingsDir)
        {
            string dir = Path.Combine(settingsDir, FolderName);
            var found = new List<(string, InboxJob)>();
            if (!Directory.Exists(dir)) return found;
            IEnumerable<string> files;
            try
            {
                files = Directory.GetFiles(dir, @"*" + Extension).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return found;
            }
            foreach (string file in files)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!IsValidName(name)) continue;
                try
                {
                    if (Read(file) is InboxJob j) found.Add((name, j));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException || e is NotSupportedException)
                {
                    // defekt oder nicht lesbar: nichts zu übernehmen
                }
            }
            return found;
        }

        /// <summary>Der Job mit diesem Namen (ohne Groß-/Kleinschreibung) oder null.</summary>
        public JobDefinition? Get(string name)
            => All().FirstOrDefault(j => string.Equals(j.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Ordner des Jobs: &lt;Einstellungsort&gt;\Jobs\&lt;Name&gt;. Ein ungültiger Name (z. B. mit Pfadteilen) → ArgumentException.</summary>
        public string DirOf(string name)
        {
            if (!IsValidName(name)) throw new ArgumentException(L.F("„{0}“ ist als Name eines Jobs nicht möglich.", name ?? ""), nameof(name));
            return Path.Combine(_dir, name);
        }

        string FileOf(string name) => DirOf(name) + Extension;

        /// <summary>
        /// Null, wenn <paramref name="j"/> unter seinem Namen gespeichert werden kann; sonst der Grund: Name leer, als Dateiname nicht möglich
        /// (<see cref="NameRepair"/> würde ihn ändern) oder schon vergeben (ohne Groß-/Kleinschreibung, auch an eine defekte Datei).
        /// <paramref name="oldName"/>: bisheriger Name des Jobs (null = neuer Job) – der zählt nicht als vergeben.
        /// </summary>
        public string? Validate(JobDefinition j, string? oldName)
        {
            ArgumentNullException.ThrowIfNull(j);
            string name = j.Name ?? "";
            if (name.Trim().Length == 0) return L.T("Bitte einen Namen für den Job eingeben.");
            if (!IsValidName(name))
                return L.F("„{0}“ ist als Name eines Jobs nicht möglich – zum Beispiel „{1}“ ginge.", name, NameRepair.Repair(name, false));
            foreach (string file in JobFilesIn())
            {
                string other = Path.GetFileNameWithoutExtension(file);
                if (string.Equals(other, name, StringComparison.OrdinalIgnoreCase)
                    && !(oldName != null && string.Equals(other, oldName, StringComparison.OrdinalIgnoreCase)))
                {
                    // eine Datei, die sich nicht laden lässt, belegt den Namen auch – sagen, welche (I2): man sieht sie sonst nirgends
                    return Loadable(file)
                        ? L.F("Es gibt schon einen Job „{0}“.", other)
                        : L.F("Den Namen „{0}“ belegt die Job-Datei {1}, die sich nicht laden lässt – bitte sie reparieren oder entfernen oder einen anderen Namen wählen.",
                            name, Path.GetFileName(file));
                }
            }
            return null;
        }

        /// <summary>Lässt sich die Job-Datei lesen und laden?</summary>
        static bool Loadable(string file)
        {
            try
            {
                Read(file);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException || e is NotSupportedException)
            {
                return false;
            }
        }

        /// <summary>
        /// Speichert den Job atomar unter seinem Namen – geprüft und geschrieben ganz unter der Sperre der Jobs (nicht erhalten → IOException).
        /// Ungültig (<see cref="Validate"/>) → ArgumentException mit dem Grund. Ohne <see cref="SettingsPlace.CanSave"/>: nichts.
        /// <list type="bullet">
        /// <item><paramref name="oldName"/> null (neuer Job): nur, wenn es weder den Namen noch die Id schon gibt; eine Datei wird nie ersetzt.</item>
        /// <item>gleicher Name: nur über eine Datei, die noch diesem Job gehört (gleiche Id). Fehlt sie und hat ein anderer Name diese Id
        /// (inzwischen umbenannt), wird nichts unter dem alten Namen angelegt.</item>
        /// <item>anderer Name: Umbenennen von Einstellungsdatei und Ordner; die alte Datei muss noch diesem Job gehören. Läuft der Job gerade
        /// (run.lock belegt) oder lässt sich der Ordner nicht umbenennen: nichts geändert.</item>
        /// </list>
        /// In allen Fällen sonst IOException und keine Datei angefasst; eine defekte Datei wird nie überschrieben.
        /// <para><paramref name="merge"/>: wird unter derselben Sperre vor dem Prüfen aufgerufen, mit dem gespeicherten Job unter
        /// <paramref name="oldName"/> (frisch gelesen; null = neuer Job, keine oder eine nicht lesbare Datei) – so übernimmt der Aufrufer, was
        /// inzwischen ein anderer Prozess gespeichert hat, ohne Lücke bis zum Schreiben (Review T9 M2). Wirft er, wird nichts geschrieben.</para>
        /// </summary>
        public void Save(JobDefinition j, string? oldName, Action<JobDefinition?>? merge = null)
        {
            ArgumentNullException.ThrowIfNull(j);
            if (!_canSave)
            {
                string? reason = Validate(j, oldName);
                if (reason != null) throw new ArgumentException(reason, nameof(j));
                return;
            }
            Directory.CreateDirectory(_dir);
            using (FileLock.Acquire(_dir, LockTimeout))
            {
                if (merge != null) merge(oldName == null ? null : ReadStored(oldName));
                string? problem = Validate(j, oldName);
                if (problem != null) throw new ArgumentException(problem, nameof(j));
                string text = JsonSerializer.Serialize<JobDefinition>(j, Json);
                if (oldName == null) CreateNew(j, text);
                else if (string.Equals(oldName, j.Name, StringComparison.Ordinal)) Replace(j, text);
                else Rename(j, oldName, text);
            }
        }

        /// <summary>
        /// Löscht den Job: seine Einstellungsdatei und seinen Ordner (Zustand, Protokolle) – unter der Sperre der Jobs. Die Datei muss noch
        /// diesem Job gehören (gleiche Id); läuft er gerade (run.lock belegt), wird nichts gelöscht. Sonst IOException mit Grund. Ohne
        /// <see cref="CanSave"/>: nichts. Ließ sich nur der Ordner nicht ganz entfernen (Datei offen), bleibt der Rest liegen – der Job ist weg.
        /// </summary>
        public void Delete(JobDefinition j)
        {
            ArgumentNullException.ThrowIfNull(j);
            if (!_canSave) return;
            using (FileLock.Acquire(_dir, LockTimeout))
            {
                string file = FileOf(j.Name), dir = DirOf(j.Name);
                if (!File.Exists(file)) throw new IOException(L.F("Den Job „{0}“ gibt es nicht mehr.", j.Name));
                RequireSameId(file, j.Id, j.Name);
                if (Directory.Exists(dir))
                {
                    using IDisposable? run = RunLock.TryAcquire(dir);
                    if (run == null) throw new IOException(L.F("Der Job „{0}“ läuft gerade – löschen geht erst nach dem Lauf.", j.Name));
                }
                File.Delete(file);
                if (Directory.Exists(dir)) Quietly(() => Directory.Delete(dir, recursive: true));
            }
        }

        /// <summary>Unter der Sperre: neuer Job – weder seine Id noch eine Datei unter dem Namen darf es geben.</summary>
        void CreateNew(JobDefinition j, string text)
        {
            if (NameOfId(j.Id) is string holder) throw new IOException(L.F("Diesen Job gibt es schon als „{0}“ – nichts gespeichert.", holder));
            WriteNew(FileOf(j.Name), j.Name, text);
        }

        /// <summary>Unter der Sperre: Speichern unter dem bisherigen Namen.</summary>
        void Replace(JobDefinition j, string text)
        {
            string target = FileOf(j.Name);
            if (!File.Exists(target))
            {
                // ein anderes Fenster hat den Job inzwischen umbenannt: nicht unter dem alten Namen neu anlegen (sonst zwei Dateien mit einer Id)
                if (NameOfId(j.Id) is string holder)
                    throw new IOException(L.F("Der Job „{0}“ heißt inzwischen „{1}“ – nichts gespeichert.", j.Name, holder));
                WriteNew(target, j.Name, text);
                return;
            }
            RequireSameId(target, j.Id, j.Name);
            BeforeWrite?.Invoke(target);
            JobFiles.WriteAtomic(target, text, overwrite: true);
        }

        /// <summary>Legt die Datei neu an; gibt es sie inzwischen (ein Schreiber ohne Sperre), wird nichts ersetzt: IOException.</summary>
        void WriteNew(string target, string name, string text)
        {
            BeforeWrite?.Invoke(target);
            try
            {
                JobFiles.WriteAtomic(target, text, overwrite: false);
            }
            catch (IOException e) when (File.Exists(target))
            {
                throw new IOException(L.F("Es gibt schon einen Job „{0}“.", name), e);
            }
        }

        /// <summary>
        /// Unter der Sperre: Die Datei muss lesbar sein und den Job mit dieser Id enthalten – sonst IOException (defekt: wird nicht überschrieben;
        /// andere Id: inzwischen ein anderer Job unter dem Namen).
        /// </summary>
        static void RequireSameId(string file, Guid id, string name)
        {
            JobDefinition onDisk;
            try
            {
                onDisk = Read(file);
            }
            catch (Exception e) when (e is JsonException || e is NotSupportedException)
            {
                throw new IOException(L.F("Die Job-Datei {0} ist beschädigt und wird nicht überschrieben.", Path.GetFileName(file)), e);
            }
            if (onDisk.Id != id) throw new IOException(L.F("Unter „{0}“ liegt inzwischen ein anderer Job – nichts gespeichert.", name));
        }

        /// <summary>Unter der Sperre: Umbenennen von Einstellungsdatei und Ordner.</summary>
        void Rename(JobDefinition j, string oldName, string text)
        {
            string newName = j.Name;
            string oldFile = FileOf(oldName), newFile = FileOf(newName), oldDir = DirOf(oldName), newDir = DirOf(newName);
            bool caseOnly = string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase);
            if (!File.Exists(oldFile))
            {
                throw new IOException(NameOfId(j.Id) is string holder
                    ? L.F("Der Job „{0}“ heißt inzwischen „{1}“ – nichts gespeichert.", oldName, holder)
                    : L.F("Den Job „{0}“ gibt es nicht mehr – nichts umbenannt.", oldName));
            }
            RequireSameId(oldFile, j.Id, oldName);   // auch: eine defekte Datei wird nicht durch Umbenennen entfernt
            bool hasDir = Directory.Exists(oldDir);
            if (hasDir)
            {
                // die Sperrdatei liegt im Ordner: nur prüfen, dann freigeben, sonst ließe er sich nicht umbenennen
                using IDisposable? run = RunLock.TryAcquire(oldDir);
                if (run == null) throw new IOException(L.F("Der Job „{0}“ läuft gerade – umbenennen geht erst nach dem Lauf.", oldName));
            }
            if (hasDir) MoveDir(oldDir, newDir, caseOnly, oldName);
            try
            {
                if (caseOnly)
                {
                    // gleiche Datei auf Laufwerken ohne Groß-/Kleinschreibung: erst beiseite, dann unter dem neuen Namen schreiben
                    string aside = oldFile + Ren();
                    File.Move(oldFile, aside);
                    try
                    {
                        WriteNew(newFile, newName, text);
                    }
                    catch
                    {
                        Quietly(() => File.Move(aside, oldFile));
                        throw;
                    }
                    Quietly(() => File.Delete(aside));
                }
                else
                {
                    WriteNew(newFile, newName, text);
                    try
                    {
                        File.Delete(oldFile);
                    }
                    catch
                    {
                        Quietly(() => File.Delete(newFile));
                        throw;
                    }
                }
            }
            catch
            {
                if (hasDir) Quietly(() => MoveDir(newDir, oldDir, caseOnly, oldName));
                throw;
            }
        }

        /// <summary>Benennt den Ordner um; nur anders geschrieben: über einen Zwischennamen. Scheitert es (Datei darin offen), IOException.</summary>
        static void MoveDir(string from, string to, bool caseOnly, string jobName)
        {
            try
            {
                if (!caseOnly)
                {
                    Directory.Move(from, to);
                    return;
                }
                string between = from + Ren();
                Directory.Move(from, between);
                try
                {
                    Directory.Move(between, to);
                }
                catch
                {
                    Quietly(() => Directory.Move(between, from));
                    throw;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new IOException(L.F("Der Ordner des Jobs „{0}“ ließ sich nicht umbenennen: {1}", jobName, e.Message), e);
            }
        }

        static string Ren() => @".aitri-ren-" + Guid.NewGuid().ToString("N").Substring(0, 8);

        /// <summary>Unter der Sperre: der gespeicherte Job unter <paramref name="name"/> (Name = Dateiname); null, wenn es die Datei nicht gibt oder sie
        /// sich nicht laden lässt.</summary>
        JobDefinition? ReadStored(string name)
        {
            if (!IsValidName(name)) return null;
            string file = FileOf(name);
            try
            {
                if (!File.Exists(file)) return null;
                JobDefinition j = Read(file);
                j.Name = Path.GetFileNameWithoutExtension(file);
                return j;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException || e is NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>
        /// Liest eine Job-Datei. Ohne gültige Kennung („Id“ fehlt, ist leer, keine GUID oder lauter Nullen) ist sie beschädigt (Minor 3:
        /// sonst bekäme der Job bei jedem Lesen eine neue – Zustimmung und Vorautorisierung griffen nie, Speichern scheiterte):
        /// <see cref="JsonException"/> mit übersetztem Grund.
        /// </summary>
        static JobDefinition Read(string file)
        {
            string text = File.ReadAllText(file, Encoding.UTF8);
            if (!HasId(text)) throw new JsonException(L.T("Die Kennung („Id“) fehlt oder ist ungültig."));
            JobDefinition j = JsonSerializer.Deserialize<JobDefinition>(text, Json) ?? throw new JsonException(@"null");
            j.Normalize();
            return j;
        }

        /// <summary>Steht in der Datei eine gültige Kennung (eine GUID, nicht lauter Nullen)?</summary>
        static bool HasId(string text)
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(@"Id", out JsonElement id) && id.ValueKind == JsonValueKind.String
                && id.TryGetGuid(out Guid g) && g != Guid.Empty;
        }

        /// <summary>Die Job-Dateien (*.json direkt in Jobs), nach Namen sortiert; ohne Ordner keine.</summary>
        IReadOnlyList<string> JobFilesIn()
        {
            if (!Directory.Exists(_dir)) return [];
            return Directory.EnumerateFiles(_dir)
                .Where(f => string.Equals(Path.GetExtension(f), Extension, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Gültig ist ein Name, den <see cref="NameRepair"/> nicht ändert (kein Pfadteil, kein Gerätename, nichts am Ende) und der nicht leer ist.</summary>
        static bool IsValidName(string? name)
            => name != null && name.Trim().Length > 0 && string.Equals(NameRepair.Repair(name, false), name, StringComparison.Ordinal);

        static void Quietly(Action a)
        {
            try { a(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }
    }

    /// <summary>Gemeinsames der Job-Dateien: JSON-Einstellungen und atomares Schreiben.</summary>
    internal static class JobFiles
    {
        internal static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            IncludeFields = true,
            Converters = { new JsonStringEnumConverter() },
            AllowOutOfOrderMetadataProperties = true,
        };

        /// <summary>
        /// Schreibt atomar: erst eine eigene „.tmp“-Datei im selben Ordner (Name je Aufruf, damit zwei Prozesse sich nicht in die Quere kommen),
        /// leeren, dann an ihren Platz verschieben. <paramref name="overwrite"/> false: gibt es die Datei schon, IOException.
        /// </summary>
        internal static void WriteAtomic(string path, string text, bool overwrite)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + @".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] b = new UTF8Encoding(false).GetBytes(text);
                    fs.Write(b, 0, b.Length);
                    fs.Flush(true);
                }
                File.Move(tmp, path, overwrite);
            }
            catch
            {
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }
    }
}
