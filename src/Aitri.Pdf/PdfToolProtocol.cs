using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Auftrag und Antwort zwischen <see cref="IsolatedPdfTools"/> und dem Hilfsprozess (<see cref="PdfToolHost"/>), binär (Zeichenketten
    /// UTF-8 mit Längenangabe). Auftrag: Kennung, Version, Befehl, Daten des Befehls, Schlusskennung. Antwort: Kennung, Version, Befehl, Status,
    /// Daten, Schlusskennung – eine abgeschnittene Antwort (Absturz mitten im Schreiben) ist so erkennbar. Der Auftrag enthält die Bytes der
    /// PDF, nie ihren Pfad: der Hilfsprozess öffnet keine Datei.
    /// <list type="bullet">
    /// <item><see cref="Inspect"/>: Daten maxPages (int), Länge (int), Bytes der PDF. Antwort bei Status <c>Ok</c> das Ergebnis
    /// (<see cref="PdfInspection"/>, ohne Texte); bei Status <c>Unavailable</c> was fehlt (technisch, z. B. „pdfium“).</item>
    /// </list>
    /// </summary>
    internal static class PdfToolProtocol
    {
        const int Magic = 0x54504941;   // "AIPT"
        const byte Version = 1;
        const byte Ok = 0, Unavailable = 1;

        /// <summary>Befehl: Eingangsprüfung.</summary>
        public const byte Inspect = 1;

        /// <summary>So groß darf eine PDF im Auftrag höchstens sein (1 GB).</summary>
        public const long MaxPdfBytes = 1L << 30;

        /// <summary>Höchstens so lang ist eine gültige Antwort (Prüfung: wenige Namen und Meldungen).</summary>
        public const int MaxAnswerBytes = 1 << 20;

        /// <summary>Höchstzahl der Einträge aktiver Inhalte einer Antwort (fünf Arten und die gezeigten Dateien).</summary>
        const int MaxActiveItems = 5 + PdfInspection.MaxShownFiles;

        /// <summary>Höchstlänge einer Zeichenkette (Name, Meldung) in einer Antwort; der Hilfsprozess kürzt längere.</summary>
        public const int MaxTextChars = 1000;

        /// <summary>Ein Auftrag, wie ihn der Hilfsprozess liest.</summary>
        public sealed record Request(byte Command, int MaxPages, byte[] Pdf);

        /// <summary>
        /// Der Auftrag „prüfen“ als Folge von Teilen (Kopf, PDF, Schluss) – so wird die PDF ohne weitere Kopie in die Eingabe geschrieben.
        /// </summary>
        public static IReadOnlyList<ReadOnlyMemory<byte>> InspectRequest(ReadOnlyMemory<byte> pdf, int maxPages)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
            if (pdf.Length > MaxPdfBytes) throw new ArgumentOutOfRangeException(nameof(pdf));
            var head = new MemoryStream();
            using (var w = new BinaryWriter(head, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write(Inspect);
                w.Write(maxPages);
                w.Write(pdf.Length);
            }
            var tail = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(tail, Magic);   // wie BinaryWriter
            return [head.ToArray(), pdf, tail];
        }

        /// <summary>Liest einen Auftrag; kein gültiger → <see cref="InvalidDataException"/> bzw. <see cref="EndOfStreamException"/>.</summary>
        public static Request ReadRequest(Stream input)
        {
            using var r = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
            if (r.ReadInt32() != Magic || r.ReadByte() != Version) throw new InvalidDataException();
            byte command = r.ReadByte();
            if (command != Inspect) throw new InvalidDataException();
            int maxPages = r.ReadInt32();
            int length = r.ReadInt32();
            if (maxPages < 1 || length < 0 || length > MaxPdfBytes) throw new InvalidDataException();
            byte[] pdf = r.ReadBytes(length);
            if (pdf.Length != length || r.ReadInt32() != Magic) throw new InvalidDataException();
            return new Request(command, maxPages, pdf);
        }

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

        /// <summary>Antwort „die Prüfung ist hier nicht möglich“ (<paramref name="what"/> fehlt, technisch).</summary>
        public static byte[] UnavailableAnswer(byte command, string what) => Answer(command, Unavailable, w => w.Write(Cut(what)));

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

        /// <summary>
        /// Wertet die Antwort auf „prüfen“ aus. Status „nicht möglich“ → <see cref="PdfToolUnavailableException"/>. Unvollständig, zu lang
        /// oder unpassend (unbekannte Werte, Widersprüche, zu viele Einträge, zu lange Texte) → <see cref="InvalidDataException"/>.
        /// </summary>
        public static PdfInspection ReadInspectAnswer(byte[] data)
        {
            if (data.Length > MaxAnswerBytes) throw new InvalidDataException();
            using var r = new BinaryReader(new MemoryStream(data, false), Encoding.UTF8);
            try
            {
                if (r.ReadInt32() != Magic || r.ReadByte() != Version || r.ReadByte() != Inspect) throw new InvalidDataException();
                byte status = r.ReadByte();
                if (status == Unavailable)
                {
                    string what = Text(r);
                    End(r);
                    throw new PdfToolUnavailableException(what);
                }
                if (status != Ok) throw new InvalidDataException();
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
                End(r);
                var result = new PdfInspection(reason, pages, rights, signed, text, invoice, page, message, active, files);
                if (!Consistent(result)) throw new InvalidDataException();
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
