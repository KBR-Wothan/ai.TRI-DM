using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Die KI-Werkzeuge von Stand 4.1, die ein Befehl über <see cref="IUiHost.RunKiToolAsync"/> startet.</summary>
    public enum KiTool { Summarize, Organize, ExplainError }

    /// <summary>
    /// Befehle der KI-Werkzeuge von Stand 4.1 (Konzept 5.7a): <c>ki.summarize</c> fasst den Eintrag unter dem Cursor zusammen,
    /// <c>ki.organize</c> schlägt eine Ordnung für die Dateien des Ordners vor (ändert erst nach der Vorschau), <c>ki.explainError</c> erklärt
    /// die Fehler des jüngsten Auftrags mit Problemen. Verfügbar nur mit eingerichteter Funktion (<see cref="AppServices.KiAvailable"/>, aus dem
    /// Zwischenspeicher der Oberfläche, ohne Dateizugriff) – sonst mit dem Grund „nicht eingerichtet“ (Grundregel 1). Die Prüfungen lesen nur
    /// die Ansicht und die Warteschlange, nie das Dateisystem; den Ablauf (Rückfrage, Senden, Dialoge) macht die Oberfläche.
    /// </summary>
    public static class KiCommands
    {
        public const string Cat = "KI";

        const string SummarizeName = "Zusammenfassen (KI)";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef("ki.summarize", SummarizeName, Cat,
                    Keywords: "zusammenfassung überblick inhalt kurz worum geht es ki"),
                c => Available(c, KiFeature.Summarize) && !InZip(c) && CurrentEntry(c) != null,
                c => c.Ui.RunKiToolAsync(KiTool.Summarize),
                c => ZipWhyNot(c) ?? NotConfigured(c, KiFeature.Summarize) ?? CommandRegistry.NoEntry(SummarizeName));
            r.Add(new CommandDef("ki.organize", "Ordner aufräumen (KI)", Cat, ModifiesFiles: true,
                    Keywords: "aufräumen ordnen sortieren struktur unterordner ki"),
                // in einer Liste (Suchergebnis, flache Ansicht) liegen die Zeilen in verschiedenen Ordnern: es gibt keinen Ordner zum Aufräumen
                c => Available(c, KiFeature.Organize) && !c.Ws.Active.Active.IsList && OrganizeItems(c.Ws.Active.Active.View).Count >= 2,
                c => c.Ui.RunKiToolAsync(KiTool.Organize),
                c => ZipWhyNot(c) ?? NotConfigured(c, KiFeature.Organize) ?? CommandSelection.NoFolderReason(c)
                    ?? L.T("Ordner aufräumen braucht mindestens zwei Dateien."));
            r.Add(new CommandDef("ki.explainError", "Letzten Fehler erklären (KI)", Cat,
                    Keywords: "fehler erklären warum problem ursache lösung ki"),
                c => Available(c, KiFeature.ExplainError) && !InZip(c) && LastJobWithIssues(c.Services) != null,
                c => c.Ui.RunKiToolAsync(KiTool.ExplainError),
                c => ZipWhyNot(c) ?? NotConfigured(c, KiFeature.ExplainError) ?? L.T("Kein Auftrag mit Fehlern in der Warteschlange."));
        }

        /// <summary>
        /// Ziel von „Ordner aufräumen“: die sichtbaren markierten Dateien (Ordner zählen nicht) – ist irgendein Eintrag markiert, gilt nur die
        /// Markierung; sonst alle sichtbaren Dateien direkt im Ordner. Nie „..“, nie Ordner. Liest nur die Ansicht.
        /// </summary>
        public static IReadOnlyList<FileItem> OrganizeItems(DirectoryView v)
        {
            ArgumentNullException.ThrowIfNull(v);
            bool anyMarked = false;
            foreach (FileItem i in v.Visible)
                if (!i.IsParent && i.Marked) { anyMarked = true; break; }
            var r = new List<FileItem>();
            foreach (FileItem i in v.Visible)
                if (!i.IsParent && !i.Entry.IsDir && !i.Entry.IsLink && (!anyMarked || i.Marked)) r.Add(i);
            return r;
        }

        /// <summary>
        /// Jüngster beendeter Auftrag mit Problemen (<see cref="JobState.DoneWithIssues"/> oder <see cref="JobState.Failed"/> mit Issues) in
        /// <see cref="AppServices.Queue"/> – „jüngster“ heißt: zuletzt eingereiht; null = keiner bzw. keine Warteschlange.
        /// </summary>
        public static Job? LastJobWithIssues(AppServices s)
        {
            ArgumentNullException.ThrowIfNull(s);
            if (s.Queue is not { } q) return null;
            IReadOnlyList<Job> jobs = q.Jobs;
            for (int i = jobs.Count - 1; i >= 0; i--)
            {
                Job j = jobs[i];
                if (j.State is JobState.DoneWithIssues or JobState.Failed && j.Issues.Count > 0) return j;
            }
            return null;
        }

        /// <summary>
        /// Grund, warum die KI-Werkzeuge in einem zip-Tab nicht gehen: seine Pfade sind virtuell (es gibt sie auf dem Datenträger nicht) – die
        /// KI liest nur entpackte Dateien.
        /// </summary>
        public static string ZipReason => L.T("Im zip arbeitet die KI nicht – erst entpacken.");

        static bool InZip(CommandContext c) => c.Ws.Active.Active.List is ZipSource;

        static string? ZipWhyNot(CommandContext c) => InZip(c) ? ZipReason : null;

        internal static bool Available(CommandContext c, KiFeature f) => c.Services.KiAvailable is { } a && a(f);

        internal static string? NotConfigured(CommandContext c, KiFeature f)
            => Available(c, f) ? null : new KiBlockedException(KiGateResult.NotConfigured).Message;

        static FileItem? CurrentEntry(CommandContext c) => c.Ws.Active.Active.View.Current is { IsParent: false } cur ? cur : null;
    }
}
