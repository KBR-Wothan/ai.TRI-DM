using System;
using System.Collections.Generic;
using Aitri.Controls;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Eigenschaften eines Eintrags im zip (Alt+Enter, Konzept 5.1) – die eigene Anzeige statt des Eigenschaftenfensters von Windows: Pfad im
    /// zip, Archiv, Größe entpackt und gepackt (bei Ordnern die Summe ihrer Dateien), Datum, verschlüsselt ja/nein. Alles aus dem
    /// Inhaltsverzeichnis im Speicher, ohne Dateizugriff. Enter und Esc schließen.
    /// </summary>
    public partial class ZipEntryInfoDialog : Overlay
    {
        readonly List<(string Label, string Value)> _rows = new();

        public ZipEntryInfoDialog()
        {
            InitializeComponent();
            CloseButtonCtl.Click += (_, _) => Close(true);
        }

        public ZipEntryInfoDialog(ZipNode node, string displayPath) : this()
        {
            string title = L.F("Eigenschaften: {0}", node.Name);
            AutomationProperties.SetName(this, title);
            NameBlock.Text = title;
            var culture = FileColumns.Culture;
            Add(L.T("Pfad im zip"), node.Inner);
            Add(L.T("Archiv"), displayPath);
            Add(L.T("Art"), node.IsDir ? L.T("Ordner") : L.T("Datei"));
            Add(L.T("Größe entpackt"), Format.Size(node.Size, culture));
            Add(L.T("Größe gepackt"), Format.Size(node.PackedSize, culture));
            Add(L.T("Geändert"), node.ModifiedUtc > DateTime.MinValue ? Format.Date(node.ModifiedUtc, culture) : "");
            if (!node.IsDir) Add(L.T("Verschlüsselt"), node.Encrypted ? L.T("ja") : L.T("nein"));
        }

        /// <summary>Die gezeigten Zeilen (Beschriftung, Wert) – für Tests.</summary>
        internal IReadOnlyList<(string Label, string Value)> Lines => _rows;

        public override void FocusInitial() => CloseButtonCtl.Focus(NavigationMethod.Tab);

        void Add(string label, string value)
        {
            int row = _rows.Count;
            _rows.Add((label, value));
            Rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = new TextBlock { Text = label };
            l.Classes.Add("muted");
            var v = new SelectableTextBlock { Text = value, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            Grid.SetRow(l, row);
            Grid.SetRow(v, row);
            Grid.SetColumn(v, 1);
            Rows.Children.Add(l);
            Rows.Children.Add(v);
        }
    }
}
