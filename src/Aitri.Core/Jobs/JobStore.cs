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
    /// haben). Dateizugriffe: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class JobStore
    {
        public const string FolderName = @"Jobs";
        const string Extension = @".json";

        /// <summary>Wie <see cref="SettingsStore"/>; dazu darf „art“ in einer von Hand bearbeiteten Datei auch weiter hinten stehen.</summary>
        internal static JsonSerializerOptions Json => JobFiles.Json;

        readonly string _dir;
        readonly bool _canSave;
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
        }

        /// <summary>Was beim letzten <see cref="All"/> (bzw. <see cref="Get"/>) nicht geladen werden konnte, je Datei ein übersetzter Satz.</summary>
        public IReadOnlyList<string> Problems
        {
            get { lock (_sync) return _problems; }
        }

        /// <summary>Alle lesbaren Jobs, nach Namen sortiert. Defekte, unlesbare oder doppelte Dateien kommen nach <see cref="Problems"/>.</summary>
        public IReadOnlyList<JobDefinition> All()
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
            lock (_sync) _problems = problems;
            return jobs;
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
                    return L.F("Es gibt schon einen Job „{0}“.", other);
            }
            return null;
        }

        /// <summary>
        /// Speichert den Job atomar unter seinem Namen. Ungültig (<see cref="Validate"/>) → ArgumentException mit dem Grund. Ohne
        /// <see cref="SettingsPlace.CanSave"/>: nichts. Mit anderem <paramref name="oldName"/> wird umbenannt – Einstellungsdatei und Ordner;
        /// läuft der Job gerade (run.lock belegt) oder lässt sich der Ordner nicht umbenennen, IOException und nichts geändert. Eine defekte Datei
        /// unter dem Namen wird nie überschrieben (IOException).
        /// </summary>
        public void Save(JobDefinition j, string? oldName)
        {
            string? problem = Validate(j, oldName);
            if (problem != null) throw new ArgumentException(problem, nameof(j));
            if (!_canSave) return;
            Directory.CreateDirectory(_dir);
            string text = JsonSerializer.Serialize<JobDefinition>(j, Json);
            if (oldName == null || string.Equals(oldName, j.Name, StringComparison.Ordinal))
            {
                string target = FileOf(j.Name);
                RefuseBroken(target);
                JobFiles.WriteAtomic(target, text, overwrite: true);
                return;
            }
            Rename(j.Name, oldName, text);
        }

        void Rename(string newName, string oldName, string text)
        {
            string oldFile = FileOf(oldName), newFile = FileOf(newName), oldDir = DirOf(oldName), newDir = DirOf(newName);
            bool caseOnly = string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase);
            RefuseBroken(oldFile);   // eine defekte Datei wird auch nicht durch Umbenennen entfernt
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
                    bool moved = File.Exists(oldFile);
                    if (moved) File.Move(oldFile, aside);
                    try
                    {
                        JobFiles.WriteAtomic(newFile, text, overwrite: false);
                    }
                    catch
                    {
                        if (moved) Quietly(() => File.Move(aside, oldFile));
                        throw;
                    }
                    if (moved) Quietly(() => File.Delete(aside));
                }
                else
                {
                    JobFiles.WriteAtomic(newFile, text, overwrite: false);
                    try
                    {
                        if (File.Exists(oldFile)) File.Delete(oldFile);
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

        /// <summary>Liegt unter <paramref name="file"/> eine Datei, die sich nicht als Job lesen lässt, wird sie nicht angefasst: IOException.</summary>
        static void RefuseBroken(string file)
        {
            if (!File.Exists(file)) return;
            try
            {
                Read(file);
            }
            catch (Exception e) when (e is JsonException || e is NotSupportedException)
            {
                throw new IOException(L.F("Die Job-Datei {0} ist beschädigt und wird nicht überschrieben.", Path.GetFileName(file)), e);
            }
        }

        static JobDefinition Read(string file)
        {
            JobDefinition j = JsonSerializer.Deserialize<JobDefinition>(File.ReadAllText(file, Encoding.UTF8), Json)
                ?? throw new JsonException(@"null");
            j.Normalize();
            return j;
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
