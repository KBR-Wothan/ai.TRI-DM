using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Warum eine PDF nicht angenommen wird – so, wie der Hilfsprozess es meldet. Er kennt keine Sprache: den Text für den Nutzer baut ai.TRI
    /// daraus (<see cref="PdfInspection.ToCheck"/>).
    /// </summary>
    internal enum PdfReason : byte
    {
        /// <summary>Angenommen.</summary>
        None = 0,
        /// <summary>Kein <c>%PDF-</c> in den ersten 1.024 Bytes (<see cref="PdfVerdict.NotPdf"/>).</summary>
        NoSignature = 1,
        /// <summary>Öffnen nur mit Kennwort (<see cref="PdfVerdict.Password"/>).</summary>
        PasswordRequired = 2,
        /// <summary>Die PDF-Bibliothek kann die Datei nicht öffnen; <see cref="PdfInspection.Message"/> ist ihre Meldung (<see cref="PdfVerdict.Damaged"/>).</summary>
        OpenFailed = 3,
        /// <summary>Keine Seite (<see cref="PdfVerdict.Damaged"/>).</summary>
        NoPages = 4,
        /// <summary>Seite <see cref="PdfInspection.Page"/> lässt sich nicht darstellen (<see cref="PdfVerdict.Damaged"/>).</summary>
        PageNotRenderable = 5,
        /// <summary>Unerwarteter Fehler in der Prüfung; <see cref="PdfInspection.Message"/> nennt die Art (<see cref="PdfVerdict.Damaged"/>).</summary>
        CheckFailed = 6,
        /// <summary>Mehr Seiten als erlaubt (<see cref="PdfVerdict.TooLarge"/>).</summary>
        TooManyPages = 7,
        /// <summary>Aktive Inhalte, siehe <see cref="PdfInspection.Active"/> (<see cref="PdfVerdict.ActiveContent"/>).</summary>
        ActiveContent = 8,
    }

    /// <summary>Art eines aktiven Inhalts.</summary>
    internal enum PdfActiveKind : byte
    {
        /// <summary><c>/JavaScript</c>, <c>/JS</c> oder ein XFA-Formular (<c>/XFA</c>) irgendwo in der Datei.</summary>
        JavaScript = 1,
        /// <summary>Aktion <c>/Launch</c> (startet ein Programm oder öffnet eine Datei).</summary>
        Launch = 2,
        /// <summary>
        /// <c>/OpenAction</c> oder <c>/AA</c> mit einer Aktion außer <c>/GoTo</c> und <c>/Named</c> oder mit einem Ziel, das sich nicht
        /// auflösen lässt (läuft ohne Zutun beim Öffnen oder bei einem Ereignis).
        /// </summary>
        AutoAction = 3,
        /// <summary>Eingebettete Datei (ein Dateistrom); Name aus <c>/UF</c>, sonst <c>/F</c>.</summary>
        EmbeddedFile = 4,
        /// <summary>Multimedia- oder 3D-Anmerkung; Name: die Unterarten (z. B. „RichMedia, 3D“).</summary>
        Media = 5,
        /// <summary>Inhalt, den die Prüfung nicht sieht (siehe <see cref="PdfRawScan"/>); Name: die betroffenen Namen bzw. Objektströme.</summary>
        Unchecked = 6,
    }

    /// <summary>Warum eine einzelne eingebettete Datei mit dem Namen einer Rechnungs-XML nicht als E-Rechnung gilt.</summary>
    internal enum PdfInvoiceRejection : byte
    {
        None = 0,
        /// <summary>Nicht vollständig als XML mit dem Wurzelelement einer Rechnung lesbar (auch: mit DTD, unbekannter Filter).</summary>
        NotReadable = 1,
        /// <summary>Entpackt größer als <see cref="PdfInspector.MaxInvoiceXmlBytes"/>.</summary>
        TooLarge = 2,
    }

    /// <summary>Ein aktiver Inhalt; bei eingebetteten Dateien mit Name (null = ohne Namen) und ggf. dem Grund, warum sie keine E-Rechnung ist.</summary>
    internal sealed record PdfActiveItem(PdfActiveKind Kind, string? Name = null, PdfInvoiceRejection Rejection = PdfInvoiceRejection.None);

    /// <summary>
    /// Ergebnis der Prüfung im Hilfsprozess (<see cref="PdfInspector"/>), ohne übersetzte Texte. ai.TRI macht daraus mit
    /// <see cref="ToCheck"/> das <see cref="PdfCheck"/> mit dem Text für den Nutzer. <see cref="Page"/>: die Seite, die sich nicht darstellen
    /// lässt (ab 1); <see cref="Message"/>: Meldung der Bibliothek bzw. Art des Fehlers; <see cref="Active"/>: je Art ein Eintrag und höchstens
    /// <see cref="MaxShownFiles"/> eingebettete Dateien; <see cref="EmbeddedFiles"/>: Zahl aller eingebetteten Dateien.
    /// </summary>
    internal sealed record PdfInspection(PdfReason Reason, int Pages, bool RightsProtected, bool Signed, bool TextOnEveryPage, string? EInvoiceXml,
        int Page, string Message, IReadOnlyList<PdfActiveItem> Active, int EmbeddedFiles)
    {
        /// <summary>So viele Zeichen eines Namens oder einer Meldung kommen höchstens in den Text für den Nutzer.</summary>
        internal const int MaxShownChars = 120;

        /// <summary>So viele eingebettete Dateien nennt der Text höchstens mit Namen.</summary>
        internal const int MaxShownFiles = 10;

        public PdfVerdict Verdict => VerdictOf(Reason);

        /// <summary>Ein Ergebnis, bevor die Datei geöffnet ist (ohne Seitenzahl und Merkmale).</summary>
        public static PdfInspection Of(PdfReason reason, string message = "") => new(reason, 0, false, false, false, null, 0, message, [], 0);

        public static PdfVerdict VerdictOf(PdfReason reason) => reason switch
        {
            PdfReason.None => PdfVerdict.Ok,
            PdfReason.NoSignature => PdfVerdict.NotPdf,
            PdfReason.PasswordRequired => PdfVerdict.Password,
            PdfReason.OpenFailed or PdfReason.NoPages or PdfReason.PageNotRenderable or PdfReason.CheckFailed => PdfVerdict.Damaged,
            PdfReason.TooManyPages => PdfVerdict.TooLarge,
            PdfReason.ActiveContent => PdfVerdict.ActiveContent,
            _ => throw new ArgumentOutOfRangeException(nameof(reason)),
        };

        /// <summary>Das Ergebnis für ai.TRI, mit übersetztem <see cref="PdfCheck.Detail"/>; <paramref name="maxPages"/> ist die Grenze der Prüfung.</summary>
        public PdfCheck ToCheck(int maxPages)
            => new(Verdict, Describe(maxPages), Pages, RightsProtected, Signed, TextOnEveryPage, Reason == PdfReason.None ? EInvoiceXml : null);

        string Describe(int maxPages) => Reason switch
        {
            PdfReason.None => "",
            PdfReason.NoSignature => L.T("keine PDF-Kennung (%PDF-) in den ersten 1.024 Bytes"),
            PdfReason.PasswordRequired => L.T("Öffnen nur mit Kennwort"),
            PdfReason.OpenFailed => L.F("lässt sich nicht öffnen: {0}", Shown(Message)),
            PdfReason.NoPages => L.T("keine Seite"),
            PdfReason.PageNotRenderable => L.F("Seite {0} lässt sich nicht darstellen", Page),
            PdfReason.CheckFailed => L.F("Prüfung abgebrochen: {0}", Shown(Message)),
            PdfReason.TooManyPages => L.F("{0} Seiten (höchstens {1})", Pages, maxPages),
            PdfReason.ActiveContent => DescribeActive(),
            _ => throw new ArgumentOutOfRangeException(nameof(Reason)),
        };

        /// <summary>Die Arten aktiver Inhalte (je einmal) und die eingebetteten Dateien mit Namen, durch Komma getrennt.</summary>
        string DescribeActive()
        {
            var parts = new List<string>();
            if (Active.Any(a => a.Kind == PdfActiveKind.JavaScript)) parts.Add(L.T("JavaScript"));
            if (Active.Any(a => a.Kind == PdfActiveKind.Launch)) parts.Add(L.T("Start-Aktion (/Launch)"));
            if (Active.Any(a => a.Kind == PdfActiveKind.AutoAction)) parts.Add(L.T("automatische Aktion (/OpenAction oder /AA)"));
            foreach (PdfActiveItem a in Active.Where(a => a.Kind == PdfActiveKind.Media))
                parts.Add(L.F("Multimedia- oder 3D-Inhalt ({0})", Shown(a.Name ?? "")));
            foreach (PdfActiveItem a in Active.Where(a => a.Kind == PdfActiveKind.Unchecked))
                parts.Add(L.F("Inhalte, die sich nicht prüfen lassen ({0})", Shown(a.Name ?? "")));
            var files = Active.Where(a => a.Kind == PdfActiveKind.EmbeddedFile).ToList();
            int total = Math.Max(EmbeddedFiles, files.Count);
            if (files.Count == 1 && total == 1)
            {
                PdfActiveItem f = files[0];
                parts.Add(f.Name == null ? L.T("eingebettete Datei ohne Namen") : f.Rejection switch
                {
                    PdfInvoiceRejection.NotReadable => L.F("eingebettete Datei {0} (keine lesbare Rechnungs-XML)", Shown(f.Name)),
                    PdfInvoiceRejection.TooLarge => L.F("eingebettete Datei {0} (Rechnungs-XML über {1})", Shown(f.Name),
                        Format.Size(PdfInspector.MaxInvoiceXmlBytes, CultureInfo.CurrentCulture)),
                    _ => L.F("eingebettete Datei {0}", Shown(f.Name)),
                });
            }
            else if (files.Count > 0)
            {
                var names = files.Take(MaxShownFiles).Select(f => f.Name == null ? L.T("ohne Namen") : Shown(f.Name)).ToList();
                if (total > names.Count) names.Add(L.F("und {0} weitere", total - names.Count));
                parts.Add(L.F("{0} eingebettete Dateien: {1}", total, string.Join(@", ", names)));
            }
            return string.Join(@", ", parts);
        }

        /// <summary>
        /// Ein Name oder eine Meldung aus der Datei bzw. der Bibliothek, wie er im Text erscheint: Steuer- und Formatzeichen (auch
        /// Richtungswechsel wie U+202E, mit denen „rechnung[U+202E]fdp.exe“ als „rechnungexe.pdf“ erschiene) und einzelne Ersatzzeichen als Leerzeichen,
        /// höchstens <see cref="MaxShownChars"/> Zeichen (sonst mit „…“ gekürzt).
        /// </summary>
        internal static string Shown(string text)
        {
            var sb = new StringBuilder(Math.Min(text.Length, MaxShownChars) + 2);
            for (int i = 0; i < text.Length; i++)
            {
                if (sb.Length >= MaxShownChars) { sb.Append('…'); break; }
                // eine Regel für alle Anzeigen (DisplayText), hier wird Verborgenes zum Leerzeichen statt zu nichts
                switch (DisplayText.Classify(text, i))
                {
                    case DisplayText.Kind.Pair: sb.Append(text[i]).Append(text[++i]); break;
                    case DisplayText.Kind.DropPair: sb.Append(' '); i++; break;
                    case DisplayText.Kind.Keep: sb.Append(text[i]); break;
                    default: sb.Append(' '); break;
                }
            }
            return sb.ToString().Trim();
        }
    }
}
