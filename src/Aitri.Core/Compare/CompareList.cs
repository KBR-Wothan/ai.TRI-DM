using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Aitri
{
    /// <summary>Stand eines Vergleichs in der Ansicht.</summary>
    public enum CompareRunState { Running, DetectingMoved, Done, Cancelled, Failed }

    /// <summary>Eine sichtbare Zeile der Vergleichsansicht: die Zeile des Kerns, ihre Tiefe im Baum und ob sie aufklappbar bzw. aufgeklappt ist.</summary>
    public sealed record CompareLine(CompareRow Row, int Depth, bool HasChildren, bool Expanded);

    /// <summary>
    /// Was die Vergleichsansicht zeigt (Konzept 5.5), ohne Oberfläche: die Zeilen des Kerns (laufend ergänzt), der Filter „nur Unterschiede“
    /// (Vorgabe an) und je Zustand, aufgeklappte Ordnerzeilen, Zähler je Zustand und die Kopfzeile. Nur Speicher, nur auf dem UI-Thread benutzen.
    /// <para>Ehrlichkeit: Ein Vergleich, der abgebrochen wurde, scheiterte oder etwas nicht lesen konnte (eine Seite nicht erreichbar, ein Ordner
    /// oder eine Datei nicht lesbar), heißt in der Kopfzeile „unvollständig“; „keine Unterschiede“ steht nur bei einem vollständigen Vergleich.</para>
    /// <para>Zähler: Jede Zeile zählt mit ihrem Zustand, auch Kindzeilen; eine Ordnerzeile, die nur ihren einseitigen Inhalt zusammenfasst (sie hat
    /// Kindzeilen), zählt nicht selbst – sonst zählte derselbe Unterschied doppelt. Eine Ordnerzeile „umbenannt/verschoben“ zählt immer.</para>
    /// </summary>
    public sealed class CompareList
    {
        /// <summary>Die Zustände mit eigenem Schalter, in der Reihenfolge ihrer Zugriffstasten (Alt+1 … Alt+9); „gleich“ schaltet „nur Unterschiede“.</summary>
        public static readonly IReadOnlyList<CompareState> FilterStates =
        [
            CompareState.LeftNewer, CompareState.RightNewer, CompareState.Different, CompareState.LeftOnly, CompareState.RightOnly,
            CompareState.Moved, CompareState.FolderMoved, CompareState.TypeMismatch, CompareState.Unreadable,
        ];

        readonly List<CompareRow> _rows = [];
        readonly HashSet<CompareState> _hidden = [];
        readonly HashSet<CompareRow> _expanded = new(ReferenceEqualityComparer.Instance);
        readonly int[] _counts = new int[Enum.GetValues<CompareState>().Length];
        List<CompareLine>? _lines;
        bool _onlyDifferences = true;

        public CompareList(string leftRoot, string rightRoot, CompareOptions options)
        {
            LeftRoot = leftRoot ?? throw new ArgumentNullException(nameof(leftRoot));
            RightRoot = rightRoot ?? throw new ArgumentNullException(nameof(rightRoot));
            Options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public string LeftRoot { get; }
        public string RightRoot { get; }
        public CompareOptions Options { get; }

        /// <summary>Alle Zeilen der obersten Ebene (in der Reihenfolge der Anzeige, nach <see cref="Finish"/> sortiert).</summary>
        public IReadOnlyList<CompareRow> Rows => _rows;

        public CompareRunState State { get; private set; } = CompareRunState.Running;

        public bool IsRunning => State is CompareRunState.Running or CompareRunState.DetectingMoved;

        /// <summary>Grund, wenn der Vergleich scheiterte.</summary>
        public string? Failure { get; private set; }

        /// <summary>Bisher gelesene Einträge beider Seiten (Fortschritt des Kerns).</summary>
        public int Entries { get; set; }

        /// <summary>Hat sich etwas an den sichtbaren Zeilen geändert (seit dem letzten <see cref="Lines"/>)?</summary>
        public bool LinesChanged => _lines == null;

        /// <summary>„nur Unterschiede“: Zeilen „gleich“ ausgeblendet (Vorgabe an).</summary>
        public bool OnlyDifferences
        {
            get => _onlyDifferences;
            set
            {
                if (_onlyDifferences == value) return;
                _onlyDifferences = value;
                _lines = null;
            }
        }

        public bool IsShown(CompareState s) => s == CompareState.Equal ? !_onlyDifferences : !_hidden.Contains(s);

        public void SetShown(CompareState s, bool shown)
        {
            if (s == CompareState.Equal)
            {
                OnlyDifferences = !shown;
                return;
            }
            if (shown ? _hidden.Remove(s) : _hidden.Add(s)) _lines = null;
        }

        /// <summary>Neue Zeilen des Kerns (<see cref="FolderCompare.RunAsync"/> liefert sie laufend).</summary>
        public void Add(IEnumerable<CompareRow> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            foreach (CompareRow r in rows)
            {
                _rows.Add(r);
                Count(r);
            }
            _lines = null;
        }

        public void SetDetecting()
        {
            if (State == CompareRunState.Running) State = CompareRunState.DetectingMoved;
        }

        /// <summary>
        /// Der Lauf ist zu Ende: <paramref name="all"/> sind alle Zeilen des Kerns (ersetzen die laufend gelieferten), sortiert nach Pfad;
        /// abgebrochen oder gescheitert (<paramref name="all"/> null) bleiben die schon gelieferten. <paramref name="sorted"/>: <paramref name="all"/> ist
        /// schon sortiert (<see cref="Sort"/> im Hintergrund).
        /// </summary>
        public void Finish(CompareRunState state, IReadOnlyList<CompareRow>? all = null, string? failure = null, bool sorted = false)
        {
            if (state is CompareRunState.Running or CompareRunState.DetectingMoved) throw new ArgumentOutOfRangeException(nameof(state));
            State = state;
            Failure = failure;
            if (all != null)
            {
                _rows.Clear();
                Array.Clear(_counts);
                _rows.AddRange(all);
                foreach (CompareRow r in all) Count(r);
            }
            if (!sorted || all == null) _rows.Sort(ByPath);
            _lines = null;
        }

        /// <summary>
        /// Nach dem Angleichen (<see cref="SyncRefresh.Rebuild"/>): die neuen Zeilen der obersten Ebene, sortiert; aufgeklappte Ordnerzeilen bleiben
        /// aufgeklappt (<paramref name="replaced"/>: alte → neue Zeile, verglichen nach Referenz).
        /// </summary>
        public void Replace(IReadOnlyList<CompareRow> rows, IReadOnlyDictionary<CompareRow, CompareRow?> replaced, bool sorted = false)
        {
            ArgumentNullException.ThrowIfNull(rows);
            ArgumentNullException.ThrowIfNull(replaced);
            foreach (var (old, fresh) in replaced)
                if (_expanded.Remove(old) && fresh != null) _expanded.Add(fresh);
            _rows.Clear();
            Array.Clear(_counts);
            _rows.AddRange(rows);
            foreach (CompareRow r in rows) Count(r);
            if (!sorted) _rows.Sort(ByPath);
            _lines = null;
        }

        /// <summary>
        /// Die Zeilen nach Pfad sortiert (eine eigene Liste) – für den Hintergrund (M2: 100.000 Zeilen nicht auf dem UI-Thread sortieren);
        /// danach <see cref="Finish"/> bzw. <see cref="Replace"/> mit <c>sorted: true</c>.
        /// </summary>
        public static IReadOnlyList<CompareRow> Sort(IEnumerable<CompareRow> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            var list = rows.ToList();
            list.Sort(ByPath);
            return list;
        }

        static int ByPath(CompareRow a, CompareRow b)
        {
            int c = string.Compare(a.Left ?? a.Right, b.Left ?? b.Right, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.Compare(a.Right ?? a.Left, b.Right ?? b.Left, StringComparison.OrdinalIgnoreCase);
        }

        void Count(CompareRow r)
        {
            if (r.Children.Count == 0 || r.State == CompareState.FolderMoved) _counts[(int)r.State]++;
            foreach (CompareRow c in r.Children) Count(c);
        }

        /// <summary>Zeilen mit diesem Zustand (siehe Klasse: Kindzeilen zählen, zusammenfassende Ordnerzeilen nicht).</summary>
        public int CountOf(CompareState s) => _counts[(int)s];

        /// <summary>Unterschiede: alles außer „gleich“ und „nicht lesbar“ (Ungelesenes ist kein Unterschied, aber auch nicht gleich).</summary>
        public int Differences => _counts.Sum() - CountOf(CompareState.Equal) - CountOf(CompareState.Unreadable);

        /// <summary>Abgebrochen, gescheitert oder etwas nicht gelesen: das Ergebnis ist kein vollständiges Bild.</summary>
        public bool Incomplete => State is CompareRunState.Cancelled or CompareRunState.Failed || CountOf(CompareState.Unreadable) > 0;

        public bool IsExpanded(CompareRow r) => _expanded.Contains(r);

        /// <summary>Klappt eine Ordnerzeile mit Kindzeilen auf bzw. zu; false, wenn sich nichts ändert.</summary>
        public bool SetExpanded(CompareRow r, bool expanded)
        {
            if (r.Children.Count == 0) return false;
            if (!(expanded ? _expanded.Add(r) : _expanded.Remove(r))) return false;
            _lines = null;
            return true;
        }

        /// <summary>Die sichtbaren Zeilen (Filter, aufgeklappte Ordner), bei Bedarf neu gebildet.</summary>
        public IReadOnlyList<CompareLine> Lines
        {
            get
            {
                if (_lines != null) return _lines;
                var lines = new List<CompareLine>();
                AddLines(lines, _rows, 0);
                _lines = lines;
                return lines;
            }
        }

        void AddLines(List<CompareLine> lines, IReadOnlyList<CompareRow> rows, int depth)
        {
            foreach (CompareRow r in rows)
            {
                if (!Visible(r)) continue;
                bool hasChildren = r.Children.Any(Visible);
                bool expanded = hasChildren && _expanded.Contains(r);
                lines.Add(new CompareLine(r, depth, hasChildren, expanded));
                if (expanded) AddLines(lines, r.Children, depth + 1);
            }
        }

        bool Passes(CompareRow r) => IsShown(r.State);

        /// <summary>Sichtbar, wenn ihr Zustand durch den Filter geht oder eine ihrer Kindzeilen sichtbar ist.</summary>
        bool Visible(CompareRow r) => Passes(r) || r.Children.Any(Visible);

        /// <summary>Die gefilterte Liste für den Export (Strg+C, Strg+S): wie die Ansicht, Kindzeilen immer (auch zugeklappte), nur sichtbare.</summary>
        public IReadOnlyList<CompareRow> Filtered() => Filter(_rows);

        List<CompareRow> Filter(IReadOnlyList<CompareRow> rows)
        {
            var result = new List<CompareRow>();
            foreach (CompareRow r in rows)
            {
                if (!Visible(r)) continue;
                if (r.Children.Count == 0)
                {
                    result.Add(r);
                    continue;
                }
                List<CompareRow> children = Filter(r.Children);
                result.Add(children.Count == r.Children.Count ? r : r with { Children = children });
            }
            return result;
        }

        // ---- Kopfzeile ----

        /// <summary>„Vergleich {links} ↔ {rechts} ({Optionen})“.</summary>
        public string Title => L.F("Vergleich {0} ↔ {1} ({2})", LeftRoot, RightRoot, OptionsText(Options));

        /// <summary>Die Optionen in Worten („Unterordner, Verschobene erkennen“).</summary>
        public static string OptionsText(CompareOptions o)
        {
            ArgumentNullException.ThrowIfNull(o);
            var parts = new List<string> { o.Recursive ? L.T("Unterordner") : L.T("ohne Unterordner") };
            if (o.DetectMoved) parts.Add(L.T("Verschobene erkennen"));
            if (o.Content) parts.Add(L.T("Inhalt"));
            if (o.IgnoreHourOffset) parts.Add(L.T("1 Stunde Versatz ignoriert"));
            if (o.Excludes.Count > 0) parts.Add(L.F("ohne {0}", string.Join(@"; ", o.Excludes)));
            return string.Join(@", ", parts);
        }

        /// <summary>
        /// Stand und Zähler: im Lauf „vergleicht … ({n} Einträge gelesen)“ bzw. „sucht Verschobene …“, dann „{n} gleich · {m} Unterschiede“
        /// (· „{u} nicht lesbar“), am Ende bei Bedarf „unvollständig“ mit Grund; „keine Unterschiede“ nur, wenn der Vergleich vollständig ist.
        /// </summary>
        public string Status(CultureInfo culture)
        {
            ArgumentNullException.ThrowIfNull(culture);
            var parts = new List<string>();
            if (State == CompareRunState.Running)
                parts.Add(L.F("vergleicht … ({0} Einträge gelesen)", Entries.ToString(@"N0", culture)));
            else if (State == CompareRunState.DetectingMoved) parts.Add(L.T("sucht Verschobene …"));
            parts.Add(L.F("{0} gleich · {1} Unterschiede", CountOf(CompareState.Equal).ToString(@"N0", culture),
                Differences.ToString(@"N0", culture)));
            int unreadable = CountOf(CompareState.Unreadable);
            if (unreadable > 0) parts.Add(L.F("{0} nicht lesbar", unreadable.ToString(@"N0", culture)));
            if (State == CompareRunState.Cancelled) parts.Add(L.T("abgebrochen – Vergleich unvollständig"));
            else if (State == CompareRunState.Failed) parts.Add(L.F("gescheitert: {0} – Vergleich unvollständig", Failure ?? ""));
            else if (State == CompareRunState.Done && unreadable > 0) parts.Add(L.T("Vergleich unvollständig – nicht Lesbares ist nicht verglichen"));
            else if (State == CompareRunState.Done && Differences == 0) parts.Add(L.T("keine Unterschiede"));
            return string.Join(@" · ", parts);
        }
    }
}
