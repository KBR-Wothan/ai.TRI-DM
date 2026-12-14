using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Benennung für alle Jobs (Einstellungen → Benennung; im Job-Fenster „Benennung für alle Jobs …“): Vorlage mit Bausteinknöpfen und
    /// Beispiel, Hinweise für die KI, Höchstlänge des Namens (ohne Endung, gespeichert mit Endung: Wert + 4), Seiten an die KI und die
    /// Abkürzungen (Begriffe, <see cref="SenderList.Abbreviate"/>) als Liste mit + und −. „Absenderliste …“ öffnet die Liste der ganzen
    /// Absender. Ergebnis: <see cref="Result"/> (OK) oder null. Gespeichert wird von <see cref="EditAsync"/> in naming.json, dreifach
    /// zusammengeführt (<see cref="NamingStore"/>).
    /// </summary>
    public partial class NamingSettingsDialog : Overlay
    {
        /// <summary>Was der Dialog liefert: das Profil und die Abkürzungen (Langform → Kurzform).</summary>
        public sealed record Edited(NamingProfile Profile, IReadOnlyList<(string Long, string Short)> Terms);

        internal static readonly string[] Tokens = [@"{Absender}", @"{Betreff}", @"{Datum:yyMMdd}", @"{Person}", @"{Objekt}", @"{Nummer}"];

        /// <summary>Endung, die die Höchstlänge mitzählt („.pdf“).</summary>
        const int ExtensionLength = 4;

        sealed record TermRow(Grid Row, TextBox Long, TextBox Short);

        readonly List<TermRow> _terms = new();
        readonly NamingProfile _profile = new();
        string _initial = "";

        public NamingSettingsDialog()
        {
            InitializeComponent();
            TemplateLabel.Target = TemplateBox;
            HintsLabel.Target = HintsBox;
            foreach (string token in Tokens)
            {
                var b = new Button { Content = token, Margin = new Avalonia.Thickness(0, 0, 6, 4) };
                Avalonia.Automation.AutomationProperties.SetName(b, L.F("Baustein {0} einfügen", token));
                ToolTip.SetTip(b, L.F("Baustein {0} an der Schreibmarke einfügen", token));
                b.Click += (_, _) => InsertToken(token);
                TokenPanel.Children.Add(b);
            }
            TemplateBox.TextChanged += (_, _) => ShowTemplate();
            TermAdd.Click += (_, _) => AddTermRow("", "", focus: true);
            SendersButton.IsVisible = false;
            OkButton.Click += (_, _) => Ok();
            CloseButton.Click += (_, _) => Cancel();
        }

        /// <param name="profile">Die Benennung (bearbeitet wird eine Kopie).</param>
        /// <param name="terms">Die Abkürzungen.</param>
        /// <param name="editSenders">„Absenderliste …“ (null: kein Knopf).</param>
        public NamingSettingsDialog(NamingProfile profile, IReadOnlyList<(string Long, string Short)> terms, Func<Task>? editSenders = null) : this()
        {
            _profile = profile.Clone();
            TemplateBox.Text = _profile.Template;
            HintsBox.Text = _profile.Hints;
            MaxNameBox.Value = Math.Clamp(_profile.MaxNameLength - ExtensionLength, (int)MaxNameBox.Minimum, (int)MaxNameBox.Maximum);
            PagesBox.Value = Math.Clamp(_profile.MaxPages, NamingProfile.MinPages, NamingProfile.MaxPagesLimit);
            foreach (var (l, s) in terms) AddTermRow(l, s, focus: false);
            ShowEmpty();
            ShowTemplate();
            if (editSenders != null)
            {
                SendersButton.IsVisible = true;
                SendersButton.Click += async (_, _) => await editSenders();
            }
            _initial = State();
        }

        protected override bool HasUnsavedChanges => State() != _initial;

        protected override void ShowUnsavedHint(string text) => ShowHint(text, error: false);

        public override void FocusInitial() => TemplateBox.Focus(NavigationMethod.Tab);

        // für Tests
        internal string? HintText => HintBlock.Text;
        internal IReadOnlyList<(string Long, string Short)> TermEntries => _terms.Select(r => (r.Long.Text ?? "", r.Short.Text ?? "")).ToList();
        internal void SetTemplate(string text) => TemplateBox.Text = text;
        internal void AddTerm(string longForm, string shortForm) => AddTermRow(longForm, shortForm, focus: false);
        internal void RemoveTermAt(int i) => RemoveTerm(_terms[i]);
        internal void ClickOk() => Ok();

        string State() => string.Join("\u0001", new[] { TemplateBox.Text ?? "", HintsBox.Text ?? "", MaxNameBox.Value?.ToString(CultureInfo.InvariantCulture) ?? "",
            PagesBox.Value?.ToString(CultureInfo.InvariantCulture) ?? "" }.Concat(_terms.SelectMany(r => new[] { r.Long.Text ?? "", r.Short.Text ?? "" })));

        void ShowHint(string text, bool error)
        {
            HintBlock.Text = text;
            HintBlock.Classes.Set(RenameRowView.ErrorClass, error);
        }

        void InsertToken(string token)
        {
            string text = TemplateBox.Text ?? "";
            int at = Math.Clamp(TemplateBox.CaretIndex, 0, text.Length);
            TemplateBox.Text = text.Insert(at, token);
            TemplateBox.CaretIndex = at + token.Length;
            TemplateBox.Focus(NavigationMethod.Tab);
        }

        /// <summary>Vorlage prüfen und ein Beispiel zeigen.</summary>
        void ShowTemplate()
        {
            string template = TemplateBox.Text ?? "";
            string? problem = NamingTemplate.Check(template);
            TemplateProblem.Text = problem == null ? "" : L.F("Die Vorlage ist fehlerhaft: {0}", problem);
            TemplateProblem.IsVisible = problem != null;
            if (problem != null)
            {
                TemplateExample.Text = "";
                return;
            }
            var sample = new NamingFields(L.T("Stadtwerke Musterstadt"), null, L.T("Abrechnung Strom"), DateTime.Today.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture),
                @"full", null, null, null, new Dictionary<string, Certainty>(), "");
            TemplateExample.Text = L.F("Beispiel: {0}", NamingTemplate.Render(template, sample, out _) + @".pdf");
        }

        void AddTermRow(string longForm, string shortForm, bool focus)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(@"*,Auto,160,Auto"), ColumnSpacing = 6 };
            var l = new TextBox { Text = longForm, PlaceholderText = L.T("Begriff, z. B. Oberlandesgericht") };
            Avalonia.Automation.AutomationProperties.SetName(l, L.T("Begriff"));
            ToolTip.SetTip(l, L.T("Der Begriff, wie er im Absendernamen steht – wird überall ersetzt, wo er als ganzes Wort vorkommt"));
            var arrow = new TextBlock { Text = @"→", VerticalAlignment = VerticalAlignment.Center };
            var s = new TextBox { Text = shortForm, PlaceholderText = L.T("Kurzform, z. B. OLG") };
            Avalonia.Automation.AutomationProperties.SetName(s, L.T("Kurzform des Begriffs"));
            ToolTip.SetTip(s, L.T("Dafür steht im Dateinamen die Kurzform"));
            var remove = new Button { Content = @"−" };
            Avalonia.Automation.AutomationProperties.SetName(remove, L.T("Abkürzung entfernen"));
            ToolTip.SetTip(remove, L.T("Diese Abkürzung entfernen"));
            Grid.SetColumn(arrow, 1);
            Grid.SetColumn(s, 2);
            Grid.SetColumn(remove, 3);
            grid.Children.Add(l);
            grid.Children.Add(arrow);
            grid.Children.Add(s);
            grid.Children.Add(remove);
            var row = new TermRow(grid, l, s);
            remove.Click += (_, _) => RemoveTerm(row);
            _terms.Add(row);
            TermsPanel.Children.Add(grid);
            ShowEmpty();
            if (focus) l.Focus(NavigationMethod.Tab);
        }

        void RemoveTerm(TermRow row)
        {
            int at = _terms.IndexOf(row);
            if (at < 0) return;
            _terms.RemoveAt(at);
            TermsPanel.Children.Remove(row.Row);
            ShowEmpty();
            if (_terms.Count > 0) _terms[Math.Min(at, _terms.Count - 1)].Long.Focus(NavigationMethod.Tab);
            else TermAdd.Focus(NavigationMethod.Tab);
        }

        void ShowEmpty() => TermsEmpty.IsVisible = _terms.Count == 0;

        /// <summary>Prüfen (Vorlage, jede Abkürzung wie <see cref="SenderList.Add"/>, kein Begriff doppelt); leere Zeilen fallen weg.</summary>
        void Ok()
        {
            string template = (TemplateBox.Text ?? "").Trim();
            if (NamingTemplate.Check(template) is { } problem)
            {
                ShowHint(L.F("Die Vorlage ist fehlerhaft: {0}", problem), error: true);
                TemplateBox.Focus(NavigationMethod.Tab);
                return;
            }
            var check = new SenderList();
            var terms = new List<(string, string)>();
            foreach (TermRow r in _terms)
            {
                string l = (r.Long.Text ?? "").Trim(), s = (r.Short.Text ?? "").Trim();
                if (l.Length == 0 && s.Length == 0) continue;
                if (check.Contains(l))
                {
                    ShowHint(L.F("Der Begriff „{0}“ steht doppelt in der Liste.", l), error: true);
                    r.Long.Focus(NavigationMethod.Tab);
                    return;
                }
                try
                {
                    check.Add(l, s, term: true);
                }
                catch (ArgumentException e)
                {
                    ShowHint(L.F("Abkürzung „{0}“: {1}", l, e.Message), error: true);
                    r.Long.Focus(NavigationMethod.Tab);
                    return;
                }
                terms.Add((l, s));
            }
            NamingProfile p = _profile.Clone();
            p.Template = template;
            p.Hints = HintsBox.Text ?? "";
            if (MaxNameBox.Value is decimal n) p.MaxNameLength = (int)Math.Round(n) + ExtensionLength;
            if (PagesBox.Value is decimal pages) p.MaxPages = (int)Math.Round(pages);
            Close(new Edited(p, terms));
        }

        /// <summary>
        /// Lädt die Benennung (im Hintergrund), zeigt den Dialog über <paramref name="owner"/> und speichert mit OK dreifach zusammengeführt.
        /// Ergebnis: die gespeicherte Benennung, null bei Abbrechen; Lese- und Speicherfehler kommen über <paramref name="notify"/>.
        /// </summary>
        public static async Task<NamingProfile?> EditAsync(Window owner, NamingStore store, Action<string, bool> notify)
        {
            ArgumentNullException.ThrowIfNull(owner);
            ArgumentNullException.ThrowIfNull(store);
            ArgumentNullException.ThrowIfNull(notify);
            NamingProfile profile;
            SenderList list;
            NamingFile baseline;
            try
            {
                (profile, list, baseline) = await Task.Run(() =>
                {
                    var (p, l) = store.Load();
                    return (p, l, store.LastLoaded());
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                notify(L.F("Die Benennung ließ sich nicht lesen: {0}", e.Message), true);
                return null;
            }
            async Task EditSenders()
            {
                SenderList now;
                try { now = await Task.Run(() => store.Load().Senders); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    notify(L.F("Die Absenderliste ließ sich nicht lesen: {0}", e.Message), true);
                    return;
                }
                if (await OverlayWindow.ShowAsync(owner, new SenderListDialog(now)) is not SenderList edited) return;
                try
                {
                    await Task.Run(() => store.SaveSenders(edited, now));
                    notify(L.T("Absenderliste gespeichert."), false);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    notify(L.F("Die Absenderliste ließ sich nicht speichern: {0}", e.Message), true);
                }
            }
            var dialog = new NamingSettingsDialog(profile, list.Terms, EditSenders);
            if (await OverlayWindow.ShowAsync(owner, dialog) is not Edited result) return null;
            SenderList mine = list.Clone();
            foreach (var (l, _) in list.Terms) mine.Remove(l);
            foreach (var (l, s) in result.Terms) mine.Add(l, s, term: true);
            try
            {
                await Task.Run(() => store.Save(result.Profile, mine, baseline));
                notify(L.T("Benennung für alle Jobs gespeichert."), false);
                return result.Profile;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                notify(L.F("Die Benennung ließ sich nicht speichern: {0}", e.Message), true);
                return null;
            }
        }
    }
}
