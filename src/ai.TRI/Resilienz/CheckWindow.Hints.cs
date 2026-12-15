using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Resilienz;
using Avalonia.Threading;

namespace Aitri.Views
{
    /// <summary>
    /// KI-Aufräum-Hinweise im Prüffenster (Stand 6): „Weitere Prüfungen ▾ › KI-Aufräum-Hinweise …“ bzw. <c>check.kiHints</c>. Die Dateien der
    /// Auswahl werden im Hintergrund gesammelt, höchstens 400 ausgewählt (<see cref="CleanupHints.Select"/>) und nur mit Namen und Merkmalen über
    /// die gemeinsame KI-Oberfläche gesendet (Zustimmungsdialog, Meldungen); die geprüfte Antwort ersetzt die Hinweise des vorigen Laufs im
    /// angezeigten Ergebnis, die übrigen Befunde bleiben. Der ganze Ablauf hält das Fenster beschäftigt (<see cref="HoldAsync"/>); Esc bzw.
    /// „Abbrechen“ bricht auch die Anfrage ab. Geändert wird hier nichts – erst „Bereinigen“ mit Markierung.
    /// </summary>
    public sealed partial class CheckWindow
    {
        bool _hintsPending;   // check.kiHints: die Hinweise holen, sobald die Auswahl eingelesen ist

        /// <summary>Ergebnis eines Hinweislaufs: die Hinweise (mit Auswahl und verworfenen Antworten) oder eine Meldung, dass nichts geändert wurde.</summary>
        sealed record HintOutcome(IReadOnlyList<CleanupHint>? Hints, HintSelection? Selection, int Dropped, string? Message, bool Error, int Unreadable = 0);

        /// <summary>
        /// <c>check.kiHints</c>: die Hinweise holen, sobald das Einlesen der (neuen) Auswahl fertig ist; ist schon ein Ergebnis da und das Fenster
        /// frei, gleich. Scheitert das Einlesen oder wird es abgebrochen (auch mit unvollständigem Ergebnis), entfällt der Auftrag (die Meldung
        /// dazu steht schon da).
        /// </summary>
        public void StartHints()
        {
            _hintsPending = true;
            if (Idle && _result != null) Dispatcher.UIThread.Post(StartPendingHints, DispatcherPriority.Background);
        }

        void StartPendingHints()
        {
            if (!_hintsPending || _closed || !Idle) return;   // noch beschäftigt: das Ende dieser Arbeit startet erneut
            _hintsPending = false;
            // nur nach vollständigem Einlesen: Esc beim Einlesen (Ergebnis „abgebrochen“) bricht auch die Hinweise ab, es wird nichts gesendet
            if (_result is { Cancelled: false }) Run(HintsAsync);
        }

        /// <summary>
        /// Ein Hinweislauf: Abfrage der Auswahl, Dateien sammeln (Hintergrund), auswählen, senden, Antwort prüfen, anzeigen. Bei Abbruch, abgelehnter
        /// Zustimmung, Fehler oder unbrauchbarer Antwort bleibt die Befundliste, wie sie ist.
        /// </summary>
        async Task HintsAsync()
        {
            IReadOnlyList<string> paths = _paths;
            if (_closed || paths.Count == 0 || !Idle) return;
            if (!_host.KiAvailable(KiFeature.CleanupHints))
            {
                ShowStatus(NotConfigured, error: true);
                return;
            }
            string language = L.Current == @"en" ? @"English" : @"German";
            HintOutcome? o = await HoldAsync<HintOutcome>("Sammle die Dateien für die KI …", async p =>
            {
                if (await OptionsMapAsync(paths, p) is not { } options) return null;   // abgebrochen oder keine Antwort: Hinweis steht da
                (HintSelection sel, int unreadable) = await Task.Run(() => Collect(paths, options, p));
                if (_closed) return null;
                if (p.Cancel || !ReferenceEquals(paths, _paths)) return Cancelled();
                if (sel.Files.Count == 0) return new HintOutcome(null, null, 0, L.T("Keine Dateien, die sich der KI vorlegen ließen – nichts gesendet, nichts geändert."), false);
                KiRequest request = CleanupHints.BuildRequest(sel, language);
                p.Text = L.T("Warte auf die KI …");
                ShowStatus(p.Text, error: false);
                string? failed = null;
                using var cts = new CancellationTokenSource();
                // die Rückfrage modal zu diesem Fenster: sie sperrt es sichtbar, Esc darin heißt Abbrechen; Esc hier (Cancel) schließt sie
                Task<KiResult?> send = _host.SendKiAsync(request, cts.Token, m => failed = m, this);
                // Esc, „Abbrechen“, neue Auswahl oder Schließen setzen Progress.Cancel: dann auch die Anfrage abbrechen
                while (!send.IsCompleted)
                {
                    if (p.Cancel) cts.Cancel();
                    await Task.WhenAny(send, Task.Delay(50));
                }
                KiResult? res = await send;
                if (_closed) return null;
                if (p.Cancel || !ReferenceEquals(paths, _paths)) return Cancelled();
                if (res?.Json is not { } json)
                {
                    // gescheitert (Meldung kam schon von der KI-Oberfläche) oder Zustimmung abgelehnt (ohne Meldung)
                    return failed != null
                        ? new HintOutcome(null, null, 0, failed + " " + L.T("Es wurde nichts geändert."), true)
                        : new HintOutcome(null, null, 0, L.T("Nichts an die KI gesendet – es wurde nichts geändert."), false);
                }
                IReadOnlyList<CleanupHint>? hints = CleanupHints.Parse(json, sel, out string? problem, out int dropped);
                return hints == null
                    ? new HintOutcome(null, null, 0, (problem ?? L.T("Die KI hat keine gültige Antwort im verlangten Format geliefert.")) + " " + L.T("Es wurde nichts geändert."), true)
                    : new HintOutcome(hints, sel, dropped, null, false, unreadable);
            });
            if (o == null || _closed) return;   // schon beschäftigt, geschlossen oder die Auswahl antwortet nicht (Hinweis steht da)
            if (o.Hints == null || o.Selection == null)
            {
                ShowStatus(o.Message ?? "", o.Error);
                return;
            }
            if (!ReferenceEquals(paths, _paths)) return;
            ShowHints(o.Hints, o.Selection, o.Dropped, o.Unreadable);
        }

