# Prüfliste Stufe C „Übersichten“ – Test von Hand

Für den Autor vor dem nächsten Release. Die Prüflisten von Stand 3, Stufe A und B gelten weiter; hier steht nur, was Stufe C dazubringt.

**Vorbereitung:** `tools\test.ps1` – alle Tests grün (insbesondere `OverviewTests`, `TasksWindowTests`, `KeyMapTests`,
`InboxCommandsTests`). `Belegdaten.db` vorher sichern; die Datei wird auf Fassung 3 angehoben.

## A. Rechnungen

- [ ] Befehlspalette → „Übersichten öffnen“: Rechnungen der abgelegten Belege mit Datum, Absender, Betrag, Stand; Summe stimmt mit
      Taschenrechner.
- [ ] Zahlungsstand: Lastschrift → bezahlt; offene Zahlungsaufgabe → offen; Aufgabe erledigt → bezahlt (F5).
- [ ] „Rechnungen je Jahr nach Absender“: Jahre ohne Belege als leere Spalte, Summenzeile, sortiert nach Gesamtbetrag. Ebenso
      Kostenstelle, Objekt, Kategorie.
- [ ] Doppelklick bzw. F3 öffnet den Beleg im eingestellten Betrachter.
- [ ] Filter Mandant und Zahlungsstand wirken.

## B. Excel-Listen

- [ ] Die echte **Zählerliste** (.xlsx) einlesen: Meldung „n Zähler und m Ablesungen eingelesen“, übersprungene Zeilen plausibel.
      Spalten nicht erkannt? Überschriften notieren (für die Erkennung nachziehen).
- [ ] Die echte **Fixkostenliste** einlesen: Beträge mit „€“ und Tausenderpunkt richtig, Summenzeile übersprungen.
- [ ] Erneutes Einlesen derselben Liste: keine Doppel.
- [ ] Eine `.xls` wählen: verständliche Meldung („als .xlsx speichern“).

## C. Fixkosten und Zähler

- [ ] Fixkosten: Einträge der Liste und aus Belegen; gleicher Empfänger und Objekt → eine Zeile „Liste + Belege“; Rhythmus plausibel.
- [ ] Zähler: Zähler der Liste und aus Stromabrechnungen; Zählernummern mit und ohne Leerzeichen werden zusammengeführt.
- [ ] Ablesungen: fallender Stand ist mit ⚠ markiert.
- [ ] Verbrauch je Jahr: Werte stimmen mit den Abrechnungen; Abweichung > 30 % markiert. Arbeitspreis je Jahr plausibel.

## D. Export

- [ ] „CSV exportieren …“ jeder Übersicht, in Excel öffnen: Umlaute richtig, Spalten getrennt, Zahlen als Zahlen (Summe in Excel
      nachrechnen).
- [ ] Englische Oberfläche: Spaltennamen englisch, Zahlen im englischen Format.
