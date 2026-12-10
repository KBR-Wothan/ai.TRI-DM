using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Geschützte Werte in <see cref="FileName"/> im Einstellungsort: ein JSON-Objekt Name → Wert, jeder Wert mit DPAPI für den
    /// angemeldeten Benutzer verschlüsselt (Base64) und an seinen Namen gebunden (unter einen anderen Namen kopiert, ist er nicht lesbar).
    /// Nur dieser Benutzer kann die Werte lesen; Einträge, die er nicht lesen kann (anderer Benutzer, kaputt), bleiben beim Speichern
    /// unangetastet. Gelesen wird bei jedem Zugriff ohne Sperre (ein anderer Prozess kann geschrieben haben; ersetzt wird die Datei nur
    /// als Ganzes). Speichern liest, ändert und schreibt vollständig unter der Sperre <c>secrets.dat.lock</c> (<see cref="FileLock"/>),
    /// atomar über eine eigene ".tmp"-Datei. Eine kaputte Datei wird vorher als <c>secrets.dat.defekt-&lt;Zeitstempel&gt;</c> gesichert.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class WinSecretStore(string settingsDir) : ISecretStore
    {
        public const string FileName = "secrets.dat";

        static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(2);
        /// <summary>Größer ist keine echte Schlüsseldatei; so etwas gilt als kaputt (und wird gesichert, nicht eingelesen).</summary>
        const long MaxFileBytes = 1024 * 1024;
        const int MaxBrokenCopies = 1000;

        readonly string _file = Path.Combine(settingsDir, FileName);
        readonly object _lock = new();

        public string? Get(string name)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            Dictionary<string, JsonElement>? all;
            try { all = Read().All; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
            if (all == null || !all.TryGetValue(name, out JsonElement e) || e.ValueKind != JsonValueKind.String) return null;
            try
            {
                byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(e.GetString()!), Entropy(name), DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException) { return null; }
        }

        public void Set(string name, string? value)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            lock (_lock)
            {
                if (!Directory.Exists(settingsDir))
                {
                    if (value == null) return;   // nichts zu löschen – und nichts anlegen
                    try { Directory.CreateDirectory(settingsDir); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw ToFsException(ex); }
                }
                IDisposable held;
                try { held = FileLock.Acquire(_file, LockTimeout); }
                catch (IOException ex) { throw new FsException(FsError.InUse, _file, ex.Message); }
                using (held)
                {
                    (Dictionary<string, JsonElement>? All, bool Broken) read;
                    // nicht lesbar (gesperrt, kein Zugriff): nicht überschreiben, sonst gingen die übrigen Werte verloren
                    try { read = Read(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw ToFsException(ex); }
                    var all = read.All ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                    if (value == null)
                    {
                        if (!all.Remove(name)) return;
                    }
                    else
                    {
                        byte[] blob;
                        try { blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy(name), DataProtectionScope.CurrentUser); }
                        catch (CryptographicException) { throw new FsException(FsError.Other, _file, L.T("Der Wert ließ sich nicht geschützt speichern")); }
                        all[name] = JsonSerializer.SerializeToElement(Convert.ToBase64String(blob));
                    }
                    if (read.Broken) KeepBroken();   // nie stillschweigend ersetzen
                    Write(all);
                }
            }
        }

        static byte[] Entropy(string name) => Encoding.UTF8.GetBytes("ai.TRI:" + name);

        /// <summary>
        /// Einträge der Datei. Fehlt sie: (null, false). Kein JSON-Objekt oder unsinnig groß: (null, true). Nicht lesbar (gesperrt,
        /// kein Zugriff): Ausnahme. Geöffnet wird so, dass ein gleichzeitiges Ersetzen durch einen Schreiber nicht scheitert.
        /// </summary>
        (Dictionary<string, JsonElement>? All, bool Broken) Read()
        {
            byte[] data;
            try
            {
                using var fs = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > MaxFileBytes) return (null, true);
                data = new byte[fs.Length];
                fs.ReadExactly(data);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return (null, false); }
            try
            {
                using var doc = JsonDocument.Parse(data);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, true);
                var all = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (JsonProperty p in doc.RootElement.EnumerateObject()) all[p.Name] = p.Value.Clone();
                return (all, false);
            }
            catch (JsonException) { return (null, true); }
        }

        /// <summary>
        /// Sichert die kaputte Datei als "secrets.dat.defekt-&lt;Zeitstempel&gt;" (gleiche Sekunde: "…-2", "…-3" …), ältere Sicherungen
        /// bleiben. Gelingt das nicht, wird nicht gespeichert (<see cref="FsException"/>): sie könnte das einzige Exemplar der Werte sein.
        /// </summary>
        void KeepBroken()
        {
            string stem = _file + ".defekt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            for (int n = 1; n <= MaxBrokenCopies; n++)
            {
                string copy = n == 1 ? stem : stem + "-" + n.ToString(CultureInfo.InvariantCulture);
                if (File.Exists(copy) || Directory.Exists(copy)) continue;
                try
                {
                    File.Copy(_file, copy, overwrite: false);
                    return;
                }
                catch (IOException) when (File.Exists(copy)) { }   // eben entstanden: nächster Name
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw ToFsException(ex); }
            }
            throw new FsException(FsError.AlreadyExists, _file, WinErrors.Message(183));
        }

        void Write(Dictionary<string, JsonElement> all)
        {
            string tmp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";   // eigener Name: kein zweiter Schreiber trifft ihn
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true }))
                    {
                        w.WriteStartObject();
                        foreach (KeyValuePair<string, JsonElement> p in all)
                        {
                            w.WritePropertyName(p.Key);
                            p.Value.WriteTo(w);
                        }
                        w.WriteEndObject();
                    }
                    fs.Flush(true);
                }
                File.Move(tmp, _file, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { File.Delete(tmp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                throw ToFsException(ex);
            }
        }

        FsException ToFsException(Exception ex)
        {
            if (ex is FsException fe) return fe;
            if (ex is UnauthorizedAccessException) return WinErrors.Make(5, _file);
            int w = ShellNative.Win32From(ex.HResult);
            return w != 0 ? WinErrors.Make(w, _file) : new FsException(FsError.Other, _file, L.T("Der Wert ließ sich nicht geschützt speichern"));
        }
    }
}
