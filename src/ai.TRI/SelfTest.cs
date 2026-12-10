using System;
using System.Globalization;
using System.IO;

namespace Aitri
{
    /// <summary>Ein Selbsttest aus der Kommandozeile: Art, Ausgabedatei (null = stdout), Grenze in Millisekunden.</summary>
    public sealed record SelfTestRequest(string Kind, string? OutFile, int LimitMs);

    /// <summary>
    /// Selbsttest über die Kommandozeile. <c>--selftest start [out=&lt;datei&gt;] [limit=&lt;ms&gt;]</c> startet normal, schreibt nach dem
    /// ersten gezeichneten Bild die Zeit seit dem Prozessstart als Zeile <c>start=&lt;ms&gt;ms &lt;grenze&gt;ms ok|ZU LANGSAM</c> und
    /// beendet sich; Exit 1, wenn die Grenze (Standard 1000 ms) überschritten ist.
    /// </summary>
    public static class SelfTest
    {
        public const string Option = "--selftest";
        public const string Start = "start";
        const int DefaultLimitMs = 1000;

        /// <summary>Liest die Angaben nach <see cref="Option"/>; false mit übersetzter Meldung bei unbekannter Art oder Angabe.</summary>
        public static bool TryParse(string[] args, out SelfTestRequest? request, out string? error)
        {
            request = null;
            error = null;
            if (args.Length < 2 || args[1] != Start)
            {
                error = L.F("Unbekannter Selbsttest: {0}", args.Length > 1 ? args[1] : "");
                return false;
            }
            string? outFile = null;
            int limit = DefaultLimitMs;
            for (int i = 2; i < args.Length; i++)
            {
                string a = args[i];
                int eq = a.IndexOf('=');
                string key = eq > 0 ? a[..eq] : a, value = eq > 0 ? a[(eq + 1)..] : "";
                if (key == "out" && value.Length > 0) outFile = value;
                else if (key == "limit" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int ms) && ms > 0) limit = ms;
                else
                {
                    error = L.F("Unbekannte Angabe: {0}", a);
                    return false;
                }
            }
            request = new SelfTestRequest(Start, outFile, limit);
            return true;
        }

        /// <summary>Eine Ergebniszeile: <c>name=123ms 1000ms ok</c> bzw. <c>… ZU LANGSAM</c>.</summary>
        public static string Line(string name, TimeSpan measured, int limitMs)
        {
            long ms = (long)Math.Ceiling(measured.TotalMilliseconds);
            return string.Format(CultureInfo.InvariantCulture, "{0}={1}ms {2}ms {3}", name, ms, limitMs, ms <= limitMs ? "ok" : "ZU LANGSAM");
        }

        /// <summary>Schreibt das Ergebnis des Starttests; liefert den Exit-Code (0 ok, 1 zu langsam, 2 Ausgabe nicht schreibbar).</summary>
        public static int ReportStart(SelfTestRequest request, TimeSpan startup)
        {
            string line = Line(Start, startup, request.LimitMs);
            try
            {
                if (request.OutFile != null) File.WriteAllText(request.OutFile, line + Environment.NewLine);
                else Console.WriteLine(line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(ex.Message);
                return 2;
            }
            return Math.Ceiling(startup.TotalMilliseconds) <= request.LimitMs ? 0 : 1;
        }
    }
}
