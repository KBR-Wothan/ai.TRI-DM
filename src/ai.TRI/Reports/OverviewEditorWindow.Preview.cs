using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Reports
{
    /// <summary>
    /// Die Vorschau des Formulars: rechnet die Beschreibung, wie sie gerade im Formular steht, auf den schon geladenen Belegdaten
    /// (<see cref="CustomOverviews.Build"/> auf dem Thread-Pool, gedrosselt über <see cref="PreviewThrottle{T}"/>, höchstens alle 300 ms; ein
    /// veraltetes Ergebnis überschreibt nie ein neueres). Probleme stehen über, Hinweise unter der Tabelle – wie im Übersichtsfenster.
    /// </summary>
    public sealed partial class OverviewEditorWindow
    {
        /// <summary>Wartezeit nach einer Änderung, bevor die Vorschau neu rechnet (höchstens alle 300 ms).</summary>
        internal static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(300);

        readonly PreviewThrottle<OverviewResult> _preview;
        readonly string? _client;
        readonly Grid _previewHeader = new() { Margin = new Thickness(12, 0, 0, 4) };
        readonly ListBox _previewList = new();
        readonly TextBlock _previewState = new() { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        readonly TextBlock _previewProblems = new() { TextWrapping = TextWrapping.Wrap, Classes = { @"warning" }, IsVisible = false };
        readonly TextBlock _previewNotes = new() { TextWrapping = TextWrapping.Wrap, Classes = { "muted" }, Margin = new Thickness(0, 6, 0, 0) };
        Overviews.Data? _data;
        OverviewResult? _previewResult;
        int _previewRuns;

        // ---- für Tests ----

        /// <summary>Die Tabelle der zuletzt übernommenen Vorschau.</summary>
        internal ReportTable? PreviewTable => _previewResult?.Table;
        internal IReadOnlyList<string> PreviewProblems => _previewResult?.Problems ?? [];
        /// <summary>Gehört die gezeigte Vorschau zum aktuellen Formular (nichts mehr in Arbeit)?</summary>
        internal bool PreviewCurrent => _preview.Current;
        /// <summary>Wie oft die Vorschau gerechnet wurde (Drosselung).</summary>
        internal int PreviewRuns => _previewRuns;
        internal string PreviewState => _previewState.Text ?? "";
        internal ListBox PreviewList => _previewList;

        Control BuildPreview()
        {
            AutomationProperties.SetName(_previewList, L.T("Vorschau der Tabelle"));
            var panel = new DockPanel();
            var head = new StackPanel { Spacing = 2 };
            head.Children.Add(new Label { Content = L.T("Vorsc_hau"), Target = _previewList, FontWeight = FontWeight.SemiBold, Padding = new Thickness(0, 0, 0, 2) });
            head.Children.Add(_previewState);
            head.Children.Add(_previewProblems);
            DockPanel.SetDock(head, Dock.Top);
            panel.Children.Add(head);
            DockPanel.SetDock(_previewNotes, Dock.Bottom);
            panel.Children.Add(_previewNotes);
            var table = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(_previewHeader, Dock.Top);
            table.Children.Add(_previewHeader);
            table.Children.Add(_previewList);
            panel.Children.Add(new ScrollViewer
            {
                Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });
            _previewState.Text = L.T("Vorschau wird gerechnet …");
            return panel;
        }

        /// <summary>Ohne mitgegebene Daten: die Belegdaten im Hintergrund lesen, dann die Vorschau rechnen.</summary>
        async Task LoadDataAsync()
        {
            if (_host.Docs is not { } docs)
            {
                _previewState.Text = L.T("Ohne Belegdaten gibt es keine Vorschau.");
                return;
            }
            _loading = true;
            try
            {
                _data = await Task.Run(() => new Overviews.Data(docs.All(), docs.Tasks(), docs.Meters(), docs.Readings(), docs.FixedCosts(), docs.PaidShas()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _previewState.Text = L.F("Die Belegdaten ließen sich nicht lesen: {0}", e.Message);
                return;
            }
            finally
            {
                _loading = false;
            }
            if (!_isClosed) _preview.Schedule();
        }

        /// <summary>Liest das Formular (UI-Thread) und liefert die Rechnung dafür (Thread-Pool); ohne Daten null.</summary>
        Func<OverviewResult>? Snapshot()
        {
            if (_data is not { } data) return null;
            OverviewDef def = Pull();
            string? client = _client;
            DateOnly today = DateOnly.FromDateTime(DateTime.Today);
            return () =>
            {
                System.Threading.Interlocked.Increment(ref _previewRuns);
                return CustomOverviews.Build(def, data, client, today);
            };
        }

        void ApplyPreview(OverviewResult r)
        {
            _previewResult = r;
            OverviewWindow.RenderTable(r.Table, _previewHeader, _previewList);
            _previewProblems.Text = r.Problems.Count > 0 ? "⚠ " + string.Join("\n⚠ ", r.Problems) : "";
            _previewProblems.IsVisible = r.Problems.Count > 0;
            _previewNotes.Text = string.Join(" ", r.Table.Notes);
            _previewState.Classes.Set("error", false);
            _previewState.Text = _client == null ? L.F("{0} Zeilen – gerechnet aus den gespeicherten Belegdaten.", r.Table.Rows.Count)
                : L.F("{0} Zeilen – gerechnet aus den gespeicherten Belegdaten, Mandant {1}.", r.Table.Rows.Count, _client);
        }

        void PreviewWaiting() => _previewState.Text = _data == null ? L.T("Die Belegdaten werden gelesen …") : L.T("Vorschau wird gerechnet …");

        void PreviewFailed(Exception e)
        {
            _previewState.Text = L.F("Die Vorschau ließ sich nicht rechnen: {0}", e.Message);
            _previewState.Classes.Set("error", true);
        }
    }
}
