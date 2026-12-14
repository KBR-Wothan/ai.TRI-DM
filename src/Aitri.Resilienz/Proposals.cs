using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Logik des Vorschlagsfensters (Umbenennen/Kürzen), bis ArchiveManager 1.8.2 in den WinForms-Fenstern <c>ProposalForm</c> (Ui.cs) und
    /// <c>MainForm</c>; für die neue Oberfläche (Plan U3) unverändert hierher verlegt (U1).
    /// </summary>
    public static class Proposals
    {
        /// <summary>
        /// Übernimmt einen von Hand eingetragenen Namen. track = Herkunft mitführen: der ursprüngliche Vorschlag wird gemerkt,
        /// wer ihn wieder einträgt, bekommt die alte Herkunft zurück; sonst gilt „Von Hand“.
        /// </summary>
        public static void ApplyEdit(RenameProposal p, string v, bool track)
        {
            if (track && !string.Equals(v, p.NewName, StringComparison.Ordinal))
            {
                if (p.Origin != Origin.Manual)
                {
                    p.Suggested = string.Equals(p.NewName, p.OldName, StringComparison.Ordinal) ? null : p.NewName;
                    p.SuggestedOrigin = p.Origin;
                }
                p.Origin = p.Suggested != null && string.Equals(v, p.Suggested, StringComparison.Ordinal) ? p.SuggestedOrigin : Origin.Manual;
            }
            p.NewName = v;
            p.Checked = !string.Equals(p.NewName, p.OldName, StringComparison.Ordinal);
        }

        /// <summary>
        /// Führt alte und neu berechnete Vorschläge zusammen (Schlüssel: Ordner + alter Name). Von Hand geänderte Zeilen bleiben, wie sie sind
        /// (auch wenn die neue Planung sie nicht mehr enthält); bei den übrigen gilt der neue Vorschlag mit dem bisherigen Häkchen.
        /// Ein Name, der unverändert bliebe, ist nie angehakt.
        /// </summary>
        public static List<RenameProposal> Merge(List<RenameProposal> old, List<RenameProposal> fresh)
        {
            Func<RenameProposal, string> key = p => (p.Dir ?? "") + "\\" + p.OldName;
            Func<RenameProposal, bool> same = p => string.Equals(p.NewName, p.OldName, StringComparison.Ordinal);
            // ein Schlüssel kann mehrfach vorkommen (Pfad-Modus: Vorschlag und Warnzeile „nicht automatisch kürzbar“) –
            // dann gehört die n-te alte Zeile zur n-ten neuen
            var byKey = new Dictionary<string, Queue<RenameProposal>>(StringComparer.OrdinalIgnoreCase);
            foreach (RenameProposal f in fresh)
            {
                Queue<RenameProposal> q;
                if (!byKey.TryGetValue(key(f), out q)) byKey[key(f)] = q = new Queue<RenameProposal>();
                q.Enqueue(f);
            }
            var used = new HashSet<RenameProposal>();
            var result = new List<RenameProposal>();
            foreach (RenameProposal o in old)
            {
                Queue<RenameProposal> q;
                RenameProposal f = byKey.TryGetValue(key(o), out q) && q.Count > 0 ? q.Dequeue() : null;
                if (f == null)
                {
                    if (o.Origin == Origin.Manual) result.Add(o);
                    continue;
                }
                used.Add(f);
                if (o.Origin == Origin.Manual)
                {
                    // eigener Name bleibt; wer den Vorschlag wieder einträgt, bekommt den neuen samt Herkunft
                    o.Suggested = same(f) ? null : f.NewName;
                    o.SuggestedOrigin = f.Origin;
                    result.Add(o);
                    continue;
                }
                // war der Name vorher nicht kürzbar, hat niemand das Häkchen bewusst gesetzt oder entfernt
                f.Checked = !same(f) && (same(o) ? f.Checked : o.Checked);
                result.Add(f);
            }
            foreach (RenameProposal f in fresh)
            {
                if (!used.Add(f)) continue;
                if (same(f)) f.Checked = false;
                result.Add(f);
            }
            return result;
        }

        /// <summary>Hinweis, dass Namen ohne Rückfrage an Claude gesendet wurden (Einstellung unter dem Zahnrad).</summary>
        public static string SentNote(int n)
        {
            return L.F("{0} Namen an Claude gesendet (ohne Rückfrage, einstellbar unter dem Zahnrad).", n.ToString("N0"));
        }

        /// <param name="note">optional: zusätzlicher Hinweis ganz vorn (z. B. ohne Rückfrage an Claude gesendet)</param>
        public static string RenameHint(List<RenameProposal> props, string extra, string note)
        {
            string hint = RenameHint(props, extra);
            return string.IsNullOrEmpty(note) ? hint : note + " " + hint;
        }

        /// <summary>Hinweis über dem Vorschlagsfenster: zuerst KI-Vorschläge und abgeschnittene Namen, dann die Bedienung. extra = deutscher Zusatztext.</summary>
        public static string RenameHint(List<RenameProposal> props, string extra)
        {
            string hint = L.T("Markierte Vorschläge werden ausgeführt. Den neuen Namen können Sie direkt in der gelben Spalte ändern.") + " " + L.T(extra);
            int fromAi = props.Count(x => x.Origin == Origin.Ai), cut = props.Count(x => x.Origin == Origin.Cut);
            if (cut == 1) hint = L.T("1 Name ließ sich mit den Regeln nicht weit genug kürzen und wurde am Ende abgeschnitten (Spalte „Herkunft“: „Abgeschnitten“) – bitte prüfen.") + " " + hint;
            else if (cut > 1) hint = L.F("{0} Namen ließen sich mit den Regeln nicht weit genug kürzen und wurden am Ende abgeschnitten (Spalte „Herkunft“: „Abgeschnitten“) – bitte prüfen.", cut.ToString("N0")) + " " + hint;
            if (fromAi == 1) hint = L.T("1 Vorschlag stammt von Claude (Spalte „Herkunft“: „KI“) – bitte besonders genau prüfen.") + " " + hint;
            else if (fromAi > 1) hint = L.F("{0} Vorschläge stammen von Claude (Spalte „Herkunft“: „KI“) – bitte besonders genau prüfen.", fromAi.ToString("N0")) + " " + hint;
            return hint;
        }
    }

    /// <summary>
    /// Logik der Fenster „Abkürzungen“ und „Abkürzung anlegen“ (bis 1.8.2 <c>AbbrForm</c>/<c>AbbrAddForm</c>); unverändert verlegt (U1).
    /// </summary>
    public static class AbbrEdit
    {
        /// <summary>Text der Rückfrage vor dem Senden an Claude.</summary>
        public static string AiConsentText(int n)
        {
            return L.F("{0} Wörter werden an Claude gesendet – nur die Wörter und die eingeschalteten Abkürzungen als Vorbild, keine Namen und keine Pfade.", n);
        }

        /// <summary>Wörter eines Namens für die Auswahl: ab 3 Zeichen, mit mindestens einem Buchstaben, längste zuerst, ohne Dateiendung.</summary>
        public static List<string> Words(string name, bool isDir)
        {
            string stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
            var seen = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            return System.Text.RegularExpressions.Regex.Split(stem ?? "", @"[^\p{L}\p{N}]+")
                .Where(w => w.Length >= 3 && w.Any(char.IsLetter) && seen.Add(w))
                .Select((w, i) => new { w, i }).OrderByDescending(x => x.w.Length).ThenBy(x => x.i).Select(x => x.w).ToList();
        }

        /// <summary>Wie viele andere Vorschläge das Wort im alten Namen enthalten (ganze Wörter, Groß-/Kleinschreibung egal).</summary>
        public static int Affected(string word, List<RenameProposal> all, RenameProposal except)
        {
            word = (word ?? "").Trim();
            if (word.Length == 0) return 0;
            var re = new System.Text.RegularExpressions.Regex(Rules.W(word), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return all.Count(p => !ReferenceEquals(p, except) && re.IsMatch(p.OldName ?? ""));
        }

        /// <summary>
        /// Legt einen eigenen Eintrag an und speichert die Liste. Steht das Wort schon ausgeschaltet in der Liste, wird es mit der neuen Kurzform
        /// wieder eingeschaltet. Rückgabe: Fehlermeldung oder null. persisted = in der ini gespeichert.
        /// </summary>
        public static string Add(string word, string shortForm, out bool persisted)
        {
            persisted = false;
            Settings.Refresh();
            List<AbbrEntry> list = Abbr.Load();
            var e = new AbbrEntry { Long = (word ?? "").Trim(), Short = (shortForm ?? "").Trim(), Source = AbbrSource.Own };
            AbbrEntry off = list.FirstOrDefault(x => !x.On && string.Equals(x.Long.Trim(), e.Long, StringComparison.OrdinalIgnoreCase));
            if (off != null)
            {
                // die übrigen Prüfungen gegen die Liste ohne den ausgeschalteten Eintrag selbst
                string err0 = Abbr.Check(list.Where(x => !ReferenceEquals(x, off)).ToList(), e);
                if (err0 != null) return err0;
                off.On = true;
                off.Short = e.Short;
                Abbr.Reclassify(off);
                persisted = Abbr.Save(list);
                return null;
            }
            string err = Abbr.Check(list, e);
            if (err != null) return err;
            Abbr.Reclassify(e);
            list.Add(e);
            persisted = Abbr.Save(list);
            return null;
        }
    }
}
