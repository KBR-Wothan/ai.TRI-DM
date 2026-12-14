using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ein Selbsttest aus der Kommandozeile: Art, Ausgabedatei (null = stdout), Grenze in Millisekunden (nur <c>start</c>), Ordner und
    /// Zahl der Testdateien (nur <c>perf</c>).
    /// </summary>
    public sealed record SelfTestRequest(string Kind, string? OutFile, int LimitMs, string? Dir = null, int Count = SelfTest.DefaultCount);

    /// <summary>
    /// Selbsttests über die Kommandozeile; jede Messung ergibt eine Zeile <c>name=&lt;ms&gt;ms &lt;grenze&gt;ms ok|ZU LANGSAM</c>.
    /// <list type="bullet">
    /// <item><c>--selftest start [out=&lt;datei&gt;] [limit=&lt;ms&gt;]</c> startet normal, schreibt nach dem ersten gezeichneten Bild die Zeit
    /// seit dem Prozessstart und beendet sich; Exit 0, sonst 1, wenn die Grenze (Standard 1000 ms) überschritten ist. Er liest die
    /// Einstellungen wie ein normaler Start, schreibt aber keine Einstellungsdatei (<see cref="App.CreateRuntime"/>).</item>
    /// <item><c>--selftest perf dir=&lt;leerer Ordner&gt; [out=&lt;datei&gt;] [count=&lt;n&gt;]</c> legt dort n (Standard 100.000) leere Dateien an,
    /// misst das erste Teilergebnis des Lesens, das vollständige Lesen, Sortieren nach jedem Schlüssel und Filtern mit festen Grenzen
    /// (Konzept 5.7) und räumt auf – auch bei einem Fehler; nur die eigenen Dateien und einen selbst angelegten Ordner. Exit = Zahl der
    /// überschrittenen Grenzen.</item>
    /// <item><c>--selftest search dir=&lt;leerer Ordner&gt; [out=&lt;datei&gt;] [count=&lt;n&gt;]</c> legt dort links und rechts je n (Standard 100.000)
    /// Dateien in bis zu 100 Ordnern an (rechts dieselben Namen mit gleicher Zeit), baut daraus einen Index mit n/5 Dokumenten zu je drei
    /// Seiten Text und misst Suche mit Index, flache Ansicht (Lesen, Sortieren, Filtern) und Vergleich ohne Inhalt (Konzept 5.8; siehe
    /// SelfTest.Search.cs). Aufräumen und Exit wie bei <c>perf</c>; Einstellungen und Index des Nutzers bleiben unberührt.</item>
    /// <item><c>--selftest zip dir=&lt;leerer Ordner&gt; [out=&lt;datei&gt;] [count=&lt;n&gt;]</c> legt dort ein zip mit n (Standard 100.000) Einträgen
    /// (gespeichert, je 16 Byte, bis zu 100 Ordner) an und misst als flache Liste die ersten Einträge, Sortieren und Filtern (SelfTest.Zip.cs);
    /// das zip wird danach gelöscht. <c>--selftest overview [out=&lt;datei&gt;] [count=&lt;n&gt;]</c> rechnet drei eigene Übersichten über n
    /// (Standard 10.000) im Speicher erzeugte Belege (SelfTest.Overview.cs) und schreibt nichts außer der Ausgabedatei. <c>perf</c> misst
    /// zusätzlich <c>mcpList</c>: <c>list_folder</c> des MCP-Servers (1.000 Einträge) im Testordner als Freigabe, im selben Prozess.</item>
    /// </list>
    /// Fehler (ungültige Angaben, Ordner nicht leer, Ausgabe nicht schreibbar …): Meldung auf stderr, Exit <see cref="ErrorExit"/>.
    /// </summary>
    public static partial class SelfTest
    {
        public const string Option = "--selftest";
        public const string Start = "start";
        public const string Perf = "perf";
        public const string Search = @"search";
        public const string Zip = @"zip";
        public const string Overview = @"overview";
        /// <summary>Exit-Code bei einem Fehler (größer als jede mögliche Zahl überschrittener Grenzen).</summary>
        public const int ErrorExit = 100;
        public const int DefaultCount = 100_000;
        const int DefaultLimitMs = 1000;
        /// <summary>Zahl der erzeugten Belege von <c>overview</c> (Standard).</summary>
        public const int DefaultOverviewDocs = 10_000;
        const int MaxCount = 1_000_000;

        /// <summary>
        /// Messungen des Leistungstests in der Reihenfolge der Ausgabe, mit fester Grenze in ms: erste Einträge &lt; 100 ms, Sortieren und
        /// Filtern &lt; 200 ms (Konzept 5.7); für das vollständige Lesen nennt das Konzept keine Zahl – 2 s als großzügige Obergrenze.
        /// </summary>
        static readonly (string Name, int LimitMs)[] PerfLimits =
        {
            ("first", 100), ("load", 2000),
            ("sortName", 200), ("sortExt", 200), ("sortDate", 200), ("sortSize", 200),
            ("filter", 200), ("filterClear", 200),
            (@"mcpList", 500),
        };

        // Namen der Testdateien: Wort, laufende Nummer (die natürliche Sortierung muss Zahlen vergleichen), Endung. Als @"…": Beispieldaten,
        // die tools\lang.ps1 nicht als zu übersetzenden Text sammeln soll.
        static readonly string[] Words = @"Angebot Bericht Foto Notiz Projekt Rechnung Scan Vertrag".Split(' ');
        static readonly string[] Exts = @".pdf .docx .xlsx .jpg .png .txt .csv .zip .mp4 .md".Split(' ');

        /// <summary>Filtertext der Messung (trifft etwa jeden dritten Namen).</summary>
        const string FilterText = "7";

        // ---- Angaben ----

        /// <summary>Liest die Angaben nach <see cref="Option"/>; false mit übersetzter Meldung bei unbekannter Art oder Angabe.</summary>
        public static bool TryParse(string[] args, out SelfTestRequest? request, out string? error)
        {
            request = null;
            error = null;
            string kind = args.Length > 1 ? args[1] : "";
            if (kind != Start && kind != Perf && kind != Search && kind != Zip && kind != Overview)
            {
                error = L.F("Unbekannter Selbsttest: {0}", kind);
                return false;
            }
            string? outFile = null, dir = null;
            int limit = DefaultLimitMs, count = kind == Overview ? DefaultOverviewDocs : DefaultCount;
            for (int i = 2; i < args.Length; i++)
            {
                string a = args[i];
                int eq = a.IndexOf('=');
                string key = eq > 0 ? a[..eq] : a, value = eq > 0 ? a[(eq + 1)..] : "";
                if (key == "out" && value.Length > 0) outFile = value;
                else if (kind == Start && key == "limit" && PositiveInt(value, int.MaxValue) is { } ms) limit = ms;
                else if (kind is Perf or Search or Zip && key == "dir" && value.Length > 0) dir = value;
                else if (kind != Start && key == "count" && PositiveInt(value, MaxCount) is { } n) count = n;
                else
                {
                    error = L.F("Unbekannte Angabe: {0}", a);
                    return false;
                }
            }
            if (kind is Perf or Search or Zip && dir == null)
            {
                error = kind == Search ? L.T("Für den Selbsttest search fehlt der Ordner: dir=<leerer Ordner>")
                    : kind == Zip ? L.T("Für den Selbsttest zip fehlt der Ordner: dir=<leerer Ordner>")
                    : L.T("Für den Selbsttest perf fehlt der Ordner: dir=<leerer Ordner>");
                return false;
            }
            request = kind == Start ? new SelfTestRequest(Start, outFile, limit) : new SelfTestRequest(kind, outFile, 0, dir, count);
            return true;
        }

        static int? PositiveInt(string s, int max)
            => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int v) && v > 0 && v <= max ? v : null;

        // ---- Ausgabe ----

        /// <summary>Eine Ergebniszeile: <c>name=123ms 1000ms ok</c> bzw. <c>… ZU LANGSAM</c>.</summary>
        public static string Line(string name, TimeSpan measured, int limitMs)
        {
            long ms = Ms(measured);
            return string.Format(CultureInfo.InvariantCulture, "{0}={1}ms {2}ms {3}", name, ms, limitMs, ms <= limitMs ? "ok" : "ZU LANGSAM");
        }

        static long Ms(TimeSpan t) => (long)Math.Ceiling(t.TotalMilliseconds);

        /// <summary>Schreibt die Zeilen in die Ausgabedatei (sonst auf stdout); false mit Meldung auf stderr, wenn das nicht geht.</summary>
        static bool Write(SelfTestRequest request, IEnumerable<string> lines)
        {
            try
            {
                if (request.OutFile != null) File.WriteAllLines(request.OutFile, lines);
                else foreach (string l in lines) Console.WriteLine(l);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine(ex.Message);
                return false;
            }
        }

        static int Fail(string message)
        {
            Console.Error.WriteLine(message);
            return ErrorExit;
        }

        // ---- start ----

        /// <summary>Schreibt das Ergebnis des Starttests; liefert den Exit-Code (0 ok, 1 zu langsam, <see cref="ErrorExit"/> Ausgabe nicht schreibbar).</summary>
        public static int ReportStart(SelfTestRequest request, TimeSpan startup)
        {
            if (!Write(request, [Line(Start, startup, request.LimitMs)])) return ErrorExit;
            return Ms(startup) <= request.LimitMs ? 0 : 1;
        }

        // ---- perf ----

        /// <summary>
        /// Leistungstest (siehe Klassenbeschreibung) über <paramref name="platform"/>. Der Ordner muss leer sein oder darf noch nicht
        /// existieren (dann wird er angelegt und am Ende wieder entfernt); gelöscht werden nur die selbst angelegten Dateien.
        /// </summary>
        public static int RunPerf(SelfTestRequest request, IPlatform platform)
        {
            IFileSystem fs = platform.Fs;
            string dir;
            try { dir = FsPath.Normalize(Path.GetFullPath(request.Dir ?? "")); }   // relativ: zum aktuellen Ordner
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return Fail(ex.Message); }
            string[] names = TestNames(request.Count);
            List<string> lines;
            int leftover;
            try
            {
                FileEntry? existing = fs.Stat(dir);
                bool created = existing == null;
                if (existing is { IsDir: false }) return Fail(L.F("Kein Ordner: {0}", dir));
                if (existing != null && fs.Enumerate(dir, CancellationToken.None).Any()) return Fail(L.F("Der Ordner ist nicht leer: {0}", dir));
                if (created) fs.CreateDirectory(dir);
                try
                {
                    CreateFiles(fs, dir, names);
                    lines = Measure(platform, dir, names.Length);
                }
                finally
                {
                    leftover = CleanUp(fs, dir, names, created);
                }
            }
            catch (FsException ex) { return Fail(ex.Message); }
            catch (InvalidOperationException ex) { return Fail(ex.Message); }

            if (!Write(request, lines)) return ErrorExit;
            if (leftover > 0) return Fail(L.F("{0} Testdateien ließen sich nicht löschen: {1}", leftover, dir));
            return lines.Count(l => !l.EndsWith(" ok", StringComparison.Ordinal));
        }

        static string[] TestNames(int count)
        {
            var names = new string[count];
            for (int i = 0; i < count; i++)
                names[i] = Words[i % Words.Length] + " " + (i + 1).ToString(CultureInfo.InvariantCulture) + Exts[i / Words.Length % Exts.Length];
            return names;
        }

        /// <summary>Legt die leeren Testdateien an (parallel); der erste Fehler wird als <see cref="FsException"/> weitergegeben.</summary>
        static void CreateFiles(IFileSystem fs, string dir, string[] names)
        {
            try { Parallel.For(0, names.Length, i => fs.CreateFile(FsPath.Combine(dir, names[i]))); }
            catch (AggregateException ex) when (ex.InnerExceptions.OfType<FsException>().FirstOrDefault() is { } first) { throw first; }
        }

        /// <summary>
        /// Liest den Ordner wie ein Panel (<see cref="PanelTab"/>, Laden in Blöcken) und misst danach Sortieren und Filtern auf der fertigen
        /// Ansicht. Das Panel wird vorher geschlossen (keine Ordnerüberwachung mehr), damit nichts dazwischen kommt.
        /// </summary>
        static List<string> Measure(IPlatform platform, string dir, int count)
        {
            var times = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
            bool hasParent = FsPath.Parent(dir) != null;
            int parentRows = hasParent ? 1 : 0;
            var sw = new Stopwatch();
            TimeSpan first = TimeSpan.Zero;
            DirectoryView view;
            using (var tab = new PanelTab(platform, dir))
            {
                // Changed kommt beim Laden aus dem Hintergrund (ohne Oberfläche unter der Sperre des Tabs)
                tab.Changed += () =>
                {
                    if (first == TimeSpan.Zero && tab.View.Visible.Count > parentRows) first = sw.Elapsed;
                };
                sw.Start();
                tab.NavigateAsync(dir).GetAwaiter().GetResult();
                times["load"] = sw.Elapsed;
                times["first"] = first;
                if (tab.State != LoadState.Idle)
                    throw new InvalidOperationException(tab.Error ?? L.F("Der Testordner wurde nicht gelesen: {0}", dir));
                view = tab.View;
            }
            int read = view.Visible.Count - parentRows;
            if (read != count)
                throw new InvalidOperationException(L.F("Der Testordner wurde nicht vollständig gelesen: {0} von {1} Einträgen", read, count));

            // jede Sortierung ausgehend von einer anderen Reihenfolge; nach Name zuletzt, ausgehend von der Zeit (die Dateien entstanden
            // parallel, ihre Zeiten stehen also nicht in Namensfolge – bei Größe stünden sie es: alle 0 Byte, Gleichstand nach Name)
            times["sortExt"] = Time(() => view.SetSort(SortKey.Ext));
            times["sortSize"] = Time(() => view.SetSort(SortKey.Size));
            times["sortDate"] = Time(() => view.SetSort(SortKey.Modified));
            times["sortName"] = Time(() => view.SetSort(SortKey.Name));
            times["filter"] = Time(() => view.SetFilter(FilterText));
            times["filterClear"] = Time(() => view.SetFilter(""));
            if (view.Visible.Count - parentRows != count)
                throw new InvalidOperationException(L.F("Der Testordner wurde nicht vollständig gelesen: {0} von {1} Einträgen", view.Visible.Count - parentRows, count));

            times[@"mcpList"] = MeasureMcpList(platform, dir, count);

            return PerfLimits.Select(p => Line(p.Name, times[p.Name], p.LimitMs)).ToList();
        }

        /// <summary>
        /// <c>list_folder</c> (Grenze 1.000 Einträge) des MCP-Servers im Testordner als Freigabe, im selben Prozess ohne Pipe und Infobereich
        /// (<see cref="FileTools"/> mit <see cref="ShareGuard"/>); gemessen wird der ganze Aufruf. Nichts wird geschrieben.
        /// </summary>
        static TimeSpan MeasureMcpList(IPlatform platform, string dir, int count)
        {
            const string ShareName = @"Test";
            // die Leseprozesse für Dokumenttext braucht list_folder nie: der Pool baut keinen
            var readers = new ReaderPool(_ => throw new InvalidOperationException());
            try
            {
                var files = new McpFiles(platform, () => null, readers, () => new SearchSettings(), null, SystemClock.Instance);
                IMcpTool tool = FileTools.Create(files).First(t => t.Name == FileTools.ListFolder);
                var settings = new McpSettings { Enabled = true };
                settings.Shares.Add(new McpShare { Path = dir, Name = ShareName, Access = McpAccess.Read });
                using JsonDocument args = JsonDocument.Parse(
                    new JsonObject { [@"path"] = ShareName, [@"limit"] = FileTools.DefaultLimit }.ToJsonString());

                var sw = Stopwatch.StartNew();
                ToolOutcome outcome = tool.CallAsync(args.RootElement, new McpCall(@"selftest", settings, CancellationToken.None)).GetAwaiter().GetResult();
                TimeSpan elapsed = sw.Elapsed;

                int listed = outcome.Result is JsonObject o && o[@"entries"] is JsonArray a ? a.Count : -1;
                if (outcome.IsError || listed != Math.Min(count, FileTools.DefaultLimit))
                    throw new InvalidOperationException(L.F("Der Testordner wurde nicht vollständig gelesen: {0} von {1} Einträgen", Math.Max(listed, 0), Math.Min(count, FileTools.DefaultLimit)));
                return elapsed;
            }
            finally { readers.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        }

        static TimeSpan Time(Action a)
        {
            var sw = Stopwatch.StartNew();
            a();
            return sw.Elapsed;
        }

        /// <summary>
        /// Löscht die Testdateien (nur diese Namen; was schon fehlt, zählt als erledigt) und einen selbst angelegten Ordner. Eine kurz
        /// gesperrte Datei (z. B. vom Virenscanner) wird noch zweimal versucht. Liefert die Zahl der Dateien, die liegen blieben.
        /// </summary>
        static int CleanUp(IFileSystem fs, string dir, string[] names, bool removeDir)
        {
            IEnumerable<string> pending = names;
            int left = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var failed = new System.Collections.Concurrent.ConcurrentBag<string>();
                Parallel.ForEach(pending, name =>
                {
                    try { fs.DeleteFile(FsPath.Combine(dir, name)); }
                    catch (FsException ex) when (ex.Error == FsError.NotFound) { }
                    catch (FsException) { failed.Add(name); }
                });
                left = failed.Count;
                if (left == 0) break;
                pending = failed.ToArray();
                Thread.Sleep(200);
            }
            if (removeDir && left == 0)
            {
                try { fs.DeleteEmptyDirectory(dir); }
                catch (FsException ex) { Console.Error.WriteLine(ex.Message); }
            }
            return left;
        }
    }
}
