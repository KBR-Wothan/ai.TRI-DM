using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;
using static Aitri.Pdf.Tests.TestPdfs;

namespace Aitri.Pdf.Tests
{
    /// <summary>
    /// Die Eingangsprüfung im eigenen Prozess (<see cref="PdfInspector"/>, wie im Hilfsprozess) mit dem Text, den ai.TRI daraus macht. Alle
    /// PDFs entstehen zur Laufzeit (<see cref="TestPdfs"/>).
    /// </summary>
    public sealed class PdfInspectorTests
    {
        static PdfCheck Check(byte[] pdf, int maxPages = 200)
            => PdfInspector.Inspect(pdf, maxPages, TestContext.Current.CancellationToken).ToCheck(maxPages);

        static void AssertOk(PdfCheck c, int pages)
        {
            Assert.True(c.Verdict == PdfVerdict.Ok, $"{c.Verdict}: {c.Detail}");
            Assert.Equal("", c.Detail);
            Assert.Equal(pages, c.Pages);
        }

        // ---------- Signatur, Öffnen, Seiten ----------

        [Fact]
        public void Scan_Ok_PageCount()
        {
            PdfCheck c = Check(Scan(3));

            AssertOk(c, 3);
            Assert.False(c.TextOnEveryPage);
            Assert.False(c.RightsProtected);
            Assert.False(c.Signed);
            Assert.Null(c.EInvoiceXml);
        }

        [Fact]
        public void TextFileNamedPdf_NotPdf()
        {
            PdfCheck c = Check(TextFile());

            Assert.Equal(PdfVerdict.NotPdf, c.Verdict);
            Assert.Equal("keine PDF-Kennung (%PDF-) in den ersten 1.024 Bytes", c.Detail);
            Assert.Equal(0, c.Pages);
        }

        [Fact]
        public void PercentPdfAfterJunkWithin1024_Ok()
        {
            byte[] pdf = Text(1);

            AssertOk(Check(WithJunk(pdf, 1000)), 1);
            AssertOk(Check(WithJunk(pdf, 1019)), 1);   // „%PDF-“ endet genau mit Byte 1.024
            Assert.Equal(PdfVerdict.NotPdf, Check(WithJunk(pdf, 1020)).Verdict);   // ragt über Byte 1.024 hinaus
            Assert.Equal(PdfVerdict.NotPdf, Check(WithJunk(pdf, 4000)).Verdict);
        }

        [Fact]
        public void Truncated_Damaged()
        {
            PdfCheck c = Check(Truncated(Text(2)));

            Assert.Equal(PdfVerdict.Damaged, c.Verdict);
            Assert.StartsWith("lässt sich nicht öffnen: ", c.Detail);
            Assert.True(c.Detail.Length > "lässt sich nicht öffnen: ".Length, "mit der Meldung der Bibliothek");
        }

        [Fact]
        public void NoPages_Damaged()
        {
            PdfCheck c = Check(NoPages());

            Assert.Equal(PdfVerdict.Damaged, c.Verdict);
            Assert.Equal("keine Seite", c.Detail);
        }

        [Fact]
        public void PageNotRenderable_Damaged_NamesPage()
        {
            PdfCheck c = Check(MissingPage());

            Assert.Equal(PdfVerdict.Damaged, c.Verdict);
            Assert.Equal("Seite 2 lässt sich nicht darstellen", c.Detail);
            Assert.Equal(2, c.Pages);
        }

        [Fact]
        public void UserPassword_Password()
        {
            PdfCheck c = Check(UserPassword());

            Assert.Equal(PdfVerdict.Password, c.Verdict);
            Assert.Equal("Öffnen nur mit Kennwort", c.Detail);
            Assert.Equal(0, c.Pages);
        }

        [Fact]
        public void OwnerOnly_RightsProtected_Ok()
        {
            PdfCheck c = Check(OwnerOnly());

            AssertOk(c, 1);
            Assert.True(c.RightsProtected);
            Assert.True(c.TextOnEveryPage, "Text der verschlüsselten Seite gelesen");
            // ohne Verschlüsselung kein Rechteschutz
            Assert.False(Check(Text(1)).RightsProtected);
        }

