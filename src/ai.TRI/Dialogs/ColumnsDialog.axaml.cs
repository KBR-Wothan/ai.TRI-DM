using System;
using System.Collections.Generic;
using System.Linq;
using Aitri.Controls;
using Avalonia.Controls;
using Avalonia.Input;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Spaltenauswahl (Befehl view.columns) als Überlagerung: je Spalte ein Kästchen in der festen Reihenfolge von <see cref="FileColumns.All"/>
    /// (Name, Endung, Größe, Geändert, Erstellt, Attribute), in einem Listen-Tab (<c>list</c>) <see cref="FileColumns.ListAll"/> mit „Ordner“
    /// und „Fundstelle“; „Name“ ist immer an und nicht abwählbar. Jede Änderung meldet sofort die neue Auswahl (gezeigte Spalten in ihrer
    /// bisherigen Reihenfolge, neu gewählte in der des Dialogs dahinter); der Aufrufer wendet sie an und speichert. Leertaste schaltet, Enter
    /// (Standardknopf) und Esc schließen.
    /// </summary>
    public partial class ColumnsDialog : Overlay
    {
        readonly Dictionary<string, CheckBox> _boxes;
        Action<IReadOnlyList<string>> _changed = _ => { };
        IReadOnlyList<string> _ids = FileColumns.All;
        List<string> _order = FileColumns.All.ToList();
        bool _updating;

        public ColumnsDialog()
        {
            InitializeComponent();
            _boxes = new Dictionary<string, CheckBox>(StringComparer.Ordinal)
            {
                [FileColumns.Name] = NameBox,
                [FileColumns.Ext] = ExtBox,
                [FileColumns.Size] = SizeBox,
                [FileColumns.Modified] = ModifiedBox,
                [FileColumns.Created] = CreatedBox,
                [FileColumns.Attributes] = AttributesBox,
                [FileColumns.Folder] = FolderBox,
                [FileColumns.Hit] = HitBox,
            };
            foreach (CheckBox box in _boxes.Values) box.IsCheckedChanged += (_, _) => OnChanged();
            CloseButton.Click += (_, _) => Cancel();
        }

        /// <param name="visible">Die gezeigten Spalten (<see cref="AppSettings.Columns"/> bzw. <see cref="AppSettings.ListColumns"/>).</param>
        /// <param name="changed">Neue Auswahl nach jeder Änderung (UI-Thread): anwenden und speichern.</param>
        /// <param name="list">Spalten der Listen-Tabs: dazu „Ordner“ und „Fundstelle“.</param>
        public ColumnsDialog(IEnumerable<string> visible, Action<IReadOnlyList<string>> changed, bool list = false) : this()
        {
            _changed = changed;
            _ids = list ? FileColumns.ListAll : FileColumns.All;
            // eine von Hand bearbeitete settings.json darf leere, unbekannte oder anders geschriebene Einträge haben (wie FileColumns.SetVisible)
            List<string> given = visible.Select(v => (v ?? "").Trim().ToLowerInvariant()).Where(_ids.Contains).Distinct().ToList();
            var shown = new HashSet<string>(given, StringComparer.Ordinal);
            // Reihenfolge beim Melden: „Name“ vorn (wie FileColumns), die gezeigten wie bisher, dahinter die übrigen in der Reihenfolge des Dialogs
            _order = given;
            if (!_order.Contains(FileColumns.Name)) _order.Insert(0, FileColumns.Name);
            _order.AddRange(_ids.Where(id => !_order.Contains(id)));
            _updating = true;
            try
            {
                foreach ((string id, CheckBox box) in _boxes)
                {
                    box.IsVisible = _ids.Contains(id);
                    box.IsChecked = id == FileColumns.Name || shown.Contains(id);
                }
            }
            finally { _updating = false; }
        }

        // für Tests
        internal IReadOnlyList<string> Ids => _ids;
        internal CheckBox Box(string id) => _boxes[id];

        /// <summary>Fokus auf die erste abwählbare Spalte.</summary>
        public override void FocusInitial() => ExtBox.Focus(NavigationMethod.Tab);

        void OnChanged()
        {
            if (_updating) return;
            _changed(_order.Where(id => _boxes[id].IsChecked == true).ToList());
        }
    }
}