        static HintOutcome Cancelled() => new(null, null, 0, L.T("Abgebrochen – es wurde nichts geändert."), false);

        /// <summary>
        /// Die neuen Hinweise ins angezeigte Ergebnis: die des vorigen Laufs heraus, die neuen dazu, die übrigen Befunde bleiben. Ein neues
        /// Ergebnis-Objekt – eine noch laufende Neubewertung des alten (mit den alten Hinweisen) wird so verworfen. Danach zeigt der Filter die
        /// Hinweise.
        /// </summary>
        void ShowHints(IReadOnlyList<CleanupHint> hints, HintSelection sel, int dropped, int unreadable)
        {
            CheckResult basis = _result ?? new CheckResult();
            CheckResult next = basis.WithRecs(basis.Recs.Where(r => r.Cat != C.KiHint).Concat(hints.Select(CleanupHints.ToRec)).ToList());
            string line = L.F("{0} Hinweise aus {1} von {2} Dateien", N(hints.Count), N(sel.Files.Count), N(sel.Considered));
            if (dropped > 0) line += " · " + L.F("{0} Antworten verworfen", N(dropped));
            // was sich nicht lesen ließ, fehlt in der Anfrage und in der Zahl: nicht still verschweigen
            if (unreadable > 0) line += " · " + L.F("{0} gewählte Einträge oder Ordner nicht lesbar – nicht angesehen", N(unreadable));
            if (_result == null) next.Heading = line;   // ohne Ergebnis des Einlesens: nur die Hinweise
            else
            {
                _lastAction = line;
                _lastActionError = unreadable > 0;
            }
            ShowResult(next);
            int at = _cats.IndexOf(C.KiHint);
            if (hints.Count > 0 && at >= 0) _catBox.SelectedIndex = at + 1;
        }

        static string N(int n) => n.ToString(@"N0", CultureInfo.CurrentCulture);

        /// <summary>
        /// Alle Dateien der Auswahl (<see cref="CheckProof.Files"/>, im Hintergrund) mit Pfad relativ zu ihrem Prüfordner – dem gewählten Ordner,
        /// in dem sie liegen, bzw. bei einer einzeln gewählten Datei ihrem Ordner – und der vollen Änderungszeit (<see cref="ScanItem.WriteTime"/>;
        /// <see cref="CleanupHints.StillValid"/> vergleicht sie später), dann die Auswahl der gesendeten; dazu, wie viele Einträge der Auswahl
        /// sich nicht lesen ließen (Probleme von <see cref="CheckProof.Files"/>).
        /// </summary>
        static (HintSelection Selection, int Unreadable) Collect(IReadOnlyList<string> paths, Func<string, Options> options, Progress p)
        {
            var problems = new List<string>();
            List<ScanItem> items = CheckProof.Files(paths, options, p, problems, out _);
            // der längste gewählte Pfad, unter dem eine Datei liegt, ist ihr Prüfordner
            List<string> tops = paths.Select(x => x.TrimEnd('\\')).Where(x => x.Length > 0).OrderByDescending(x => x.Length).ToList();
            var files = new List<HintFile>(items.Count);
            foreach (ScanItem i in items)
            {
                if (p.Cancel) break;
                string? root = tops.FirstOrDefault(t => i.Path.StartsWith(t + "\\", StringComparison.OrdinalIgnoreCase)) ?? Path.GetDirectoryName(i.Path)?.TrimEnd('\\');
                if (string.IsNullOrEmpty(root) || i.Path.Length <= root.Length + 1) continue;
                string rel = i.Path.Substring(root.Length + 1);
                files.Add(new HintFile(root.EndsWith(':') ? root + "\\" : root, rel, i.Size, Utc(i.WriteTime)));
            }
            return (CleanupHints.Select(files, DateTime.UtcNow), problems.Count);
        }

        static readonly long MaxFileTime = DateTime.MaxValue.ToFileTimeUtc();

        /// <summary>FILETIME (UTC) als Zeitpunkt; außerhalb des gültigen Bereichs „unbekannt“ (wird beim Hinweis zu 0).</summary>
        static DateTime Utc(long fileTime) => fileTime > 0 && fileTime <= MaxFileTime ? DateTime.FromFileTimeUtc(fileTime) : default;
    }
}
