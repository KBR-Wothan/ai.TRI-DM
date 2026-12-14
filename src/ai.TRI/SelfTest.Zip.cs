using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace Aitri
{
    // Selbsttest „zip“ (Konzept 5.8): ein zip mit 100.000 Einträgen als Listenquelle – erste Einträge, Sortieren, Filtern. Siehe SelfTest.
    public static partial class SelfTest
    {
        /// <summary>Messungen des zip-Tests in der Reihenfolge der Ausgabe, mit fester Grenze in ms (Konzept 5.8).</summary>
        static readonly (string Name, int LimitMs)[] ZipLimits = { (@"zipFirst", 100), (@"zipSort", 200), (@"zipFilter", 200) };

        const string ZipFileName = @"Archiv.zip";
        const int ZipEntrySize = 16;
        const int ZipFolders = 100;

        /// <summary>
        /// zip-Test (siehe Klassenbeschreibung) über <paramref name="platform"/>: legt in <c>dir</c> ein zip mit n Einträgen (gespeichert, je 16 Byte,
        /// in bis zu 100 Ordnern) an, zeigt es als flache Liste in einem <see cref="PanelTab"/>, misst und löscht das zip wieder – auch bei einem
        /// Fehler. Der Ordner muss leer sein oder darf noch nicht existieren (dann wird er angelegt und am Ende entfernt).
        /// </summary>
        public static int RunZip(SelfTestRequest request, IPlatform platform)
        {
            IFileSystem fs = platform.Fs;
            string dir;
            try { dir = FsPath.Normalize(Path.GetFullPath(request.Dir ?? "")); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return Fail(ex.Message); }
            string zip = FsPath.Combine(dir, ZipFileName);
            List<string> lines;
            bool leftover = false;
            try
            {
                FileEntry? existing = fs.Stat(dir);
                bool created = existing == null;
                if (existing is { IsDir: false }) return Fail(L.F("Kein Ordner: {0}", dir));
                if (existing != null && fs.Enumerate(dir, CancellationToken.None).Any()) return Fail(L.F("Der Ordner ist nicht leer: {0}", dir));
                if (created) fs.CreateDirectory(dir);
                try
                {
                    WriteZip(zip, request.Count);
                    lines = MeasureZip(platform, dir, zip, request.Count);
                }
                finally
                {
                    leftover = !DeleteQuietly(fs, zip);
                    if (created && !leftover) DeleteDirQuietly(fs, dir);
                }
            }
            catch (FsException ex) { return Fail(ex.Message); }
            catch (InvalidOperationException ex) { return Fail(ex.Message); }
            catch (IOException ex) { return Fail(ex.Message); }
            catch (UnauthorizedAccessException ex) { return Fail(ex.Message); }
            catch (InvalidDataException ex) { return Fail(ex.Message); }

            if (!Write(request, lines)) return ErrorExit;
            if (leftover) return Fail(L.F("{0} Testdateien ließen sich nicht löschen: {1}", 1, dir));
            return lines.Count(l => !l.EndsWith(" ok", StringComparison.Ordinal));
        }

        /// <summary>Löscht eine Datei (kurz gesperrt, z. B. vom Virenscanner: noch zweimal versucht); false, wenn sie liegen blieb.</summary>
        static bool DeleteQuietly(IFileSystem fs, string path)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    fs.DeleteFile(path);
                    return true;
                }
                catch (FsException ex) when (ex.Error == FsError.NotFound) { return true; }
                catch (FsException) { Thread.Sleep(200); }
            }
            return false;
        }

        /// <summary>
        /// Schreibt das zip: <paramref name="count"/> Dateien zu je 16 Byte, gespeichert (ohne Packen), gleichmäßig auf höchstens 100 Ordner verteilt,
        /// mit verschiedenen Zeiten (die Sortierung nach Datum muss etwas ordnen). Namen wie die Testdateien von <c>perf</c>.
        /// </summary>
        static void WriteZip(string zip, int count)
        {
            int folders = Math.Clamp(count / 1000, 1, ZipFolders);
            string[] folderNames = Enumerable.Range(1, folders).Select(i => @"Ordner " + i.ToString(@"000", CultureInfo.InvariantCulture)).ToArray();
            string[] names = TestNames(count);
            byte[] data = new byte[ZipEntrySize];
            var first = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            using var file = new FileStream(zip, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
            using var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false);
            for (int i = 0; i < count; i++)
            {
                ZipArchiveEntry e = archive.CreateEntry(folderNames[i % folders] + "/" + names[i], CompressionLevel.NoCompression);
                e.LastWriteTime = new DateTimeOffset(first.AddSeconds((i * 7919L) % 100_000_000L));
                data[0] = (byte)i;
                using Stream s = e.Open();
                s.Write(data, 0, data.Length);
            }
        }

        /// <summary>
        /// Zeigt das zip als flache Liste (alle Einträge, wie Strg+B im Archiv) in einem <see cref="PanelTab"/>: <c>zipFirst</c> bis die ersten
        /// Einträge in der Ansicht stehen, <c>zipSort</c> die langsamste der vier Sortierungen, <c>zipFilter</c> das langsamere von Filtern und
        /// Zurücknehmen des Filters. Das Panel wird danach geschlossen.
        /// </summary>
        static List<string> MeasureZip(IPlatform platform, string dir, string zip, int count)
        {
            var sw = new Stopwatch();
            TimeSpan first = TimeSpan.Zero;
            DirectoryView view;
            using (var tab = new PanelTab(platform, dir))
            {
                tab.Changed += () =>
                {
                    if (first == TimeSpan.Zero && tab.View.Visible.Count > 0) first = sw.Elapsed;
                };
                var source = new ZipSource(platform.Fs, zip, zip, "").AsFlat();
                sw.Start();
                tab.ShowListAsync(source).GetAwaiter().GetResult();
                if (tab.State != LoadState.Idle)
                    throw new InvalidOperationException(tab.Error ?? L.F("Der Testordner wurde nicht gelesen: {0}", dir));
                view = tab.View;
            }
            if (view.Visible.Count != count)
                throw new InvalidOperationException(L.F("Der Testordner wurde nicht vollständig gelesen: {0} von {1} Einträgen", view.Visible.Count, count));

            // jede Sortierung ausgehend von einer anderen Reihenfolge (wie bei perf); gemessen wird die langsamste
            TimeSpan sort = Max(Time(() => view.SetSort(SortKey.Ext)), Time(() => view.SetSort(SortKey.Size)),
                Time(() => view.SetSort(SortKey.Modified)), Time(() => view.SetSort(SortKey.Name)));
            TimeSpan filter = Max(Time(() => view.SetFilter(FilterText)), Time(() => view.SetFilter("")));
            if (view.Visible.Count != count)
                throw new InvalidOperationException(L.F("Der Testordner wurde nicht vollständig gelesen: {0} von {1} Einträgen", view.Visible.Count, count));

            var times = new Dictionary<string, TimeSpan> { [@"zipFirst"] = first, [@"zipSort"] = sort, [@"zipFilter"] = filter };
            return ZipLimits.Select(p => Line(p.Name, times[p.Name], p.LimitMs)).ToList();
        }

        static TimeSpan Max(params TimeSpan[] times) => times.Max();
    }
}
