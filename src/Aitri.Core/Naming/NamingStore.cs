using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aitri
{
    /// <summary>Ein Eintrag der Absenderliste in naming.json.</summary>
    public sealed class SenderEntry
    {
        public string Long = "";
        public string Short = "";

        /// <summary>Begriff (wird als Teil des Absendernamens ersetzt, <see cref="SenderList.Abbreviate"/>), sonst ein Absender.</summary>
        public bool Term;
    }

    /// <summary>Inhalt von naming.json: Profil und Absenderliste (Ruling R5).</summary>
    public sealed class NamingFile
    {
        public NamingProfile Profile = new();
        public List<SenderEntry> Senders = new();

        /// <summary>
        /// Benennung und Absenderlisten der Jobs sind übernommen (seit Benennung, Begriffe und Absender für alle Jobs gelten). Fehlt es, holt
        /// das nächste Lesen sie einmal herein (<see cref="NamingStore"/>); jedes Schreiben setzt es.
        /// </summary>
        public bool FromJobs;
    }

    /// <summary>
    /// naming.json im Einstellungsort: Profil und Absenderliste zusammen (<see cref="NamingFile"/>). Gespeichert wird immer der ganze Stand.
    /// Greift auf den Datenträger zu – nicht auf dem UI-Thread; Speicherfehler kommen als Ausnahme von <see cref="SettingsStore"/>.
    /// <para><b>Über Prozesse:</b> Lesen und Schreiben nur unter <see cref="FileLock"/> (&lt;Einstellungsort&gt;\naming) mit erneutem Lesen, die
    /// Datei wird atomar ersetzt. Ein einzelner Zugang aus einem Lauf (<see cref="AddSender"/>) ändert den frisch gelesenen Stand um einen
    /// Eintrag. Wer die ganze Liste bearbeitet hat (Dialog), speichert dreifach zusammengeführt (<see cref="Save(NamingProfile, SenderList, NamingFile)"/>):
    /// Grundlage = Stand beim Öffnen (<see cref="LastLoaded"/>), eigene Änderungen und Löschungen gewinnen, Zugänge anderer bleiben; beim Profil
    /// gewinnt ein selbst geändertes Feld, sonst gilt der Stand der Datei. Ohne <see cref="SettingsPlace.CanSave"/> wird nichts geschrieben
    /// und keine Sperrdatei angelegt.</para>
    /// </summary>
    public sealed class NamingStore
    {
        public const string FileName = "naming.json";

        /// <summary>Sperre: &lt;Einstellungsort&gt;\naming.lock (<see cref="FileLock"/> hängt „.lock“ selbst an).</summary>
        const string LockName = @"naming";

        readonly SettingsStore _settings;
        readonly object _gate = new();
        NamingFile? _lastLoaded;

        public NamingStore(SettingsStore s) => _settings = s;

        /// <summary>
        /// Liest Profil und Liste; fehlt die Datei oder ist sie kaputt: Vorgaben. Von Hand verdorbene Werte werden repariert (leere oder
        /// fehlerhafte Vorlage → Vorgabe, Zahlen in ihre Grenzen), ungültige Einträge der Liste fallen weg. Der gelesene Stand ist die
        /// Grundlage für das nächste <see cref="Save(NamingProfile, SenderList)"/>. Sperre nicht erhalten → IOException.
        /// </summary>
        public (NamingProfile Profile, SenderList Senders) Load()
        {
            (NamingProfile, SenderList) r;
            using (Lock(create: false)) r = LoadCore();
            Remember(r.Item1, r.Item2);
            return r;
        }

        /// <summary>
        /// Der Stand, den <see cref="Load"/> zuletzt gelesen (oder <c>Save</c> zuletzt als eigenen Stand übergeben bekam) hat – eine Kopie; wurde noch nicht gelesen,
        /// wird jetzt gelesen. Ein Dialog nimmt ihn beim Öffnen als Grundlage für <see cref="Save(NamingProfile, SenderList, NamingFile)"/>.
        /// </summary>
        public NamingFile LastLoaded()
        {
            lock (_gate)
                if (_lastLoaded != null) return Copy(_lastLoaded);
            Load();
            lock (_gate) return Copy(_lastLoaded!);
        }

        /// <summary>
        /// Ein Zugang aus einem Lauf: legt den Absender auf dem frisch gelesenen Stand an (gibt es die Langform schon, wird sie ersetzt). Ungültig:
        /// <see cref="ArgumentException"/> (siehe <see cref="SenderList.Add"/>). Die Grundlage eines offenen Dialogs ändert sich dadurch nicht.
        /// </summary>
        public void AddSender(string longForm, string shortForm)
        {
            if (!_settings.Place.CanSave) return;
            using (Lock(create: true))
            {
                var (p, list) = LoadCore();
                list.Add(longForm, shortForm);
                WriteCore(p, list);
            }
        }

        /// <summary>
        /// Speichert wie ein Dialog, der beim letzten <see cref="Load"/> geöffnet wurde: dreifach zusammengeführt mit dem Stand der Datei, die
        /// Grundlage ist der zuletzt geladene Stand (wurde noch nie geladen, wird jetzt geladen). Danach gilt der übergebene eigene Stand (nicht das zusammengeführte Ergebnis) als Grundlage – so bleiben Zugänge und Profiländerungen anderer auch beim zweiten Speichern desselben Dialogs erhalten.
        /// </summary>
        public void Save(NamingProfile p, SenderList senders) => Save(p, senders, LastLoaded());

        /// <summary>
        /// Speichert dreifach zusammengeführt (unter der Sperre): <paramref name="baseline"/> = Stand beim Öffnen, <paramref name="p"/> und
        /// <paramref name="senders"/> = das Ergebnis der Bearbeitung, dazu der Stand der Datei von jetzt. Eigene Änderungen und Löschungen gewinnen,
        /// Zugänge anderer bleiben (<see cref="SenderList.Merge"/>); beim Profil gewinnt ein selbst geändertes Feld, sonst gilt die Datei.
        /// </summary>
        public void Save(NamingProfile p, SenderList senders, NamingFile baseline)
        {
            ArgumentNullException.ThrowIfNull(p);
            ArgumentNullException.ThrowIfNull(senders);
            ArgumentNullException.ThrowIfNull(baseline);
            if (!_settings.Place.CanSave) return;
            NamingProfile mergedProfile;
            SenderList mergedList;
            using (Lock(create: true))
            {
                var (theirsProfile, theirsList) = LoadCore();
                mergedProfile = MergeProfile(baseline.Profile ?? new NamingProfile(), p, theirsProfile);
                mergedList = SenderList.Merge(ListOf(baseline), senders, theirsList);
                WriteCore(mergedProfile, mergedList);
            }
            Remember(p, senders);   // der eigene Stand, nicht das Ergebnis der Zusammenführung: sonst gälten Zugänge anderer beim nächsten Speichern als eigene Löschungen
        }

        /// <summary>
        /// Speichert nur die Liste (Absender und Begriffe) dreifach zusammengeführt: <paramref name="baseline"/> = Liste beim Öffnen,
        /// <paramref name="edited"/> = Ergebnis der Bearbeitung; das Profil bleibt, wie es in der Datei steht.
        /// </summary>
        public void SaveSenders(SenderList edited, SenderList baseline)
        {
            ArgumentNullException.ThrowIfNull(edited);
            ArgumentNullException.ThrowIfNull(baseline);
            if (!_settings.Place.CanSave) return;
            using (Lock(create: true))
            {
                var (p, theirs) = LoadCore();
                WriteCore(p, SenderList.Merge(baseline, edited, theirs));
            }
        }

        // ---------- innen ----------

        /// <summary>Die Sperre; ohne Speichererlaubnis keine (es wird nichts geschrieben); beim Lesen auch keine, solange es den Ordner nicht gibt.</summary>
        IDisposable? Lock(bool create)
        {
            string dir = _settings.Place.Dir;
            if (!_settings.Place.CanSave) return null;
            if (create) Directory.CreateDirectory(dir);
            else if (!Directory.Exists(dir)) return null;
            return FileLock.Acquire(Path.Combine(dir, LockName), JobLedger.LockTimeout);
        }

        (NamingProfile Profile, SenderList Senders) LoadCore()
        {
            NamingFile f = _settings.Load<NamingFile>(FileName);
            if (!f.FromJobs && FromJobs(f)) WriteCore(f.Profile, ListOf(f));
            var defaults = new NamingProfile();
            NamingProfile p = f.Profile ?? new NamingProfile();
            if (string.IsNullOrWhiteSpace(p.Template) || NamingTemplate.Check(p.Template) != null) p.Template = defaults.Template;
            p.Hints ??= "";
            p.MaxPages = Math.Clamp(p.MaxPages, NamingProfile.MinPages, NamingProfile.MaxPagesLimit);
            p.MaxNameLength = Math.Clamp(p.MaxNameLength, NamingProfile.MinNameLength, NamingProfile.MaxNameLengthLimit);
            return (p, ListOf(f));
        }

        void WriteCore(NamingProfile p, SenderList senders)
        {
            if (_settings.Place.CanSave && Directory.Exists(_settings.Place.Dir)) _settings.Save(FileName, ToFile(p, senders));
        }

        /// <summary>
        /// Einmalige Übernahme aus den Jobs des Belegeingangs (früher je Job eine Benennung und eine Absenderliste &lt;Job-Ordner&gt;\Absender.txt):
        /// Ist die Benennung noch die Vorgabe, gilt die häufigste der Jobs (bei Gleichstand die des ersten Jobs nach Namen); Absender und
        /// Begriffe der Jobs kommen dazu, wo die Langform noch fehlt. Die Dateien der Jobs bleiben unverändert liegen. True, wenn es Jobs gab
        /// (dann ist <paramref name="f"/> ergänzt und zu schreiben).
        /// </summary>
        bool FromJobs(NamingFile f)
        {
            IReadOnlyList<(string Name, InboxJob Job)> jobs = JobStore.InboxJobsIn(_settings.Place.Dir);
            if (jobs.Count == 0) return false;
            f.Profile ??= new NamingProfile();
            var d = new NamingProfile();
            NamingProfile p = f.Profile;
            if (p.Template == d.Template && (p.Hints ?? "") == d.Hints && p.MaxPages == d.MaxPages && p.MaxNameLength == d.MaxNameLength)
            {
                NamingProfile best = jobs.Select(j => j.Job.Naming ?? new NamingProfile())
                    .GroupBy(n => (n.Template, n.Hints, n.MaxPages, n.MaxNameLength))
                    .OrderByDescending(g => g.Count()).First().First();
                p.Template = best.Template;
                p.Hints = best.Hints;
                p.MaxPages = best.MaxPages;
                p.MaxNameLength = best.MaxNameLength;
            }
            SenderList list = ListOf(f);
            foreach (var (name, _) in jobs)
            {
                string file = Path.Combine(_settings.Place.Dir, JobStore.FolderName, name, JobSenders.FileName);
                SenderList own;
                try
                {
                    if (!File.Exists(file)) continue;
                    own = SenderList.Import(File.ReadAllText(file, System.Text.Encoding.UTF8), out _);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;   // nicht lesbar: bleibt liegen, beim nächsten Mal nicht noch einmal (die Übernahme ist einmalig)
                }
                foreach (SenderList.Item e in own.All)
                    if (!list.Contains(e.Long)) list.Add(e.Long, e.Short, e.Term);
            }
            f.Senders = ToFile(p, list).Senders;
            f.FromJobs = true;
            return true;
        }

        void Remember(NamingProfile p, SenderList senders)
        {
            NamingFile f = ToFile(p, senders);
            lock (_gate) _lastLoaded = f;
        }

        static NamingFile ToFile(NamingProfile p, SenderList senders)
        {
            var f = new NamingFile { Profile = p.Clone(), FromJobs = true };
            foreach (SenderList.Item e in senders.All) f.Senders.Add(new SenderEntry { Long = e.Long, Short = e.Short, Term = e.Term });
            return f;
        }

        static NamingFile Copy(NamingFile f) => ToFile(f.Profile ?? new NamingProfile(), ListOf(f));

        /// <summary>Die Liste einer Datei; ungültige Einträge (von Hand verdorben) fallen weg.</summary>
        static SenderList ListOf(NamingFile f)
        {
            var senders = new SenderList();
            foreach (SenderEntry? e in f.Senders ?? new List<SenderEntry>())
            {
                if (e == null) continue;
                try
                {
                    senders.Add(e.Long ?? "", e.Short ?? "", e.Term);
                }
                catch (ArgumentException)
                {
                    // von Hand verdorbener Eintrag: fällt weg
                }
            }
            return senders;
        }

        /// <summary>Feldweise: ein gegenüber der Grundlage selbst geändertes Feld gewinnt, sonst gilt der Stand der Datei.</summary>
        static NamingProfile MergeProfile(NamingProfile baseline, NamingProfile mine, NamingProfile theirs)
        {
            NamingProfile r = theirs.Clone();
            if (!string.Equals(mine.Template, baseline.Template, StringComparison.Ordinal)) r.Template = mine.Template;
            if (!string.Equals(mine.Hints, baseline.Hints, StringComparison.Ordinal)) r.Hints = mine.Hints;
            if (mine.MaxPages != baseline.MaxPages) r.MaxPages = mine.MaxPages;
            if (mine.MaxNameLength != baseline.MaxNameLength) r.MaxNameLength = mine.MaxNameLength;
            if (mine.ImagesIfNoText != baseline.ImagesIfNoText) r.ImagesIfNoText = mine.ImagesIfNoText;
            return r;
        }
    }
}
