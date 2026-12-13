using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Inbox
{
    /// <summary>
    /// Eine Zeile der Vorschlagsliste: der Eintrag im Transfer (frisch gelesen), ob er angekreuzt ist, und – wenn die lokale Prüfung einer
    /// von Hand geänderten Zeile nicht gespeichert werden konnte oder durfte (ungültig, nicht prüfbar) – ihr Stand nur im Fenster
    /// (<see cref="Draft"/>, mit Grund). Meldet Änderungen für die Darstellung (<see cref="InboxRowView"/>).
    /// </summary>
    public sealed class InboxRow : INotifyPropertyChanged
    {
        bool _checked;
        TransferEntry _entry;
        string _version;

        public InboxRow(TransferEntry entry, string version)
        {
            _entry = entry;
            _version = version;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Der Eintrag im Transfer, wie zuletzt gelesen.</summary>
        public TransferEntry Entry => _entry;

        /// <summary>
        /// Datei und SHA-256: derselbe Beleg über Neuladen hinweg. Verglichen wird wie das Dateisystem (<see cref="IFileSystem.NameComparer"/>) –
        /// zwei Scans, die sich nur in der Groß-/Kleinschreibung unterscheiden, bleiben dort, wo das System sie unterscheidet, zwei Zeilen; die
        /// SHA-256 steht immer klein darin.
        /// </summary>
        public string Key => Of(_entry);

        public static string Of(TransferEntry e) => FsPath.Normalize(e.File ?? "") + @"|" + (e.Sha ?? "").ToLowerInvariant();

        /// <summary>Angekreuzt (Leertaste): Freigeben, Neu vorschlagen, Im Transfer lassen und Papierkorb wirken auf die angekreuzten Zeilen.</summary>
        public bool Checked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                _checked = value;
                Changed();
            }
        }

        /// <summary>Von Hand geändert, aber nicht gespeichert (ungültig oder nicht prüfbar): so zeigt die Zeile es bis zum nächsten Ändern.</summary>
        public Proposal? Draft { get; private set; }

        /// <summary>Grund, warum <see cref="Draft"/> nicht gilt (übersetzt).</summary>
        public string? DraftProblem { get; private set; }

        /// <summary>Die Marken der Prüfung von <see cref="Draft"/> (keine, wenn sie nicht prüfbar war).</summary>
        public Marks DraftMarks { get; private set; }

        /// <summary>Kann die Zeile bearbeitet, freigegeben … werden (nicht, während sie abgelegt wird)?</summary>
        public bool IsOpen => InboxList.IsOpen(_entry);

        /// <summary>Der Vorschlag, wie er gilt: von Hand im Fenster, sonst der gespeicherte.</summary>
        public Proposal? Proposal => Draft ?? _entry.Proposal;

        public string Scan => _entry.OriginalName.Length > 0 ? _entry.OriginalName : FsPath.Name(_entry.File);

        /// <summary>Der vorgeschlagene Name ohne Endung der Datei (die bleibt immer).</summary>
        public string NameStem
        {
            get
            {
                string name = Proposal?.Name ?? "";
                string ext = System.IO.Path.GetExtension(_entry.File);
                return ext.Length > 0 && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? name[..^ext.Length] : name;
            }
        }

        public string Folder => Proposal?.Folder ?? "";

        public bool IsOld => InboxList.IsOld(_entry, _version);

        /// <summary>✔ sicher (und nicht alt), ⚠ prüfen; ohne Vorschlag leer.</summary>
        public string State => Proposal == null ? "" : Draft == null && Proposal.Safe && !IsOld && (_entry.Marks & Marks.Invalid) == 0 ? "✔" : "⚠";

        /// <summary>Die Zeile unter dem Namen: Markierungen, Problem, Notiz, Zustand („im Transfer gelassen“ …), übersetzt; leer ohne.</summary>
        public string Details
        {
            get
            {
                var parts = new List<string>();
                if (_entry.State == TransferState.Filing) parts.Add(L.T("wird abgelegt"));
                if (_entry.State == TransferState.Deferred) parts.Add(L.T("im Transfer gelassen"));
                if (_entry.State == TransferState.New && Proposal == null) parts.Add(L.T("noch kein Vorschlag – von Hand benennen (F2) oder „Neu vorschlagen“"));
                if (Draft != null) parts.Add(L.T("von Hand geändert, nicht gespeichert"));
                Marks marks = Draft != null ? DraftMarks : _entry.Marks;
                if (IsOld) marks |= Marks.OldSettings;
                parts.AddRange(InboxMarks.Texts(marks));
                if ((DraftProblem ?? (Draft == null ? _entry.Proposal?.Problem : null)) is { Length: > 0 } problem) parts.Add(problem);
                if (_entry.Note is { Length: > 0 } note) parts.Add(note);
                return string.Join(" · ", parts);
            }
        }

        public string Reason => Proposal?.Reason ?? "";

        /// <summary>Neuer Stand des Eintrags (frisch gelesen); ein Entwurf bleibt nur, solange sich der Vorschlag nicht geändert hat.</summary>
        public void Update(TransferEntry e, string version)
        {
            if (Draft != null && !SameProposal(_entry.Proposal, e.Proposal)) ClearDraft();
            _entry = e;
            _version = version;
            Changed();
        }

        /// <summary>Von Hand geänderter, nicht gespeicherter Stand mit den Marken seiner Prüfung und Grund.</summary>
        public void SetDraft(Proposal p, Marks marks, string problem)
        {
            Draft = p;
            DraftMarks = marks;
            DraftProblem = problem;
            Changed();
        }

        public void ClearDraft()
        {
            Draft = null;
            DraftMarks = Marks.None;
            DraftProblem = null;
            Changed();
        }

        static bool SameProposal(Proposal? a, Proposal? b)
            => ReferenceEquals(a, b) || (a != null && b != null && a.Name == b.Name && a.Folder == b.Folder && a.Reason == b.Reason);

        void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    /// <summary>Die Markierungen eines Vorschlags als kurze Texte (Konzept 5.8: „⚠ Neuer Absender · ★ neuer Ordner · Datum: nur Jahr erkannt“).</summary>
    public static class InboxMarks
    {
        public static IReadOnlyList<string> Texts(Marks m)
        {
            var t = new List<string>();
            if ((m & Marks.Invalid) != 0) t.Add(L.T("ungültig"));
            if ((m & Marks.NewSender) != 0) t.Add(L.T("Neuer Absender"));
            if ((m & Marks.NewFolder) != 0) t.Add("★ " + L.T("neuer Ordner"));
            if ((m & Marks.DateMissing) != 0) t.Add(L.T("Datum fehlt"));
            if ((m & Marks.DateYearOnly) != 0) t.Add(L.T("Datum: nur Jahr erkannt"));
            if ((m & Marks.Collision) != 0) t.Add(L.T("Name im Ziel vergeben – mit Zusatz"));
            if ((m & Marks.TooLong) != 0) t.Add(L.T("Name zu lang"));
            if ((m & Marks.PathTooLong) != 0) t.Add(L.T("Zielpfad zu lang"));
            if ((m & Marks.CharsReplaced) != 0) t.Add(L.T("Zeichen ersetzt"));
            if ((m & Marks.AlreadyInArchive) != 0) t.Add(L.T("schon im Archiv"));
            if ((m & Marks.OldSettings) != 0) t.Add(L.T("vor Änderung der Einstellungen erstellt"));
            if ((m & Marks.Returned) != 0) t.Add(L.T("aus dem Archiv zurückgeholt"));
            if ((m & Marks.RightsRemoved) != 0) t.Add(L.T("Rechteschutz entfernt"));
            if ((m & Marks.Signed) != 0) t.Add(L.T("digital signiert"));
            if ((m & Marks.EInvoice) != 0) t.Add(L.T("E-Rechnung"));
            if ((m & Marks.BlankPages) != 0) t.Add(L.T("leere Seiten"));
            if ((m & Marks.DataCheck) != 0) t.Add(L.T("Belegdaten prüfen"));
            return t;
        }
    }

    /// <summary>
    /// Darstellung einer Zeile (Vorlage der virtualisierten Liste): Kästchen, Scan-Name, vorgeschlagener Name, Ziel, Zustand ✔/⚠, darunter die
    /// Markierungen. Folgt dem Datenkontext (<see cref="InboxRow"/>) – auch wenn die Liste die Darstellung für eine andere Zeile wiederverwendet.
    /// Das Kästchen nimmt keinen Fokus (die Liste behält ihn; Leertaste kreuzt an), ein Klick darauf kreuzt an.
    /// </summary>
    public sealed class InboxRowView : Grid
    {
        readonly CheckBox _check = new() { Focusable = false, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0 };
        readonly TextBlock _scan = Cell(), _name = Cell(), _folder = Cell(), _state = Cell(), _details = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        InboxRow? _row;

        public InboxRowView()
        {
            ColumnDefinitions = new ColumnDefinitions("30,190,*,260,28");
            RowDefinitions = new RowDefinitions(@"Auto,Auto");
            _details.Classes.Add("muted");
            Add(_check, 0);
            Add(_scan, 1);
            Add(_name, 2);
            Add(_folder, 3);
            Add(_state, 4);
            SetRow(_details, 1);
            SetColumn(_details, 1);
            SetColumnSpan(_details, 4);
            Children.Add(_details);
            _check.IsCheckedChanged += (_, _) =>
            {
                if (_row != null && _row.IsOpen && _check.IsChecked is bool b) _row.Checked = b;
            };
            DataContextChanged += (_, _) => Attach(DataContext as InboxRow);
        }

        static TextBlock Cell() => new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };

        void Add(Control c, int column)
        {
            SetColumn(c, column);
            Children.Add(c);
        }

        void Attach(InboxRow? row)
        {
            if (_row != null) _row.PropertyChanged -= OnRowChanged;
            _row = row;
            if (row != null) row.PropertyChanged += OnRowChanged;
            Show();
        }

        void OnRowChanged(object? sender, PropertyChangedEventArgs e) => Show();

        void Show()
        {
            InboxRow? r = _row;
            _check.IsChecked = r?.Checked ?? false;
            _check.IsEnabled = r?.IsOpen ?? false;
            _scan.Text = r?.Scan ?? "";
            _name.Text = r?.NameStem ?? "";
            _folder.Text = r?.Folder ?? "";
            _state.Text = r?.State ?? "";
            string details = r?.Details ?? "";
            _details.Text = details;
            _details.IsVisible = details.Length > 0;
            ToolTip.SetTip(this, r == null ? null : string.Join("\n", new[] { r.Entry.File, r.Reason }));
        }
    }
}
