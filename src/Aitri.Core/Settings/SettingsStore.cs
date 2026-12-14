using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aitri
{
    /// <summary>
    /// Liest und schreibt die Einstellungsdateien (JSON, eingerückt, Felder eingeschlossen, Enums als Text).
    /// Speichern ist atomar; ohne <see cref="SettingsPlace.CanSave"/> wird nie geschrieben.
    /// </summary>
    public sealed class SettingsStore
    {
        public const string SettingsFile = "settings.json", SessionFile = "session.json", KeysFile = "keys.json",
            FavoritesFile = "favorites.json", VisitsFile = "visits.json";

        /// <summary>Die zuletzt benutzten Suchen (<see cref="RecentSearches"/>), nur lokal.</summary>
        public const string SearchesFile = @"searches.json";

        static readonly JsonSerializerOptions Options = new()
        {
            WriteIndented = true,
            IncludeFields = true,
            Converters = { new JsonStringEnumConverter() },
        };

        /// <summary>So viele Sicherungen kaputter Fassungen je Datei ("…defekt.json", "…defekt-2.json" …) werden höchstens angelegt.</summary>
        const int MaxBrokenCopies = 1000;

        readonly SettingsPlace _place;
        // Laden auf dem UI-Thread, Speichern auf dem Thread des Speicherns: nur unter _lock
        readonly object _lock = new();
        readonly System.Collections.Generic.HashSet<string> _unreadable = new(StringComparer.OrdinalIgnoreCase);

        public SettingsStore(SettingsPlace place) { _place = place; }

        public SettingsPlace Place => _place;

        /// <summary>
        /// Dateien, die vorhanden, aber nicht lesbar waren (gesperrt, kein Zugriff) oder kaputt und nicht zu sichern. Load lieferte dafür
        /// Standardwerte; Save lässt sie in dieser Sitzung unangetastet. Eine Momentaufnahme (von jedem Thread aus lesbar).
        /// </summary>
        public System.Collections.Generic.IReadOnlyCollection<string> Unreadable
        {
            get { lock (_lock) return System.Linq.Enumerable.ToArray(_unreadable); }
        }

        void SetUnreadable(string file, bool unreadable)
        {
            lock (_lock)
            {
                if (unreadable) _unreadable.Add(file);
                else _unreadable.Remove(file);
            }
        }

        bool IsUnreadable(string file)
        {
            lock (_lock) return _unreadable.Contains(file);
        }

        string PathOf(string file) => Path.Combine(_place.Dir, file);

        /// <summary>
        /// Fehlende oder kaputte Datei → neues T. Eine kaputte Datei bleibt als "&lt;name&gt;.defekt.json" (bzw. "…defekt-2.json" …) erhalten
        /// (nur wenn gespeichert werden darf); lässt sie sich nicht sichern, gilt sie als nicht lesbar (<see cref="Unreadable"/>).
        /// </summary>
        public T Load<T>(string file) where T : new()
        {
            string? text = ReadText(file);
            if (text == null) return new T();
            try
            {
                return JsonSerializer.Deserialize<T>(text, Options) ?? throw new JsonException("null");
            }
            catch (JsonException)
            {
                KeepBroken(file);
                return new T();
            }
        }

        /// <summary>
        /// Liest frisch und ohne Nebenwirkung (keine Sicherung, kein Vermerk „nicht lesbar“): fehlt die Datei, ein neues T (true); ist sie
        /// gesperrt, nicht lesbar oder kaputt: false – dann darf, wer nur einen Teil ändern will, nichts schreiben.
        /// </summary>
        public bool TryLoad<T>(string file, out T value) where T : new()
        {
            value = new T();
            string path = PathOf(file);
            string text;
            try
            {
                if (!File.Exists(path)) return true;
                text = File.ReadAllText(path);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            try
            {
                if (JsonSerializer.Deserialize<T>(text, Options) is not { } v) return false;
                value = v;
                return true;
            }
            catch (JsonException) { return false; }
        }

        /// <summary>Speichert atomar: erst "&lt;name&gt;.tmp" im selben Ordner schreiben und leeren, dann über die Datei verschieben. Bei !CanSave still nichts.</summary>
        public void Save<T>(string file, T value) => WriteText(file, JsonSerializer.Serialize(value, Options));

        /// <summary>keys.json (nur die eigenen Änderungen); fehlend oder kaputt → Vorlage "commander".</summary>
        public KeyMap LoadKeys()
        {
            string? text = ReadText(KeysFile);
            if (text == null) return KeyMap.FromTemplate(KeyMapTemplates.Commander);
            try { return KeyMap.FromJson(text); }
            catch (JsonException)
            {
                KeepBroken(KeysFile);
                return KeyMap.FromTemplate(KeyMapTemplates.Commander);
            }
        }

        public void SaveKeys(KeyMap keys) => WriteText(KeysFile, keys.ToJson());

        string? ReadText(string file)
        {
            string path = PathOf(file);
            try
            {
                string? text = File.Exists(path) ? File.ReadAllText(path) : null;
                SetUnreadable(file, false);
                return text;
            }
            catch (IOException) { SetUnreadable(file, true); return null; }
            catch (UnauthorizedAccessException) { SetUnreadable(file, true); return null; }
        }

        void WriteText(string file, string text)
        {
            if (!_place.CanSave || IsUnreadable(file)) return;
            Directory.CreateDirectory(_place.Dir);
            string target = PathOf(file), tmp = target + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    using var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false));
                    w.Write(text);
                    w.Flush();
                    fs.Flush(true);
                }
                File.Move(tmp, target, overwrite: true);
            }
            catch
            {
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        /// <summary>
        /// Sichert eine kaputte Datei als "&lt;name&gt;.defekt.json", beim nächsten Mal "&lt;name&gt;.defekt-2.json" usw. – ältere Sicherungen
        /// bleiben. Gelingt das nicht, gilt die Datei als nicht lesbar: sie könnte das einzige Exemplar der Einstellungen sein, Save
        /// überschreibt sie in dieser Sitzung nicht.
        /// </summary>
        void KeepBroken(string file)
        {
            if (!_place.CanSave) return;
            string stem = Path.GetFileNameWithoutExtension(file);
            try
            {
                for (int n = 1; n <= MaxBrokenCopies; n++)
                {
                    string suffix = n == 1 ? ".defekt.json" : ".defekt-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".json";
                    string copy = Path.Combine(_place.Dir, stem + suffix);
                    if (File.Exists(copy) || Directory.Exists(copy)) continue;
                    try
                    {
                        File.Copy(PathOf(file), copy, overwrite: false);
                        return;
                    }
                    catch (IOException) when (File.Exists(copy)) { }   // eben entstanden (anderes Fenster): nächster Name
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            SetUnreadable(file, true);
        }
    }
}