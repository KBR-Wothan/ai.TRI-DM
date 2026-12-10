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
    /// Rückgängig-Verlauf als JSON-Lines-Datei undo.jsonl im Einstellungsordner. Mehrere Prozesse dürfen gleichzeitig
    /// schreiben (Sperrdatei undo.jsonl.lock); gelesen wird ebenfalls unter der Sperre.
    /// </summary>
    public sealed class UndoJournal
    {
        public const int CompactAt = 1000;
        public const int KeepAfterCompact = 200;
        static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);
        static readonly UTF8Encoding Utf8 = new(false);
        static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

        readonly string _path;

        public UndoJournal(string dir) => _path = Path.Combine(dir, "undo.jsonl");

        public void Append(UndoAction a)
        {
            if (a.Steps == null || a.Steps.Count == 0) return;
            string line = JsonSerializer.Serialize(a, Json);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (FileLock.Acquire(_path, LockTimeout))
            {
                Compact();
                WriteLine(line);
            }
        }

        public void MarkUndone(Guid id)
        {
            string line = JsonSerializer.Serialize(new Dictionary<string, string> { ["undone"] = id.ToString() });
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (FileLock.Acquire(_path, LockTimeout))
                WriteLine(line);
        }

        /// <summary>Neueste zuerst; liest bei jedem Aufruf neu von der Platte.</summary>
        public IReadOnlyList<(UndoAction Action, bool Undone)> Recent(int max = 100)
        {
            var actions = new List<UndoAction>();
            var undone = new HashSet<Guid>();
            if (!Directory.Exists(Path.GetDirectoryName(_path)!)) return Array.Empty<(UndoAction, bool)>();
            string[] lines;
            using (FileLock.Acquire(_path, LockTimeout))
                lines = ReadLines();
            foreach (string l in lines)
            {
                var p = Parse(l);
                if (p.Action != null) actions.Add(p.Action);
                else if (p.UndoneId is Guid g) undone.Add(g);
            }
            var result = new List<(UndoAction, bool)>();
            for (int i = actions.Count - 1; i >= 0 && result.Count < max; i--)
                result.Add((actions[i], undone.Contains(actions[i].Id)));
            return result;
        }

        public UndoAction? LatestOpen()
        {
            foreach (var (a, u) in Recent(int.MaxValue))
                if (!u) return a;
            return null;
        }

        string[] ReadLines() => File.Exists(_path) ? File.ReadAllLines(_path, Utf8) : Array.Empty<string>();

        void WriteLine(string line)
        {
            using var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read);
            byte[] b = Utf8.GetBytes(line + "\n");
            fs.Write(b, 0, b.Length);
            fs.Flush(true);
        }

        /// <summary>Unter der Sperre: ab CompactAt Zeilen auf die letzten KeepAfterCompact Aktionen kürzen (.tmp + Ersetzen).</summary>
        void Compact()
        {
            string[] lines = ReadLines();
            if (lines.Length < CompactAt) return;
            int seen = 0, cut = 0;
            for (int i = lines.Length - 1; i >= 0; i--)
                if (Parse(lines[i]).Action != null && ++seen == KeepAfterCompact) { cut = i; break; }
            if (seen < KeepAfterCompact) return;   // zu wenige lesbare Aktionen: nichts löschen
            string tmp = _path + ".tmp";
            File.WriteAllLines(tmp, lines.Skip(cut), Utf8);
            File.Move(tmp, _path, true);
        }

        static (UndoAction? Action, Guid? UndoneId) Parse(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return (null, null);
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return (null, null);
                if (root.TryGetProperty("undone", out var u))
                    return Guid.TryParse(u.GetString(), out var g) ? (null, g) : (null, null);
                var a = root.Deserialize<UndoAction>(Json);
                if (a == null || a.Id == Guid.Empty || a.Steps == null || a.Steps.Count == 0) return (null, null);
                return (a, null);
            }
            catch (Exception e) when (e is JsonException || e is InvalidOperationException || e is FormatException)
            {
                return (null, null);
            }
        }
    }
}
