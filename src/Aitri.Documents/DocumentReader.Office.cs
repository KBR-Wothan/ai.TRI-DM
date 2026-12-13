using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Aitri
{
    public sealed partial class DocumentReader
    {
        /// <summary>Größter XML-Teil in Zeichen (Zip-Bomben): mehr liest das Open XML SDK nicht.</summary>
        public const long MaxPartChars = 16_000_000;

        /// <summary>So viele XML-Knoten werden je Datei höchstens gelesen (Zeit; Text kommt viel früher).</summary>
        public const long MaxXmlSteps = 5_000_000;

        /// <summary>
        /// Alles wird gestreamt (<see cref="OpenXmlReader"/>), kein Teil als Ganzes geladen. Begrenzt sind der Text (<c>maxChars</c>, auch
        /// innerhalb eines Absatzes, einer Zeile oder Zelle), die gemeinsamen Zeichenfolgen, die Größe eines Teils und die Zahl der Knoten.
        /// </summary>
        sealed class XmlWork(int maxChars, CancellationToken ct)
        {
            long _steps;

            public int MaxChars { get; } = maxChars;

            public static OpenSettings Settings => new() { MaxCharactersInPart = MaxPartChars };

            /// <summary>Liest einen Teil; sein Wurzelelement muss <paramref name="root"/> sein (sonst ist es nicht das erwartete Format).</summary>
            public OpenXmlReader Open(OpenXmlPart part, Type root)
            {
                OpenXmlReader r = OpenXmlReader.Create(part);
                if (!Read(r) || r.ElementType != root) { r.Dispose(); throw new InvalidDataException(); }
                return r;
            }

            /// <summary>Weiterlesen? Prüft Abbruch und die Zahl der Knoten.</summary>
            public bool Read(OpenXmlReader r)
            {
                ct.ThrowIfCancellationRequested();
                if (++_steps > MaxXmlSteps) throw new DocumentLimitException();
                return r.Read();
            }
        }

        /// <summary>
        /// Kopfzeilen, Haupttext, Fußzeilen – je Absatz eine Zeile; nur sichtbarer Text (keine gelöschten Stellen, keine Feldbefehle, bei
        /// Alternativinhalt nur die bevorzugte Fassung, z. B. Textfelder nicht doppelt).
        /// </summary>
        static string WordText(byte[] data, int maxChars, CancellationToken ct)
        {
            using WordprocessingDocument doc = WordprocessingDocument.Open(new MemoryStream(data, false), false, XmlWork.Settings);
            MainDocumentPart main = doc.MainDocumentPart ?? throw new InvalidDataException();
            var work = new XmlWork(maxChars, ct);
            var sb = new StringBuilder();
            foreach (HeaderPart part in main.HeaderParts) WordPart(part, typeof(W.Header), sb, work);
            WordPart(main, typeof(W.Document), sb, work);
            foreach (FooterPart part in main.FooterParts) WordPart(part, typeof(W.Footer), sb, work);
            return sb.ToString();
        }

        static void WordPart(OpenXmlPart part, Type root, StringBuilder sb, XmlWork work)
        {
            if (sb.Length >= work.MaxChars) return;
            using OpenXmlReader r = work.Open(part, root);
            var line = new StringBuilder();
            var alternates = new Alternates();
            while (sb.Length + line.Length < work.MaxChars && work.Read(r))
            {
                if (alternates.Skip(r, sb.Length + line.Length)) continue;
                if (!r.IsStartElement)
                {
                    if (r.ElementType == typeof(W.Paragraph)) AppendLine(sb, line);
                }
                else if (r.ElementType == typeof(W.Text)) line.Append(r.GetText());
                else if (r.ElementType == typeof(W.TabChar)) line.Append('\t');
                else if (r.ElementType == typeof(W.Break) || r.ElementType == typeof(W.CarriageReturn)) line.Append('\n');
            }
            AppendLine(sb, line);   // nach dem Abbruch mitten im Absatz
        }

        /// <summary>
        /// Alternativinhalt (mc:AlternateContent): die Ersatzfassung (mc:Fallback) wiederholt meist die bevorzugte (mc:Choice), z. B. bei
        /// Textfeldern, und wird dann übersprungen – gelesen nur, wenn die bevorzugte keinen Text brachte (z. B. Emoji als Symbol, Word 2016+).
        /// </summary>
        sealed class Alternates
        {
            readonly Stack<int> _starts = new();
            readonly Stack<bool> _fallbacks = new();
            int _skip;

            /// <summary>True: Steuerknoten oder in einer übersprungenen Ersatzfassung – nicht auswerten.</summary>
            public bool Skip(OpenXmlReader r, int textLength)
            {
                Type t = r.ElementType;
                if (t == typeof(AlternateContent))
                {
                    if (r.IsStartElement) _starts.Push(textLength);
                    else if (_starts.Count > 0) _starts.Pop();
                    return true;
                }
                if (t == typeof(AlternateContentFallback))
                {
                    if (r.IsStartElement)
                    {
                        bool skip = _skip > 0 || (_starts.Count > 0 && textLength > _starts.Peek());
                        _fallbacks.Push(skip);
                        if (skip) _skip++;
                    }
                    else if (_fallbacks.Count > 0 && _fallbacks.Pop()) _skip--;
                    return true;
                }
                return _skip > 0;
            }
        }

        /// <summary>Die ersten <paramref name="maxPages"/> Tabellenblätter: Name, dann je Zeile die Zellen mit Tabulator getrennt.</summary>
        static string ExcelText(byte[] data, int maxPages, int maxChars, CancellationToken ct, out int sheets)
        {
            using SpreadsheetDocument doc = SpreadsheetDocument.Open(new MemoryStream(data, false), false, XmlWork.Settings);
            WorkbookPart wb = doc.WorkbookPart ?? throw new InvalidDataException();
            var work = new XmlWork(maxChars, ct);
            List<string> shared = SharedStrings(wb.SharedStringTablePart, work);
            // Blätter in Reihenfolge (gestreamt): alle zählen, die ersten maxPages merken
            var list = new List<(string Name, string Id)>();
            sheets = 0;
            using (OpenXmlReader r = work.Open(wb, typeof(S.Workbook)))
            {
                while (work.Read(r))
                {
                    if (r.ElementType != typeof(S.Sheet) || !r.IsStartElement) continue;
                    if (sheets++ >= maxPages) continue;
                    string name = "", id = "";
                    foreach (OpenXmlAttribute a in r.Attributes)
                    {
                        if (a.LocalName == @"name") name = a.Value ?? "";
                        else if (a.LocalName == @"id" && a.NamespaceUri.EndsWith(@"/relationships", StringComparison.Ordinal)) id = a.Value ?? "";
                    }
                    list.Add((name, id));
                }
            }
            var sb = new StringBuilder();
            foreach ((string name, string id) in list)
            {
                if (sb.Length >= maxChars) break;
                if (id.Length == 0 || !wb.TryGetPartById(id, out OpenXmlPart? p) || p is not WorksheetPart ws) continue;
                AppendLine(sb, new StringBuilder(name));
                SheetText(ws, shared, sb, work);
            }
            return sb.ToString();
        }

        static void SheetText(WorksheetPart ws, List<string> shared, StringBuilder sb, XmlWork work)
        {
            using OpenXmlReader r = work.Open(ws, typeof(S.Worksheet));
            var row = new StringBuilder();
            var inline = new StringBuilder();
            string? type = null, value = null;
            bool inCell = false;
            void EndCell()
            {
                string cell = type switch
                {
                    @"s" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n < shared.Count ? shared[n] : "",
                    @"inlineStr" => inline.ToString(),
                    _ => value ?? "",
                };
                inCell = false;
                if (cell.Length == 0) return;
                if (row.Length > 0) row.Append('\t');
                row.Append(cell);
            }
            while (sb.Length + row.Length + inline.Length < work.MaxChars && work.Read(r))
            {
                Type t = r.ElementType;
                if (r.IsStartElement)
                {
                    if (t == typeof(S.Cell))
                    {
                        type = null; value = null; inline.Clear(); inCell = true;
                        foreach (OpenXmlAttribute a in r.Attributes) if (a.LocalName == @"t") type = a.Value;
                    }
                    else if (t == typeof(S.CellValue)) value = r.GetText();
                    else if (t == typeof(S.Text)) inline.Append(r.GetText());
                }
                else if (t == typeof(S.Cell)) EndCell();
                else if (t == typeof(S.Row)) AppendLine(sb, row);
            }
            // nach dem Abbruch mitten in einer Zelle oder Zeile
            if (inCell) EndCell();
            AppendLine(sb, row);
        }

        /// <summary>
        /// Die gemeinsamen Zeichenfolgen der Reihe nach, bis zu einem Budget von 4 × maxChars + 10.000 (jede zählt mit ihrer Länge + 1, eine
        /// einzelne höchstens maxChars Zeichen). Zellen mit späteren Nummern bleiben leer.
        /// </summary>
        static List<string> SharedStrings(SharedStringTablePart? part, XmlWork work)
        {
            var list = new List<string>();
            if (part == null) return list;
            long budget = 4L * work.MaxChars + 10_000;
            using OpenXmlReader r = work.Open(part, typeof(S.SharedStringTable));
            var item = new StringBuilder();
            bool phonetic = false;
            while (budget > 0 && work.Read(r))
            {
                Type t = r.ElementType;
                if (t == typeof(S.PhoneticRun)) phonetic = r.IsStartElement;   // Lesehilfe (Furigana), kein Text der Zelle
                else if (t == typeof(S.Text) && r.IsStartElement && !phonetic && item.Length < work.MaxChars) item.Append(r.GetText());
                else if (t == typeof(S.SharedStringItem) && r.IsEndElement)
                {
                    string s = item.Length > work.MaxChars ? item.ToString(0, work.MaxChars) : item.ToString();
                    list.Add(s);
                    budget -= s.Length + 1;
                    item.Clear();
                }
            }
            return list;
        }

        /// <summary>Die ersten <paramref name="maxPages"/> Folien in ihrer Reihenfolge, je Absatz eine Zeile.</summary>
        static string PowerPointText(byte[] data, int maxPages, int maxChars, CancellationToken ct, out int slides)
        {
            using PresentationDocument doc = PresentationDocument.Open(new MemoryStream(data, false), false, XmlWork.Settings);
            PresentationPart pp = doc.PresentationPart ?? throw new InvalidDataException();
            var work = new XmlWork(maxChars, ct);
            // Folien in Reihenfolge (gestreamt): alle zählen, die ersten maxPages merken
            var ids = new List<string>();
            slides = 0;
            using (OpenXmlReader r = work.Open(pp, typeof(P.Presentation)))
            {
                while (work.Read(r))
                {
                    if (r.ElementType != typeof(P.SlideId) || !r.IsStartElement) continue;
                    if (slides++ >= maxPages) continue;
                    foreach (OpenXmlAttribute a in r.Attributes)
                        if (a.LocalName == @"id" && a.NamespaceUri.EndsWith(@"/relationships", StringComparison.Ordinal)) ids.Add(a.Value ?? "");
                }
            }
            var sb = new StringBuilder();
            foreach (string id in ids)
            {
                if (sb.Length >= maxChars) break;
                if (id.Length == 0 || !pp.TryGetPartById(id, out OpenXmlPart? p) || p is not SlidePart slide) continue;
                using OpenXmlReader r = work.Open(slide, typeof(P.Slide));
                var line = new StringBuilder();
                var alternates = new Alternates();
                while (sb.Length + line.Length < maxChars && work.Read(r))
                {
                    if (alternates.Skip(r, sb.Length + line.Length)) continue;
                    if (r.ElementType == typeof(A.Paragraph) && r.IsEndElement) AppendLine(sb, line);
                    else if (r.ElementType == typeof(A.Text) && r.IsStartElement) line.Append(r.GetText());
                }
                AppendLine(sb, line);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Ein kennwortgeschütztes Office-Dokument (docx u. a.) ist kein Zip, sondern ein OLE-Verbunddokument (Kennung D0 CF 11 E0 A1 B1 1A
        /// E1) mit dem verschlüsselten Paket im Datenstrom „EncryptedPackage“ (MS-OFFCRYPTO); der Name steht als UTF-16 im Verzeichnis.
        /// </summary>
        static bool IsEncryptedPackage(byte[] data)
            => data.AsSpan().StartsWith(OleSignature) && data.AsSpan().IndexOf(EncryptedPackageName) >= 0;

        static ReadOnlySpan<byte> OleSignature => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

        static readonly byte[] EncryptedPackageName = Encoding.Unicode.GetBytes(@"EncryptedPackage");

        /// <summary>Hängt die Zeile an (leere nicht) und leert sie.</summary>
        static void AppendLine(StringBuilder sb, StringBuilder line)
        {
            if (line.Length == 0) return;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
            line.Clear();
        }
    }
}
