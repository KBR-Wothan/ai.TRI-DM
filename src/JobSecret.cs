using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ToxArchiv
{
    /// <summary>Das Kennwort der verschlüsselten Sicherung je Auftrag: <c>&lt;DataDir&gt;\kennwort\&lt;Auftrag&gt;.pass</c>, mit DPAPI
    /// für den Benutzer geschützt (wie rclone.pass). Es steht nie in jobs.json; restic bekommt es nur über die Umgebung
    /// seines Kindprozesses.</summary>
    public static class JobSecret
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CSS ArchiveManager restic");
        const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // ohne I, O, 0, 1: gut lesbar und abzuschreiben
        const int Groups = 6, GroupLength = 5;                         // 30 Zeichen zu je 5 Bit = 150 Bit
        const int MinLength = 12;

        static string Dir { get { return Path.Combine(BackupPaths.DataDir, "kennwort"); } }
        static string FileOf(string jobId) { return Path.Combine(Dir, jobId + ".pass"); }

        /// <summary>Das Kennwort des Auftrags; null, wenn die Datei fehlt oder sich nicht entschlüsseln lässt (kein Base64,
        /// DPAPI lehnt ab: anderer Benutzer oder Rechner). Ein Lesefehler (Datei gesperrt, Zugriff verweigert …) geht als
        /// Ausnahme an den Aufrufer: Er ist kein Verlust.</summary>
        public static string Read(string jobId)
        {
            string f = FileOf(jobId);
            if (!File.Exists(f)) return null;
            string text;
            try { text = File.ReadAllText(f); }
            catch (FileNotFoundException) { return null; }       // eben entfernt: fehlt
            catch (DirectoryNotFoundException) { return null; }
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text.Trim()), Entropy, DataProtectionScope.CurrentUser));
            }
            catch (CryptographicException) { return null; }
            catch (FormatException) { return null; }
        }

        /// <summary>Es gibt eine Kennwortdatei, aber sie lässt sich nicht entschlüsseln (anderer Benutzer oder Rechner,
        /// beschädigt). Fehlt die Datei, ist das noch nicht „verloren“. Lesefehler wie bei <see cref="Read"/>.</summary>
        public static bool Lost(string jobId)
        {
            return File.Exists(FileOf(jobId)) && Read(jobId) == null;
        }

        /// <summary>Legt das Kennwort ab (ersetzt ein vorhandenes), atomar über eine Zwischendatei im selben Ordner.</summary>
        public static void Write(string jobId, string password)
        {
            if (string.IsNullOrEmpty(password)) throw new ArgumentException("Kennwort fehlt", "password");
            string f = FileOf(jobId);
            Directory.CreateDirectory(Dir);
            string enc = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), Entropy, DataProtectionScope.CurrentUser));
            string tmp = f + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, enc, new UTF8Encoding(false));
                File.Move(tmp, f, true);
            }
            catch (Exception)
            {
                try { File.Delete(tmp); } catch (Exception) { /* Zwischendatei bleibt liegen; der eigentliche Fehler zählt */ }
                throw;
            }
        }

        /// <summary>Wann die Kennwortdatei des Auftrags zuletzt geschrieben wurde (UTC); null, wenn es keine gibt.</summary>
        public static DateTime? WrittenUtc(string jobId)
        {
            string f = FileOf(jobId);
            if (!File.Exists(f)) return null;
            return File.GetLastWriteTimeUtc(f);
        }

        /// <summary>Entfernt die Kennwortdatei des Auftrags (fehlt sie, geschieht nichts).</summary>
        public static void Delete(string jobId)
        {
            try { File.Delete(FileOf(jobId)); }
            catch (DirectoryNotFoundException) { }   // Ordner „kennwort“ gibt es noch nicht: nichts zu entfernen
        }

        /// <summary>Ein neues Kennwort: 6 Gruppen zu 5 Zeichen aus einem Alphabet ohne leicht zu verwechselnde Zeichen, mit
        /// „-“ verbunden (150 Bit), aus dem Zufallsgenerator des Systems.</summary>
        public static string Generate()
        {
            var sb = new StringBuilder();
            for (int g = 0; g < Groups; g++)
            {
                if (g > 0) sb.Append('-');
                for (int i = 0; i < GroupLength; i++) sb.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
            }
            return sb.ToString();
        }

        /// <summary>Prüft ein eingegebenes Kennwort: Text, was nicht stimmt, sonst null. Verlangt mindestens 12 Zeichen, kein
        /// Leerraum am Anfang oder Ende (er fiele beim Abtippen nicht auf), keine Steuerzeichen und nur druckbares ASCII (Umlaute
        /// ließen sich an der Konsole von restic nicht sicher eintippen; siehe "Abweichungen" im Plan). Gespeichert und gelesen
        /// wird weiter jedes Kennwort (<see cref="Write"/>/<see cref="Read"/>), damit sich eine vorhandene Sicherung verbinden lässt.</summary>
        public static string EntryError(string password)
        {
            if (password == null || password.Length < MinLength)
                return L.F("Das Kennwort muss mindestens {0} Zeichen lang sein.", MinLength);
            if (char.IsWhiteSpace(password[0]) || char.IsWhiteSpace(password[password.Length - 1]))
                return L.T("Das Kennwort darf nicht mit einem Leerzeichen beginnen oder enden.");
            foreach (char c in password)
                if (char.IsControl(c)) return L.T("Das Kennwort darf keine Steuerzeichen enthalten.");
            foreach (char c in password)
                if (c > (char)0x7E)
                    return L.T("Bitte nur Buchstaben ohne Umlaute, Ziffern und gängige Satzzeichen verwenden – sonst lässt sich das Kennwort im Notfall nicht sicher eintippen.");
            return null;
        }

        /// <summary>Legt beim Speichern des Auftrags ab, was der Assistent vorbereitet hat: das neue Kennwort und je Ziel die
        /// Repository-Kennung mit ihrer Marke (ohne Marke die des Auftrags); danach sind die Felder leer. Eine Marke ohne
        /// Kennung bleibt unbeachtet. Das Kennwort nur, wenn der Auftrag jetzt ein verschlüsseltes Ziel hat (eines, das vor dem
        /// Speichern wieder entfernt wurde, hinterlässt keine Kennwortdatei). Hat ein verschlüsseltes Ziel schon eine gemerkte
        /// Sicherung (TargetSetup.HasBoundEncrypted), ersetzt ein vorgemerktes Kennwort nie ein anderes oder fehlendes
        /// abgelegtes – die vorhandene Sicherung bliebe sonst ausgesperrt: InvalidOperationException, nichts geschrieben.</summary>
        public static void ApplyPending(BackupJob job)
        {
            if (!string.IsNullOrEmpty(job.PendingPassword))
            {
                if (job.HasEncrypted && Read(job.Id) != job.PendingPassword)
                {
                    if (TargetSetup.HasBoundEncrypted(job))
                        throw new InvalidOperationException(L.T("Ein Ziel dieses Auftrags hat schon eine Sicherung mit dem bisherigen Kennwort; ein neues Kennwort wird darum nicht abgelegt. Bitte zuerst „Kennwort eingeben …“ wählen."));
                    Write(job.Id, job.PendingPassword);
                }
                job.PendingPassword = null;
            }
            foreach (var t in job.Targets)
            {
                if (string.IsNullOrEmpty(t.PendingRepoId)) continue;
                ResticRepo.WriteBinding(job.Id, t.Id, new RepoBinding
                {
                    RepoId = t.PendingRepoId,
                    Tag = string.IsNullOrEmpty(t.PendingTag) ? ResticRepo.DefaultTag(job) : t.PendingTag
                });
                t.PendingRepoId = null;
                t.PendingTag = null;
            }
        }
    }
}
