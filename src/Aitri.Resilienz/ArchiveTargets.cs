using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri.Resilienz
{
    /// <summary>Archivziele, für die „Prüfen“ einen Ordner bewertet; mehrere zugleich, es gilt jeweils das strengste.</summary>
    [Flags]
    public enum ArchiveTarget
    {
        None = 0, OneDrive = 1, Dropbox = 2, GoogleDrive = 4, ICloud = 8, Windows = 16, MacOs = 32, Linux = 64, Fat32 = 128,
    }

    /// <summary>
    /// Ein Archivziel mit seinen Grenzen: Pfadlänge (Zeichen bzw. Bytes), Dateigröße (GB), Ordnertiefe – 0 heißt „begrenzt das nicht“.
    /// <see cref="Hint"/> ist der deutsche Hilfetext (übersetzt beim Anzeigen).
    /// </summary>
    public sealed record ArchiveTargetInfo(ArchiveTarget Target, string Name, int MaxPath, int MaxSizeGb, int MaxDepth, string Hint);

    /// <summary>Ein abgeleiteter Grenzwert: Wert und welche Ziele ihn bestimmen (leer = Vorgabe).</summary>
    public sealed record DerivedLimit(int Value, IReadOnlyList<ArchiveTarget> From);

    /// <summary>
    /// Grenzwerte aus den angekreuzten Archivzielen (aus dem früheren ArchiveManager, dort in der Oberfläche): je Grenze gilt das strengste
    /// angekreuzte Ziel, ohne passendes Ziel die Vorgabe. Dateiname und Elemente je Ordner hängen von keinem Ziel ab (Praxiswerte).
    /// </summary>
    public static class ArchiveTargets
    {
        public const int DefaultMaxPath = 400, DefaultMaxSizeGb = 250, DefaultMaxDepth = 100, DefaultMaxName = 50, DefaultMaxItems = 9999;

        /// <summary>Ab Werk angekreuzt: OneDrive/SharePoint.</summary>
        public const ArchiveTarget Default = ArchiveTarget.OneDrive;

        public static readonly IReadOnlyList<ArchiveTargetInfo> All = new[]
        {
            new ArchiveTargetInfo(ArchiveTarget.OneDrive, "OneDrive/SharePoint", 400, 250, 0,
                "OneDrive / SharePoint (Microsoft 365):\n" +
                "• Datei höchstens 250 GB\n" +
                "• Gesamter Pfad einschließlich Dateiname höchstens 400 Zeichen, jeder einzelne Ordner- oder Dateiname höchstens 255\n" +
                "• Verbotene Zeichen: \" * : < > ? / \\ | sowie Leerzeichen am Anfang oder Ende des Namens\n" +
                "• Gesperrte Namen: .lock, CON, PRN, AUX, NUL, COM0–COM9, LPT0–LPT9, desktop.ini, _vti_ im Namen, ~$ am Anfang\n" +
                "• SharePoint: Ab 5.000 Elementen in einem Ordner greift die Listenansichtsschwelle – Sortieren, Filtern und manche Ansichten funktionieren dann nicht mehr\n" +
                "Achtung: Explorer und Office-Programme unter Windows kommen oft nur mit 260 Zeichen zurecht, auch wenn OneDrive 400 erlaubt."),
            new ArchiveTargetInfo(ArchiveTarget.Dropbox, "Dropbox", 0, 2048, 0,
                "Dropbox:\n" +
                "• Datei höchstens 2 TB über die Desktop-App; im Browser sind Uploads über 375 GB unzuverlässig\n" +
                "• Dropbox empfiehlt Pfade unter 260 Zeichen\n" +
                "• Dateien mit < > : \" | ? * im Namen oder mit Leerzeichen bzw. Punkt am Namensende werden auf Windows-Rechnern nicht synchronisiert\n" +
                "• Groß-/Kleinschreibung wird nicht unterschieden: Brief.txt und brief.txt gelten als Konflikt"),
            new ArchiveTargetInfo(ArchiveTarget.GoogleDrive, "Google Drive", 0, 5120, 20,
                "Google Drive:\n" +
                "• Datei höchstens 5 TB\n" +
                "• Höchstens 750 GB Upload pro Tag und Nutzer – ein großes Archiv braucht daher mehrere Tage\n" +
                "• Ein Ordner darf höchstens 500.000 Elemente direkt enthalten\n" +
                "• Verschachtelung: höchstens 100 Ordnerebenen in „Meine Ablage“, in geteilten Ablagen nur 20\n" +
                "• Geteilte Ablage insgesamt: je nach Stand der Google-Angaben 400.000 bis 500.000 Elemente\n" +
                "Tageslimit und Ebenentiefe prüft dieses Programm nicht."),
            new ArchiveTargetInfo(ArchiveTarget.ICloud, "iCloud Drive", 0, 50, 0,
                "iCloud Drive:\n" +
                "• Datei höchstens 50 GB (beim Hochladen über iCloud.com im Browser nur 10 GB)\n" +
                "• Namen mit Punkt am Anfang gelten als versteckt und werden nicht synchronisiert\n" +
                "• Groß-/Kleinschreibung wird nicht unterschieden"),
            new ArchiveTargetInfo(ArchiveTarget.Windows, "Windows (NTFS/exFAT)", 259, 0, 0,
                "Windows mit NTFS oder exFAT:\n" +
                "• Klassische Pfadgrenze MAX_PATH: 260 Zeichen einschließlich Laufwerk und Abschlusszeichen, nutzbar also 259. Längere Pfade (bis 32.767 Zeichen) funktionieren nur, wenn sie in Windows freigeschaltet sind und das jeweilige Programm sie unterstützt – der Explorer und viele Anwendungen tun das nicht.\n" +
                "• Ordner- oder Dateiname höchstens 255 Zeichen\n" +
                "• Verbotene Zeichen: \\ / : * ? \" < > | und Steuerzeichen; Namen dürfen nicht auf Leerzeichen oder Punkt enden\n" +
                "• Reservierte Namen: CON, PRN, AUX, NUL, COM1–COM9, LPT1–LPT9, auch mit Endung (CON.txt)\n" +
                "• Dateigröße: NTFS 16 TB und mehr, exFAT praktisch unbegrenzt\n" +
                "Ankreuzen setzt die Pfadgrenze auf 259. Die Namensregeln von Windows werden ohnehin immer geprüft."),
            new ArchiveTargetInfo(ArchiveTarget.MacOs, "macOS (APFS)", 1024, 0, 0,
                "macOS mit APFS:\n" +
                "• Name höchstens 255 Bytes in UTF-8. Umlaute und ß belegen 2 Bytes, viele Sonderzeichen 3, Emojis 4 – ein Name aus 130 Umlauten ist also schon zu lang.\n" +
                "• Pfad höchstens 1.024 Bytes (PATH_MAX)\n" +
                "• Groß-/Kleinschreibung wird standardmäßig nicht unterschieden\n" +
                "• Der Doppelpunkt ist im Namen nicht erlaubt\n" +
                "• Dateigröße praktisch unbegrenzt\n" +
                "Ankreuzen schaltet die Prüfung „Name über 255 Bytes“ ein und begrenzt die Pfadlänge auf 1.024."),
            new ArchiveTargetInfo(ArchiveTarget.Linux, "Linux (ext4 u. a.)", 4096, 0, 0,
                "Linux mit ext4, XFS oder Btrfs:\n" +
                "• Name höchstens 255 Bytes in UTF-8 (Umlaute zählen 2 Bytes)\n" +
                "• Pfad höchstens 4.096 Bytes (PATH_MAX)\n" +
                "• Verboten sind nur der Schrägstrich / und das Nullzeichen\n" +
                "• Groß-/Kleinschreibung WIRD unterschieden: Brief.txt und brief.txt sind zwei verschiedene Dateien\n" +
                "• Dateigröße bei ext4 bis 16 TB\n" +
                "• Ältere Systeme mit ext3 (auch manche NAS): höchstens 31.998 Unterordner je Ordner\n" +
                "Ankreuzen schaltet die Prüfung „Name über 255 Bytes“ ein."),
            new ArchiveTargetInfo(ArchiveTarget.Fat32, "FAT32 (USB-Stick)", 0, 4, 0,
                "FAT32 (ältere USB-Sticks, SD-Karten bis 32 GB, viele Geräte wie Fernseher, Kameras, Autoradios):\n" +
                "• Datei höchstens 4 GB minus 1 Byte (4.294.967.295 Bytes) – eine größere Datei lässt sich gar nicht kopieren\n" +
                "• Höchstens 65.534 Einträge je Ordner. Lange Dateinamen belegen mehrere Einträge (einer je 13 Zeichen plus einer für den Kurznamen); bei Namen mit 30 bis 50 Zeichen ist daher schon bei rund 13.000 bis 20.000 Dateien Schluss.\n" +
                "• Name höchstens 255 Zeichen; Groß-/Kleinschreibung wird nicht unterschieden\n" +
                "Ankreuzen setzt die Größengrenze auf 4 GB. exFAT hat diese Grenzen nicht."),
        };

        public static DerivedLimit MaxPath(ArchiveTarget on) => Derive(on, t => t.MaxPath, DefaultMaxPath);

        public static DerivedLimit MaxSizeGb(ArchiveTarget on) => Derive(on, t => t.MaxSizeGb, DefaultMaxSizeGb);

        public static DerivedLimit MaxDepth(ArchiveTarget on) => Derive(on, t => t.MaxDepth, DefaultMaxDepth);

        static DerivedLimit Derive(ArchiveTarget on, Func<ArchiveTargetInfo, int> limit, int fallback)
        {
            var hit = All.Where(t => (on & t.Target) != 0 && limit(t) > 0).ToList();
            if (hit.Count == 0) return new DerivedLimit(fallback, Array.Empty<ArchiveTarget>());
            int min = hit.Min(limit);
            return new DerivedLimit(min, hit.Where(t => limit(t) == min).Select(t => t.Target).ToList());
        }

        /// <summary>
        /// Einstellungen zum Einlesen von <paramref name="root"/>: Grenzen wie angegeben (Pfad, Name, Elemente, Tiefe, Größe in GB),
        /// dazu aus den Zielen: iCloud (Punkt am Namensanfang), Namen in Bytes (macOS, Linux) und bei FAT32 höchstens 4 GB minus 1 Byte.
        /// </summary>
        public static Options Options(string root, ArchiveTarget on, int maxPath, int maxName, int maxItems, int maxDepth, int maxSizeGb)
        {
            var o = new Options
            {
                Root = root, MaxPath = maxPath, MaxName = maxName, MaxItems = maxItems, MaxDepth = maxDepth, MaxSize = (long)maxSizeGb << 30,
                ICloud = (on & ArchiveTarget.ICloud) != 0,
                ByteNames = (on & (ArchiveTarget.MacOs | ArchiveTarget.Linux)) != 0,
            };
            // FAT32 fasst höchstens 4 GB minus 1 Byte je Datei
            if ((on & ArchiveTarget.Fat32) != 0 && o.MaxSize >= (4L << 30)) o.MaxSize = (4L << 30) - 1;
            return o;
        }
    }
}
