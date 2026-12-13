# Prüfliste Stufe D „Bestandsauswertung“ – Test von Hand

Für den Autor vor dem echten Lauf über den Bestand. Die Prüflisten von Stand 3 und Stufe A–C gelten weiter; hier steht nur, was Stufe D
dazubringt. **Der echte Lauf kostet Geld – er wird nur von Hand gestartet.**

**Vorbereitung:** `tools\test.ps1` – alle Tests grün (insbesondere `BestandTests`, `TasksWindowTests`, `KeyMapTests`,
`InboxCommandsTests`). `Belegdaten.db` vorher sichern; die Datei wird auf Fassung 4 angehoben. Monatslimit in den KI-Einstellungen
setzen (z. B. 20 USD), bevor der erste Lauf startet.

## A. Suche und Schätzung (kostenlos)

- [ ] Befehlspalette → „Bestand auswerten“, Job wählen → „Archiv durchsuchen“. Fortschritt „Prüfsummen“, dann „Text lesen“; Anhalten
      während der Suche: „Suche angehalten – nichts übernommen“.
- [ ] Nach der Suche: Zahl der Dokumente plausibel (~1.900), ausgeschlossene Ordner fehlen, Dublettengruppen (~115) in der
      Statuszeile; Anzeige „Dubletten“ zeigt sie mit „(+n)“.
- [ ] Schätzung: Dokumente, Tokens, Modell, Kosten in USD, Monatslimit und „davon passen ca. n Dokumente“. Mit Taschenrechner grob
      prüfen (Tokens × Preis des Modells).
- [ ] Erneut durchsuchen: geht schnell (nichts wird neu gelesen), „0 neu“.
- [ ] Scans ohne Textebene stehen unter „Ohne Text“ und zählen nicht in die Schätzung (außer mit „Seitenbilder senden“ im Job).
- [ ] Schon über den Belegeingang erfasste Belege stehen unter „Übernommen“ („schon erfasst“) und werden nicht gesendet.

## B. Zustimmung

- [ ] Ohne eigene Zustimmung: Hinweis „fehlt die Zustimmung (eigene, unabhängig vom Belegeingang)“. „Auswerten starten“ fragt zuerst.
- [ ] Rückfrage zeigt Anbieter und Datenarten (Dateiinhalt, Dateinamen, Hinweise und Absenderliste); Abbrechen → nichts gesendet.
- [ ] Nach „Bestätigen“: Hinweis „Zustimmung … liegt vor“. Die Zustimmung des Belegeingangs bleibt unverändert.

## C. Probelauf (kostet wenig)

- [ ] „Dokumente je Lauf“ = 10, Budget 0,50 → Auswerten starten. Fortschritt mit Dateiname und Kosten; Ende „Lauf fertig: …“.
- [ ] Verbrauch in den KI-Einstellungen gestiegen, etwa wie angezeigt.
- [ ] Anhalten mitten im Lauf: endet nach dem laufenden Dokument, „Beendet: angehalten“; nächster Lauf macht weiter (keine Doppel).
- [ ] Netz trennen → Lauf endet mit verständlicher Meldung, Rest bleibt offen.

## D. Prüfliste

- [ ] Vorschläge mit Absender (Kurzform der Absenderliste), Typ, Datum, Betrag; „sicher“ = ja/prüfen plausibel.
- [ ] Detail unten: Belegdaten, Befunde, Kosten der Anfrage, weitere Orte bei Dubletten.
- [ ] Ansehen (F3) öffnet das PDF.
- [ ] Einzeln übernehmen → verschwindet aus der Prüfliste; erscheint in Übersichten (Rechnungen) und ggf. in Aufgaben.
- [ ] Verwerfen → unter „Verworfen“; „Erneut versuchen“ → wieder offen.
- [ ] „Alle sicheren übernehmen (n)“: übernimmt genau n; Stichproben in den Übersichten prüfen.
- [ ] Versorgerabrechnung übernommen → Übersicht „Ablesungen“ zeigt den Zählerstand aus dem Beleg.
- [ ] Dublette übernommen → ein Beleg (keine doppelten Beträge in den Übersichten); keine Datei verschoben oder gelöscht.
- [ ] „Dubletten als CSV …“ öffnet sich in Excel richtig (Semikolon, Umlaute).

## E. Echter Lauf (vom Nutzer selbst gestartet)

- [ ] Schätzung und Monatslimit ansehen, Budget je Lauf setzen (z. B. 5 USD), „Dokumente je Lauf“ z. B. 200.
- [ ] Mehrere Läufe nacheinander, zwischendurch Prüfliste abarbeiten.
- [ ] Am Ende: „offen“ = 0, Fehler gesichtet, Rest der Prüfliste entschieden.
