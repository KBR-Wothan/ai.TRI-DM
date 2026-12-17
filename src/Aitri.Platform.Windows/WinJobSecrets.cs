using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Kennwort je Job und Windows-Benutzer: <c>&lt;dir&gt;\&lt;JobId ohne Bindestriche&gt;.&lt;Benutzerschlüssel&gt;.pass</c>, Base64 eines
    /// DPAPI-Blobs für den angemeldeten Benutzer mit eigener Entropie je Job (<c>ai.TRI job password:&lt;JobId&gt;</c>) – unter die Id eines
    /// anderen Jobs kopiert oder vom ArchiveManager geschrieben, ist die Datei nicht lesbar. Geschrieben wird atomar über eine Zwischendatei im
    /// selben Ordner. Das Kennwort erscheint in keiner Ausnahme.
    /// <para>Der Benutzerschlüssel (16 Hexzeichen aus SHA-256 der SID des angemeldeten Benutzers) trennt die Benutzer eines gemeinsamen
    /// (portablen) Einstellungsorts: Gibt ein zweiter Benutzer das Kennwort ein, entsteht seine eigene Datei, die des ersten bleibt unberührt
    /// (Schlussprüfung B-I2). Ein anderer Benutzer sieht darum „fehlt“, nicht „nicht lesbar“.</para>
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class WinJobSecrets : IJobSecrets
    {
        /// <summary>Größer ist keine Kennwortdatei; so etwas gilt als nicht lesbar (und wird nicht ganz eingelesen).</summary>
        const long MaxFileBytes = 64 * 1024;

        readonly string dir;
        readonly string user;

        /// <summary>Kennwörter des angemeldeten Windows-Benutzers in <paramref name="dir"/>.</summary>
        public WinJobSecrets(string dir) : this(dir, CurrentUserSid()) { }

        /// <summary>Nur für Tests: Kennwörter unter dem Schlüssel des Benutzers mit der Kennung <paramref name="userId"/> (sonst die SID).</summary>
        internal WinJobSecrets(string dir, string userId)
        {
            this.dir = dir ?? throw new ArgumentNullException(nameof(dir));
            if (string.IsNullOrEmpty(userId)) throw new ArgumentException(@"userId", nameof(userId));
            user = UserKey(userId);
        }

        static string CurrentUserSid()
        {
            using var me = WindowsIdentity.GetCurrent();
            return me.User?.Value ?? me.Name;
        }

        /// <summary>Der Benutzerschlüssel im Dateinamen: stabil je Benutzer, ohne die SID selbst zu nennen.</summary>
        internal static string UserKey(string userId) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(@"ai.TRI user:" + userId.ToUpperInvariant()))).Substring(0, 16).ToLowerInvariant();

        string Prefix(Guid jobId) => jobId.ToString("N") + @".";

        string FileOf(Guid jobId) => Path.Combine(dir, Prefix(jobId) + user + @".pass");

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

        /// <summary>
        /// Entfernt die Kennwortdatei dieses Benutzers und liegen gebliebene Zwischendateien (abgebrochenes Schreiben). Der Job ist dann für
        /// alle gelöscht (bzw. eben neu angelegt): Die Dateien anderer Benutzer zu diesem Job gehen nach Möglichkeit mit; scheitert das (Rechte),
        /// bleiben sie liegen, ohne Fehler – sie sind ohne den Job und ohne die Anmeldung ihres Benutzers wertlos.
        /// </summary>
        public void Delete(Guid jobId)
        {
            string file = FileOf(jobId);
            try
            {
                File.Delete(file);   // fehlt die Datei: nichts
                foreach (string tmp in Directory.EnumerateFiles(dir, Path.GetFileName(file) + @".*.tmp"))
                    File.Delete(tmp);
            }
            catch (DirectoryNotFoundException) { return; }   // fehlt der Ordner: nichts
            catch (UnauthorizedAccessException ex) { throw new IOException(ex.Message, ex); }
            try
            {
                foreach (string other in Directory.EnumerateFiles(dir, Prefix(jobId) + @"*"))
                {
                    try { File.Delete(other); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Datei eines anderen Benutzers: bleibt */ }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Ordner nicht aufzählbar: die eigene ist weg */ }
        }
    }
}
