using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri.Views
{
    /// <summary>
    /// Die Texte der Fenster für Jobs mit Zielen nach Art (Spec 4.12, S2) an einer Stelle: „spiegeln“ (Daten verteilen › Spiegeln) und
    /// „sichern“ (Resilienz › Daten sichern). Fenster und Job-Dialog sind dieselben; was sich je Art unterscheidet, steht hier.
    /// </summary>
    public sealed class TargetJobTexts
    {
        /// <summary>Die Arten (Wert von „art“ in der Job-Datei).</summary>
        public const string Mirror = @"spiegeln", Backup = BackupJobDefinition.Art;

        public required string Kind { get; init; }
        public required string WindowTitle { get; init; }
        public required string ListName { get; init; }
        public required string Empty { get; init; }
        public required string NeverRun { get; init; }
        public required string RunTip { get; init; }
        public required string DryRunTip { get; init; }
        public required string FullTip { get; init; }
        public required string NewTitle { get; init; }
        /// <summary>Titel beim Bearbeiten, {0} = Name des Jobs.</summary>
        public required string EditTitle { get; init; }
        /// <summary>Frage vor dem Löschen, {0} = Name des Jobs.</summary>
        public required string DeleteQuestion { get; init; }
        public required string SourcesHint { get; init; }
        public required IReadOnlyList<string> TargetsHints { get; init; }
        public required string CloudPlaceholder { get; init; }
        public required string ExcludesTip { get; init; }
        public required string OnlineTip { get; init; }
        public required string OnStartTip { get; init; }

        /// <summary>Hat diese Art eine Ablage je Ziel, „Beim Anstecken“ und die Wirkung beim Speichern (Spec 4.2)?</summary>
        public bool IsBackup => Kind == Backup;

        /// <summary>Die Texte der Art <paramref name="kind"/> („spiegeln“ oder „sichern“).</summary>
        public static TargetJobTexts For(string kind) => kind switch
        {
            Mirror => new TargetJobTexts
            {
                Kind = Mirror,
                WindowTitle = L.T("Spiegeln (Daten verteilen)"),
                ListName = L.T("Spiegel-Jobs"),
                Empty = L.T("Noch kein Spiegel-Job – mit „Neu …“ anlegen."),
                NeverRun = L.T("{0}: noch nie gespiegelt"),
                RunTip = L.T("Den gewählten Job jetzt spiegeln (im Hintergrund)"),
                DryRunTip = L.T("Zeigt, was ein Lauf jetzt kopieren und löschen würde – ohne etwas zu ändern"),
                FullTip = L.T("Jetzt spiegeln und dabei Quelle und Ziel vollständig vergleichen – findet auch, was am Ziel von Hand geändert oder gelöscht wurde. Dauert länger."),
                NewTitle = L.T("Neuer Spiegel-Job"),
                EditTitle = L.T("Spiegel-Job „{0}“"),
                DeleteQuestion = L.T("Den Spiegel-Job „{0}“ löschen? Die Zielordner und ihre Dateien bleiben unverändert."),
                SourcesHint = L.T("Jeder Ordner kommt als eigener Unterordner ins Ziel. Was in der Quelle verschwindet, verschwindet auch am Ziel."),
                TargetsHints =
                [
                    L.T("Ein Zielordner gehört genau einem Spiegel-Job; er wird eine genaue Kopie der Quellen."),
                    L.T("Ein neues Ziel – oder ein Ziel, dessen Ort oder Quellen sich ändern – läuft erst nach einer Bestätigung: „Jetzt ausführen“ zeigt dann zuerst einen Probelauf."),
                ],
                CloudPlaceholder = L.T("z. B. Spiegel/Archiv"),
                ExcludesTip = L.T("Je Zeile ein Name, Muster (* und ?) oder Teilpfad, der nicht gespiegelt wird"),
                OnlineTip = L.T("Dateien, die OneDrive „bei Bedarf“ nur online hält, zum Spiegeln herunterladen; sonst werden sie übergangen."),
                OnStartTip = L.T("Bei jedem Start von ai.TRI einmal spiegeln."),
            },
            Backup => new TargetJobTexts
            {
                Kind = Backup,
                WindowTitle = L.T("Daten sichern (Resilienz)"),
                ListName = L.T("Sicherungs-Jobs"),
                Empty = L.T("Noch kein Sicherungs-Job – mit „Neu …“ anlegen."),
                NeverRun = L.T("{0}: noch nie gesichert"),
                RunTip = L.T("Den gewählten Job jetzt sichern (im Hintergrund)"),
                DryRunTip = L.T("Zeigt, was ein Lauf jetzt sichern würde – ohne etwas zu ändern"),
                FullTip = L.T("Jetzt sichern und dabei Quelle und Ziel vollständig vergleichen – findet auch, was am Ziel fehlt oder von Hand geändert wurde. Dauert länger."),
                NewTitle = L.T("Neuer Sicherungs-Job"),
                EditTitle = L.T("Sicherungs-Job „{0}“"),
                DeleteQuestion = L.T("Den Sicherungs-Job „{0}“ löschen? Die Sicherungen an den Zielen bleiben unverändert."),
                SourcesHint = L.T("Jeder Ordner kommt als eigener Unterordner ins Ziel. Was in der Quelle ersetzt wird oder verschwindet, bleibt am Ziel als ältere Fassung erhalten."),
                TargetsHints =
                [
                    L.T("Ein Zielordner gehört genau einem Job. Mit Zeitreise bleibt die Sicherung lesbar; Ersetztes und Gelöschtes wandert nach „versionen“."),
                    L.T("Ein neues Ziel richtet der erste Lauf von Hand („Jetzt ausführen“) ein – ein Lauf nach Zeitplan übernimmt nie einen fremden Ordner."),
                ],
                CloudPlaceholder = L.T("z. B. Sicherung/Archiv"),
                ExcludesTip = L.T("Je Zeile ein Name, Muster (* und ?) oder Teilpfad, der nicht gesichert wird"),
                OnlineTip = L.T("Dateien, die OneDrive „bei Bedarf“ nur online hält, zum Sichern herunterladen; sonst werden sie übergangen."),
                OnStartTip = L.T("Bei jedem Start von ai.TRI einmal sichern."),
            },
            _ => throw new ArgumentException(@"kind: " + kind, nameof(kind)),
        };

        /// <summary>Die Art eines Jobs mit Zielen.</summary>
        public static string KindOf(TargetJob job) => job is BackupJobDefinition ? Backup : Mirror;

        /// <summary>Ablage eines Ziels von „sichern“ für Liste und Dialog.</summary>
        public static string StoreText(TargetStore store) => store == TargetStore.Encrypted ? L.T("verschlüsselt") : L.T("mit Zeitreise");

        /// <summary>
        /// Warum ein verschlüsseltes Ziel nicht verglichen wird (Spec 4.10), mit dem Weg zum Zurückholen – dieselben Worte wie im Sicherungskern
        /// (<c>TargetCompareSource.EncryptedText</c>; hier eigenständig, weil der Sicherungskern nur unter Windows gilt – ein Test hält beide
        /// gleich, Review T12 M2).
        /// </summary>
        public static string CompareEncrypted => L.T("Verschlüsselte Ziele lassen sich nicht vergleichen – Wiederherstellen … holt einen Stand in einen eigenen Ordner.");

        /// <summary>Lässt sich das Ziel in der Vergleichsansicht vergleichen? Verschlüsselte Ziele nicht (nur „Wiederherstellen …“).</summary>
        public static bool Comparable(JobTarget t) => t.Store != TargetStore.Encrypted;

        /// <summary>
        /// Was das Speichern mit Vorhandenem macht (Spec 4.2, Tabelle): Vergleich des gespeicherten Jobs <paramref name="before"/> mit dem
        /// Entwurf <paramref name="after"/>; je Änderung ein Satz, leer = nichts zu sagen. Nur bei „sichern“ (ein Spiegel sagt es über die
        /// Bestätigung vor dem nächsten Lauf); bei einem neuen Job (<paramref name="before"/> null) gibt es nichts Vorhandenes.
        /// </summary>
        public static IReadOnlyList<string> Effects(TargetJob? before, TargetJob after)
        {
            var list = new List<string>();
            if (before is not BackupJobDefinition b || after is not BackupJobDefinition a) return list;
            if (!string.Equals(b.Name.Trim(), a.Name.Trim(), StringComparison.Ordinal))
                list.Add(a.HasEncrypted
                    ? L.T("Name: am Ziel ändert sich nichts. Das Notfallblatt bleibt bestätigt; mit dem neuen Namen lässt es sich neu erzeugen.")
                    : L.T("Name: am Ziel ändert sich nichts."));
            if (!Same(b.Sources.Select(s => s.Path + "|" + s.Name), a.Sources.Select(s => s.Path + "|" + s.Name)))
                list.Add(L.T("Quellen: gilt ab dem nächsten Lauf. Eine entfernte Quelle bleibt am Ziel in „aktuell“ bzw. in den älteren Ständen."));
            // Quellen auf einer Netzfreigabe ändern die Befehle des Notfallblatts (eigener Befehl je Laufwerk und Freigabe): das Blatt der
            // verschlüsselten Ziele an gleichem Ort ist dann wieder zu bestätigen (Review 0.8.1 I-1)
            List<string> sheets = a.Targets.Where(t => t.Store == TargetStore.Encrypted && b.Targets.FirstOrDefault(x =>
                    string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase) && x.Store == t.Store) is { } o && SamePlace(o, t)
                    && !string.Equals(b.Fingerprint(o), FingerprintWithStamp(a, t, b.SecretStamp), StringComparison.Ordinal))
                .Select(TargetJob.DisplayName).ToList();
            if (sheets.Count > 0)
                list.Add(L.F("Quellen: Mit einer Quelle auf einer Netzfreigabe ändern sich die Befehle des Notfallblatts von {0} – das Notfallblatt neu speichern und bestätigen; bis dahin läuft das verschlüsselte Ziel nicht.",
                    string.Join(", ", sheets.Select(n => "„" + n + "“"))));
            if (!Same(b.Excludes, a.Excludes) || b.ExcludeJunk != a.ExcludeJunk || b.DownloadOnline != a.DownloadOnline)
                list.Add(L.T("Ausschlüsse, Ballast, Online-Dateien: gilt ab dem nächsten Lauf; schon Gesichertes bleibt."));
            foreach (JobTarget t in a.Targets)
            {
                JobTarget? old = b.Targets.FirstOrDefault(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase));
                string name = TargetJob.DisplayName(t);
                if (old == null)
                    list.Add(t.Store == TargetStore.Encrypted
                        ? L.F("Neues verschlüsseltes Ziel „{0}“: erst das Notfallblatt speichern und bestätigen, dann einmal von Hand mit „Jetzt ausführen“ starten – erst danach sichert es auch nach Zeitplan.", name)
                        : L.F("Neues Ziel „{0}“: einmal von Hand mit „Jetzt ausführen“ starten – erst danach sichert es auch nach Zeitplan.", name));
                else if (old.Kind != t.Kind || !string.Equals(old.Remote, t.Remote, StringComparison.OrdinalIgnoreCase)
                         || !string.Equals(old.Path, t.Path, StringComparison.OrdinalIgnoreCase))
                    list.Add(t.Store == TargetStore.Encrypted
                        ? L.F("Ziel „{0}“: der neue Ort muss dieselbe Sicherung enthalten; danach das Notfallblatt neu bestätigen.", name)
                        : L.F("Ziel „{0}“: neuer Ordner, neue Bindung beim nächsten Lauf von Hand – die bisherige Sicherung bleibt am alten Ort.", name));
            }
            foreach (JobTarget old in b.Targets.Where(o => !a.Targets.Any(t => string.Equals(t.Id, o.Id, StringComparison.OrdinalIgnoreCase))))
                list.Add(old.Store == TargetStore.Encrypted
                    ? L.F("Ziel „{0}“ entfernt: die verschlüsselte Sicherung dort bleibt unverändert und ist mit dem Kennwort des Jobs bzw. dem Notfallblatt lesbar.", TargetJob.DisplayName(old))
                    : L.F("Ziel „{0}“ entfernt: die Sicherung dort bleibt unverändert.", TargetJob.DisplayName(old)));
            if (b.Schedule != a.Schedule || b.RunOnAppStart != a.RunOnAppStart || b.RunOnDriveArrival != a.RunOnDriveArrival || b.Hash != a.Hash)
                list.Add(L.T("Zeitplan, Anstecken, Prüfsumme: gilt ab dem nächsten Lauf."));
            return list;
        }

        static bool SamePlace(JobTarget o, JobTarget t) => o.Kind == t.Kind && string.Equals(o.Remote, t.Remote, StringComparison.OrdinalIgnoreCase)
            && string.Equals(o.Path, t.Path, StringComparison.OrdinalIgnoreCase);

        /// <summary>Fingerabdruck des Entwurfs mit dem Kennwortstand des gespeicherten Jobs: nur Änderungen der Quellen zählen.</summary>
        static string FingerprintWithStamp(BackupJobDefinition a, JobTarget t, string stamp)
        {
            BackupJobDefinition c = a.Clone();
            c.SecretStamp = stamp;
            return c.Fingerprint(c.Targets.First(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase)));
        }

        static bool Same(IEnumerable<string> x, IEnumerable<string> y) =>
            x.OrderBy(s => s, StringComparer.Ordinal).SequenceEqual(y.OrderBy(s => s, StringComparer.Ordinal), StringComparer.Ordinal);
    }
}
