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
    /// schreiben (Sperrdatei undo.jsonl.lock); gelesen wird ebenfalls unter der Sperre. Zeilenarten: eine Aktion, <c>{"undone":"&lt;Id&gt;"}</c>
    /// (als Ganzes zurückgenommen) und <c>{"undoneSteps":"&lt;Id&gt;","indexes":[…]}</c> (einzelne Schritte zurückgenommen, seit Stand 3
    /// mit „stamps“: neue Stempel offener Ordner-Schritte, <see cref="UndoStepStamp"/>); kaputte Zeilen werden übersprungen, nie gelöscht.
    /// </summary>
    public sealed class UndoJournal
    {
        public const int CompactAt = 1000;
        public const int KeepAfterCompact = 200;
        static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(2);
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

        /// <summary>
        /// Vermerkt Schritte einer Aktion als zurückgenommen (eine Rücknahme gelang nur teilweise): eigene Zeile
        /// <c>{"undoneSteps":"&lt;Id&gt;","indexes":[…]}</c> unter derselben Sperre. Die Aktion bleibt offen und trägt die Schritte in
        /// <see cref="UndoAction.UndoneSteps"/>; sind alle Schritte vermerkt, gilt sie als zurückgenommen. Nichts zu vermerken: nichts geschrieben.
        /// </summary>
        public void MarkStepsUndone(Guid id, IEnumerable<int> indexes) => MarkStepsUndone(id, indexes, null);

        /// <summary>
        /// Wie <see cref="MarkStepsUndone(Guid, IEnumerable{int})"/>, dazu neue Stempel und Zusammenfassungen offener Ordner-Schritte
        /// (<paramref name="stamps"/>, in derselben Zeile als <c>"stamps":[{"index":n,"stamp":{…},"tree":{…}}]</c> – eine Zeile, also ganz oder
        /// gar nicht): aus diesen Ordnern wurde schon etwas zurückgeholt, ein neuer Versuch prüft gegen ihren jetzigen Stand. Jede Instanz liest
        /// sie (<see cref="Recent"/>); ältere Fassungen des Programms übergehen das Feld und lehnen solche Ordner dann als „seither verändert“ ab.
        /// </summary>
        public void MarkStepsUndone(Guid id, IEnumerable<int> indexes, IReadOnlyList<UndoStepStamp>? stamps)
        {
            int[] list = indexes.Where(i => i >= 0).Distinct().OrderBy(i => i).ToArray();
            if (list.Length == 0) return;
            UndoStepStamp[]? fresh = stamps?.Where(s => s != null && s.Index >= 0 && (s.Stamp != null || s.Tree != null)).ToArray();
            string line = JsonSerializer.Serialize(new StepsLine(id.ToString(), list, fresh is { Length: > 0 } ? fresh : null));
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (FileLock.Acquire(_path, LockTimeout))
                WriteLine(line);
        }

        sealed record StepsLine(
            [property: JsonPropertyName(@"undoneSteps")] string Id,
            [property: JsonPropertyName(@"indexes")] int[] Indexes,
            [property: JsonPropertyName(@"stamps"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UndoStepStamp[]? Stamps);

        /// <summary>
        /// Neueste zuerst; liest bei jedem Aufruf neu von der Platte. Undone: als Ganzes zurückgenommen oder alle Schritte einzeln vermerkt;
        /// einzeln vermerkte Schritte stehen in <see cref="UndoAction.UndoneSteps"/> (Nummern außerhalb der Schritte zählen nicht). Neue Stempel
        /// aus Zeilen „undoneSteps“ (<see cref="UndoStepStamp"/>, die jüngste je Schritt gilt) ersetzen Stempel bzw. Zusammenfassung des Schritts –
        /// nur bei Ordner-Schritten und nur durch einen Ordner-Stempel.
        /// </summary>
        public IReadOnlyList<(UndoAction Action, bool Undone)> Recent(int max = 100)
        {
            var actions = new List<UndoAction>();
            var undone = new HashSet<Guid>();
            var steps = new Dictionary<Guid, SortedSet<int>>();
            var stamps = new Dictionary<Guid, Dictionary<int, UndoStepStamp>>();
            if (!Directory.Exists(Path.GetDirectoryName(_path)!)) return Array.Empty<(UndoAction, bool)>();
            string[] lines;
            using (FileLock.Acquire(_path, LockTimeout))
                lines = ReadLines();
            foreach (string l in lines)
            {
                var p = Parse(l);
                if (p.Action != null) actions.Add(p.Action);
                else if (p.UndoneId is Guid g) undone.Add(g);
                else if (p.Steps is { } s)
                {
                    if (!steps.TryGetValue(s.Id, out var set)) steps[s.Id] = set = new SortedSet<int>();
                    set.UnionWith(s.Indexes);
                    if (s.Stamps.Length == 0) continue;
                    if (!stamps.TryGetValue(s.Id, out var byStep)) stamps[s.Id] = byStep = new Dictionary<int, UndoStepStamp>();
                    foreach (UndoStepStamp st in s.Stamps)
                        byStep[st.Index] = byStep.TryGetValue(st.Index, out var old) ? new UndoStepStamp(st.Index, st.Stamp ?? old.Stamp, st.Tree ?? old.Tree) : st;
                }
            }
            var result = new List<(UndoAction, bool)>();
            for (int i = actions.Count - 1; i >= 0 && result.Count < max; i--)
            {
                UndoAction a = actions[i];
                int[] done = steps.TryGetValue(a.Id, out var set) ? set.Where(n => n < a.Steps.Count).ToArray() : Array.Empty<int>();
                if (stamps.TryGetValue(a.Id, out var byStep)) a = Restamped(a, byStep.Values);
                if (done.Length > 0) a = a with { UndoneSteps = done };
                result.Add((a, undone.Contains(a.Id) || done.Length == a.Steps.Count));
            }
            return result;
        }

        /// <summary>Die Aktion mit den neuen Stempeln ihrer Ordner-Schritte (andere Schritte und Ordner-Stempel für Dateien bleiben unbeachtet).</summary>
        static UndoAction Restamped(UndoAction a, IEnumerable<UndoStepStamp> stamps)
        {
            UndoStep[] list = a.Steps.ToArray();
            foreach (UndoStepStamp st in stamps)
            {
                if (st.Index >= list.Length) continue;
                UndoStep s = list[st.Index];
                if (s.Stamp is not { IsDir: true } || s.Kind is not (UndoStepKind.Copied or UndoStepKind.Created or UndoStepKind.Moved)) continue;
                if (st.Stamp is { IsDir: false }) continue;
                list[st.Index] = s with { Stamp = st.Stamp ?? s.Stamp, Tree = st.Tree ?? s.Tree };
            }
            return a with { Steps = list };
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
            using var fs = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            bool needBreak = false;
            if (fs.Length > 0)
            {
                fs.Seek(-1, SeekOrigin.End);
                needBreak = fs.ReadByte() != '\n';   // abgeschnittene letzte Zeile: erst abschließen
            }
            fs.Seek(0, SeekOrigin.End);
            byte[] b = Utf8.GetBytes((needBreak ? "\n" : "") + line + "\n");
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
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] b = Utf8.GetBytes(string.Concat(lines.Skip(cut).Select(l => l + "\n")));
                fs.Write(b, 0, b.Length);
                fs.Flush(true);
            }
            File.Move(tmp, _path, true);
        }

        static bool StepValid(UndoStep? s) => s != null && s.Kind switch
        {
            UndoStepKind.Renamed or UndoStepKind.Moved => !string.IsNullOrEmpty(s.From) && !string.IsNullOrEmpty(s.To),
            UndoStepKind.Copied or UndoStepKind.Created => !string.IsNullOrEmpty(s.To),
            UndoStepKind.Recycled => !string.IsNullOrEmpty(s.From),
            _ => false
        };

        /// <summary>Eine Zeile: eine Aktion, „als Ganzes zurückgenommen“ oder „diese Schritte zurückgenommen“; alles andere (kaputt) leer.</summary>
        static (UndoAction? Action, Guid? UndoneId, (Guid Id, int[] Indexes, UndoStepStamp[] Stamps)? Steps) Parse(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return default;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return default;
                if (root.TryGetProperty("undone", out var u))
                    return Guid.TryParse(u.GetString(), out var g) ? (null, g, null) : default;
                if (root.TryGetProperty(@"undoneSteps", out var us))
                    return ParseSteps(root, us) is { } s ? (null, null, s) : default;
                var a = root.Deserialize<UndoAction>(Json);
                if (a == null || a.Id == Guid.Empty || a.Steps == null || a.Steps.Count == 0 || !a.Steps.All(StepValid)) return default;
                return (a, null, null);
            }
            catch (Exception e) when (e is JsonException || e is InvalidOperationException || e is FormatException)
            {
                return default;
            }
        }

        /// <summary>
        /// „undoneSteps“ mit gültiger Kennung und einer Liste nicht negativer ganzer Zahlen; sonst null (die Zeile zählt nicht). Dazu die neuen
        /// Stempel („stamps“, fehlt in Zeilen von Stand 2): was davon nicht lesbar ist, zählt nicht – die erledigten Schritte der Zeile schon.
        /// </summary>
        static (Guid Id, int[] Indexes, UndoStepStamp[] Stamps)? ParseSteps(JsonElement root, JsonElement id)
        {
            if (id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out Guid g)) return null;
            if (!root.TryGetProperty(@"indexes", out var ix) || ix.ValueKind != JsonValueKind.Array) return null;
            var list = new List<int>();
            foreach (JsonElement e in ix.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt32(out int n) || n < 0) return null;
                list.Add(n);
            }
            var stamps = new List<UndoStepStamp>();
            if (root.TryGetProperty(@"stamps", out var st) && st.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement e in st.EnumerateArray())
                    if (ParseStamp(e) is { } s) stamps.Add(s);
            }
            return (g, list.ToArray(), stamps.ToArray());
        }

        /// <summary>Ein Eintrag aus „stamps“: Nummer (nicht negativ) und mindestens Stempel oder Zusammenfassung; sonst null.</summary>
        static UndoStepStamp? ParseStamp(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) return null;
            if (!e.TryGetProperty(@"index", out var ix) || ix.ValueKind != JsonValueKind.Number || !ix.TryGetInt32(out int n) || n < 0) return null;
            try
            {
                FileStamp? stamp = e.TryGetProperty(@"stamp", out var s) && s.ValueKind == JsonValueKind.Object ? s.Deserialize<FileStamp>(Json) : null;
                TreeStamp? tree = e.TryGetProperty(@"tree", out var t) && t.ValueKind == JsonValueKind.Object ? t.Deserialize<TreeStamp>(Json) : null;
                return stamp == null && tree == null ? null : new UndoStepStamp(n, stamp, tree);
            }
            catch (Exception x) when (x is JsonException || x is InvalidOperationException || x is FormatException)
            {
                return null;
            }
        }
    }
}
