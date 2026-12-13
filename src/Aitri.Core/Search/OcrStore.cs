using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Aitri
{
    /// <summary>
    /// Erkannte Texte (Texterkennung, Konzept 5.3) im Ordner <c>Index/Ocr</c> – die eine Stelle für diese Dateien (F13): je Prüfsumme eine Datei
    /// <c>&lt;sha256, 64 Hex-Zeichen klein&gt;.txt</c>, UTF-8, Seiten durch einen Seitenvorschub (\f) getrennt, atomar geschrieben (erst
    /// <c>.tmp</c>, dann umbenannt). Den Text übernimmt nur der Index-Schreiber in den Index. Der Ordner liegt lokal beim Index (nie beim Nutzer):
    /// gelesen und geschrieben wird direkt, nicht über <see cref="IFileSystem"/>; nicht auf dem UI-Thread.
    /// </summary>
    public sealed class OcrStore
    {
        static readonly Regex ShaPattern = new(@"^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
        const string Ext = @".txt", BlankExt = @".none";
        const char PageBreak = '\f';
        static readonly UTF8Encoding Utf8 = new(false);

        public OcrStore(string ocrDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(ocrDir);
            Dir = ocrDir;
        }

        /// <summary>Der Ordner der erkannten Texte.</summary>
        public string Dir { get; }

        /// <summary>Ist <paramref name="s"/> eine Prüfsumme in der Form der Dateinamen (64 Hex-Zeichen, klein)?</summary>
        public static bool IsSha(string? s) => s != null && ShaPattern.IsMatch(s);

        /// <summary>Die Prüfsumme zum Dateinamen <c>&lt;sha&gt;.txt</c> (ohne Ordner); null für jeden anderen Namen (auch <c>.tmp</c>).</summary>
        public static string? ShaOf(string fileName)
        {
            string n = FsPath.Name(fileName);
            if (!n.EndsWith(Ext, StringComparison.Ordinal)) return null;
            string sha = n[..^Ext.Length];
            return IsSha(sha) ? sha : null;
        }

        /// <summary>Die Datei des Textes zu <paramref name="sha"/> (geprüft: sonst <see cref="ArgumentException"/>).</summary>
        public string FileOf(string sha) => FsPath.Combine(Dir, Check(sha) + Ext);

        /// <summary>
        /// Der erkannte Text je Seite (bereinigt wie jeder Text im Index: <see cref="IndexText.Clean"/>); null, wenn es keinen gibt oder die
        /// Datei sich gerade nicht lesen lässt.
        /// </summary>
        public IReadOnlyList<string>? TryRead(string sha)
        {
            string file = FileOf(sha);
            try
            {
                if (!File.Exists(file)) return null;
                string text = File.ReadAllText(file, Utf8);
                string[] pages = text.Split(PageBreak);
                for (int i = 0; i < pages.Length; i++) pages[i] = IndexText.Clean(pages[i]);
                return pages;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Schreibt den Text je Seite (ein Seitenvorschub in einer Seite wird zum Leerzeichen); ersetzt einen vorhandenen.</summary>
        public void Write(string sha, IReadOnlyList<string> pages)
        {
            ArgumentNullException.ThrowIfNull(pages);
            string file = FileOf(sha), tmp = file + @".tmp";
            Directory.CreateDirectory(Dir);
            var sb = new StringBuilder();
            for (int i = 0; i < pages.Count; i++)
            {
                if (i > 0) sb.Append(PageBreak);
                sb.Append(IndexText.Clean(pages[i] ?? "").Replace(PageBreak, ' '));
            }
            File.WriteAllText(tmp, sb.ToString(), Utf8);
            File.Move(tmp, file, overwrite: true);
            try { File.Delete(BlankFileOf(sha)); }   // ein Text ersetzt den Vermerk „kein Text erkannt“
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        /// <summary>Die Prüfsummen aller erkannten Texte (andere Dateien im Ordner zählen nicht).</summary>
        public IReadOnlyList<string> AllShas()
        {
            var list = new List<string>();
            try
            {
                if (!Directory.Exists(Dir)) return list;
                foreach (string f in Directory.EnumerateFiles(Dir, @"*" + Ext))
                    if (ShaOf(f) is { } sha) list.Add(sha);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return list;
        }

        /// <summary>Gibt es einen erkannten Text zu <paramref name="sha"/>? (Nur die Datei prüfen, nicht lesen.)</summary>
        public bool Has(string sha) => File.Exists(FileOf(sha));

        /// <summary>
        /// Wurde zu <paramref name="sha"/> erkannt, aber kein Text gefunden (leere Seiten)? Der Vermerk <c>&lt;sha&gt;.none</c> ist <b>kein</b>
        /// Text: <see cref="AllShas"/> und <see cref="ShaOf"/> kennen ihn nicht, der Index übernimmt nichts – die Datei bleibt ein Scan ohne
        /// Textebene, nur die Erkennung wird nicht jedes Mal wiederholt.
        /// </summary>
        public bool IsBlank(string sha) => File.Exists(BlankFileOf(sha));

        /// <summary>Vermerkt „erkannt, kein Text“ (atomar); <paramref name="note"/> (z. B. die Sprachen) steht in der Datei, für einen späteren Neuversuch.</summary>
        public void WriteBlank(string sha, string note)
        {
            string file = BlankFileOf(sha), tmp = file + @".tmp";
            Directory.CreateDirectory(Dir);
            File.WriteAllText(tmp, note ?? "", Utf8);
            File.Move(tmp, file, overwrite: true);
        }

        /// <summary>Die Prüfsummen aller Vermerke „kein Text erkannt“.</summary>
        public IReadOnlyList<string> AllBlankShas()
        {
            var list = new List<string>();
            try
            {
                if (!Directory.Exists(Dir)) return list;
                foreach (string f in Directory.EnumerateFiles(Dir, @"*" + BlankExt))
                {
                    string n = FsPath.Name(f);
                    string sha = n[..^BlankExt.Length];
                    if (n.EndsWith(BlankExt, StringComparison.Ordinal) && IsSha(sha)) list.Add(sha);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return list;
        }

        /// <summary>Löscht den Text und den Vermerk zu <paramref name="sha"/>; lässt sich etwas nicht löschen, bleibt es liegen (verwaist, aber nichts geht verloren).</summary>
        public void Delete(string sha)
        {
            try { File.Delete(FileOf(sha)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            try { File.Delete(BlankFileOf(sha)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        string BlankFileOf(string sha) => FsPath.Combine(Dir, Check(sha) + BlankExt);

        static string Check(string sha)
        {
            ArgumentNullException.ThrowIfNull(sha);
            if (!IsSha(sha)) throw new ArgumentException(@"Not a SHA-256 checksum (64 lowercase hex characters): " + sha, nameof(sha));
            return sha;
        }
    }
}
