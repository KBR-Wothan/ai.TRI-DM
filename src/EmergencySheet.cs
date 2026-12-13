using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ToxArchiv
{
    /// <summary>
    /// Das Notfallblatt einer verschlüsselten Sicherung: eine eigenständige HTML-Seite (A4) mit dem Kennwort und den
    /// wörtlichen Befehlen, mit denen sich die Daten ohne dieses Programm zurückholen lassen (nur restic, bei Cloud-Zielen
    /// zusätzlich rclone). Bis die Oberfläche das Wiederherstellen kann, ist dieses Blatt der einzige Weg zurück – die
    /// Befehle sind deshalb in den Tests wörtlich ausgeführt.
    ///
    /// Die Befehle enthalten kein Kennwort: restic fragt danach, wenn RESTIC_PASSWORD nicht gesetzt ist, und das Kennwort
    /// stünde sonst im Verlauf der Eingabeaufforderung. Das Blatt nennt nie den internen Namen des rclone-Remotes und keine
    /// Anmeldedaten; für Cloud-Ziele steht im Befehl der Platzhalter NAME.
    ///
    /// HTML, CSS und Befehle stehen als wörtliche Zeichenketten (@"…"): lang.ps1 sammelt sie nicht, sie sind nicht zu
    /// übersetzen. Alle Sätze gehen über L.T/L.F.
    /// </summary>
    public static class EmergencySheet
    {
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
        static string RestoreDirText { get { return L.T("C:\\Wiederherstellung"); } }

        // ---------- Befehle ----------

        /// <summary>Die wörtlichen Befehle für ein Ziel: Stände auflisten und den letzten Stand in den Ordner restoreDir
        /// zurückholen. Mit "restic" (nicht dem Pfad der mitgelieferten Datei) und ohne Kennwort: restic fragt danach. Bei
        /// Cloud-Zielen steht statt des internen Remote-Namens der Platzhalter NAME in der Adresse.</summary>
        public static List<string> RestoreCommands(BackupTarget t, string tag, string restoreDir)
        {
            string repo = @"restic -r """ + Address(t) + @"""";
            string tg = @" --tag " + Quote(tag);
            return new List<string>
            {
                repo + @" snapshots" + tg,
                repo + @" restore latest" + tg + @" --target """ + CleanPath(restoreDir) + @""""
            };
        }

        /// <summary>Marken sind "csam-" und Hexzeichen und brauchen keine Anführungszeichen; eine übernommene Marke mit anderen
        /// Zeichen bekommt welche.</summary>
        static string Quote(string tag)
        {
            return Regex.IsMatch(tag ?? "", @"^[A-Za-z0-9._-]+$") ? tag : "\"" + tag + "\"";
        }

        /// <summary>Marke der Stände dieses Auftrags an diesem Ziel: die beim Verbinden vorbereitete, sonst die gemerkte, sonst
        /// die Standardmarke (auch bei beschädigter gemerkter Verbindung).</summary>
        static string TagOf(BackupJob job, BackupTarget t)
        {
            if (!string.IsNullOrEmpty(t.PendingTag)) return t.PendingTag;
            try
            {
                var b = ResticRepo.ReadBinding(job.Id, t.Id);
                if (b != null && !string.IsNullOrEmpty(b.Tag)) return b.Tag;
            }
            catch (BindingDamagedException) { }
            return ResticRepo.DefaultTag(job);
        }

        /// <summary>Adresse des Repositorys für den Befehl: lokal und Netz der Pfad, Cloud rclone:NAME:Ordner.</summary>
        static string Address(BackupTarget t)
        {
            if (t.IsCloud) return @"rclone:NAME:" + (t.Path ?? "").Replace('\\', '/').Trim('/');
            return CleanPath(t.Path);
        }

        /// <summary>Pfad für ein Argument in Anführungszeichen: Ein Rückwärts-Schrägstrich vor dem schließenden Anführungszeichen
        /// würde dieses entwerten ("C:\Ordner\" wird zu C:\Ordner" mit Anführungszeichen). Darum ohne abschließenden Trenner;
        /// die Wurzel eines Laufwerks (E:\) als E:/.</summary>
        static string CleanPath(string p)
        {
            p = p ?? "";
            if (Regex.IsMatch(p, @"^[A-Za-z]:[\\/]+$")) return p.Substring(0, 2) + "/";
            return p.TrimEnd('\\', '/');
        }

        // ---------- Blatt ----------

        static string E(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");
        }

        static string P(string cls, string text) { return @"<p class=""" + cls + @""">" + E(text) + "</p>\n"; }
        static string Pre(IEnumerable<string> lines) { return "<pre>" + string.Join("\n", lines.Select(E)) + "</pre>\n"; }

        /// <summary>Das Blatt als HTML: Auftrag, Datum, Kennwort, je verschlüsseltem Ziel Art, Konto und Ordner, die
        /// restic-Version und die Kurzanleitung in vier Schritten. Alle Werte sind HTML-kodiert; Sprache wie die Oberfläche.</summary>
        public static string Html(BackupJob job, string password, IEnumerable<Account> accounts, DateTime now)
        {
            var accs = accounts == null ? new List<Account>() : accounts.ToList();
            var targets = job.Targets.Where(t => t.Mode == StoreMode.Encrypted).ToList();
            if (targets.Count == 0) throw new ArgumentException("Der Auftrag hat kein verschlüsseltes Ziel", "job");
            string version = ResticVersion();
            string restoreDir = RestoreDirText;
            string toolDir = @"C:\restic";
            string title = L.T("Notfallblatt der verschlüsselten Sicherung");

            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\n<html lang=\"").Append(E(L.Current)).Append("\">\n<head>\n<meta charset=\"utf-8\">\n<title>")
              .Append(E(title)).Append(" – ").Append(E(job.Name)).Append("</title>\n<style>").Append(Css).Append("</style>\n</head>\n<body>\n");
            sb.Append("<h1>").Append(E(title)).Append("</h1>\n");
            sb.Append(@"<p class=""meta"">").Append(E(L.T("Auftrag"))).Append(": <b>").Append(E(job.Name)).Append("</b> · ")
              .Append(E(L.T("Erstellt am"))).Append(" ").Append(E(now.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture))).Append("</p>\n");

            // Kennwort
            sb.Append("<h2>").Append(E(L.T("Kennwort"))).Append("</h2>\n");
            sb.Append(@"<div class=""pw"">").Append(E(password)).Append("</div>\n");
            sb.Append(P("note", L.T("Genau so eintippen, wie es hier steht: Groß- und Kleinschreibung, Bindestriche und Leerzeichen gehören dazu. Ohne dieses Kennwort sind die gesicherten Daten unwiederbringlich verloren; es gibt keine Möglichkeit, es zurückzusetzen.")));
            sb.Append(P("warn", L.T("Dieses Blatt nicht nur in einem Ordner ablegen, der allein in diese verschlüsselte Sicherung geht: Das Kennwort wäre dann genau dort eingeschlossen, wo man es ohne Kennwort nie erreicht. Ausdrucken und sicher aufbewahren. Wer dieses Blatt hat, kann die Sicherung lesen: nicht weitergeben.")));

            // Ziele
            sb.Append("<h2>").Append(E(L.T("Wo die verschlüsselte Sicherung liegt"))).Append("</h2>\n");
            foreach (var t in targets)
            {
                sb.Append(@"<div class=""target"">").Append("<table>\n");
                sb.Append("<tr><th>").Append(E(L.T("Art"))).Append("</th><td>").Append(E(TargetSetup.KindText(t.Kind))).Append("</td></tr>\n");
                if (t.IsCloud)
                {
                    var a = accs.FirstOrDefault(x => string.Equals(x.Remote, t.Remote, StringComparison.OrdinalIgnoreCase));
                    if (a != null && !string.IsNullOrWhiteSpace(a.Name))
                        sb.Append("<tr><th>").Append(E(L.T("Konto"))).Append("</th><td>").Append(E(a.Name)).Append("</td></tr>\n");
                }
                string folder = t.IsCloud ? "/" + (t.Path ?? "").Replace('\\', '/').Trim('/') : (t.Path ?? "");
                sb.Append("<tr><th>").Append(E(L.T("Ordner"))).Append("</th><td>").Append(E(folder)).Append("</td></tr>\n");
                sb.Append("</table>\n");
                var cmds = RestoreCommands(t, TagOf(job, t), restoreDir);
                sb.Append(P("note", L.T("Befehle für dieses Ziel:")));
                sb.Append(Pre(cmds));
                if (t.IsCloud)
                    sb.Append(P("note", L.T("NAME steht für den Namen, den Sie beim Einrichten von rclone (Befehl „rclone config“) frei wählen; im Befehl muss derselbe Name stehen wie dort.")));
                sb.Append("</div>\n");
            }

            // Anleitung
            sb.Append("<h2>").Append(E(L.T("So holen Sie die Daten zurück"))).Append("</h2>\n");
            if (version.Length > 0)
                sb.Append(P("note", L.F("Die Sicherung wurde mit restic {0} angelegt. Verwenden Sie diese oder eine neuere Version.", version)));
            sb.Append("<ol>\n");
            sb.Append("<li>").Append(E(L.F("restic laden: Auf {0} den Download für Windows wählen, die ZIP-Datei entpacken und die darin enthaltene Datei in „restic.exe“ umbenennen. Legen Sie sie in einen eigenen Ordner, zum Beispiel {1}. Öffnen Sie dann die Eingabeaufforderung (Windows-Taste, „cmd“ eintippen, Eingabetaste) und teilen Sie ihr den Ordner mit:", "https://restic.net", toolDir)))
              .Append(Pre(new[] { @"set PATH=%PATH%;" + toolDir }))
              .Append(E(L.T("In PowerShell lautet die Zeile stattdessen:")))
              .Append(Pre(new[] { "$env:PATH += \";" + toolDir + "\"" })).Append(P("note", L.T("Haben Sie einen anderen Ordner gewählt, tragen Sie in diesen Zeilen stattdessen diesen Ordner ein."))).Append("</li>\n");
            sb.Append("<li>").Append(E(L.F("Nur bei einem Cloud-Ziel (Dropbox, OneDrive, Google Drive): rclone laden. Auf {0} den Download für Windows wählen, entpacken und „rclone.exe“ in denselben Ordner legen. Dann „rclone config“ eingeben, mit „n“ eine neue Verbindung anlegen, als Namen NAME (oder einen eigenen, dann überall im Befehl ersetzen) vergeben, den Dienst wählen und sich im Browser mit dem oben genannten Konto anmelden. Bei einem Ziel auf einem Laufwerk oder im Netz entfällt dieser Schritt.", "https://rclone.org")))
              .Append("</li>\n");
            sb.Append("<li>").Append(E(L.T("Stände auflisten: Den Befehl „snapshots“ von oben eingeben. restic fragt nach dem Kennwort: das Kennwort von diesem Blatt eintippen (es wird beim Tippen nicht angezeigt) und die Eingabetaste drücken. Erscheint eine Liste, stimmen Ziel und Kennwort.")))
              .Append("</li>\n");
            sb.Append("<li>").Append(E(L.F("Letzten Stand zurückholen: Den Befehl „restore“ von oben eingeben, die Frage nach dem Kennwort wie im vorigen Schritt beantworten. Der Zielordner nach „--target“ soll leer sein oder noch nicht existieren (hier {0}); wählen Sie einen Ordner mit genug freiem Platz. restic legt darin den ursprünglichen Pfad der Dateien wieder an: Eine Datei {1} liegt danach in {2}.", restoreDir, @"C:\Daten\Bilder\a.jpg", CleanPath(restoreDir) + @"\C\Daten\Bilder\a.jpg")))
              .Append("</li>\n</ol>\n");
            sb.Append(P("note", L.T("Meldet restic am Ende „Fatal: There were 1 errors“ mit „failed to restore timestamp“ für einen Ordner wie C:\\Users, sind die Dateien trotzdem vollständig zurückgeholt: Windows erlaubt bei solchen schreibgeschützten Ordnern nur nicht, das Änderungsdatum zu setzen.")));
            sb.Append("</body>\n</html>\n");
            return sb.ToString();
        }

        /// <summary>Schreibt das Blatt als UTF-8 mit Bom, atomar: erst in eine Zwischendatei im selben Ordner, dann umbenannt.
        /// Nach einem Fehler bleibt keine Zwischendatei zurück.</summary>
        public static void Save(string path, string html)
        {
            string full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            string tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, html, new UTF8Encoding(true));
                File.Move(tmp, full, true);
            }
            catch (Exception)
            {
                try { File.Delete(tmp); } catch (Exception) { }
                throw;
            }
        }

        /// <summary>Die Version der mitgelieferten restic.exe („0.20.0“) aus "restic version"; leer, wenn restic nicht startet
        /// oder nicht antwortet (dann fehlt die Zeile auf dem Blatt). Braucht weder Repository noch Kennwort.</summary>
        public static string ResticVersion()
        {
            try
            {
                var psi = new ProcessStartInfo(BackupPaths.Restic, @"version")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (var p = Process.Start(psi))
                {
                    p.StandardInput.Close();
                    var err = p.StandardError.ReadToEndAsync();
                    var outp = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(15000))
                    {
                        try { p.Kill(true); } catch (Exception) { }
                        return "";
                    }
                    if (p.ExitCode != 0) return "";
                    var m = Regex.Match(outp.Result, @"^restic\s+(\d[^\s]*)", RegexOptions.Multiline);
                    return m.Success ? m.Groups[1].Value : "";
                }
            }
            catch (Exception)
            {
                return "";
            }
        }
    }
}
