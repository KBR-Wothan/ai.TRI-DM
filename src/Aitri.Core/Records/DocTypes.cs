using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>Art eines Felds der Belegdaten: bestimmt, wie der Wert geprüft und gespeichert wird.</summary>
    public enum DocFieldKind
    {
        /// <summary>Freier Text, einzeilig, höchstens <see cref="DocTypes.MaxValueLength"/> Zeichen.</summary>
        Text,
        /// <summary>Datum „yyyy-MM-dd“.</summary>
        Date,
        /// <summary>Geldbetrag mit Punkt als Dezimaltrenner, höchstens zwei Nachkommastellen, auch negativ („-12.50“).</summary>
        Amount,
        /// <summary>Zahl mit Punkt als Dezimaltrenner, höchstens sechs Nachkommastellen (Zählerstand, Verbrauch, Preis je Einheit).</summary>
        Number,
        /// <summary>Ein Wert aus einer festen Liste (<see cref="DocFieldDef.Choices"/>).</summary>
        Choice,
    }

    /// <summary>Ein Feld der Belegdaten: Schlüssel (wie in der Antwort der KI und in der Datenbank), Art, bei einer Auswahl die Werte.</summary>
    public sealed record DocFieldDef(string Key, DocFieldKind Kind, IReadOnlyList<string>? Choices = null);

    /// <summary>Ein Belegtyp: Schlüssel, Rang des Nutzens (Konzept „Daten aus Belegen“, 1 = zuerst) und seine zusätzlichen Felder.</summary>
    public sealed record DocTypeDef(string Key, int Priority, IReadOnlyList<DocFieldDef> Fields);

    /// <summary>
    /// Belegtypen und Felder der Belegdaten (Konzept „Daten aus Belegen“, Stufe A): gemeinsame Felder aller Typen, dazu die Typfelder der
    /// Prioritäten 1–3 (Immobilienrechnung, Gebührenbescheid, Versorgerabrechnung, Vertrag/Police/Beitrag). Die übrigen Typen (Prio 4–6,
    /// Bestellung/Mahnung, Sonstiges) werden schon erkannt, tragen aber nur die gemeinsamen Felder; ihre Typfelder kommen mit Stufe E.
    /// Schlüssel sind fest – sie stehen in der Antwort der KI und in der Datenbank – und werden nie übersetzt; angezeigt wird
    /// <see cref="FieldName"/> bzw. <see cref="TypeName"/>.
    /// </summary>
    public static class DocTypes
    {
        /// <summary>Höchstlänge eines Werts und einer Fundstelle.</summary>
        public const int MaxValueLength = 200;

        /// <summary>Der Mandant, den jeder Datensatz ohne andere Angabe trägt (Entscheidung 11.12.2026: erst privat, später Firmen).</summary>
        public const string DefaultClient = @"privat";

        /// <summary>Typ, wenn die KI keinen passenden erkennt.</summary>
        public const string Other = @"sonstiges";

        static readonly string[] YesNo = [@"ja", @"nein"];

        static DocFieldDef T(string k) => new(k, DocFieldKind.Text);
        static DocFieldDef D(string k) => new(k, DocFieldKind.Date);
        static DocFieldDef A(string k) => new(k, DocFieldKind.Amount);
        static DocFieldDef N(string k) => new(k, DocFieldKind.Number);
        static DocFieldDef C(string k, params string[] values) => new(k, DocFieldKind.Choice, values);

        /// <summary>Felder, die jeder Belegtyp haben kann.</summary>
        public static readonly IReadOnlyList<DocFieldDef> Common =
        [
            D(@"belegdatum"), D(@"leistungVon"), D(@"leistungBis"),
            T(@"rechnungsnummer"), T(@"kundennummer"), T(@"vertragsnummer"), T(@"aktenzeichen"),
            C(@"kostenstelle", @"immobilie", @"energie", @"gesundheit", @"privat"),
            T(@"objekt"),
            C(@"kategorie", @"wiederkehrend", @"reparatur", @"sanierung", @"sonstiges"),
            A(@"netto"), A(@"ust"), A(@"brutto"), T(@"waehrung"),
            D(@"faelligAm"),
            C(@"zahlungsart", @"ueberweisung", @"lastschrift", @"bar", @"karte", @"verrechnet"),
            C(@"bezahlt", YesNo),
            T(@"glaeubigerId"), T(@"mandatsreferenz"),
        ];

        /// <summary>Die Belegtypen in der Reihenfolge, in der die KI sie angeboten bekommt.</summary>
        public static readonly IReadOnlyList<DocTypeDef> Types =
        [
            new(@"rechnung", 1, []),
            new(@"immobilienrechnung", 1, [T(@"gebaeude"), T(@"einheit"), C(@"umlagefaehig", YesNo), T(@"betrkvKostenart"), A(@"lohnanteil")]),
            new(@"gebuehrenbescheid", 1, [T(@"gebuehrenart"), T(@"raten"), D(@"widerspruchBis"), C(@"umlagefaehig", YesNo)]),
            new(@"versorgerabrechnung", 2,
            [
                T(@"zaehlernummer"), T(@"vertragskonto"), N(@"zaehlerstandAlt"), D(@"ablesedatumAlt"), N(@"zaehlerstandNeu"), D(@"ablesedatumNeu"),
                N(@"verbrauch"), C(@"einheit", @"kWh", @"m3"), N(@"arbeitspreis"), A(@"grundpreis"), A(@"nachzahlung"), A(@"neuerAbschlag"),
            ]),
            new(@"vertrag", 3,
            [
                D(@"laufzeitBis"), T(@"kuendigungsfrist"), D(@"naechsterKuendigungstermin"), A(@"beitrag"),
                C(@"zahlweise", @"monatlich", @"vierteljaehrlich", @"halbjaehrlich", @"jaehrlich", @"einmalig"), C(@"beitragserhoehung", YesNo),
            ]),
            new(@"steuerbescheid", 4,
            [
                C(@"steuerart", @"einkommensteuer", @"grundsteuer", @"kfzSteuer", @"gewerbesteuer", @"umsatzsteuer", @"sonstige"), N(@"steuerjahr"),
                T(@"steuernummer"), A(@"festgesetzt"), A(@"nachzahlung"), A(@"vorauszahlung"), D(@"widerspruchBis"),
            ]),
            new(@"fahrzeugbeleg", 5,
            [
                T(@"kennzeichen"), C(@"fahrzeugkosten", @"kraftstoff", @"werkstatt", @"versicherung", @"steuer", @"leasing", @"pruefung", @"sonstiges"),
                N(@"kilometerstand"), D(@"tuevBis"), D(@"leasingEnde"),
            ]),
            new(@"darlehenKontoauszug", 5, [D(@"stichtag"), A(@"rate"), A(@"zinsen"), A(@"tilgung"), A(@"restschuld")]),
            new(@"gesundheitsrechnung", 6,
            [
                T(@"patient"), C(@"erstattungsstelle", @"pkv", @"gkv", @"beihilfe", @"keine"), C(@"eingereicht", YesNo), A(@"erstattet"),
            ]),
            new(@"bestellung", 7, [T(@"bestellnummer"), N(@"mahnstufe"), T(@"bezugRechnung"), A(@"mahngebuehr")]),
            new(Other, 8, []),
        ];

        /// <summary>Art des Adressaten (Mandant erkannt am Adressaten).</summary>
        public static readonly IReadOnlyList<string> AddresseeKinds = [@"person", @"firma", @"unbekannt"];

        static readonly Dictionary<string, DocTypeDef> ByType = Types.ToDictionary(t => t.Key, StringComparer.Ordinal);

        /// <summary>Alle Feldschlüssel (gemeinsame zuerst, dann die der Typen, jeder einmal) – die Aufzählung im Schema der Antwort.</summary>
        public static readonly IReadOnlyList<string> AllFieldKeys = Common.Concat(Types.SelectMany(t => t.Fields)).Select(f => f.Key).Distinct().ToArray();

        /// <summary>Der Typ zu einem Schlüssel oder null.</summary>
        public static DocTypeDef? Type(string? key) => key != null && ByType.TryGetValue(key, out DocTypeDef? t) ? t : null;

        /// <summary>Das Feld <paramref name="key"/>, wie es für den Typ <paramref name="type"/> gilt (gemeinsam oder Typfeld), sonst null.</summary>
        public static DocFieldDef? Field(string type, string key)
            => Common.FirstOrDefault(f => f.Key == key) ?? Type(type)?.Fields.FirstOrDefault(f => f.Key == key);

        /// <summary>Name eines Belegtyps in der Sprache der Oberfläche.</summary>
        public static string TypeName(string? key) => key switch
        {
            @"rechnung" => L.T("Rechnung"),
            @"immobilienrechnung" => L.T("Immobilienrechnung"),
            @"gebuehrenbescheid" => L.T("Gebührenbescheid"),
            @"versorgerabrechnung" => L.T("Versorgerabrechnung"),
            @"vertrag" => L.T("Vertrag, Police, Beitrag"),
            @"steuerbescheid" => L.T("Steuerbescheid"),
            @"fahrzeugbeleg" => L.T("Fahrzeugbeleg"),
            @"darlehenKontoauszug" => L.T("Darlehen, Kontoauszug"),
            @"gesundheitsrechnung" => L.T("Gesundheitsrechnung"),
            @"bestellung" => L.T("Bestellung, Mahnung, Reklamation"),
            _ => L.T("Sonstiges"),
        };

        /// <summary>Name eines Felds in der Sprache der Oberfläche (unbekannt: der Schlüssel).</summary>
        public static string FieldName(string key) => key switch
        {
            @"belegdatum" => L.T("Belegdatum"),
            @"leistungVon" => L.T("Leistung von"),
            @"leistungBis" => L.T("Leistung bis"),
            @"rechnungsnummer" => L.T("Rechnungsnummer"),
            @"kundennummer" => L.T("Kundennummer"),
            @"vertragsnummer" => L.T("Vertragsnummer"),
            @"aktenzeichen" => L.T("Aktenzeichen"),
            @"glaeubigerId" => L.T("Gläubiger-ID"),
            @"mandatsreferenz" => L.T("Mandatsreferenz"),
            @"kostenstelle" => L.T("Kostenstelle"),
            @"objekt" => L.T("Objekt"),
            @"kategorie" => L.T("Kategorie"),
            @"netto" => L.T("Netto"),
            @"ust" => L.T("USt"),
            @"brutto" => L.T("Brutto"),
            @"waehrung" => L.T("Währung"),
            @"faelligAm" => L.T("fällig am"),
            @"zahlungsart" => L.T("Zahlungsart"),
            @"bezahlt" => L.T("Status bezahlt"),
            @"gebaeude" => L.T("Gebäude"),
            @"einheit" => L.T("Einheit"),
            @"umlagefaehig" => L.T("umlagefähig"),
            @"betrkvKostenart" => L.T("Kostenart (BetrKV)"),
            @"lohnanteil" => L.T("Lohnanteil"),
            @"gebuehrenart" => L.T("Gebührenart"),
            @"raten" => L.T("Raten"),
            @"widerspruchBis" => L.T("Widerspruch bis"),
            @"zaehlernummer" => L.T("Zählernummer"),
            @"vertragskonto" => L.T("Vertragskonto"),
            @"zaehlerstandAlt" => L.T("Zählerstand alt"),
            @"ablesedatumAlt" => L.T("Ablesung alt"),
            @"zaehlerstandNeu" => L.T("Zählerstand neu"),
            @"ablesedatumNeu" => L.T("Ablesung neu"),
            @"verbrauch" => L.T("Verbrauch"),
            @"arbeitspreis" => L.T("Arbeitspreis"),
            @"grundpreis" => L.T("Grundpreis"),
            @"nachzahlung" => L.T("Nachzahlung (−: Guthaben)"),
            @"neuerAbschlag" => L.T("neuer Abschlag"),
            @"laufzeitBis" => L.T("Laufzeit bis"),
            @"kuendigungsfrist" => L.T("Kündigungsfrist"),
            @"naechsterKuendigungstermin" => L.T("nächster Kündigungstermin"),
            @"beitrag" => L.T("Beitrag"),
            @"zahlweise" => L.T("Zahlweise"),
            @"beitragserhoehung" => L.T("Beitragserhöhung"),
            @"steuerart" => L.T("Steuerart"),
            @"steuerjahr" => L.T("Steuerjahr"),
            @"steuernummer" => L.T("Steuernummer"),
            @"festgesetzt" => L.T("Steuer festgesetzt"),
            @"vorauszahlung" => L.T("Vorauszahlung"),
            @"kennzeichen" => L.T("Kennzeichen"),
            @"fahrzeugkosten" => L.T("Fahrzeugkosten"),
            @"kilometerstand" => L.T("Kilometerstand"),
            @"tuevBis" => L.T("HU/TÜV bis"),
            @"leasingEnde" => L.T("Leasingende"),
            @"stichtag" => L.T("Stichtag"),
            @"rate" => L.T("Rate"),
            @"zinsen" => L.T("Zinsen"),
            @"tilgung" => L.T("Tilgung"),
            @"restschuld" => L.T("Restschuld"),
            @"patient" => L.T("Patient"),
            @"erstattungsstelle" => L.T("Erstattung durch"),
            @"eingereicht" => L.T("Eingereicht"),
            @"erstattet" => L.T("Erstattet"),
            @"bestellnummer" => L.T("Bestellnummer"),
            @"mahnstufe" => L.T("Mahnstufe"),
            @"bezugRechnung" => L.T("zu Rechnung"),
            @"mahngebuehr" => L.T("Mahngebühr"),
            _ => key,
        };
    }
}
