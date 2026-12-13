# ai.TRI – Stufe C „Daten aus Belegen“ (Übersichten) Implementation Plan

**Goal:** Gepflegte Übersichten aus den Belegdaten: Rechnungen (Liste und Langzeitvergleich je Jahr), Fixkosten, Zähler/Ablesungen/
Verbrauch; Einlesen der beiden Excel-Listen (Zählerstammdaten, Fixkosten); Export CSV für Excel. Jede Zeile mit Link auf ihren Beleg.

**Spec:** Claude Doc „KI-Funktionen für ai.TRI – Marktrecherche“, Abschnitt „Konzept: Daten aus Belegen“, Stufe C.

## Festlegungen

- **Rechnen aus den gespeicherten Daten** bei jedem Öffnen (`Overviews.Build`, rein, testbar) – keine abgeleiteten Tabellen, die
  veralten könnten. Ablesungen aus Versorgerabrechnungen werden live gerechnet; nur eingelesene Stammdaten werden gespeichert.
- **Zahlungsstand** aus Feldern (bezahlt, Zahlungsart) und den Zahlungsaufgaben der Stufe B.
- **Langzeitvergleich:** Jahre lückenlos von min bis max, nur EUR mit Datum; was fehlt, steht als Hinweis.
- **Fixkosten:** Kategorie „wiederkehrend“ oder gleicher Absender/Objekt/Zweck in ≥ 2 Jahren; Rhythmus aus Median der Belege je Jahr.
- **Excel ohne Fremdbibliothek:** minimaler .xlsx-Leser (ZipArchive + XML, erstes Blatt laut workbook.xml); .xls nicht.
- **Spaltenerkennung** über Synonyme der Kopfzeile; Ablesungen als Datums-/Jahresspalten oder Datum+Stand-Paar.
- **Speicher:** `Belegdaten.db` Fassung 3 (`zaehler`, `ablesung`, `fixkosten`).
- **Nicht in C:** Übersichten in Alltagssprache und gespeicherte Abfragen (Konzept „Übersichten aus der Masse“), Diagramme,
  Nebenkosten/Verträge/Steuer (Stufe E).

## Tasks

1. `DocStore` Fassung 3 + `DocStore.Master.cs` + Tests. ✓
2. `Overviews` (Rechnungen, je Jahr, Fixkosten, Zähler, Ablesungen, Verbrauch, Arbeitspreis) + Tests. ✓
3. `TableFiles` (CSV schreiben/lesen, .xlsx lesen, Zahlen/Datum), `MasterImport` + Tests. ✓
4. `OverviewWindow`, Befehl `overview.open` + Fenstertest. ✓
5. Sprachen, README, Prüfliste. ✓
