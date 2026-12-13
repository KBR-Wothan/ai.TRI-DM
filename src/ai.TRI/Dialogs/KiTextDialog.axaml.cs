using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Ergebnis einer KI-Funktion als reiner Text, nie ausgeführt: Überschrift, Text (schreibgeschützt, mit den Pfeiltasten blätterbar,
    /// Fokus beim Öffnen), Stichpunkte, ein Hinweis (z. B. „Gekürzt: …“) und „Gesendet: …“ (was an welchen Anbieter ging). „Kopieren“
    /// (Alt+K) legt Text und Stichpunkte in die Zwischenablage, das Fenster bleibt offen; „Schließen“ (Standard) und Esc schließen. Tab
    /// erreicht beide Knöpfe; für Bildschirmleser heißt das Fenster wie seine Überschrift. Genutzt von Zusammenfassen und Fehler erklären.
    /// </summary>
    public partial class KiTextDialog : Overlay
    {
        readonly string _text;
        readonly List<string> _points;

        public KiTextDialog()
        {
            InitializeComponent();
            _text = "";
            _points = new List<string>();
            CloseButton.Click += (_, _) => Close(true);
            CopyButton.Click += async (_, _) =>
            {
                if (CopyAction is { } copy) await copy(CopyText);
            };
        }

        /// <param name="heading">Überschrift (übersetzt).</param>
        /// <param name="text">Der Text der KI, schon bereinigt.</param>
        /// <param name="points">Stichpunkte, schon bereinigt (ohne Aufzählungszeichen).</param>
        /// <param name="note">Hinweis (übersetzt) oder null.</param>
        /// <param name="sentLine">„Gesendet: …“ (übersetzt).</param>
        public KiTextDialog(string heading, string text, IReadOnlyList<string> points, string? note, string sentLine) : this()
        {
            _text = text;
            _points = points.ToList();
            HeadingBlock.Text = heading;
            AutomationProperties.SetName(this, heading);
            BodyBox.Text = text;
            // eine Liste mit je einem Eintrag je Stichpunkt (für Bildschirmleser „Eintrag n von m“, der Name ist der Stichpunkt selbst)
            var items = new List<TextBlock>();
            foreach (string p in _points)
            {
                var item = new TextBlock { Text = @"• " + p, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Avalonia.Thickness(0, 2) };
                AutomationProperties.SetName(item, p);
                items.Add(item);
            }
            PointsList.ItemsSource = items;
            if (!string.IsNullOrEmpty(note))
            {
                NoteBlock.Text = note;
                NoteBlock.IsVisible = true;
            }
            SentBlock.Text = sentLine;
        }

        /// <summary>
        /// Was „Kopieren“ tut (legt den übergebenen Text in die Zwischenablage und meldet es); gesetzt vom Aufrufer, der Zugriff auf die
        /// Zwischenablage und die Meldungszeile hat. Ohne tut der Knopf nichts.
        /// </summary>
        internal Func<string, Task>? CopyAction { get; set; }

        /// <summary>Text und Stichpunkte, wie sie kopiert werden: der Text, eine Leerzeile, dann je Stichpunkt eine Zeile mit „• “.</summary>
        internal string CopyText => _points.Count == 0
            ? _text
            : _text + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, _points.Select(p => @"• " + p));

        // für Tests
        internal string Heading => HeadingBlock.Text ?? "";
        internal string BodyText => BodyBox.Text ?? "";
        internal IReadOnlyList<string> PointTexts => _points;
        internal ItemsControl PointItems => PointsList;
        internal string NoteText => NoteBlock.IsVisible ? NoteBlock.Text ?? "" : "";
        internal string SentText => SentBlock.Text ?? "";

        public override void FocusInitial() => BodyBox.Focus(NavigationMethod.Tab);
    }
}
