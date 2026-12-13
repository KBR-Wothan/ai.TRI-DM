using System;
using System.IO;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Die Absenderliste eines Jobs: &lt;Job-Ordner&gt;\Absender.txt, je Zeile „Langform=Kurzform“ (<see cref="SenderList.Export"/>). Mehrere
    /// Prozesse schreiben: nur unter <see cref="FileLock"/> (&lt;Job-Ordner&gt;\senders), mit erneutem Lesen und atomarem Ersetzen. Ein Zugang
    /// aus einem Lauf (<see cref="Add"/>) ändert den frisch gelesenen Stand um einen Eintrag; wer die ganze Liste bearbeitet hat (Dialog),
    /// speichert dreifach zusammengeführt (<see cref="Save"/>, siehe <see cref="SenderList.Merge"/>). Hat eine von Hand bearbeitete Datei
    /// Zeilen, die nicht gelesen werden konnten, bleibt sie vor dem Schreiben als „.defekt-…“ erhalten; Kommentarzeilen („#“) bleiben beim Umschreiben oben in der Datei. Dateizugriffe: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class JobSenders
    {
        public const string FileName = @"Absender.txt";

        const string LockName = @"senders";

        readonly string _dir, _path;

        public JobSenders(string jobDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            _dir = jobDir;
            _path = Path.Combine(jobDir, FileName);
        }

        /// <summary>
        /// Die Absenderliste, die <paramref name="job"/> benutzt: die eigene (in <paramref name="jobDir"/>) oder, mit
        /// <see cref="InboxJob.SendersOf"/>, die des anderen Jobs (dessen Job-Ordner neben <paramref name="jobDir"/>). Ein Name, der kein
        /// Job-Name sein kann (Pfadteile, ungültige Zeichen), zählt nicht – dann die eigene.
        /// </summary>
        public static JobSenders For(InboxJob job, string jobDir)
        {
            ArgumentNullException.ThrowIfNull(job);
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            string? other = job.SendersOf, jobs = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(jobDir));
            bool valid = other != null && other.Trim().Length > 0 && string.Equals(NameRepair.Repair(other, false), other, StringComparison.Ordinal);
            return new JobSenders(valid && jobs != null ? Path.Combine(jobs, other!) : jobDir);
        }

        /// <summary>Die Liste (frisch gelesen); fehlt die Datei: leer, und es wird nichts angelegt. Unlesbare Zeilen werden übergangen.</summary>
        public SenderList Load()
        {
            if (!File.Exists(_path)) return new SenderList();
            using (FileLock.Acquire(Path.Combine(_dir, LockName), JobLedger.LockTimeout))
                return File.Exists(_path) ? Read(out _) : new SenderList();
        }

        /// <summary>Ein Zugang: legt den Absender auf dem frisch gelesenen Stand an (die Langform gibt es schon: ersetzt). Ungültig: <see cref="ArgumentException"/>.</summary>
        public void Add(string longForm, string shortForm) => Change(list =>
        {
            list.Add(longForm, shortForm);
            return list;
        });

        /// <summary>Speichert das Ergebnis einer Bearbeitung dreifach zusammengeführt: <paramref name="baseline"/> = Stand beim Öffnen.</summary>
        public void Save(SenderList edited, SenderList baseline)
        {
            ArgumentNullException.ThrowIfNull(edited);
            ArgumentNullException.ThrowIfNull(baseline);
            Change(theirs => SenderList.Merge(baseline, edited, theirs));
        }

        void Change(Func<SenderList, SenderList> change)
        {
            Directory.CreateDirectory(_dir);
            using (FileLock.Acquire(Path.Combine(_dir, LockName), JobLedger.LockTimeout))
            {
                bool problems = false;
                string comments = "";
                SenderList current = new SenderList();
                if (File.Exists(_path))
                {
                    string raw = File.ReadAllText(_path, Encoding.UTF8);
                    current = SenderList.Import(raw, out var found);
                    problems = found.Count > 0;
                    comments = CommentLines(raw);
                }
                if (problems) JobLedger.KeepBroken(_path);   // nie still verlieren, was sich nicht lesen ließ
                SenderList result = change(current);
                JobFiles.WriteAtomic(_path, comments + result.Export(), overwrite: true);   // Kommentare („#“) bleiben, oben in der Datei
            }
        }

        /// <summary>Die Kommentarzeilen („#“ am Anfang) der Datei, in der Reihenfolge, je mit Zeilenumbruch; sie gehen beim Umschreiben nicht verloren.</summary>
        static string CommentLines(string raw)
        {
            var sb = new StringBuilder();
            foreach (string line in raw.TrimStart('\uFEFF').Split(["\r\n", "\n", "\r"], StringSplitOptions.None))
            {
                string t = line.Trim();
                if (t.Length > 0 && t[0] == '#') sb.Append(t).Append(Environment.NewLine);
            }
            return sb.ToString();
        }


        SenderList Read(out bool problems)
        {
            SenderList list = SenderList.Import(File.ReadAllText(_path, Encoding.UTF8), out var found);
            problems = found.Count > 0;
            return list;
        }
    }
}
