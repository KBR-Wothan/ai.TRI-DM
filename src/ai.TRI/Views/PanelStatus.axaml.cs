using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Aitri.Controls;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>
    /// Statuszeile eines Panels: „{0} von {1} markiert, {2}“ (bzw. „Wird gelesen …“), freier Platz des
    /// Laufwerks; darüber bei Bedarf der Fehler des letzten Ladens und – wenn der Ordner nicht antwortet – der Hinweis mit „Weiter
    /// warten“ (blendet ihn für dieses Laden aus) und „Abbrechen“ (<see cref="CancelRequested"/>). Ist die Liste unvollständig
    /// (<see cref="PanelTab.Partial"/>, nicht während des Lesens), steht dort „Unvollständig – Strg+R lädt neu“ (Taste aus
    /// <see cref="RefreshKey"/>) – in einer Liste nach Esc oder „Abbrechen“ „Von Ihnen abgebrochen … – Liste unvollständig“, mit nicht lesbaren Ordnern der Grund der Quelle
    /// (<see cref="PanelTab.IncompleteReason"/>).
    /// <para>
    /// Freier Platz: <see cref="IFileSystem.FreeSpace"/> läuft nie auf dem UI-Thread und höchstens einmal gleichzeitig (ein hängendes
    /// Laufwerk staut nichts auf). Abgefragt wird nach einem Ordnerwechsel, auf Wunsch (<see cref="RefreshFreeSpace"/>, z. B. nach
    /// einem Auftrag) und sonst höchstens alle 5 s.
    /// </para>
    /// </summary>
    public partial class PanelStatus : UserControl
    {
        const long FreeSpaceIntervalMs = 5000;

        IFileSystem? _fs;
        PanelTab? _tab;
        PanelTab? _waitDismissed;     // "Weiter warten" für diesen Tab, solange er nicht antwortet
        string? _wantPath;            // Ordner, dessen freier Platz gezeigt werden soll
        string? _shownFor;            // Ordner, für den FreeText gilt
        long _freeBytes = -1;         // was FreeText zeigt (-1: nichts)
        bool _busy, _again;
        long _lastQuery = long.MinValue / 2;

        public PanelStatus()
        {
            InitializeComponent();
            WaitButton.Click += (_, _) =>
            {
                _waitDismissed = _tab;
                SlowNotice.IsVisible = false;
            };
            CancelButton.Click += (_, _) => CancelRequested?.Invoke();
        }

        /// <summary>„Abbrechen“ im Hinweis.</summary>
        public event Action? CancelRequested;

        /// <summary>Anzeige der Taste für „Neu laden“ (z. B. "Strg+R"); null bzw. ohne Taste nur „Unvollständig“.</summary>
        public Func<string?>? RefreshKey { get; set; }

        public void Init(IFileSystem fs) => _fs = fs;

        /// <summary>Sprache umgeschaltet: freien Platz in der neuen Sprache (ohne neue Abfrage); den Rest setzt das nächste <see cref="Update"/>.</summary>
        public void Retranslate() => ShowFree(_freeBytes);

        /// <summary>Zeigt den Zustand des Tabs (UI-Thread; billig, darf bei jeder Änderung laufen).</summary>
        public void Update(PanelTab tab)
        {
            _tab = tab;
            DirectoryView v = tab.View;
            bool loading = tab.State is LoadState.Loading or LoadState.Slow;
            if (tab.State != LoadState.Slow && ReferenceEquals(_waitDismissed, tab)) _waitDismissed = null;
            SlowNotice.IsVisible = tab.State == LoadState.Slow && !ReferenceEquals(_waitDismissed, tab);

            bool failed = tab.State == LoadState.Failed && !string.IsNullOrEmpty(tab.Error);
            ErrorText.IsVisible = failed;
            ErrorText.Text = failed ? tab.Error : null;

            bool partial = tab.Partial && !loading;
            PartialNotice.IsVisible = partial;
            PartialText.Text = !partial ? null
                : tab.IsList && tab.Cancelled ? CancelledText()   // Esc oder „Abbrechen“ beim Einlesen einer Liste: die Teilliste bleibt
                : tab.IsList && tab.IncompleteReason is { } reason ? reason                  // z. B. ein Ordner der flachen Ansicht war nicht lesbar
                : RefreshKey?.Invoke() is { Length: > 0 } key ? L.F("Unvollständig – {0} lädt neu", key) : L.T("Unvollständig");

            if (loading) SummaryText.Text = L.T("Wird gelesen …");
            else if (tab.State == LoadState.Failed) SummaryText.Text = "";   // Lesefehler: keine Auswahlsumme ("0 von 0 markiert"), die Fehlermeldung steht daneben
            else if (v.AllCount == 0) SummaryText.Text = L.T("leer");
            else
            {
                SelectionSummary s = v.Summary();
                SummaryText.Text = L.F("{0} von {1} markiert, {2}", s.Marked, s.Total, Format.Size(s.MarkedBytes, FileColumns.Culture));
                if (tab.Measuring) SummaryText.Text += " – " + L.T("Ordnergrößen werden berechnet (Esc bricht ab)");
            }
            RequestFreeSpace(tab.FolderPath, force: false);   // im zip: der Ordner, in dem es liegt (nie der virtuelle Pfad)
        }

        /// <summary>
        /// Eine von Hand abgebrochene Liste: sagt, wodurch (nur Esc oder „Abbrechen“ brechen ab – es gibt kein Zeit- oder Trefferlimit) und wie
        /// es weitergeht. Ein Abbruch, den niemand angefordert hat, kommt hier nicht an: er ist ein Fehler mit Grund (<c>PanelTab.Unexpected</c>).
        /// </summary>
        string CancelledText() => RefreshKey?.Invoke() is { Length: > 0 } key
            ? L.F("Von Ihnen abgebrochen (Esc oder „Abbrechen“) – Liste unvollständig, {0} startet neu", key)
            : L.T("Von Ihnen abgebrochen (Esc oder „Abbrechen“) – Liste unvollständig");

        /// <summary>Freien Platz neu abfragen (z. B. nachdem ein Auftrag fertig ist).</summary>
        public void RefreshFreeSpace()
        {
            if (_tab != null) RequestFreeSpace(_tab.FolderPath, force: true);
        }

        void RequestFreeSpace(string path, bool force)
        {
            if (_fs == null || string.IsNullOrEmpty(path)) return;
            bool changed = _wantPath == null || !_fs.NameComparer.Equals(path, _wantPath);
            if (!changed && !force && Environment.TickCount64 - _lastQuery < FreeSpaceIntervalMs) return;
            if (changed && (_shownFor == null || !_fs.NameComparer.Equals(FsPath.Root(path), FsPath.Root(_shownFor))))
                ShowFree(-1);   // anderes Laufwerk: den alten Wert nicht stehen lassen
            _wantPath = path;
            if (_busy)
            {
                _again = true;
                return;
            }
            _ = QueryAsync(path);
        }

        async Task QueryAsync(string path)
        {
            _busy = true;
            _lastQuery = Environment.TickCount64;
            IFileSystem fs = _fs!;
            long bytes;
            try { bytes = await Task.Run(() => fs.FreeSpace(path)); }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: die Statuszeile zeigt dann einfach keinen freien Platz
                Trace.TraceWarning("PanelStatus: FreeSpace(" + path + "): " + ex.GetType().Name + ": " + ex.Message);
                bytes = -1;
            }
            _busy = false;
            if (_wantPath != null && _fs!.NameComparer.Equals(path, _wantPath))
            {
                ShowFree(bytes);
                _shownFor = path;
            }
            if (_again || (_wantPath != null && !_fs!.NameComparer.Equals(path, _wantPath)))
            {
                _again = false;
                if (_wantPath != null) _ = QueryAsync(_wantPath);
            }
        }

        void ShowFree(long bytes)
        {
            _freeBytes = bytes;
            FreeText.Text = bytes >= 0 ? L.F("{0} frei", Format.Size(bytes, FileColumns.Culture)) : "";
        }
    }
}
