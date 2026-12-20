#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Das Notfallblatt eines Jobs „sichern“ mit verschlüsselten Zielen (Spec 4.3): eine eigenständige HTML-Seite (A4) mit dem Kennwort und
    /// den wörtlichen Befehlen, mit denen sich die Daten ohne dieses Programm zurückholen lassen (nur restic, bei Cloud-Zielen zusätzlich
    /// rclone). Die Befehle sind deshalb in den Tests wörtlich ausgeführt.
    /// <para>Die Befehle enthalten kein Kennwort: restic fragt danach, wenn RESTIC_PASSWORD nicht gesetzt ist, und das Kennwort stünde sonst im
    /// Verlauf der Eingabeaufforderung. Das Blatt nennt nie den Namen des rclone-Kontos (<see cref="JobTarget.Remote"/>) und keine
    /// Anmeldedaten; für Cloud-Ziele steht im Befehl der Platzhalter NAME. Alle Werte sind HTML-kodiert.</para>
    /// <para>HTML, CSS und Befehle stehen als wörtliche Zeichenketten (@"…"): lang.ps1 sammelt sie nicht, sie sind nicht zu übersetzen. Alle
    /// Sätze gehen über L.T/L.F. Übernommen aus ArchiveManager v1.9.0; Job-Typ <see cref="BackupJobDefinition"/>, Marke aus der Bindung des
    /// Ziels, sonst die Standardmarke des Jobs.</para>
    /// <para><see cref="Html"/> und <see cref="ResticVersion"/> starten restic („restic version“, bis 15 s): nicht auf dem UI-Thread.</para>
    /// </summary>
    public static class EmergencySheet
    {
        const string NL = "\n";

        const string Css = @"
@page { size: A4; margin: 16mm; }
body { font-family: 'Segoe UI', Arial, sans-serif; font-size: 11pt; color: #111; max-width: 180mm; margin: 0 auto; line-height: 1.4; }
h1 { font-size: 20pt; margin: 0 0 4pt 0; }
h2 { font-size: 13pt; margin: 16pt 0 4pt 0; border-bottom: 1px solid #888; padding-bottom: 2pt; }
.meta { color: #444; margin: 0 0 10pt 0; }
.pw { font-family: Consolas, 'Courier New', monospace; font-size: 17pt; font-weight: bold; letter-spacing: 1pt; border: 2px solid #111; padding: 8pt 10pt; margin: 6pt 0; word-break: break-all; white-space: pre-wrap; }
.warn { border: 1px solid #a00; background: #fff3f3; padding: 6pt 9pt; margin: 8pt 0; }
table { border-collapse: collapse; margin: 4pt 0; }
th { text-align: left; padding: 1pt 12pt 1pt 0; color: #444; font-weight: normal; vertical-align: top; }
td { padding: 1pt 0; }
pre { font-family: Consolas, 'Courier New', monospace; font-size: 10pt; background: #f2f2f2; border: 1px solid #ccc; padding: 5pt 8pt; margin: 4pt 0; white-space: pre-wrap; word-break: break-all; }
ol { padding-left: 18pt; }
li { margin-bottom: 8pt; }
.target { page-break-inside: avoid; margin: 6pt 0 10pt 0; }
";

        /// <summary>Beispielordner für das Zurückholen auf dem Blatt (übersetzt).</summary>
        static string RestoreDirText => L.T("C:\\Wiederherstellung");

        // ---------- Befehle ----------

        /// <summary>
        /// Die wörtlichen Befehle für ein Ziel: Stände der Marke <paramref name="tag"/> auflisten und den letzten in den Ordner
        /// <paramref name="restoreDir"/> zurückholen. Mit „restic“ (nicht dem Pfad der mitgelieferten Datei) und ohne Kennwort: restic fragt
        /// danach. Bei Cloud-Zielen steht statt des Namens des rclone-Kontos der Platzhalter NAME in der Adresse.
        /// <para>Liegt eine der Quellen <paramref name="sources"/> auf einer Netzfreigabe (\\server\freigabe), steht statt des einen
        /// „restore latest“ je Laufwerk bzw. Freigabe ein eigener Befehl "restore latest:/&lt;Laufwerk&gt;" in den Unterordner gleichen Namens –
        /// wie <see cref="ResticRestore.Restore"/>: restic 0.20.0 holt einen Stand mit einer Netzfreigabe als oberstem Eintrag nicht als Ganzes
        /// („invalid child node name“), den Teilbaum darunter schon. Die Dateien landen so an derselben Stelle wie beim Holen des ganzen Stands
        /// (&lt;Ordner&gt;\C\…, &lt;Ordner&gt;\server\freigabe\…).</para>
        /// </summary>
        public static IReadOnlyList<string> RestoreCommands(JobTarget t, string tag, string restoreDir, IEnumerable<string>? sources = null)
        {
            ArgumentNullException.ThrowIfNull(t);
            string repo = @"restic -r """ + Address(t) + @"""";
            string tg = @" --tag " + Quote(tag);
            var list = new List<string> { repo + @" snapshots" + tg };
            IReadOnlyList<SourceVolume> volumes = Volumes(sources);
            if (!HasShare(volumes))
            {
                list.Add(repo + @" restore latest" + tg + @" --target """ + CleanPath(restoreDir) + @"""");
                return list;
            }
            string dir = CleanPath(restoreDir).TrimEnd('/', '\\');
            foreach (SourceVolume v in volumes)
                list.Add(repo + @" restore ""latest:" + v.Subtree + @"""" + tg + @" --target """ + dir + @"\" + v.Folder + @"""");
            return list;
        }

        /// <summary>Liegt eine Quelle auf einer Netzfreigabe (dann je Laufwerk bzw. Freigabe ein Befehl „restore“)?</summary>
        static bool HasShare(IReadOnlyList<SourceVolume> volumes) => volumes.Any(v => v.IsShare);

        /// <summary>Die Laufwerke und Freigaben der Quellen in deren Reihenfolge, jedes einmal (<see cref="SourceVolumes.Of"/>; dieselbe Menge
        /// zählt im Fingerabdruck des Blatts, <see cref="BackupJobDefinition.Fingerprint"/>).</summary>
        static IReadOnlyList<SourceVolume> Volumes(IEnumerable<string>? sources) => SourceVolumes.Of(sources);

        /// <summary>Marken sind „aitri-“ (bzw. „csam-“) und Hexzeichen und brauchen keine Anführungszeichen; eine übernommene Marke mit anderen
        /// Zeichen bekommt welche.</summary>
        static string Quote(string tag) => Regex.IsMatch(tag ?? "", @"^[A-Za-z0-9._-]+$") ? tag! : "\"" + tag + "\"";

        /// <summary>Marke der Stände dieses Jobs an diesem Ziel: die gemerkte (Bindung), sonst – auch bei beschädigter oder nicht lesbarer
        /// Bindung – die Standardmarke des Jobs. <paramref name="unsure"/>: die Bindung ist beschädigt oder nicht lesbar – die Standardmarke kann
        /// dann falsch sein (eine verbundene Sicherung eines anderen Jobs, Review T8 M5); das Blatt sagt es.</summary>
        static string TagOf(BackupJobDefinition job, BackupJob core, JobTarget t, out bool unsure)
        {
            unsure = false;
            try
            {
                RepoBinding b = ResticRepo.ReadBinding(core.Id, t.Id);
                if (b != null && !string.IsNullOrEmpty(b.Tag)) return b.Tag;
            }
            catch (Exception e) when (e is BindingDamagedException or IOException or UnauthorizedAccessException) { unsure = true; }
            return ResticRepo.DefaultTag(core);
        }

        /// <summary>Adresse des Repositorys für den Befehl: lokal und Netz der Pfad, Cloud rclone:NAME:Ordner.</summary>
        static string Address(JobTarget t)
        {
            if (t.IsCloud) return @"rclone:NAME:" + (t.Path ?? "").Replace('\\', '/').Trim('/');
            return CleanPath(t.Path);
        }

        /// <summary>Pfad für ein Argument in Anführungszeichen: Ein Rückwärts-Schrägstrich vor dem schließenden Anführungszeichen würde dieses
        /// entwerten („C:\Ordner\"“). Darum ohne abschließenden Trenner; die Wurzel eines Laufwerks (E:\) als E:/.</summary>
        static string CleanPath(string? p)
        {
            p ??= "";
            if (Regex.IsMatch(p, @"^[A-Za-z]:[\\/]+$")) return p.Substring(0, 2) + @"/";
            return p.TrimEnd('\\', '/');
        }

        // ---------- Blatt ----------

        static string E(string? s) =>
            (s ?? "").Replace("&", @"&amp;").Replace("<", @"&lt;").Replace(">", @"&gt;").Replace("\"", @"&quot;").Replace("'", @"&#39;");

        static string P(string cls, string text) => @"<p class=""" + cls + @""">" + E(text) + @"</p>" + NL;

        static string Pre(IEnumerable<string> lines) => @"<pre>" + string.Join(NL, lines.Select(E)) + @"</pre>" + NL;

        /// <summary>
        /// Das Blatt als HTML: Job, Datum, Kennwort, je verschlüsseltem Ziel Art, Konto (Anzeigename aus <paramref name="accounts"/>) und
        /// Ordner, die restic-Version und die Kurzanleitung in vier Schritten. Alle Werte sind HTML-kodiert; Sprache wie die Oberfläche. Ohne Kennwort oder ohne
        /// verschlüsseltes Ziel: ArgumentException. Startet restic (Version): nicht auf dem UI-Thread.
        /// </summary>
        public static string Html(BackupJobDefinition job, string password, IEnumerable<Account>? accounts, DateTime now)
        {
            ArgumentNullException.ThrowIfNull(job);
            // ein Blatt ohne Kennwort ließe sich bestätigen und wäre wertlos (Review M4)
            if (string.IsNullOrEmpty(password)) throw new ArgumentException(@"Kennwort fehlt", nameof(password));
            var accs = accounts == null ? new List<Account>() : accounts.Where(a => a != null).ToList();
            var targets = job.Targets.Where(t => t.Store == TargetStore.Encrypted).ToList();
            if (targets.Count == 0) throw new ArgumentException(@"Der Job hat kein verschlüsseltes Ziel", nameof(job));
            BackupJob core = TargetJobRunner.ToBackupJob(job);
            string version = ResticVersion();
            string restoreDir = RestoreDirText;
            List<string> sources = job.Sources.Where(s => s != null).Select(s => s.Path ?? "").ToList();
            bool share = HasShare(Volumes(sources));
            const string toolDir = @"C:\restic";
            string title = L.T("Notfallblatt der verschlüsselten Sicherung");

            var sb = new StringBuilder();
            sb.Append(@"<!DOCTYPE html>" + NL + @"<html lang=""").Append(E(L.Current)).Append(@""">" + NL + @"<head>" + NL + @"<meta charset=""utf-8"">" + NL + @"<title>")
              .Append(E(title)).Append(@" – ").Append(E(job.Name)).Append(@"</title>" + NL + @"<style>").Append(Css).Append(@"</style>" + NL + @"</head>" + NL + @"<body>" + NL);
            sb.Append(@"<h1>").Append(E(title)).Append(@"</h1>" + NL);
            sb.Append(@"<p class=""meta"">").Append(E(L.T("Job"))).Append(@": <b>").Append(E(job.Name)).Append(@"</b> · ")
              .Append(E(L.T("Erstellt am"))).Append(' ').Append(E(now.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture))).Append(@"</p>" + NL);

            // Kennwort
            sb.Append(@"<h2>").Append(E(L.T("Kennwort"))).Append(@"</h2>" + NL);
            sb.Append(@"<div class=""pw"">").Append(E(password)).Append(@"</div>" + NL);
            sb.Append(P(@"note", L.T("Genau so eintippen, wie es hier steht: Groß- und Kleinschreibung, Bindestriche und Leerzeichen gehören dazu. Ohne dieses Kennwort sind die gesicherten Daten unwiederbringlich verloren; es gibt keine Möglichkeit, es zurückzusetzen.")));
            sb.Append(P(@"warn", L.T("Dieses Blatt nicht nur in einem Ordner ablegen, der allein in diese verschlüsselte Sicherung geht: Das Kennwort wäre dann genau dort eingeschlossen, wo man es ohne Kennwort nie erreicht. Ausdrucken und sicher aufbewahren. Wer dieses Blatt hat, kann die Sicherung lesen: nicht weitergeben.")));

            // Ziele
            sb.Append(@"<h2>").Append(E(L.T("Wo die verschlüsselte Sicherung liegt"))).Append(@"</h2>" + NL);
            foreach (JobTarget t in targets)
            {
                sb.Append(@"<div class=""target"">").Append(@"<table>" + NL);
                sb.Append(@"<tr><th>").Append(E(L.T("Ziel"))).Append(@"</th><td>").Append(E(TargetJob.DisplayName(t))).Append(@"</td></tr>" + NL);
                sb.Append(@"<tr><th>").Append(E(L.T("Art"))).Append(@"</th><td>").Append(E(TargetSetup.KindText((TargetKind)(int)t.Kind))).Append(@"</td></tr>" + NL);
                if (t.IsCloud)
                {
                    Account? a = accs.FirstOrDefault(x => string.Equals(x.Remote, t.Remote, StringComparison.OrdinalIgnoreCase));
                    if (a != null && !string.IsNullOrWhiteSpace(a.Name))
                        sb.Append(@"<tr><th>").Append(E(L.T("Konto"))).Append(@"</th><td>").Append(E(a.Name)).Append(@"</td></tr>" + NL);
                }
                string folder = t.IsCloud ? @"/" + (t.Path ?? "").Replace('\\', '/').Trim('/') : (t.Path ?? "");
                sb.Append(@"<tr><th>").Append(E(L.T("Ordner"))).Append(@"</th><td>").Append(E(folder)).Append(@"</td></tr>" + NL);
                sb.Append(@"</table>" + NL);
                sb.Append(P(@"note", L.T("Befehle für dieses Ziel:")));
                string tag = TagOf(job, core, t, out bool unsure);
                sb.Append(Pre(RestoreCommands(t, tag, restoreDir, sources)));
                if (unsure)
                    sb.Append(P(@"warn", L.F("Die gemerkte Verbindung zu dieser Sicherung ist beschädigt; die Marke {0} ist die des Jobs und kann abweichen. Zeigt „snapshots“ keinen Stand, den Befehl ohne „--tag {0}“ eingeben: Er listet alle Stände mit ihren Marken. Dann in beiden Befehlen die Marke aus der Liste einsetzen.", tag)));
                if (share)
                    sb.Append(P(@"note", L.F("Eine Quelle liegt auf einer Netzfreigabe: Darum steht für jedes Laufwerk und jede Freigabe ein eigener Befehl „restore“. Geben Sie sie nacheinander ein. Eine Datei {0} liegt danach in {1}.", @"\\server\share\a.jpg", CleanPath(restoreDir).TrimEnd('/', '\\') + @"\server\share\a.jpg")));
                if (t.IsCloud)
                    sb.Append(P(@"note", L.T("NAME steht für den Namen, den Sie beim Einrichten von rclone (Befehl „rclone config“) frei wählen; im Befehl muss derselbe Name stehen wie dort.")));
                sb.Append(@"</div>" + NL);
            }

            // Anleitung
            sb.Append(@"<h2>").Append(E(L.T("So holen Sie die Daten zurück"))).Append(@"</h2>" + NL);
            if (version.Length > 0)
                sb.Append(P(@"note", L.F("Die Sicherung wurde mit restic {0} angelegt. Verwenden Sie diese oder eine neuere Version.", version)));
            sb.Append(@"<ol>" + NL);
            sb.Append(@"<li>").Append(E(L.F("restic laden: Auf {0} den Download für Windows wählen, die ZIP-Datei entpacken und die darin enthaltene Datei in „restic.exe“ umbenennen. Legen Sie sie in einen eigenen Ordner, zum Beispiel {1}. Öffnen Sie dann die Eingabeaufforderung (Windows-Taste, „cmd“ eintippen, Eingabetaste) und teilen Sie ihr den Ordner mit:", @"https://restic.net", toolDir)))
              .Append(Pre(new[] { @"set PATH=%PATH%;" + toolDir }))
              .Append(E(L.T("In PowerShell lautet die Zeile stattdessen:")))
              .Append(Pre(new[] { @"$env:PATH += "";" + toolDir + @"""" }))
              .Append(P(@"note", L.T("Haben Sie einen anderen Ordner gewählt, tragen Sie in diesen Zeilen stattdessen diesen Ordner ein."))).Append(@"</li>" + NL);
            sb.Append(@"<li>").Append(E(L.F("Nur bei einem Cloud-Ziel (Dropbox, OneDrive, Google Drive): rclone laden. Auf {0} den Download für Windows wählen, entpacken und „rclone.exe“ in denselben Ordner legen. Dann „rclone config“ eingeben, mit „n“ eine neue Verbindung anlegen, als Namen NAME (oder einen eigenen, dann überall im Befehl ersetzen) vergeben, den Dienst wählen und sich im Browser mit dem oben genannten Konto anmelden. Bei einem Ziel auf einem Laufwerk oder im Netz entfällt dieser Schritt.", @"https://rclone.org")))
              .Append(@"</li>" + NL);
            sb.Append(@"<li>").Append(E(L.T("Stände auflisten: Den Befehl „snapshots“ von oben eingeben. restic fragt nach dem Kennwort: das Kennwort von diesem Blatt eintippen (es wird beim Tippen nicht angezeigt) und die Eingabetaste drücken. Erscheint eine Liste, stimmen Ziel und Kennwort.")))
              .Append(@"</li>" + NL);
            sb.Append(@"<li>").Append(E(L.F("Letzten Stand zurückholen: Den Befehl „restore“ von oben eingeben, die Frage nach dem Kennwort wie im vorigen Schritt beantworten. Der Zielordner nach „--target“ soll leer sein oder noch nicht existieren (hier {0}); wählen Sie einen Ordner mit genug freiem Platz. restic legt darin den ursprünglichen Pfad der Dateien wieder an: Eine Datei {1} liegt danach in {2}.", restoreDir, @"C:\Daten\Bilder\a.jpg", CleanPath(restoreDir) + @"\C\Daten\Bilder\a.jpg")))
              .Append(@"</li>" + NL + @"</ol>" + NL);
            sb.Append(P(@"note", L.T("Meldet restic am Ende „Fatal: There were 1 errors“ mit „failed to restore timestamp“ für einen Ordner wie C:\\Users, sind die Dateien trotzdem vollständig zurückgeholt: Windows erlaubt bei solchen schreibgeschützten Ordnern nur nicht, das Änderungsdatum zu setzen.")));
            sb.Append(@"</body>" + NL + @"</html>" + NL);
            return sb.ToString();
        }

        /// <summary>
        /// Schreibt das Blatt als UTF-8 mit BOM, atomar: erst in eine Zwischendatei im selben Ordner (auf den Datenträger geschrieben), dann an
        /// ihren Platz verschoben. Nach einem Fehler bleibt die bisherige Datei und keine Zwischendatei zurück; der Fehler geht an den Aufrufer.
        /// </summary>
        public static void Save(string path, string html)
        {
            ArgumentNullException.ThrowIfNull(path);
            ArgumentNullException.ThrowIfNull(html);
            string full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            string tmp = full + @"." + Guid.NewGuid().ToString(@"N") + @".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] b = new UTF8Encoding(true).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(html)).ToArray();
                    fs.Write(b, 0, b.Length);
                    fs.Flush(true);
                }
                File.Move(tmp, full, true);
            }
            catch (Exception)
            {
                try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* der eigentliche Fehler zählt */ }
                throw;
            }
        }

        /// <summary>
        /// Die Version der mitgelieferten restic.exe („0.20.0“) aus „restic version“; leer, wenn restic fehlt, nicht startet oder nicht innerhalb
        /// von 15 s antwortet (dann fehlt die Zeile auf dem Blatt). Braucht weder Repository noch Kennwort; gestartet wird nur der volle Pfad aus
        /// <see cref="BackupPaths.Restic"/>, ohne fremde RESTIC_*-/RCLONE_*-Einstellungen.
        /// </summary>
        public static string ResticVersion()
        {
            try
            {
                string exe = BackupPaths.Restic;
                if (string.IsNullOrEmpty(exe) || !Path.IsPathFullyQualified(exe) || !File.Exists(exe)) return "";
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                psi.ArgumentList.Add(@"version");
                foreach (string k in psi.Environment.Keys.Where(k => k.StartsWith(@"RESTIC_", StringComparison.OrdinalIgnoreCase)
                                                                  || k.StartsWith(@"RCLONE_", StringComparison.OrdinalIgnoreCase)).ToList())
                    psi.Environment.Remove(k);
                using var p = Process.Start(psi);
                if (p == null) return "";
                p.StandardInput.Close();
                var err = p.StandardError.ReadToEndAsync();
                var outp = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(15000))
                {
                    try { p.Kill(true); } catch (Exception) { }
                    return "";
                }
                if (p.ExitCode != 0) return "";
                Match m = Regex.Match(outp.Result, @"^restic\s+(\d[^\s]*)", RegexOptions.Multiline);
                return m.Success ? m.Groups[1].Value : "";
            }
            catch (Exception)
            {
                return "";
            }
        }
    }
}
