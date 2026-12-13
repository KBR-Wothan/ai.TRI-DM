using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Protokoll eines Laufs (Konzept 5.1): &lt;Job-Ordner&gt;\Protokolle\JJJJMMTT-hhmmss.csv nach der Startzeit (gibt es die Datei schon,
    /// „…-2.csv“ usw. – nie überschrieben). CSV mit „;“, UTF-8 mit BOM, Zeilenende CRLF, Felder nach RFC 4180 maskiert; jede Zeile wird
    /// sofort geschrieben (bricht der Lauf ab, bleibt das Bisherige). Die Zeit je Zeile ist die Startzeit plus die seither vergangene Zeit.
    /// </summary>
    public sealed class RunLog : IDisposable
    {
        public const string FolderName = @"Protokolle";
        const string Header = @"Zeit;Datei;Schritt;Ergebnis;Grund;Alter Name;Neuer Name;Ziel";
        const int MaxSameSecond = 1000;

        readonly object _sync = new();
        readonly DateTime _start;
        readonly Stopwatch _elapsed = Stopwatch.StartNew();
        StreamWriter? _w;

        public string Path { get; }

        /// <param name="jobDir">Job-Ordner (Protokolle wird bei Bedarf angelegt).</param>
        /// <param name="startLocal">Beginn des Laufs, Ortszeit: bestimmt den Dateinamen.</param>
        public RunLog(string jobDir, DateTime startLocal)
        {
            _start = startLocal;
            string dir = System.IO.Path.Combine(jobDir, FolderName);
            Directory.CreateDirectory(dir);
            string stem = startLocal.ToString(@"yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            for (int n = 1; ; n++)
            {
                string p = System.IO.Path.Combine(dir, stem + (n == 1 ? "" : "-" + n.ToString(CultureInfo.InvariantCulture)) + @".csv");
                FileStream fs;
                try
                {
                    fs = new FileStream(p, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                }
                catch (IOException) when (n < MaxSameSecond && File.Exists(p))
                {
                    continue;   // ein anderer Lauf derselben Sekunde
                }
                Path = p;
                _w = new StreamWriter(fs, new UTF8Encoding(true)) { NewLine = "\r\n" };
                break;
            }
            _w.WriteLine(Header);
            _w.Flush();
        }

        /// <summary>Eine Zeile: Datei, Schritt, Ergebnis, Grund, alter/neuer Name, Ziel. Nach Dispose: ObjectDisposedException.</summary>
        public void Add(string file, string step, string result, string reason, string oldName = "", string newName = "", string target = "")
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_w == null, this);
                string time = (_start + _elapsed.Elapsed).ToString(@"yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                _w.WriteLine(string.Join(';', Escape(time), Escape(file), Escape(step), Escape(result), Escape(reason),
                    Escape(oldName), Escape(newName), Escape(target)));
                _w.Flush();
            }
        }

        /// <summary>
        /// Ein Feld beginnt mit „'“, wenn es sonst mit = + - @ (oder Tabulator, Wagenrücklauf) anfinge – ein Tabellenprogramm nähme es als Formel,
        /// und Namen und Gründe können von der KI oder aus dem Dokument kommen (Minor 14). Danach RFC 4180: ein Feld mit „;“, Anführungszeichen
        /// oder Zeilenumbruch steht in Anführungszeichen, innere werden verdoppelt.
        /// </summary>
        internal static string Escape(string? s)
        {
            s = Neutralize(s);
            return s.AsSpan().IndexOfAny(";\"\r\n") < 0 ? s : "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        /// <summary>Nur der erste Teil von <see cref="Escape"/>: „'“ vor einem Feld, das mit = + - @ (oder Tabulator, Wagenrücklauf) anfinge.</summary>
        internal static string Neutralize(string? s)
        {
            s ??= "";
            return s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + s : s;
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _w?.Dispose();
                _w = null;
            }
        }
    }
}
