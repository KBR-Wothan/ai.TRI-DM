#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Welche Ziele beim Anstecken eines Laufwerks laufen (Spec 4.11, U19). Je Job mit „Beim Anstecken des Laufwerks sichern“ die lokalen Ziele
    /// (Laufwerksbuchstabe; Netz und Cloud nie), deren relativer Pfad auf dem angesteckten Laufwerk das Kennzeichen des Ziels trägt:
    /// <list type="bullet">
    /// <item>Zeitreise: <c>&lt;Ziel&gt;\_archivemanager\job.txt</c>, zweite Zeile = Id des Jobs (32 Hex-Zeichen). Eine Kennung eines anderen Jobs
    /// (ein fremdes Laufwerk mit demselben Buchstaben) oder gar keine (vor dem ersten echten Lauf): kein Lauf.</item>
    /// <item>Verschlüsselt: lokale Bindung des Ziels vorhanden und am Ziel <c>config</c> sowie <c>keys</c> – die Kennung des Repositorys prüft
    /// dann der Lauf.</item>
    /// </list>
    /// Liegt der gespeicherte Pfad auf diesem Laufwerk: fällig. Liegt er auf einem anderen Buchstaben, trägt aber der gleiche relative Pfad hier
    /// das Kennzeichen: nicht gesichert, sondern gemeldet (<see cref="ArrivalMoved"/>). Dateien nur über die übergebenen Zugriffe (nie auf dem
    /// UI-Thread aufrufen).
    /// </summary>
    public static class DriveArrival
    {
        /// <param name="jobs">Die Sicherungs-Jobs (andere Arten gibt es hier nicht).</param>
        /// <param name="root">Wurzel des angesteckten Laufwerks, wie <c>E:\</c>.</param>
        /// <param name="readFile">Inhalt einer Datei, null wenn sie fehlt oder nicht lesbar ist.</param>
        /// <param name="exists">Gibt es die Datei bzw. den Ordner?</param>
        /// <param name="hasBinding">Hat das Ziel (Job-Id, Ziel-Id) eine lokale Bindung an ein verschlüsseltes Repository?</param>
        public static (IReadOnlyList<ArrivalHit> Due, IReadOnlyList<ArrivalMoved> Moved) Check(IEnumerable<BackupJobDefinition> jobs, string root,
            Func<string, byte[]?> readFile, Func<string, bool> exists, Func<Guid, string, bool> hasBinding)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            ArgumentNullException.ThrowIfNull(root);
            ArgumentNullException.ThrowIfNull(readFile);
            ArgumentNullException.ThrowIfNull(exists);
            ArgumentNullException.ThrowIfNull(hasBinding);
            var due = new List<ArrivalHit>();
            var moved = new List<ArrivalMoved>();
            if (DriveOf(root) is not { } drive) return (due, moved);
            string rootDir = drive + @"\";
            foreach (BackupJobDefinition j in jobs)
            {
                if (j == null || !j.RunOnDriveArrival) continue;
                foreach (JobTarget t in j.Targets)
                {
                    if (t == null || t.Kind != JobTargetKind.Local || DriveOf(t.Path) is not { } own) continue;
                    string rel = t.Path.Substring(2).TrimStart('\\', '/');
                    string here = rel.Length == 0 ? rootDir : Path.Combine(rootDir, rel);
                    if (!Marked(j, t, here, readFile, exists, hasBinding)) continue;
                    if (string.Equals(own, drive, StringComparison.OrdinalIgnoreCase)) due.Add(new ArrivalHit(j.Id, j.Name, t.Id, rootDir));
                    else moved.Add(new ArrivalMoved(j.Name, TargetJob.DisplayName(t), here));
                }
            }
            return (due, moved);
        }

        /// <summary>
        /// Hat das verschlüsselte Ziel eine lokale Bindung (repo.txt im Zustandsordner)? Eine beschädigte Bindung zählt als vorhanden – der Lauf
        /// meldet sie dann, statt das Anstecken still zu übergehen; nicht lesbar (gesperrt, verweigert): nein. Legt nichts an.
        /// </summary>
        public static bool HasBinding(Guid jobId, string targetId)
        {
            ArgumentNullException.ThrowIfNull(targetId);
            string id = jobId.ToString(@"N");
            try
            {
                if (!File.Exists(Path.Combine(BackupPaths.TargetStatePath(id, targetId), @"repo.txt"))) return false;
                return ResticRepo.ReadBinding(id, targetId) != null;
            }
            catch (BindingDamagedException)
            {
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                System.Diagnostics.Trace.TraceWarning(@"DriveArrival: binding " + e.GetType().Name);
                return false;
            }
        }

        /// <summary>„E:“ aus einem Pfad mit Laufwerksbuchstaben (<c>E:\…</c>, <c>E:</c>); sonst null (UNC, relativ, Gerätepfad).</summary>
        static string? DriveOf(string? path)
        {
            if (path == null || path.Length < 2 || path[1] != ':' || !char.IsAsciiLetter(path[0])) return null;
            if (path.Length > 2 && path[2] != '\\' && path[2] != '/') return null;   // „E:Ordner“ (relativ zum Laufwerk): kein Ziel
            return char.ToUpperInvariant(path[0]) + ":";
        }

        /// <summary>Trägt der Ordner <paramref name="dir"/> das Kennzeichen dieses Ziels?</summary>
        static bool Marked(BackupJobDefinition j, JobTarget t, string dir, Func<string, byte[]?> readFile, Func<string, bool> exists,
            Func<Guid, string, bool> hasBinding)
        {
            if (t.Store == TargetStore.Encrypted)
                return hasBinding(j.Id, t.Id) && exists(Path.Combine(dir, @"config")) && exists(Path.Combine(dir, @"keys"));
            byte[]? raw = readFile(Path.Combine(dir, TargetLayout.Meta, TargetLayout.JobMarker));
            if (raw == null) return false;
            string[] lines = BackupRunner.Decode(raw).Replace("\r", "").Split('\n');
            return lines.Length >= 2 && string.Equals(lines[1].Trim(), j.Id.ToString(@"N"), StringComparison.OrdinalIgnoreCase);
        }
    }
}
