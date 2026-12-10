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
    /// (Name, Endung, Größe, Geändert, Erstellt, Attribute); „Name“ ist immer an und nicht abwählbar. Jede Änderung meldet sofort die neue
    /// Auswahl (in dieser Reihenfolge); der Aufrufer wendet sie an und speichert. Leertaste schaltet, Enter (Standardknopf) und Esc schließen.
    /// </summary>
    public partial class ColumnsDialog : Overlay
    {
        readonly Dictionary<string, CheckBox> _boxes;
        Action<IReadOnlyList<string>> _changed = _ => { };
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
            };
            foreach (CheckBox box in _boxes.Values) box.IsCheckedChanged += (_, _) => OnChanged();
            CloseButton.Click += (_, _) => Cancel();
        }

        /// <param name="visible">Die gezeigten Spalten (<see cref="AppSettings.Columns"/>).</param>
        /// <param name="changed">Neue Auswahl nach jeder Änderung (UI-Thread): anwenden und speichern.</param>
        public ColumnsDialog(IEnumerable<string> visible, Action<IReadOnlyList<string>> changed) : this()
        {
            _changed = changed;
            var shown = new HashSet<string>(visible, StringComparer.OrdinalIgnoreCase);
            _updating = true;
            try
            {
                foreach ((string id, CheckBox box) in _boxes) box.IsChecked = id == FileColumns.Name || shown.Contains(id);
            }
            finally { _updating = false; }
        }

        // für Tests
        internal IReadOnlyList<string> Ids => FileColumns.All;
        internal CheckBox Box(string id) => _boxes[id];

        /// <summary>Fokus auf die erste abwählbare Spalte.</summary>
        public override void FocusInitial() => ExtBox.Focus(NavigationMethod.Tab);

        void OnChanged()
        {
            if (_updating) return;
            _changed(FileColumns.All.Where(id => _boxes[id].IsChecked == true).ToList());
        }
    }
}
