using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Aitri
{
    /// <summary>
    /// Absenderliste: Langform (auch mehrere Varianten) → Kurzform, z. B. „Finanzamt Musterstadt“ → „FA Musterstadt“. Die KI benutzt die
    /// Kurzform, wenn der Absender in der Liste steht; einen neuen schlägt sie mit Lang- und Kurzform vor (übernommen wird er erst beim
    /// Ausführen). Verglichen wird ohne Groß-/Kleinschreibung, Leerraum und Satzzeichen (nur Buchstaben und Ziffern zählen) – „Musterversicherung
    /// a. G.“ trifft „Musterversicherung a.G.“. Eine Langform kommt höchstens einmal vor. Zwei Arten von Einträgen: ein Absender gilt nur für den ganzen
    /// Namen („Zahnarzt Peter Müller“ → „Zahnarzt Müller“), ein Begriff wird überall im Absendernamen ersetzt und der Rest bleibt
    /// („Oberlandesgericht“ → „OLG“ macht aus „Oberlandesgericht Brandenburg“ „OLG Brandenburg“, siehe <see cref="Abbreviate"/>). Als Text: je
    /// Zeile „Langform=Kurzform“, ein Begriff mit „*“ davor („*Langform=Kurzform“), „#“ beginnt einen Kommentar. Nicht threadsicher.
    /// </summary>
    public sealed class SenderList
    {
        /// <summary>Höchstlänge von Lang- und Kurzform.</summary>
        public const int MaxLength = 200;

        /// <summary>Ein Eintrag: <paramref name="Term"/> = Begriff (wird als Teil des Namens ersetzt), sonst Absender (nur der ganze Name).</summary>
        public readonly record struct Item(string Long, string Short, bool Term);

        /// <summary>Zeichen vor der Langform eines Begriffs in der Textform.</summary>
        public const char TermMark = '*';

        readonly List<Item> _items = new();

        /// <summary>Alle Einträge (Absender und Begriffe) in der Reihenfolge des Hinzufügens.</summary>
        public IReadOnlyList<Item> All => _items;

        /// <summary>Die Absender (ohne Begriffe) in der Reihenfolge des Hinzufügens.</summary>
        public IReadOnlyList<(string Long, string Short)> Entries => _items.Where(e => !e.Term).Select(e => (e.Long, e.Short)).ToList();

        /// <summary>Die Begriffe in der Reihenfolge des Hinzufügens.</summary>
        public IReadOnlyList<(string Long, string Short)> Terms => _items.Where(e => e.Term).Select(e => (e.Long, e.Short)).ToList();

        /// <summary>Eine unabhängige Kopie.</summary>
        public SenderList Clone()
        {
            var c = new SenderList();
            c._items.AddRange(_items);
            return c;
        }

        /// <summary>
        /// Die Kurzform zu <paramref name="text"/>: zuerst passt eine Langform, sonst eine Kurzform selbst (die KI hat sie schon benutzt); null,
        /// wenn der Absender nicht in der Liste steht. Nur Absender, keine Begriffe (die ersetzt <see cref="Abbreviate"/>).
        /// </summary>
        public string? ShortFor(string text)
        {
            string key = Key(text);
            if (key.Length == 0) return null;
            foreach (Item e in _items)
                if (!e.Term && Key(e.Long) == key) return e.Short;
            foreach (Item e in _items)
                if (!e.Term && Key(e.Short) == key) return e.Short;
            return null;
        }

        /// <summary>
        /// Der Absender einer KI-Antwort (<paramref name="sender"/> = Kurzform, <paramref name="newLong"/> = Langform eines neuen): steht er in
        /// der Liste (als Lang- oder Kurzform, auch als „neu“ gemeldet), gilt die Kurzform der Liste (<c>Listed</c>). Sonst werden die
        /// Begriffe ersetzt (<see cref="Abbreviate"/>): passt das Ergebnis auf einen Absender der Liste, gilt dessen Kurzform; sonst ist es die
        /// Kurzform eines neuen Absenders, dessen Langform – hatte die KI keine gemeldet – der Name vor dem Ersetzen ist.
        /// </summary>
        public (string? Listed, string? Sender, string? NewLong) Resolve(string? sender, string? newLong)
        {
            string? listed = (sender != null ? ShortFor(sender) : null) ?? (newLong != null ? ShortFor(newLong) : null);
            if (listed != null) return (listed, listed, newLong);
            if (sender == null) return (null, null, newLong);
            string abbreviated = Abbreviate(sender);
            if (abbreviated.Length == 0 || string.Equals(abbreviated, sender, StringComparison.Ordinal)) return (null, sender, newLong);
            if (ShortFor(abbreviated) is { } again) return (again, again, newLong);
            return (null, abbreviated, newLong ?? sender);
        }

        /// <summary>
        /// Ersetzt die Begriffe in <paramref name="text"/> durch ihre Kurzform, der Rest bleibt: „Oberlandesgericht Brandenburg“ mit dem Begriff
        /// „Oberlandesgericht“ → „OLG“ wird „OLG Brandenburg“. Nur ganze Wörter (nicht „Oberlandesgerichtsbezirk“), ohne Groß-/Kleinschreibung,
        /// Leerraum in der Langform passt auf beliebigen Leerraum; die längere Langform geht vor. Ohne Begriffe oder Treffer: der Text unverändert.
        /// </summary>
        public string Abbreviate(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var terms = _items.Where(e => e.Term).OrderByDescending(e => e.Long.Length).ToList();
            if (terms.Count == 0) return text;
            string pattern = @"(?<![\p{L}\p{N}])(?:"
                + string.Join("|", terms.Select(e => string.Join(@"\s+", e.Long.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape))))
                + @")(?![\p{L}\p{N}])";
            var byKey = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Item e in terms) byKey.TryAdd(Key(e.Long), e.Short);
            string result = Regex.Replace(text.Normalize(NormalizationForm.FormC), pattern,
                m => byKey.TryGetValue(Key(m.Value), out string? s) ? s : m.Value,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            return result.Trim();
        }

        /// <summary>
        /// Fügt hinzu (<paramref name="term"/>: als Begriff, sonst als Absender); steht die Langform schon in der Liste (gleich verglichen wie
        /// <see cref="ShortFor"/>, gleich welcher Art), wird der Eintrag an seiner Stelle ersetzt. Beide werden außen von Leerraum befreit.
        /// Ungültig (leer, ohne Buchstaben oder Ziffern, zu lang, mit Zeilenumbruch oder Steuerzeichen, „=“ oder „*“ am Anfang der Langform,
        /// Pfadtrenner in der Kurzform): <see cref="ArgumentException"/> mit übersetzter Meldung.
        /// </summary>
        public void Add(string longForm, string shortForm, bool term = false)
        {
            string l = (longForm ?? "").Trim(), s = (shortForm ?? "").Trim();
            if (l.Length == 0) throw new ArgumentException(L.T("Die Langform fehlt."));
            if (s.Length == 0) throw new ArgumentException(L.T("Die Kurzform fehlt."));
            if (l.Length > MaxLength) throw new ArgumentException(L.F("Die Langform ist zu lang (höchstens {0} Zeichen).", MaxLength));
            if (s.Length > MaxLength) throw new ArgumentException(L.F("Die Kurzform ist zu lang (höchstens {0} Zeichen).", MaxLength));
            if (l.Any(char.IsControl) || s.Any(char.IsControl))
                throw new ArgumentException(L.T("Lang- und Kurzform dürfen keine Zeilenumbrüche oder Steuerzeichen enthalten."));
            if (l.Contains('=')) throw new ArgumentException(L.T("Die Langform darf kein „=“ enthalten."));
            if (l[0] == TermMark) throw new ArgumentException(L.T("Die Langform darf nicht mit „*“ beginnen."));
            if (s.IndexOfAny(['/', '\\']) >= 0) throw new ArgumentException(L.T("Die Kurzform darf keinen Pfadtrenner enthalten."));
            if (Key(l).Length == 0 || Key(s).Length == 0)
                throw new ArgumentException(L.T("Lang- und Kurzform brauchen mindestens einen Buchstaben oder eine Ziffer."));
            int at = IndexOf(l);
            if (at >= 0) _items[at] = new Item(l, s, term);
            else _items.Add(new Item(l, s, term));
        }

        /// <summary>Entfernt den Eintrag mit dieser Langform (verglichen wie <see cref="ShortFor"/>); gibt es ihn nicht, geschieht nichts.</summary>
        public void Remove(string longForm)
        {
            int at = IndexOf(longForm ?? "");
            if (at >= 0) _items.RemoveAt(at);
        }

        /// <summary>
        /// Gibt allen Absendern (nicht den Begriffen), deren Kurzform <paramref name="oldShort"/> ist (verglichen wie <see cref="ShortFor"/>), die Kurzform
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
            for (int i = 0; i < _items.Count; i++)
                if (!_items[i].Term && Key(_items[i].Short) == key) _items[i] = _items[i] with { Short = n };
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
            Dictionary<string, Item> Index(SenderList l)
            {
                var d = new Dictionary<string, Item>(StringComparer.Ordinal);
                foreach (Item e in l.All) d[Key(e.Long)] = e;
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
            foreach (Item t in theirs.All)
            {
                string key = Key(t.Long);
                if (!MineChanged(key)) result.Add(t.Long, t.Short, t.Term);
                else if (m.TryGetValue(key, out var mv)) result.Add(mv.Long, mv.Short, mv.Term);
                // sonst: von mir gelöscht
            }
            foreach (Item e in mine.All)
            {
                string key = Key(e.Long);
                if (result.IndexOf(e.Long) >= 0 || !MineChanged(key)) continue;
                result.Add(e.Long, e.Short, e.Term);
            }
            return result;
        }


        /// <summary>Als Text: je Eintrag eine Zeile „Langform=Kurzform“, ein Begriff mit „*“ davor.</summary>
        public string Export()
        {
            var sb = new StringBuilder();
            foreach (Item e in _items)
            {
                if (e.Term) sb.Append(TermMark);
                sb.Append(e.Long).Append('=').Append(e.Short).Append(Environment.NewLine);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Liest Text im Format von <see cref="Export"/>: leere Zeilen und Kommentare („#“ am Zeilenanfang) zählen nicht, getrennt wird am ersten
        /// „=“, „*“ am Zeilenanfang macht den Eintrag zum Begriff. Zeilen ohne „=“ oder mit ungültigem Eintrag werden übergangen und in <paramref name="problems"/> genannt (übersetzt, mit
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
                bool term = longForm.Length > 0 && longForm[0] == TermMark;
                if (term) longForm = longForm.Substring(1).Trim();
                try
                {
                    list.Add(longForm, line.Substring(eq + 1), term);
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

        /// <summary>Steht diese Langform (Absender oder Begriff) in der Liste (verglichen wie <see cref="ShortFor"/>)?</summary>
        public bool Contains(string longForm) => IndexOf(longForm ?? "") >= 0;

        int IndexOf(string longForm)
        {
            string key = Key(longForm);
            if (key.Length == 0) return -1;
            return _items.FindIndex(e => Key(e.Long) == key);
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
