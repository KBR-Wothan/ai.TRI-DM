using System;
using System.Collections.Generic;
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
    /// unangetastet. Gelesen wird bei jedem Zugriff (ein anderer Prozess kann geschrieben haben), geschrieben atomar (".tmp", dann ersetzen).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class WinSecretStore(string settingsDir) : ISecretStore
    {
        public const string FileName = "secrets.dat";

        readonly string _file = Path.Combine(settingsDir, FileName);
        readonly object _lock = new();

        public string? Get(string name)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            lock (_lock)
            {
                Dictionary<string, JsonElement>? all;
                try { all = Read(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
                if (all == null || !all.TryGetValue(name, out JsonElement e) || e.ValueKind != JsonValueKind.String) return null;
                try
                {
                    byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(e.GetString()!), Entropy(name), DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(plain);
                }
                catch (Exception ex) when (ex is FormatException or CryptographicException) { return null; }
            }
        }

        public void Set(string name, string? value)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            lock (_lock)
            {
                Dictionary<string, JsonElement> all;
                // nicht lesbar (gesperrt, kein Zugriff): nicht überschreiben, sonst gingen die übrigen Werte verloren
                try { all = Read() ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw ToFsException(ex); }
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
                Write(all);
            }
        }

        static byte[] Entropy(string name) => Encoding.UTF8.GetBytes("ai.TRI:" + name);

        /// <summary>Einträge der Datei; null, wenn sie fehlt oder kein JSON-Objekt ist. Nicht lesbar (gesperrt, kein Zugriff): Ausnahme.</summary>
        Dictionary<string, JsonElement>? Read()
        {
            byte[] data;
            try { data = File.ReadAllBytes(_file); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
            try
            {
                using var doc = JsonDocument.Parse(data);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                var all = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (JsonProperty p in doc.RootElement.EnumerateObject()) all[p.Name] = p.Value.Clone();
                return all;
            }
            catch (JsonException) { return null; }
        }

        void Write(Dictionary<string, JsonElement> all)
        {
            string tmp = _file + ".tmp";
            try
            {
                Directory.CreateDirectory(settingsDir);
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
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
