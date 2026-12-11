using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Aitri
{
    /// <summary>Der Hilfsprozess konnte einen Befehl nicht ausführen; die Meldung ist technisch (Art des Fehlers, z. B. „InvalidDataException“).</summary>
    internal sealed class PdfToolFailedException(string code) : Exception(code);

    /// <summary>
    /// Auftrag und Antwort zwischen <see cref="IsolatedPdfTools"/> und dem Hilfsprozess (<see cref="PdfToolHost"/>), binär (Zeichenketten
    /// UTF-8 mit Längenangabe). Auftrag: Kennung, Version, Befehl, Daten des Befehls, Schlusskennung. Antwort: Kennung, Version, Befehl, Status,
    /// Daten, Schlusskennung – eine abgeschnittene Antwort (Absturz mitten im Schreiben) ist so erkennbar. Der Hilfsprozess öffnet keine Datei
    /// des Nutzers: Prüfung und Seitenbilder bekommen die Bytes der PDF im Auftrag, die Texterkennung arbeitet nur im Arbeitsordner, den ai.TRI
    /// angelegt und in den es die Quelle kopiert hat (feste Dateinamen, siehe <see cref="SourceName"/>).
    /// <list type="bullet">
    /// <item><see cref="Inspect"/>: maxPages (int), Länge (int), Bytes der PDF. Antwort: das Ergebnis (<see cref="PdfInspection"/>, ohne Texte).</item>
    /// <item><see cref="Prepare"/>: Arbeitsordner, dpi, welche Seiten als Bild (<see cref="PageImages"/>). Liest <see cref="SourceName"/>,
    /// schreibt <see cref="PageImageName"/> je gerenderter Seite. Antwort: je Seite <see cref="PreparedPage"/>.</item>
    /// <item><see cref="Render"/>: Arbeitsordner, Seiten mit Drehung und dpi (<see cref="PageTurn"/>). Schreibt deren Bilder gedreht neu.
    /// Antwort: je Seite <see cref="RenderedPage"/>.</item>
    /// <item><see cref="Graft"/>: Arbeitsordner, je Seite <see cref="GraftPage"/>. Liest <see cref="SourceName"/> und <see cref="OcrPdfName"/>,
    /// schreibt <see cref="TargetName"/>. Antwort: Seitenzahl der neu geöffneten <see cref="TargetName"/>.</item>
    /// <item><see cref="Images"/>: maxPages, dpi, längste Seite, Länge, Bytes der PDF. Antwort: die PNG-Bilder.</item>
    /// </list>
    /// Status <c>Unavailable</c>: was fehlt (technisch, z. B. „pdfium“); Status <c>Failed</c>: die Art des Fehlers (technisch).
    /// </summary>
    internal static class PdfToolProtocol
    {
        const int Magic = 0x54504941;   // "AIPT"
        const byte Version = 1;
        const byte Ok = 0, Unavailable = 1, Failed = 2;

        /// <summary>Befehl: Eingangsprüfung.</summary>
        public const byte Inspect = 1;

        /// <summary>Befehle der Texterkennung und der Seitenbilder.</summary>
        public const byte Prepare = 2, Render = 3, Graft = 4, Images = 5;

        /// <summary>So groß darf eine PDF im Auftrag höchstens sein (1 GB).</summary>
        public const long MaxPdfBytes = 1L << 30;

        /// <summary>Höchstens so lang ist eine gültige Antwort auf „prüfen“ (wenige Namen und Meldungen).</summary>
        public const int MaxAnswerBytes = 1 << 20;

        /// <summary>Höchstzahl der Einträge aktiver Inhalte einer Antwort (fünf Arten und die gezeigten Dateien).</summary>
        const int MaxActiveItems = 5 + PdfInspection.MaxShownFiles;

        /// <summary>Höchstlänge einer Zeichenkette (Name, Meldung) in einer Antwort; der Hilfsprozess kürzt längere.</summary>
        public const int MaxTextChars = 1000;

        /// <summary>So viele Seiten hat eine PDF für die Texterkennung höchstens.</summary>
        public const int MaxOcrPages = 10_000;

        /// <summary>So viele Seitenbilder liefert ein Auftrag <see cref="Images"/> höchstens.</summary>
        public const int MaxImagePages = 20;

        /// <summary>So viele Zeichen Text einer Seite bzw. aller Seiten kommen aus der vorhandenen Textebene höchstens.</summary>
        public const int MaxPageText = 100_000, MaxAllText = 1_000_000;

        /// <summary>Höchste Auflösung eines Seitenbilds (dpi).</summary>
        public const int MaxDpi = 1200;

        /// <summary>Längste Seite eines Bilds für die KI höchstens (Bildpunkte).</summary>
        public const int MaxImageSide = 20_000;

        // ---------- Dateien im Arbeitsordner ----------

        /// <summary>Die Quelle im Arbeitsordner (Kopie, die ai.TRI anlegt).</summary>
        public const string SourceName = @"source.pdf";

        /// <summary>Das Ergebnis im Arbeitsordner (ai.TRI kopiert es an sein Ziel).</summary>
        public const string TargetName = @"target.pdf";

        /// <summary>Grundname der Dateien einer Seite (ab 0): <c>p0001</c>; Tesseract hängt <c>.pdf</c>, <c>.txt</c>, <c>.osd</c> an.</summary>
        public static string PageBase(int index) => @"p" + (index + 1).ToString(@"D4", CultureInfo.InvariantCulture);

        /// <summary>Seitenbild (Graustufen-PNG) einer Seite.</summary>
        public static string PageImageName(int index) => PageBase(index) + @".png";

        /// <summary>Unsichtbare Textebene einer Seite (Tesseract, „textonly“).</summary>
        public static string OcrPdfName(int index) => PageBase(index) + @".pdf";

        // ---------- Daten ----------

        /// <summary>Welche Seiten <see cref="Prepare"/> als Bild in den Arbeitsordner schreibt.</summary>
        public enum PageImages : byte { None = 0, WithoutText = 1, All = 2 }

        /// <summary>
        /// Eine Seite nach <see cref="Prepare"/>: /Rotate (laut PdfPig, 0 wenn es die Seite nicht lesen kann), angezeigte Größe in Punkten
        /// (PDFium), hat sie Text (mindestens 20 Buchstaben oder Ziffern) und welchen, Auflösung ihres Bilds (0 = nicht gerendert), ist das
        /// Bild „hell“ (fast nur Weiß).
        /// </summary>
        public sealed record PreparedPage(int Rotate, float Width, float Height, bool HasText, string Text, int Dpi, bool Bright);

        /// <summary>Seite <paramref name="Page"/> (ab 0) um <paramref name="Rotation"/> Grad im Uhrzeigersinn gedreht mit <paramref name="Dpi"/> neu rendern.</summary>
        public sealed record PageTurn(int Page, int Rotation, int Dpi);

        /// <summary>Ein neu gerendertes Seitenbild: Auflösung, „hell“.</summary>
        public sealed record RenderedPage(int Dpi, bool Bright);

        /// <summary>Eine Seite beim Zusammensetzen: um <paramref name="Rotation"/> Grad mehr drehen, Textebene darüberlegen.</summary>
        public sealed record GraftPage(int Rotation, bool Overlay);

        /// <summary>Ein Auftrag, wie ihn der Hilfsprozess liest (je nach Befehl sind nur die passenden Werte gesetzt).</summary>
        public sealed record Request(byte Command, int MaxPages, byte[] Pdf)
        {
            public string WorkDir { get; init; } = "";
            public int Dpi { get; init; }
            public PageImages Images { get; init; }
            public int MaxSide { get; init; }
            public IReadOnlyList<PageTurn> Turns { get; init; } = [];
            public IReadOnlyList<GraftPage> Pages { get; init; } = [];
        }

        // ---------- Aufträge ----------

        /// <summary>
        /// Der Auftrag „prüfen“ als Folge von Teilen (Kopf, PDF, Schluss) – so wird die PDF ohne weitere Kopie in die Eingabe geschrieben.
        /// </summary>
        public static IReadOnlyList<ReadOnlyMemory<byte>> InspectRequest(ReadOnlyMemory<byte> pdf, int maxPages)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
            if (pdf.Length > MaxPdfBytes) throw new ArgumentOutOfRangeException(nameof(pdf));
            return WithPdf(Inspect, w => w.Write(maxPages), pdf);
        }

        /// <summary>Der Auftrag „Seitenbilder“ (Teile wie bei <see cref="InspectRequest"/>).</summary>
        public static IReadOnlyList<ReadOnlyMemory<byte>> ImagesRequest(ReadOnlyMemory<byte> pdf, int maxPages, int dpi, int maxSide)
        {
            if (pdf.Length > MaxPdfBytes) throw new ArgumentOutOfRangeException(nameof(pdf));
            return WithPdf(Images, w =>
            {
                w.Write(maxPages);
                w.Write(dpi);
                w.Write(maxSide);
            }, pdf);
        }

        static IReadOnlyList<ReadOnlyMemory<byte>> WithPdf(byte command, Action<BinaryWriter> head, ReadOnlyMemory<byte> pdf)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write(command);
                head(w);
                w.Write(pdf.Length);
            }
            var tail = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(tail, Magic);   // wie BinaryWriter
            return [ms.ToArray(), pdf, tail];
        }

        public static IReadOnlyList<ReadOnlyMemory<byte>> PrepareRequest(string workDir, int dpi, PageImages images)
            => Small(Prepare, w =>
            {
                w.Write(workDir);
                w.Write(dpi);
                w.Write((byte)images);
            });

        public static IReadOnlyList<ReadOnlyMemory<byte>> RenderRequest(string workDir, IReadOnlyList<PageTurn> turns)
            => Small(Render, w =>
            {
                w.Write(workDir);
                w.Write(turns.Count);
                foreach (PageTurn t in turns)
                {
                    w.Write(t.Page);
                    w.Write(t.Rotation);
                    w.Write(t.Dpi);
                }
            });

        public static IReadOnlyList<ReadOnlyMemory<byte>> GraftRequest(string workDir, IReadOnlyList<GraftPage> pages)
            => Small(Graft, w =>
            {
                w.Write(workDir);
                w.Write(pages.Count);
                foreach (GraftPage p in pages)
                {
                    w.Write(p.Rotation);
                    w.Write(p.Overlay);
                }
            });

        static IReadOnlyList<ReadOnlyMemory<byte>> Small(byte command, Action<BinaryWriter> body)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write(command);
                body(w);
                w.Write(Magic);
            }
            return [ms.ToArray()];
        }

        /// <summary>Liest einen Auftrag; kein gültiger → <see cref="InvalidDataException"/> bzw. <see cref="EndOfStreamException"/>.</summary>
        public static Request ReadRequest(Stream input)
        {
            using var r = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
            if (r.ReadInt32() != Magic || r.ReadByte() != Version) throw new InvalidDataException();
            byte command = r.ReadByte();
            switch (command)
            {
                case Inspect:
                {
                    int maxPages = r.ReadInt32();
                    if (maxPages < 1) throw new InvalidDataException();
                    return new Request(command, maxPages, Pdf(r));
                }
                case Images:
                {
                    int maxPages = r.ReadInt32(), dpi = r.ReadInt32(), maxSide = r.ReadInt32();
                    if (maxPages < 1 || maxPages > MaxImagePages || dpi < 1 || dpi > MaxDpi || maxSide < 1 || maxSide > MaxImageSide)
                        throw new InvalidDataException();
                    return new Request(command, maxPages, Pdf(r)) { Dpi = dpi, MaxSide = maxSide };
                }
                case Prepare:
                {
                    string work = WorkDir(r);
                    int dpi = r.ReadInt32();
                    var images = (PageImages)r.ReadByte();
                    if (dpi < OcrOptions.MinDpi || dpi > OcrOptions.MaxDpi || !Enum.IsDefined(images)) throw new InvalidDataException();
                    return Closed(r, new Request(command, 0, []) { WorkDir = work, Dpi = dpi, Images = images });
                }
                case Render:
                {
                    string work = WorkDir(r);
                    int count = Count(r);
                    var turns = new List<PageTurn>(count);
                    for (int k = 0; k < count; k++)
                    {
                        var t = new PageTurn(r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                        if (t.Page < 0 || t.Page >= MaxOcrPages || !IsQuarter(t.Rotation) || t.Dpi < 1 || t.Dpi > MaxDpi) throw new InvalidDataException();
                        turns.Add(t);
                    }
                    return Closed(r, new Request(command, 0, []) { WorkDir = work, Turns = turns });
                }
                case Graft:
                {
                    string work = WorkDir(r);
                    int count = Count(r);
                    var pages = new List<GraftPage>(count);
                    for (int k = 0; k < count; k++)
                    {
                        var p = new GraftPage(r.ReadInt32(), r.ReadBoolean());
                        if (!IsQuarter(p.Rotation)) throw new InvalidDataException();
                        pages.Add(p);
                    }
                    return Closed(r, new Request(command, 0, []) { WorkDir = work, Pages = pages });
                }
                default:
                    throw new InvalidDataException();
            }
        }

        static byte[] Pdf(BinaryReader r)
        {
            int length = r.ReadInt32();
            if (length < 0 || length > MaxPdfBytes) throw new InvalidDataException();
            byte[] pdf = r.ReadBytes(length);
            if (pdf.Length != length || r.ReadInt32() != Magic) throw new InvalidDataException();
            return pdf;
        }

        /// <summary>Der Arbeitsordner: ein vollständiger Pfad (nie leer).</summary>
        static string WorkDir(BinaryReader r)
        {
            string s = r.ReadString();
            if (s.Length == 0 || s.Length > short.MaxValue || !Path.IsPathFullyQualified(s)) throw new InvalidDataException();
            return s;
        }

        static int Count(BinaryReader r)
        {
            int count = r.ReadInt32();
            if (count < 1 || count > MaxOcrPages) throw new InvalidDataException();
            return count;
        }

        static Request Closed(BinaryReader r, Request request) => r.ReadInt32() == Magic ? request : throw new InvalidDataException();

        /// <summary>0, 90, 180 oder 270.</summary>
        public static bool IsQuarter(int degrees) => degrees is 0 or 90 or 180 or 270;

        // ---------- Antworten (Hilfsprozess) ----------

        /// <summary>Antwort auf „prüfen“ mit dem Ergebnis; Namen und Meldungen werden auf <see cref="MaxTextChars"/> gekürzt.</summary>
        public static byte[] InspectAnswer(PdfInspection i)
            => Answer(Inspect, Ok, w =>
            {
                w.Write((byte)i.Reason);
                w.Write(i.Pages);
                w.Write(i.RightsProtected);
                w.Write(i.Signed);
                w.Write(i.TextOnEveryPage);
                WriteOptional(w, i.EInvoiceXml);
                w.Write(i.Page);
                w.Write(Cut(i.Message));
                int count = Math.Min(i.Active.Count, MaxActiveItems);
                w.Write(count);
                for (int k = 0; k < count; k++)
                {
                    PdfActiveItem a = i.Active[k];
                    w.Write((byte)a.Kind);
                    WriteOptional(w, a.Name);
                    w.Write((byte)a.Rejection);
                }
                w.Write(i.EmbeddedFiles);
            });

        public static byte[] PrepareAnswer(IReadOnlyList<PreparedPage> pages)
            => Answer(Prepare, Ok, w =>
            {
                w.Write(pages.Count);
                foreach (PreparedPage p in pages)
                {
                    w.Write(p.Rotate);
                    w.Write(p.Width);
                    w.Write(p.Height);
                    w.Write(p.HasText);
                    w.Write(p.Text);
                    w.Write(p.Dpi);
                    w.Write(p.Bright);
                }
            });

        public static byte[] RenderAnswer(IReadOnlyList<RenderedPage> pages)
            => Answer(Render, Ok, w =>
            {
                w.Write(pages.Count);
                foreach (RenderedPage p in pages)
                {
                    w.Write(p.Dpi);
                    w.Write(p.Bright);
                }
            });

        public static byte[] GraftAnswer(int pages) => Answer(Graft, Ok, w => w.Write(pages));

        public static byte[] ImagesAnswer(IReadOnlyList<byte[]> images)
            => Answer(Images, Ok, w =>
            {
                w.Write(images.Count);
                foreach (byte[] png in images)
                {
                    w.Write(png.Length);
                    w.Write(png);
                }
            });

        /// <summary>Antwort „hier nicht möglich“ (<paramref name="what"/> fehlt, technisch).</summary>
        public static byte[] UnavailableAnswer(byte command, string what) => Answer(command, Unavailable, w => w.Write(Cut(what)));

        /// <summary>Antwort „gescheitert“ (<paramref name="code"/>: Art des Fehlers, technisch).</summary>
        public static byte[] FailedAnswer(byte command, string code) => Answer(command, Failed, w => w.Write(Cut(code)));

        static byte[] Answer(byte command, byte status, Action<BinaryWriter> body)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write(command);
                w.Write(status);
                body(w);
                w.Write(Magic);
            }
            return ms.ToArray();
        }

        static void WriteOptional(BinaryWriter w, string? s)
        {
            w.Write(s != null);
            if (s != null) w.Write(Cut(s));
        }

        static string Cut(string s) => s.Length <= MaxTextChars ? s : s[..MaxTextChars];

        // ---------- Antworten lesen (ai.TRI) ----------

        /// <summary>Höchstlänge einer gültigen Antwort auf „vorbereiten“ für <paramref name="pages"/> Seiten.</summary>
        public static int MaxPrepareAnswerBytes(int pages) => 1024 + pages * 64 + 4 * MaxAllText;

        /// <summary>Höchstlänge einer gültigen Antwort auf „neu rendern“ bzw. „zusammensetzen“.</summary>
        public static int MaxSmallAnswerBytes(int pages) => 1024 + pages * 16;

        /// <summary>Höchstlänge einer gültigen Antwort auf „Seitenbilder“.</summary>
        public static int MaxImagesAnswerBytes(int maxPages) => 1024 + maxPages * (8 + IDocumentReader.MaxImageBytes);

        /// <summary>
        /// Wertet die Antwort auf „prüfen“ aus. Status „nicht möglich“ → <see cref="PdfToolUnavailableException"/>. Unvollständig, zu lang
        /// oder unpassend (unbekannte Werte, Widersprüche, zu viele Einträge, zu lange Texte) → <see cref="InvalidDataException"/>.
        /// </summary>
        public static PdfInspection ReadInspectAnswer(byte[] data)
            => Read(data, MaxAnswerBytes, Inspect, r =>
            {
                var reason = (PdfReason)r.ReadByte();
                int pages = r.ReadInt32();
                bool rights = r.ReadBoolean();
                bool signed = r.ReadBoolean();
                bool text = r.ReadBoolean();
                string? invoice = Optional(r);
                int page = r.ReadInt32();
                string message = Text(r);
                int count = r.ReadInt32();
                if (!Enum.IsDefined(reason) || pages < 0 || page < 0 || count < 0 || count > MaxActiveItems) throw new InvalidDataException();
                var active = new List<PdfActiveItem>(count);
                for (int k = 0; k < count; k++)
                {
                    var kind = (PdfActiveKind)r.ReadByte();
                    string? name = Optional(r);
                    var rejection = (PdfInvoiceRejection)r.ReadByte();
                    if (!Enum.IsDefined(kind) || !Enum.IsDefined(rejection)) throw new InvalidDataException();
                    if (kind != PdfActiveKind.EmbeddedFile && rejection != PdfInvoiceRejection.None) throw new InvalidDataException();
                    // Namen nur bei Dateien (dort auch ohne), Multimedia und nicht prüfbaren Inhalten (dort immer)
                    if (kind is PdfActiveKind.JavaScript or PdfActiveKind.Launch or PdfActiveKind.AutoAction ? name != null
                        : kind != PdfActiveKind.EmbeddedFile && string.IsNullOrEmpty(name)) throw new InvalidDataException();
                    active.Add(new PdfActiveItem(kind, name, rejection));
                }
                int files = r.ReadInt32();
                var result = new PdfInspection(reason, pages, rights, signed, text, invoice, page, message, active, files);
                if (!Consistent(result)) throw new InvalidDataException();
                return result;
            }, failedAllowed: false);

        /// <summary>
        /// Wertet die Antwort auf „vorbereiten“ aus: genau <paramref name="pages"/> Seiten, gültige Werte (Drehung in 90°-Schritten, Größe,
        /// Text nur mit Textebene und in den Grenzen, „hell“ nur bei gerenderter Seite). Sonst wie <see cref="ReadInspectAnswer"/>; Status
        /// „gescheitert“ → <see cref="PdfToolFailedException"/>.
        /// </summary>
        public static IReadOnlyList<PreparedPage> ReadPrepareAnswer(byte[] data, int pages)
            => Read(data, MaxPrepareAnswerBytes(pages), Prepare, r =>
            {
                if (r.ReadInt32() != pages) throw new InvalidDataException();
                var list = new List<PreparedPage>(pages);
                long total = 0;
                for (int k = 0; k < pages; k++)
                {
                    var p = new PreparedPage(r.ReadInt32(), r.ReadSingle(), r.ReadSingle(), r.ReadBoolean(), r.ReadString(), r.ReadInt32(), r.ReadBoolean());
                    total += p.Text.Length;
                    if (!IsQuarter(p.Rotate) || !Size(p.Width) || !Size(p.Height) || p.Text.Length > MaxPageText || total > MaxAllText
                        || (!p.HasText && p.Text.Length > 0) || p.Dpi < 0 || p.Dpi > MaxDpi || (p.Bright && p.Dpi == 0)) throw new InvalidDataException();
                    list.Add(p);
                }
                return (IReadOnlyList<PreparedPage>)list;
            });

        static bool Size(float points) => float.IsFinite(points) && points > 0;

        /// <summary>Wertet die Antwort auf „neu rendern“ aus: genau <paramref name="count"/> Bilder mit gültiger Auflösung.</summary>
        public static IReadOnlyList<RenderedPage> ReadRenderAnswer(byte[] data, int count)
            => Read(data, MaxSmallAnswerBytes(count), Render, r =>
            {
                if (r.ReadInt32() != count) throw new InvalidDataException();
                var list = new List<RenderedPage>(count);
                for (int k = 0; k < count; k++)
                {
                    var p = new RenderedPage(r.ReadInt32(), r.ReadBoolean());
                    if (p.Dpi < 1 || p.Dpi > MaxDpi) throw new InvalidDataException();
                    list.Add(p);
                }
                return (IReadOnlyList<RenderedPage>)list;
            });

        /// <summary>Wertet die Antwort auf „zusammensetzen“ aus: die Seitenzahl der neu geöffneten Ziel-PDF.</summary>
        public static int ReadGraftAnswer(byte[] data)
            => Read(data, MaxSmallAnswerBytes(0), Graft, r =>
            {
                int pages = r.ReadInt32();
                return pages >= 1 && pages <= MaxOcrPages ? pages : throw new InvalidDataException();
            });

        /// <summary>Wertet die Antwort auf „Seitenbilder“ aus: höchstens <paramref name="maxPages"/> Bilder, jedes höchstens <see cref="IDocumentReader.MaxImageBytes"/>.</summary>
        public static IReadOnlyList<byte[]> ReadImagesAnswer(byte[] data, int maxPages)
            => Read(data, MaxImagesAnswerBytes(maxPages), Images, r =>
            {
                int count = r.ReadInt32();
                if (count < 0 || count > maxPages) throw new InvalidDataException();
                var list = new List<byte[]>(count);
                for (int k = 0; k < count; k++)
                {
                    int length = r.ReadInt32();
                    if (length < 1 || length > IDocumentReader.MaxImageBytes) throw new InvalidDataException();
                    byte[] png = r.ReadBytes(length);
                    if (png.Length != length) throw new InvalidDataException();
                    list.Add(png);
                }
                return (IReadOnlyList<byte[]>)list;
            });

        /// <summary>
        /// Kopf, Status und Schluss einer Antwort auf <paramref name="command"/>; die Daten liest <paramref name="body"/>. Abgeschnitten, zu
        /// lang oder unpassend → <see cref="InvalidDataException"/>.
        /// </summary>
        static T Read<T>(byte[] data, int max, byte command, Func<BinaryReader, T> body, bool failedAllowed = true)
        {
            if (data.Length > max) throw new InvalidDataException();
            using var r = new BinaryReader(new MemoryStream(data, false), Encoding.UTF8);
            try
            {
                if (r.ReadInt32() != Magic || r.ReadByte() != Version || r.ReadByte() != command) throw new InvalidDataException();
                byte status = r.ReadByte();
                if (status == Unavailable)
                {
                    string what = Text(r);
                    End(r);
                    throw new PdfToolUnavailableException(what);
                }
                if (status == Failed && failedAllowed)
                {
                    string code = Text(r);
                    End(r);
                    throw new PdfToolFailedException(code);
                }
                if (status != Ok) throw new InvalidDataException();
                T result = body(r);
                End(r);
                return result;
            }
            catch (Exception e) when (e is FormatException or DecoderFallbackException or IOException)
            {
                throw new InvalidDataException();   // abgeschnitten oder ungültige Längenangabe
            }
        }

        /// <summary>Passt das Ergebnis zu seinem Grund (Seite nur bei „nicht darstellbar“, aktive Inhalte nur bei „aktive Inhalte“ usw.)?</summary>
        static bool Consistent(PdfInspection i)
        {
            int shownFiles = 0;
            foreach (PdfActiveItem a in i.Active) if (a.Kind == PdfActiveKind.EmbeddedFile) shownFiles++;
            if (i.EmbeddedFiles < shownFiles) return false;
            if ((i.Reason == PdfReason.PageNotRenderable) != (i.Page >= 1) || i.Page > i.Pages) return false;
            if ((i.Reason == PdfReason.ActiveContent) != (i.Active.Count > 0)) return false;
            if (i.EInvoiceXml != null && (i.Reason != PdfReason.None || i.EInvoiceXml.Length == 0)) return false;
            if (i.TextOnEveryPage && i.Reason != PdfReason.None) return false;
            if (i.Reason is PdfReason.NoSignature or PdfReason.PasswordRequired or PdfReason.OpenFailed or PdfReason.CheckFailed)
                return i.Pages == 0 && !i.RightsProtected && !i.Signed;
            if (i.Reason == PdfReason.NoPages) return i.Pages == 0;
            return i.Pages >= 1;
        }

        static string Text(BinaryReader r)
        {
            string s = r.ReadString();
            if (s.Length > MaxTextChars) throw new InvalidDataException();
            return s;
        }

        static string? Optional(BinaryReader r) => r.ReadBoolean() ? Text(r) : null;

        static void End(BinaryReader r)
        {
            if (r.ReadInt32() != Magic || r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException();
        }
    }
}
