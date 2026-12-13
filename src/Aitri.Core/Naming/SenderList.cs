using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Absenderliste: Langform (auch mehrere Varianten) → Kurzform, z. B. „Finanzamt Musterstadt“ → „FA Musterstadt“. Die KI benutzt die
    /// Kurzform, wenn der Absender in der Liste steht; einen neuen schlägt sie mit Lang- und Kurzform vor (übernommen wird er erst beim
    /// Ausführen). Verglichen wird ohne Groß-/Kleinschreibung, Leerraum und Satzzeichen (nur Buchstaben und Ziffern zählen) – „Musterversicherung
    /// a. G.“ trifft „Musterversicherung a.G.“. Eine Langform kommt höchstens einmal vor. Als Text: je Zeile „Langform=Kurzform“, „#“ beginnt
    /// einen Kommentar. Nicht threadsicher.
    /// </summary>
    public sealed class SenderList
    {
        /// <summary>Höchstlänge von Lang- und Kurzform.</summary>
        public const int MaxLength = 200;

        readonly List<(string Long, string Short)> _entries = new();

        /// <summary>Die Einträge in der Reihenfolge des Hinzufügens.</summary>
        public IReadOnlyList<(string Long, string Short)> Entries => _entries;

        /// <summary>Eine unabhängige Kopie.</summary>
        public SenderList Clone()
        {
            var c = new SenderList();
            c._entries.AddRange(_entries);
            return c;
        }

        /// <summary>
        /// Die Kurzform zu <paramref name="text"/>: zuerst passt eine Langform, sonst eine Kurzform selbst (die KI hat sie schon benutzt); null,
        /// wenn der Absender nicht in der Liste steht.
        /// </summary>
        public string? ShortFor(string text)
        {
            string key = Key(text);
            if (key.Length == 0) return null;
            foreach (var (longForm, shortForm) in _entries)
                if (Key(longForm) == key) return shortForm;
            foreach (var (_, shortForm) in _entries)
                if (Key(shortForm) == key) return shortForm;
            return null;
        }

        /// <summary>
        /// Fügt hinzu; steht die Langform schon in der Liste (gleich verglichen wie <see cref="ShortFor"/>), wird der Eintrag an seiner Stelle
        /// ersetzt. Beide werden außen von Leerraum befreit. Ungültig (leer, ohne Buchstaben oder Ziffern, zu lang, mit Zeilenumbruch oder
        /// Steuerzeichen, „=“ in der Langform, Pfadtrenner in der Kurzform): <see cref="ArgumentException"/> mit übersetzter Meldung.
        /// </summary>
        public void Add(string longForm, string shortForm)
        {
            string l = (longForm ?? "").Trim(), s = (shortForm ?? "").Trim();
            if (l.Length == 0) throw new ArgumentException(L.T("Die Langform fehlt."));
            if (s.Length == 0) throw new ArgumentException(L.T("Die Kurzform fehlt."));
            if (l.Length > MaxLength) throw new ArgumentException(L.F("Die Langform ist zu lang (höchstens {0} Zeichen).", MaxLength));
            if (s.Length > MaxLength) throw new ArgumentException(L.F("Die Kurzform ist zu lang (höchstens {0} Zeichen).", MaxLength));
            if (l.Any(char.IsControl) || s.Any(char.IsControl))
                throw new ArgumentException(L.T("Lang- und Kurzform dürfen keine Zeilenumbrüche oder Steuerzeichen enthalten."));
            if (l.Contains('=')) throw new ArgumentException(L.T("Die Langform darf kein „=“ enthalten."));
            if (s.IndexOfAny(['/', '\\']) >= 0) throw new ArgumentException(L.T("Die Kurzform darf keinen Pfadtrenner enthalten."));
            if (Key(l).Length == 0 || Key(s).Length == 0)
                throw new ArgumentException(L.T("Lang- und Kurzform brauchen mindestens einen Buchstaben oder eine Ziffer."));
            int at = IndexOf(l);
            if (at >= 0) _entries[at] = (l, s);
            else _entries.Add((l, s));
        }

        /// <summary>Entfernt den Eintrag mit dieser Langform (verglichen wie <see cref="ShortFor"/>); gibt es ihn nicht, geschieht nichts.</summary>
        public void Remove(string longForm)
        {
            int at = IndexOf(longForm ?? "");
            if (at >= 0) _entries.RemoveAt(at);
        }

        /// <summary>
        /// Gibt allen Einträgen, deren Kurzform <paramref name="oldShort"/> ist (verglichen wie <see cref="ShortFor"/>), die Kurzform
        /// <paramref name="newShort"/>; gab es <paramref name="newShort"/> schon, fallen beide Gruppen zusammen. Reihenfolge und Langformen bleiben.
        /// Ungültige neue Kurzform (leer, zu lang, Steuerzeichen, Pfadtrenner, ohne Buchstaben oder Ziffern): <see cref="ArgumentException"/>;
        /// gibt es die alte Kurzform nicht, geschieht sonst nichts.
        /// </summary>
        public void RenameShort(string oldShort, string newShort)
        {
            string n = (newShort ?? "").Trim();
            new SenderList().Add("x", n);   // prüft die neue Kurzform wie Add (wirft mit übersetzter Meldung)
            string key = Key(oldShort ?? "");
            if (key.Length == 0) return;
            for (int i = 0; i < _entries.Count; i++)
                if (Key(_entries[i].Short) == key) _entries[i] = (_entries[i].Long, n);
        }

        /// <summary>
        /// Dreifach zusammengeführt (Absenderliste über Prozesse, Konzept 5.6): <paramref name="baseline"/> = Stand, als die Bearbeitung begann,
        /// <paramref name="mine"/> = Ergebnis der Bearbeitung, <paramref name="theirs"/> = Stand jetzt. Eigene Änderungen, Zugänge und Löschungen
        /// gegenüber der Grundlage gewinnen; was ein anderer inzwischen hinzugefügt oder (an einem von mir unberührten Eintrag) geändert oder
        /// gelöscht hat, bleibt. Eintrag = Langform (verglichen wie <see cref="ShortFor"/>). Reihenfolge: die des aktuellen Stands, eigene
        /// Zugänge am Ende.
        /// </summary>
        internal static SenderList Merge(SenderList baseline, SenderList mine, SenderList theirs)
        {
            Dictionary<string, (string Long, string Short)> Index(SenderList l)
            {
                var d = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
                foreach (var e in l.Entries) d[Key(e.Long)] = e;
                return d;
            }
            var b = Index(baseline);
            var m = Index(mine);
            var result = new SenderList();
            bool MineChanged(string key)
            {
                bool inMine = m.TryGetValue(key, out var mv);
                return b.TryGetValue(key, out var bv) ? !inMine || mv != bv : inMine;
            }
            foreach (var (longForm, shortForm) in theirs.Entries)
            {
                string key = Key(longForm);
                if (!MineChanged(key)) result.Add(longForm, shortForm);
                else if (m.TryGetValue(key, out var mv)) result.Add(mv.Long, mv.Short);
                // sonst: von mir gelöscht
            }
            foreach (var (longForm, shortForm) in mine.Entries)
            {
                string key = Key(longForm);
                if (result.IndexOf(longForm) >= 0 || !MineChanged(key)) continue;
                result.Add(longForm, shortForm);
            }
            return result;
        }


        /// <summary>Als Text: je Eintrag eine Zeile „Langform=Kurzform“.</summary>
        public string Export()
        {
            var sb = new StringBuilder();
            foreach (var (longForm, shortForm) in _entries) sb.Append(longForm).Append('=').Append(shortForm).Append(Environment.NewLine);
            return sb.ToString();
        }

        /// <summary>
        /// Liest Text im Format von <see cref="Export"/>: leere Zeilen und Kommentare („#“ am Zeilenanfang) zählen nicht, getrennt wird am ersten
        /// „=“. Zeilen ohne „=“ oder mit ungültigem Eintrag werden übergangen und in <paramref name="problems"/> genannt (übersetzt, mit
        /// Zeilennummer); steht eine Langform mehrmals da, gilt die spätere (auch das wird genannt).
        /// </summary>
        public static SenderList Import(string text, out IReadOnlyList<string> problems)
        {
            var list = new SenderList();
            var found = new List<string>();
            var lineOf = new Dictionary<string, int>(StringComparer.Ordinal);
            string[] lines = (text ?? "").TrimStart('\uFEFF').Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
            for (int i = 0; i < lines.Length; i++)
            {
                int number = i + 1;
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq < 0)
                {
                    found.Add(L.F("Zeile {0}: kein „=“ – erwartet wird „Langform=Kurzform“.", number));
                    continue;
                }
                string longForm = line.Substring(0, eq).Trim();
                try
                {
                    list.Add(longForm, line.Substring(eq + 1));
                }
                catch (ArgumentException e)
                {
                    found.Add(L.F("Zeile {0}: {1}", number, e.Message));
                    continue;
                }
                string key = Key(longForm);
                if (lineOf.TryGetValue(key, out int earlier))
                    found.Add(L.F("Zeile {0}: „{1}“ stand schon in Zeile {2} – die spätere Zeile gilt.", number, longForm, earlier));
                lineOf[key] = number;
            }
            problems = found;
            return list;
        }

        /// <summary>Bezeichnen beide Texte denselben Absender (verglichen wie in <see cref="ShortFor"/>: nur Buchstaben und Ziffern, ohne Groß/Klein)?</summary>
        public static bool Same(string a, string b)
        {
            string key = Key(a);
            return key.Length > 0 && key == Key(b);
        }

        int IndexOf(string longForm)
        {
            string key = Key(longForm);
            if (key.Length == 0) return -1;
            return _entries.FindIndex(e => Key(e.Long) == key);
        }

        /// <summary>Vergleichsschlüssel: nur Buchstaben und Ziffern, klein, Unicode zusammengesetzt (NFC).</summary>
        internal static string Key(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string n = s.Normalize(NormalizationForm.FormC);
            var sb = new StringBuilder(n.Length);
            foreach (char c in n)
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }
    }
}
