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

        static readonly JsonSerializerOptions Options = new()
        {
            WriteIndented = true,
            IncludeFields = true,
            Converters = { new JsonStringEnumConverter() },
        };

        readonly SettingsPlace _place;
        readonly System.Collections.Generic.HashSet<string> _unreadable = new(StringComparer.OrdinalIgnoreCase);

        public SettingsStore(SettingsPlace place) { _place = place; }

        public SettingsPlace Place => _place;

        /// <summary>Dateien, die vorhanden, aber nicht lesbar waren (gesperrt, kein Zugriff). Load lieferte dafür Standardwerte; Save lässt sie in dieser Sitzung unangetastet.</summary>
        public System.Collections.Generic.IReadOnlyCollection<string> Unreadable => _unreadable;

        string PathOf(string file) => Path.Combine(_place.Dir, file);

        /// <summary>Fehlende oder kaputte Datei → neues T. Eine kaputte Datei bleibt als "&lt;name&gt;.defekt.json" erhalten (nur wenn gespeichert werden darf).</summary>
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
                _unreadable.Remove(file);
                return text;
            }
            catch (IOException) { _unreadable.Add(file); return null; }
            catch (UnauthorizedAccessException) { _unreadable.Add(file); return null; }
        }

        void WriteText(string file, string text)
        {
            if (!_place.CanSave || _unreadable.Contains(file)) return;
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

        void KeepBroken(string file)
        {
            if (!_place.CanSave) return;
            try { File.Copy(PathOf(file), Path.Combine(_place.Dir, Path.GetFileNameWithoutExtension(file) + ".defekt.json"), overwrite: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}