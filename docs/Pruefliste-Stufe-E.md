# Prüfliste Stufe E „Weitere Übersichten“ – Test von Hand

Die Prüflisten von Stand 3 und Stufe A–D gelten weiter; hier steht nur, was Stufe E dazubringt.

**Vorbereitung:** `tools\test.ps1` – alle Tests grün (insbesondere `OverviewMoreTests`, `OverviewTests`, `DocDataTests`, `TaskTests`).

## A. Neue Felder (mit echtem Anbieter, je ein Beleg über den Belegeingang)

- [ ] Einkommensteuerbescheid: Steuerart, Steuerjahr, festgesetzt, Erstattung negativ, Einspruch bis; Aufgabe „Bescheid prüfen“ zur Frist.
- [ ] Werkstattrechnung mit HU-Bericht: Kennzeichen, Kostenart, Kilometerstand, HU bis; Aufgabe „Hauptuntersuchung“.
- [ ] Darlehens-Jahresauszug: Stichtag, Zinsen, Tilgung, Restschuld.
- [ ] Arztrechnung und Erstattungsbescheid der PKV: Patient, Erstattung durch, erstattet.
- [ ] Mahnung: Mahnstufe, zu Rechnung; Aufgabe „Mahnung klären“.

## B. Übersichten

- [ ] Offene Posten: Rechnung mit Mahnung in einer Zeile, Zahl der Mahnungen und Stufe richtig; bezahlte fehlen.
- [ ] Nebenkosten: umlagefähige Kosten je Gebäude/Kostenart und Jahr; Rechnung vom Januar für das Vorjahr zählt ins Vorjahr.
- [ ] Verträge: Beitragsentwicklung je Jahr, Erhöhung mit ⚠.
- [ ] Steuerbescheide und Lohnanteile § 35a: Summen mit der Steuererklärung vergleichen.
- [ ] Fahrzeugkosten, Darlehen, Gesundheit: Summen mit Taschenrechner prüfen; CSV-Export öffnet sich in Excel richtig.
