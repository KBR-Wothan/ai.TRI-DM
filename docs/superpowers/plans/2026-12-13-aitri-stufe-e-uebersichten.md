# Plan Stufe E „Weitere Übersichten“ (Konzept „Daten aus Belegen“)

Ziel laut Konzept: weitere Übersichten (Nebenkosten nach BetrKV, Verträge, Steuer, Fahrzeuge, Gesundheit, offene Posten) und Typfelder
der Prio 4–6.

## Entscheidungen

- Typfelder für Steuerbescheid, Fahrzeugbeleg, Darlehen/Kontoauszug, Gesundheitsrechnung, Bestellung/Mahnung in `DocTypes`. Vorhandene
  Schlüssel werden wiederverwendet, wo die Bedeutung gleich ist (`nachzahlung`, `widerspruchBis` – damit greift die Rechtsbehelfsregel
  auch beim Steuerbescheid). Das Schema der Antwort wächst entsprechend; alte Antworten bleiben gültig.
- Neue Regeln `hu`, `leasingende`, `mahnung`; `einreichen` entfällt, wenn der Beleg „eingereicht“ oder „erstattet“ ausweist.
- Übersichten als weitere `OverviewKind` in `Overviews.More.cs` – gleiche Tabellenform, also gleiche Anzeige und gleicher CSV-Export im
  Übersichtsfenster, keine Änderung an der Oberfläche nötig.
- Offene Posten verketten über die Rechnungsnummer (nur Buchstaben und Ziffern, Groß/klein egal). Bezahlt-Erkennung wie Stufe C; mit
  Stufe F kommen Kontoumsätze dazu.
- Nicht in E: Übersichten in Alltagssprache und automatische Vorschläge („48 Stromabrechnungen …“) – eigener Schritt.

## Tests

`OverviewMoreTests` (9): Typfelder und Schema, Regeln, je Übersicht ein Fall, alle Übersichten leer.
