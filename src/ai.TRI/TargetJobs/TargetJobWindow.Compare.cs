using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>
    /// „_Vergleichen“ (Spec 4.10, U16; in beiden Fenstern, Ruling F16): Quellen ↔ ein Ziel des gewählten Jobs in der Vergleichsansicht des
    /// Hauptfensters, nur lesen, mit „Kopie holen“ (F5). Ein Ziel: gleich; mehrere: Auswahl im Menü am Knopf. Verschlüsselte Ziele lassen sich
    /// nicht vergleichen – das Fenster lehnt sie ab, bevor etwas gelesen wird, und nennt den Weg „Wiederherstellen …“; hat der Job nur
    /// verschlüsselte Ziele, ist der Knopf gesperrt (Grund im Tooltip, auch für Bildschirmleser).
    /// </summary>
    public sealed partial class TargetJobWindow
    {
        readonly Button _compare = new() { Content = L.T("_Vergleichen") };

        /// <summary>Nur für Tests: der Knopf „Vergleichen“.</summary>
        internal Button CompareButton => _compare;

        static string CompareTip => L.T("Quellen und Ziel nebeneinander vergleichen (nur lesen); mit F5 auf der Zielseite eine Kopie in einen eigenen Ordner holen.");

        void WireCompare()
        {
            ToolTip.SetShowOnDisabled(_compare, true);
            ToolTip.SetTip(_compare, CompareTip);
            _compare.Click += async (_, _) => await CompareClickedAsync();
        }

        void UpdateCompareButton(bool one, bool dry)
        {
            TargetJobRow? r = Selected;
            bool any = r?.Job.Targets.Any(TargetJobTexts.Comparable) == true;
            // nur verschlüsselte Ziele: gesperrt, mit dem Grund und dem Weg dorthin
            string tip = r is { Job.Targets.Count: > 0 } && !any ? TargetJobTexts.CompareEncrypted : CompareTip;
            ToolTip.SetTip(_compare, tip);
            AutomationProperties.SetHelpText(_compare, tip);
            // vergleichen liest nur: auch während eines Laufs (hält der die Sperre je Benutzer, sagt der Vergleich es)
            _compare.IsEnabled = one && !dry && any;
        }

        /// <summary>Knopf: der gewählte Job (frisch gelesen); ein vergleichbares Ziel gleich, sonst Auswahl im Menü.</summary>
        async Task CompareClickedAsync()
        {
            if (Selected is not { } r || _starting) return;
            TargetJob? job = await ReadAsync(r.Job.Name);
            if (job == null || _closed) return;
            List<JobTarget> comparable = job.Targets.Where(TargetJobTexts.Comparable).ToList();
            if (comparable.Count == 0)
            {
                ShowStatus(TargetJobTexts.CompareEncrypted, true);
                return;
            }
            if (comparable.Count == 1 && job.Targets.Count == 1)
            {
                await CompareAsync(job, comparable[0]);
                return;
            }
            var items = new List<MenuItem>();
            foreach (JobTarget t in job.Targets)
            {
                bool ok = TargetJobTexts.Comparable(t);
                // „_“ im Namen ist keine Zugriffstaste (Schlussprüfung B-M9)
                string name = TargetJob.DisplayName(t).Replace("_", "__", StringComparison.Ordinal);
                var item = new MenuItem
                {
                    Header = ok ? name : L.F("{0} – {1}", name, TargetJobTexts.CompareEncrypted),
                    IsEnabled = ok,
                };
                JobTarget chosen = t;
                item.Click += async (_, _) => await CompareAsync(job, chosen);
                items.Add(item);
            }
            var menu = new ContextMenu { ItemsSource = items };
            AutomationProperties.SetName(menu, L.T("Welches Ziel vergleichen?"));
            CompareMenu = menu;
            menu.Open(_compare);
        }

        /// <summary>Nur für Tests: das zuletzt geöffnete Menü „Welches Ziel vergleichen?“.</summary>
        internal ContextMenu? CompareMenu { get; private set; }

        /// <summary>Nur für Tests: vergleicht das Ziel <paramref name="targetId"/> des gewählten Jobs (frisch gelesen).</summary>
        internal async Task CompareAsync(string targetId)
        {
            if (Selected is not { } r) return;
            TargetJob? job = await ReadAsync(r.Job.Name);
            if (job?.Targets.FirstOrDefault(t => string.Equals(t.Id, targetId, StringComparison.OrdinalIgnoreCase)) is not { } t) return;
            await CompareAsync(job, t);
        }

        /// <summary>
        /// Öffnet den Zielvergleich: verschlüsselt → abgelehnt mit dem Weg „Wiederherstellen …“, ohne etwas zu lesen; sonst die Quelle vom Host (im
        /// Hintergrund: sie liest den Job) und die Vergleichsansicht im Hauptfenster.
        /// </summary>
        async Task CompareAsync(TargetJob job, JobTarget t)
        {
            if (_starting || _closed) return;
            if (!TargetJobTexts.Comparable(t))
            {
                ShowStatus(TargetJobTexts.CompareEncrypted, true);
                return;
            }
            _starting = true;
            UpdateButtons();
            try
            {
                (ITargetCompareSource? source, string? why) = await Task.Run(() =>
                {
                    ITargetCompareSource? s = _host.CompareSource(job, t, out string? w);
                    return (s, w);
                });
                if (_closed) return;
                if (source == null)
                {
                    ShowStatus(why ?? L.T("Das Ziel lässt sich nicht vergleichen."), true);
                    return;
                }
                _host.OpenCompare(source);
                ShowStatus(L.F("Vergleich mit „{0}“ im Hauptfenster geöffnet (nur lesen; F5 auf der Zielseite holt eine Kopie).", TargetJob.DisplayName(t)), false);
            }
            finally
            {
                _starting = false;
                UpdateButtons();
            }
        }
    }
}
