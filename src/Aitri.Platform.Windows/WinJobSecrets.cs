using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Kennwort je Job unter Windows: <c>&lt;dir&gt;\&lt;JobId ohne Bindestriche&gt;.pass</c>, Base64 eines DPAPI-Blobs für den angemeldeten
    /// Benutzer mit eigener Entropie je Job (<c>ai.TRI job password:&lt;JobId&gt;</c>) – unter die Id eines anderen Jobs kopiert oder vom
    /// ArchiveManager geschrieben, ist die Datei nicht lesbar. Geschrieben wird atomar über eine Zwischendatei im selben Ordner. Das Kennwort
    /// erscheint in keiner Ausnahme.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class WinJobSecrets(string dir) : IJobSecrets
    {
        /// <summary>Größer ist keine Kennwortdatei; so etwas gilt als nicht lesbar (und wird nicht ganz eingelesen).</summary>
        const long MaxFileBytes = 64 * 1024;

        string FileOf(Guid jobId) => Path.Combine(dir, jobId.ToString("N") + @".pass");

        static byte[] Entropy(Guid jobId) => Encoding.UTF8.GetBytes(@"ai.TRI job password:" + jobId.ToString("N"));

        public JobSecret Read(Guid jobId)
        {
            string file = FileOf(jobId);
            byte[] raw;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length > MaxFileBytes) return new JobSecret(SecretState.Unreadable, null);
                raw = new byte[fs.Length];
                fs.ReadExactly(raw);
            }
            catch (FileNotFoundException) { return new JobSecret(SecretState.Missing, null); }
            catch (DirectoryNotFoundException) { return new JobSecret(SecretState.Missing, null); }
            catch (UnauthorizedAccessException ex) { throw new IOException(ex.Message, ex); }   // Vertrag: Lesefehler = IOException
            try
            {
                byte[] blob = Convert.FromBase64String(Encoding.ASCII.GetString(raw).Trim());
                if (blob.Length == 0) return new JobSecret(SecretState.Unreadable, null);
                byte[] plain = ProtectedData.Unprotect(blob, Entropy(jobId), DataProtectionScope.CurrentUser);
                // leer entschlüsselt: kein Kennwort, sondern eine beschädigte Datei – nie ein leeres Kennwort an restic
                if (plain.Length == 0) return new JobSecret(SecretState.Unreadable, null);
                try { return new JobSecret(SecretState.Ok, Encoding.UTF8.GetString(plain)); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException) { return new JobSecret(SecretState.Unreadable, null); }
        }

        public void Write(Guid jobId, string password)
        {
            if (string.IsNullOrEmpty(password)) throw new ArgumentException(@"password", nameof(password));
            string file = FileOf(jobId);
            byte[] plain = Encoding.UTF8.GetBytes(password);
            string text;
            try { text = Convert.ToBase64String(ProtectedData.Protect(plain, Entropy(jobId), DataProtectionScope.CurrentUser)); }
            catch (CryptographicException ex) { throw new IOException(ex.Message, ex); }
            finally { CryptographicOperations.ZeroMemory(plain); }
            string tmp = file + @"." + Guid.NewGuid().ToString("N") + @".tmp";
            try
            {
                Directory.CreateDirectory(dir);
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] b = new UTF8Encoding(false).GetBytes(text);
                    fs.Write(b, 0, b.Length);
                    fs.Flush(true);   // erst auf dem Datenträger, dann an ihren Platz (Stromausfall: alte oder neue Datei, nie eine leere)
                }
                File.Move(tmp, file, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* der eigentliche Fehler zählt */ }
                if (ex is UnauthorizedAccessException) throw new IOException(ex.Message, ex);
                throw;
            }
        }

        /// <summary>Entfernt die Kennwortdatei und liegen gebliebene Zwischendateien dieses Jobs (abgebrochenes Schreiben).</summary>
        public void Delete(Guid jobId)
        {
            string file = FileOf(jobId);
            try
            {
                File.Delete(file);   // fehlt die Datei: nichts
                foreach (string tmp in Directory.EnumerateFiles(dir, Path.GetFileName(file) + @".*.tmp"))
                    File.Delete(tmp);
            }
            catch (DirectoryNotFoundException) { }   // fehlt der Ordner: nichts
            catch (UnauthorizedAccessException ex) { throw new IOException(ex.Message, ex); }
        }
    }
}
