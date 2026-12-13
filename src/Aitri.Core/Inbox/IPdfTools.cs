using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Ergebnis der Eingangsprüfung einer PDF (Konzept Belegeingang 5.2, Nr. 2–6).</summary>
    public enum PdfVerdict { Ok, NotPdf, Damaged, Password, ActiveContent, TooLarge }

    /// <summary>
    /// Eingangsprüfung einer PDF. <see cref="Detail"/> ist übersetzt und nennt den Grund ohne die Art (z. B. „Seite 3 lässt sich nicht
    /// darstellen“, „JavaScript, eingebettete Datei rechnung.exe“), bei <see cref="PdfVerdict.Ok"/> leer. <see cref="Pages"/> ist 0, solange
    /// die PDF nicht geöffnet werden konnte. <see cref="RightsProtected"/>: verschlüsselt (<c>/Encrypt</c>), aber ohne Kennwort zu öffnen.
    /// <see cref="Signed"/>: enthält ein Signaturwörterbuch (<c>/ByteRange</c> und <c>/Contents</c>). <see cref="TextOnEveryPage"/>: jede
    /// Seite hat mindestens 20 Buchstaben oder Ziffern (nur bei <see cref="PdfVerdict.Ok"/> ermittelt, sonst false).
    /// <see cref="EInvoiceXml"/>: Name der angenommenen Rechnungs-XML (ZUGFeRD/Factur-X), sonst null.
    /// </summary>
    public sealed record PdfCheck(PdfVerdict Verdict, string Detail, int Pages, bool RightsProtected, bool Signed, bool TextOnEveryPage, string? EInvoiceXml);

    /// <summary>
    /// Einstellungen der Texterkennung (Konzept 5.4): Sprachen für Tesseract (z. B. <c>deu+eng</c>), Auflösung der Seitenbilder in dpi,
    /// gedrehte Seiten erkennen und drehen, Seiten mit vorhandenem Text überspringen, Zeitgrenze je Aufruf von Tesseract für eine Seite.
    /// </summary>
    public sealed record OcrOptions(string Languages, int Dpi, bool AutoRotate, bool SkipIfText, TimeSpan PageTimeout)
    {
        /// <summary>Vorgabe der Zeitgrenze je Seite (120 s).</summary>
        public static readonly TimeSpan DefaultPageTimeout = TimeSpan.FromSeconds(120);

        /// <summary>Kleinste und größte erlaubte Auflösung.</summary>
        public const int MinDpi = 70, MaxDpi = 1200;

        /// <summary>Vorgaben des Jobs (Konzept 5.1): <c>deu+eng</c>, 300 dpi, drehen an, vorhandene Textebene überspringen an, 120 s.</summary>
        public static OcrOptions Default => new(@"deu+eng", 300, true, true, DefaultPageTimeout);
    }

    /// <summary>
    /// Ergebnis der Texterkennung. <see cref="Text"/>: Text aller Seiten (erkannt bzw. aus der vorhandenen Textebene), Seiten durch <c>\f</c>
    /// getrennt. <see cref="OcrDone"/>: Tesseract hat mindestens eine Seite erkannt. <see cref="RotatedPages"/>: gedrehte Seiten (ab 1).
    /// <see cref="BlankPages"/>: leere Seiten (kein erkannter Text, fast nur Weiß; nur markiert, nicht entfernt). <see cref="RightsRemoved"/>:
    /// die Quelle hatte Rechteschutz, das Ziel ist neu geschrieben und hat keinen mehr. <see cref="LeftUnchanged"/>: signierte PDF oder
    /// E-Rechnung ohne Text auf jeder Seite – unverändert übernommen, keine Textebene ergänzt.
    /// </summary>
    public sealed record OcrResult(string Text, bool OcrDone, IReadOnlyList<int> RotatedPages, IReadOnlyList<int> BlankPages, bool RightsRemoved, bool LeftUnchanged);

    /// <summary>
    /// Die Texterkennung dieser Datei ist fehlgeschlagen (Absturz, Speicher- oder Zeitgrenze, unbrauchbare Antwort); die Meldung ist übersetzt.
    /// Zählt als Fehlversuch der Datei. Fehlende oder nicht startbare Werkzeuge sind <see cref="PdfToolsUnavailableException"/>.
    /// </summary>
    public sealed class OcrException(string message) : Exception(message);

    /// <summary>
    /// Die Werkzeuge der PDF-Arbeit sind nicht verfügbar: das PDF-Hilfsprogramm oder Tesseract fehlt, lässt sich nicht starten (z. B. von
    /// AppLocker/WDAC gesperrt) oder ist unvollständig, Sprachdaten fehlen, der Pfad dorthin ist nicht darstellbar, es gibt keinen
    /// Arbeitsordner. Die Datei ist nicht schuld: wie bei <see cref="IPdfTools.Unavailable"/> bleibt sie liegen, kein Fehlversuch wird
    /// gezählt. <see cref="Exception.Message"/> ist übersetzt und für den Nutzer; <see cref="FsException.Path"/> ist die betroffene Datei
    /// bzw. das Programm, das nicht startet.
    /// </summary>
    public sealed class PdfToolsUnavailableException(string path, string message) : FsException(FsError.Other, path, message);

    /// <summary>
    /// PDF-Arbeit des Belegeingangs. Die PDF selbst liest nie der Prozess von ai.TRI, sondern ein begrenzter Hilfsprozess (siehe
    /// <c>IsolatedPdfTools</c>); ai.TRI liest nur die Bytes der Datei über sein Dateisystem.
    /// </summary>
    public interface IPdfTools
    {
        /// <summary>
        /// Prüft die PDF <paramref name="path"/>: Endung, Größe (über <paramref name="maxBytes"/> → <see cref="PdfVerdict.TooLarge"/>, ohne
        /// zu lesen), Signatur, Öffnen, Seitenzahl (über <paramref name="maxPages"/> → <see cref="PdfVerdict.TooLarge"/>), Darstellbarkeit
        /// jeder Seite und aktive Inhalte. Bricht die Prüfung im Hilfsprozess ab (Absturz, Speicher- oder Zeitgrenze), ist das Ergebnis
        /// <see cref="PdfVerdict.Damaged"/>. Lässt sich die Datei nicht lesen: <see cref="FsException"/>; startet der Hilfsprozess gar nicht
        /// oder ist er unvollständig: <see cref="PdfToolsUnavailableException"/> (in beiden Fällen bleibt die Datei liegen). Abbruch über
        /// <paramref name="ct"/>: <see cref="System.OperationCanceledException"/>.
        /// </summary>
        Task<PdfCheck> InspectAsync(string path, long maxBytes, int maxPages, CancellationToken ct);

        /// <summary>
        /// Schreibt <paramref name="source"/> durchsuchbar nach <paramref name="target"/> (neue Datei; <paramref name="source"/> bleibt
        /// unverändert): Seiten ohne Text werden erkannt, eine unsichtbare Textebene über die unveränderten Seiten gelegt (Konzept 5.4).
        /// Signierte PDFs und E-Rechnungen werden nie neu geschrieben, sondern Byte für Byte kopiert, ebenso PDFs mit Text auf jeder Seite
        /// ohne Rechteschutz (bei <see cref="OcrOptions.SkipIfText"/>). Fehler der Texterkennung an dieser Datei: <see cref="OcrException"/>;
        /// Werkzeuge nicht verfügbar (PDF-Hilfsprogramm oder Tesseract fehlt, startet nicht oder ist unvollständig, Sprachdaten der
        /// <see cref="OcrOptions.Languages"/> fehlen, Pfad nicht darstellbar, kein Arbeitsordner): <see cref="PdfToolsUnavailableException"/>
        /// – nie <see cref="OcrException"/>, denn die Datei ist nicht schuld; Fehler beim Lesen der Quelle oder Schreiben des Ziels:
        /// <see cref="FsException"/>; Abbruch: <see cref="OperationCanceledException"/>. In jedem Fehlerfall gibt es kein Ziel.
        /// </summary>
        Task<OcrResult> MakeSearchableAsync(string source, string target, OcrOptions o, CancellationToken ct);

        /// <summary>
        /// Der Text jeder Seite von <paramref name="source"/> (Seite für Seite, Seiten ohne Text werden erkannt; mit
        /// <see cref="OcrOptions.SkipIfText"/> bleibt vorhandener Text, wie er ist) – <b>ohne</b> eine PDF zu schreiben: weder ein Ziel noch eine
        /// Kopie, die Quelle bleibt unverändert. Darum werden auch signierte PDFs und E-Rechnungen erkannt (F14); <see cref="MakeSearchableAsync"/>
        /// lässt sie unberührt, weil es sie neu schreiben müsste. Fehler und Ausnahmen wie bei <see cref="MakeSearchableAsync"/>
        /// (<see cref="OcrException"/>, <see cref="PdfToolsUnavailableException"/>, <see cref="FsException"/>, <see cref="OperationCanceledException"/>);
        /// mehr als <see cref="IndexLimits.MaxPages"/> Seiten (so viele behält der Index) werden nicht erkannt: <see cref="OcrException"/>.
        /// </summary>
        Task<IReadOnlyList<string>> RecognizePagesAsync(string source, OcrOptions o, CancellationToken ct);

        /// <summary>
        /// Die ersten <paramref name="maxPages"/> Seiten der PDF <paramref name="path"/> als PNG: <paramref name="dpi"/>, längste Seite
        /// höchstens <paramref name="maxSide"/> Bildpunkte, jedes Bild höchstens <see cref="IDocumentReader.MaxImageBytes"/> groß (ein größeres
        /// wird kleiner gerendert). Fehler: <see cref="FsException"/>; Abbruch: <see cref="OperationCanceledException"/>.
        /// </summary>
        Task<IReadOnlyList<byte[]>> RenderPagesPngAsync(string path, int maxPages, int dpi, int maxSide, CancellationToken ct);

        /// <summary>
        /// Null, wenn das PDF-Hilfsprogramm und Tesseract mit den Sprachen <c>deu</c>, <c>eng</c> und <c>osd</c> bereitliegen und Tesseract
        /// die Sprachdaten vom Arbeitsordner aus öffnen kann (der Pfad dorthin muss in der ANSI-Codepage darstellbar sein); sonst die Meldung
        /// für den Nutzer, was fehlt bzw. was zu tun ist. Prüft nur Dateien und Pfade (legt dafür kurz einen leeren Arbeitsordner an und
        /// löscht ihn wieder), startet nichts.
        /// </summary>
        string? Unavailable();
    }
}
