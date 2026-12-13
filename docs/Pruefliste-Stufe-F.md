# Prüfliste Stufe F „Kontoumsätze abgleichen“ – Test von Hand

Die Prüflisten von Stand 3 und Stufe A–E gelten weiter; hier steht nur, was Stufe F dazubringt.

**Vorbereitung:** `tools\test.ps1` – alle Tests grün (insbesondere `PaymentTests`, `TasksWindowTests`, `InboxCommandsTests`, `KeyMapTests`).
Commerzbank-Onlinebanking: Umsätze des Girokontos (z. B. letzte 3 Monate) als CSV exportieren. Vorher einige Rechnungen dieses
Zeitraums über den Belegeingang oder die Bestandsauswertung in die Belegdaten bringen (mit Rechnungsnummer, Betrag, Fälligkeit).

## A. Einlesen

- [ ] Befehlspalette: „Kontoumsätze abgleichen“ öffnet das Fenster; ohne Umsätze steht der Hinweis zum Einlesen.
- [ ] „Umsätze einlesen …“ mit der Commerzbank-CSV: Zahl der Umsätze stimmt, „0 Zeilen nicht lesbar“; Datum, Betrag (Abgang negativ),
      Verwendungszweck in „Alle Umsätze“ richtig, Umlaute richtig.
- [ ] Dieselbe Datei noch einmal: „0 neue Umsätze, N schon bekannt“.
- [ ] Ein überlappender Export (anderer Zeitraum): nur die neuen Umsätze kommen dazu.
- [ ] Optional: CSV einer anderen Bank (Sparkasse/DKB) – Spalten werden erkannt; eine beliebige andere CSV ergibt die Meldung zur fehlenden Kopfzeile.

## B. Abgleich

- [ ] Überweisung mit Rechnungsnummer im Verwendungszweck: steht unter „Zugeordnete Zahlungen“ (automatisch), die Zahlungsaufgabe ist
      erledigt (Verlauf: „Erledigt durch Kontoumsatz …“), in „Übersichten → Rechnungen“ steht die Rechnung als bezahlt.
- [ ] Lastschrift mit Gläubiger-ID (Beleg mit Gläubiger-ID, z. B. Versorger): automatisch zugeordnet.
- [ ] Überweisung ohne Nummer, aber gleicher Betrag und Name: unter „Vorschläge prüfen“ (wahrscheinlich); „Bestätigen“ ordnet zu und
      erledigt die Aufgabe.
- [ ] Falschen Vorschlag „Ablehnen“: verschwindet und kommt nach „Neu abgleichen“ nicht wieder.
- [ ] Eine zugeordnete Zahlung „Ablehnen“: Zahlungsaufgabe ist wieder offen.
- [ ] „Abgänge ohne Beleg“: sind das wirklich Zahlungen ohne Rechnung im Archiv? Fehlende Belege notieren.
- [ ] „Rechnungen ohne Zahlung“: deckt sich mit den offenen Posten.
- [ ] F3 öffnet den Beleg; „Als CSV …“ öffnet sich in Excel richtig.

## C. Grenzen (bewusst nicht in Stufe F)

- Kein FinTS/HBCI-Abruf, keine Bankzugangsdaten in ai.TRI (kommt frühestens nach V1).
- Kontoauszug-PDFs aus dem Archiv werden nicht als Umsatzquelle gelesen.
- Gutschriften (Erstattungen, z. B. PKV) werden nicht gegen Belege abgeglichen.
