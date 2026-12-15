using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Aitri.Updates
{
    /// <summary>
    /// Prüft und entpackt ein Release-Paket. Das Paket ist das Zip aus <c>tools\release.ps1</c>: alles liegt im Ordner <c>ai.TRI/</c>. Geprüft
    /// wird gegen ein signiertes <see cref="UpdateManifest"/>: Größe und SHA-256 genau, dann jeder Eintrag (kein Pfad aus dem Ordner heraus, keine
    /// Laufwerke, keine Rückwärtsschritte), Höchstzahl und Höchstgröße, und dass <c>ai.TRI.exe</c> und <c>aitri-updater.exe</c> darin sind.
    /// Wer prüft und entpackt, hält die Datei dabei offen ohne Schreibfreigabe – niemand kann sie dazwischen tauschen.
    /// </summary>
    public static class UpdatePackage
    {
        /// <summary>Der eine Ordner im Paket.</summary>
        public const string Root = @"ai.TRI";

        /// <summary>Diese Dateien muss jedes Paket haben (unter <see cref="Root"/>).</summary>
        public static readonly string[] Required = [@"ai.TRI.exe", @"ai.TRI.dll", UpdateNames.UpdaterExe];

        public const int MaxEntries = 50_000;
        public const long MaxUnpacked = 8L * 1024 * 1024 * 1024;

        /// <summary>Öffnet das Paket zum Lesen; andere dürfen es lesen, aber nicht ändern, löschen oder umbenennen, solange es offen ist.</summary>
        public static FileStream OpenLocked(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        /// <summary>Größe und SHA-256 des Pakets wie im Manifest; sonst <see cref="UpdateException"/>. Der Strom steht danach wieder am Anfang.</summary>
        public static void VerifyHash(Stream package, UpdateManifest manifest)
        {
            ArgumentNullException.ThrowIfNull(package);
            ArgumentNullException.ThrowIfNull(manifest);
            if (package.Length != manifest.Size) throw new UpdateException(L.T("Das heruntergeladene Paket hat nicht die erwartete Größe."));
            package.Position = 0;
            string hash = Convert.ToHexStringLower(SHA256.HashData(package));
            package.Position = 0;
            if (!CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(hash), System.Text.Encoding.ASCII.GetBytes(manifest.Sha256)))
                throw new UpdateException(L.T("Die Prüfsumme des heruntergeladenen Pakets stimmt nicht mit dem signierten Manifest überein."));
        }

        /// <summary>
        /// Prüft jeden Eintrag und gibt die Dateien zurück: Pfad relativ zu <see cref="Root"/> (mit „/“) und Eintrag. Ordner-Einträge zählen nicht.
        /// </summary>
        public static List<(string Relative, ZipArchiveEntry Entry)> CheckEntries(ZipArchive zip)
        {
            ArgumentNullException.ThrowIfNull(zip);
            if (zip.Entries.Count > MaxEntries) throw Bad();
            var files = new List<(string, ZipArchiveEntry)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (ZipArchiveEntry e in zip.Entries)
            {
                string name = e.FullName;
                if (name.Length == 0 || name.Contains('\\') || name.Contains(':') || name.StartsWith('/') || name.Contains('\0')) throw Bad();
                string[] parts = name.Split('/');
                if (parts[0] != Root) throw Bad();
                bool dir = name.EndsWith('/');
                for (int i = 1; i < parts.Length - (dir ? 1 : 0); i++)
                {
                    string p = parts[i];
                    if (p.Length == 0 || p == @"." || p == @".." || p.EndsWith('.') || p.EndsWith(' ')) throw Bad();
                }
                if (dir) continue;
                if (parts.Length < 2) throw Bad();
                string rel = string.Join('/', parts, 1, parts.Length - 1);
                if (!seen.Add(rel)) throw Bad();
                total += e.Length;
                if (e.Length < 0 || total > MaxUnpacked) throw Bad();
                files.Add((rel, e));
            }
            foreach (string r in Required)
                if (!seen.Contains(r)) throw new UpdateException(L.F("Im Paket fehlt {0}.", r));
            return files;

            static UpdateException Bad() => new(L.T("Das Paket enthält ungültige Einträge."));
        }

        /// <summary>
        /// Prüft Größe, Prüfsumme und Einträge und entpackt nach <paramref name="target"/> (leer oder nicht vorhanden; danach liegen dort die
        /// Dateien von <see cref="Root"/>, ohne diesen Ordner). Jeder Zielpfad wird noch einmal gegen <paramref name="target"/> geprüft.
        /// </summary>
        public static void VerifyAndExtract(Stream package, UpdateManifest manifest, string target)
        {
            VerifyHash(package, manifest);
            using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
            List<(string Relative, ZipArchiveEntry Entry)> files = CheckEntries(zip);
            string root = Path.GetFullPath(target);
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).GetEnumerator().MoveNext())
                throw new UpdateException(L.T("Der Ordner zum Entpacken des Updates ist nicht leer."));
            Directory.CreateDirectory(root);
            string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            foreach ((string rel, ZipArchiveEntry entry) in files)
            {
                string dest = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new UpdateException(L.T("Das Paket enthält ungültige Einträge."));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using Stream src = entry.Open();
                using var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                // nie mehr als angegeben: ein Eintrag, der mehr liefert, bricht ab
                byte[] buf = new byte[81920];
                long left = entry.Length;
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    left -= n;
                    if (left < 0) throw new UpdateException(L.T("Das Paket enthält ungültige Einträge."));
                    dst.Write(buf, 0, n);
                }
                if (left != 0) throw new UpdateException(L.T("Das Paket enthält ungültige Einträge."));
            }
        }
    }

    /// <summary>Namen, die App, Hilfsprozess und Paket teilen.</summary>
    public static class UpdateNames
    {
        /// <summary>Der Hilfsprozess, der die Programmdateien austauscht (liegt im Programmordner neben ai.TRI.exe).</summary>
        public const string UpdaterExe = @"aitri-updater.exe";

        /// <summary>Im Programmordner: das entpackte neue Paket, solange der Austausch läuft.</summary>
        public const string NewFolder = @".update-neu";

        /// <summary>Im Programmordner: der vorige Stand (Rücksprung); bleibt bis zum nächsten Update oder Start.</summary>
        public const string OldFolder = @".update-alt";

        /// <summary>Im Programmordner: was ein Rücksprung vom gescheiterten neuen Stand übrig lässt; weg beim nächsten Start.</summary>
        public const string FailedFolder = @".update-fehl";

        /// <summary>
        /// Was ein Update im Programmordner nie anfasst: die Einstellungen des portablen Betriebs (Ordner <c>Einstellungen</c>, <c>portable.txt</c>)
        /// und die eigenen Arbeitsordner (alles, was mit „.update-“ beginnt).
        /// </summary>
        public static bool IsKept(string name) =>
            string.Equals(name, SettingsLocation.PortableFolder, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, SettingsLocation.PortableMarker, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(@".update-", StringComparison.OrdinalIgnoreCase);

        /// <summary>Schalter für ai.TRI.exe nach dem Austausch: danach folgt der Pfad der Datei, die der Start als „gelungen“ anlegt.</summary>
        public const string StartedOption = @"--update-ok";

        /// <summary>Unterordner von %LOCALAPPDATA%\ai.TRI für Downloads und das Protokoll des Hilfsprozesses.</summary>
        public const string WorkFolder = @"Update";
    }
}
