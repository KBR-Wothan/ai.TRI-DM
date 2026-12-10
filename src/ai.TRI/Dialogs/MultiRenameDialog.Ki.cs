using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Mehrfach-Umbenennen, KI-Teil – nur mit eingerichteter Funktion (<see cref="KiUi.IsAvailable"/>, folgt <see cref="KiUi.AvailabilityChanged"/>):
    /// <list type="bullet">
    /// <item>Muster aus Sprache im Suchfeld: „Beschreiben (KI)“ (Alt+B) zeigt ein Feld für die Beschreibung; Enter darin fragt die KI (nur der
    /// Satz und alte Namen, <see cref="PatternFromText"/>). Die geprüfte Antwort kommt bearbeitbar als regulärer Ausdruck ins Suchfeld (ein
    /// Platzhaltermuster als gleichwertiger Ausdruck über den ganzen Namen), darunter die Erklärung der KI und die Trefferzahl der Vorschau –
    /// live beim Bearbeiten.</item>
    /// <item>Umbenennen nach Beispiel: „Regel ableiten (KI)“ (Alt+L; erst ab 2 von Hand geänderten Zeilen) schickt die Paare alt → neu und
    /// weitere Namen (<see cref="RenameByExample"/>). Eine Regel, die jedes Beispiel exakt nachbildet (im Hintergrund nachgerechnet), füllt die
    /// Felder, und die Vorschau rechnet neu; die Zeilen von Hand bleiben gesetzt, bis der Nutzer sie zurücksetzt (Hinweis). Sonst wird nichts
    /// übernommen, und die Abweichungen stehen da.</item>
    /// </list>
    /// Solange gewartet wird, steht der Wartehinweis und „Umbenennen“ ist gesperrt (auch Enter führt nichts aus). Esc bricht nur die Anfrage
    /// ab; ebenso Weitertippen in der Beschreibung, jede Änderung der Regel (Felder, Kästchen, Schreibweise) und das Bearbeiten einer Zeile
    /// von Hand – eine späte Antwort wird verworfen, nichts Getipptes überschrieben. Ein Muster der KI holt den Fokus nur ins Suchfeld, wenn er
    /// in der Beschreibung oder im Suchfeld lag. Umbenannt wird erst, wenn der Nutzer danach bestätigt.
    /// </summary>
    public partial class MultiRenameDialog
    {
        const string KiErrorClass = RenameRowView.ErrorClass, KiMutedClass = RenameRowView.MutedClass;

        readonly KiRequestRun _patternRun = new(), _deriveRun = new();
        KiUi? _ki;
        bool _patternActive;   // ein Muster der KI steht im Suchfeld: Erklärung und Trefferzahl zeigen

        // für Tests
        internal bool IsKiWaiting => _patternRun.IsRunning || _deriveRun.IsRunning || _fetch != null;
        internal string? PatternNoteText => PatternNote.IsVisible ? PatternNote.Text : null;
        internal string? PatternHitsText => PatternHits.IsVisible ? PatternHits.Text : null;
        internal string? RuleNoteText => RuleNote.IsVisible ? RuleNote.Text : null;
        internal bool RuleNoteIsError => RuleNote.Classes.Contains(KiErrorClass);

        /// <summary>Verdrahtet die KI-Bedienelemente (aus dem Konstruktor).</summary>
        void InitKi()
        {
            DescribeToggle.IsCheckedChanged += (_, _) => OnDescribeToggled();
            DescribeInput.TextChanged += (_, _) =>
            {
                if (_patternRun.IsRunning) CancelPattern();   // Weitertippen: die Antwort gälte nicht mehr der Beschreibung
                else if (PatternNote.Classes.Contains(KiErrorClass)) PatternNote.IsVisible = false;
            };
            SearchInput.TextChanged += (_, _) => OnSearchTyped();
            DeriveButton.Click += (_, _) => _ = DeriveAsync();
        }

        void AttachKi()
        {
            if (_ki != null) _ki.AvailabilityChanged += UpdateKiAvailability;
            UpdateKiAvailability();
        }

        void DetachKi()
        {
            if (_ki != null) _ki.AvailabilityChanged -= UpdateKiAvailability;
            _patternRun.Cancel();   // geschlossen oder verdrängt: laufende Anfragen brechen ab
            _deriveRun.Cancel();
            CancelFetch();
        }

        /// <summary>
        /// KI-Bedienelemente nur mit eingerichteter Funktion; fällt eine weg, endet ihre laufende Anfrage – fällt „Namen aus dem Inhalt“ weg,
        /// verschwindet die Quelle, und der Dialog kehrt zur Vorlage zurück.
        /// </summary>
        void UpdateKiAvailability()
        {
            bool pattern = _ki?.IsAvailable(KiFeature.Pattern) == true, derive = _ki?.IsAvailable(KiFeature.RenameByExample) == true;
            bool content = _content != null && _ki?.IsAvailable(KiFeature.NameFromContent) == true;
            bool hadFocus = (!pattern && DescribeRow.IsKeyboardFocusWithin) || (!derive && DeriveButton.IsKeyboardFocusWithin)
                || (!content && (SourceRow.IsKeyboardFocusWithin || ContentFields.IsKeyboardFocusWithin));
            if (!content && _contentMode) SourceRuleRadio.IsChecked = true;   // zurück zur Vorlage (hält das Holen der Vorschläge an)
            SourceRow.IsVisible = content;
            DescribeRow.IsVisible = pattern;
            DescribeInput.IsVisible = pattern && DescribeToggle.IsChecked == true;
            DeriveButton.IsVisible = derive && !_contentMode;
            UpdateDeriveEnabled();
            if (!pattern) CancelPattern();
            if (!derive) CancelDerive();
            if (hadFocus) NameInput.Focus(NavigationMethod.Tab);
        }

        /// <summary>„Regel ableiten (KI)“ erst ab zwei von Hand geänderten Zeilen.</summary>
        void UpdateDeriveEnabled() => DeriveButton.IsEnabled = _overrides.Count >= 2;

        void OnDescribeToggled()
        {
            bool on = DescribeToggle.IsChecked == true && DescribeRow.IsVisible;
            bool hadFocus = DescribeInput.IsKeyboardFocusWithin;
            DescribeInput.IsVisible = on;
            if (on)
            {
                DescribeInput.Focus(NavigationMethod.Tab);
                return;
            }
            CancelPattern();
            if (hadFocus) SearchInput.Focus(NavigationMethod.Tab);   // das Feld verschwindet: der Fokus geht ins Suchfeld, nicht verloren
        }

        /// <summary>Im Suchfeld getippt: eine laufende Musteranfrage gilt nicht mehr; ohne Suchtext verschwinden Erklärung und Trefferzahl.</summary>
        void OnSearchTyped()
        {
            CancelPattern();
            if (!_patternActive || (SearchInput.Text ?? "").Length > 0) return;
            _patternActive = false;
            PatternNote.IsVisible = PatternHits.IsVisible = false;
        }

        bool CancelKi()
        {
            bool any = IsKiWaiting;
            CancelPattern();
            CancelDerive();
            return any;
        }

        void CancelPattern()
        {
            if (!_patternRun.IsRunning) return;
            _patternRun.Cancel();
            PatternNote.IsVisible = false;
            RefreshStatus();   // „Umbenennen“ wieder freigeben
        }

        void CancelDerive()
        {
            if (!_deriveRun.IsRunning) return;
            _deriveRun.Cancel();
            RuleNote.IsVisible = false;
            RefreshStatus();
        }

        /// <summary>Muster aus Sprache: fragt die KI nach einem Suchausdruck für die Beschreibung; danach Feld, Erklärung, Trefferzahl – oder die Meldung.</summary>
        async Task DescribeAsync()
        {
            string description = (DescribeInput.Text ?? "").Trim();
            if (_ki is not { } ki || description.Length == 0 || !ki.IsAvailable(KiFeature.Pattern) || IsClosed) return;
            KiRequest r = PatternFromText.BuildRequest(description, _vms.Select(v => v.OldName).ToArray(), allowRegex: true);
            ShowKiNote(PatternNote, L.T("Warte auf die KI … – Esc bricht ab"), error: false);
            string? failed = null;
            try
            {
                Task<(bool Current, KiResult? Result)> run = _patternRun.RunAsync(ct => ki.SendAsync(r, ct, m => failed = m));
                RefreshStatus();   // während des Wartens ist „Umbenennen“ gesperrt
                var (current, res) = await run;
                if (!current || IsClosed) return;   // abgebrochen oder abgelöst: nichts mehr zeigen
                if (res?.Json is not { } json)
                {
                    if (failed != null) ShowKiNote(PatternNote, failed, error: true);
                    else PatternNote.IsVisible = false;   // nicht gesendet (Rückfrage abgebrochen)
                    return;
                }
                PatternResult? p = PatternFromText.Parse(json, out string? problem, allowRegex: true);
                if (p == null) ShowKiNote(PatternNote, problem!, error: true);
                else ApplyPattern(p);
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: eine KI-Anfrage darf den Dialog nie beenden; die Meldung nennt nur die Art des Fehlers
                Trace.TraceError(@"MultiRenameDialog: KI-Muster " + ex.GetType().Name);
                if (!IsClosed) ShowKiNote(PatternNote, L.F("Die KI-Anfrage ist gescheitert: {0}", ex.GetType().Name), error: true);
            }
            finally
            {
                if (!IsClosed) RefreshStatus();
            }
        }

        /// <summary>
        /// Das Muster als regulärer Ausdruck ins Suchfeld (bearbeitbar), ohne Beachtung der Groß-/Kleinschreibung – so hat die KI es gemeint;
        /// Erklärung darunter, die Vorschau rechnet neu. Den Fokus (Cursor am Ende) bekommt das Suchfeld nur, wenn er in der Beschreibung oder
        /// im Suchfeld lag.
        /// </summary>
        void ApplyPattern(PatternResult p)
        {
            bool moveFocus = DescribeRow.IsKeyboardFocusWithin || SearchInput.IsKeyboardFocusWithin;
            _patternActive = true;
            _ready = false;   // erst alle Felder, dann einmal rechnen
            SearchInput.Text = p.IsRegex ? p.Pattern : WildcardPattern.ToRegex(p.Pattern);
            RegexBox.IsChecked = true;
            MatchCaseBox.IsChecked = false;
            _ready = true;
            OnRuleChanged();
            if (p.Explanation.Length > 0) ShowKiNote(PatternNote, p.Explanation, error: false);
            else PatternNote.IsVisible = false;
            if (!moveFocus) return;
            SearchInput.Focus(NavigationMethod.Tab);
            int end = (SearchInput.Text ?? "").Length;
            SearchInput.SelectionStart = SearchInput.SelectionEnd = SearchInput.CaretIndex = end;
        }

        /// <summary>Trefferzahl des Suchfelds aus der Vorschau (nur nach einem Muster der KI).</summary>
        void ShowSearchHits((int Hits, int Of)? hits)
        {
            if (!_patternActive) return;
            PatternHits.IsVisible = hits != null;
            if (hits is { } h) PatternHits.Text = L.F("Treffer in der Vorschau: {0} von {1} Namen", h.Hits, h.Of);
        }

        /// <summary>
        /// Umbenennen nach Beispiel: schickt die Zeilen von Hand (alt → neu, mit ihrer Stelle) und weitere Namen; prüft die Antwort und rechnet
        /// sie im Hintergrund gegen alle Beispiele nach. Übernommen wird nur eine Regel, die jedes Beispiel exakt nachbildet.
        /// </summary>
        async Task DeriveAsync()
        {
            if (_ki is not { } ki || _overrides.Count < 2 || !ki.IsAvailable(KiFeature.RenameByExample) || IsClosed) return;
            IFileSystem fs = _fs!;
            IReadOnlyList<RenameItem> items = _items;
            var examples = new Dictionary<string, string>(_overrides, fs.NameComparer);
            var pairs = new List<(string Old, string New)>();
            var positions = new List<int>();
            var others = new List<string>();
            for (int i = 0; i < items.Count; i++)
            {
                string old = FsPath.Name(items[i].Path);
                if (examples.TryGetValue(items[i].Path, out string? manual))
                {
                    pairs.Add((old, manual));
                    positions.Add(i + 1);
                }
                else others.Add(old);
            }
            KiRequest r = RenameByExample.BuildRequest(pairs, others, positions);
            ShowKiNote(RuleNote, L.T("Warte auf die KI … – Esc bricht ab"), error: false);
            string? failed = null;
            try
            {
                var run = _deriveRun.RunAsync<(RenameOptions? Options, string? Problem)>(async ct =>
                {
                    KiResult? res = await ki.SendAsync(r, ct, m => failed = m);
                    if (res?.Json is not { } json) return (null, failed);
                    return await Task.Run(() =>
                    {
                        RenameOptions? o = RenameByExample.Parse(json, items, examples, fs, out string? problem);
                        return (o, problem);
                    }, ct);
                });
                RefreshStatus();   // während des Wartens ist „Umbenennen“ gesperrt
                var (current, outcome) = await run;
                if (!current || IsClosed) return;   // abgebrochen oder abgelöst (Esc, Regel oder Zeilen geändert): nichts übernehmen
                if (outcome.Options is { } options) ApplyRule(options, examples.Count);
                else if (outcome.Problem is { } problem) ShowKiNote(RuleNote, problem, error: true);
                else RuleNote.IsVisible = false;   // nicht gesendet (Rückfrage abgebrochen)
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: eine KI-Anfrage darf den Dialog nie beenden; die Meldung nennt nur die Art des Fehlers
                Trace.TraceError(@"MultiRenameDialog: KI-Regel " + ex.GetType().Name);
                if (!IsClosed) ShowKiNote(RuleNote, L.F("Die KI-Anfrage ist gescheitert: {0}", ex.GetType().Name), error: true);
            }
            finally
            {
                if (!IsClosed) RefreshStatus();
            }
        }

        /// <summary>Die geprüfte Regel in die Felder (Datum/Zeit-Formate bleiben); die Vorschau rechnet neu, die Zeilen von Hand bleiben.</summary>
        void ApplyRule(RenameOptions o, int examples)
        {
            CancelPattern();
            _patternActive = false;
            PatternNote.IsVisible = PatternHits.IsVisible = false;
            _ready = false;   // erst alle Felder setzen, dann einmal neu rechnen
            FillFields(o);
            _ready = true;
            OnRuleChanged();
            ShowKiNote(RuleNote, L.F("Regel übernommen – sie bildet alle {0} Beispiele nach. Die von Hand geänderten Zeilen bleiben so, bis sie zurückgesetzt werden (F2, Feld leeren).",
                examples), error: false);
        }

        static void ShowKiNote(TextBlock note, string text, bool error)
        {
            note.Text = text;
            note.Classes.Set(KiErrorClass, error);
            note.Classes.Set(KiMutedClass, !error);
            note.IsVisible = true;
        }
    }
}
