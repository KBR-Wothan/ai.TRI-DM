using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Aitri.Inbox
{
    /// <summary>
    /// Die Listen des Job-Fensters: ausgeschlossene Ablageordner (je Eintrag Ordner relativ zum Ablageordner, „Unterordner einschließen“,
    /// entfernen; „+“ wählt einen Ordner der Ablage) und Sprachen der Texterkennung (je Eintrag ein Kürzel, entfernen; „+“ fügt eine Zeile an).
    /// Mit Haken stehen die Ordner in <see cref="InboxJob.Excluded"/> (Teilbaum), ohne in <see cref="InboxJob.ExcludedFolderOnly"/>; die Sprachen
    /// gehen mit „+“ verbunden nach <see cref="InboxJob.OcrLanguages"/>.
    /// </summary>
    public partial class JobWindow
    {
        sealed record ExcludedRow(Control Row, TextBox Box, CheckBox Subfolders);

        sealed record LanguageRow(Control Row, TextBox Box, TextBlock Name);

        readonly List<ExcludedRow> _excludedRows = new();
        readonly List<LanguageRow> _languageRows = new();

        /// <summary>Name einer gängigen Sprache von Tesseract (für die Anzeige neben dem Kürzel), sonst leer.</summary>
        static string LanguageName(string code) => code.ToLowerInvariant() switch
        {
            @"deu" => L.T("Deutsch"),
            @"eng" => L.T("Englisch"),
            @"fra" => L.T("Französisch"),
            @"ita" => L.T("Italienisch"),
            @"spa" => L.T("Spanisch"),
            @"nld" => L.T("Niederländisch"),
            @"pol" => L.T("Polnisch"),
            @"por" => L.T("Portugiesisch"),
            @"dan" => L.T("Dänisch"),
            @"swe" => L.T("Schwedisch"),
            @"ces" => L.T("Tschechisch"),
            @"tur" => L.T("Türkisch"),
            @"frk" => L.T("Fraktur"),
            _ => "",
        };

        // für Tests
        internal IReadOnlyList<(string Folder, bool Subfolders)> ExcludedEntries
            => _excludedRows.Select(r => ((r.Box.Text ?? "").Trim(), r.Subfolders.IsChecked == true)).ToList();

        internal IReadOnlyList<string> OcrLanguageEntries => _languageRows.Select(r => (r.Box.Text ?? "").Trim()).ToList();

        /// <summary>Wie „+“ mit gewähltem Ordner, aber den Ordner relativ zum Ablageordner gegeben (für Tests).</summary>
        internal void AddExcluded(string folder, bool subfolders)
        {
            AddExcludedRow(folder, subfolders, focus: false);
            ListsChanged();
        }

        internal void RemoveExcludedAt(int index) => RemoveExcluded(_excludedRows[index]);

        internal void SetExcludedSubfolders(int index, bool subfolders) => _excludedRows[index].Subfolders.IsChecked = subfolders;

        /// <summary>Ersetzt die Sprachen (für Tests).</summary>
        internal void SetOcrLanguages(params string[] codes)
        {
            foreach (LanguageRow r in _languageRows.ToList()) RemoveLanguage(r);
            foreach (string c in codes) AddLanguageRow(c, focus: false);
            ListsChanged();
        }

        internal void RemoveOcrLanguageAt(int index) => RemoveLanguage(_languageRows[index]);

        void WireLists()
        {
            ExcludedAdd.Click += (_, _) => _ = AddExcludedAsync();
            OcrLanguageAdd.Click += (_, _) =>
            {
                AddLanguageRow("", focus: true);
                ListsChanged();
            };
        }

        /// <summary>Beide Listen aus dem Entwurf (während <c>_updating</c>).</summary>
        void FillLists(InboxJob j)
        {
            foreach (ExcludedRow r in _excludedRows) ExcludedPanel.Children.Remove(r.Row);
            _excludedRows.Clear();
            foreach (string e in j.Excluded) AddExcludedRow(e, subfolders: true, focus: false);
            foreach (string e in j.ExcludedFolderOnly) AddExcludedRow(e, subfolders: false, focus: false);
            foreach (LanguageRow r in _languageRows) OcrLanguagesPanel.Children.Remove(r.Row);
            _languageRows.Clear();
            foreach (string code in SplitLanguages(j.OcrLanguages)) AddLanguageRow(code, focus: false);
            ShowLists();
        }

        static IEnumerable<string> SplitLanguages(string? text)
            => (text ?? "").Split('+').Select(x => x.Trim()).Where(x => x.Length > 0);

        /// <summary>Die Listen in <paramref name="j"/>: Ordner ohne Leerraum außen und ohne leere, doppelte nur einmal; Sprachen mit „+“ verbunden.</summary>
        void CopyLists(InboxJob j)
        {
            var sub = new List<string>();
            var only = new List<string>();
            foreach (ExcludedRow r in _excludedRows)
            {
                string folder = (r.Box.Text ?? "").Trim();
                if (folder.Length == 0) continue;
                List<string> into = r.Subfolders.IsChecked == true ? sub : only;
                if (!into.Contains(folder, StringComparer.Ordinal)) into.Add(folder);
            }
            j.Excluded = sub;
            j.ExcludedFolderOnly = only;
            j.OcrLanguages = string.Join(@"+", _languageRows.SelectMany(r => SplitLanguages(r.Box.Text)));
        }

        void ListsChanged()
        {
            ShowLists();
            if (_updating || _host == null) return;
            CopyLists(_draft);
        }

        void ShowLists()
        {
            ExcludedEmpty.IsVisible = _excludedRows.Count == 0;
            foreach (LanguageRow r in _languageRows) r.Name.Text = LanguageName((r.Box.Text ?? "").Trim());
            OcrLanguagesLabel.Target = _languageRows.Count > 0 ? _languageRows[0].Box : OcrLanguageAdd;
        }

        static Button RemoveButton(string name)
        {
            var b = new Button { Content = @"−", MinWidth = 32, HorizontalContentAlignment = HorizontalAlignment.Center };
            Avalonia.Automation.AutomationProperties.SetName(b, name);
            ToolTip.SetTip(b, name);
            return b;
        }

        ExcludedRow AddExcludedRow(string folder, bool subfolders, bool focus)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(@"*,Auto,Auto"), ColumnSpacing = 6 };
            var box = new TextBox { Text = folder, PlaceholderText = L.T("Ordner relativ zum Ablageordner, z. B. _Bilder") };
            Avalonia.Automation.AutomationProperties.SetName(box, L.T("Ausgeschlossener Ablageordner"));
            ToolTip.SetTip(box, L.T("Ordner relativ zum Ablageordner, z. B. _Bilder oder Alt\\2010"));
            var check = new CheckBox { Content = L.T("Unterordner einschließen"), IsChecked = subfolders, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(check, L.T("An: Der Ordner und alle Ordner darunter sind ausgeschlossen. Aus: nur dieser Ordner – seine Unterordner bleiben mögliche Ziele."));
            Button remove = RemoveButton(L.T("Ausgeschlossenen Ordner entfernen"));
            Grid.SetColumn(check, 1);
            Grid.SetColumn(remove, 2);
            grid.Children.Add(box);
            grid.Children.Add(check);
            grid.Children.Add(remove);
            var row = new ExcludedRow(grid, box, check);
            box.TextChanged += (_, _) => ListsChanged();
            check.IsCheckedChanged += (_, _) => ListsChanged();
            remove.Click += (_, _) => RemoveExcluded(row);
            box.IsReadOnly = _readOnly;
            check.IsEnabled = remove.IsEnabled = !_readOnly;
            _excludedRows.Add(row);
            ExcludedPanel.Children.Add(grid);
            if (focus) box.Focus(NavigationMethod.Tab);
            return row;
        }

        void RemoveExcluded(ExcludedRow row)
        {
            int at = _excludedRows.IndexOf(row);
            if (at < 0) return;
            _excludedRows.RemoveAt(at);
            ExcludedPanel.Children.Remove(row.Row);
            ListsChanged();
            if (_excludedRows.Count > 0) _excludedRows[Math.Min(at, _excludedRows.Count - 1)].Box.Focus(NavigationMethod.Tab);
            else ExcludedAdd.Focus(NavigationMethod.Tab);
        }

        LanguageRow AddLanguageRow(string code, bool focus)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var box = new TextBox { Text = code, Width = 120, PlaceholderText = L.T("z. B. deu") };
            Avalonia.Automation.AutomationProperties.SetName(box, L.T("Sprache der Texterkennung"));
            ToolTip.SetTip(box, L.T("Kürzel einer Sprache von Tesseract, z. B. deu, eng, fra, ita, spa, nld"));
            var name = new TextBlock { Classes = { @"muted" }, VerticalAlignment = VerticalAlignment.Center, MinWidth = 100 };
            Button remove = RemoveButton(L.T("Sprache entfernen"));
            panel.Children.Add(box);
            panel.Children.Add(name);
            panel.Children.Add(remove);
            var row = new LanguageRow(panel, box, name);
            box.TextChanged += (_, _) => ListsChanged();
            remove.Click += (_, _) => RemoveLanguage(row);
            box.IsReadOnly = _readOnly;
            remove.IsEnabled = !_readOnly;
            _languageRows.Add(row);
            OcrLanguagesPanel.Children.Add(panel);
            if (focus) box.Focus(NavigationMethod.Tab);
            return row;
        }

        void RemoveLanguage(LanguageRow row)
        {
            int at = _languageRows.IndexOf(row);
            if (at < 0) return;
            _languageRows.RemoveAt(at);
            OcrLanguagesPanel.Children.Remove(row.Row);
            ListsChanged();
            if (_languageRows.Count > 0) _languageRows[Math.Min(at, _languageRows.Count - 1)].Box.Focus(NavigationMethod.Tab);
            else OcrLanguageAdd.Focus(NavigationMethod.Tab);
        }

        /// <summary>„+“ bei den ausgeschlossenen Ordnern: einen Ordner wählen; er muss im Ablageordner liegen (nicht der Ablageordner selbst).</summary>
        async Task AddExcludedAsync()
        {
            if (_readOnly) return;
            string root = (ArchiveBox.Text ?? "").Trim();
            if (root.Length == 0)
            {
                ShowStatus(L.T("Bitte zuerst den Ablageordner angeben – ausgeschlossen werden Ordner darin."), error: true);
                ArchiveBox.Focus(NavigationMethod.Tab);
                return;
            }
            string? dir = await PickFolder(L.T("Ausgeschlossenen Ablageordner wählen"));
            if (dir == null || IsClosed) return;
            string? rel = RelativeToArchive(root, dir);
            if (rel == null)
            {
                ShowStatus(L.F("„{0}“ liegt nicht im Ablageordner „{1}“ – ausschließen lassen sich nur Ordner darin.", dir, root), error: true);
                return;
            }
            StringComparer names = _host?.Platform.Fs.NameComparer ?? StringComparer.OrdinalIgnoreCase;
            ExcludedRow? existing = _excludedRows.FirstOrDefault(r => names.Equals((r.Box.Text ?? "").Trim(), rel));
            if (existing != null)
            {
                existing.Box.Focus(NavigationMethod.Tab);
                ShowStatus(L.F("„{0}“ ist schon ausgeschlossen.", rel), error: false);
                return;
            }
            AddExcludedRow(rel, subfolders: true, focus: true);
            ListsChanged();
        }

        /// <summary>Der Ordner relativ zum Ablageordner (Trenner des Systems), null wenn er nicht darin liegt oder der Ablageordner selbst ist.</summary>
        string? RelativeToArchive(string root, string dir)
        {
            StringComparer names = _host?.Platform.Fs.NameComparer ?? StringComparer.OrdinalIgnoreCase;
            string r = FsPath.Normalize(FsPath.AnchorDrive(root)), d = FsPath.Normalize(FsPath.AnchorDrive(dir.Trim()));
            if (!FsPath.IsSameOrInside(r, d, names) || names.Equals(r, d)) return null;
            string rel = Path.GetRelativePath(r, d);
            return rel.Length == 0 || rel == @"." || rel.StartsWith(@"..", StringComparison.Ordinal) ? null : rel;
        }
    }
}
