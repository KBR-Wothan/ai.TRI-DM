using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Was „Namen aus dem Inhalt“ im Mehrfach-Umbenennen braucht: den Dokumentleser, das Laden der Benennung (Profil und Absenderliste aus
    /// naming.json; vom UI-Thread gerufen, liest im Hintergrund – nach einem noch ausstehenden Speichern) und das Speichern (bekommt Kopien, die
    /// niemand mehr ändert; speichert im Hintergrund).
    /// </summary>
    public sealed record ContentNaming(IDocumentReader Documents, Func<Task<(NamingProfile Profile, SenderList Senders)>> Load,
        Action<NamingProfile, SenderList> Save);

    /// <summary>
    /// Mehrfach-Umbenennen, Quelle „Aus dem Inhalt (KI)“ – nur mit eingerichteter Funktion (<see cref="KiFeature.NameFromContent"/>) und
    /// Dokumentleser. Statt der Regel: Vorlage der Benennung (<see cref="NamingTemplate"/>), Hinweise für die KI, „Absenderliste …“
    /// (<see cref="SenderListDialog"/>) und „Vorschläge holen“: liest jede Datei im Hintergrund (<see cref="IDocumentReader"/>) und schickt je
    /// Datei eine Anfrage (<see cref="ContentNamer"/>) über <see cref="KiUi"/> – nacheinander, mit Fortschritt „n von m“, abbrechbar (Esc,
    /// „Holen anhalten“, Quelle wechseln, Schließen); erhaltene Vorschläge bleiben, eine späte Antwort wird verworfen. Eine Zeile, die während des
    /// Holens abgewählt wird, wird nicht mehr gelesen und nicht gesendet. Die Rückfrage vor dem Senden kommt einmal je Durchgang und nennt die
    /// Zahl der Dateien (<see cref="KiSendRun"/>, Ruling R34). Scheitert eine Datei (Lesen, Senden, Ablehnung, unbrauchbare Antwort), steht die
    /// Meldung in ihrer Zeile und die übrigen laufen weiter; wird die Rückfrage abgebrochen, hält das Holen an.
    /// <para>
    /// Die Vorschläge laufen als Namen von Hand durch <see cref="RenamePreview.Build"/> (doppelte, belegte und ungültige Namen wie beim
    /// Umbenennen von Hand), danach prüft <see cref="ContentNamer.Validate"/> die Länge. Die Endung bleibt immer. Zu prüfende Zeilen sind gelb,
    /// Konflikte rot; jede Zeile lässt sich von Hand ändern (F2) und abwählen (Kästchen oder Leertaste – abgewählt bleibt der Name). Eine andere
    /// Vorlage rechnet die Namen neu, ohne neu zu fragen. Neue Absender kommen erst beim Ausführen in die Liste (wenn ihre Kurzform im
    /// ausgeführten Namen steht); Vorlage, Hinweise und Liste werden im Hintergrund gespeichert.
    /// </para>
    /// </summary>
    public partial class MultiRenameDialog
    {
        /// <summary>Hinweis, Fehler, „zu prüfen“, Begründung und neuer Absender einer Zeile bei Namen aus dem Inhalt.</summary>
        sealed record RowInfo(string? Note, bool Error, bool Uncertain, string? Reason, (string Long, string Short)? NewSender);

        /// <summary>
        /// Ausgang einer Datei beim Holen: Vorschlag; Meldung für die Zeile; nicht gesendet, weil die Zeile während des Lesens abgewählt wurde;
        /// nicht gesendet, weil der Nutzer die Rückfrage abgebrochen hat (dann hält das Holen an).
        /// </summary>
        enum FetchOutcome { Proposed, Failed, Deselected, Declined }

        // Schlüssel: der Pfad des Eintrags genau so, wie er in _items steht
        readonly Dictionary<string, NamingFields> _proposals = new(StringComparer.Ordinal);
        readonly Dictionary<string, string> _rowErrors = new(StringComparer.Ordinal);
        readonly HashSet<string> _excluded = new(StringComparer.Ordinal);
        ContentNaming? _content;
        bool _contentMode, _namingLoading, _namingLoaded;
        NamingProfile _profile = new();
        SenderList _senders = new();
        string _savedTemplate = "", _savedHints = "";
        CancellationTokenSource? _fetch;
        int _fetchDone, _fetchTotal;
        RowInfo?[]? _info;   // zur zuletzt übernommenen Vorschau
        List<(string Long, string Short)> _newSenders = new();

        // für Tests
        internal bool NamingLoaded => _namingLoaded;
        internal string? FetchProgressText => FetchProgress.Text;
        internal string?[] RowNotes => _vms.Select(v => v.Note).ToArray();
        internal string? ReasonText => ReasonBlock.IsVisible ? ReasonBlock.Text : null;
        internal IReadOnlyList<(string Long, string Short)> NewSenders => _newSenders;
        internal IReadOnlyList<(string Long, string Short)> SenderEntries => _senders.Entries;
        internal string? ContentNoteText => ContentNote.IsVisible ? ContentNote.Text : null;

        /// <summary>Je Zeile: gelb hinterlegt (aus der Ansicht gelesen)?</summary>
        internal bool[] YellowRows => Enumerable.Range(0, _vms.Count).Select(i => PreviewList.ContainerFromIndex(i)?.GetVisualDescendants().OfType<Grid>()
            .FirstOrDefault(g => g.Classes.Contains(RenameRowView.RowClass))?.Classes.Contains(RenameRowView.UncertainClass) == true).ToArray();

        /// <summary>Verdrahtet die Bedienelemente (aus dem Konstruktor).</summary>
        void InitContent()
        {
            ContentTokensText.Text = L.F("Bausteine: {0} – fehlende fallen samt Trennzeichen weg; die Endung bleibt.",
                @"{Absender} {Betreff} {Datum:yyMMdd} {Person} {Objekt} {Nummer}");
            ContentTemplateInput.Text = new NamingProfile().Template;
            SourceContentRadio.IsCheckedChanged += (_, _) => SetContentMode(SourceContentRadio.IsChecked == true);
            ContentTemplateInput.TextChanged += (_, _) =>
            {
                if (_contentMode) OnRuleChanged();   // eine andere Vorlage rechnet die Vorschläge neu, ohne neu zu fragen
            };
            FetchButton.Click += (_, _) => _ = FetchAsync();
            StopButton.Click += (_, _) => CancelFetch();
            SenderListButton.Click += (_, _) => _ = EditSendersAsync();
            PreviewList.SelectionChanged += (_, _) => ShowReason();
        }

        /// <summary>Quelle wechseln: Felder tauschen, Kästchen in den Zeilen, Vorschau nach der neuen Quelle; beim ersten Mal die Benennung laden.</summary>
        void SetContentMode(bool on)
        {
            if (on == _contentMode) return;
            bool hadFocus = (on ? RuleFields : ContentFields).IsKeyboardFocusWithin || DeriveButton.IsKeyboardFocusWithin;
            if (!on) CancelFetch();
            _contentMode = on;
            RuleFields.IsVisible = !on;
            ContentFields.IsVisible = on;
            HelpText.Text = on
                ? L.T("Eingabe: umbenennen · F2: neuen Namen der Zeile von Hand ändern (leer = zurück zum Vorschlag) · Leertaste: Zeile ab- oder anwählen (abgewählt bleibt der Name) · Esc: Vorschläge anhalten bzw. abbrechen")
                : L.T("Eingabe: umbenennen · F2: neuen Namen der Zeile von Hand ändern (leer = zurück zur Vorlage) · Alt+Buchstabe: Baustein einfügen · Esc: abbrechen");
            foreach (RenameRowVm vm in _vms)
            {
                vm.Selectable = on;
                vm.Selected = !_excluded.Contains(vm.Item.Path);
                if (!on) ApplyInfo(vm, null);
                vm.Raise();
            }
            UpdateKiAvailability();
            if (on && !_namingLoading) _ = LoadNamingAsync();
            UpdateContentButtons();
            OnRuleChanged();
            ShowReason();
            if (hadFocus) (on ? (Control)ContentTemplateInput : NameInput).Focus(NavigationMethod.Tab);
        }

        /// <summary>
        /// Liest Profil und Absenderliste im Hintergrund (nach einem noch ausstehenden Speichern, etwa des eben geschlossenen Dialogs); was der
        /// Nutzer schon getippt hat, bleibt stehen (R20).
        /// </summary>
        async Task LoadNamingAsync()
        {
            if (_content is not { } content) return;
            _namingLoading = true;
            string typedTemplate = ContentTemplateInput.Text ?? "", typedHints = HintsInput.Text ?? "";
            NamingProfile profile;
            SenderList senders;
            try
            {
                (profile, senders) = await content.Load();
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: ohne lesbare Benennung geht es mit den Vorgaben weiter
                Trace.TraceError(@"MultiRenameDialog: naming.json " + ex.GetType().Name);
                profile = new NamingProfile();
                senders = new SenderList();
                if (!IsClosed) ShowContentNote(L.F("Die Benennung konnte nicht gelesen werden: {0}", ex.GetType().Name), error: true);
            }
            if (IsClosed) return;
            _profile = profile;
            _senders = senders;
            _savedTemplate = profile.Template;
            _savedHints = profile.Hints;
            if ((ContentTemplateInput.Text ?? "") == typedTemplate) ContentTemplateInput.Text = profile.Template;
            if ((HintsInput.Text ?? "") == typedHints) HintsInput.Text = profile.Hints;
            _namingLoaded = true;
            UpdateContentButtons();
            if (_contentMode) RecomputePreview();
        }

        /// <summary>Das Profil mit Vorlage und Hinweisen aus den Feldern.</summary>
        NamingProfile CurrentProfile()
        {
            NamingProfile p = _profile.Clone();
            p.Template = ContentTemplateInput.Text ?? "";
            p.Hints = HintsInput.Text ?? "";
            return p;
        }

        /// <summary>
        /// Speichert Profil und Liste (Kopien, im Hintergrund) – erst, wenn die Datei gelesen ist (sonst überschriebe sie die Vorgaben). Eine
        /// fehlerhafte Vorlage wird nie gespeichert: dann bleibt die zuletzt gespeicherte, und das Ergebnis ist false.
        /// </summary>
        bool SaveNaming(NamingProfile p)
        {
            if (_content is not { } content || !_namingLoaded) return true;
            NamingProfile saved = p.Clone();
            bool valid = NamingTemplate.Check(saved.Template) == null;
            if (!valid) saved.Template = _savedTemplate;
            content.Save(saved, _senders.Clone());
            _savedTemplate = saved.Template;
            _savedHints = saved.Hints;
            return valid;
        }

        RenameOptions? ReadContentOptions()
        {
            string? bad = NamingTemplate.Check(ContentTemplateInput.Text ?? "");
            _inputError = bad == null ? null : L.F("Vorlage der Benennung: {0}", bad);
            return bad == null ? new RenameOptions() : null;   // die Regel ändert nichts: die Namen kommen als Vorschläge
        }

        /// <summary>Neue Vorschläge oder Zeilen: neu rechnen (ohne laufende Anfragen abzubrechen).</summary>
        void RecomputePreview()
        {
            if (IsClosed || !_ready) return;
            if (ReadOptions() != null) _preview.Schedule();
            else _preview.Invalidate();
            RefreshStatus();
        }

        void UpdateContentButtons()
        {
            bool running = _fetch != null;
            FetchButton.IsEnabled = _namingLoaded && !running;
            SenderListButton.IsEnabled = _namingLoaded && !running;
            StopButton.IsVisible = running;
        }

        void ShowContentNote(string text, bool error)
        {
            ContentNote.Text = text;
            ContentNote.Classes.Set(RenameRowView.ErrorClass, error);
            ContentNote.IsVisible = true;
        }

        // ---- Vorschläge holen ----

        /// <summary>Liest und fragt je Datei nacheinander (siehe Klasse); Ordner und abgewählte Zeilen bleiben aus.</summary>
        async Task FetchAsync()
        {
            if (_content is not { } content || _ki is not { } ki || !_contentMode || !_namingLoaded || _fetch != null || IsClosed) return;
            if (!ki.IsAvailable(KiFeature.NameFromContent)) return;
            NamingProfile profile = CurrentProfile();
            if (NamingTemplate.Check(profile.Template) is { } bad)
            {
                ShowContentNote(L.F("Vorlage der Benennung: {0}", bad), error: true);
                return;
            }
            if (profile.Template != _savedTemplate || profile.Hints != _savedHints) SaveNaming(profile);
            SenderList senders = _senders.Clone();
            IDocumentReader documents = content.Documents;
            RenameItem[] todo = _items.Where(i => !i.Entry.IsDir && !_excluded.Contains(i.Path)).ToArray();
            var kiRun = new KiSendRun(todo.Length);   // eine Rückfrage für den ganzen Durchgang (R34)
            var run = new CancellationTokenSource();
            CancellationToken ct = run.Token;
            _fetch = run;
            _fetchDone = 0;
            _fetchTotal = todo.Length;
            int proposed = 0, failed = 0;
            bool stopped = false;
            // die Knöpfe werden gesperrt: lag der Fokus darauf, geht er auf „Holen anhalten“, nicht verloren (sonst erreichte Esc den Dialog nicht)
            bool focusStop = FetchButton.IsKeyboardFocusWithin || SenderListButton.IsKeyboardFocusWithin;
            ContentNote.IsVisible = false;
            UpdateContentButtons();
            if (focusStop) StopButton.Focus(NavigationMethod.Tab);
            RefreshStatus();   // während des Holens ist „Umbenennen“ gesperrt
            try
            {
                foreach (RenameItem item in todo)
                {
                    if (ct.IsCancellationRequested || IsClosed) break;
                    if (_excluded.Contains(item.Path))
                    {
                        _fetchDone++;   // inzwischen abgewählt: nie gelesen, nie gesendet (Grundregel 3)
                        continue;
                    }
                    FetchProgress.Text = L.F("Vorschlag {0} von {1} …", _fetchDone + 1, todo.Length);
                    FetchOutcome outcome;
                    NamingFields? fields;
                    string? problem;
                    try
                    {
                        (outcome, fields, problem) = await ProposeOneAsync(item, profile, senders, documents, ki, kiRun, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    if (ct.IsCancellationRequested || IsClosed) break;   // abgebrochen: eine späte Antwort zählt nicht
                    if (outcome == FetchOutcome.Declined)
                    {
                        stopped = true;   // die Rückfrage vor dem Senden wurde abgebrochen: nichts mehr senden
                        break;
                    }
                    if (outcome == FetchOutcome.Proposed)
                    {
                        _rowErrors.Remove(item.Path);
                        _proposals[item.Path] = fields!;
                        proposed++;
                    }
                    else if (outcome == FetchOutcome.Failed)
                    {
                        _proposals.Remove(item.Path);
                        _rowErrors[item.Path] = problem!;
                        failed++;
                    }
                    _fetchDone++;
                    RecomputePreview();
                    // Netz, Anmeldung, nicht eingerichtet: träfe jede weitere Datei genauso – anhalten statt denselben Fehler je Datei zu melden
                    if (kiRun.Halted != null) break;
                }
            }
            finally
            {
                if (ReferenceEquals(_fetch, run))   // nicht schon abgebrochen (dann steht der Hinweis schon da)
                {
                    _fetch = null;
                    FetchProgress.Text = kiRun.Halted is { } why ? L.F("Angehalten nach {0} von {1}: {2}", _fetchDone, todo.Length, why)
                        : stopped ? L.F("Angehalten nach {0} von {1} Dateien – erhaltene Vorschläge bleiben.", _fetchDone, todo.Length)
                        : L.F("Fertig: {0} Vorschläge, {1} ohne Vorschlag", proposed, failed);
                    AfterFetch();
                }
                run.Dispose();
            }
        }

        /// <summary>
        /// Eine Datei: lesen (im Hintergrund), Anfrage bauen, senden (im Durchgang <paramref name="kiRun"/>), Antwort prüfen. Liefert den
        /// Vorschlag, die Meldung für die Zeile, „abgewählt“ (während des Lesens abgewählt – nicht gesendet) oder „abgelehnt“ (Rückfrage
        /// abgebrochen – nichts gesendet). Ein Abbruch über ct wirft. Fortsetzungen auf dem UI-Thread.
        /// </summary>
        async Task<(FetchOutcome Outcome, NamingFields? Fields, string? Problem)> ProposeOneAsync(RenameItem item, NamingProfile profile,
            SenderList senders, IDocumentReader documents, KiUi ki, KiSendRun kiRun, CancellationToken ct)
        {
            DocumentContent doc;
            try
            {
                doc = await Task.Run(() => documents.ReadAsync(item.Path, profile.MaxPages, IDocumentReader.DefaultMaxChars, profile.ImagesIfNoText, ct), ct);
            }
            catch (FsException e)
            {
                return (FetchOutcome.Failed, null, e.Message);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // bewusst jede andere Ausnahme: eine Datei, die sich nicht lesen lässt, hält die übrigen nicht auf; die Meldung nennt nur die Art
                Trace.TraceError(@"MultiRenameDialog: Lesen " + e.GetType().Name);
                return (FetchOutcome.Failed, null, L.F("Die Datei konnte nicht gelesen werden: {0}", e.GetType().Name));
            }
            ct.ThrowIfCancellationRequested();
            if (_excluded.Contains(item.Path)) return (FetchOutcome.Deselected, null, null);   // während des Lesens abgewählt: nicht senden
            if (doc.Text.Trim().Length == 0 && doc.PageImages.Count == 0) return (FetchOutcome.Failed, null, L.T("Kein lesbarer Inhalt – nichts gesendet."));
            KiRequest r;
            try
            {
                r = ContentNamer.BuildRequest(profile, senders, doc, FsPath.Name(item.Path), includeFolder: false);
            }
            catch (ArgumentException e)
            {
                return (FetchOutcome.Failed, null, e.Message);
            }
            string? failed = null;
            KiResult? res = await ki.SendAsync(r, ct, m => failed = m, kiRun);
            ct.ThrowIfCancellationRequested();
            if (res?.Json is not { } json) return failed == null ? (FetchOutcome.Declined, null, null) : (FetchOutcome.Failed, null, failed);
            NamingFields? fields = ContentNamer.Parse(json, out string? problem);
            return fields != null ? (FetchOutcome.Proposed, fields, null) : (FetchOutcome.Failed, null, problem);
        }

        /// <summary>„Holen anhalten“, Esc, Quelle gewechselt, Dialog zu: kein weiteres Lesen oder Senden; erhaltene Vorschläge bleiben. True = es lief etwas.</summary>
        bool CancelFetch()
        {
            if (_fetch is not { } run) return false;
            _fetch = null;
            run.Cancel();
            FetchProgress.Text = L.F("Angehalten nach {0} von {1} Dateien – erhaltene Vorschläge bleiben.", _fetchDone, _fetchTotal);
            AfterFetch();
            return true;
        }

        void AfterFetch()
        {
            if (IsClosed) return;
            bool focusFetch = StopButton.IsKeyboardFocusWithin;
            UpdateContentButtons();
            if (focusFetch) FetchButton.Focus(NavigationMethod.Tab);
            RefreshStatus();
        }

        // ---- Zeilen ----

        /// <summary>Kästchen bzw. Leertaste: Zeile ab- oder wieder anwählen (abgewählt bleibt der Name).</summary>
        void ToggleRow(RenameRowVm vm)
        {
            if (!_contentMode) return;
            string path = vm.Item.Path;
            if (!_excluded.Remove(path)) _excluded.Add(path);
            vm.Selected = !_excluded.Contains(path);
            vm.Raise();
            _wantExecute = false;
            RecomputePreview();
        }

        static void ApplyInfo(RenameRowVm vm, RowInfo? info)
        {
            vm.Note = info?.Note;
            vm.NoteIsError = info?.Error == true;
            vm.Uncertain = info?.Uncertain == true;
            vm.Reason = info?.Reason;
        }

        /// <summary>Die Begründung der KI zur gewählten Zeile unter der Liste (für die Tastatur; die Maus sieht sie auch im Tooltip).</summary>
        void ShowReason()
        {
            string? reason = _contentMode && PreviewList.SelectedItem is RenameRowVm vm ? vm.Reason : null;
            ReasonBlock.IsVisible = reason != null;
            ReasonBlock.Text = reason == null ? "" : L.F("Begründung der KI: {0}", reason);
        }

        /// <summary>
        /// Die Rechnung bei Namen aus dem Inhalt (für den Thread-Pool, ohne Dateisystem): je Zeile der Name von Hand, sonst der Vorschlag nach
        /// der Vorlage mit der alten Endung (abgewählt: keiner); alles durch <see cref="RenamePreview.Build"/>, danach die Länge geprüft.
        /// </summary>
        Func<Computed> ContentSnapshot(RenameOptions unchanged, IReadOnlyList<RenameItem> items, IFileSystem fs, Func<string, bool> exists,
            Dictionary<string, string> manual)
        {
            NamingProfile profile = CurrentProfile();
            SenderList senders = _senders.Clone();
            var proposals = new Dictionary<string, NamingFields>(_proposals, StringComparer.Ordinal);
            var errors = new Dictionary<string, string>(_rowErrors, StringComparer.Ordinal);
            var excluded = new HashSet<string>(_excluded, StringComparer.Ordinal);
            return () =>
            {
                var info = new RowInfo?[items.Count];
                var names = new Dictionary<string, string>(fs.NameComparer);
                for (int i = 0; i < items.Count; i++)
                {
                    RenameItem item = items[i];
                    string path = item.Path;
                    NamingProposal? proposal = null;
                    string? reason = null;
                    if (proposals.TryGetValue(path, out NamingFields? f))
                    {
                        proposal = ContentNamer.Propose(f, profile, senders);
                        reason = f.Reason.Length > 0 ? f.Reason : null;
                    }
                    if (excluded.Contains(path)) info[i] = new RowInfo(L.T("abgewählt – Name bleibt"), false, false, reason, null);
                    else if (manual.TryGetValue(path, out string? byHand))
                    {
                        names[path] = byHand;
                        info[i] = new RowInfo(L.T("von Hand geändert"), false, false, reason, proposal?.NewSender);
                    }
                    else if (proposal != null)
                    {
                        names[path] = WithExtension(proposal.Name, item);
                        string note = string.Join(@" · ", new[] { L.T("Vorschlag der KI") }.Concat(proposal.Notes));
                        info[i] = new RowInfo(note, false, proposal.Uncertain, reason, proposal.NewSender);
                    }
                    else if (errors.TryGetValue(path, out string? error)) info[i] = new RowInfo(error, true, false, null, null);
                    else if (item.Entry.IsDir) info[i] = new RowInfo(L.T("Ordner – kein Inhalt zu lesen"), false, false, null, null);
                }
                // unzulässige Zeichen werden ersetzt (nicht abgelehnt) – vor der Vorschau, damit Doppelte und Vorhandene mit dem echten Namen geprüft werden
                var problems = new string?[items.Count];
                for (int i = 0; i < items.Count; i++)
                {
                    if (!names.TryGetValue(items[i].Path, out string? wanted)) continue;
                    RenameState state = ContentNamer.RepairAndValidate(wanted, profile, fs, out string repaired, out bool replaced, out string? problem);
                    names[items[i].Path] = repaired;
                    if (state != RenameState.Ok) problems[i] = problem;
                    if (replaced && info[i] is { } shown)
                        info[i] = shown with { Note = shown.Note == null ? L.T("Zeichen ersetzt") : shown.Note + @" · " + L.T("Zeichen ersetzt") };
                }
                RenameRow[] rows = RenamePreview.Build(items, unchanged, fs, exists, names).ToArray();
                for (int i = 0; i < rows.Length; i++)
                {
                    if (rows[i].State == RenameState.Ok && problems[i] != null)
                        rows[i] = rows[i] with { State = RenameState.Invalid, Message = problems[i] };
                }
                return new Computed(rows, null, info);
            };
        }

        /// <summary>Der Vorschlag mit der Endung des alten Namens (Ordner ohne).</summary>
        static string WithExtension(string name, RenameItem item)
        {
            if (item.Entry.IsDir) return name;
            string old = FsPath.Name(item.Path);
            int dot = old.LastIndexOf('.');
            return dot > 0 && dot < old.Length - 1 ? name + old.Substring(dot) : name;
        }

        /// <summary>
        /// Beim Ausführen: neue Absender der Zeilen, die umbenannt werden und deren Kurzform im neuen Namen steht, kommen in die Liste; Liste,
        /// Vorlage und Hinweise werden gespeichert, wenn sich etwas geändert hat.
        /// </summary>
        void AdoptNewSenders()
        {
            _newSenders = new List<(string Long, string Short)>();
            if (_info is { } info)
            {
                for (int i = 0; i < _rows.Count && i < info.Length; i++)
                {
                    if (info[i]?.NewSender is not { } sender || _rows[i].State != RenameState.Ok) continue;
                    if (!_rows[i].NewName.Contains(sender.Short, StringComparison.OrdinalIgnoreCase) || _senders.ShortFor(sender.Long) != null) continue;
                    try
                    {
                        _senders.Add(sender.Long, sender.Short);
                        _newSenders.Add(sender);
                    }
                    catch (ArgumentException ex)
                    {
                        Trace.TraceWarning(@"MultiRenameDialog: neuer Absender abgelehnt: " + ex.Message);
                    }
                }
            }
            NamingProfile profile = CurrentProfile();
            if (_newSenders.Count > 0 || profile.Template != _savedTemplate || profile.Hints != _savedHints) SaveNaming(profile);
        }

        /// <summary>
        /// „Absenderliste …“: bearbeiten in einem eigenen Fenster (der Dialog bleibt); übernommen wird sie mit OK, dann gespeichert – mit den
        /// Hinweisen, aber nie mit einer fehlerhaften Vorlage (dann bleibt die gespeicherte, und eine Meldung sagt es).
        /// </summary>
        async Task EditSendersAsync()
        {
            if (!_namingLoaded || _fetch != null || IsClosed || TopLevel.GetTopLevel(this) is not Window owner) return;
            if (await OverlayWindow.ShowAsync(owner, new SenderListDialog(_senders)) is not SenderList edited || IsClosed) return;
            _senders = edited;
            NamingProfile profile = CurrentProfile();
            if (!SaveNaming(profile))
                ShowContentNote(L.F("Absenderliste gespeichert – die Vorlage der Benennung nicht, sie ist fehlerhaft: {0}",
                    NamingTemplate.Check(profile.Template) ?? ""), error: true);
            RecomputePreview();
            SenderListButton.Focus(NavigationMethod.Tab);
        }
    }
}
