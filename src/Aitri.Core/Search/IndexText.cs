using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Zustand des Textes einer Datei im Index: <see cref="None"/> = kein Dokument (kein Text zu erwarten), <see cref="Pending"/> = noch nicht
    /// gelesen, <see cref="Indexed"/> = Text gelesen; die übrigen nennen den Grund, warum es keinen Text gibt (<see cref="NoTextLayer"/>: eine
    /// PDF ohne Textebene, z. B. ein Scan).
    /// </summary>
    public enum TextState { None, Pending, Indexed, NoTextLayer, Protected, TooLarge, Unreadable, Unsupported }

    /// <summary>
    /// Text einer Datei für den Index, je Seite ein Eintrag: <paramref name="Paged"/> = true bei PDF (Seite n steht in Pages[n − 1]), false
    /// bei docx und Textdateien (eine „Seite“ ohne Nummer). Höchstens <see cref="IndexLimits.MaxPages"/> Seiten und zusammen
    /// <see cref="IndexLimits.MaxChars"/> Zeichen, mehr wird abgeschnitten (<paramref name="Truncated"/>). Der Text ist in Unicode-Normalform C
    /// und ohne weiche Trennstriche (U+00AD), damit die Suche mit und ohne Index denselben Text sieht. <paramref name="Reason"/>: übersetzter
    /// Grund, wenn es keinen Text gibt (sonst null).
    /// </summary>
    public sealed record IndexText(IReadOnlyList<string> Pages, bool Paged, bool Truncated, TextState State, string? Reason)
    {
        /// <summary>Weicher Trennstrich (U+00AD), als Zeichen geschrieben (ein Text-Literal hielte das Sprachwerkzeug für übersetzbar).</summary>
        static readonly string SoftHyphen = new('\u00AD', 1);

        /// <summary>
        /// Text für den Index (F4): Unicode-Normalform C (ein zerlegter Umlaut wird zusammengesetzt) und ohne weiche Trennstriche (U+00AD) –
        /// Index und Suche ohne Index vergleichen ordinal ohne Groß/Klein und sehen so denselben Text. Einzelne Ersatzzeichen (ungültiges
        /// Unicode, lässt sich nicht normalisieren) werden zu U+FFFD. Gilt für gelesenen und für erkannten Text (<see cref="OcrStore"/>).
        /// </summary>
        public static string Clean(string text)
        {
            if (text.Contains(SoftHyphen[0])) text = text.Replace(SoftHyphen, "", System.StringComparison.Ordinal);
            try
            {
                return text.Normalize(System.Text.NormalizationForm.FormC);
            }
            catch (System.ArgumentException)
            {
                var sb = new System.Text.StringBuilder(text.Length);
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) sb.Append(c).Append(text[++i]);
                    else sb.Append(char.IsSurrogate(c) ? '\uFFFD' : c);
                }
                try { return sb.ToString().Normalize(System.Text.NormalizationForm.FormC); }
                catch (System.ArgumentException) { return sb.ToString(); }
            }
        }
    }

    /// <summary>Grenzen des Index je Datei und des Leseprozesses (Konzept 5.2).</summary>
    public static class IndexLimits
    {
        /// <summary>So viele Seiten einer Datei kommen höchstens in den Index.</summary>
        public const int MaxPages = 2000;

        /// <summary>So viele Zeichen einer Datei (über alle Seiten) kommen höchstens in den Index.</summary>
        public const int MaxChars = 5_000_000;

        /// <summary>Nach so vielen Dateien wird der Leseprozess neu gestartet.</summary>
        public const int FilesPerProcess = 200;
    }

    /// <summary>Welche Dateien Text für den Index haben – nach der Endung, Groß-/Kleinschreibung egal.</summary>
    public static class ContentTypes
    {
        /// <summary>PDF, docx und Textdateien (txt, md, csv): ihr Text kommt in den Index.</summary>
        public static bool IsIndexed(string name) => Extension(name) is @".pdf" or @".docx" or @".txt" or @".md" or @".csv";

        /// <summary>Dokumente, deren Text der Index (noch) nicht liest – eine Inhaltssuche meldet sie als Lücke.</summary>
        public static bool IsUnsupportedDocument(string name) => Extension(name) is @".doc" or @".docm" or @".dot" or @".odt" or @".rtf"
            or @".xls" or @".xlsx" or @".ppt" or @".pptx" or @".eml" or @".msg";

        /// <summary>
        /// Die Endung des Namens am Ende von <paramref name="path"/>, klein geschrieben, mit Punkt (z. B. „.pdf“); "" ohne Endung (auch bei
        /// „.profile“). Die eine Stelle, an der der Dateityp aus dem Namen gelesen wird – auch der Leser (<c>DocumentReader</c>) nutzt sie.
        /// </summary>
        public static string Extension(string path)
        {
            string n = FsPath.Name(path);
            int dot = n.LastIndexOf('.');
            return dot > 0 ? n[dot..].ToLowerInvariant() : "";
        }
    }

    /// <summary>
    /// Liest den Text einer Datei für den Index. Dateifehler (fehlt, gesperrt, beschädigt, zu groß, kennwortgeschützt …) kommen nie als
    /// Ausnahme, sondern als <see cref="IndexText.State"/> mit Grund. Ausnahmen gibt es nur zwei: ein Abbruch über ct
    /// (<see cref="System.OperationCanceledException"/>), und lässt sich der Leser selbst nicht starten (kein Dateifehler, z. B. fehlt das
    /// Leseprogramm): <see cref="FsException"/> – der Aufrufer behandelt das für alle Dateien, nicht als Zustand einer Datei.
    /// </summary>
    public interface IIndexTextReader
    {
        Task<IndexText> ReadAsync(string path, CancellationToken ct);
    }
}
