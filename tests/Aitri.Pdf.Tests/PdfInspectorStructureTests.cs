using System;
using System.Diagnostics;
using System.Text;
using Xunit;
using static Aitri.Pdf.Tests.TestPdfs;

namespace Aitri.Pdf.Tests
{
    /// <summary>
    /// Die Eingangsprüfung schließt im Zweifel ab (fail closed): Objekte in Querverweis- und Objektströmen, hybride Dateien, nachträgliche
    /// Änderungen, Objekte ohne Eintrag, XFA, automatische Aktionen (Festlegung R15), Multimedia, verwandte Dateien, direkte
    /// Verschlüsselung (Festlegung R16).
    /// </summary>
    public sealed class PdfInspectorStructureTests
    {
        const string Auto = "automatische Aktion (/OpenAction oder /AA)";

        static PdfCheck Check(byte[] pdf, int maxPages = 200)
            => PdfInspector.Inspect(pdf, maxPages, TestContext.Current.CancellationToken).ToCheck(maxPages);

        static void AssertOk(PdfCheck c)
        {
            Assert.True(c.Verdict == PdfVerdict.Ok, $"{c.Verdict}: {c.Detail}");
            Assert.Equal("", c.Detail);
        }

        // ---------- Aufbau der Datei ----------

        [Fact]
        public void XrefStreamWithObjectStream_JavaScriptInCompressedObject_ActiveContent()
        {
            PdfCheck c = Check(XrefStreamJavaScript());

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal($"JavaScript, {Auto}", c.Detail);
        }

        [Fact]
        public void HybridFile_ObjectOnlyInXRefStm_FailsClosed()
        {
            // PDFsharp liest /XRefStm nicht: /OpenAction zeigt für PDFsharp ins Leere, das JavaScript sieht nur die eigene Durchsicht
            PdfCheck c = Check(HybridJavaScript());

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal($"{Auto}, Inhalte, die sich nicht prüfen lassen (/JS, /JavaScript)", c.Detail);

            // ohne Verweis darauf: ebenso abgelehnt
            PdfCheck hidden = Check(HybridHiddenJavaScript());
            Assert.Equal(PdfVerdict.ActiveContent, hidden.Verdict);
            Assert.Equal("Inhalte, die sich nicht prüfen lassen (/JS, /JavaScript)", hidden.Detail);

            // Wörterbuch des Objektstroms künstlich lang: er gilt als nicht lesbar, statt übersehen zu werden
            PdfCheck padded = Check(HybridPaddedObjectStream());
            Assert.Equal(PdfVerdict.ActiveContent, padded.Verdict);
            Assert.Equal("Inhalte, die sich nicht prüfen lassen (/ObjStm 6)", padded.Detail);

            // hybrid ohne Aktives (etwa aus einem Office-Programm): angenommen
            AssertOk(Check(HybridBenign()));
        }

        [Fact]
        public void EncryptedObjectStream_ReadAsPdfSharpDecryptsIt()
        {
            // Rechteschutz mit Objektstrom: die eigene Durchsicht liest ihn über die Entschlüsselung von PDFsharp
            PdfCheck js = Check(EncryptedObjectStream(javaScript: true));
            Assert.Equal(PdfVerdict.ActiveContent, js.Verdict);
            Assert.Equal($"JavaScript, {Auto}", js.Detail);
            Assert.True(js.RightsProtected);

            PdfCheck benign = Check(EncryptedObjectStream(javaScript: false));
            AssertOk(benign);
            Assert.True(benign.RightsProtected);

            // verschlüsselt und hybrid: PDFsharp kennt den Objektstrom nicht, entschlüsseln kann ihn sonst niemand – nicht prüfbar
            PdfCheck hybrid = Check(EncryptedObjectStream(javaScript: false, hybrid: true));
            Assert.Equal(PdfVerdict.ActiveContent, hybrid.Verdict);
            Assert.Equal("Inhalte, die sich nicht prüfen lassen (/ObjStm 6)", hybrid.Detail);
        }

        [Fact]
        public void IncrementalUpdate_AddedOpenAction_ActiveContent()
        {
            PdfCheck c = Check(IncrementalOpenAction());

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal($"JavaScript, {Auto}", c.Detail);
            AssertOk(Check(IncrementalBenign()));
        }

        [Fact]
        public void ObjectWithoutXrefEntry_FailsClosed()
        {
            // nach %%EOF angehängt und in keiner Tabelle: PDFsharp liest es nicht, Betrachter mit Reparatur vielleicht schon
            byte[] pdf = Encoding.Latin1.GetBytes("\n9 0 obj\n<< /S /JavaScript /JS (app.alert\\(1\\);) >>\nendobj\n");
            byte[] file = [.. Text(1), .. pdf];

            PdfCheck c = Check(file);

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal("Inhalte, die sich nicht prüfen lassen (/JS, /JavaScript)", c.Detail);
        }

        [Fact]
        public void EscapedNames_Decoded_ActiveContent()
        {
            PdfCheck c = Check(EscapedJavaScriptName());

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal($"JavaScript, {Auto}", c.Detail);
        }

        [Fact]
        public void OpenActionUnresolvable_ActiveContent()
        {
            PdfCheck c = Check(OpenActionUnresolvable());

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal(Auto, c.Detail);
        }

