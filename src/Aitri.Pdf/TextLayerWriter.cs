using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Aitri
{
    /// <summary>
    /// Legt die unsichtbare Textebene über die unveränderten Seiten (Konzept 5.4). <b>Läuft nur im Hilfsprozess aitri-pdftool</b> (und in
    /// Tests). Die Quelle wird im Import-Modus geöffnet und jede Seite unverändert in ein neues Dokument übernommen: Inhalts- und Bildströme
    /// bleiben Byte für Byte (nichts wird neu komprimiert), eine Drehung kommt als /Rotate an die Seite, die Seite der „textonly“-PDF von
    /// Tesseract wird als Form (<see cref="XPdfForm"/>) passgenau über den sichtbaren Bereich gelegt – in der angezeigten Ausrichtung. Das neue
    /// Dokument ist unverschlüsselt (ein Rechteschutz der Quelle entfällt).
    /// </summary>
    /// <remarks>
    /// Die Inhaltsliste (<see cref="PdfPage.Contents"/>) einer übernommenen Seite fasst diese Klasse nie an: PDFsharp entpackt dabei alle
    /// Inhaltsströme der Seite und schreibt sie anders zurück. Deshalb zeichnet <see cref="XGraphics"/> die Form nur auf eine Hilfsseite (so
    /// übernimmt PDFsharp die Tesseract-Seite als Form ins Dokument), die gleich wieder entfernt wird – PDFsharp schreibt beim Speichern nur
    /// erreichbare Objekte. Auf der echten Seite kommen die Form in die Ressourcen und zwei kleine eigene Inhaltsströme vor und hinter die
    /// vorhandenen.
    /// </remarks>
    internal static class TextLayerWriter
    {
        /// <summary>
        /// Setzt <see cref="PdfToolProtocol.TargetName"/> im Arbeitsordner zusammen: je Seite der Quelle die Drehung und – wenn verlangt – die
        /// Textebene aus <see cref="PdfToolProtocol.OcrPdfName"/>. Öffnet das Ergebnis danach erneut und liefert seine Seitenzahl.
        /// </summary>
        public static int Graft(string workDir, IReadOnlyList<PdfToolProtocol.GraftPage> pages)
        {
            byte[] pdf = PageRenderer.ReadSource(workDir);
            bool passwordAsked = false;
            using PdfDocument source = PdfReader.Open(new MemoryStream(pdf, false), PdfDocumentOpenMode.Import, args =>
            {
                passwordAsked = true;
                args.Abort = true;
            }) ?? throw new InvalidDataException();
            if (passwordAsked || source.PageCount != pages.Count) throw new InvalidDataException();
            string path = Path.Combine(workDir, PdfToolProtocol.TargetName);
            var forms = new List<XPdfForm>();
            try
            {
                using var target = new PdfDocument();
                // nichts nachträglich komprimieren: vorhandene Ströme bleiben Byte für Byte, wie sie sind
                target.Options.CompressContentStreams = false;
                for (int i = 0; i < pages.Count; i++)
                {
                    PdfPage page = target.AddPage(source.Pages[i]);
                    int rotate = Quarter(page.Elements.GetInteger(@"/Rotate")) * 90;
                    if (pages[i].Rotation != 0)
                    {
                        rotate = (rotate + pages[i].Rotation) % 360;
                        page.Elements.SetInteger(@"/Rotate", rotate);
                    }
                    if (!pages[i].Overlay) continue;
                    XPdfForm form = XPdfForm.FromFile(Path.Combine(workDir, PdfToolProtocol.OcrPdfName(i)));
                    forms.Add(form);
                    Overlay(target, page, form, rotate, i);
                }
                target.Save(path);
            }
            finally
            {
                foreach (XPdfForm form in forms) form.Dispose();
            }
            using PdfDocument check = PdfReader.Open(path, PdfDocumentOpenMode.Import);
            return check.PageCount;
        }

        /// <summary>/Rotate in Vierteldrehungen wie PDFium (ganzzahlig durch 90, Rest 0…3).</summary>
        static int Quarter(int rotate) => ((rotate / 90 % 4) + 4) % 4;

        /// <summary>
        /// Legt die Form über den sichtbaren Bereich der Seite (<see cref="Placement"/>), unabhängig davon, wie PDFsharp eine gedrehte Seite
        /// ausrichten würde. Die Form bekommt einen eigenen Namen je Seite (Ressourcen können mehreren Seiten gehören). Der vorhandene Inhalt
        /// wird in <c>q … Q</c> eingeschlossen, damit ein offener Grafikzustand die Textebene nicht verschiebt.
        /// </summary>
        static void Overlay(PdfDocument target, PdfPage page, XPdfForm form, int rotate, int index)
        {
            PdfItem formItem = ImportForm(target, form);
            PdfDictionary formDict = Resolve(formItem) as PdfDictionary ?? throw new InvalidDataException();

            PdfDictionary resources = Child(page, page.Elements, @"/Resources");
            PdfDictionary xobjects = Child(page, resources.Elements, @"/XObject");
            string name = @"/AitriOcr" + (index + 1).ToString(CultureInfo.InvariantCulture);
            while (xobjects.Elements.ContainsKey(name)) name += @"x";
            xobjects.Elements[name] = formItem;

            double[] m = Placement(VisibleBox(page), rotate, FormBox(formDict));
            var contents = new List<PdfItem> { Stream(target, @"q" + "\n") };
            PdfItem? existing = page.Elements[@"/Contents"];
            if (Resolve(existing) is PdfArray list) contents.AddRange(list.Elements);
            else if (existing is PdfReference) contents.Add(existing);
            // mit Zeilenumbruch davor: endet der Inhalt der Seite ohne Leerraum (z. B. „… ET“), ergäbe das Aneinanderhängen sonst „ETQ“ (Minor 2)
            contents.Add(Stream(target, "\n" + @"Q" + "\n" + @"q" + "\n" + string.Join(@" ", m.Select(Number)) + @" cm" + "\n" + name + @" Do" + "\n" + @"Q" + "\n"));
            page.Elements[@"/Contents"] = new PdfArray(target, [.. contents]);
        }

        /// <summary>
        /// Übernimmt die Seite der Tesseract-PDF als Form ins Dokument (über PDFsharp, auf einer Hilfsseite, die gleich wieder entfernt wird)
        /// und liefert den Verweis auf die Form.
        /// </summary>
        static PdfItem ImportForm(PdfDocument target, XPdfForm form)
        {
            PdfPage scratch = target.AddPage();
            try
            {
                using (XGraphics g = XGraphics.FromPdfPage(scratch)) g.DrawImage(form, 0, 0, form.PointWidth, form.PointHeight);
                PdfDictionary resources = Resolve(scratch.Elements[@"/Resources"]) as PdfDictionary ?? throw new InvalidDataException();
                PdfDictionary xobjects = Resolve(resources.Elements[@"/XObject"]) as PdfDictionary ?? throw new InvalidDataException();
                if (xobjects.Elements.Count != 1) throw new InvalidDataException();
                PdfItem item = xobjects.Elements.Values.Single() ?? throw new InvalidDataException();
                return item is PdfReference ? item : throw new InvalidDataException();
            }
            finally
            {
                target.Pages.Remove(scratch);
            }
        }

        /// <summary>Das Wörterbuch unter <paramref name="key"/> (auch über einen Verweis); fehlt es, ein neues, direkt eingetragenes.</summary>
        static PdfDictionary Child(PdfPage page, PdfDictionary.DictionaryElements elements, string key)
        {
            if (Resolve(elements[key]) is PdfDictionary d) return d;
            var created = new PdfDictionary(page.Owner);
            elements[key] = created;
            return created;
        }

        /// <summary>Ein neuer, eigener Inhaltsstrom (unkomprimiert, wenige Bytes).</summary>
        static PdfReference Stream(PdfDocument target, string content)
        {
            var stream = new PdfDictionary(target);
            stream.CreateStream(Encoding.ASCII.GetBytes(content));
            target.Internals.AddObject(stream);
            return stream.Reference ?? throw new InvalidDataException();
        }

        /// <summary>
        /// Die Matrix (a b c d e f für <c>cm</c>), die das Rechteck <paramref name="form"/> der Form – die Seite in angezeigter Ausrichtung –
        /// auf den sichtbaren Bereich <paramref name="visible"/> der Seite legt, wenn diese mit /Rotate <paramref name="rotate"/> (im
        /// Uhrzeigersinn) angezeigt wird: die Ecke oben links der Form auf die Ecke der Seite, die oben links angezeigt wird.
        /// </summary>
        internal static double[] Placement(PdfRectangle visible, int rotate, PdfRectangle form)
        {
            double x0 = Math.Min(visible.X1, visible.X2), x1 = Math.Max(visible.X1, visible.X2);
            double y0 = Math.Min(visible.Y1, visible.Y2), y1 = Math.Max(visible.Y1, visible.Y2);
            double fx0 = Math.Min(form.X1, form.X2), fx1 = Math.Max(form.X1, form.X2);
            double fy0 = Math.Min(form.Y1, form.Y2), fy1 = Math.Max(form.Y1, form.Y2);
            if (x1 - x0 <= 0 || y1 - y0 <= 0 || fx1 - fx0 <= 0 || fy1 - fy0 <= 0) throw new InvalidDataException();
            bool turned = rotate is 90 or 270;
            // Größe der angezeigten Seite und Maßstab der Form darauf
            double w = turned ? y1 - y0 : x1 - x0, h = turned ? x1 - x0 : y1 - y0;
            double sx = w / (fx1 - fx0), sy = h / (fy1 - fy0);
            // angezeigte Lage (u, v) = ((p − fx0)·sx, (q − fy0)·sy) → Lage auf der Seite je nach Drehung
            return rotate switch
            {
                0 => [sx, 0, 0, sy, x0 - fx0 * sx, y0 - fy0 * sy],
                90 => [0, sx, -sy, 0, x1 + fy0 * sy, y0 - fx0 * sx],
                180 => [-sx, 0, 0, -sy, x1 + fx0 * sx, y1 + fy0 * sy],
                270 => [0, -sx, sy, 0, x0 - fy0 * sy, y1 + fx0 * sx],
                _ => throw new InvalidDataException(),
            };
        }

        /// <summary>
        /// Der sichtbare Bereich wie bei PDFium: CropBox geschnitten mit der MediaBox; ohne (oder leere) CropBox die MediaBox, ohne MediaBox
        /// US-Letter.
        /// </summary>
        static PdfRectangle VisibleBox(PdfPage page)
        {
            PdfRectangle? media = Box(page.Elements, @"/MediaBox");
            var m = media ?? new PdfRectangle(new XPoint(0, 0), new XPoint(612, 792));
            PdfRectangle? crop = Box(page.Elements, @"/CropBox");
            if (crop == null) return m;
            double x0 = Math.Max(crop.X1, m.X1), y0 = Math.Max(crop.Y1, m.Y1), x1 = Math.Min(crop.X2, m.X2), y1 = Math.Min(crop.Y2, m.Y2);
            return x1 > x0 && y1 > y0 ? new PdfRectangle(new XPoint(x0, y0), new XPoint(x1, y1)) : m;
        }

        /// <summary>Ein Rechteck der Seite, geordnet (x1 &lt; x2, y1 &lt; y2); fehlt oder leer: null.</summary>
        static PdfRectangle? Box(PdfDictionary.DictionaryElements elements, string key)
        {
            var v = new double[4];
            switch (Resolve(elements[key]))
            {
                // PDFsharp legt die Rechtecke einer übernommenen Seite als PdfRectangle ab, gelesene als Liste
                case PdfRectangle r:
                    (v[0], v[1], v[2], v[3]) = (r.X1, r.Y1, r.X2, r.Y2);
                    break;
                case PdfArray a when a.Elements.Count == 4:
                    for (int k = 0; k < 4; k++)
                    {
                        if (Resolve(a.Elements[k]) is not (PdfInteger or PdfReal or PdfLongInteger)) return null;
                        v[k] = a.Elements.GetReal(k);
                    }
                    break;
                default:
                    return null;
            }
            if (!v.All(double.IsFinite)) return null;
            double x0 = Math.Min(v[0], v[2]), x1 = Math.Max(v[0], v[2]), y0 = Math.Min(v[1], v[3]), y1 = Math.Max(v[1], v[3]);
            return x1 > x0 && y1 > y0 ? new PdfRectangle(new XPoint(x0, y0), new XPoint(x1, y1)) : null;
        }

        /// <summary>Das Rechteck der Form (/BBox, nach ihrer /Matrix); eine Matrix mit Drehung oder Scherung kommt bei Tesseract nicht vor.</summary>
        static PdfRectangle FormBox(PdfDictionary form)
        {
            PdfRectangle box = form.Elements.GetRectangle(@"/BBox");
            if (Resolve(form.Elements[@"/Matrix"]) is not PdfArray matrix) return box;
            if (matrix.Elements.Count != 6) throw new InvalidDataException();
            double a = matrix.Elements.GetReal(0), b = matrix.Elements.GetReal(1), c = matrix.Elements.GetReal(2);
            double d = matrix.Elements.GetReal(3), e = matrix.Elements.GetReal(4), f = matrix.Elements.GetReal(5);
            if (b != 0 || c != 0) throw new InvalidDataException();
            return new PdfRectangle(new XPoint(a * box.X1 + e, d * box.Y1 + f), new XPoint(a * box.X2 + e, d * box.Y2 + f));
        }


        static PdfItem? Resolve(PdfItem? item) => item is PdfReference r ? r.Value : item;

        /// <summary>Zahl für den Inhaltsstrom: invariant, ohne Exponent, höchstens sechs Nachkommastellen.</summary>
        static string Number(double v) => Math.Abs(v) < 5e-7 ? @"0" : v.ToString(@"0.######", CultureInfo.InvariantCulture);
    }
}
