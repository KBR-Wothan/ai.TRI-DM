using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Viewer;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>
    /// Schnellansicht (Strg+Q) eines Panels: zeigt statt der Liste die Datei, der das aktive Panel mit dem Cursor folgt, in der
    /// schreibgeschützten <see cref="ViewerView"/>; bei einem Ordner dessen Anzahl und Größe (<see cref="FolderSummary"/>, im Hintergrund),
    /// bei ".." oder leerer Liste einen Hinweis. <see cref="Follow"/> wartet <see cref="Delay"/>, bevor geladen wird – wer schnell
    /// scrollt, lädt nicht jede Datei –, und jeder neue Aufruf bricht das Laden und Messen davor ab; ein verspätetes Ergebnis überschreibt
    /// nie ein neueres. Das Dateisystem wird nur im Hintergrund angefasst (ViewerView und FolderSummary lesen dort).
    /// </summary>
    public partial class QuickView : UserControl
    {
        /// <summary>So lange bleibt der Cursor stehen, bevor die Schnellansicht lädt.</summary>
        public static TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(120);

        readonly List<string> _loaded = new();
        IFileSystem? _fs;
        CancellationTokenSource? _cts;
        string? _zipFile;      // gezeigte Kopie eines zip-Eintrags im Temp-Ordner (gelöscht beim nächsten Eintrag bzw. Stop)
        ZipTemp? _zipTemp;
        bool _hasTarget;
        string? _target;
        bool _targetIsDir;

        public QuickView()
        {
            InitializeComponent();
        }

        /// <summary>Dateisystem zum Lesen; einmal vor dem ersten <see cref="Follow"/>.</summary>
        public void Init(IFileSystem fs)
        {
            _fs = fs;
            Viewer.Init(fs);
        }

        /// <summary>Die Dateien, deren Laden begonnen wurde, in der Reihenfolge (für Tests: schnelles Scrollen lädt nicht jede).</summary>
        public IReadOnlyList<string> LoadedPaths => _loaded;

        /// <summary>Überschrift des Hinweises (Name des Ordners); "" ohne Hinweis.</summary>
        public string InfoTitle => InfoTitleText.Text ?? "";

        /// <summary>Text des Hinweises (Ordnergröße, Meldung); "" ohne Hinweis.</summary>
        public string InfoText => InfoDetailText.Text ?? "";

        /// <summary>Statt einer Datei wird ein Hinweis gezeigt (Ordner, "..", Fehler).</summary>
        public bool IsInfoVisible => Info.IsVisible;

        /// <summary>
        /// Dem Eintrag unter dem Cursor folgen: <paramref name="path"/> (null = nichts zu zeigen, ".." oder leere Liste). Gleiches Ziel wie
        /// zuletzt: nichts. Sonst wird das Laufende abgebrochen, und nach <see cref="Delay"/> geladen.
        /// </summary>
        public void Follow(string? path, bool isDir)
        {
            if (_fs == null) throw new InvalidOperationException("QuickView.Init fehlt");
            if (_hasTarget && _target == path && (path == null || _targetIsDir == isDir)) return;
            _hasTarget = true;
            _target = path;
            _targetIsDir = isDir;
            _cts?.Cancel();
            var cts = new CancellationTokenSource();
            _cts = cts;
            _ = RunAsync(path, isDir, cts.Token);
        }

        /// <summary>
        /// Im zip (Konzept 5.1) dem Eintrag <paramref name="node"/> unter dem virtuellen Pfad <paramref name="path"/> folgen: eine Datei bis
        /// <see cref="ZipTemp.QuickViewLimit"/> wird nach der Wartezeit in den Temp-Ordner entpackt (im Hintergrund) und gezeigt, die Kopie beim
        /// nächsten Eintrag bzw. <see cref="Stop"/> wieder gelöscht; ein Ordner zeigt Anzahl und Größe aus dem Inhaltsverzeichnis, ein
        /// verschlüsselter oder zu großer Eintrag einen Hinweis.
        /// </summary>
        public void FollowZip(string? path, ZipSource zip, ZipNode? node, ZipTemp temp)
        {
            if (_fs == null) throw new InvalidOperationException("QuickView.Init fehlt");
            bool isDir = node?.IsDir ?? false;
            if (_hasTarget && _target == path && (path == null || _targetIsDir == isDir)) return;
            _hasTarget = true;
            _target = path;
            _targetIsDir = isDir;
            _cts?.Cancel();
            var cts = new CancellationTokenSource();
            _cts = cts;
            _ = RunZipAsync(path, zip, node, temp, cts.Token);
        }

        /// <summary>Beendet das Folgen: alles Laufende abbrechen, Datei freigeben, Anzeige leeren.</summary>
        public void Stop()
        {
            _cts?.Cancel();
            _cts = null;
            _hasTarget = false;
            _target = null;
            Viewer.Clear();
            DropTemp();
            ShowInfo("", "");
            SetInfoVisible(false);
        }

        /// <summary>Die gezeigte Kopie eines zip-Eintrags (nach dem Leeren der Anzeige) im Hintergrund löschen.</summary>
        void DropTemp()
        {
            if (_zipFile is not { } file || _zipTemp is not { } temp) return;
            _zipFile = null;
            Viewer.Clear();
            _ = Task.Run(() => temp.Release(file));
        }

        async Task RunZipAsync(string? path, ZipSource zip, ZipNode? node, ZipTemp temp, CancellationToken ct)
        {
            try
            {
                if (path == null || node == null)
                {
                    DropTemp();
                    Viewer.Clear();
                    ShowInfo("", L.T("Nichts zum Anzeigen."));
                    return;
                }
                await Task.Delay(Delay, ct);
                ct.ThrowIfCancellationRequested();
                DropTemp();
                var culture = FileColumns.Culture;
                if (node.IsDir)
                {
                    Viewer.Clear();
                    (long size, _, int files) = zip.Tree?.SizeOf(node.Inner) ?? (0, 0, 0);
                    ShowInfo(node.Name, L.F("Dateien: {0}, Größe: {1}", files, Format.Size(size, culture)));
                    return;
                }
                if (node.Encrypted || node.Size > temp.QuickViewLimit)
                {
                    Viewer.Clear();
                    ShowInfo(node.Name, node.Encrypted ? ZipTemp.EncryptedError(node.Name, path).Message
                        : L.F("Größer als {0} – mit F3 ansehen.", Format.Size(temp.QuickViewLimit, culture)));
                    return;
                }
                string file = await temp.ExtractAsync(zip, node, ct, temp.QuickViewLimit);
                if (ct.IsCancellationRequested)
                {
                    _ = Task.Run(() => temp.Release(file));   // inzwischen ein anderer Eintrag: die Kopie wird nicht gebraucht
                    return;
                }
                _zipFile = file;
                _zipTemp = temp;
                SetInfoVisible(false);
                _loaded.Add(file);
                await Viewer.ShowAsync(file, ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (!ct.IsCancellationRequested) ShowInfo(node?.Name ?? "", L.F("Nicht lesbar: {0}", e.Message));
            }
        }

        async Task RunAsync(string? path, bool isDir, CancellationToken ct)
        {
            try
            {
                if (path == null)
                {
                    DropTemp();
                    Viewer.Clear();
                    ShowInfo("", L.T("Nichts zum Anzeigen."));
                    return;
                }
                await Task.Delay(Delay, ct);
                ct.ThrowIfCancellationRequested();   // Timer schon gefeuert, Fortsetzung wartete in der Warteschlange: nicht mehr gültig
                DropTemp();
                string name = FsPath.Name(path);
                if (isDir)
                {
                    Viewer.Clear();
                    ShowInfo(name, L.T("Wird gemessen …"));
                    (int files, int folders, long bytes, bool incomplete) = await FolderSummary.MeasureAsync(_fs!, path, ct);
                    ct.ThrowIfCancellationRequested();
                    string size = Format.Size(bytes, FileColumns.Culture);
                    ShowInfo(name, incomplete
                        ? L.F("Dateien: mindestens {0}, Ordner: mindestens {1}, Größe: mindestens {2} (nicht alles lesbar)", files, folders, size)
                        : L.F("Dateien: {0}, Ordner: {1}, Größe: {2}", files, folders, size));
                    return;
                }
                SetInfoVisible(false);
                _loaded.Add(path);
                await Viewer.ShowAsync(path, ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                // ein Ordner, den es nicht mehr gibt oder der sich nicht lesen lässt: Meldung statt Absturz (nur wenn das Ziel noch gilt)
                if (!ct.IsCancellationRequested) ShowInfo(path == null ? "" : FsPath.Name(path), L.F("Nicht lesbar: {0}", e.Message));
            }
        }

        void ShowInfo(string title, string text)
        {
            InfoTitleText.Text = title;
            InfoDetailText.Text = text;
            InfoTitleText.IsVisible = title.Length > 0;
            SetInfoVisible(text.Length > 0 || title.Length > 0);
        }

        void SetInfoVisible(bool on)
        {
            Info.IsVisible = on;
            Viewer.IsVisible = !on;
        }
    }
}