        [Fact]
        public void TooManyPages_TooLarge()
        {
            PdfCheck c = Check(Scan(4), maxPages: 3);

            Assert.Equal(PdfVerdict.TooLarge, c.Verdict);
            Assert.Equal("4 Seiten (höchstens 3)", c.Detail);
            Assert.Equal(4, c.Pages);
            AssertOk(Check(Scan(4), maxPages: 4), 4);
        }

        [Fact]
        public void Signed_Flag()
        {
            PdfCheck c = Check(Signed());

            AssertOk(c, 1);
            Assert.True(c.Signed);
            Assert.False(Check(Text(1)).Signed);
        }

        [Fact]
        public void TextLayer_TextOnEveryPage_MixedFalse()
        {
            Assert.True(Check(Text(3)).TextOnEveryPage);
            Assert.False(Check(Mixed()).TextOnEveryPage);
            Assert.False(Check(LittleText()).TextOnEveryPage);   // weniger als 20 Buchstaben oder Ziffern
            Assert.False(Check(Scan(1)).TextOnEveryPage);
        }

        // ---------- aktive Inhalte ----------

        [Fact]
        public void JavaScriptOpenAction_ActiveContent()
        {
            PdfCheck c = Check(JavaScriptOpenAction());

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal("JavaScript, automatische Aktion (/OpenAction oder /AA)", c.Detail);
            Assert.Equal(1, c.Pages);
        }

        [Fact]
        public void LaunchAction_ActiveContent()
        {
            PdfCheck c = Check(LaunchAction());

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal("Start-Aktion (/Launch)", c.Detail);
        }

        [Fact]
        public void OtherEmbeddedFile_ActiveContent_DetailNamesFile()
        {
            PdfCheck c = Check(WithFiles([new("rechnung.exe", Encoding.ASCII.GetBytes("MZ"))]));

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal("eingebettete Datei rechnung.exe", c.Detail);
            Assert.Null(c.EInvoiceXml);

            // nur als Anhang-Anmerkung auf der Seite (nicht im Namensbaum): ebenso
            PdfCheck annotation = Check(WithFiles([new("anhang.pdf", Text(1), InNameTree: false, OnPage: true)]));
            Assert.Equal(PdfVerdict.ActiveContent, annotation.Verdict);
            Assert.Equal("eingebettete Datei anhang.pdf", annotation.Detail);
        }

        [Fact]
        public void ManyEmbeddedFiles_DetailCountsAll()
        {
            var files = Enumerable.Range(1, 12).Select(i => new Attachment($"anhang{i:D2}.txt", Encoding.ASCII.GetBytes($"Anhang {i}"))).ToList();

            PdfCheck c = Check(WithFiles(files));

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.StartsWith("12 eingebettete Dateien: anhang", c.Detail);
            Assert.EndsWith(", und 2 weitere", c.Detail);
        }

        [Fact]
        public void EmbeddedFileName_ControlAndDirectionChars_Neutralized()
        {
            // ein Richtungswechsel (U+202E) ließe den Namen rechnung[U+202E]fdp.exe wie „rechnungexe.pdf“ erscheinen
            PdfCheck c = Check(WithFiles([new("rechnung\u202Efdp.exe\r\n", Encoding.ASCII.GetBytes("MZ"))]));

            Assert.Equal("eingebettete Datei rechnung fdp.exe", c.Detail);
        }

        // ---------- Ausnahme E-Rechnung (Review Focus 4) ----------

