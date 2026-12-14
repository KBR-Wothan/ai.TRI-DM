using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Darstellungsart im Betrachter. <see cref="Document"/>: der gelesene Text einer PDF bzw. .docx (aus dem Index oder dem Leseprozess), Seiten
    /// getrennt durch eine Zeile „— Seite {0} —“ – nur, wenn der Betrachter aus einem Suchergebnis geöffnet wurde (<see cref="ViewerOptions"/>).
    /// </summary>
    public enum ViewerKind { Text, Image, Hex, Document }

    /// <summary>
    /// Wie der Betrachter aus einem Suchergebnis öffnet (F3 auf einem Treffer, Konzept 5.3): <paramref name="FindText"/> steht in der Suchzeile,
    /// das erste Vorkommen ist markiert; <paramref name="DocumentPages"/> liefert für PDF/.docx den Text je Seite (aus dem Index, sonst über den
    /// Leseprozess; null = kein Text – dann wie sonst). Wird nie auf dem UI-Thread ausgewertet. Aus einem zip (F3, Konzept 5.1): die Datei ist
    /// eine entpackte Kopie im Temp-Ordner – <see cref="Shown"/> ist ihr Pfad im Archiv, <see cref="Closed"/> gibt die Kopie frei.
    /// </summary>
    public sealed record ViewerOptions(string? FindText, Func<string, CancellationToken, Task<IReadOnlyList<string>?>>? DocumentPages)
    {
        /// <summary>Statt des Dateipfads gezeigt (Pfad im zip); null = der Pfad der Datei.</summary>
        public string? Shown { get; init; }

        /// <summary>Das Betrachterfenster ist geschlossen (UI-Thread; darf nichts aufs Dateisystem tun, nur anstoßen).</summary>
        public Action? Closed { get; init; }

        /// <summary>Endungen, die der Betrachter mit <see cref="DocumentPages"/> als Dokumenttext zeigt.</summary>
        public static bool IsDocument(string name) => ContentTypes.Extension(name) is @".pdf" or @".docx";
    }

    public static class ViewerKinds
    {
        const int HeadLength = 8192;
        static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico" };

        /// <summary>Bildendung → Bild; sonst Text, wenn die ersten 8 KB als Text gelten (keine Nullbytes außer in UTF-16, kaum Steuerzeichen), sonst Hex.</summary>
        public static ViewerKind Guess(string name, ReadOnlySpan<byte> head)
        {
            var ext = Path.GetExtension(name ?? "");
            foreach (var e in ImageExtensions)
                if (string.Equals(ext, e, StringComparison.OrdinalIgnoreCase)) return ViewerKind.Image;
            return LooksLikeText(head.Length > HeadLength ? head[..HeadLength] : head) ? ViewerKind.Text : ViewerKind.Hex;
        }

        static bool LooksLikeText(ReadOnlySpan<byte> head)
        {
            if (head.Length == 0) return true;
            if (EncodingDetector.IsUtf16(head)) return true;
            var control = 0;
            foreach (var b in head)
            {
                if (b == 0) return false;
                if (b < 0x20 && b != 0x09 && b != 0x0A && b != 0x0D && b != 0x0C && b != 0x1B) control++;
            }
            return control * 100 < head.Length;   // unter 1 % Steuerzeichen
        }
    }
}