        [Fact]
        public void DirectEncryptDictionary_RightsProtected()
        {
            // /Encrypt direkt im Trailer: PDFsharp übergeht es, Rechteschutz trotzdem erkannt
            PdfCheck c = Check(DirectEncrypt());

            AssertOk(c);
            Assert.True(c.RightsProtected);
            // mit Benutzerkennwort: PDFium verlangt es, also kennwortgeschützt
            Assert.Equal(PdfVerdict.Password, Check(DirectEncrypt("geheim")).Verdict);
        }

        /// <summary>
        /// Viele Stellen „trailer“ (Angriff auf die Laufzeit der Durchsicht): linear gelesen; über der Grenze nicht geprüft, also abgelehnt.
        /// Am Dateiende (ohne „startxref“ danach) oder mitten in einer lesbaren Datei; die Zeitgrenze ist großzügig (sonst Minuten).
        /// </summary>
        [Theory]
        [InlineData("trailer\n", false)]
        [InlineData("trailer<<>>\n", false)]
        [InlineData("trailer\n", true)]
        [InlineData("trailer<<>>\n", true)]
        public void TrailerFlood_LinearTime_FailsClosed(string unit, bool inside)
        {
            byte[] pdf = inside ? TrailerFloodInside(unit, 20 << 20) : [.. Text(1), .. Repeated(unit, 20 << 20)];
            var sw = Stopwatch.StartNew();

            PdfRawScan raw = PdfRawScan.Run(pdf, _ => null);
            TimeSpan rawTime = sw.Elapsed;
            PdfCheck c = Check(pdf);

            sw.Stop();
            Assert.Contains("trailer", raw.Exceeded);
            Assert.True(rawTime < TimeSpan.FromSeconds(10), $"Durchsicht {rawTime.TotalSeconds:F1} s");
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"Prüfung {sw.Elapsed.TotalSeconds:F1} s");
            Assert.NotEqual(PdfVerdict.Ok, c.Verdict);
            if (inside) Assert.Equal(new PdfCheck(PdfVerdict.ActiveContent, "Inhalte, die sich nicht prüfen lassen (trailer)", 1, false, false, false, null), c);
        }

        [Fact]
        public void ManyTrailersBelowLimit_LinearTime_Ok()
        {
            // knapp unter der Grenze, je Stelle 2 KB ohne „startxref“: alle gelesen, in linearer Zeit, nichts Aktives
            byte[] pdf = TrailerFloodInside("trailer\n" + new string(' ', 2040), 18 << 20);
            var sw = Stopwatch.StartNew();

            PdfRawScan raw = PdfRawScan.Run(pdf, _ => null);

            sw.Stop();
            Assert.Empty(raw.Exceeded);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Durchsicht {sw.Elapsed.TotalSeconds:F1} s");
            AssertOk(Check(pdf));
        }

        // ---------- Formulare, Aktionen, Anmerkungen ----------

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Xfa_ActiveContent(bool asArray)
        {
            PdfCheck c = Check(Xfa(asArray));

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal("JavaScript", c.Detail);
        }

        /// <summary>
        /// Festlegung R15: automatische Aktionen (/OpenAction, /AA an Katalog, Seite, Anmerkung, Feld) jeder Art außer /GoTo und /Named
        /// sind aktiv; ein Sprungziel als /OpenAction ist es nicht.
        /// </summary>
        [Theory]
        [InlineData("öffnen", "URI", true)]
        [InlineData("öffnen", "GoToR", true)]
        [InlineData("öffnen", "ImportData", true)]
        [InlineData("öffnen", "SubmitForm", true)]
        [InlineData("seite", "URI", true)]
        [InlineData("seite", "GoToR", true)]
        [InlineData("verweis", "URI", true)]
        [InlineData("feld", "SubmitForm", true)]
        [InlineData("kette", "ImportData", true)]
        [InlineData("öffnen", "GoTo", false)]
        [InlineData("öffnen", "Named", false)]
        [InlineData("seite", "GoTo", false)]
        [InlineData("kette", "Named", false)]
        [InlineData("ziel", "GoTo", false)]
        public void AutomaticActions_OnlyGoToAndNamedAllowed(string where, string type, bool active)
        {
            PdfCheck c = Check(AutomaticAction(where, type));

            if (active)
            {
                Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
                Assert.Equal(Auto, c.Detail);
            }
            else AssertOk(c);
        }

        [Fact]
        public void LaunchAtOpen_LaunchAndAutomatic()
        {
            PdfCheck c = Check(AutomaticAction("öffnen", "Launch"));

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal($"Start-Aktion (/Launch), {Auto}", c.Detail);
        }

        [Theory]
        [InlineData("3D")]
        [InlineData("RichMedia")]
        [InlineData("Movie")]
        [InlineData("Sound")]
        [InlineData("Screen")]
        public void MediaAnnotation_ActiveContent(string subtype)
        {
            PdfCheck c = Check(MediaAnnotation(subtype));

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.Equal($"Multimedia- oder 3D-Inhalt ({subtype})", c.Detail);
        }

        [Fact]
        public void RelatedFile_CountsAsEmbedded_BreaksEInvoice()
        {
            PdfCheck c = Check(InvoiceWithRelatedFile());

            Assert.Equal(PdfVerdict.ActiveContent, c.Verdict);
            Assert.StartsWith("2 eingebettete Dateien: ", c.Detail);
            Assert.Contains("factur-x.xml", c.Detail);
            Assert.Contains("teil2.bin", c.Detail);
            Assert.Null(c.EInvoiceXml);
        }
    }
}