        [Fact]
        public void FacturX_Ok_EInvoiceXmlNamed()
        {
            // im Namensbaum und zusätzlich über /AF verwiesen: derselbe Dateistrom, zählt einmal
            PdfCheck c = Check(WithFiles([new("factur-x.xml", FacturXXml(), InAf: true)]));

            AssertOk(c, 1);
            Assert.Equal("factur-x.xml", c.EInvoiceXml);
            Assert.True(c.TextOnEveryPage);

            // nur über /AF und eine Anhang-Anmerkung, nicht im Namensbaum: ebenso eine E-Rechnung
            PdfCheck af = Check(WithFiles([new("xrechnung.xml", FacturXXml(), InNameTree: false, InAf: true, OnPage: true)]));
            AssertOk(af, 1);
            Assert.Equal("xrechnung.xml", af.EInvoiceXml);
        }

        [Fact]
        public void Zugferd1_Ok()
        {
            PdfCheck c = Check(WithFiles([new("ZUGFeRD-invoice.xml", Zugferd1Xml())]));

            AssertOk(c, 1);
            Assert.Equal("ZUGFeRD-invoice.xml", c.EInvoiceXml);
        }

        [Fact]
        public void InvoiceXmlPlusSecondFile_ActiveContent_DetailNamesBoth()
        {
            PdfCheck c = Check(WithFiles([new("factur-x.xml", FacturXXml()), new("anhang.txt", Encoding.ASCII.GetBytes("Anhang"))]));

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal("2 eingebettete Dateien: factur-x.xml, anhang.txt", c.Detail);
            Assert.Null(c.EInvoiceXml);
        }

        [Fact]
        public void InvoiceNameWrongRoot_ActiveContent()
        {
            PdfCheck c = Check(WithFiles([new("factur-x.xml", WrongRootXml())]));

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal("eingebettete Datei factur-x.xml (keine lesbare Rechnungs-XML)", c.Detail);
            Assert.Null(c.EInvoiceXml);

            // nicht vollständig lesbar (abgeschnitten) und falscher Namensraum: ebenso
            byte[] xml = FacturXXml();
            Assert.Equal(PdfVerdict.ActiveContent, Check(WithFiles([new("factur-x.xml", xml[..(xml.Length - 20)])])).Verdict);
            byte[] otherNs = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(FacturXXml()).Replace(CiiNamespace, "urn:beispiel:rechnung"));
            Assert.Equal(PdfVerdict.ActiveContent, Check(WithFiles([new("factur-x.xml", otherNs)])).Verdict);
            // richtige XML unter anderem Namen: keine E-Rechnung
            Assert.Equal("eingebettete Datei rechnung.xml", Check(WithFiles([new("rechnung.xml", FacturXXml())])).Detail);
        }

        [Fact]
        public void InvoiceXmlWithDtd_ActiveContent_NotResolved()
        {
            // ein Rechner, der jede Anfrage nach DTD oder Entität bemerken würde
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                string url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";

                PdfCheck c = Check(WithFiles([new("factur-x.xml", DtdXml(url))]));

                Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
                Assert.Equal("eingebettete Datei factur-x.xml (keine lesbare Rechnungs-XML)", c.Detail);
                Assert.False(listener.Pending(), "DTD oder Entität wurde geladen");
            }
            finally { listener.Stop(); }
        }

        [Fact]
        public void InvoiceXmlTooLarge_ActiveContent()
        {
            PdfCheck c = Check(WithFiles([new("factur-x.xml", LargeXml())]));

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            string max = Format.Size(PdfInspector.MaxInvoiceXmlBytes, CultureInfo.CurrentCulture);   // 10 MB
            Assert.Equal($"eingebettete Datei factur-x.xml (Rechnungs-XML über {max})", c.Detail);
            Assert.Null(c.EInvoiceXml);
        }

        [Fact]
        public void InvoiceXmlPlusJavaScript_ActiveContent()
        {
            PdfCheck c = Check(WithFiles([new("factur-x.xml", FacturXXml())], javaScript: true));

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            // die Rechnungs-XML selbst ist lesbar, wird aber genannt (Festlegung R16)
            Assert.Equal("JavaScript, automatische Aktion (/OpenAction oder /AA), eingebettete Datei factur-x.xml", c.Detail);
            Assert.Null(c.EInvoiceXml);
        }
    }
}
