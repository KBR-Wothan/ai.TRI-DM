using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>
    /// „Marke der Stände …“ (Jobs immer änderbar, Schlussprüfung B-M10): welche Stände einer verbundenen Sicherung setzt dieser Job fort? Zur Wahl
    /// stehen die Marken der Stände dort und die eigene Marke des Jobs; vorgewählt ist die gemerkte. Ergebnis über <c>ShowDialog&lt;string?&gt;</c>:
    /// die gewählte Marke, null = abgebrochen oder unverändert. Liest und schreibt nichts.
    /// </summary>
    public sealed class TagChoiceDialog : Window
    {
        readonly ComboBox _tags = new() { MinWidth = 360 };
        readonly Button _ok = new() { Content = L.T("_Übernehmen"), IsDefault = true, Classes = { "accent" } };
        readonly Button _cancel = new() { Content = L.T("Ab_brechen"), IsCancel = true };
        readonly TextBlock _warning = EncryptionUi.Message();
        readonly List<string> _values;
        readonly string _current;

        public TagChoiceDialog(string targetName, RepoTags tags)
        {
            ArgumentNullException.ThrowIfNull(tags);
            _current = tags.Current;
            Title = L.T("Marke der Stände");
            EncryptionUi.Dress(this, 560, 320);
            _values = tags.Tags.Concat([tags.Current, tags.Own]).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();
            IReadOnlyDictionary<string, string> others = tags.Others ?? new Dictionary<string, string>();
            _tags.ItemsSource = _values.Select(t => t == tags.Own ? L.F("{0} (eigene Marke dieses Jobs)", t)
                : others.TryGetValue(t, out string? job) ? L.F("{0} (gehört zum Job „{1}“)", t, job) : t).ToList();
            _tags.SelectedIndex = _values.IndexOf(tags.Current);
            AutomationProperties.SetName(_tags, L.T("Marke der Stände"));
            var p = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            p.Children.Add(EncryptionUi.Text(L.F("Die Sicherung am Ort von „{0}“ ist mit diesem Job verbunden. Die Marke legt fest, welche Stände er fortsetzt; teilen sich mehrere Jobs die Sicherung, hat jeder seine eigene.", targetName)));
            p.Children.Add(EncryptionUi.Field(L.T("_Marke:"), _tags));
            p.Children.Add(EncryptionUi.Hint(L.T("Eine andere Marke ändert die Befehle auf dem Notfallblatt: Danach ist das Notfallblatt neu zu erzeugen und zu bestätigen. Am Ziel ändert sich nichts.")));
            p.Children.Add(_warning);
            _tags.SelectionChanged += (_, _) =>
            {
                _ok.IsEnabled = Chosen() is { } c && c != _current;
                // die Marke eines anderen Jobs: beide setzten dieselben Stände fort, „restore latest“ holte den neuesten eines der beiden (Review 0.8.1 M3)
                _warning.Text = Chosen() is { } w && w != _current && others.TryGetValue(w, out string? owner)
                    ? L.F("Unter dieser Marke sichert schon der Job „{0}“. Beide Jobs setzten dann dieselben Stände fort, und „restore latest“ auf dem Notfallblatt holte den neuesten Stand eines der beiden. Nur wählen, wenn dieser Job den anderen ablöst.", owner)
                    : "";
            };
            _ok.IsEnabled = false;
            _ok.Click += (_, _) =>
            {
                if (Chosen() is { } c && c != _current) Close(c);
            };
            _cancel.Click += (_, _) => Close(null);
            var dock = new DockPanel();
            var buttons = EncryptionUi.Buttons(_ok, _cancel);
            buttons.Margin = new Thickness(16, 0, 16, 16);
            DockPanel.SetDock(buttons, Dock.Bottom);
            dock.Children.Add(buttons);
            dock.Children.Add(new ScrollViewer { Content = p });
            Content = dock;
            Opened += (_, _) => _tags.Focus();
        }

        string? Chosen() => _tags.SelectedIndex >= 0 && _tags.SelectedIndex < _values.Count ? _values[_tags.SelectedIndex] : null;

        /// <summary>Nur für Tests: Auswahl und Knöpfe.</summary>
        internal (ComboBox Tags, Button Ok, Button Cancel, TextBlock Warning) Parts => (_tags, _ok, _cancel, _warning);
    }
}
